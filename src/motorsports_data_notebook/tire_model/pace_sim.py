"""Pace model: a faster (or slower) lap simulated per second through the
production heat equations.

The calculator's target lap time asks a counterfactual — *the same car on
the same circuit, lapping at a different pace*. This module answers it from
the logged laps themselves instead of a fitted pace→heat curve:

1. Take the bucket's reference laps (the ``N_REFERENCE_LAPS`` training laps
   nearest its typical lap time) as logged, sample by sample: speed ``V``,
   lateral g, longitudinal g, duration ``dt``.
2. Scale the whole lap uniformly to the target lap time with the speed
   multiplier ``m = T_lap / T_target``: ``V' = m·V``, ``lat' = m²·lat`` (same
   line, same corner radius, so lateral acceleration goes with speed
   squared), longitudinal g unchanged (braking and traction already at
   their limits), ``dt' = dt / m`` (the same piece of track at ``m`` times
   the speed). The lap time is then exactly ``T_lap / m``.
3. Push the rescaled samples through the schema-v5 per-corner heat
   equations (:func:`heat_input.share_heat_rate`: the car's fitted force
   shares, ``q_i = V·|F_i|``) and take each corner's lap-mean heat input
   relative to the unscaled lap.

The median over the reference laps of those per-corner ratios, on a grid of
lap times around the typical lap, is stored in the artifact as the bucket's
``g2_vs_lap_time`` curve (``g2`` = corner mean for consumers that predate
per-corner curves, ``g2_by_corner`` per corner). Nothing in it is fitted:
the only inputs are the logged laps and the heat model's own force shares.

Why uniform scaling: checked within sessions (fastest clean laps against the
session's median laps, observed per-corner heat ratio from the per-second
heat model; see :func:`fast_lap_check`), the uniform transform reproduces
the real fast laps' heat with no bias on all four corners. Scaling only the
corner-limited samples, or a dynamically consistent point-mass lap with
braking and traction held at the lap's limits, over-predicts the heat by
1–3 %: a median lap is not at those limits, and a faster lap gains speed
everywhere. A fitted lap-time exponent of 4 (the between-session optimum)
over-predicts by 4 %, so it was absorbing day effects, not pace.

Buckets without usable timeseries fall back to the physics exponent
``DEFAULT_EXPONENT`` (``q = |F|·V ∝ V³``).
"""

from __future__ import annotations

import logging
from dataclasses import dataclass, replace
from pathlib import Path
from typing import Any, Iterable, Sequence

import numpy as np
import pandas as pd
import pyarrow as pa

from .heat_input import DEFAULT_G_CLIP, ShareParams, share_heat_rate

logger = logging.getLogger(__name__)

CORNERS = ("fl", "fr", "rl", "rr")

#: Lap-time grid of the stored curve, as multiples of the bucket's typical lap.
GRID_FACTORS: tuple[float, ...] = tuple(float(x) for x in np.linspace(0.75, 1.5, 9))
#: Training laps nearest the typical lap time that are simulated per bucket.
N_REFERENCE_LAPS = 15
#: Fewer simulated laps than this and the bucket gets no curve (exponent fallback).
MIN_REFERENCE_LAPS = 5
#: Physics fallback for a bucket with no curve: heat ∝ V·|F| with F ∝ V².
DEFAULT_EXPONENT = 3.0
METHOD = "uniform_scaled_lap_shares"
#: Samples slower than this (pit lane, stops) carry no usable curvature.
MIN_SPEED_MS = 3.0

_TS_COLUMNS = ["lap_num", "t_lap_s", "speed_ms", "lat_g", "long_g"]


@dataclass(frozen=True)
class LapSamples:
    """One logged lap, sample by sample (time-ordered)."""

    dt_s: np.ndarray
    speed_ms: np.ndarray
    lat_g: np.ndarray
    long_g: np.ndarray
    #: The sensor the accelerations come from (``imu``, ``imu_swapped``,
    #: ``gps_channel``, ``gps_position``), ``mixed`` when the lap changes
    #: source part-way, empty when unknown.
    source: str = ""

    @property
    def lap_time_s(self) -> float:
        return float(self.dt_s.sum())


