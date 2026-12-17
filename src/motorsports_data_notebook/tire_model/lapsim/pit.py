"""Where the pit exit joins the track (asked of the track by #206).

An out-lap begins in the pit lane and ends at the start/finish line. Laid
on the track's reference line by counting distance back from the line it
ends on, it sits beside the track (in the pit lane and on the exit road)
until it merges with where the build laps drive. The **join** is the
distance along the lap at which an out-lap comes inside the band the
build laps occupy and stays inside it; the **rolling time** is how long
the car had been moving by then and the **join speed** how fast it was
going there. A layout's figures are the medians over its out-laps from
the pit.
"""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pandas as pd

from ...tire_etl.kinematics import MOVING_MS
from . import geometry as geo
from . import track as trk

#: The band the build laps occupy at a bin is their 1st–99th percentile of
#: lateral offset, widened by this much either side.
BAND_MARGIN_M = 1.0
#: An out-lap has joined once it stays inside the band for this distance.
JOIN_STAY_M = 150.0
MIN_OUTLAP_SAMPLES = 200


def build_band(build: trk.TrackBuild) -> tuple[np.ndarray, np.ndarray]:
    """The band the build laps occupy at each bin: their 1st and 99th
    percentile of lateral offset, widened by :data:`BAND_MARGIN_M`."""
    lo, hi = column_percentiles(build.proj.offset[:, :-1], (1, 99))
    return np.asarray(lo - BAND_MARGIN_M), np.asarray(hi + BAND_MARGIN_M)


def column_percentiles(a: np.ndarray, qs: tuple[float, ...]) -> list[np.ndarray]:
    """``np.nanpercentile(a, q, axis=0)`` for each q of ``qs`` (2-D ``a``),
    all the columns at once where numpy goes through them one by one.

    numpy's arithmetic, its default (linear) method: a column of n numbers
    (NaN left out) sorted, the value at ``(n − 1)·q/100`` between its two
    neighbours ``a`` and ``b`` as ``a + (b − a)·γ``, or ``b − (b − a)·(1 −
    γ)`` where ``γ ≥ ½``; past the last number, that number (γ then counts
    from the index −1, as numpy counts it). NaN for a column with no
    number. numpy partitions where this sorts: the two pick the same
    numbers but for the order of ``0.0`` and ``-0.0``, which compare
    equal, so the two answers can differ only in the sign of a zero (the
    rest of the arithmetic is the same on the same numbers). An answer
    that is read with any margin added is the same either way.

    Parameters
    ----------
    a : ndarray
        Rows of numbers (NaN: none), one column per bin.
    qs : tuple of float
        The percentiles, 0 to 100.

    Returns
    -------
    list of ndarray
        Per percentile, its value in every column."""
    a = np.asarray(a, dtype=float)
    if a.ndim != 2 or a.shape[0] == 0:
        with np.errstate(invalid="ignore"):
            return [np.asarray(np.nanpercentile(a, q, axis=0)) for q in qs]
    a = np.sort(a, axis=0)  # NaN last
    n = (~np.isnan(a)).sum(axis=0)
    cols = np.arange(a.shape[1])
    last = np.maximum(n - 1, 0)
    out = []
    for q in qs:
        at = (n - 1) * np.true_divide(q, a.dtype.type(100))
        top = at >= n - 1
        before = np.floor(at)
        gamma = at - np.where(top, -1.0, before)
        i = np.where(top, last, before).astype(np.intp)
        j = np.where(top, last, before + 1).astype(np.intp)
        lo, hi = a[i, cols], a[j, cols]
        with np.errstate(invalid="ignore"):  # NaN where a column has none, or ±inf
            diff = hi - lo
            got = lo + diff * gamma
            late = gamma >= 0.5
            got[late] = (hi - diff * (1 - gamma))[late]
        got[n == 0] = np.nan
        out.append(got)
    return out


