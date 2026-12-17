"""Per-second (1 Hz) fit of the tire energy balance on the pressure-implied
cavity-gas temperature.

Model (per stint, per corner), integrated exactly with the inputs held
constant over each 1 s step of the stint's rolling clock (standstill
excluded; a lap the usability filters dropped mid-stint still heats the
tire and advances the clock, it is only not scored)::

    dT_i/dt = a · q_i(t) − b_axle(i) · (T_i − T_eff),   T(t_anchor) = T_start

``q_i`` is the per-corner driving intensity of :mod:`.heat_input` (schema
v5: |g|·V/V_ref with the weight-transfer / drive / brake split). The
production fit (:func:`fit_physical`) shares the gain ``a`` across the
corners of a (car, condition), fits the cooling ``b`` per (car, axle,
condition), the drive and brake coefficients and the speed-pressure
constant κ per car, and carries **no track constants**.

Observation: the pressure-implied cavity-gas temperature
``T_gas_K = T_start_K · P(t)_abs / P_start_abs · (1 + κV²)/(1 + κV_anchor²)``
from the stint's pit-exit (T, P) anchor, for every 1 s bin with a finite
pressure at or after the anchor (a (stint, corner) needs ≥ 60 scored
seconds). Rain conditions are fitted after dry with ``b_rain ≥ b_dry``
(τ_rain ≤ τ_dry) as a bound. Parameter recovery on synthetic stints is
unit-tested.
"""

from __future__ import annotations

import logging
import warnings
from collections import OrderedDict
from collections.abc import Callable, Iterator
from contextlib import contextmanager
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
from scipy.optimize import least_squares  # type: ignore[import-untyped]

from .cleaning import mask_stale_tpms
from .energy_balance import P_ATM_BAR, T_ZERO_C_TO_K, speed_pressure_factor
from .heat_input import (
    BUILTIN_GEOMETRY,
    CAR_FACTS,
    DEFAULT_CAR_FACTS,
    DEFAULT_HEAT_INPUT,
    PHYSICAL_HEAT_INPUT,
    SHARE_BOUNDS,
    SHARE_INIT,
    SHARE_PARAM_NAMES,
    CarFacts,
    CarGeometry,
    HeatInput,
    ShareParams,
    corner_heat_parts,
    corner_heat_rate,
    share_heat_rate,
)

logger = logging.getLogger(__name__)

CORNERS = ("fl", "fr", "rl", "rr")
MOVING_SPEED_MS = 5.0 / 3.6
MIN_SCORED_SECONDS = 60  # a (stint, corner) needs this much observed data to count
# After a hole in the heat input (a window the sensor verdict discarded) the
# simulation restarts from the measured state: the mean observed gas
# temperature of the first REANCHOR_SECONDS scored seconds after the hole.
REANCHOR_SECONDS = 10
MIN_RAIN_SESSIONS = 3  # per (car, condition) for its own tau/K (else the condition chain)
TAU_BOUNDS_S = (30.0, 3000.0)
A_BOUNDS = (1e-3, 1e3)  # relative to the initial guess (see _Design.bounds)
P_REF_ABS_BAR = 2.5  # the heat-input gain ``a`` is quoted at this absolute pressure
P_EXP_BOUNDS = (0.0, 4.0)
P_MODES = ("anchor", "instant")
V_REF_MS = 30.0  # the cooling coefficient ``b`` is quoted at this speed
IR_VALID_C = (-40.0, 200.0)  # IR samples outside this range are sentinels (−200 = unplugged)
# "speed": one convection slope; "speed_axle": one per axle (f/r); "speed_car": one
# per car; "power": b_eff = b·(ΔT/ΔT_ref)^(n−1), nonlinear in the temperature gap.
COOL_MODES = ("speed", "speed_axle", "speed_car", "power")
COOL_EXP_BOUNDS = (0.5, 2.0)
COOL_DT_REF_K = 20.0
W_ROAD_BOUNDS = (0.0, 1.0)
KAPPA_BOUNDS = (0.0, 5e-5)  # per (m/s)²: pressure observable P_obs = P_gas / (1 + κ·V²)
COOL_BETA_BOUNDS = (0.0, 20.0)


@dataclass
class StintSeries:
    session_id: str
    stint_id: int
    car: str
    track: str
    condition: str
    t_eff_c: float
    g2: np.ndarray  # (n,) mean heat input q per rolling second (G² for the g2 form)
    v: np.ndarray  # (n,) mean speed per rolling second (m/s)
    surf: np.ndarray  # (n, 4) IR tread temperature (mean of the zones), NaN when absent/invalid
    surf_zone_range: np.ndarray  # (n, 4) max − min across the IR zones
    obs: np.ndarray  # (n, 4) pressure-implied gas temperature, NaN where missing
    anchor_idx: np.ndarray  # (4,) first scored bin per corner, -1 when none
    t_start: np.ndarray  # (4,) anchor temperature per corner
    p_start: np.ndarray  # (4,) anchor gauge pressure per corner (bar)
    n_laps: int
    lap_ends: np.ndarray  # (n,) bool: last bin of a lap
    q4: np.ndarray | None = None  # (n, 4) per-corner heat input with load transfer, else None
    q4_drive: np.ndarray | None = None  # (n, 4) drive-slip part (driven corners), see heat_input
    q4_brake: np.ndarray | None = None  # (n, 4) brake-power part (front corners)
    lap_lo: int = 0  # lap_num of the stint's first bin (lap index k ↔ lap_num lap_lo + k)
    # per-second non-negative parts of the accelerations (moving bins), for the
    # bounded force-share heat input: lat_pos = right turns, long_neg = braking
    lat_pos: np.ndarray | None = None
    lat_neg: np.ndarray | None = None
    long_pos: np.ndarray | None = None
    long_neg: np.ndarray | None = None
    # the two sinks T_eff is blended from (NaN when the prep lacks them)
    t_air_c: float = float("nan")
    t_road_c: float = float("nan")
    # irradiance on the asphalt as a fraction of overhead clear sky (solar.sun_index)
    sun: float = float("nan")
    sun_clear: float = float("nan")  # the same without the cloud attenuation
    # (n,) False where the heat input is unknown (a discarded sensor window);
    # None when the whole stint is known.
    valid: np.ndarray | None = None
    # (n, 4) the bin each bin's simulation starts from: −1 = the stint's
    # pit-exit anchor, else the first scored bin after the last hole before
    # it (see REANCHOR_SECONDS). None when the stint has no hole.
    seg_anchor: np.ndarray | None = None


def sink_temperature(s: StintSeries, cool_params: dict[str, float], corner: str) -> float:
    """``T_eff`` of a stint corner: the prepped blend, or ``T_air + w·(T_road −
    T_air)`` with the fitted sink weight (shared ``w|road``, per axle
    ``w|road|f*`` / ``w|road|r*`` or per car ``w|road|<car>``) when both
    sinks are known. A fitted solar coefficient (``s|sun``, or per axle
    ``s|sun|f*`` / ``s|sun|r*``) replaces the blend with ``T_air + c_sun·sun``."""
    c_clear = cool_params.get("s|sunclear")
    if c_clear is not None:
        if np.isfinite(s.t_air_c) and np.isfinite(s.sun_clear):
            return float(s.t_air_c + c_clear * s.sun_clear)
        return s.t_eff_c
    c_sun = cool_params.get("s|sun", cool_params.get(f"s|sun|{corner[0]}*"))
    if c_sun is not None:
        if np.isfinite(s.t_air_c) and np.isfinite(s.sun):
            return float(s.t_air_c + c_sun * s.sun)
        return s.t_eff_c
    w = cool_params.get(
        "w|road",
        cool_params.get(
            f"w|road|{corner[0]}*", cool_params.get(f"w|road|{s.car.split('/', 1)[0]}")
        ),
    )
    if w is None or not (np.isfinite(s.t_air_c) and np.isfinite(s.t_road_c)):
        return s.t_eff_c
    return float(s.t_air_c + w * (s.t_road_c - s.t_air_c))


def cooling_power_factor(T: np.ndarray, t_eff: float | np.ndarray, n: float) -> np.ndarray:
    """``b_eff / b = (ΔT/ΔT_ref)^(n−1)`` for ``dT/dt ∝ −b·ΔT·(ΔT/ΔT_ref)^(n−1)``
    (``n = 1`` is Newton's law; ``n > 1`` a hot tyre sheds heat faster than
    linear). ΔT is floored at 1 K; NaN temperatures give 1."""
    dT = np.maximum(np.nan_to_num(np.asarray(T, dtype=float) - t_eff, nan=COOL_DT_REF_K), 1.0)
    return np.asarray((dT / COOL_DT_REF_K) ** (n - 1.0))


# ---------------------------------------------------------------- data prep


@dataclass
class SessionSeries:
    """One session's native-rate inputs for the fit, each on its own clock.

    ``kin``: the validated kinematics (``t_session_s, lap_num, speed_ms,
    lat_g, long_g`` on the chosen sensor's clock — the IMU's 50-100 Hz
    when it passed validation, see :mod:`..tire_etl.kinematics`);
    ``tpms``: the masked TPMS streams on each corner's 1.25 Hz clock (a
    corner's columns are NaN outside its own rows); ``surf``: the IR zone
    channels on the IR controller's clocks. :func:`_bin_stint` maps the
    TPMS and IR samples onto the rolling clock defined by ``kin``.
    """

    kin: pd.DataFrame
    tpms: pd.DataFrame | None
    surf: pd.DataFrame | None


def _session_timeseries(root_str: str, session_id: str) -> SessionSeries | None:
    """The session's :class:`SessionSeries` with its heat input in the
    frame in force (:mod:`.heat_frame`: the tyres' frame by default, the
    sensor's series inside ``using("sensor")``), laid on the track
    :func:`.heat_frame.heat_track` names for it."""
    from .heat_frame import current

    return _series_on(str(root_str), str(session_id), current(), _placed(root_str, session_id))


#: The last few series made (:func:`_series_on`), by dataset root, session,
#: heat frame and the identity of the track they are laid on.
_SERIES: OrderedDict[tuple[str, str, str, str], SessionSeries | None] = OrderedDict()
_SERIES_KEPT = 4


def _placed(root: Path | str, session_id: str) -> tuple[str, Any]:
    """``(identity, track)`` of the track the session's heat is laid on now
    (:func:`.heat_frame.heat_track`, :func:`.lapsim.tyres_frame.track_identity`);
    ``("unplaced", None)`` where the dataset has no sessions table to place
    it by, which only a session with kinematics in the tyres' frame finds
    out (:func:`.heat_frame.heat_inputs` raises then, as before)."""
    from .heat_frame import HeatFrameError, heat_track
    from .lapsim.tyres_frame import track_identity

    try:
        track = heat_track(Path(root), str(session_id))
    except HeatFrameError:
        return "unplaced", None
    return track_identity(track), track


def _series_on(
    root_str: str, session_id: str, frame: str, placed: tuple[str, Any]
) -> SessionSeries | None:
    """The session's series in ``frame`` laid on ``placed``'s track; the
    last :data:`_SERIES_KEPT` are kept, each under its track's identity."""
    key = (root_str, session_id, frame, placed[0])
    if key in _SERIES:
        _SERIES.move_to_end(key)
        return _SERIES[key]
    got = _laid_series(_session_inputs(root_str, session_id, frame), placed[1])
    _SERIES[key] = got
    while len(_SERIES) > _SERIES_KEPT:
        _SERIES.popitem(last=False)
    return got


@dataclass
class SessionInputs:
    """One session's inputs to the fit that no track enters (the first of
    the two steps of :class:`SessionSeries`): its heat inputs
    (:func:`.heat_frame.heat_inputs`: kinematics, layout, GPS geometry) and
    the masked TPMS and IR frames. None of them when it has no kinematics."""

    heat: Any  # heat_frame.HeatInputs
    tpms: pd.DataFrame | None
    surf: pd.DataFrame | None


#: Where :func:`storing_inputs` keeps each session's :class:`SessionInputs`
#: (None: nowhere, each is read when asked).
_STORE: dict[str, Path | None] = {"dir": None}


@contextmanager
def storing_inputs(directory: Path | None) -> Iterator[None]:
    """Inside the block each session's :class:`SessionInputs` (of its own
    files alone: no track, nothing of another session) is read once and
    kept as a file in ``directory``, written whole, for every fold of every
    process of a run to read; None keeps nothing. Keep a directory to one
    run: the dataset is read as it is when a session is first read."""
    before = _STORE["dir"]
    _STORE["dir"] = Path(directory) if directory is not None else None
    try:
        yield
    finally:
        _STORE["dir"] = before