# One session's samples per dataset root, frame and track it is laid on, per
# process: the timeseries is immutable during a build / CV run and reading
# it is the expensive part. On a fold's own tracks (heat_frame.laid_on) a
# session's samples are kept in _SAMPLE_FOLD under those tracks' identities,
# and dropped when samples are first asked for on other tracks: one set of
# fold tracks at a time, never read on another.
_SAMPLE_CACHE: dict[tuple[str, str, str], dict[tuple[str, int], LapSamples]] = {}
_SAMPLE_FOLD: dict[str, Any] = {"tracks": None, "sessions": {}, "laps": {}}
# The same, lap by lap (:meth:`LapSamplesOf.want`): per session its laps'
# samples and the laps read.
_LAP_CACHE: dict[tuple[str, str, str], tuple[dict[tuple[str, int], LapSamples], set[int]]] = {}


def _session_samples(
    root: Path, session_id: str, frame: str, laps: set[int] | None = None
) -> dict[tuple[str, int], LapSamples]:
    """The samples of the session's laps (of ``laps`` alone when given: a
    lap's samples are of its own rows of the kinematics alone)."""
    from .heat_frame import (
        SENSOR,
        HeatFrameError,
        heat_track,
        is_laid_on,
        lay_heat,
        laid_rows,
        load_heat_kinematics,
        resolve,
    )

    from .statespace import _STORE, _session_inputs

    out: dict[tuple[str, int], LapSamples] = {}
    try:
        lay = None
        if _STORE["dir"] is not None and laps is not None and resolve(frame) != SENSOR:
            # on a fold's track: the session's own part kept for the run (no
            # inputs read again), laid once in the block, only these laps taken
            fold_track = heat_track(Path(root), session_id, frame)
            if is_laid_on(fold_track):
                from .lapsim.session_lay import session_lay

                def heat() -> Any:
                    return _session_inputs(str(root), session_id, frame).heat

                lay = session_lay(str(Path(root).resolve()), session_id, heat)
        if lay is not None:
            rows = None
            if lay.has_kin:
                assert fold_track is not None
                rows = laid_rows(str(root), session_id, fold_track, heat)
            if rows is None or "lap_num" not in lay.pace_kin.schema.names:
                kin = None
            else:
                from .lapsim.tyres_frame import with_laid

                mine = _of_laps(lay.pace_kin, laps)  # type: ignore[arg-type]
                kin = with_laid(lay.pace_kin.filter(pa.array(mine)), tuple(r[mine] for r in rows))
        elif _STORE["dir"] is not None:  # the session's own part read once a run
            got = _session_inputs(str(root), session_id, frame).heat
            track = (
                None
                if got.kin is None or got.frame == SENSOR
                else heat_track(Path(root), session_id, got.frame)
            )
            if laps is not None and got.frame != SENSOR and is_laid_on(track):
                # on a fold's track: laid once in the block, only these laps taken
                assert track is not None
                rows = laid_rows(str(root), session_id, track, lambda: got)
                if rows is None or "lap_num" not in got.kin.schema.names:
                    kin = None
                else:
                    from .lapsim.tyres_frame import with_laid

                    mine = _of_laps(got.kin, laps)
                    kin = with_laid(got.kin.filter(pa.array(mine)), tuple(r[mine] for r in rows))
            else:
                kin = got.kin if got.kin is None or got.frame == SENSOR else lay_heat(got, track)
        else:
            kin = load_heat_kinematics(Path(root), session_id, frame)
        if kin is None or not set(_TS_COLUMNS).issubset(kin.schema.names):
            return out
        if laps is not None and len(kin) and "lap_num" in kin.schema.names:
            kin = kin.filter(pa.array(_of_laps(kin, laps)))
        ts = kin.select(_TS_COLUMNS).to_pandas()
        lap_source: dict[int, str] = {}
        if "lat_source" in kin.schema.names:
            ts["_source"] = kin.column("lat_source").to_pandas().to_numpy()
            # a lap with a discarded sensor window has a hole in its g trace
            holed = set(ts.loc[ts["_source"] == "discard", "lap_num"].unique())
            ts = ts[~ts["lap_num"].isin(holed)]
            for lap_num, names in ts.groupby("lap_num")["_source"].unique().items():
                lap_source[int(lap_num)] = str(names[0]) if len(names) == 1 else "mixed"
    except HeatFrameError:
        raise
    except Exception:  # noqa: BLE001 — one unreadable file shouldn't kill the build
        logger.warning("pace model: failed to read %s — skipping", session_id)
        return out
    for lap_num, lap in ts.groupby("lap_num"):
        samples = _lap_samples(lap)
        if samples is not None:
            out[(session_id, int(lap_num))] = replace(
                samples, source=lap_source.get(int(lap_num), "")
            )
    return out


