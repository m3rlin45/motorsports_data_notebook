"""Resolve motion into the road frame for tire loading. Bank changes the lateral force the tires must
carry and the normal load available.
"""

from __future__ import annotations

from dataclasses import dataclass, field, replace
from pathlib import Path
from typing import TYPE_CHECKING, Any

import numpy as np
import pyarrow as pa

from ...tire_etl.telemetry import ContinuousClockPlan, continuous_clock_plan, continuous_segments
from . import bank as bankmod
from . import frame as frm
from . import geometry as geo
from . import track as trk

if TYPE_CHECKING:
    from .track import TrackModel

OFF_LINE_M = 15.0
STILL_SPEED_MS = 5.0 / 3.6
FILL_MAX_S = 1.0

TYRES = "tyres"
DISCARD = "discard"  # moving with no usable fix: a hole in the heat input


@dataclass
class TyresSeries:
    """A session's accelerations in the tyres' frame on the position clock."""

    t: np.ndarray
    seg: np.ndarray
    lat_g: np.ndarray
    long_g: np.ndarray
    on_line: np.ndarray  # bool: laid on the track's line (bank and grade applied)
    hard: np.ndarray = field(default_factory=lambda: np.zeros(0, dtype=bool))
    refined: bool = False
    t_implausible: np.ndarray = field(default_factory=lambda: np.zeros(0))


def project_session(
    track: "TrackModel", x: np.ndarray, y: np.ndarray
) -> tuple[np.ndarray, np.ndarray]:
    """``(s, offset)`` of every fix on ``track``'s closed reference line, with no lap needed: the
    nearest node is the guess and :func:`.track.project_onto` drops the fix onto the line near it.
    """
    from scipy.spatial import cKDTree

    n = len(x)
    s = np.full(n, np.nan)
    off = np.full(n, np.nan)
    ok = np.isfinite(x) & np.isfinite(y)
    if not ok.any() or track.n < 3:
        return s, off
    tree = cKDTree(np.c_[track.x_m, track.y_m])
    _, near = tree.query(np.c_[x[ok], y[ok]])
    guess = np.asarray(near, float) * track.ds_m
    xr = np.concatenate([track.x_m, track.x_m[:1]])
    yr = np.concatenate([track.y_m, track.y_m[:1]])
    along, lateral = trk.project_onto(xr, yr, x[ok], y[ok], guess, closed=True)
    s[ok] = np.mod(along, track.length_m)
    off[ok] = lateral
    return s, off


def _still(speed: np.ndarray, refined: bool) -> np.ndarray:
    if refined:
        return np.isfinite(speed) & (speed < STILL_SPEED_MS)
    return np.asarray(np.nan_to_num(speed, nan=0.0) < STILL_SPEED_MS)


