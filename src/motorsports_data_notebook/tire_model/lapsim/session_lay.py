"""A session laid on a fold's track in two steps: what no track enters, made once per session and kept
for a run (:class:`SessionLay`), and what the track enters (:func:`lay_on`), with the numbers of
:func:`.tyres_frame.laid_columns` to the last bit.
"""

from __future__ import annotations

import math
import weakref
from collections.abc import Callable
from dataclasses import dataclass
from typing import TYPE_CHECKING, Any

import numpy as np

from . import _kernel
from . import bank as bankmod
from . import frame as frm
from . import track as trk

if TYPE_CHECKING:
    import pyarrow as pa

    from .track import TrackModel

GRID_CELL_M = 8.0
GRID_RINGS = 32
NEAR_TIE = 1e-9
PACE_COLUMNS = ("lap_num", "t_lap_s", "speed_ms")


@dataclass
class TrackGrid:
    """What of a track every session's lay on it reads, made once per
    track object: the nodes binned on a grid, and the closed, padded line
    of :func:`.track.project_onto` with what it derives from it."""

    x0: float
    y0: float
    nx: int
    ny: int
    start: np.ndarray
    items: np.ndarray
    xn: np.ndarray
    yn: np.ndarray
    xr: np.ndarray
    yr: np.ndarray
    seg: np.ndarray
    sr: np.ndarray
    ds: float
    half: int
    pad: int
    n: int
    left: np.ndarray
    grade: np.ndarray
    tree: Any = None


_GRIDS: dict[int, tuple[Any, TrackGrid]] = {}


def track_grid(track: TrackModel) -> TrackGrid:
    """The :class:`TrackGrid` of ``track``, kept while the track lives."""
    got = _GRIDS.get(id(track))
    if got is not None and got[0]() is track:
        return got[1]
    xn = np.ascontiguousarray(track.x_m, dtype=float)
    yn = np.ascontiguousarray(track.y_m, dtype=float)
    x0, y0 = float(xn.min()), float(yn.min())
    ix = np.floor((xn - x0) / GRID_CELL_M).astype(np.int64)
    iy = np.floor((yn - y0) / GRID_CELL_M).astype(np.int64)
    nx, ny = int(ix.max()) + 1, int(iy.max()) + 1
    cell = iy * nx + ix
    order = np.argsort(cell, kind="stable")
    start = np.searchsorted(cell[order], np.arange(nx * ny + 1), side="left").astype(np.int64)
    xr = np.concatenate([track.x_m, track.x_m[:1]])
    yr = np.concatenate([track.y_m, track.y_m[:1]])
    seg = np.hypot(np.diff(xr), np.diff(yr))
    n = len(xr) - 1
    ds = float(seg.sum()) / n
    half = max(int(math.ceil(trk.PROJECT_WINDOW_M / ds)), 1)
    pad = min(half, n - 1)
    xr = np.concatenate([xr[-pad - 1 : -1], xr, xr[1 : pad + 1]])
    yr = np.concatenate([yr[-pad - 1 : -1], yr, yr[1 : pad + 1]])
    seg = np.hypot(np.diff(xr), np.diff(yr))
    n = len(xr) - 1
    sr = np.concatenate([[0.0], np.cumsum(seg)])
    sr = sr - sr[pad]
    grid = TrackGrid(
        x0=x0,
        y0=y0,
        nx=nx,
        ny=ny,
        start=start,
        items=order.astype(np.int64),
        xn=xn,
        yn=yn,
        xr=np.ascontiguousarray(xr, dtype=float),
        yr=np.ascontiguousarray(yr, dtype=float),
        seg=np.ascontiguousarray(seg, dtype=float),
        sr=np.ascontiguousarray(sr, dtype=float),
        ds=ds,
        half=half,
        pad=pad,
        n=n,
        left=bankmod.road_arrays(track)[0],
        grade=np.nan_to_num(np.asarray(track.grade, float)),
    )
    _GRIDS[id(track)] = (weakref.ref(track), grid)
    weakref.finalize(track, _GRIDS.pop, id(track), None)
    return grid


