"""Inference: turn (track, car, lap, ambient, target hot pressures) → cold pressures.

Reads the JSON artifact written by :func:`build_warmup_table` and returns
per-corner :class:`Prediction` records. The entries (the typical heat,
lap time, out-lap and pace curve) are the simulated rows of the exact
cell (track, car, condition) and nothing else (:func:`cell_row`, #547): a
cell with none is no prediction (:class:`NoPrediction`). The car's fitted
constants keep their own fallback order (K[car, corner, condition] →
K[car, corner] → K[car] → prior; τ likewise), which is the fit.
"""

from __future__ import annotations

import json
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Iterable

from ..tire_etl.paths import default_dataset_root
from .energy_balance import (
    warmup_two_stage_c,
    P_ATM_BAR,
    T_ZERO_C_TO_K,
    gay_lussac_cold_pressure_bar,
    t_effective_c,
    t_road_proxy_c,
    warmup_curve_c,
)

CORNERS = ("fl", "fr", "rl", "rr")

#: The entry tables per raw car beside the pooled ones (#383,
#: ``warmup_table.RAW_CAR_ENTRIES``): the same rows, ``car`` the car the
#: session names, for each raw car ``car_aliases`` pools under another name.
RAW_CAR_TABLES = {
    "g2_typ_by_track_car_cond": "g2_typ_by_track_raw_car_cond",
    "lap_time_typ_by_track_car_cond": "lap_time_typ_by_track_raw_car_cond",
    "outlap_typ_by_track_car_cond": "outlap_typ_by_track_raw_car_cond",
}

#: Where an entry row's numbers come from (its ``source``, absent meaning
#: logged): ``sim`` is a lap simulated on a committed track, whose road bank
#: is processed from GSI's elevation tiles, so every prediction, which reads
#: only simulated rows, carries GSI's attribution (``data/lapsim/README.md``).
SIM = "sim"
LOGGED = "logged"

#: How a simulated pace curve answers the lap time a prediction is for
#: (``g2_vs_lap_time.support``; the lap simulation's ``pace`` statuses): ``ok``,
#: ``outside_support`` (answered, outside the car's logged range of pace
#: there) or ``no_solution`` (faster than the curve's fastest lap: answered
#: at it, the clamp).
PACE_OK = "ok"
PACE_OUTSIDE_SUPPORT = "outside_support"
PACE_NO_SOLUTION = "no_solution"


@dataclass(frozen=True)
class Prediction:
    corner: str
    cold_pressure_bar: float
    predicted_hot_temp_c: float
    target_hot_pressure_bar: float
    K_kelvin_per_g2: float
    tau_sec: float
    g2_typ: float
    lap_time_typ_s: float
    t_at_lap_n_s: float
    warmup_frac: float
    delta_t_inf_kelvin: float
    t_eff_c: float
    t_air_c: float
    t_road_c: float
    t_cold_c: float  # temperature the tire is at when you measure/set cold pressure
    t_start_c: float  # warmup-curve initial condition (== t_cold_c: the tire's temperature now)
    K_source_bucket: tuple[str, ...]
    K_from_prior: bool
    K_n_samples: int
    K_stderr: float
    tau_stderr: float
    # ---- Target-lap-time feature (schema v3); defaults preserve v2 behavior ----
    target_lap_time_s: float | None = None
    g2_scale: float = 1.0  # multiplier applied to g2_typ (1.0 when no target given)
    g2_pace_source: str | None = None  # "curve" | "exponent" | None (no target)
    # ---- Out-lap segment (v0.26): integrated first, from t_start_c ----
    outlap_time_s: float = 0.0
    outlap_g2: float = 0.0
    outlap_source: str | None = None
    t_after_outlap_c: float | None = None
    # ---- The simulated pace curve's status at the lap time (None: no curve) ----
    pace_status: str | None = None


def _load_model(dataset_root: Path | None) -> dict[str, Any]:
    root = Path(dataset_root) if dataset_root else default_dataset_root()
    artifact = root / "tire_model.json"
    if not artifact.exists():
        raise FileNotFoundError(
            f"No tire_model.json at {artifact}. Run `just tire-build-warmup-table` first."
        )
    with artifact.open() as f:
        model: dict[str, Any] = json.load(f)
    return model