def _of_laps(kin: Any, laps: set[int]) -> np.ndarray:
    """Which rows of the kinematics ``kin`` are of ``laps``."""
    nums = np.asarray(kin.column("lap_num").to_numpy(zero_copy_only=False), dtype=float)
    return np.isin(nums, np.array(sorted(laps), dtype=float))


def load_lap_samples(root: Path) -> dict[tuple[str, int], LapSamples]:
    """Per-(session_id, lap_num) samples of every session's validated
    kinematics on the kinematics clock, in the heat frame in force
    (:func:`~.heat_frame.load_heat_kinematics`: speed and the lateral /
    longitudinal g, the tyres' frame by default, each session laid on the
    track in place for its layout), cached per frame and track. A dataset
    the frame cannot be built for at all is an error
    (:class:`~.heat_frame.HeatFrameError`), not a skipped file."""
    every = LapSamplesOf(root)
    out: dict[tuple[str, int], LapSamples] = {}
    for sid in every.sessions:
        out.update(every.of_session(sid))
    return out


class LapSamplesOf:
    """What :func:`load_lap_samples` returns, a session read only when one
    of its laps is asked for (:meth:`get`): a lap's samples are of its own
    session's kinematics alone, laid on the track in place for its layout,
    so they are the same read alone as read with every other session's."""

    def __init__(self, root: Path) -> None:
        from .heat_frame import SENSOR, current, laid_tracks

        self.root = Path(root)
        self.frame = current()
        self.rkey = str(self.root.resolve())
        self.over = laid_tracks() if self.frame != SENSOR else {}
        if self.over:
            from .lapsim.tyres_frame import track_identity

            ident = tuple(sorted((k, track_identity(v)) for k, v in self.over.items()))
            if _SAMPLE_FOLD["tracks"] != (self.rkey, self.frame, ident):
                _SAMPLE_FOLD.update(tracks=(self.rkey, self.frame, ident), sessions={}, laps={})
        self.sessions = [f.stem for f in sorted((self.root / "timeseries").glob("*/*.parquet"))]
        self._known = set(self.sessions)

    def of_session(self, sid: str) -> dict[tuple[str, int], LapSamples]:
        """Every lap's samples of the session ``sid``."""
        from .heat_frame import session_layout

        on_fold = bool(self.over) and session_layout(self.root, sid) in self.over
        store: dict[Any, dict[tuple[str, int], LapSamples]] = (
            _SAMPLE_FOLD["sessions"] if on_fold else _SAMPLE_CACHE
        )
        key = (self.rkey, self.frame, sid)
        if key not in store:
            store[key] = _session_samples(self.root, sid, self.frame)
        return store[key]

    def want(self, laps: Iterable[tuple[str, int]]) -> None:
        """Read the samples of ``laps`` (session, lap number), each session
        once for all of its laps asked; :meth:`get` then hands them out."""
        from .heat_frame import session_layout

        by_session: dict[str, set[int]] = {}
        for sid, num in laps:
            if str(sid) in self._known:
                by_session.setdefault(str(sid), set()).add(int(num))
        for sid, nums in sorted(by_session.items()):
            on_fold = bool(self.over) and session_layout(self.root, sid) in self.over
            store = _SAMPLE_FOLD["laps"] if on_fold else _LAP_CACHE
            key = (self.rkey, self.frame, sid)
            done = store.setdefault(key, ({}, set()))
            new = nums - done[1]
            if new:
                done[0].update(_session_samples(self.root, sid, self.frame, new))
                done[1].update(new)

    def get(self, lap: tuple[str, int]) -> LapSamples | None:
        """The samples of ``lap`` (session, lap number); None where it has
        none."""
        sid = str(lap[0])
        if sid not in self._known:
            return None
        self.want([lap])
        from .heat_frame import session_layout

        on_fold = bool(self.over) and session_layout(self.root, sid) in self.over
        store = _SAMPLE_FOLD["laps"] if on_fold else _LAP_CACHE
        return store[(self.rkey, self.frame, sid)][0].get((sid, int(lap[1])))