def _session_inputs(root_str: str, session_id: str, frame: str) -> SessionInputs:
    """The session's :class:`SessionInputs`, from :func:`storing_inputs`'s
    directory where one is in force."""
    import hashlib
    import os
    import pickle

    where = _STORE["dir"]
    if where is None:
        return _read_inputs(root_str, session_id, frame)
    name = hashlib.sha256(f"{Path(root_str).resolve()}|{session_id}|{frame}".encode())
    path = where / f"{name.hexdigest()[:32]}.pickle"
    if path.exists():
        got: SessionInputs = pickle.loads(path.read_bytes())
        return got
    got = _read_inputs(root_str, session_id, frame)
    where.mkdir(parents=True, exist_ok=True)
    part = path.with_name(f"{path.name}.{os.getpid()}.part")
    part.write_bytes(pickle.dumps(got, protocol=pickle.HIGHEST_PROTOCOL))
    os.replace(part, path)
    return got


def _read_inputs(root_str: str, session_id: str, frame: str) -> SessionInputs:
    from ..tire_etl.dataset import load_group
    from .heat_frame import heat_inputs

    root = Path(root_str)
    heat = heat_inputs(root, session_id, frame)
    if heat.kin is None or "lap_num" not in heat.kin.schema.names:
        return SessionInputs(heat, None, None)
    tpms_cols = [f"tpms_press_{c}_bar" for c in CORNERS] + [f"tpms_temp_{c}_c" for c in CORNERS]
    tpms = load_group(root, session_id, "tpms", columns=tpms_cols)
    tpms_df: pd.DataFrame | None = None
    if tpms is not None:
        # The dataset is raw: mask the stale TPMS readings here, by the same
        # rules as the lap aggregates (the wake-up prefix and each stint's
        # held first packet). Temperatures are read only so the per-corner
        # rules can see both streams of a module; the fit uses the pressure.
        keep = ["t_session_s", "lap_num"] + [c for c in tpms_cols if c in tpms.schema.names]
        tpms_df = mask_stale_tpms(tpms.select(["stint_id"] + keep)).select(keep).to_pandas()
    surf = load_group(root, session_id, "surface")
    surf_df: pd.DataFrame | None = None
    if surf is not None:
        zcols = [c for c in surf.schema.names if c.startswith("surf_temp_") and "_ch" in c]
        if zcols:
            surf_df = surf.select(["t_session_s", "lap_num"] + zcols).to_pandas()
    return SessionInputs(heat, tpms_df, surf_df)


def _laid_series(inputs: SessionInputs, track: Any) -> SessionSeries | None:
    """The second step of :class:`SessionSeries`: the session's heat laid on
    ``track`` (:func:`.heat_frame.lay_heat`) beside its TPMS and IR."""
    from .heat_frame import lay_heat

    if inputs.heat.kin is None:
        return None
    kin = lay_heat(inputs.heat, track)
    if kin is None or "lap_num" not in kin.schema.names:
        return None
    kin_cols = [
        c
        for c in (
            "t_session_s",
            "lap_num",
            "speed_ms",
            "lat_g",
            "long_g",
            "lat_source",
            "sensor_source",
        )
        if c in kin.schema.names
    ]
    kin_df: pd.DataFrame = kin.select(kin_cols).to_pandas()
    return SessionSeries(kin=kin_df, tpms=inputs.tpms, surf=inputs.surf)


#: What is kept while a :func:`reusing_sessions` block is open (None:
#: nothing): per session and track it is laid on, whether it has a series,
#: each stint's :func:`_bin_stint` and what :func:`of_session` reads off it.
_REUSE: dict[tuple, Any] | None = None


@contextmanager
def reusing_sessions(memo: dict[tuple, Any] | None = None) -> Iterator[dict[tuple, Any]]:
    """Inside the block a session's stints are binned once and handed out
    again (as copies) to every fit and scoring that asks for the same laps
    binned the same way: what the folds of a holdout have in common.

    Only what is of one session's own files and the track it is laid on is
    kept, keyed by the dataset root, the session, the heat frame, the
    identity of the track (:func:`.lapsim.tyres_frame.track_identity` of
    the one :func:`.heat_frame.heat_track` names; none in the sensor's
    frame), the stint's laps and the binning's arguments: a session laid on
    another track is another entry. The series a stint is binned from is
    made in two steps, what no track enters (:class:`SessionInputs`) and
    its laying on the track (:func:`_laid_series`). Nothing fitted or
    summarised over sessions is kept, so a fit reads nothing of a session
    it leaves out. The dataset is read as it is when a session is first
    read: keep a block to one run (``memo`` carries it across calls, e.g.
    the folds a worker process fits). Outside any block nothing is kept and
    a fit reads every session as before."""
    global _REUSE
    before = _REUSE
    _REUSE = {} if memo is None else memo
    try:
        yield _REUSE
    finally:
        _REUSE = before


def forget_laid_on(memo: dict[tuple, Any], identities: set[str]) -> None:
    """Drop from ``memo`` (a :func:`reusing_sessions` memo) every session laid
    on a track of ``identities`` (:func:`.lapsim.tyres_frame.track_identity`):
    a fold's own tracks, once the fold is done with them."""
    for key in [k for k in memo if len(k) > 4 and k[4] in identities]:
        del memo[key]


def _session_key(root: Path | str, session_id: str) -> tuple[str, str, str]:
    """What a session's series is of beside its files and its track."""
    from .heat_frame import current

    return (str(Path(root).resolve()), str(session_id), current())


def of_session(root: Path | str, session_id: str, what: tuple, make: Callable[[], Any]) -> Any:
    """``make()``, something read off the session's series alone (``what``
    says which, e.g. its laps' kinds of sensor): kept inside a
    :func:`reusing_sessions` block beside its bins, under the same key (the
    dataset root, the session, the heat frame and the track it is laid
    on), made each time outside one."""
    if _REUSE is None:
        return make()
    own = _session_key(root, session_id) + (_placed(root, session_id)[0],)
    key: tuple = ("of_session",) + own + tuple(what)
    if key not in _REUSE:
        _REUSE[key] = make()
    return _REUSE[key]


def of_run(what: tuple, make: Callable[[], Any]) -> Any:
    """``make()``, kept inside a :func:`reusing_sessions` block for every
    fold the block's memo serves (a worker's run) under ``what``, and made
    each time outside one. Only for what no fold enters: a frame of rows
    each of one session's own files, or the weather. The caller hands out
    a copy of what is kept.

    Parameters
    ----------
    what : tuple
        What is kept, with the dataset root it is read from.
    make : callable
        Makes it.

    Returns
    -------
    Any
        What ``make`` made, now or for an earlier fold.
    """
    if _REUSE is None:
        return make()
    key = ("of_run",) + tuple(what)
    if key not in _REUSE:
        _REUSE[key] = make()
    return _REUSE[key]


def _copy_bins(binned: dict[str, Any]) -> dict[str, Any]:
    return {k: v.copy() if isinstance(v, np.ndarray) else v for k, v in binned.items()}


class _SessionBins:
    """One session's :func:`_bin_stint` as :func:`build_stint_series` and
    :func:`stint_speed_terms` read it: the series made only when a stint is
    binned that is not already kept (:func:`reusing_sessions`), laid on the
    track the key names."""

    def __init__(self, root: Path | str, session_id: str) -> None:
        from .heat_frame import current

        self.root, self.session_id = str(root), str(session_id)
        self.frame = current()
        self.placed = _placed(root, session_id)
        self.key: tuple | None = None
        if _REUSE is not None:
            self.key = _session_key(root, session_id) + (self.placed[0],)

    def _series(self) -> SessionSeries | None:
        return _series_on(self.root, self.session_id, self.frame, self.placed)

    def _on_fold(self) -> bool:
        """Whether the session is laid on a track of the fold's own
        (:func:`.heat_frame.laid_on`) inside a :func:`reusing_sessions`
        block: its stints are then binned from what no track enters, kept
        for the run (:func:`_stint_clock`), and its laying on the fold's
        track, kept for the block (:func:`.heat_frame.laid_rows`), without
        a series made."""
        from .heat_frame import SENSOR, is_laid_on

        return _REUSE is not None and self.frame != SENSOR and is_laid_on(self.placed[1])

    def _inputs(self) -> SessionInputs:
        return _session_inputs(self.root, self.session_id, self.frame)

    def _laid_rows(self) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None:
        from .heat_frame import laid_rows

        return laid_rows(self.root, self.session_id, self.placed[1], lambda: self._inputs().heat)

    def _fold_has_series(self) -> bool:
        """:meth:`has_series` on a fold's track: what :func:`_laid_series`
        says, read off what it is made of."""
        assert _REUSE is not None
        if self._laid_rows() is None:  # laid first, as _laid_series lays it
            return False
        key = ("has_laps",) + _session_key(self.root, self.session_id)
        if key not in _REUSE:  # of the session's own files alone
            kin = self._inputs().heat.kin
            _REUSE[key] = kin is not None and "lap_num" in kin.schema.names
        return bool(_REUSE[key])

    def _fold_bins(self, lap_nums: list[int], *args: Any) -> dict[str, Any] | None:
        """:func:`_bin_stint` of the session's series on a fold's track,
        from its clock (kept for the run) and its laying (kept for the
        block)."""
        clock = self._fold_clock(lap_nums)
        rows = self._laid_rows()
        if clock is None or rows is None:
            return None
        lat, lng, _on, gone = rows
        return _bin_on_clock(clock, lat, lng, gone, *args)

    def _fold_clock(self, lap_nums: list[int]) -> dict[str, Any] | None:
        """The stint's :func:`_stint_clock` (kept for the run) where the
        session has a series on the fold's track, else None."""
        assert _REUSE is not None
        if not self._fold_has_series():
            return None
        key = ("clock",) + _session_key(self.root, self.session_id) + (tuple(lap_nums),)
        if key not in _REUSE:  # of the session's own files alone
            got = self._inputs()
            kin = got.heat.kin
            cols = [c for c in ("t_session_s", "lap_num", "speed_ms") if c in kin.schema.names]
            _REUSE[key] = _stint_clock(kin.select(cols).to_pandas(), got.tpms, got.surf, lap_nums)
        return _REUSE[key]  # type: ignore[no-any-return]

    def speeds(self, lap_nums: list[int]) -> dict[str, Any] | None:
        """``v`` and ``lap_end`` of :meth:`bins` (all
        :func:`stint_speed_terms` reads). On a fold's track they are read
        off the stint's clock, which no track enters, and kept for the run;
        None where :meth:`bins` is None."""
        if not (self.key is not None and _REUSE is not None and self._on_fold()):
            return self.bins(lap_nums)
        clock = self._fold_clock(lap_nums)
        if clock is None or self._laid_rows() is None:
            return None
        key = ("speeds",) + _session_key(self.root, self.session_id) + (tuple(lap_nums),)
        if key not in _REUSE:  # of the stint's clock alone
            _REUSE[key] = _clock_speed(clock)
        return {"v": _REUSE[key].copy(), "lap_end": clock["lap_end"].copy()}

    def has_series(self) -> bool:
        if self.key is None or _REUSE is None:
            return self._series() is not None
        known = _REUSE.get(("series",) + self.key)
        if known is None:
            known = self._fold_has_series() if self._on_fold() else self._series() is not None
            _REUSE[("series",) + self.key] = known
        return bool(known)

    def bins(
        self,
        lap_nums: list[int],
        heat: HeatInput = DEFAULT_HEAT_INPUT,
        car: str = "",
        geometry: CarGeometry | None = None,
        load_exp: float = 0.0,
        long_split: bool = False,
    ) -> dict[str, Any] | None:
        """:func:`_bin_stint` of the session's series for ``lap_nums``."""
        if self.key is None or _REUSE is None:
            ts = self._series()
            if ts is None:
                return None
            return _bin_stint(ts, lap_nums, heat, car, geometry, load_exp, long_split)
        key = ("bins",) + self.key
        key += (tuple(lap_nums), repr(heat), car, repr(geometry), load_exp, long_split)
        if key not in _REUSE:
            if self._on_fold():
                got = self._fold_bins(lap_nums, heat, car, geometry, load_exp, long_split)
            else:
                ts = self._series()
                got = (
                    None
                    if ts is None
                    else _bin_stint(ts, lap_nums, heat, car, geometry, load_exp, long_split)
                )
            _REUSE[key] = None if got is None else _copy_bins(got)
        kept = _REUSE[key]
        return None if kept is None else _copy_bins(kept)


def _bins_on_roll(
    t_other: np.ndarray, t: np.ndarray, roll: np.ndarray, v: np.ndarray
) -> tuple[np.ndarray, np.ndarray]:
    """Rolling-clock bin of samples taken on another clock, and whether the
    car was moving there: ``(bin, moving)``; samples outside the kinematics'
    time span get bin -1."""
    inside = (t_other >= t[0]) & (t_other <= t[-1])
    b = np.full(t_other.shape, -1, dtype=int)
    b[inside] = np.floor(np.interp(t_other[inside], t, roll)).astype(int)
    moving = np.zeros(t_other.shape, dtype=bool)
    moving[inside] = np.interp(t_other[inside], t, np.nan_to_num(v, nan=0.0)) > MOVING_SPEED_MS
    return b, moving