def _native_segments(
    t: np.ndarray, seg: np.ndarray, hard: np.ndarray, spikes: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Continuous native runs, rejected rows and brackets containing removed fixes."""
    hard = hard.copy() if len(hard) == len(t) else np.zeros(len(t), dtype=bool)
    spikes = spikes[np.isfinite(spikes)]
    hi = np.searchsorted(t, spikes)
    keep = hi < len(t)
    hi, spikes = hi[keep], spikes[keep]
    exact = t[hi] == spikes
    hard[hi[exact]] = True
    blocked = np.zeros(len(t), dtype=bool)
    blocked[hi[~exact & (hi > 0)]] = True
    return continuous_segments(t, seg, hard) + np.cumsum(blocked), hard, blocked


def _native_brackets(
    t: np.ndarray, hard: np.ndarray, blocked: np.ndarray, spikes: np.ndarray, query: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """The native brackets and explicit GPS rejections on the query clock."""
    hi = np.searchsorted(t, query)
    b = np.minimum(hi, len(t) - 1)
    a = np.where(t[b] == query, b, np.maximum(hi - 1, 0))
    within = (query >= t[0]) & (query <= t[-1])
    rejected = within & (hard[a] | hard[b] | ((a != b) & blocked[b]))
    rejected |= np.isin(query, spikes)
    return a, b, within, rejected


def native_heat_rejections(geom: geo.SessionGeometry, query: np.ndarray) -> np.ndarray:
    """GPS hard rejections, independent of whether heat can be derived on a track."""
    _, hard, blocked = _native_segments(geom.t, geom.seg, geom.discard, geom.t_implausible)
    return _native_brackets(geom.t, hard, blocked, geom.t_implausible, query)[3]


def session_series(geom: geo.SessionGeometry, track: "TrackModel | None") -> TyresSeries:
    """:class:`TyresSeries` of one session's geometry, laid on ``track``
    (the ground frame everywhere when it is None)."""
    disc = (
        np.asarray(geom.discard, bool)
        if len(geom.discard) == len(geom)
        else np.zeros(len(geom), dtype=bool)
    )
    if geom.refined:
        # The position clock has already removed implausible fixes. Their
        # timestamps still delimit where a derived heat value can be inferred.
        seg = geom.seg
        if len(geom.stint_id) == len(geom):
            seg = continuous_segments(geom.t, seg, geom.stint_id)
        seg, disc, _ = _native_segments(geom.t, seg, disc, geom.t_implausible)
        geom = replace(geom, seg=seg, discard=disc)
    lat, lng = frm.ground_series(geom)
    lat = np.asarray(lat, float).copy()
    lng = np.asarray(lng, float).copy()
    still = _still(geom.speed, geom.refined)
    lat[still & ~np.isfinite(lat)] = 0.0
    lng[still & ~np.isfinite(lng)] = 0.0
    on_line = np.zeros(len(geom), dtype=bool)
    if track is not None and len(geom):
        s, off = project_session(track, geom.x, geom.y)
        on_line = np.isfinite(s) & (np.abs(np.nan_to_num(off, nan=np.inf)) <= OFF_LINE_M)
        if on_line.any():
            nodes = track.s_m
            left = bankmod.road_arrays(track)[0]
            grade = np.nan_to_num(np.asarray(track.grade, float))
            at = np.interp(s[on_line], nodes, left, period=track.length_m)
            up = np.interp(s[on_line], nodes, grade, period=track.length_m)
            lat[on_line] = bankmod.to_tyres_frame(lat[on_line], at)
            lng[on_line] = lng[on_line] + up
    lat[disc] = np.nan
    lng[disc] = np.nan
    return TyresSeries(
        t=geom.t,
        seg=geom.seg,
        lat_g=lat,
        long_g=lng,
        on_line=on_line,
        hard=disc,
        refined=geom.refined,
        t_implausible=geom.t_implausible,
    )


def interpolate_on_clock(
    plan: ContinuousClockPlan, lat_g: np.ndarray, long_g: np.ndarray, on_line: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Apply the shared bracket plan to both accelerations and the nearest line label."""
    n = len(plan.inside)
    lat = np.full(n, np.nan)
    lng = np.full(n, np.nan)
    on = np.zeros(n, dtype=bool)
    idx = plan.idx
    if len(idx) and n:
        la, lo_, ln_ = lat_g[idx], long_g[idx], on_line[idx]
        a = plan.a_in
        b = a + 1
        w = plan.w_in
        lat[plan.inside] = (1.0 - w) * la[a] + w * la[b]
        lng[plan.inside] = (1.0 - w) * lo_[a] + w * lo_[b]
        on[plan.inside] = np.where(w < 0.5, ln_[a], ln_[b])
        lat[plan.at_rows], lng[plan.at_rows], on[plan.at_rows] = (
            la[plan.hi_at],
            lo_[plan.hi_at],
            ln_[plan.hi_at],
        )
        for sel, j in ((plan.head, 0), (plan.tail, len(idx) - 1)):
            lat[sel], lng[sel], on[sel] = la[j], lo_[j], ln_[j]
    return lat, lng, on


def heat_clock_plan(
    series: TyresSeries, query: np.ndarray
) -> tuple[ContinuousClockPlan, np.ndarray]:
    """The bounded fill of derived tire heat on supported native clock segments.

    The independent native clock determines whether a query is covered even
    when a centered derivative is missing near a segment edge. The returned
    hard mask also prevents stationarity from filling rejected GPS brackets.
    """
    t, hard = series.t, series.hard
    usable = np.isfinite(series.lat_g) & np.isfinite(series.long_g)
    none = np.zeros(len(query), dtype=bool)
    if not series.refined or not len(t):
        return (
            continuous_clock_plan(
                query,
                t,
                usable,
                segment=series.seg,
                hard=hard,
                refined=series.refined,
                legacy_fill_s=FILL_MAX_S,
            ),
            none,
        )

    seg, hard, blocked = _native_segments(t, series.seg, hard, series.t_implausible)
    a, b, within, rejected = _native_brackets(t, hard, blocked, series.t_implausible, query)
    covered = within & ~rejected & (seg[a] == seg[b])
    query_seg = seg[b]

    idx = np.flatnonzero(usable & ~hard)
    if not len(idx):
        empty = np.zeros(0, dtype=np.int64)
        return (
            ContinuousClockPlan(idx, none, empty, np.zeros(0), empty, empty, none, none),
            rejected,
        )
    ts = t[idx]
    hi = np.searchsorted(ts, query)
    a, b = np.clip(hi - 1, 0, len(idx) - 1), np.minimum(hi, len(idx) - 1)
    left = covered & (hi > 0) & (seg[idx[a]] == query_seg)
    right = covered & (hi < len(idx)) & (seg[idx[b]] == query_seg)
    exact = right & (ts[b] == query)
    span = ts[b] - ts[a]
    inside = left & right & ~exact & (span <= FILL_MAX_S)
    # A long interior hole must remain a hole. Hold only on the side of a
    # segment's derived support where a second bracket does not exist.
    hold_left = left & ~right & (query - ts[a] <= FILL_MAX_S)
    hold_right = right & ~left & (ts[b] - query <= FILL_MAX_S)
    # Exact and held queries both copy one usable row's values and line label.
    at_rows = np.flatnonzero(exact | hold_left | hold_right)
    at_idx = np.where(hold_left[at_rows], a[at_rows], b[at_rows])
    return (
        ContinuousClockPlan(
            idx,
            inside,
            a[inside],
            (query[inside] - ts[a[inside]]) / span[inside],
            at_rows,
            at_idx,
            none,
            none,
        ),
        rejected,
    )


def on_clock(series: TyresSeries, t: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    plan, _ = heat_clock_plan(series, t)
    return interpolate_on_clock(plan, series.lat_g, series.long_g, series.on_line)


def kinematics_masks(kin: pa.Table, *, refined: bool = False) -> tuple[np.ndarray, np.ndarray]:
    """The stationary and hard-discard masks on the output kinematics clock."""
    names = kin.schema.names
    speed = (
        np.asarray(kin.column("speed_ms").to_numpy(zero_copy_only=False), float)
        if "speed_ms" in names
        else np.full(len(kin), np.nan)
    )
    still = _still(speed, refined)
    hard = (
        np.asarray(kin.column("hard_discard").to_numpy(zero_copy_only=False), bool)
        if "hard_discard" in names
        else np.zeros(len(kin), dtype=bool)
    )
    return still, hard


def finish_laid_columns(
    lat: np.ndarray, lng: np.ndarray, on: np.ndarray, still: np.ndarray, hard: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Resolve stationary soft holes, keeping hard-discarded rows invalid."""
    hole = ~(np.isfinite(lat) & np.isfinite(lng))
    lat = np.where(hole & still, 0.0, lat)
    lng = np.where(hole & still, 0.0, lng)
    gone = (hole & ~still) | hard
    lat[gone] = np.nan
    lng[gone] = np.nan
    return lat, lng, on & ~hole & ~hard, gone


def tyres_kinematics(
    root: Path,
    session_id: str,
    kin: pa.Table,
    layout_id: str,
    track: "TrackModel | None",
) -> pa.Table | None:
    return laid_kinematics(geo.load_session_geometry(root, session_id, layout_id), kin, track)


def laid_kinematics(
    geom: geo.SessionGeometry | None, kin: pa.Table, track: "TrackModel | None"
) -> pa.Table | None:
    got = laid_columns(geom, kin, track)
    return None if got is None else with_laid(kin, got)


def laid_columns(
    geom: geo.SessionGeometry | None, kin: pa.Table, track: "TrackModel | None"
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None:
    """What :func:`laid_kinematics` makes of a session on ``track``, before
    it is put in the kinematics' table (:func:`with_laid`): per row of
    ``kin`` the lateral and longitudinal g in the tyres' frame, whether the
    fix is on the line and whether it is discarded."""
    if geom is None or len(geom) < 2:
        return None
    series = session_series(geom, track)
    t = np.asarray(kin.column("t_session_s").to_numpy(zero_copy_only=False), float)
    plan, rejected = heat_clock_plan(series, t)
    lat, lng, on = interpolate_on_clock(plan, series.lat_g, series.long_g, series.on_line)
    still, hard = kinematics_masks(kin, refined=geom.refined)
    return finish_laid_columns(lat, lng, on, still, hard | rejected)


def with_laid(
    kin: pa.Table, laid: tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]
) -> pa.Table:
    """``kin`` with :func:`laid_columns`' ``laid`` in it."""
    lat, lng, on, gone = laid
    names = kin.schema.names
    source = np.full(len(lat), TYRES, dtype=object)
    source[gone] = DISCARD
    out = kin
    for name, values in (("lat_g", lat), ("long_g", lng)):
        col = pa.array(values, type=pa.float64())
        if name in names:
            out = out.set_column(out.schema.names.index(name), name, col)
        else:
            out = out.append_column(name, col)
    labels = pa.array(source.tolist(), type=pa.string())
    if "hard_discard" in names:
        hard = np.asarray(kin.column("hard_discard").to_numpy(zero_copy_only=False), bool)
        # Preserve the restriction when writing the table, including its line label.
        on = on & ~hard
        source[hard] = DISCARD
        labels = pa.array(source.tolist(), type=pa.string())
        for channel in ("lat_g", "long_g"):
            i = out.column_names.index(channel)
            out = out.set_column(
                i,
                channel,
                pa.array(
                    np.where(hard, np.nan, out.column(channel).to_numpy(zero_copy_only=False))
                ),
            )
    sensor = (
        kin.column("lat_source")
        if "lat_source" in names
        else pa.array([None] * len(lat), type=pa.string())
    )
    for name, col in (
        ("sensor_source", sensor),
        ("lat_source", labels),
        ("long_source", labels),
        ("on_line", pa.array(on, type=pa.bool_())),
    ):
        if name in out.schema.names:
            out = out.set_column(out.schema.names.index(name), name, col)
        else:
            out = out.append_column(name, col)
    return out


_IDENTITIES: dict[int, tuple[Any, str]] = {}


def track_identity(track: "TrackModel | None") -> str:
    """A digest of everything of ``track`` (every array's bytes, every other field's repr): what a
    session laid on it is keyed by, so that a session laid on another track (one built without some
    sessions, say) is never taken for it. ``"none"`` for no track (the ground frame).
    """
    import hashlib
    import weakref
    from dataclasses import fields

    if track is None:
        return "none"
    got = _IDENTITIES.get(id(track))
    if got is not None and got[0]() is track:
        return got[1]
    h = hashlib.sha256(type(track).__name__.encode())
    for f in fields(track):
        value = getattr(track, f.name)
        h.update(f.name.encode())
        if isinstance(value, np.ndarray):
            h.update(f"{value.dtype}{value.shape}".encode())
            h.update(np.ascontiguousarray(value).tobytes())
        else:
            h.update(repr(value).encode())
    digest = h.hexdigest()
    _IDENTITIES[id(track)] = (weakref.ref(track), digest)
    weakref.finalize(track, _IDENTITIES.pop, id(track), None)
    return digest