def _lap_samples(lap: pd.DataFrame) -> LapSamples | None:
    t = lap["t_lap_s"].to_numpy(dtype=float)
    order = np.argsort(t)
    t = t[order]
    dt = np.diff(t, prepend=t[0])
    dt = np.where(np.isnan(dt) | (dt < 0), 0.0, dt)
    v = np.maximum(np.nan_to_num(lap["speed_ms"].to_numpy(dtype=float)[order], nan=0.0), 0.0)
    lat = np.clip(
        np.nan_to_num(lap["lat_g"].to_numpy(dtype=float)[order]), -DEFAULT_G_CLIP, DEFAULT_G_CLIP
    )
    lng = np.clip(
        np.nan_to_num(lap["long_g"].to_numpy(dtype=float)[order]), -DEFAULT_G_CLIP, DEFAULT_G_CLIP
    )
    keep = (dt > 0) & (v >= MIN_SPEED_MS)
    if keep.sum() < 20 or dt[keep].sum() <= 0:
        return None
    return LapSamples(dt[keep], v[keep], lat[keep], lng[keep])


def scaled_lap(samples: LapSamples, m: float) -> LapSamples:
    """The lap driven ``m`` times faster everywhere (uniform scaling)."""
    if m <= 0:
        raise ValueError(f"speed multiplier must be > 0; got {m}")
    return replace(
        samples,
        dt_s=samples.dt_s / m,
        speed_ms=samples.speed_ms * m,
        lat_g=samples.lat_g * m * m,
        long_g=samples.long_g,
    )


def corner_heat_means(share: ShareParams, samples: LapSamples) -> np.ndarray:
    """Lap-mean per-corner driving intensity ``q_i`` (G·m/s) under the share
    model, in :data:`CORNERS` order."""
    lat_pos = np.maximum(samples.lat_g, 0.0)
    lat_neg = np.maximum(-samples.lat_g, 0.0)
    long_pos = np.maximum(samples.long_g, 0.0)
    long_neg = np.maximum(-samples.long_g, 0.0)
    total = samples.lap_time_s
    return np.array(
        [
            float(
                np.sum(
                    share_heat_rate(
                        share, lat_pos, lat_neg, long_pos, long_neg, samples.speed_ms, c
                    )
                    * samples.dt_s
                )
                / total
            )
            for c in CORNERS
        ]
    )


