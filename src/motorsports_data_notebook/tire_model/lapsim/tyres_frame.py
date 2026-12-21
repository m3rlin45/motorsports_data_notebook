"""Resolve motion into the road frame for tire loading. Bank changes the lateral force the tires must
carry and the normal load available.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path
from typing import TYPE_CHECKING, Any

import numpy as np
import pyarrow as pa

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


def session_series(geom: geo.SessionGeometry, track: "TrackModel | None") -> TyresSeries:
    """:class:`TyresSeries` of one session's geometry, laid on ``track``
    (the ground frame everywhere when it is None)."""
    lat, lng = frm.ground_series(geom)
    lat = np.asarray(lat, float).copy()
    lng = np.asarray(lng, float).copy()
    still = np.nan_to_num(geom.speed, nan=0.0) < STILL_SPEED_MS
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
    disc = (
        np.asarray(geom.discard, bool)
        if len(geom.discard) == len(geom)
        else np.zeros(len(geom), dtype=bool)
    )
    lat[disc] = np.nan
    lng[disc] = np.nan
    return TyresSeries(t=geom.t, seg=geom.seg, lat_g=lat, long_g=lng, on_line=on_line, hard=disc)


def on_clock(series: TyresSeries, t: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    n = len(t)
    lat = np.full(n, np.nan)
    lng = np.full(n, np.nan)
    on = np.zeros(n, dtype=bool)
    ok = np.isfinite(series.lat_g) & np.isfinite(series.long_g)
    idx = np.flatnonzero(ok)
    if len(idx) == 0 or n == 0:
        return lat, lng, on
    ts = series.t[idx]
    la, lo_, ln_ = series.lat_g[idx], series.long_g[idx], series.on_line[idx]
    hard = series.hard if len(series.hard) == len(series.t) else np.zeros(len(series.t), bool)
    n_hard = np.concatenate([[0], np.cumsum(hard)])  # discarded fixes before each index
    m = len(ts)
    hi = np.searchsorted(ts, t, side="left")  # first usable fix at or after t
    exact = (hi < m) & (ts[np.minimum(hi, m - 1)] == t)
    a = np.clip(hi - 1, 0, m - 1)
    b = np.clip(hi, 0, m - 1)
    between = (hi > 0) & (hi < m)
    span = ts[b] - ts[a]
    clean = n_hard[idx[b]] - n_hard[idx[a] + 1] == 0
    inside = between & (span <= FILL_MAX_S) & clean
    w = np.where(span > 0, (t - ts[a]) / np.where(span > 0, span, 1.0), 0.0)
    w = np.clip(w, 0.0, 1.0)
    for src, dst in ((la, lat), (lo_, lng)):
        v = (1.0 - w) * src[a] + w * src[b]
        dst[inside] = v[inside]
    on[inside] = np.where(w < 0.5, ln_[a], ln_[b])[inside]
    at = exact
    lat[at], lng[at], on[at] = la[hi[at]], lo_[hi[at]], ln_[hi[at]]
    head = (hi == 0) & ~exact & (ts[0] - t <= FILL_MAX_S)
    tail = (hi >= m) & (t - ts[-1] <= FILL_MAX_S)
    for sel, j in ((head, 0), (tail, m - 1)):
        lat[sel], lng[sel], on[sel] = la[j], lo_[j], ln_[j]
    return lat, lng, on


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
    lat, lng, on = on_clock(series, t)
    names = kin.schema.names
    speed = (
        np.asarray(kin.column("speed_ms").to_numpy(zero_copy_only=False), float)
        if "speed_ms" in names
        else np.full(len(t), np.nan)
    )
    hole = ~(np.isfinite(lat) & np.isfinite(lng))
    still = np.nan_to_num(speed, nan=0.0) < STILL_SPEED_MS
    lat = np.where(hole & still, 0.0, lat)
    lng = np.where(hole & still, 0.0, lng)
    gone = hole & ~still
    lat[gone] = np.nan
    lng[gone] = np.nan
    return lat, lng, on & ~hole, gone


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