def _bin_stint(
    ss: SessionSeries,
    lap_nums: list[int],
    heat: HeatInput = DEFAULT_HEAT_INPUT,
    car: str = "",
    geometry: CarGeometry | None = None,
    load_exp: float = 0.0,
    long_split: bool = False,
) -> dict[str, Any] | None:
    """1 Hz bins on the rolling clock for the given laps of one stint.

    The clock is the validated kinematics' (``ss.kin``, the IMU rate when
    the IMU passed): ``heat`` picks the heat-input form and ``q`` is
    evaluated per sample before binning so a nonlinear slip activation sees
    the native-rate g, as are the non-negative acceleration parts. TPMS
    pressures and IR temperatures keep their own clocks and are mapped onto
    the same rolling second. With a ``geometry`` and ``load_exp > 0`` the
    per-corner input ``q_i = (W_i/W_i,static)^p · q`` is binned too
    (``"q4"``). ``"valid"`` is False for the seconds whose heat input is
    unknown: the car was moving through a window the sensor verdict
    discarded (kinematics rows with source ``discard``)."""
    kin = ss.kin
    cols = [c for c in ("t_session_s", "lap_num", "speed_ms") if c in kin.columns]
    clock = _stint_clock(kin[cols].reset_index(drop=True), ss.tpms, ss.surf, lap_nums)
    if clock is None:
        return None
    lat = kin["lat_g"].to_numpy(dtype=float)
    lng = kin["long_g"].to_numpy(dtype=float)
    gone = kin["lat_source"].to_numpy() == "discard" if "lat_source" in kin.columns else None
    return _bin_on_clock(clock, lat, lng, gone, heat, car, geometry, load_exp, long_split)


def _stint_clock(
    kin: pd.DataFrame,
    tpms: pd.DataFrame | None,
    surf: pd.DataFrame | None,
    lap_nums: list[int],
) -> dict[str, Any] | None:
    """What of :func:`_bin_stint` no track enters: the stint's rows of the
    kinematics' clock (``kin``: ``t_session_s``, ``lap_num`` and, when it
    has one, ``speed_ms``; row ``i`` is the kinematics' row ``i``) in time
    order (``"rows"``), the rolling clock and its bins, and the TPMS and IR
    binned on it: of the session's own files alone, the same on any track.
    None where the stint has too few rows or seconds."""
    # The clock and g² span every lap from the first to the last fitted one (a lap
    # the usability filters dropped mid-stint still heats the tire and advances the
    # clock); observations are scored only in the fitted laps.
    lo, hi = min(lap_nums), max(lap_nums)
    sub = kin[(kin["lap_num"] >= lo) & (kin["lap_num"] <= hi)].sort_values("t_session_s")
    if len(sub) < 10:
        return None
    rows = sub.index.to_numpy()
    t = sub["t_session_s"].to_numpy(dtype=float)
    lap = sub["lap_num"].to_numpy()
    dt = np.diff(t, prepend=t[0])
    dt = np.where((dt < 0) | (dt > 2.0), 0.0, dt)  # a recording gap, not a lap boundary
    v = (
        sub["speed_ms"].to_numpy(dtype=float)
        if "speed_ms" in sub.columns
        else np.full(len(sub), 10.0)
    )
    moving = np.nan_to_num(v, nan=0.0) > MOVING_SPEED_MS
    roll = np.cumsum(np.where(moving, dt, 0.0))
    b = np.floor(roll).astype(int)
    n = int(b.max()) + 1
    if n < 2:
        return None
    cnt = np.bincount(b[moving], minlength=n).astype(float)
    # TPMS pressure on each corner's own clock, mapped onto the rolling second.
    press = np.full((n, 4), np.nan)
    if tpms is not None and len(tpms):
        tp = tpms
        tt = tp["t_session_s"].to_numpy(dtype=float)
        bt, moving_t = _bins_on_roll(tt, t, roll, v)
        in_fit = np.isin(tp["lap_num"].to_numpy(), lap_nums)
        for j, c in enumerate(CORNERS):
            col = f"tpms_press_{c}_bar"
            if col not in tp.columns:
                continue
            p = tp[col].to_numpy(dtype=float)
            ok = np.isfinite(p) & moving_t & in_fit & (bt >= 0) & (bt < n)
            s_ = np.bincount(bt[ok], weights=p[ok], minlength=n)
            k = np.bincount(bt[ok], minlength=n)
            press[:, j] = np.where(k > 0, s_ / np.maximum(k, 1), np.nan)
    lap_end = np.zeros(n, dtype=bool)
    for ln in np.unique(lap):
        m = lap == ln
        lap_end[int(b[m].max())] = True
    # IR tread temperature: mean and spread across the zones, sentinel-masked.
    # A corner's eight zones sit on two IR clocks (zones 1-4 and 5-8): each
    # row carries the zones of its own clock, the second averages both.
    surf_bin = np.full((n, 4), np.nan)
    zr = np.full((n, 4), np.nan)
    if surf is not None and len(surf):
        sf = surf
        ts_ = sf["t_session_s"].to_numpy(dtype=float)
        bs, moving_s = _bins_on_roll(ts_, t, roll, v)
        for j, c in enumerate(CORNERS):
            zcols = [
                f"surf_temp_{c}_ch{i}_c" for i in range(1, 9) if f"surf_temp_{c}_ch{i}_c" in sf
            ]
            if not zcols:
                continue
            z = sf[zcols].to_numpy(dtype=float)
            z = np.where((z > IR_VALID_C[0]) & (z < IR_VALID_C[1]), z, np.nan)
            with np.errstate(all="ignore"), warnings.catch_warnings():
                warnings.simplefilter("ignore", RuntimeWarning)  # all-NaN rows
                zmean = np.nanmean(z, axis=1)
                zrange = np.nanmax(z, axis=1) - np.nanmin(z, axis=1)
            ok = np.isfinite(zmean) & moving_s & (bs >= 0) & (bs < n)
            k = np.bincount(bs[ok], minlength=n)
            surf_bin[:, j] = np.where(
                k > 0,
                np.bincount(bs[ok], weights=zmean[ok], minlength=n) / np.maximum(k, 1),
                np.nan,
            )
            zr[:, j] = np.where(
                k > 0,
                np.bincount(bs[ok], weights=zrange[ok], minlength=n) / np.maximum(k, 1),
                np.nan,
            )
    return {
        "rows": rows,
        "v": v,
        "moving": moving,
        "b": b,
        "n": n,
        "cnt": cnt,
        "press": press,
        "lap_end": lap_end,
        "surf": surf_bin,
        "surf_zone_range": zr,
    }


def _clock_speed(clock: dict[str, Any]) -> np.ndarray:
    """The mean speed of each rolling second of a stint's clock
    (:func:`_stint_clock`), 0 where the car did not move: the ``"v"`` of
    :func:`_bin_on_clock`, which no track enters."""
    v, moving, b, n, cnt = (clock[k] for k in ("v", "moving", "b", "n", "cnt"))
    v_bin = np.bincount(b[moving], weights=np.nan_to_num(v[moving]), minlength=n) / np.maximum(
        cnt, 1
    )
    return np.asarray(np.where(cnt > 0, v_bin, 0.0))


def _bin_on_clock(
    clock: dict[str, Any],
    lat: np.ndarray,
    lng: np.ndarray,
    gone: np.ndarray | None,
    heat: HeatInput = DEFAULT_HEAT_INPUT,
    car: str = "",
    geometry: CarGeometry | None = None,
    load_exp: float = 0.0,
    long_split: bool = False,
) -> dict[str, Any]:
    """The rest of :func:`_bin_stint`, what a track enters: the heat input
    of the stint's rows (``clock``, :func:`_stint_clock`) from the
    kinematics' lateral and longitudinal g ``lat`` and ``lng`` and whether
    the sensor verdict discarded the row (``gone``; None: no verdict), all
    per row of the kinematics."""
    rows, v, moving, b = clock["rows"], clock["v"], clock["moving"], clock["b"]
    n, cnt = clock["n"], clock["cnt"]
    lat_s = lat[rows]
    lng_s = lng[rows]
    valid = np.ones(n, dtype=bool)
    if gone is not None:
        hole = gone[rows] & moving
        valid = np.bincount(b[hole], minlength=n) == 0
    g2 = heat.rate(lat_s, lng_s, v, car)
    q4 = None
    q4_drive = None
    q4_brake = None
    if geometry is not None and long_split:
        parts = [
            corner_heat_parts(
                lat_s,
                lng_s,
                v,
                c,
                geometry,
                heat.g_clip,
                speed_exp=heat.speed_exp,
                force_exp=heat.force_exp,
            )
            for c in CORNERS
        ]
        q4 = np.column_stack([p[0] for p in parts])
        q4_drive = np.column_stack([p[1] for p in parts])
        q4_brake = np.column_stack([p[2] for p in parts])
    elif geometry is not None and load_exp:
        cols = []
        for c in CORNERS:
            qc = corner_heat_rate(heat, lat_s, lng_s, v, car, c, geometry, load_exp)
            cols.append(qc)
        q4 = np.column_stack(cols)
    g2_bin = np.bincount(b[moving], weights=g2[moving], minlength=n) / np.maximum(cnt, 1)
    g2_bin = np.where(cnt > 0, g2_bin, 0.0)
    v_bin = _clock_speed(clock)

    def _bin4(x: np.ndarray | None) -> np.ndarray | None:
        if x is None:
            return None
        out = np.zeros((n, 4))
        for j in range(4):
            out[:, j] = np.bincount(b[moving], weights=x[moving, j], minlength=n) / np.maximum(
                cnt, 1
            )
        return np.where(cnt[:, None] > 0, out, 0.0)

    q4_bin = _bin4(q4)
    q4_drive_bin = _bin4(q4_drive)
    q4_brake_bin = _bin4(q4_brake)

    def _bin1(x: np.ndarray) -> np.ndarray:
        out = np.bincount(b[moving], weights=x[moving], minlength=n) / np.maximum(cnt, 1)
        return np.where(cnt > 0, out, 0.0)

    lat_c = np.clip(np.nan_to_num(lat_s, nan=0.0), -heat.g_clip, heat.g_clip)
    lng_c = np.clip(np.nan_to_num(lng_s, nan=0.0), -heat.g_clip, heat.g_clip)
    acc_parts = {
        "lat_pos": _bin1(np.maximum(lat_c, 0.0)),
        "lat_neg": _bin1(np.maximum(-lat_c, 0.0)),
        "long_pos": _bin1(np.maximum(lng_c, 0.0)),
        "long_neg": _bin1(np.maximum(-lng_c, 0.0)),
    }
    return {
        "g2": g2_bin,
        "v": v_bin,
        "valid": valid,
        "press": clock["press"].copy(),
        "lap_end": clock["lap_end"].copy(),
        "surf": clock["surf"].copy(),
        "surf_zone_range": clock["surf_zone_range"].copy(),
        "q4": q4_bin,
        "q4_drive": q4_drive_bin,
        "q4_brake": q4_brake_bin,
        **acc_parts,
    }