DEFAULT_CONDITION = "dry"

#: The track states a prediction is asked for (the label of
#: :mod:`.wetness`: wet or dry, no third state).
TRACK_CONDITIONS = ("dry", "wet")

# Per-condition fallback order: when the requested condition has no fit,
# walk this list. Each list begins with the requested condition.
_CONDITION_FALLBACK = {
    "dry": ("dry",),
    "wet": ("wet", "dry"),  # no wet data: the dry entry
}


def _condition_chain(condition: str) -> tuple[str, ...]:
    return _CONDITION_FALLBACK.get(condition, (condition, "dry"))


def fitted_car(model: dict[str, Any], car: str) -> str:
    """The car the model's constants were fitted as: a raw car pooled
    under another name (``car_aliases``, e.g. KK-F → FJ) resolves to it,
    any other name passes through."""
    return str(model.get("car_aliases", {}).get(car, car))


class NoPrediction(LookupError):
    """No simulated entry answers the cell (track, car, condition): the
    calculators make no prediction there (#547). Every prediction reads
    the simulated rows of its exact cell and nothing else; a cell the
    simulation does not cover (a layout with no committed track, a car
    with no car model) is refused, not answered from logged laps."""

    def __init__(self, track: str, car: str, condition: str) -> None:
        self.track, self.car, self.condition = track, car, condition
        super().__init__(
            f"no prediction for {car} at {track} ({condition}): the simulation has no entry "
            "for this cell (no committed track or no car model)"
        )


def entry_table(model: dict[str, Any], table: str, car: str) -> str:
    """The table ``car``'s entries are in: its own raw-car table
    (:data:`RAW_CAR_TABLES`) for a car ``car_aliases`` pools under another
    name, else ``table``."""
    return RAW_CAR_TABLES[table] if fitted_car(model, car) != car else table


def _is_sim(row: dict[str, Any]) -> bool:
    return str(row.get("source") or LOGGED) == SIM


def cell_row(
    model: dict[str, Any], table: str, track: str, car: str, condition: str
) -> dict[str, Any] | None:
    """The simulated row of entry table ``table`` at the exact cell (track,
    ``car``, condition), in the car's own table (:func:`entry_table`); None
    where the simulation wrote none. The one lookup of every entry: no
    condition fallback, no average, no logged row."""
    rows: list[dict[str, Any]] = model.get(entry_table(model, table, car)) or []
    for r in rows:
        if (
            r["track_canonical"] == track
            and r["car"] == car
            and r["condition"] == condition
            and _is_sim(r)
        ):
            return r
    return None


def offered(model: dict[str, Any]) -> tuple[list[str], list[str]]:
    """What the calculators offer to pick: ``(tracks, cars)``, each track
    and each car with a simulated heat row (a raw car pooled under another
    name by its own name, #383; a pooled car such as the FJ has none)."""
    rows = [
        r
        for name in ("g2_typ_by_track_car_cond", RAW_CAR_TABLES["g2_typ_by_track_car_cond"])
        for r in model.get(name) or []
        if _is_sim(r)
    ]
    return (
        sorted({str(r["track_canonical"]) for r in rows}),
        sorted({str(r["car"]) for r in rows}),
    )


#: The entry tables a prediction reads: the heat (with its pace curve),
#: the lap time and the out-lap.
ENTRY_TABLES = (
    "g2_typ_by_track_car_cond",
    "lap_time_typ_by_track_car_cond",
    "outlap_typ_by_track_car_cond",
)


def has_prediction(model: dict[str, Any], track: str, car: str, condition: str) -> bool:
    """Does the simulation answer the cell: a simulated heat, lap time and
    out-lap row there?"""
    return all(cell_row(model, t, track, car, condition) is not None for t in ENTRY_TABLES)


def _row(model: dict[str, Any], table: str, track: str, car: str, condition: str) -> dict[str, Any]:
    """:func:`cell_row`, or :class:`NoPrediction`."""
    row = cell_row(model, table, track, car, condition)
    if row is None:
        raise NoPrediction(track, car, condition)
    return row


