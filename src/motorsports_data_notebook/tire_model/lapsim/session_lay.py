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

from ...tire_etl.telemetry import ContinuousClockPlan
from . import _kernel
from . import bank as bankmod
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
    interpolation: ContinuousClockPlan
    still: np.ndarray
    hard: np.ndarray


def lay_base(geom: Any, kin: pa.Table) -> LayBase | None:
    from .tyres_frame import heat_clock_plan, kinematics_masks, session_series

    if geom is None or len(geom) < 2:
        return None
    series = session_series(geom, None)
    n = len(geom)
    okxy = np.isfinite(geom.x) & np.isfinite(geom.y)
    t = np.asarray(kin.column("t_session_s").to_numpy(zero_copy_only=False), float)
    still, hard = kinematics_masks(kin, refined=geom.refined)
    interpolation, rejected = heat_clock_plan(series, t)
    return LayBase(
        n=n,
        okxy=okxy,
        xf=np.ascontiguousarray(geom.x[okxy], dtype=float),
        yf=np.ascontiguousarray(geom.y[okxy], dtype=float),
        lat0=series.lat_g,
        lng0=series.long_g,
        disc=series.hard,
        interpolation=interpolation,
        still=still,
        hard=hard | rejected,
    )


def lay_on(
    base: LayBase, track: TrackModel, *, compiled: bool = True
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None:
    from .tyres_frame import OFF_LINE_M, finish_laid_columns, interpolate_on_clock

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
    if not np.array_equal(
        np.flatnonzero(np.isfinite(lat) & np.isfinite(lng)), base.interpolation.idx
    ):
        return None
    out_lat, out_lng, on = interpolate_on_clock(base.interpolation, lat, lng, on_line)
    return finish_laid_columns(out_lat, out_lng, on, base.still, base.hard)


@dataclass
class SessionLay:

    has_kin: bool
    layout: str | None
    session_id: str
    base: LayBase | None
    pace_kin: Any = None


def session_lay(root: str, session_id: str, inputs: Callable[[], Any]) -> SessionLay:
    from ..statespace import of_run
    from ...tire_etl.telemetry import TelemetryReader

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
        ("session_lay", TelemetryReader(root).signature, str(session_id)), make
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