def build_stint_series(
    root: Path,
    laps_for_fit: pd.DataFrame,
    heat: HeatInput = DEFAULT_HEAT_INPUT,
    geometry: dict[str, CarGeometry] | None = None,
    load_exp: float = 0.0,
    long_split: bool = False,
) -> list[StintSeries]:
    """One :class:`StintSeries` per (session, stint) present in ``laps_for_fit``
    (which carries the anchors, T_eff, condition, car and track). With a
    ``geometry`` map and ``load_exp`` the per-corner load-transfer input is
    attached as ``q4``."""
    out: list[StintSeries] = []
    need = ["t_eff_c", "condition", "car", "track_canonical"] + [
        f"{p}_{c}" for c in CORNERS for p in ("t_anchor", "t_start", "p_start")
    ]
    for col in need:
        if col not in laps_for_fit.columns:
            raise ValueError(f"laps_for_fit lacks {col!r}; run the warmup_table prep first")
    for key, grp in laps_for_fit.groupby(["session_id", "stint_id"], sort=False):
        sid, stint = str(key[0]), int(grp["stint_id"].iloc[0])  # type: ignore[index]
        session = _SessionBins(root, sid)
        if not session.has_series():
            continue
        first = grp.iloc[0]
        if pd.isna(first["t_eff_c"]) or first["condition"] == "unknown":
            continue
        binned = session.bins(
            [int(x) for x in grp["lap_num"]],
            heat,
            str(first["car"]),
            (geometry or {}).get(str(first["car"])),
            load_exp,
            long_split,
        )
        if binned is None:
            continue
        n = len(binned["g2"])
        obs = np.full((n, 4), np.nan)
        anchor_idx = np.full(4, -1, dtype=int)
        t_start = np.full(4, np.nan)
        p_start = np.full(4, np.nan)
        roll_t = np.arange(n, dtype=float)
        valid = binned["valid"]
        has_hole = not bool(valid.all())
        seg_anchor = np.full((n, 4), -1, dtype=int) if has_hole else None
        for j, c in enumerate(CORNERS):
            t0, p0, ta = first[f"t_start_{c}"], first[f"p_start_{c}"], first[f"t_anchor_{c}"]
            if pd.isna(t0) or pd.isna(p0) or pd.isna(ta) or float(p0) <= 0.3:
                continue
            p = binned["press"][:, j]
            tg = (float(t0) + T_ZERO_C_TO_K) * (p + P_ATM_BAR) / (
                float(p0) + P_ATM_BAR
            ) - T_ZERO_C_TO_K
            scored = np.isfinite(p) & (roll_t >= float(ta)) & valid
            if seg_anchor is not None:
                scored, seg_anchor[:, j] = _segment_scored(scored, valid)
            if scored.sum() < MIN_SCORED_SECONDS:
                continue
            obs[:, j] = np.where(scored, tg, np.nan)
            anchor_idx[j] = int(np.argmax(scored))
            t_start[j] = float(t0)
            p_start[j] = float(p0)
        if (anchor_idx < 0).all():
            continue
        sun = sun_clear = float("nan")
        if "session_start_utc" in grp.columns and pd.notna(first["session_start_utc"]):
            from ..tire_etl.tracks import get_track
            from .solar import sun_index

            ti = get_track(str(first["track_canonical"]))
            if ti is not None:
                cloud = first["cloud_cover"] if "cloud_cover" in grp.columns else None
                sun = sun_index(
                    pd.Timestamp(first["session_start_utc"]).to_pydatetime(),
                    ti.lat,
                    ti.lon,
                    None if cloud is None or pd.isna(cloud) else float(cloud),
                )
                sun_clear = sun_index(
                    pd.Timestamp(first["session_start_utc"]).to_pydatetime(), ti.lat, ti.lon, None
                )
        out.append(
            StintSeries(
                session_id=str(sid),
                stint_id=int(stint),
                car=str(first["car"]),
                track=str(first["track_canonical"]),
                condition=str(first["condition"]),
                t_eff_c=float(first["t_eff_c"]),
                t_air_c=float(first["t_air_c"]) if "t_air_c" in grp.columns else float("nan"),
                t_road_c=float(first["t_road_c"]) if "t_road_c" in grp.columns else float("nan"),
                sun=sun,
                sun_clear=sun_clear,
                g2=binned["g2"],
                v=binned["v"],
                surf=binned["surf"],
                surf_zone_range=binned["surf_zone_range"],
                q4=binned["q4"],
                q4_drive=binned["q4_drive"],
                q4_brake=binned["q4_brake"],
                lap_lo=int(min(int(x) for x in grp["lap_num"])),
                lat_pos=binned["lat_pos"],
                lat_neg=binned["lat_neg"],
                long_pos=binned["long_pos"],
                long_neg=binned["long_neg"],
                obs=obs,
                anchor_idx=anchor_idx,
                t_start=t_start,
                p_start=p_start,
                n_laps=int(len(grp)),
                lap_ends=binned["lap_end"],
                valid=valid if has_hole else None,
                seg_anchor=seg_anchor,
            )
        )
    return out