def _lookup_tau(
    model: dict[str, Any], car: str, corner: str, condition: str
) -> tuple[float, float, tuple[str, ...]]:
    """Return (τ_sec, stderr, source_bucket).

    Fallback walks the requested condition's neighbor chain, then (car, corner),
    then (car), then prior.
    """
    table = model["tau_sec_by_car_corner_cond"]
    for cond in _condition_chain(condition):
        for r in table:
            if r["car"] == car and r["corner"] == corner and r["condition"] == cond:
                return (
                    float(r["value_seconds"]),
                    float(r["stderr_seconds"]),
                    (car, corner, cond),
                )
    same_cc = [r for r in table if r["car"] == car and r["corner"] == corner]
    if same_cc:
        vals = [r["value_seconds"] for r in same_cc]
        return float(sum(vals) / len(vals)), 0.0, (car, corner)
    same_car = [r for r in table if r["car"] == car]
    if same_car:
        vals = [r["value_seconds"] for r in same_car]
        return float(sum(vals) / len(vals)), 0.0, (car,)
    return float(model["priors_when_no_fit"]["tau_sec_seconds"]), 0.0, ()


def _lookup_k(
    model: dict[str, Any], car: str, corner: str, condition: str
) -> tuple[float, float, int, bool, tuple[str, ...]]:
    """Return (K, stderr, n_samples, from_prior, source_bucket_tuple).

    Fallback chain (condition-aware):
      1. (car, corner, condition)
      2. (car, corner, "dry")
      3. (car, corner) — mean across whatever conditions exist
      4. (car) — mean across all (corner, condition)
      5. prior
    """
    table = model["K_buckets"]
    for cond in _condition_chain(condition):
        for r in table:
            k = r["key"]
            if k["car"] == car and k["corner"] == corner and k["condition"] == cond:
                return (
                    float(r["value_kelvin_per_g2"]),
                    float(r["stderr_kelvin_per_g2"]),
                    int(r["n_samples"]),
                    bool(r["from_prior"]),
                    (car, corner, cond),
                )
    same_cc = [r for r in table if r["key"]["car"] == car and r["key"]["corner"] == corner]
    if same_cc:
        vals = [r["value_kelvin_per_g2"] for r in same_cc]
        n = sum(int(r["n_samples"]) for r in same_cc)
        return float(sum(vals) / len(vals)), 0.0, n, False, (car, corner)
    same_car = [r for r in table if r["key"]["car"] == car]
    if same_car:
        vals = [r["value_kelvin_per_g2"] for r in same_car]
        n = sum(int(r["n_samples"]) for r in same_car)
        return float(sum(vals) / len(vals)), 0.0, n, False, (car,)
    prior_k = float(model["priors_when_no_fit"]["K_kelvin_per_g2"])
    return prior_k, 0.0, 0, True, ()


def _corner_value(entry: dict[str, Any], key: str, fallback_key: str, corner: str | None) -> float:
    """Schema v5 entries carry a per-corner dict next to the corner-blind value."""
    per = entry.get(key)
    if corner is not None and isinstance(per, dict) and corner in per:
        return float(per[corner])
    return float(entry[fallback_key])


def _lookup_g2(
    model: dict[str, Any], track: str, car: str, condition: str, corner: str | None = None
) -> float:
    """The typical heat input of the cell's simulated row: the corner's
    ``q_typ_by_corner`` when ``corner`` is given, else ``g2_typ``
    (:class:`NoPrediction` without a row)."""
    row = _row(model, "g2_typ_by_track_car_cond", track, car, condition)
    return _corner_value(row, "q_typ_by_corner", "g2_typ", corner)


#: The last element of a compound K's source tuple where the K is the car's
#: fitted K of the condition times the compound's multiplier
#: (:func:`_lookup_compound_k`, step 2).
CAR_K_X_MULTIPLIER = "car_k_x_multiplier"


def _compound_multiplier(model: dict[str, Any], car: str, compound: str) -> float:
    """The compound's fitted ratio to the car's base K
    (``K_compound_multipliers``); 1.0 where the model has none."""
    for r in model.get("K_compound_multipliers", []):
        if r["car"] == car and r["compound"] == compound:
            return float(r["multiplier"])
    return 1.0