def join_of_outlap(
    build: trk.TrackBuild,
    t: np.ndarray,
    x: np.ndarray,
    y: np.ndarray,
    speed: np.ndarray,
    band: tuple[np.ndarray, np.ndarray] | None = None,
) -> tuple[float, float, float] | None:
    """``(s_join_m, rolling_s, v_join_ms)`` of one out-lap given as samples up to the
    line it ends on; None when it never leaves the build laps' band (it
    did not start in the pit lane) or never settles inside it. ``band`` is
    :func:`build_band` of the build, for a caller with many out-laps."""
    model = build.model
    length, ds, n = model.length_m, model.ds_m, model.n
    path = np.concatenate([[0.0], np.cumsum(np.hypot(np.diff(x), np.diff(y)))])
    guess = length - (path[-1] - path)
    rolling = np.isfinite(speed) & (speed >= MOVING_MS)
    if not rolling.any():
        return None
    t_first = float(t[int(np.flatnonzero(rolling)[0])])  # of the whole out-lap
    keep = guess > -trk.PROJECT_WINDOW_M  # the lap before the line, not the pit lane behind it
    if keep.sum() < MIN_OUTLAP_SAMPLES:
        return None
    t, x, y, speed, guess = t[keep], x[keep], y[keep], speed[keep], guess[keep]
    s, off = trk.project_onto(build.ref_x, build.ref_y, x, y, guess, closed=True)
    lo, hi = build_band(build) if band is None else band
    b = np.clip(np.rint(s / ds).astype(int), 0, n - 1)
    inside = (off >= lo[b]) & (off <= hi[b])
    if inside.all():
        return None
    # the first sample from which the lap is inside the band for JOIN_STAY_M
    outside = np.flatnonzero(~inside)
    for k, i in enumerate(outside):
        nxt = outside[k + 1] if k + 1 < len(outside) else len(s) - 1
        if (
            i + 1 < len(s)
            and s[nxt] - s[i + 1] >= JOIN_STAY_M
            or (k + 1 == len(outside) and s[-1] - s[i] >= JOIN_STAY_M)
        ):
            j = i + 1
            if j >= len(s) or t[j] <= t_first:
                return None
            return float(s[j] % length), float(t[j] - t_first), float(speed[j])
    return None


#: One out-lap's GPS: ``t, x, y, speed``.
OutLap = tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]


def _outlaps(root: Path, sid: str, layout: str, lap_nums: list[int]) -> list[OutLap]:
    """The GPS of the session's out-laps of ``lap_nums`` that :func:`pit_exit`
    can read (``t, x, y, speed`` from the lap's start to the first gate
    crossing after its end), in lap order. Of the session's own file alone;
    kept inside :func:`.track.keeping_traces`, and where the block has a
    store, every out-lap of the session from the pit is kept there
    (:func:`every_outlap`) and these are read off it."""
    key = ("outlaps", str(Path(root).resolve()), sid, layout, tuple(lap_nums))
    memo = trk._TRACES
    if memo is not None and key in memo:
        return memo[key]  # type: ignore[no-any-return]
    out: list[OutLap] | None = None
    if trk._STORE is not None:
        every = trk.stored(key[:4], lambda: every_outlap(root, sid, layout))
        if all(int(n) in every for n in lap_nums):
            out = [lap for lap in (every[int(n)] for n in lap_nums) if lap is not None]
    if out is None:
        out = read_outlaps(root, sid, layout, lap_nums)
    if memo is not None:
        memo[key] = out
    return out


def read_outlaps(
    root: Path,
    sid: str,
    layout: str,
    lap_nums: list[int],
    geom: geo.SessionGeometry | None = None,
) -> list[OutLap]:
    """:func:`_outlaps` read from the session's file (``geom``: its
    geometry, when it is already read)."""
    if geom is None:
        geom = geo.load_session_geometry(root, sid, layout)
    if geom is None or geom.crossings.size == 0:
        return []
    raw_speed = np.where(np.isfinite(geom.speed), geom.speed, 0.0)
    got = (_outlap(geom, raw_speed, int(num)) for num in lap_nums)
    return [lap for lap in got if lap is not None]


def every_outlap(
    root: Path, sid: str, layout: str, geom: geo.SessionGeometry | None = None
) -> dict[int, OutLap | None]:
    """Per out-lap from the pit of the session (:func:`pit_outlaps`), what
    :func:`read_outlaps` reads of it (None: nothing it can read). A lap's
    is of the session's file and the lap alone."""
    nums = pit_outlaps(root, layout).get(str(sid), [])
    if geom is None and nums:
        geom = geo.load_session_geometry(root, sid, layout)
    if geom is None or geom.crossings.size == 0:
        return {int(n): None for n in nums}
    raw_speed = np.where(np.isfinite(geom.speed), geom.speed, 0.0)
    return {int(n): _outlap(geom, raw_speed, int(n)) for n in nums}