def lap_heat_ratios(
    share: ShareParams, samples: LapSamples, lap_times_s: Sequence[float]
) -> np.ndarray | None:
    """Per-corner heat-input ratio ``q_i(target) / q_i(lap)`` for each target
    lap time, shape ``(len(lap_times_s), 4)``; ``None`` when the lap carries
    no heat (all-zero accelerations)."""
    means = _LapHeat(share, samples)
    base = means.of(samples.lat_g, samples.speed_ms, samples.dt_s, samples.lap_time_s)
    if np.any(base <= 0) or not np.all(np.isfinite(base)):
        return None
    t0 = samples.lap_time_s
    rows = []
    for target in lap_times_s:
        if target <= 0:
            raise ValueError(f"target lap time must be > 0; got {target}")
        m = t0 / float(target)
        if m <= 0:  # scaled_lap's
            raise ValueError(f"speed multiplier must be > 0; got {m}")
        dt_s = samples.dt_s / m
        rows.append(
            means.of(samples.lat_g * m * m, samples.speed_ms * m, dt_s, float(dt_s.sum())) / base
        )
    return np.array(rows)


class _LapHeat:
    """:func:`corner_heat_means` of a lap and of the lap scaled
    (:func:`scaled_lap`), with what the four tyres and every scaling have
    in common made once: a scaling leaves the longitudinal g as it is, so
    the front axle's share of the lateral force, the brake bias's logistic
    and each tyre's longitudinal force are the lap's own; the two tyres of
    an axle read one ``tanh`` of each lateral part (both axles where their
    transfer scales are equal). The statements are those of
    :func:`.heat_input.share_heat_rate` in its order of arithmetic, so the
    means are the same to the last bit.

    Parameters
    ----------
    share : ShareParams
        The car's force shares.
    samples : LapSamples
        The lap.
    """

    def __init__(self, share: ShareParams, samples: LapSamples) -> None:
        long_pos = np.maximum(samples.long_g, 0.0)
        long_neg = np.maximum(-samples.long_g, 0.0)
        pf = share.front_lateral_share(long_pos - long_neg)
        self.p_axle = {"f": pf, "r": 1.0 - pf}
        beta = 1.0 / (1.0 + np.exp(-(share.beta0 + share.beta1 * long_neg)))
        brake = {"f": 0.5 * beta * share.eps_brake, "r": 0.5 * (1.0 - beta) * share.eps_brake}
        self.fx2 = {}
        for c in CORNERS:
            fx = long_neg * np.asarray(brake[c[0]]) + long_pos * share.drive_share(c)
            self.fx2[c] = fx * fx
        self.g_axle = {"f": share.g_transfer_front, "r": share.g_transfer_rear}

    def of(
        self, lat_g: np.ndarray, speed_ms: np.ndarray, dt_s: np.ndarray, total: float
    ) -> np.ndarray:
        """The lap-mean intensity of each tyre of the lap ``(lat_g,
        speed_ms, dt_s)`` lasting ``total`` seconds, in :data:`CORNERS`
        order."""
        lat_pos = np.maximum(lat_g, 0.0)
        lat_neg = np.maximum(-lat_g, 0.0)
        lam = {
            g_c: (0.5 * (1.0 + np.tanh(lat_pos / g_c)), 0.5 * (1.0 + np.tanh(lat_neg / g_c)))
            for g_c in set(self.g_axle.values())
        }
        out = []
        for c in CORNERS:
            left = c[1] == "l"
            lam_pos, lam_neg = lam[self.g_axle[c[0]]]
            p = self.p_axle[c[0]]
            fy = lat_pos * np.asarray(
                p * (lam_pos if left else 1.0 - lam_pos)
            ) + lat_neg * np.asarray(p * (lam_neg if not left else 1.0 - lam_neg))
            q = np.asarray(speed_ms * np.sqrt(fy * fy + self.fx2[c]))
            out.append(float(np.sum(q * dt_s) / total))
        return np.array(out)