def _lookup_compound_k(
    model: dict[str, Any], car: str, compound: str, corner: str, condition: str
) -> tuple[float, float, int, tuple[str, ...]] | None:
    """Compound-specific K, or None if unavailable (the caller keeps the
    car's K).

    Order:
      1. (car, compound, corner, condition), the compound's own K
      2. off the dry only: the car's fitted K bucket (car, corner, condition),
         not a prior, times the compound's multiplier (:func:`_compound_multiplier`),
         the decomposed form K_base × m; source
         ``(car, compound, corner, condition, "car_k_x_multiplier")``, the
         bucket's stderr and n_samples
      3. the compound's K down the rest of the condition chain (the dry)

    Returns (value, stderr, n_laps, source_bucket_tuple).
    """
    table = model.get("K_by_car_compound_corner_cond", [])
    chain = _condition_chain(condition)
    for cond in chain:
        for r in table:
            if (
                r["car"] == car
                and r["compound"] == compound
                and r["corner"] == corner
                and r["condition"] == cond
            ):
                return (
                    float(r["value_kelvin_per_g2"]),
                    float(r.get("stderr_kelvin_per_g2", 0.0)),
                    int(r.get("n_laps", 0)),
                    (car, compound, corner, cond),
                )
        if cond == chain[0] and cond != "dry":
            for b in model["K_buckets"]:
                k = b["key"]
                if (
                    k["car"] == car
                    and k["corner"] == corner
                    and k["condition"] == cond
                    and not b.get("from_prior", False)
                ):
                    return (
                        float(b["value_kelvin_per_g2"])
                        * _compound_multiplier(model, car, compound),
                        float(b["stderr_kelvin_per_g2"]),
                        int(b["n_samples"]),
                        (car, compound, corner, cond, CAR_K_X_MULTIPLIER),
                    )
    return None


def _interp_clamped(x: float, xs: list[float], ys: list[float]) -> float:
    """Piecewise-linear interpolation, clamped to the endpoints.

    Endpoint clamping is deliberate: beyond the fastest lap ever driven the
    curve has no support, so the prediction saturates at the fastest
    observed energy level rather than extrapolating. Must stay in lockstep
    with the C# and web-app implementations (pinned by the parity fixture).
    """
    if x <= xs[0]:
        return ys[0]
    if x >= xs[-1]:
        return ys[-1]
    for i in range(1, len(xs)):
        if x <= xs[i]:
            w = (x - xs[i - 1]) / (xs[i] - xs[i - 1])
            return ys[i - 1] + w * (ys[i] - ys[i - 1])
    return ys[-1]


def pace_scale(
    model: dict[str, Any],
    curve: dict[str, Any] | None,
    lap_time_typ_s: float,
    target_lap_time_s: float,
    corner: str | None = None,
) -> tuple[float, str]:
    """Multiplier on the typical heat input for a target lap time, along
    ``curve`` (a row's ``g2_vs_lap_time``). Returns (scale, source).

    Preferred: ratio along the simulated-lap curve (``curve``), the
    corner's own series when ``corner`` is given and the curve carries
    ``g2_by_corner``, else the corner-mean ``g2``; anchored at
    lap_time_typ_s so no-target and target==typical agree exactly.
    Without a curve: the physics exponent. Clamped either way.
    """
    pace_cfg = model.get("g2_lap_time_model", {})
    clamp = pace_cfg.get("multiplier_clamp", {})
    lo = float(clamp.get("min", 0.4))
    hi = float(clamp.get("max", 2.5))

    if isinstance(curve, dict):
        xs = [float(v) for v in curve["lap_time_s"]]
        series = curve["g2"]
        by_corner = curve.get("g2_by_corner")
        if corner is not None and isinstance(by_corner, dict) and corner in by_corner:
            series = by_corner[corner]
        ys = [float(v) for v in series]
        ref = _interp_clamped(lap_time_typ_s, xs, ys)
        if ref > 0:
            scale = _interp_clamped(target_lap_time_s, xs, ys) / ref
            return min(hi, max(lo, scale)), "curve"

    exponent = float(pace_cfg.get("default_exponent", 3.0))
    scale = (lap_time_typ_s / target_lap_time_s) ** exponent
    return min(hi, max(lo, scale)), "exponent"