def _outlap(geom: geo.SessionGeometry, raw_speed: np.ndarray, num: int) -> OutLap | None:
    span = geom.lap_spans.get(int(num))
    if span is None:
        return None
    # the out-lap ends on the first crossing at or after its own end
    after = geom.crossings[geom.crossings >= span[1] - 1.0]
    if after.size == 0 or after[0] - span[1] > 2.0:
        return None
    i0, i1 = np.searchsorted(geom.t, [span[0], after[0]])
    if i1 - i0 < MIN_OUTLAP_SAMPLES or len(np.unique(geom.seg[i0:i1])) != 1:
        return None
    sl = slice(i0, i1)
    return (geom.t[sl], geom.x[sl], geom.y[sl], raw_speed[sl])


def pit_outlaps(root: Path, layout: str) -> dict[str, list[int]]:
    """Per session at ``layout``, the laps :func:`pit_exit` reads as its
    out-laps from the pit (before any session is left out)."""
    laps = geo.load_laps(root)
    if "outlap_from_pit" not in laps.columns:
        return {}
    sessions = geo.load_sessions(root)
    here = set(sessions.loc[sessions["layout_id"] == layout, "session_id"].astype(str))
    out = laps[
        (laps["lap_type"] == "out")
        & laps["outlap_from_pit"].fillna(False).astype(bool)
        & laps["session_id"].astype(str).isin(here)
    ]
    return {str(sid): [int(n) for n in grp["lap_num"]] for sid, grp in out.groupby("session_id")}


def pit_exit(
    root: Path,
    build: trk.TrackBuild,
    *,
    max_outlaps: int = 60,
    exclude_session_ids: set[str] | frozenset[str] = frozenset(),
) -> dict:
    """The layout's pit-exit join: ``{"s_join_m", "s_join_p10_m",
    "s_join_p90_m", "rolling_s", "rolling_p10_s", "rolling_p90_s",
    "v_join_ms", "v_join_p10_ms", "v_join_p90_ms", "n"}``
    over its out-laps from the pit (the dataset's ``outlap_from_pit``), at
    most ``max_outlaps`` of them, the latest first, none of the sessions
    ``exclude_session_ids``; ``n`` is 0 when none could be read."""
    layout = build.model.layout_key
    laps = geo.load_laps(root)
    if "outlap_from_pit" not in laps.columns:
        return {"n": 0}
    sessions = geo.load_sessions(root)
    here = set(sessions.loc[sessions["layout_id"] == layout, "session_id"].astype(str))
    here -= {str(s) for s in exclude_session_ids}
    out = laps[
        (laps["lap_type"] == "out")
        & laps["outlap_from_pit"].fillna(False).astype(bool)
        & laps["session_id"].astype(str).isin(here)
    ].sort_values("session_id", ascending=False)
    joins: list[tuple[float, float, float]] = []
    band = build_band(build)  # the same for every out-lap
    for sid, grp in out.groupby("session_id", sort=False):
        if len(joins) >= max_outlaps:
            break
        for t, x, y, v in _outlaps(root, str(sid), layout, [int(n) for n in grp["lap_num"]]):
            hit = join_of_outlap(build, t, x, y, v, band)
            if hit is not None:
                joins.append(hit)
    if not joins:
        return {"n": 0}
    s_join = np.array([j[0] for j in joins])
    roll = np.array([j[1] for j in joins])
    v_join = np.array([j[2] for j in joins])
    return {
        "s_join_m": float(np.median(s_join)),
        "s_join_p10_m": float(np.percentile(s_join, 10)),
        "s_join_p90_m": float(np.percentile(s_join, 90)),
        "rolling_s": float(np.median(roll)),
        "rolling_p10_s": float(np.percentile(roll, 10)),
        "rolling_p90_s": float(np.percentile(roll, 90)),
        "v_join_ms": float(np.median(v_join)),
        "v_join_p10_ms": float(np.percentile(v_join, 10)),
        "v_join_p90_ms": float(np.percentile(v_join, 90)),
        "n": int(len(joins)),
    }


def pit_table(rows: list[dict]) -> pd.DataFrame:
    """Per-layout pit-exit rows as one frame (for the gate report)."""
    return pd.DataFrame(rows)