def build_pace_model(
    root: Path,
    laps: pd.DataFrame,
    share_by_car: dict[str, ShareParams],
    *,
    n_reference: int = N_REFERENCE_LAPS,
    grid_factors: Sequence[float] = GRID_FACTORS,
) -> dict[tuple[str, str, str], dict]:
    """Per-(track, car, condition) ``g2_vs_lap_time`` curves from simulated laps.

    ``laps`` is the prepped training frame of flying laps (``session_id``,
    ``lap_num``, ``track_canonical``, ``car``, ``condition``, ``on_track_s``);
    only its laps are simulated, so held-out CV folds never leak in.
    ``share_by_car`` are the fitted force shares (:class:`PhysicalFit.share`).
    A bucket with fewer than :data:`MIN_REFERENCE_LAPS` simulable laps, or a
    car without shares, gets no curve.
    """
    needed = {"session_id", "lap_num", "track_canonical", "car", "condition", "on_track_s"}
    if laps.empty or not needed.issubset(laps.columns):
        return {}
    # each lap's samples read when it is one a bucket simulates: no curve
    # without any, as with every session read first
    samples_by_lap = LapSamplesOf(root)
    meta = laps[sorted(needed)].drop_duplicates()
    meta = meta[(meta["condition"] != "unknown") & meta["on_track_s"].notna()]
    curves: dict[tuple[str, str, str], dict] = {}

    def _nearest(bucket: pd.DataFrame, typ: float) -> pd.DataFrame:
        return bucket.assign(_d=(bucket["on_track_s"] - typ).abs()).nsmallest(n_reference, "_d")

    buckets = list(meta.groupby(["track_canonical", "car", "condition"]))
    wanted = []
    for (track, car, cond), bucket in buckets:
        typ = float(bucket["on_track_s"].median())
        if share_by_car.get(str(car)) is not None and typ > 0:
            near = _nearest(bucket, typ)
            wanted += [(str(s), int(n)) for s, n in zip(near["session_id"], near["lap_num"])]
    samples_by_lap.want(wanted)
    for (track, car, cond), bucket in buckets:
        share = share_by_car.get(str(car))
        if share is None:
            continue
        typ = float(bucket["on_track_s"].median())
        if not typ > 0:
            continue
        nearest = _nearest(bucket, typ)
        grid = [typ * float(f) for f in grid_factors]
        ratios = []
        for sid, lap_num in zip(nearest["session_id"], nearest["lap_num"]):
            samples = samples_by_lap.get((str(sid), int(lap_num)))
            if samples is None:
                continue
            r = lap_heat_ratios(share, samples, grid)
            if r is not None and np.all(np.isfinite(r)):
                ratios.append(r)
        if len(ratios) < MIN_REFERENCE_LAPS:
            continue
        med = np.median(np.array(ratios), axis=0)  # (n_grid, 4)
        curves[(str(track), str(car), str(cond))] = {
            "lap_time_s": [round(float(x), 3) for x in grid],
            "g2": [round(float(y), 5) for y in med.mean(axis=1)],
            "g2_by_corner": {
                c: [round(float(y), 5) for y in med[:, j]] for j, c in enumerate(CORNERS)
            },
            "n_laps": len(ratios),
            "method": METHOD,
        }
    return curves


# ------------------------------------------------------------ within-session check