def _g2_pace_scale(
    model: dict[str, Any],
    track: str,
    car: str,
    condition: str,
    lap_time_typ_s: float,
    target_lap_time_s: float,
    corner: str | None = None,
) -> tuple[float, str]:
    """:func:`pace_scale` along the pace curve of the cell's simulated row."""
    row = _row(model, "g2_typ_by_track_car_cond", track, car, condition)
    return pace_scale(model, row.get("g2_vs_lap_time"), lap_time_typ_s, target_lap_time_s, corner)


def _lookup_outlap(
    model: dict[str, Any], track: str, car: str, condition: str, corner: str | None = None
) -> tuple[float, float]:
    """The cell's simulated out-lap: ``(moving_s, q)``, the corner's own
    heat when ``corner`` is given (:class:`NoPrediction` without a row)."""
    row = _row(model, "outlap_typ_by_track_car_cond", track, car, condition)
    return (
        float(row["outlap_moving_s"]),
        _corner_value(row, "outlap_q_by_corner", "outlap_g2", corner),
    )


def _lookup_lap_time(model: dict[str, Any], track: str, car: str, condition: str) -> float:
    """The cell's simulated typical lap time, in seconds (:class:`NoPrediction`
    without a row)."""
    row = _row(model, "lap_time_typ_by_track_car_cond", track, car, condition)
    return float(row["lap_time_typ_s"])


def pace_status(
    model: dict[str, Any], track: str, car: str, condition: str, lap_time_s: float
) -> str | None:
    """How the cell's simulated pace curve answers ``lap_time_s`` (the
    target, else the typical lap time): ``no_solution`` under its fastest
    knot (answered there, the clamp), ``outside_support`` outside its
    ``support`` (the lap times of the car's logged range of use at the
    layout) or past its slowest knot, else ``ok``; ``None`` for a row
    without a curve. The lap simulation's ``SimSource.status`` in lap-time
    terms. Display only: no number depends on it."""
    row = _row(model, "g2_typ_by_track_car_cond", track, car, condition)
    curve = row.get("g2_vs_lap_time")
    if not isinstance(curve, dict):
        return None
    xs = [float(v) for v in curve["lap_time_s"]]
    t = float(lap_time_s)
    if not t >= xs[0]:
        return PACE_NO_SOLUTION
    support = curve.get("support") or {}
    lo, hi = support.get("lap_time_min_s"), support.get("lap_time_max_s")
    if lo is None or hi is None or t > xs[-1] or not float(lo) <= t <= float(hi):
        return PACE_OUTSIDE_SUPPORT
    return PACE_OK