def nearest_nodes(track: TrackModel, x: np.ndarray, y: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    g = track_grid(track)
    near, unsure = _kernel.grid_nearest(
        g.xn,
        g.yn,
        g.x0,
        g.y0,
        GRID_CELL_M,
        g.nx,
        g.ny,
        g.start,
        g.items,
        x,
        y,
        GRID_RINGS,
        NEAR_TIE,
    )
    near = np.asarray(near)
    unsure = np.asarray(unsure, dtype=bool)
    if unsure.any():
        from scipy.spatial import cKDTree  # type: ignore[import-untyped]

        if g.tree is None:
            g.tree = cKDTree(np.c_[track.x_m, track.y_m])
        _, near[unsure] = g.tree.query(np.c_[x[unsure], y[unsure]])
    return near, unsure


def project_fixes(
    track: TrackModel, x: np.ndarray, y: np.ndarray, *, compiled: bool = True
) -> tuple[np.ndarray, np.ndarray]:
    g = track_grid(track)
    node, unsure = nearest_nodes(track, x, y)
    guess = np.asarray(node, float) * track.ds_m
    if compiled and _kernel.HAVE_NUMBA and trk.USE_COMPILED and np.isfinite(g.seg).all():
        centre = np.clip(np.rint(guess / g.ds).astype(np.int64) + g.pad, 0, g.n)
        near = node + g.pad
        scan = unsure | (np.abs(centre - near) > g.half)
        if track.n <= 2 * g.half + 1:
            scan[:] = True
        if scan.any():
            near[scan] = _kernel.nearest_vertex(
                g.xr,
                g.yr,
                np.ascontiguousarray(x[scan]),
                np.ascontiguousarray(y[scan]),
                np.ascontiguousarray(centre[scan]),
                g.half,
                g.n,
            )
        along, lateral = _kernel.drop_onto(g.xr, g.yr, g.seg, g.sr, x, y, near, g.n)
    else:
        xr = np.concatenate([track.x_m, track.x_m[:1]])
        yr = np.concatenate([track.y_m, track.y_m[:1]])
        along, lateral = trk.project_onto(xr, yr, x, y, guess, closed=True)
    return np.mod(along, track.length_m), np.asarray(lateral)


@dataclass
class LayBase:

    n: int
    okxy: np.ndarray
    xf: np.ndarray
    yf: np.ndarray
    lat0: np.ndarray
    lng0: np.ndarray
    disc: np.ndarray
    idx: np.ndarray
    n_kin: int
    inside: np.ndarray
    a_in: np.ndarray
    w_in: np.ndarray
    at_rows: np.ndarray
    hi_at: np.ndarray
    head: np.ndarray
    tail: np.ndarray
    still: np.ndarray


def lay_base(geom: Any, kin: pa.Table) -> LayBase | None:
    from .tyres_frame import FILL_MAX_S, STILL_SPEED_MS

    if geom is None or len(geom) < 2:
        return None
    lat, lng = frm.ground_series(geom)
    lat = np.asarray(lat, float).copy()
    lng = np.asarray(lng, float).copy()
    still_g = np.nan_to_num(geom.speed, nan=0.0) < STILL_SPEED_MS
    lat[still_g & ~np.isfinite(lat)] = 0.0
    lng[still_g & ~np.isfinite(lng)] = 0.0
    n = len(geom)
    okxy = np.isfinite(geom.x) & np.isfinite(geom.y)
    disc = np.asarray(geom.discard, bool) if len(geom.discard) == n else np.zeros(n, bool)
    usable = np.isfinite(lat) & np.isfinite(lng) & ~disc
    idx = np.flatnonzero(usable)
    t = np.asarray(kin.column("t_session_s").to_numpy(zero_copy_only=False), float)
    n_kin = len(t)
    speed = (
        np.asarray(kin.column("speed_ms").to_numpy(zero_copy_only=False), float)
        if "speed_ms" in kin.schema.names
        else np.full(n_kin, np.nan)
    )
    still = np.nan_to_num(speed, nan=0.0) < STILL_SPEED_MS
    base = dict(
        n=n,
        okxy=okxy,
        xf=np.ascontiguousarray(geom.x[okxy], dtype=float),
        yf=np.ascontiguousarray(geom.y[okxy], dtype=float),
        lat0=lat,
        lng0=lng,
        disc=disc,
        idx=idx,
        n_kin=n_kin,
        still=still,
    )
    none = np.zeros(n_kin, bool)
    if len(idx) == 0 or n_kin == 0:
        nothing = np.zeros(0, np.int64)
        return LayBase(
            **base,
            inside=none,
            a_in=nothing,
            w_in=np.zeros(0),
            at_rows=nothing,
            hi_at=nothing,
            head=none.copy(),
            tail=none.copy(),
        )
    ts = geom.t[idx]
    hard = disc if len(disc) == len(geom.t) else np.zeros(len(geom.t), bool)
    n_hard = np.concatenate([[0], np.cumsum(hard)])
    m = len(ts)
    hi = np.searchsorted(ts, t, side="left")
    exact = (hi < m) & (ts[np.minimum(hi, m - 1)] == t)
    a = np.clip(hi - 1, 0, m - 1)
    b = np.clip(hi, 0, m - 1)
    between = (hi > 0) & (hi < m)
    span = ts[b] - ts[a]
    clean = n_hard[idx[b]] - n_hard[idx[a] + 1] == 0
    inside = between & (span <= FILL_MAX_S) & clean
    w = np.where(span > 0, (t - ts[a]) / np.where(span > 0, span, 1.0), 0.0)
    w = np.clip(w, 0.0, 1.0)
    at_rows = np.flatnonzero(exact)
    return LayBase(
        **base,
        inside=inside,
        a_in=a[inside],
        w_in=w[inside],
        at_rows=at_rows,
        hi_at=hi[at_rows],
        head=(hi == 0) & ~exact & (ts[0] - t <= FILL_MAX_S),
        tail=(hi >= m) & (t - ts[-1] <= FILL_MAX_S),
    )


def lay_on(
    base: LayBase, track: TrackModel, *, compiled: bool = True
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None:
    from .tyres_frame import OFF_LINE_M

    lat = base.lat0.copy()
    lng = base.lng0.copy()
    on_line = np.zeros(base.n, dtype=bool)
    if base.n:
        s = np.full(base.n, np.nan)
        off = np.full(base.n, np.nan)
        if base.okxy.any() and track.n >= 3:
            s[base.okxy], off[base.okxy] = project_fixes(track, base.xf, base.yf, compiled=compiled)
        on_line = np.isfinite(s) & (np.abs(np.nan_to_num(off, nan=np.inf)) <= OFF_LINE_M)
        if on_line.any():
            g = track_grid(track)
            at = np.interp(s[on_line], track.s_m, g.left, period=track.length_m)
            up = np.interp(s[on_line], track.s_m, g.grade, period=track.length_m)
            lat[on_line] = bankmod.to_tyres_frame(lat[on_line], at)
            lng[on_line] = lng[on_line] + up
    lat[base.disc] = np.nan
    lng[base.disc] = np.nan
    if not np.array_equal(np.flatnonzero(np.isfinite(lat) & np.isfinite(lng)), base.idx):
        return None
    n = base.n_kin
    out_lat = np.full(n, np.nan)
    out_lng = np.full(n, np.nan)
    on = np.zeros(n, dtype=bool)
    idx = base.idx
    if len(idx) and n:
        la, lo_, ln_ = lat[idx], lng[idx], on_line[idx]
        a = base.a_in
        b = a + 1
        w = base.w_in
        out_lat[base.inside] = (1.0 - w) * la[a] + w * la[b]
        out_lng[base.inside] = (1.0 - w) * lo_[a] + w * lo_[b]
        on[base.inside] = np.where(w < 0.5, ln_[a], ln_[b])
        out_lat[base.at_rows] = la[base.hi_at]
        out_lng[base.at_rows] = lo_[base.hi_at]
        on[base.at_rows] = ln_[base.hi_at]
        last = len(idx) - 1
        for sel, j in ((base.head, 0), (base.tail, last)):
            out_lat[sel], out_lng[sel], on[sel] = la[j], lo_[j], ln_[j]
    hole = ~(np.isfinite(out_lat) & np.isfinite(out_lng))
    out_lat = np.where(hole & base.still, 0.0, out_lat)
    out_lng = np.where(hole & base.still, 0.0, out_lng)
    gone = hole & ~base.still
    out_lat[gone] = np.nan
    out_lng[gone] = np.nan
    return out_lat, out_lng, on & ~hole, gone


@dataclass
class SessionLay:

    has_kin: bool
    layout: str | None
    session_id: str
    base: LayBase | None
    pace_kin: Any = None


def session_lay(root: str, session_id: str, inputs: Callable[[], Any]) -> SessionLay:
    from ..statespace import of_run
    from ..cleaning import session_fingerprint

    def make() -> SessionLay:
        heat = inputs()
        if heat.kin is None:
            return SessionLay(False, heat.layout, heat.session_id, None)
        cols = [c for c in PACE_COLUMNS if c in heat.kin.schema.names]
        return SessionLay(
            True,
            heat.layout,
            heat.session_id,
            lay_base(heat.geom, heat.kin),
            heat.kin.select(cols).combine_chunks(),
        )

    got: SessionLay = of_run(
        ("session_lay", str(root), str(session_id), session_fingerprint(root, session_id)), make
    )
    return got


def laid_columns_of(
    lay: SessionLay, track: TrackModel, inputs: Callable[[], Any]
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None:
    from .tyres_frame import laid_columns

    if lay.base is None:
        return None
    got = lay_on(lay.base, track)
    if got is None:
        heat = inputs()
        return laid_columns(heat.geom, heat.kin, track)
    return got