def fast_lap_check(
    laps: pd.DataFrame,
    samples_by_lap: dict[tuple[str, int], LapSamples],
    share_by_car: dict[str, ShareParams],
    *,
    faster_than: float = 0.985,
    not_faster_than: float = 0.94,
    reference_band: float = 0.02,
    min_laps: int = 8,
) -> pd.DataFrame:
    """Does the simulation reproduce how real fast laps heat the tyres?

    Per session with ``min_laps`` flying laps: reference laps within
    ``reference_band`` of the session's median lap time, fast laps between
    ``faster_than`` and ``not_faster_than`` times the median. Observed
    per-corner ratio = mean ``q_lap_c`` (fast) / mean ``q_lap_c``
    (reference), from the per-second heat model's own per-lap intensities;
    predicted = the simulation from each reference lap to the fast laps'
    mean time (median over reference laps). The ratio is a few percent, so
    it is only meaningful between laps measured by the same sensor (the
    GPS-derived accelerations read about 15 % more heat than the IMU's on
    the same car): in a session whose laps come from more than one sensor
    source — an IMU stream that stops part-way through the run — only the
    laps of its most common single source are compared. Returns one row per
    session with
    ``log_obs_{c}`` and ``log_pred_{c}``; an unbiased simulation has
    ``mean(log_obs - log_pred) ≈ 0`` and slope ≈ 1 on every corner.
    """
    q_cols = [f"q_lap_{c}" for c in CORNERS]
    needed = {"session_id", "lap_num", "car", "on_track_s", *q_cols}
    if laps.empty or not needed.issubset(laps.columns):
        return pd.DataFrame()
    rows = []
    for sid, s in laps.dropna(subset=q_cols).groupby("session_id"):
        sources = s["lap_num"].map(
            lambda n: getattr(samples_by_lap.get((str(sid), int(n))), "source", "")
        )
        single = sources[~sources.isin(["", "mixed"])]
        if single.nunique() > 1 or (len(single) and (sources == "mixed").any()):
            s = s[sources == single.value_counts().idxmax()]
        if len(s) < min_laps:
            continue
        share = share_by_car.get(str(s["car"].iloc[0]))
        if share is None:
            continue
        t_med = float(s["on_track_s"].median())
        ref = s[(s["on_track_s"] - t_med).abs() <= reference_band * t_med]
        fast = s[
            (s["on_track_s"] < faster_than * t_med) & (s["on_track_s"] > not_faster_than * t_med)
        ]
        if len(ref) < 3 or len(fast) < 2:
            continue
        t_fast = float(fast["on_track_s"].mean())
        obs = np.array([fast[c].mean() / ref[c].mean() for c in q_cols])
        preds = []
        for lap_sid, lap_num in zip(ref["session_id"], ref["lap_num"]):
            samples = samples_by_lap.get((str(lap_sid), int(lap_num)))
            if samples is None:
                continue
            r = lap_heat_ratios(share, samples, [t_fast])
            if r is not None and np.all(np.isfinite(r)):
                preds.append(r[0])
        if len(preds) < 2 or np.any(obs <= 0):
            continue
        pred = np.median(np.array(preds), axis=0)
        row: dict[str, object] = {
            "session_id": sid,
            "car": s["car"].iloc[0],
            "track_canonical": s["track_canonical"].iloc[0] if "track_canonical" in s else None,
            "lap_time_median_s": t_med,
            "lap_time_fast_s": t_fast,
            "n_reference": len(preds),
            "n_fast": len(fast),
        }
        for j, c in enumerate(CORNERS):
            row[f"log_obs_{c}"] = float(np.log(obs[j]))
            row[f"log_pred_{c}"] = float(np.log(pred[j]))
        rows.append(row)
    return pd.DataFrame(rows)


def summarize_fast_lap_check(frame: pd.DataFrame) -> pd.DataFrame:
    """Bias, MAE and slope (observed on predicted, log ratios) per corner."""
    rows: list[dict[str, object]] = []
    if frame.empty:
        return pd.DataFrame(rows)
    for c in CORNERS:
        o = frame[f"log_obs_{c}"].to_numpy(dtype=float)
        p = frame[f"log_pred_{c}"].to_numpy(dtype=float)
        slope = float(np.polyfit(p, o, 1)[0]) if len(o) >= 3 and np.ptp(p) > 1e-9 else float("nan")
        rows.append(
            {
                "corner": c,
                "n_sessions": len(o),
                "bias_log": float(np.mean(o - p)),
                "mae_log": float(np.mean(np.abs(o - p))),
                "slope_obs_on_pred": slope,
                "mean_log_obs": float(np.mean(o)),
            }
        )
    return pd.DataFrame(rows)