def predict_cold_pressure(
    *,
    track: str,
    car: str,
    lap_within_stint: int,
    target_hot_pressure_bar: dict[str, float],
    ambient_temp_c: float,
    cold_tire_temp_c: float | None = None,
    track_condition: str = "dry",
    track_temp_c: float | None = None,
    cloud_cover_pct: float | None = None,
    g2_typ_override: float | None = None,
    lap_time_typ_override_s: float | None = None,
    target_lap_time_s: float | None = None,
    compound: str | None = None,
    include_outlap: bool = True,
    outlap_time_s: float | None = None,
    dataset_root: Path | None = None,
    _model: dict[str, Any] | None = None,
) -> dict[str, Prediction]:
    """Predict per-corner cold pressure for a target lap.

    ``lap_within_stint`` counts flying laps: N = 1 is the first full lap
    after the out-lap. The out-lap (pit exit to the first start/finish
    crossing) is integrated first, from ``cold_tire_temp_c``, using the
    cell's simulated out-lap rolling time and heat (``include_outlap``;
    ``outlap_time_s`` overrides the duration).

    The entries are the simulated rows of the exact cell (track, ``car``,
    condition); a cell without them raises :class:`NoPrediction`.

    Parameters
    ----------
    ambient_temp_c
        Air temperature for the upcoming session. Drives the T_road sun-proxy
        and the T_eff baseline used in the warmup curve.
    target_lap_time_s
        Optional pace target for the stint. When given, time-on-track uses
        it directly (``t = N * target_lap_time_s``) and ⟨g²⟩ is scaled by
        ``(lap_time_typ_s / target_lap_time_s) ** g2_lap_time_exponent``
        (clamped per the artifact's ``g2_lap_time_model.multiplier_clamp``)
        — running faster than the historical typical pace puts more energy
        into the tires, and vice versa. Omitted: v2 behavior.
    compound
        The tire on the car (canonical name, e.g. "A052", "RE-71RS") —
        every run has one compound on all four corners. When the artifact
        carries a fitted compound K for (car, compound, corner, condition)
        it replaces the pooled K; unknown compounds fall back to pooled.
    cold_tire_temp_c
        Optional temperature the tire is at right *now*, when you set the
        cold pressure and roll out. Defaults to ``ambient_temp_c`` when
        omitted. It is used twice, consistently: as the cold side of the
        Gay-Lussac inversion and as the initial condition of the warmup
        curve (``T(0) = T_start``). Tires still warm from the previous run
        reach their hot temperature sooner and end hotter; enter the TPMS
        reading from the pit lane to capture that.
    track_condition
        ``"dry"`` (default) or ``"wet"``: the track state the model is
        trained on (:mod:`.wetness`; wet is a film of water on the track,
        raining or just stopped). Picks the condition's own entries (no
        fallback) and its K and τ_sec (which fall back to ``"dry"`` per
        bucket when the condition has no fit). Anything else (``"damp"``,
        the third state of models before 2026-12-12, included) raises
        ``ValueError``.
    """
    model = _model if _model is not None else _load_model(dataset_root)

    # Alias-pooled cars (e.g. KK-F / KK-SII -> FJ): the constants are the
    # label the model was fitted with; the entries (heat, pace curve, lap
    # time, out-lap) are the simulated rows of the car asked for, at the
    # exact cell, and nothing else (#547).
    entry_car = car
    car = fitted_car(model, car)

    cond = str(track_condition or "dry").lower()
    if cond not in TRACK_CONDITIONS:
        raise ValueError(f"track_condition must be dry or wet; got {track_condition!r}")

    if not has_prediction(model, track, entry_car, cond):
        raise NoPrediction(track, entry_car, cond)
    lap_time_typ_s = _lookup_lap_time(model, track, entry_car, cond)
    if lap_time_typ_override_s is not None:
        lap_time_typ_s = float(lap_time_typ_override_s)
    w_road = float(model["energy_balance"]["w_road"])
    sun_factor = float(model["energy_balance"]["t_road_proxy"].get("sun_factor_default", 1.0))
    delta_sun_max_c = float(model["energy_balance"]["t_road_proxy"].get("delta_sun_max_c", 10.0))

    # T_road sourcing
    if track_temp_c is not None:
        t_road_c = float(track_temp_c)
    else:
        t_road_c = t_road_proxy_c(
            t_air_c=ambient_temp_c,
            cloud_cover_pct=cloud_cover_pct,
            sun_factor=sun_factor,
            delta_sun_max_c=delta_sun_max_c,
        )
    t_eff_c = t_effective_c(t_air_c=ambient_temp_c, t_road_c=t_road_c, w_road=w_road)

    # "What's the tire at right now?" — defaults to T_air (a rested tire
    # equilibrates to the air, not to the sun-warmed asphalt). Used both as
    # the Gay-Lussac cold side and as the warmup curve's initial condition.
    t_cold_c = float(cold_tire_temp_c) if cold_tire_temp_c is not None else ambient_temp_c
    t_start_c = t_cold_c

    # Target-lap-time feature: pace sets both time-on-track and tire energy.
    # The heat multiplier is per corner (the simulated lap's force shares
    # load the corners differently); the clock is shared.
    g2_pace_source: str | None = None
    lap_time_for_clock_s = lap_time_typ_s
    target: float | None = None
    if target_lap_time_s is not None:
        target = float(target_lap_time_s)
        if target <= 0:
            raise ValueError(f"target_lap_time_s must be > 0; got {target_lap_time_s!r}")
        lap_time_for_clock_s = target

    # Time at end of flying lap N (the out-lap is a separate segment)
    t_at_lap_n_s = float(lap_within_stint) * lap_time_for_clock_s

    if outlap_time_s is not None and float(outlap_time_s) < 0:
        raise ValueError(f"outlap_time_s must be >= 0; got {outlap_time_s!r}")

    status = pace_status(model, track, entry_car, cond, lap_time_for_clock_s)

    out: dict[str, Prediction] = {}
    for corner in CORNERS:
        if corner not in target_hot_pressure_bar:
            raise KeyError(f"target_hot_pressure_bar missing corner {corner!r}")
        target_hot = float(target_hot_pressure_bar[corner])
        # Driving intensity for this corner (schema v5: per corner; older
        # artifacts carry one value for all four), scaled by the pace target.
        g2_typ = _lookup_g2(model, track, entry_car, cond, corner)
        if g2_typ_override is not None:
            g2_typ = float(g2_typ_override)
        g2_scale = 1.0
        if target is not None:
            g2_scale, g2_pace_source = _g2_pace_scale(
                model, track, entry_car, cond, lap_time_typ_s, target, corner
            )
        g2_typ = g2_typ * g2_scale
        out_time_s = 0.0
        out_g2 = 0.0
        out_src: str | None = None
        if include_outlap:
            out_time_s, out_g2 = _lookup_outlap(model, track, entry_car, cond, corner)
            out_src = SIM
            if outlap_time_s is not None:
                out_time_s = float(outlap_time_s)
                out_src = SIM + "+override"
        K, K_stderr, K_n, K_from_prior, K_src = _lookup_k(model, car, corner, cond)
        if compound is not None:
            hit = _lookup_compound_k(model, car, compound, corner, cond)
            if hit is not None:
                K, K_stderr, K_n, K_src = hit[0], hit[1], hit[2], hit[3]
                K_from_prior = False
        tau_sec, tau_stderr, _tau_src = _lookup_tau(model, car, corner, cond)

        warmup_frac = 1.0 - math.exp(-t_at_lap_n_s / tau_sec) if tau_sec > 0 else 0.0
        delta_t_inf = K * g2_typ
        t_after_out_c, t_hot_c = warmup_two_stage_c(
            t_outlap_s=out_time_s,
            g2_outlap=out_g2,
            t_flying_s=t_at_lap_n_s,
            g2_flying=g2_typ,
            t_eff_c=t_eff_c,
            k_kelvin_per_g2=K,
            tau_sec=tau_sec,
            t_start_c=t_start_c,
        )
        cold = gay_lussac_cold_pressure_bar(
            target_hot_pressure_bar=target_hot,
            t_hot_c=t_hot_c,
            t_cold_c=t_cold_c,  # tire's actual current temp (default: T_air)
            p_atm_bar=P_ATM_BAR,
        )

        out[corner] = Prediction(
            corner=corner,
            cold_pressure_bar=cold,
            predicted_hot_temp_c=t_hot_c,
            target_hot_pressure_bar=target_hot,
            K_kelvin_per_g2=K,
            tau_sec=tau_sec,
            g2_typ=g2_typ,
            lap_time_typ_s=lap_time_typ_s,
            t_at_lap_n_s=t_at_lap_n_s,
            warmup_frac=warmup_frac,
            delta_t_inf_kelvin=delta_t_inf,
            t_eff_c=t_eff_c,
            t_air_c=ambient_temp_c,
            t_road_c=t_road_c,
            t_cold_c=t_cold_c,
            t_start_c=t_start_c,
            K_source_bucket=K_src,
            K_from_prior=K_from_prior,
            K_n_samples=K_n,
            K_stderr=K_stderr,
            tau_stderr=tau_stderr,
            target_lap_time_s=(float(target_lap_time_s) if target_lap_time_s is not None else None),
            g2_scale=g2_scale,
            g2_pace_source=g2_pace_source,
            outlap_time_s=out_time_s,
            outlap_g2=out_g2,
            outlap_source=out_src,
            t_after_outlap_c=t_after_out_c,
            pace_status=status,
        )
    return out


def predict_cold_pressure_symmetric(
    *,
    target_hot_pressure_bar: float,
    **kwargs: Any,
) -> dict[str, Prediction]:
    """Convenience: broadcast one hot-pressure target across all four corners."""
    per_corner = {c: float(target_hot_pressure_bar) for c in CORNERS}
    return predict_cold_pressure(target_hot_pressure_bar=per_corner, **kwargs)