def _segment_scored(scored: np.ndarray, valid: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Split a corner's scored seconds at the holes in the heat input.

    ``valid`` is False where the heat input is unknown. The seconds before
    the first hole after the first scored one stay on the stint's pit-exit
    anchor (−1); each later stretch of valid seconds is anchored on its own
    first scored second, and dropped when it has fewer than
    :data:`MIN_SCORED_SECONDS` scored seconds (too short to say anything
    about the thermal model once its start is taken from the data). Returns
    ``(scored, seg_anchor)``.
    """
    scored = scored.copy()
    n = scored.size
    anchor = np.full(n, -1, dtype=int)
    if not scored.any():
        return scored, anchor
    first = int(np.argmax(scored))
    holes = np.flatnonzero(~valid)
    holes = holes[holes > first]
    if holes.size == 0:
        return scored, anchor
    # stretches of valid seconds after the first hole
    seg_id = np.cumsum(~valid)  # increases inside and after each hole
    after = np.arange(n) > holes[0]
    for sid in np.unique(seg_id[after & valid]):
        rows = np.flatnonzero((seg_id == sid) & valid & after)
        sc = rows[scored[rows]]
        if sc.size < MIN_SCORED_SECONDS:
            scored[rows] = False
            continue
        anchor[rows] = int(sc[0])
    return scored, anchor


def stint_log_pressure_ratio(s: StintSeries, mode: str) -> np.ndarray:
    """``log(P_abs(t) / P_REF_ABS_BAR)`` per (second, corner) for the
    pressure dependence of the heat input.

    ``"anchor"``: the stint's pit-exit absolute pressure, constant.
    ``"instant"``: the measured pressure at each second (from the observed
    gas temperature and the anchor), forward-filled over gaps.
    """
    n = len(s.g2)
    out = np.zeros((n, 4))
    for j in range(4):
        p0 = float(s.p_start[j])
        if not np.isfinite(p0):
            continue
        p_abs = np.full(n, p0 + P_ATM_BAR)
        if mode == "instant":
            t0 = float(s.t_start[j])
            pk = (p0 + P_ATM_BAR) * (s.obs[:, j] + T_ZERO_C_TO_K) / (t0 + T_ZERO_C_TO_K)
            fin = np.isfinite(pk)
            if fin.any():
                idx = np.where(fin, np.arange(n), -1)
                idx = np.maximum.accumulate(idx)
                p_abs = np.where(idx >= 0, pk[np.maximum(idx, 0)], p0 + P_ATM_BAR)
        out[:, j] = np.log(np.maximum(p_abs, 0.5) / P_REF_ABS_BAR)
    return out


def cooling_factor(v: np.ndarray, beta: float) -> np.ndarray:
    """``h(V) / h(V_ref)`` for forced convection ``h = h_0 + h_1·V``:
    ``(1 + β·V/V_ref) / (1 + β)``; ``β = 0`` is speed-independent cooling."""
    return np.asarray((1.0 + beta * np.asarray(v, dtype=float) / V_REF_MS) / (1.0 + beta))


def _sum_blocks(seg_start: np.ndarray) -> list[list[int]]:
    """Where the running sums of :meth:`_Design._integrate` restart.

    A row's temperature is a difference of running sums taken between the
    row and its segment's start, so the sums may restart anywhere no segment
    spans. Restarting there keeps each sum to the rows of one stint (or one
    stretch of it): a difference never comes from a sum that other stints
    grew, whose size would set the rounding error of every later row.

    Parameters
    ----------
    seg_start : np.ndarray
        ``(n, 4)`` int, the row each (row, corner) is integrated from
        (``_Design.seg_start``).

    Returns
    -------
    list of list of int
        Per corner, the block edges ``[0, e_1, …, n]``: rows ``e_k`` to
        ``e_{k+1} − 1`` are a block, the smallest such that every row and
        its segment's start lie in the same block. A stint always starts a
        block, since its segments never leave it.
    """
    n = seg_start.shape[0]
    rows = np.arange(n)
    edges = []
    for j in range(seg_start.shape[1]):
        lo = np.minimum(rows, seg_start[:, j])
        hi = np.maximum(rows, seg_start[:, j])
        # covered[r] > 0: some segment spans the step from row r to row r + 1
        covered = np.cumsum(np.bincount(lo, minlength=n + 1) - np.bincount(hi, minlength=n + 1))
        cuts = np.flatnonzero(covered[: max(n - 1, 0)] == 0) + 1
        edges.append([0, *cuts.tolist(), n])
    return edges


def _blockwise_cumsum(x: np.ndarray, blocks: list[list[int]]) -> np.ndarray:
    """Cumulative sum down each column of ``x``, restarted at every block.

    Parameters
    ----------
    x : np.ndarray
        ``(n, 4)`` float, the terms.
    blocks : list of list of int
        Per column, the block edges from :func:`_sum_blocks`.

    Returns
    -------
    np.ndarray
        ``(n, 4)``: in each block, ``np.cumsum`` of that block's terms
        alone, so a block's sums do not depend on the rows outside it.
    """
    out = np.empty_like(x)
    for j, edges in enumerate(blocks):
        col, res = x[:, j], out[:, j]
        for s, e in zip(edges[:-1], edges[1:]):
            np.cumsum(col[s:e], out=res[s:e])
    return out


# ---------------------------------------------------------------- design + fit


class _Design:
    """Flattened arrays for a set of stints and the (car, condition) cells
    being fitted; other cells' parameters are held fixed."""

    def __init__(
        self,
        stints: list[StintSeries],
        cells: list[tuple[str, str]],
        fixed: dict[tuple[str, str, str], tuple[float, float]],
        p_mode: str | None = None,
        fixed_p_exp: float | None = None,
        cool_mode: str | None = None,
        fixed_cool_beta: float | None = None,
        v_corr: bool = False,
        fixed_kappa: dict[str, float] | None = None,
        share_a: bool | str = False,
        share_b: bool | str = False,
        drive_term: bool = False,
        brake_term: bool = False,
        fixed_drive: dict[str, float] | None = None,
        fixed_brake: dict[str, float] | None = None,
        share_model: bool = False,
        fixed_share: dict[str, ShareParams] | None = None,
        driven_by_car: dict[str, str] | None = None,
        share_fixed: dict[str, dict[str, float]] | None = None,
        share_tie_gc: bool = False,
        fixed_a: float | None = None,
        fixed_b: float | None = None,
        fixed_cool: dict[str, float] | None = None,
        fit_w_road: bool | str = False,
        fit_sun: bool | str = False,
    ):
        self.cells = cells
        self.fixed_a = fixed_a  # ablation: the gain is not a parameter
        self.fixed_b = fixed_b  # ablation: the cooling rate is not a parameter
        # cooling / sink parameters held at given values (rain cells reuse dry)
        self.fixed_cool: dict[str, float] = dict(fixed_cool or {})
        if fixed_cool_beta is not None:
            self.fixed_cool["m|v"] = fixed_cool_beta
        self.fit_w_road = fit_w_road
        self.fit_sun = fit_sun  # T_eff = T_air + c_sun·sun (shared, or per axle)
        self.fixed = fixed
        self.p_mode = p_mode
        self.fixed_p_exp = fixed_p_exp
        self.cool_mode = cool_mode
        self.fixed_cool_beta = fixed_cool_beta
        self.v_corr = v_corr
        self.fixed_kappa = dict(fixed_kappa or {})
        self.share_a = share_a
        self.share_b = share_b  # False | True (all corners) | "axle" (front / rear)
        self.drive_term = drive_term
        self.brake_term = brake_term
        self.fixed_drive = dict(fixed_drive or {})
        self.fixed_brake = dict(fixed_brake or {})
        self.share_model = share_model
        self.fixed_share = dict(fixed_share or {})
        self.driven_by_car = dict(driven_by_car or {})
        self.share_fixed = {
            c: dict(v) for c, v in (share_fixed or {}).items()
        }  # car -> {name: value}
        self.share_tie_gc = share_tie_gc
        q4s = []
        q4d = []
        q4b = []
        acc_parts: dict[str, list[np.ndarray]] = {
            k: [] for k in ("lat_pos", "lat_neg", "long_pos", "long_neg")
        }
        self.cars = sorted({s.car for s in stints})
        car_i = []
        v_anchor = []
        g2, teff, obs, seg_start, t0, cell_i, logp = [], [], [], [], [], [], []
        vv = []
        tair: list[np.ndarray] = []
        troad: list[np.ndarray] = []
        suns: list[np.ndarray] = []
        n0 = 0
        # (rows, corner, anchor rows): rows whose simulation starts from the
        # measured state at ``anchor rows`` instead of the pit-exit anchor.
        self.reanchors: list[tuple[np.ndarray, int, np.ndarray]] = []
        for s in stints:
            n = len(s.g2)
            ss = np.zeros((n, 4), dtype=int)
            tt = np.zeros((n, 4))
            for j in range(4):
                a_i = s.anchor_idx[j] if s.anchor_idx[j] >= 0 else 0
                ss[:, j] = n0 + a_i
                tt[:, j] = s.t_start[j] if np.isfinite(s.t_start[j]) else s.t_eff_c
                if s.seg_anchor is None or s.anchor_idx[j] < 0:
                    continue
                for a_seg in np.unique(s.seg_anchor[:, j]):
                    if a_seg < 0:
                        continue
                    rows = np.flatnonzero(s.seg_anchor[:, j] == a_seg)
                    sc = rows[np.isfinite(s.obs[rows, j])][:REANCHOR_SECONDS]
                    if sc.size == 0:
                        continue
                    ss[rows, j] = n0 + int(a_seg)
                    self.reanchors.append((n0 + rows, j, n0 + sc))
            g2.append(s.g2)
            q4s.append(s.q4 if s.q4 is not None else np.repeat(s.g2[:, None], 4, axis=1))
            q4d.append(s.q4_drive if s.q4_drive is not None else np.zeros((n, 4)))
            q4b.append(s.q4_brake if s.q4_brake is not None else np.zeros((n, 4)))
            for k in acc_parts:
                arr = getattr(s, k)
                acc_parts[k].append(arr if arr is not None else np.zeros(n))
            vv.append(s.v)
            teff.append(np.full(n, s.t_eff_c))
            tair.append(np.full(n, s.t_air_c))
            troad.append(np.full(n, s.t_road_c))
            suns.append(np.full(n, s.sun_clear if fit_sun == "clear" else s.sun))
            obs.append(s.obs)
            seg_start.append(ss)
            t0.append(tt)
            cell_i.append(np.full(n, self._cell_index(s.car, s.condition)))
            car_i.append(np.full(n, self.cars.index(s.car)))
            va = np.zeros((n, 4))
            for j in range(4):
                # the pit-exit anchor's speed for every row: a re-anchored
                # stretch starts from the *corrected* observation, which is
                # already on the pit-exit scale (see simulate)
                a_i = s.anchor_idx[j] if s.anchor_idx[j] >= 0 else 0
                va[:, j] = s.v[a_i]
            v_anchor.append(va)
            if p_mode is not None:
                logp.append(stint_log_pressure_ratio(s, p_mode))
            n0 += n
        self.g2 = np.concatenate(g2)
        self.q4 = np.concatenate(q4s)
        self.q4_drive = np.concatenate(q4d)
        self.q4_brake = np.concatenate(q4b)
        self.acc = {k: np.concatenate(v) for k, v in acc_parts.items()}
        self.v = np.concatenate(vv)
        self.car_idx = np.concatenate(car_i)
        self.v_anchor = np.concatenate(v_anchor)
        self.logp = np.concatenate(logp) if logp else None
        self.teff = np.concatenate(teff)
        self.tair = np.concatenate(tair)
        self.troad = np.concatenate(troad)
        self.sun = np.concatenate(suns)
        self.obs = np.concatenate(obs)
        self.seg_start = np.concatenate(seg_start)
        self.sum_blocks = _sum_blocks(self.seg_start)
        self.t0 = np.concatenate(t0)
        self.cell = np.concatenate(cell_i)
        self.fin = np.isfinite(self.obs)
        self.names: list[str] = []
        for car, cond in cells:
            a_car = "*" if share_a == "cars" else car
            if fixed_a is None:
                self.names += [
                    f"a|{a_car}|{c}|{cond}"
                    for c in (("*",) if share_a else CORNERS)
                    if f"a|{a_car}|{c}|{cond}" not in self.names
                ]
            b_car = "*" if self.share_b == "cars" else car
            if fixed_b is None:
                self.names += [
                    f"b|{b_car}|{c}|{cond}"
                    for c in self._b_keys()
                    if f"b|{b_car}|{c}|{cond}" not in self.names
                ]
        if p_mode is not None and fixed_p_exp is None:
            self.names.append("n|p")
        self.names += [nme for nme in self._cool_names() if nme not in self.fixed_cool]
        self.names += [nme for nme in self._sink_names() if nme not in self.fixed_cool]
        if v_corr:
            self.names += [f"k|{car}" for car in self.cars if car not in self.fixed_kappa]
        if drive_term:
            self.names += [f"d|{car}" for car in self.cars if car not in self.fixed_drive]
        if brake_term:
            self.names += [f"cb|{car}" for car in self.cars if car not in self.fixed_brake]
        if share_model:
            for car in self.cars:
                if car not in self.fixed_share:
                    self.names += [
                        f"sh|{car}|{nme}" for nme in SHARE_PARAM_NAMES if self._share_free(car, nme)
                    ]

    def _b_keys(self) -> tuple[str, ...]:
        if self.share_b in ("axle", "cars"):
            return ("f*", "r*")
        return ("*",) if self.share_b else CORNERS

    def _b_key(self, corner: str) -> str:
        if self.share_b in ("axle", "cars"):
            return corner[0] + "*"
        return "*" if self.share_b else corner

    def _cell_index(self, car: str, cond: str) -> int:
        try:
            return self.cells.index((car, cond))
        except ValueError:
            return -1

    def p_exp(self, x: np.ndarray) -> float:
        """The heat-input pressure exponent ``n`` (``q ∝ (P_ref / P)^n``)."""
        if self.p_mode is None:
            return 0.0
        if self.fixed_p_exp is not None:
            return self.fixed_p_exp
        return float(x[self.names.index("n|p")])  # linear, not log-scaled

    def kappa(self, x: np.ndarray) -> dict[str, float]:
        """Per-car speed-pressure constant κ (linear, not log-scaled)."""
        out = dict(self.fixed_kappa)
        if self.v_corr:
            for car in self.cars:
                if car not in out:
                    out[car] = float(x[self.names.index(f"k|{car}")])
        return out

    def _per_car_linear(
        self, x: np.ndarray, prefix: str, fixed: dict[str, float]
    ) -> dict[str, float]:
        out = dict(fixed)
        for car in self.cars:
            nme = f"{prefix}|{car}"
            if car not in out and nme in self.names:
                out[car] = float(x[self.names.index(nme)])
        return out

    def drive_coef(self, x: np.ndarray) -> dict[str, float]:
        """Per-car drive-slip heat coefficient ``d`` (0 when off)."""
        return (
            self._per_car_linear(x, "d", self.fixed_drive)
            if (self.drive_term or self.fixed_drive)
            else {}
        )

    def brake_coef(self, x: np.ndarray) -> dict[str, float]:
        """Per-car brake-power heat coefficient ``c_b`` (0 when off)."""
        return (
            self._per_car_linear(x, "cb", self.fixed_brake)
            if (self.brake_term or self.fixed_brake)
            else {}
        )

    def _share_free(self, car: str, nme: str) -> bool:
        """Whether a share parameter is fitted for this car (not fixed, not tied)."""
        if nme in self.share_fixed.get(car, {}) or nme in self.share_fixed.get("*", {}):
            return False
        if self.share_tie_gc and nme == "g_transfer_rear":
            return False
        return True

    def share_params(self, x: np.ndarray) -> dict[str, ShareParams]:
        """Per-car bounded force-share parameters (fitted, fixed or tied)."""
        out = dict(self.fixed_share)
        if self.share_model:
            for car in self.cars:
                if car in out:
                    continue
                vals: dict[str, float] = {}
                for nme in SHARE_PARAM_NAMES:
                    if self._share_free(car, nme):
                        vals[nme] = float(x[self.names.index(f"sh|{car}|{nme}")])
                    elif nme in self.share_fixed.get(car, {}):
                        vals[nme] = float(self.share_fixed[car][nme])
                    elif nme in self.share_fixed.get("*", {}):
                        vals[nme] = float(self.share_fixed["*"][nme])
                if self.share_tie_gc:
                    vals["g_transfer_rear"] = vals["g_transfer_front"]
                out[car] = ShareParams(driven=self.driven_by_car.get(car, "rear"), **vals)
        return out

    def heat_input(self, x: np.ndarray) -> np.ndarray:
        """``(n, 4)`` per-corner driving intensity including the fitted
        drive and brake terms (or the bounded force-share model)."""
        if self.share_model or self.fixed_share:
            sp = self.share_params(x)
            q = np.zeros((len(self.g2), 4))
            for ci, car in enumerate(self.cars):
                rows = self.car_idx == ci
                if not rows.any() or car not in sp:
                    continue
                for j, c in enumerate(CORNERS):
                    q[rows, j] = share_heat_rate(
                        sp[car],
                        self.acc["lat_pos"][rows],
                        self.acc["lat_neg"][rows],
                        self.acc["long_pos"][rows],
                        self.acc["long_neg"][rows],
                        self.v[rows],
                        c,
                    )
            return q
        q = self.q4
        d = self.drive_coef(x)
        cb = self.brake_coef(x)
        if d:
            q = (
                q
                + np.array([d.get(c, 0.0) for c in self.cars])[self.car_idx][:, None]
                * self.q4_drive
            )
        if cb:
            q = (
                q
                + np.array([cb.get(c, 0.0) for c in self.cars])[self.car_idx][:, None]
                * self.q4_brake
            )
        return np.asarray(q)

    def observed(self, x: np.ndarray) -> np.ndarray:
        """The gas temperature observations, corrected for the speed effect
        on the pressure reading when ``v_corr`` is on."""
        if not self.v_corr and not self.fixed_kappa:
            return self.obs
        kap = self.kappa(x)
        k = np.array([kap.get(c, 0.0) for c in self.cars])[self.car_idx]
        f = (1.0 + k[:, None] * self.v[:, None] ** 2) / (1.0 + k[:, None] * self.v_anchor**2)
        return np.asarray((self.obs + T_ZERO_C_TO_K) * f - T_ZERO_C_TO_K)

    def _cool_names(self) -> list[str]:
        if self.cool_mode is None:
            return []
        if self.cool_mode == "speed":
            return ["m|v"]
        if self.cool_mode == "speed_axle":
            return ["m|v|f*", "m|v|r*"]
        if self.cool_mode == "speed_car":
            return [f"m|v|{car}" for car in self.cars]
        if self.cool_mode == "power":
            return ["n|cool"]
        raise ValueError(self.cool_mode)

    def _cp(self, nme: str, x: np.ndarray) -> float:
        """A cooling / sink parameter: held value or fitted (carried linearly)."""
        if nme in self.fixed_cool:
            return float(self.fixed_cool[nme])
        return float(x[self.names.index(nme)])

    def _sink_names(self) -> list[str]:
        if self.fit_sun == "axle":
            return ["s|sun|f*", "s|sun|r*"]
        if self.fit_sun == "clear":
            return ["s|sunclear"]
        if self.fit_sun:
            return ["s|sun"]
        if self.fit_w_road == "axle":
            return ["w|road|f*", "w|road|r*"]
        if self.fit_w_road == "car":
            return [f"w|road|{car}" for car in self.cars]
        if self.fit_w_road:
            return ["w|road"]
        return [k for k in self.fixed_cool if k.startswith(("w|road", "s|sun"))]

    def cool_params(self, x: np.ndarray) -> dict[str, float]:
        """All cooling / sink parameters of this design by name."""
        out = {nme: self._cp(nme, x) for nme in self._cool_names()}
        out.update({nme: self._cp(nme, x) for nme in self._sink_names()})
        return out

    def cool_beta(self, x: np.ndarray) -> float:
        """The forced-convection slope ``β`` of the one-slope mode (0 otherwise)."""
        return self._cp("m|v", x) if self.cool_mode == "speed" else 0.0

    def sink(self, x: np.ndarray) -> np.ndarray:
        """``T_eff`` (rows × 4): the prepped blend, or the fitted-weight blend
        where both sinks are known (one weight, per axle or per car)."""
        names = self._sink_names()
        if not names:
            return np.repeat(self.teff[:, None], 4, axis=1)
        if names and names[0].startswith("s|sun"):
            if names in (["s|sun"], ["s|sunclear"]):
                c = np.full((len(self.teff), 4), self._cp(names[0], x))
            else:
                c = np.tile(
                    [self._cp("s|sun|f*", x)] * 2 + [self._cp("s|sun|r*", x)] * 2,
                    (len(self.teff), 1),
                )
            known = (np.isfinite(self.tair) & np.isfinite(self.sun))[:, None]
            return np.asarray(
                np.where(known, self.tair[:, None] + c * self.sun[:, None], self.teff[:, None])
            )
        if names == ["w|road"]:
            w = np.full((len(self.teff), 4), self._cp("w|road", x))
        elif "w|road|f*" in names:
            w = np.tile(
                [self._cp("w|road|f*", x)] * 2 + [self._cp("w|road|r*", x)] * 2, (len(self.teff), 1)
            )
        else:
            per_car = np.array([self._cp(f"w|road|{car}", x) for car in self.cars])[self.car_idx]
            w = np.repeat(per_car[:, None], 4, axis=1)
        known = (np.isfinite(self.tair) & np.isfinite(self.troad))[:, None]
        blend = self.tair[:, None] + w * (self.troad - self.tair)[:, None]
        return np.asarray(np.where(known, blend, self.teff[:, None]))

    def cooling_rates(self, x: np.ndarray, b: np.ndarray) -> np.ndarray:
        """``b`` (rows × 4) scaled by the speed-dependent convection factor
        of the active mode."""
        if self.cool_mode == "speed":
            return np.asarray(b * cooling_factor(self.v, self._cp("m|v", x))[:, None])
        if self.cool_mode == "speed_axle":
            out = b.copy()
            out[:, :2] *= cooling_factor(self.v, self._cp("m|v|f*", x))[:, None]
            out[:, 2:] *= cooling_factor(self.v, self._cp("m|v|r*", x))[:, None]
            return out
        if self.cool_mode == "speed_car":
            betas = np.array([self._cp(f"m|v|{car}", x) for car in self.cars])[self.car_idx]
            return np.asarray(b * cooling_factor(self.v, betas)[:, None])
        return b

    def unpack(self, x: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        p = dict(zip(self.names, np.exp(x)))
        n_cells = len(self.cells)
        a = np.zeros((n_cells, 4))
        b = np.zeros((n_cells, 4))
        for i, (car, cond) in enumerate(self.cells):
            for j, c in enumerate(CORNERS):
                a_car = "*" if self.share_a == "cars" else car
                a[i, j] = (
                    self.fixed_a
                    if self.fixed_a is not None
                    else p[f"a|{a_car}|{'*' if self.share_a else c}|{cond}"]
                )
                b_car = "*" if self.share_b == "cars" else car
                b[i, j] = (
                    self.fixed_b
                    if self.fixed_b is not None
                    else p[f"b|{b_car}|{self._b_key(c)}|{cond}"]
                )
        return a, b

    def simulate(self, x: np.ndarray) -> np.ndarray:
        a_t, b_t = self.unpack(x)
        rows = self.cell >= 0
        a = np.zeros((len(self.g2), 4))
        b = np.full((len(self.g2), 4), 1.0 / 600.0)
        a[rows] = a_t[self.cell[rows]]
        b[rows] = b_t[self.cell[rows]]
        b = self.cooling_rates(x, b)
        q = self.heat_input(x)
        if self.logp is not None:
            q = q * np.exp(-self.p_exp(x) * self.logp)
        teff = self.sink(x)
        t0 = self._start_temperatures(x)
        T = self._integrate(a, b, q, teff, t0)
        if self.cool_mode == "power":
            n = self._cp("n|cool", x)
            for _ in range(3):  # Picard: the gap sets the rate, the rate sets the gap
                T = self._integrate(a, b * cooling_power_factor(T, teff, n), q, teff, t0)
        return T

    def _start_temperatures(self, x: np.ndarray) -> np.ndarray:
        """Per (second, corner) the temperature its simulation starts from:
        the stint's pit-exit anchor, or — after a hole in the heat input —
        the mean observed gas temperature of the first scored seconds of the
        stretch (speed-corrected like every other observation)."""
        if not self.reanchors:
            return self.t0
        t0 = self.t0.copy()
        obs = self.observed(x)
        for rows, j, anchor_rows in self.reanchors:
            t0[rows, j] = float(np.mean(obs[anchor_rows, j]))
        return t0

    def _integrate(
        self,
        a: np.ndarray,
        b: np.ndarray,
        q: np.ndarray,
        teff: np.ndarray,
        t0: np.ndarray | None = None,
    ) -> np.ndarray:
        """Temperatures per (second, corner), the exact per-second update.

        Each (row, corner) is integrated from its segment's start
        (``seg_start``) through two running sums: of ``b``, and of the
        heat terms, which grow like ``exp(b · seconds since the segment's
        start)``. The sums restart at every block of :func:`_sum_blocks`
        (at least every stint), so a row's rounding error is set by its own
        stint's sums, not by every stint before it in the design.

        Parameters
        ----------
        a, b, q, teff : np.ndarray
            ``(n, 4)``: gain, cooling rate (1/s), heat input and sink
            temperature per (second, corner).
        t0 : np.ndarray, optional
            ``(n, 4)`` the temperature each row's segment starts from;
            ``self.t0`` when omitted.

        Returns
        -------
        np.ndarray
            ``(n, 4)`` the simulated temperatures.
        """
        S = _blockwise_cumsum(b, self.sum_blocks)
        S_prev = S - b
        d = np.exp(-b)
        teq = teff + a * q / b
        s_at = np.take_along_axis(S_prev, self.seg_start, 0)
        srel_next = S - s_at
        srel = S_prev - s_at
        G = np.exp(np.minimum(srel_next, 600.0)) * (1 - d) * teq
        CG = _blockwise_cumsum(G, self.sum_blocks)
        CG_prev = CG - G
        cg_at = np.take_along_axis(CG_prev, self.seg_start, 0)
        start = self.t0 if t0 is None else t0
        T: np.ndarray = np.exp(-srel) * (start + (CG_prev - cg_at))
        return T

    def residuals(self, x: np.ndarray) -> np.ndarray:
        T = self.simulate(x)
        r: np.ndarray = (T - self.observed(x))[self.fin & (self.cell >= 0)[:, None]]
        return r

    def bounds(
        self,
        b_lower: dict[tuple[str, str, str], float],
        warm: dict[str, float] | None = None,
    ) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        # The scale of ``a`` depends on the heat-input units (G² or G²·m/s):
        # start where a typical stint reaches ~25 K above T_eff in 400 s.
        q_typ = float(np.mean(self.g2[self.cell >= 0])) if (self.cell >= 0).any() else 1.0
        a0 = 25.0 / 400.0 / max(q_typ, 1e-9)
        x0, lo, hi = [], [], []
        for nme in self.names:
            kind = nme.split("|")[0]
            if kind == "a":
                x0.append(a0)
                lo.append(a0 * A_BOUNDS[0])
                hi.append(a0 * A_BOUNDS[1])
            elif kind == "b":
                _, car, corner, cond = nme.split("|")
                group = [c for c in CORNERS if corner in ("*", c) or corner == c[0] + "*"]
                lo_b = max(
                    1.0 / TAU_BOUNDS_S[1], max(b_lower.get((car, c, cond), 0.0) for c in group)
                )
                x0.append(max(1.0 / 400.0, lo_b * 1.05))
                lo.append(lo_b)
                hi.append(1.0 / TAU_BOUNDS_S[0])
        x0l, lol, hil = list(np.log(x0)), list(np.log(lo)), list(np.log(hi))
        if "n|p" in self.names:  # the exponent is carried linearly
            x0l.append(1.0)
            lol.append(P_EXP_BOUNDS[0])
            hil.append(P_EXP_BOUNDS[1])
        for nme in self.names:
            if nme.startswith("m|v"):
                x0l.append(1.0)
                lol.append(COOL_BETA_BOUNDS[0])
                hil.append(COOL_BETA_BOUNDS[1])
            elif nme == "n|cool":
                x0l.append(1.0)
                lol.append(COOL_EXP_BOUNDS[0])
                hil.append(COOL_EXP_BOUNDS[1])
            elif nme.startswith("w|road"):
                x0l.append(0.2)
                lol.append(W_ROAD_BOUNDS[0])
                hil.append(W_ROAD_BOUNDS[1])
            elif nme.startswith("s|sun"):  # K of sink offset at overhead clear sky
                x0l.append(5.0)
                lol.append(0.0)
                hil.append(60.0)
        for nme in self.names:
            if nme.startswith("k|"):
                x0l.append(2e-6)
                lol.append(KAPPA_BOUNDS[0])
                hil.append(KAPPA_BOUNDS[1])
            elif nme.startswith("d|") or nme.startswith("cb|"):
                x0l.append(0.5)
                lol.append(0.0)
                hil.append(20.0)
            elif nme.startswith("sh|"):
                key = nme.split("|")[2]
                x0l.append(SHARE_INIT[key])
                lol.append(SHARE_BOUNDS[key][0])
                hil.append(SHARE_BOUNDS[key][1])
        x0a, loa, hia = np.array(x0l), np.array(lol), np.array(hil)
        if warm:
            # Warm start (solver-space values by parameter name), clipped inside the bounds.
            for i, nme in enumerate(self.names):
                if nme in warm and np.isfinite(warm[nme]):
                    x0a[i] = float(np.clip(warm[nme], loa[i] + 1e-9, hia[i] - 1e-9))
        return x0a, loa, hia

    def jac_sparsity(self) -> Any:
        """Residual-by-parameter sparsity: a car's parameters touch only its
        own residuals, so grouped finite differences need one evaluation per
        parameter *slot* rather than per parameter.

        Returns
        -------
        scipy.sparse.csr_matrix
            ``(residuals, parameters)`` of ``int8`` ones, its column indices
            ascending in every row: a residual row holds the columns of its
            own car's parameters and of every parameter that names no car.
        """
        from scipy.sparse import csr_matrix  # type: ignore[import-untyped]

        mask = self.fin & (self.cell >= 0)[:, None]
        row_car = np.repeat(self.car_idx[:, None], 4, axis=1)[mask]
        n_res, n_par = row_car.size, len(self.names)
        col_car = np.full(n_par, -1)
        for j, nme in enumerate(self.names):
            parts = nme.split("|")
            if len(parts) > 1 and parts[1] in self.cars:
                col_car[j] = self.cars.index(parts[1])
        cols_of = [np.flatnonzero((col_car == ci) | (col_car < 0)) for ci in range(len(self.cars))]
        width = np.array([len(c) for c in cols_of] or [0], dtype=np.int64)
        per_row = width[row_car] if n_res else np.zeros(0, dtype=np.int64)
        indptr = np.zeros(n_res + 1, dtype=np.int64)
        np.cumsum(per_row, out=indptr[1:])
        index_type = np.int32 if indptr[-1] < np.iinfo(np.int32).max else np.int64
        indices = np.empty(int(indptr[-1]), dtype=index_type)
        for ci, cols in enumerate(cols_of):
            first = indptr[:-1][row_car == ci]
            for k, col in enumerate(cols):
                indices[first + k] = col
        data = np.ones(indices.size, dtype=np.int8)
        return csr_matrix(
            (data, indices, indptr.astype(index_type)), shape=(n_res, n_par), dtype=np.int8
        )


class _Kept:
    """The last few values made, by the bytes of what they were made from
    (the most recently used kept longest)."""

    def __init__(self, size: int) -> None:
        self.size = size
        self.items: OrderedDict[bytes, Any] = OrderedDict()

    def get(self, key: bytes, make: Callable[[], Any]) -> Any:
        """The value kept under ``key``, else ``make()`` kept under it."""
        if key in self.items:
            self.items.move_to_end(key)
            return self.items[key]
        value = make()
        self.items[key] = value
        if len(self.items) > self.size:
            self.items.popitem(last=False)
        return value


class _StagedResiduals:
    """:meth:`_Design.residuals` made in stages, each kept while the
    parameters it reads are unchanged to the last bit.

    A finite-difference sweep moves one or two kinds of parameter at a
    time, so most of a residual evaluation is what the last one made. The
    stages and what they read:

    * the cooling rates' part of :meth:`_Design._integrate` (``b``,
      ``exp(min(srel_next, 600))·(1 − exp(−b))`` and ``exp(−srel)``): the
      ``b|`` parameters;
    * the heat input (:meth:`_Design.heat_input`): the ``sh|`` parameters;
    * the observations and the start temperatures read off them
      (:meth:`_Design.observed`, :meth:`_Design._start_temperatures`): the
      ``k|`` parameters;
    * the summed heat (``CG_prev − cg_at``): the ``a|``, ``b|`` and ``sh|``
      parameters.

    Every stage is made by the statements of :meth:`_Design.simulate`,
    :meth:`_Design._integrate` and :meth:`_Design.residuals` in their order
    of arithmetic, on arrays of the same shape and layout, so every residual
    vector is the same to the last bit. Only the designs :meth:`applies`
    to are staged.

    Parameters
    ----------
    d : _Design
        The design whose residuals these are.
    """

    KINDS = ("a", "b", "k", "sh")

    def __init__(self, d: _Design) -> None:
        self.d = d
        kinds = [nme.split("|")[0] for nme in d.names]
        self.at = {
            k: np.array([j for j, v in enumerate(kinds) if v == k], dtype=int) for k in self.KINDS
        }
        self.rows = d.cell >= 0
        self.cell_rows = d.cell[self.rows]
        self.teff = np.repeat(d.teff[:, None], 4, axis=1)  # _Design.sink without a sink parameter
        self.mask = d.fin & (d.cell >= 0)[:, None]
        # the point and the two axles' steps of a sweep
        self.cooling = _Kept(3)
        self.heat = _Kept(2)
        self.observations = _Kept(2)
        self.summed = _Kept(4)
        self.last: tuple[bytes, np.ndarray] | None = None

    @staticmethod
    def applies(d: _Design) -> bool:
        """Whether every stage reads only the parameters it is kept by: no
        pressure exponent, no cooling or sink parameter, and no parameter
        but gains, cooling rates, κ and the share model's."""
        kinds = {nme.split("|")[0] for nme in d.names}
        return (
            d.logp is None
            and d.cool_mode is None
            and not d._sink_names()
            and kinds <= set(_StagedResiduals.KINDS)
        )

    def _part(self, x: np.ndarray, kind: str) -> bytes:
        return bytes(x[self.at[kind]].tobytes())

    def _gains_and_rates(self, x: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        d = self.d
        a_t, b_t = d.unpack(x)
        a = np.zeros((len(d.g2), 4))
        b = np.full((len(d.g2), 4), 1.0 / 600.0)
        a[self.rows] = a_t[self.cell_rows]
        b[self.rows] = b_t[self.cell_rows]
        return a, b

    def _cooling(self, b: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        S = _blockwise_cumsum(b, self.d.sum_blocks)
        S_prev = S - b
        decay = np.exp(-b)
        s_at = np.take_along_axis(S_prev, self.d.seg_start, 0)
        srel_next = S - s_at
        srel = S_prev - s_at
        return b, np.exp(np.minimum(srel_next, 600.0)) * (1 - decay), np.exp(-srel)

    def _observations(self, x: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        d = self.d
        obs = d.observed(x)
        if not d.reanchors:
            return obs, d.t0
        t0 = d.t0.copy()
        for rows, j, anchor_rows in d.reanchors:
            t0[rows, j] = float(np.mean(obs[anchor_rows, j]))
        return obs, t0

    def _residuals(self, x: np.ndarray) -> np.ndarray:
        made: list[tuple[np.ndarray, np.ndarray]] = []

        def gains_and_rates() -> tuple[np.ndarray, np.ndarray]:
            if not made:
                made.append(self._gains_and_rates(x))
            return made[0]

        kb, kq = self._part(x, "b"), self._part(x, "sh")
        b, e_next, e_rel = self.cooling.get(kb, lambda: self._cooling(gains_and_rates()[1]))
        q = self.heat.get(kq, lambda: self.d.heat_input(x))
        obs, t0 = self.observations.get(self._part(x, "k"), lambda: self._observations(x))

        def summed() -> np.ndarray:
            a = gains_and_rates()[0]
            teq = self.teff + a * q / b
            G = e_next * teq
            CG = _blockwise_cumsum(G, self.d.sum_blocks)
            CG_prev = CG - G
            cg_at = np.take_along_axis(CG_prev, self.d.seg_start, 0)
            return np.asarray(CG_prev - cg_at)

        D = self.summed.get(self._part(x, "a") + kb + kq, summed)
        T = e_rel * (t0 + D)
        r: np.ndarray = (T - obs)[self.mask]
        return r

    def __call__(self, x: np.ndarray) -> np.ndarray:
        """The residuals at ``x`` (a copy: the caller may write into it).

        Parameters
        ----------
        x : numpy.ndarray
            The solver's parameter vector.

        Returns
        -------
        numpy.ndarray
            :meth:`_Design.residuals` of ``x``.
        """
        key = bytes(np.asarray(x).tobytes())
        if self.last is None or self.last[0] != key:
            self.last = (key, self._residuals(x))
        return self.last[1].copy()


class _GroupedDifferences:
    """The Jacobian :func:`scipy.optimize.least_squares` makes by grouped
    two-point differences from ``jac_sparsity``, written straight into the
    compressed rows scipy ends with.

    The steps are scipy's (``_compute_absolute_step``, then
    ``_adjust_scheme_to_bounds`` one-sided), the groups are scipy's
    (``group_columns`` of the same pattern), the perturbed points, the
    differences and the divisions are scipy's statements; what is left out
    is scipy's search of the pattern and its assembly of the matrix at every
    Jacobian. :meth:`of` gives None where scipy lacks these functions, and
    the caller then lets scipy difference; a test compares the two to the
    last bit.

    Parameters
    ----------
    fun : callable
        The residual function.
    pattern : scipy.sparse.csr_matrix
        The sparsity, its column indices ascending in every row.
    lo, hi : numpy.ndarray
        The bounds the solve is given.
    steps : tuple of callable
        scipy's ``_compute_absolute_step`` and ``_adjust_scheme_to_bounds``.
    groups : numpy.ndarray
        scipy's ``group_columns`` of ``pattern``.
    """

    def __init__(
        self,
        fun: Callable[[np.ndarray], np.ndarray],
        pattern: Any,
        lo: np.ndarray,
        hi: np.ndarray,
        steps: tuple[Callable[..., Any], Callable[..., Any]],
        groups: np.ndarray,
    ) -> None:
        self.fun = fun
        self.lo = np.asarray(lo, dtype=float)
        self.hi = np.asarray(hi, dtype=float)
        self.shape = pattern.shape
        self.indptr = pattern.indptr
        self.indices = pattern.indices
        self.steps = steps
        self.groups = np.asarray(groups)
        row = np.repeat(np.arange(self.shape[0]), np.diff(self.indptr))
        in_group = self.groups[self.indices]
        self.entries = []
        for g in range(int(self.groups.max()) + 1 if self.groups.size else 0):
            at = np.flatnonzero(in_group == g)
            self.entries.append((at, row[at], self.indices[at]))

    @classmethod
    def of(
        cls, fun: Callable[[np.ndarray], np.ndarray], pattern: Any, lo: np.ndarray, hi: np.ndarray
    ) -> _GroupedDifferences | None:
        """The Jacobian of ``fun`` on ``pattern``; None where scipy lacks
        the functions it is made with.

        Parameters
        ----------
        fun : callable
            The residual function.
        pattern : scipy.sparse.csr_matrix
            The sparsity (:meth:`_Design.jac_sparsity`).
        lo, hi : numpy.ndarray
            The bounds of the solve.

        Returns
        -------
        _GroupedDifferences or None
        """
        try:
            from scipy.optimize._numdiff import (  # type: ignore[import-untyped]
                _adjust_scheme_to_bounds,
                _compute_absolute_step,
                group_columns,
            )
        except ImportError:
            return None
        if not pattern.has_sorted_indices:
            return None
        return cls(
            fun,
            pattern,
            lo,
            hi,
            (_compute_absolute_step, _adjust_scheme_to_bounds),
            group_columns(pattern),
        )

    def __call__(self, x: np.ndarray) -> Any:
        """The Jacobian at ``x``.

        Parameters
        ----------
        x : numpy.ndarray
            The solver's parameter vector.

        Returns
        -------
        scipy.sparse.csr_matrix
            The differences on the pattern's entries.
        """
        from scipy.sparse import csr_matrix

        absolute_step, to_bounds = self.steps
        x0 = np.atleast_1d(np.asarray(x)).astype(np.float64)
        f0 = np.atleast_1d(self.fun(x0))
        h = absolute_step(None, x0, f0, "2-point")
        h, _ = to_bounds(x0, h, 1, "1-sided", self.lo, self.hi)
        data = np.empty(self.indices.size, dtype=np.result_type(x0, f0, np.float64))
        for g, (at, row, col) in enumerate(self.entries):
            e = np.equal(g, self.groups)
            dx = (x0 + h * e) - x0
            df = np.atleast_1d(self.fun(x0 + h * e)) - f0
            data[at] = df[row] / dx[col]
        return csr_matrix((data, self.indices.copy(), self.indptr.copy()), shape=self.shape)


def _solve(d: _Design, x0: np.ndarray, lo: np.ndarray, hi: np.ndarray, max_nfev: int) -> Any:
    """``least_squares`` of the design's residuals as :func:`fit_cells` has
    always called it (trf, ``x_scale="jac"``, lsmr, grouped two-point
    differences on :meth:`_Design.jac_sparsity`), with the residuals staged
    (:class:`_StagedResiduals`) and the Jacobian written straight into its
    compressed rows (:class:`_GroupedDifferences`): the same solve to the
    last bit.

    Parameters
    ----------
    d : _Design
        The design.
    x0, lo, hi : numpy.ndarray
        The start and the bounds.
    max_nfev : int
        The solver's budget of residual evaluations.

    Returns
    -------
    scipy.optimize.OptimizeResult
    """
    fun: Callable[[np.ndarray], np.ndarray] = (
        _StagedResiduals(d) if _StagedResiduals.applies(d) else d.residuals
    )
    pattern = d.jac_sparsity()
    common: dict[str, Any] = dict(
        bounds=(lo, hi), method="trf", x_scale="jac", max_nfev=max_nfev, tr_solver="lsmr"
    )
    jac = _GroupedDifferences.of(fun, pattern, lo, hi)
    if jac is None:
        return least_squares(fun, x0, jac_sparsity=pattern, **common)
    return least_squares(fun, x0, jac=jac, **common)


def _laps_with_holes(s: StintSeries, lap_idx: np.ndarray, n_laps: int) -> np.ndarray:
    """(n_laps,) True for the laps with a second of unknown heat input: their
    lap sums would be integrals with a hole in them."""
    if s.valid is None:
        return np.zeros(n_laps, dtype=bool)
    return np.asarray(np.bincount(lap_idx[~s.valid], minlength=n_laps) > 0)


def lap_heat_components(stints: list[StintSeries]) -> pd.DataFrame:
    """Per (session, stint, lap_num, corner): the lap sums of the three
    heat-input parts (``base``, ``drive``, ``brake``; see
    :func:`heat_input.corner_heat_parts`) and the lap's moving seconds.
    A corner-blind stint (no geometry) carries its ``g2`` as ``base``.
    The lap's driving intensity is ``(base + d·drive + c_b·brake) / seconds``."""
    rows = []
    for s in stints:
        lap_idx = np.cumsum(s.lap_ends) - s.lap_ends  # 0-based lap index per bin
        n_laps = int(lap_idx.max()) + 1 if len(lap_idx) else 0
        seconds = np.bincount(lap_idx, minlength=n_laps).astype(float)
        holed = _laps_with_holes(s, lap_idx, n_laps)
        for j, c in enumerate(CORNERS):
            base = s.q4[:, j] if s.q4 is not None else s.g2
            drive = s.q4_drive[:, j] if s.q4_drive is not None else np.zeros_like(base)
            brake = s.q4_brake[:, j] if s.q4_brake is not None else np.zeros_like(base)
            b_sum = np.bincount(lap_idx, weights=base, minlength=n_laps)
            d_sum = np.bincount(lap_idx, weights=drive, minlength=n_laps)
            k_sum = np.bincount(lap_idx, weights=brake, minlength=n_laps)
            for k in range(n_laps):
                if holed[k]:
                    continue
                rows.append(
                    {
                        "session_id": s.session_id,
                        "stint_id": s.stint_id,
                        "lap_num": s.lap_lo + k,
                        "corner": c,
                        "base": float(b_sum[k]),
                        "drive": float(d_sum[k]),
                        "brake": float(k_sum[k]),
                        "seconds": float(seconds[k]),
                    }
                )
    return pd.DataFrame(
        rows,
        columns=[
            "session_id",
            "stint_id",
            "lap_num",
            "corner",
            "base",
            "drive",
            "brake",
            "seconds",
        ],
    )


def lap_heat_frame(
    components: pd.DataFrame,
    drive_by_car: dict[str, float],
    brake_by_car: dict[str, float],
    car_by_session: dict[str, str],
) -> pd.DataFrame:
    """Wide per-lap frame ``q_lap_{corner}`` (driving intensity per corner,
    units of the fit's q) from :func:`lap_heat_components`."""
    if components.empty:
        return pd.DataFrame(columns=["session_id", "stint_id", "lap_num"])
    df = components.copy()
    car = df["session_id"].map(car_by_session)
    d = car.map(drive_by_car).fillna(0.0).to_numpy(dtype=float)
    cb = car.map(brake_by_car).fillna(0.0).to_numpy(dtype=float)
    sec = df["seconds"].to_numpy(dtype=float)
    with np.errstate(invalid="ignore", divide="ignore"):
        df["q_lap"] = np.where(
            sec > 0,
            (df["base"] + d * df["drive"] + cb * df["brake"]) / np.maximum(sec, 1e-9),
            np.nan,
        )
    wide = df.pivot_table(
        index=["session_id", "stint_id", "lap_num"],
        columns="corner",
        values="q_lap",
        aggfunc="first",
    )
    wide.columns = [f"q_lap_{c}" for c in wide.columns]
    return wide.reset_index()


@dataclass
class PhysicalFit:
    """Result of :func:`fit_physical`: the schema-v5 production model."""

    tau: dict[tuple[str, str, str], Any]  # (car, corner, cond) -> FitParam seconds
    k: dict[tuple[str, str, str], Any]  # (car, corner, cond) -> FitParam K per unit q
    n_samples: dict[tuple[str, str, str], int]
    kappa: dict[str, float]
    share: dict[str, ShareParams]  # per car: g_transfer fitted (+ the car facts; efficiencies 1)
    facts: dict[str, CarFacts]
    lap_q: pd.DataFrame  # per (session, stint, lap_num): q_lap_{corner}
    cost_dry: float


def lap_heat_share(stints: list[StintSeries], share: dict[str, ShareParams]) -> pd.DataFrame:
    """Per (session, stint, lap_num): the mean per-corner driving intensity
    ``q_lap_{corner}`` (G·m/s) of each lap under the share model."""
    rows = []
    for s in stints:
        p = share.get(s.car)
        if p is None or s.lat_pos is None:
            continue
        lap_idx = np.cumsum(s.lap_ends) - s.lap_ends
        n_laps = int(lap_idx.max()) + 1 if len(lap_idx) else 0
        seconds = np.bincount(lap_idx, minlength=n_laps).astype(float)
        qs = {
            c: np.bincount(
                lap_idx,
                weights=share_heat_rate(
                    p, s.lat_pos, s.lat_neg, s.long_pos, s.long_neg, s.v, c  # type: ignore[arg-type]
                ),
                minlength=n_laps,
            )
            for c in CORNERS
        }
        holed = _laps_with_holes(s, lap_idx, n_laps)
        for k in range(n_laps):
            if seconds[k] <= 0 or holed[k]:
                continue
            rows.append(
                {
                    "session_id": s.session_id,
                    "stint_id": s.stint_id,
                    "lap_num": s.lap_lo + k,
                    **{f"q_lap_{c}": float(qs[c][k] / seconds[k]) for c in CORNERS},
                }
            )
    cols = ["session_id", "stint_id", "lap_num"] + [f"q_lap_{c}" for c in CORNERS]
    return pd.DataFrame(rows, columns=cols)


def fit_physical(
    root: Path,
    laps_for_fit: pd.DataFrame,
    *,
    facts: dict[str, CarFacts] | None = None,
) -> PhysicalFit:
    """The production fit (schema v5): ``q_i = V·|F_i|`` with the corner's
    force from bounded shares of the car's accelerations (one lateral
    transfer scale ``g_transfer`` fitted per car; weight split and brake
    bias from :data:`CAR_FACTS`; braking and drive force heat exactly like
    cornering force — the efficiencies are 1, not fitted: the ablation of
    2026-10-09 showed fitted efficiencies absorb circuit-specific braking
    and predict worse on an unseen circuit), one gain per (car, condition),
    cooling per (car, axle, condition), the speed-pressure constant κ per
    car, and **no track constants**."""
    from .warmup_table import FitParam

    facts_all = dict(CAR_FACTS)
    facts_all.update(facts or {})
    stints = build_stint_series(root, laps_for_fit, PHYSICAL_HEAT_INPUT)
    if not stints:
        return PhysicalFit({}, {}, {}, {}, {}, {}, pd.DataFrame(), 0.0)
    cars = sorted({s.car for s in stints})
    used = {car: facts_all.get(car, DEFAULT_CAR_FACTS) for car in cars}
    share_fixed = {
        car: {
            "p_f": f.p_f,
            "beta0": f.beta0,
            "beta1": 0.0,
            "g_x_transfer": float("inf"),
            "eps_drive": 1.0,
            "eps_brake": 1.0,
        }
        for car, f in used.items()
    }
    cf = fit_cells(
        stints,
        v_corr=True,
        share_a=True,
        share_b="axle",
        share_model=True,
        share_fixed=share_fixed,
        share_tie_gc=True,
        driven_by_car={car: f.driven for car, f in used.items()},
    )
    scored: dict[tuple[str, str, str], int] = {}
    for s in stints:
        for j, c in enumerate(CORNERS):
            if s.anchor_idx[j] >= 0:
                scored[(s.car, c, s.condition)] = scored.get((s.car, c, s.condition), 0) + s.n_laps
    tau: dict[tuple[str, str, str], Any] = {}
    k: dict[tuple[str, str, str], Any] = {}
    for (car, c, cond), (a_v, b_v) in cf.ab.items():
        n = scored.get((car, c, cond), 0)
        tau[(car, c, cond)] = FitParam(value=1.0 / b_v, stderr=0.0, n_samples=n)
        k[(car, c, cond)] = FitParam(value=a_v / b_v, stderr=0.0, n_samples=n)
    logger.info(
        "physical fit: %d stints, kappa %s, shares %s",
        len(stints),
        cf.kappa,
        {c: round(p.g_transfer_front, 2) for c, p in cf.share.items()},
    )
    return PhysicalFit(
        tau=tau,
        k=k,
        n_samples=scored,
        kappa=dict(cf.kappa),
        share=dict(cf.share),
        facts=used,
        lap_q=lap_heat_share(stints, cf.share),
        cost_dry=cf.cost_dry,
    )


def stint_speed_terms(root: Path, laps_for_fit: pd.DataFrame) -> pd.DataFrame:
    """Per (session, stint, lap_num): the speed over the lap's last rolling
    second (``speed_end_ms``, where ``tpms_press_{c}_end`` is read) and per
    corner the speed at the stint anchor (``speed_anchor_{c}_ms``), for the
    speed-pressure correction of lap-level observables."""
    rows = []
    for key, grp in laps_for_fit.groupby(["session_id", "stint_id"], sort=False):
        sid, stint = str(key[0]), int(grp["stint_id"].iloc[0])  # type: ignore[index]
        session = _SessionBins(root, sid)
        if not session.has_series():
            continue
        lap_nums = [int(x) for x in grp["lap_num"]]
        binned = session.speeds(lap_nums)
        if binned is None:
            continue
        v = binned["v"]
        ends = np.flatnonzero(binned["lap_end"])
        lo = min(lap_nums)
        first = grp.iloc[0]
        anchors = {}
        for c in CORNERS:
            ta = first.get(f"t_anchor_{c}")
            if ta is None or pd.isna(ta):
                anchors[c] = np.nan
            else:
                i = min(max(int(np.ceil(float(ta))), 0), len(v) - 1)
                anchors[c] = float(v[i])
        for k, e in enumerate(ends):
            rows.append(
                {
                    "session_id": sid,
                    "stint_id": stint,
                    "lap_num": lo + k,
                    "speed_end_ms": float(v[e]),
                    **{f"speed_anchor_{c}_ms": anchors[c] for c in CORNERS},
                }
            )
    cols = ["session_id", "stint_id", "lap_num", "speed_end_ms"] + [
        f"speed_anchor_{c}_ms" for c in CORNERS
    ]
    return pd.DataFrame(rows, columns=cols)


@dataclass
class CellFit:
    """Result of :func:`fit_cells`: per-(car, corner, condition) ``(a, b)`` and
    the per-car constants."""

    ab: dict[tuple[str, str, str], tuple[float, float]]
    cost_dry: float
    n_residuals_dry: int
    x_by_name: dict[str, float] = field(default_factory=dict)  # dry solution, for warm starts
    p_mode: str | None = None
    p_exp: float = 0.0
    cool_mode: str | None = None
    cool_beta: float = 0.0
    cool_params: dict[str, float] = field(default_factory=dict)  # all cooling/sink params
    w_road: float | None = None  # fitted sink weight, None when the prepped T_eff is used
    kappa: dict[str, float] = field(default_factory=dict)  # per car, 0 when not fitted
    drive: dict[str, float] = field(default_factory=dict)  # per car drive-slip heat coefficient
    brake: dict[str, float] = field(default_factory=dict)  # per car brake-power heat coefficient
    share: dict[str, ShareParams] = field(default_factory=dict)  # per car bounded force shares

    def params_for(self, car: str, corner: str, condition: str) -> tuple[float, float] | None:
        """``(a, b)`` for the cell, falling back along the condition chain."""
        for cond in _condition_chain(condition):
            ab = self.ab.get((car, corner, cond))
            if ab is not None:
                return ab
        return None


def _condition_chain(condition: str) -> tuple[str, ...]:
    if condition == "wet":
        return ("wet", "dry")
    return ("dry",)


def fit_cells(
    stints: list[StintSeries],
    *,
    p_mode: str | None = None,
    p_exp: float | None = None,
    cool_mode: str | None = None,
    cool_beta: float | None = None,
    v_corr: bool = False,
    kappa: dict[str, float] | None = None,
    share_a: bool | str = False,
    share_b: bool | str = False,
    drive_term: bool = False,
    brake_term: bool = False,
    share_model: bool = False,
    driven_by_car: dict[str, str] | None = None,
    share_fixed: dict[str, dict[str, float]] | None = None,
    share_tie_gc: bool = False,
    warm: dict[str, float] | None = None,
    max_nfev: int = 300,
    conditions_shared: bool = False,
    fixed_a: float | None = None,
    fixed_b: float | None = None,
    fit_w_road: bool | str = False,
    fit_sun: bool | str = False,
    fixed_cool: dict[str, float] | None = None,
) -> CellFit:
    """Fit ``(a, b)`` per (car, corner, condition) on the given stints (dry
    first; rain cells after with ``b_rain ≥ b_dry`` and the per-car
    constants held).

    ``p_mode`` enables the pressure dependence of the heat input,
    ``q ∝ (P_ref / P)^n`` with one global exponent ``n`` fitted with the dry
    cells (or fixed at ``p_exp``) and held for the rain cells.
    """
    if p_mode is not None and p_mode not in P_MODES:
        raise ValueError(f"p_mode must be one of {P_MODES}; got {p_mode!r}")
    if cool_mode is not None and cool_mode not in COOL_MODES:
        raise ValueError(f"cool_mode must be one of {COOL_MODES}; got {cool_mode!r}")
    if conditions_shared:
        # One (a, b) per car for every condition: fit everything as "dry".
        import dataclasses

        stints = [dataclasses.replace(s, condition="dry") for s in stints]
    sess_by_cell: dict[tuple[str, str], set[str]] = {}
    for s in stints:
        sess_by_cell.setdefault((s.car, s.condition), set()).add(s.session_id)
    dry_cells = sorted(c for c in sess_by_cell if c[1] == "dry")
    rain_cells = sorted(
        c for c in sess_by_cell if c[1] != "dry" and len(sess_by_cell[c]) >= MIN_RAIN_SESSIONS
    )
    fitted: dict[tuple[str, str, str], tuple[float, float]] = {}
    dry_stints = [s for s in stints if s.condition == "dry"]
    d1 = _Design(
        dry_stints,
        dry_cells,
        {},
        p_mode,
        p_exp,
        cool_mode,
        cool_beta,
        v_corr,
        kappa,
        share_a,
        share_b,
        drive_term,
        brake_term,
        None,
        None,
        share_model,
        None,
        driven_by_car,
        share_fixed,
        share_tie_gc,
        fixed_a=fixed_a,
        fixed_b=fixed_b,
        fit_w_road=fit_w_road,
        fit_sun=fit_sun,
        fixed_cool=fixed_cool,
    )
    x0, lo, hi = d1.bounds({}, warm)
    res = _solve(d1, x0, lo, hi, max_nfev)
    a, b = d1.unpack(res.x)
    x_by_name = dict(zip(d1.names, (float(v) for v in res.x)))
    n_p = d1.p_exp(res.x)
    beta = d1.cool_beta(res.x)
    cool_fixed = d1.cool_params(res.x)
    kap = d1.kappa(res.x)
    drive = d1.drive_coef(res.x)
    brake = d1.brake_coef(res.x)
    share_fit = d1.share_params(res.x)
    for i, (car, cond) in enumerate(dry_cells):
        for j, c in enumerate(CORNERS):
            fitted[(car, c, cond)] = (float(a[i, j]), float(b[i, j]))
    logger.info(
        "per-second fit (dry): %d stints, %d residuals, cost %.1f",
        len(dry_stints),
        res.fun.size,
        res.cost,
    )
    if rain_cells:
        rain_stints = [s for s in stints if (s.car, s.condition) in rain_cells]
        d2 = _Design(
            rain_stints,
            rain_cells,
            fitted,
            p_mode,
            n_p,
            cool_mode,
            beta,
            False,
            kap,
            share_a,
            share_b,
            False,
            False,
            drive,
            brake,
            False,
            share_fit,
            driven_by_car,
            fixed_a=fixed_a,
            fixed_b=fixed_b,
            fixed_cool=cool_fixed,
        )
        b_lower = {}
        for car, cond in rain_cells:
            for c in CORNERS:
                dry = fitted.get((car, c, "dry"))
                if dry is not None:
                    b_lower[(car, c, cond)] = dry[1]
        x0, lo, hi = d2.bounds(b_lower, warm)
        res2 = _solve(d2, x0, lo, hi, max_nfev)
        a2, b2 = d2.unpack(res2.x)
        for i, (car, cond) in enumerate(rain_cells):
            for j, c in enumerate(CORNERS):
                fitted[(car, c, cond)] = (float(a2[i, j]), float(b2[i, j]))
    return CellFit(
        ab=fitted,
        cost_dry=float(res.cost),
        n_residuals_dry=int(res.fun.size),
        x_by_name=x_by_name,
        p_mode=p_mode,
        p_exp=float(n_p),
        cool_mode=cool_mode,
        cool_beta=float(beta),
        cool_params=cool_fixed,
        w_road=cool_fixed.get("w|road"),
        kappa=kap,
        drive=drive,
        brake=brake,
        share=share_fit,
    )
