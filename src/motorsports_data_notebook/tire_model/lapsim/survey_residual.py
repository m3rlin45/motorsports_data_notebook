"""The road's surface off the per-station plane: a residual grid (#251).

The survey's tables describe the road across each station as a plane:
height ``z_m + d·tan(bank_rad)`` at ``d`` metres left of the reference line
(the plane :meth:`.survey_path.SurveyTrack.path` uses). This module measures
what the real surface does beyond that plane, from the raw LiDAR ground
points, and writes it as an optional layer beside each table
(``data/lapsim/survey/fuji_gp_residual.npz`` and
``fuji_gp_pit_residual.npz``; read by :func:`.survey_path.read_residual`):

1. **Points.** The ground points (class 2 and the road's class-1 returns
   within :data:`.survey.GROUND_DZ_M` of the ground model) in the corridor of
   the track and of the pit lane, read one tile at a time.
2. **Where they are.** Each point's station ``s`` and offset ``d`` on the
   smooth reference line (the nearest station, then Newton steps on the
   clothoids), and its height minus the plane at that ``(s, d)``.
3. **Flight strips.** The survey's flight strips disagree in height by up to
   7 cm (by flight line, along the line and with the scan angle), which is
   more than the surface's own shape; a cell's median mixes them. They are
   levelled as the table's profiles were fitted (:mod:`.survey_strips`:
   each strip's offset from the others per :data:`STRIP_BLOCK_M` of ``s``,
   the level over ±:data:`DATUM_HALF_M` the ground model's), so that the
   plane and the grid share one datum. A surface feature is seen by every
   strip alike and is not taken out.
4. **The grid.** One row per station (the cell from half a station before
   to half after), cells every :data:`RES_DD_M` across on a uniform ``d``
   axis; the value is the median of the points' residuals in the cell,
   with the count and the points' robust spread. A cell is on the surface
   from the right limit's (or kerb's or island's) outer side to the left
   one's; outside it, or with fewer than :data:`RES_MIN_POINTS` points, it
   is empty. Each cell has a kind (:data:`.survey_path.RESIDUAL_KINDS`:
   asphalt, paint, raised or flat kerb, island, merge area), so that a
   crown can be read on the asphalt alone.

:func:`analyse` reads the grid back for the gate's report: the noise (split
halves of each cell's points), the crown across each station (a parabola
across the asphalt), the cross-slope's bias and the coherent features.
"""

from __future__ import annotations

import json
import logging
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

from . import survey as sv
from . import survey_path as spth
from .survey_strips import (
    DATUM_HALF_M,
    EDGE_MARGIN_M,
    STRIP_BLOCK_M,
    STRIP_ITERATIONS,
    STRIP_SMOOTH_BLOCKS,
    POINT_MAX_M,
    GroundPoints,
    StripAdjustment,
    StripModel,
    _col,
    _medians,
    _outer,
    adjust_strips,
    collect_points,
    locate_points,
)

logger = logging.getLogger(__name__)

#: Cell width across (m); the rows are the stations (1 m).
RES_DD_M = 0.5
#: Fewest points for a cell's value.
RES_MIN_POINTS = 5
#: The crown is read this far inside the edges (m), clear of the painted line.
CROWN_MARGIN_M = 0.75
CROWN_MIN_CELLS = 8
#: A crown stretch counts only stations whose crown is this well known (m).
CROWN_MAX_SD_M = 0.003
#: Coherent features: cells off the plane by more than this (m) ...
FEATURE_MIN_M = 0.01
#: ... in a connected group of at least this many cells.
FEATURE_MIN_CELLS = 6
#: A crown stretch: the crown over 11 stations at least this (m).
CROWN_STRETCH_M = 0.005
CROWN_STRETCH_MIN_M = 20


def residual_path(table_path: Path) -> Path:
    """The residual grid beside a table (``<stem>_residual.npz``)."""
    return spth.residual_path_for(table_path)


# ------------------------------------------------------------------ the grid


@dataclass
class Grid:
    """A residual grid being built (see :class:`.survey_path.ResidualGrid`)."""

    residual_m: np.ndarray  # (stations, cells), NaN where empty
    count: np.ndarray
    spread_m: np.ndarray
    kind: np.ndarray
    d0: float
    dd: float
    closed: bool
    table: str
    meta: dict[str, Any] = field(default_factory=dict)


def cell_kinds(c: dict[str, np.ndarray], d_axis: np.ndarray) -> np.ndarray:
    """Each cell's kind by its centre (:data:`.survey_path.RESIDUAL_KINDS`):
    asphalt inside the edges (the merge area beyond a blend line apart),
    paint from the edge to the line's outer side, then a raised or flat
    kerb or an island to its outer side; off the surface beyond."""
    K = spth.RESIDUAL_KIND_CODES
    n = len(c["s_m"])
    kind = np.full((n, len(d_axis)), K["off"], np.uint8)
    for side, sign in (("left", 1.0), ("right", -1.0)):
        out = sign * d_axis[None, :]  # outward from the line, this side
        here = out >= 0 if side == "left" else out > 0
        edge = _col(c, f"{side}_m", n)[:, None]
        paint = np.nan_to_num(_col(c, f"{side}_paint_m", n))[:, None]
        kerb = _col(c, f"{side}_kerb_m", n)[:, None]
        island = _col(c, f"{side}_island_m", n)[:, None]
        limit = _col(c, f"{side}_limit_m", n)[:, None]
        blend = _col(c, f"{side}_blend_m", n)[:, None]
        kinds = (
            np.asarray(c[f"{side}_kerb_kind"], dtype=object)
            if f"{side}_kerb_kind" in c
            else np.full(n, "", dtype=object)
        )
        raised = np.array([str(v) == "raised" for v in kinds])[:, None]
        k = np.full(kind.shape, K["off"], np.uint8)
        beyond = np.nan_to_num(np.fmax(np.fmax(kerb, island), limit), nan=-np.inf)
        k[out <= beyond] = K["paint"]  # the limit's own reach: paint unless below
        k[np.isfinite(kerb) & (out > edge + paint) & (out <= kerb)] = K["kerb_flat"]
        k[np.isfinite(kerb) & raised & (out > edge + paint) & (out <= kerb)] = K["kerb_raised"]
        k[np.isfinite(island) & (out > edge + paint) & (out <= island)] = K["island"]
        k[(out > edge) & (out <= edge + paint)] = K["paint"]
        k[out <= edge] = K["asphalt"]
        k[(out <= edge) & np.isfinite(blend) & (out > blend)] = K["merge"]
        kind = np.where(here, k, kind)
    return kind


def build_grid(
    track: spth.SurveyTrack,
    pts: GroundPoints,
    *,
    table: str,
    seed: int = 0,
    strips: StripModel | None = None,
) -> tuple[Grid, dict[str, Any]]:
    """The residual grid of one table from the ground points, and the
    workings :func:`analyse` reads (per point: station, offset, residual,
    strip, tile). ``strips``: the flight strips' levelling the table's
    profiles were fitted on (:func:`.survey_strips.refit_track`), so that
    the plane and the grid share its datum; without it the strips are
    levelled here (:func:`.survey_strips.adjust_strips`, the strips' mean
    level)."""
    c = track.columns
    n = len(track.s)
    s, d, plane, miss = locate_points(track, pts.east, pts.north)
    st = np.round(s / track.h).astype(np.int64)
    st = st % n if track.closed else np.clip(st, 0, n - 1)
    left, right = _outer(c, "left"), _outer(c, "right")
    res = pts.z - plane
    on = (miss <= 0.5 * track.h) & (d <= left[st]) & (d >= -right[st])
    on &= np.abs(res) <= POINT_MAX_M
    s, d, res, st = s[on], d[on], res[on], st[on]
    src, tile = pts.source[on], pts.tile[on]
    dd = RES_DD_M
    j_lo = int(np.floor(np.nanmin(-right) / dd + 0.5))
    j_hi = int(np.ceil(np.nanmax(left) / dd - 0.5))
    d0 = j_lo * dd
    nd = j_hi - j_lo + 1
    jj = np.clip(np.round(d / dd).astype(np.int64) - j_lo, 0, nd - 1)
    cell = st * nd + jj
    edge_l, edge_r = track.left_m[st], track.right_m[st]
    level = (d < edge_l - EDGE_MARGIN_M) & (d > -edge_r + EDGE_MARGIN_M)
    if strips is None:
        adj = adjust_strips(s, cell, res, src, level, track.length_m, track.closed)
    else:
        adj = StripAdjustment(strips.correction(s, src), strips.offsets, np.zeros(0))
    r = res - adj.correction
    # the grid
    u, med, cnt = _medians(cell, r)
    value = np.full(n * nd, np.nan)
    count = np.zeros(n * nd, np.int64)
    value[u] = med
    count[u] = cnt
    dev = np.abs(r - value[cell])
    u2, mad, _ = _medians(cell, dev)
    spread = np.full(n * nd, np.nan)
    spread[u2] = 1.4826 * mad
    value[count < RES_MIN_POINTS] = np.nan
    spread[count < RES_MIN_POINTS] = np.nan
    d_axis = d0 + dd * np.arange(nd)
    kind = cell_kinds(c, d_axis)
    off = kind == spth.RESIDUAL_KIND_CODES["off"]
    grid = Grid(
        residual_m=np.where(off, np.nan, value.reshape(n, nd)),
        count=count.reshape(n, nd),
        spread_m=spread.reshape(n, nd),
        kind=kind,
        d0=d0,
        dd=dd,
        closed=track.closed,
        table=table,
    )
    work = {
        "s": s,
        "d": d,
        "st": st,
        "cell": cell,
        "r": r,
        "r_raw": res,
        "src": src,
        "tile": tile,
        "level": level,
        "adjust": adj,
        "seed": seed,
    }
    return grid, work


def grid_arrays(grid: Grid, meta: dict[str, Any]) -> dict[str, np.ndarray]:
    """The arrays of the committed file (:func:`.survey_path.read_residual`):
    millimetres as int16 with :data:`.survey_path.RESIDUAL_EMPTY` where
    empty, the count (uint8, capped at 255), the spread in millimetres
    (uint8, capped; 0 where empty), the kind, and the meta as UTF-8 JSON."""
    mm = np.round(grid.residual_m * 1000.0)
    val = np.where(np.isfinite(mm), np.clip(mm, -32767, 32767), spth.RESIDUAL_EMPTY)
    spread = np.round(np.where(np.isfinite(grid.residual_m), grid.spread_m, 0.0) * 1000.0)
    blob = json.dumps(meta, ensure_ascii=False, sort_keys=True, separators=(",", ":"))
    return {
        "meta": np.frombuffer(blob.encode("utf-8"), dtype=np.uint8),
        "residual_mm": val.astype(np.int16),
        "count": np.minimum(grid.count, 255).astype(np.uint8),
        "spread_mm": np.clip(spread, 0, 255).astype(np.uint8),
        "kind": grid.kind.astype(np.uint8),
    }


def write_grid(path: Path, grid: Grid, meta: dict[str, Any]) -> Path:
    """Write the grid as a compressed ``.npz`` that is the same bytes for the
    same grid."""
    from ...track3d import write_npz

    return write_npz(path, grid_arrays(grid, meta))


# ------------------------------------------------------------------ the analysis


@dataclass
class Analysis:
    noise_m: float  # split-half noise of a cell's median, robust
    noise_raw_m: float  # the same before the strips were levelled
    point_sd_m: float  # points about their cell's median, robust
    point_sd_raw_m: float
    strip_offsets: list[tuple[int, float, float]]  # (strip, median, p5–p95 half-range)
    asphalt_rms_m: float
    asphalt_p95_m: float
    asphalt_max_m: float
    asphalt_max_at: tuple[float, float]
    crown_m: np.ndarray  # per station, + crowned (middle above the edges' chord)
    crown_sd_m: np.ndarray
    slope_bias: np.ndarray  # per station, the residual's slope across (m/m)
    crown_stretches: list[dict[str, Any]]
    features: list[dict[str, Any]]  # off the plane
    shape_features: list[dict[str, Any]]  # off each station's own line across
    shape_rms_m: float
    shape_p95_m: float
    paint_bias_m: float
    tiles_step_m: float


def split_half_noise(work: dict[str, Any], r: np.ndarray, sel: np.ndarray) -> float:
    """The noise of a cell's median: the points of each cell split in two at
    random (seeded), the halves' medians differenced; half their robust
    spread (a median of half the points is √2 noisier, and their difference
    √2 more)."""
    rng = np.random.default_rng(int(work["seed"]))
    half = rng.integers(0, 2, len(r))
    cell = work["cell"]
    out = []
    for h in (0, 1):
        m = sel & (half == h)
        u, med, cnt = _medians(cell[m], r[m])
        out.append(dict(zip(u[cnt >= 3].tolist(), med[cnt >= 3].tolist())))
    common = sorted(set(out[0]) & set(out[1]))
    if not common:
        return float("nan")
    diff = np.array([out[0][k] - out[1][k] for k in common])
    return float(1.4826 * np.median(np.abs(diff - np.median(diff))) / 2.0)


def _point_sd(work: dict[str, Any], r: np.ndarray, sel: np.ndarray) -> float:
    cell = work["cell"][sel]
    u, med, _ = _medians(cell, r[sel])
    dev = r[sel] - med[np.searchsorted(u, cell)]
    return float(1.4826 * np.median(np.abs(dev)))


def crowns(
    grid: Grid, track: spth.SurveyTrack, noise_m: float
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Per station, a parabola ``a + b·x + c·x²`` across the asphalt cells
    (kerbs, paint, merge area and :data:`CROWN_MARGIN_M` inside the edges
    left out; ``x`` from the middle of the cells fitted): the crown, the
    height of the middle above the chord across the cells fitted
    (``−c·w²/4``, ``w`` their span; positive crowned, negative dished), its
    noise from the cells' and the slope ``b`` (the plane's cross-slope's
    bias where the residual leans)."""
    n, nd = grid.residual_m.shape
    d_axis = grid.d0 + grid.dd * np.arange(nd)
    crown = np.full(n, np.nan)
    sd = np.full(n, np.nan)
    slope = np.full(n, np.nan)
    asphalt = grid.kind == spth.RESIDUAL_KIND_CODES["asphalt"]
    for i in range(n):
        L, R = track.left_m[i], track.right_m[i]
        m = (
            asphalt[i]
            & np.isfinite(grid.residual_m[i])
            & (d_axis < L - CROWN_MARGIN_M)
            & (d_axis > -R + CROWN_MARGIN_M)
        )
        if m.sum() < CROWN_MIN_CELLS:
            continue
        lo, hi = d_axis[m].min() - grid.dd / 2, d_axis[m].max() + grid.dd / 2
        mid, hw = (lo + hi) / 2.0, (hi - lo) / 2.0
        x = d_axis[m] - mid
        X = np.c_[np.ones_like(x), x, x * x]
        coef, *_ = np.linalg.lstsq(X, grid.residual_m[i, m], rcond=None)
        cov = np.linalg.inv(X.T @ X)
        crown[i] = -coef[2] * hw * hw
        sd[i] = noise_m * float(np.sqrt(cov[2, 2])) * hw * hw
        slope[i] = coef[1]
    return crown, sd, slope


def _smooth(v: np.ndarray, half: int, closed: bool) -> np.ndarray:
    ok = np.isfinite(v)
    k = np.ones(2 * half + 1)
    if closed:
        a = np.r_[v[-half:], v, v[:half]]
        o = np.r_[ok[-half:], ok, ok[:half]]
        num = np.convolve(np.where(o, a, 0.0), k, "valid")
        den = np.convolve(o.astype(float), k, "valid")
    else:
        num = np.convolve(np.where(ok, v, 0.0), k, "same")
        den = np.convolve(ok.astype(float), k, "same")
    return np.asarray(np.where(den >= half, num / np.maximum(den, 1.0), np.nan))


def _components(mask: np.ndarray, closed: bool) -> list[np.ndarray]:
    """Connected groups (4-neighbour; rows wrap on a closed line) of
    ``mask``'s cells, as flat indices."""
    n, nd = mask.shape
    label = -np.ones(mask.size, np.int64)
    flat = mask.reshape(-1)
    out: list[np.ndarray] = []
    for start in np.flatnonzero(flat):
        if label[start] >= 0:
            continue
        stack = [int(start)]
        label[start] = len(out)
        members = []
        while stack:
            q = stack.pop()
            members.append(q)
            i, j = divmod(q, nd)
            for di, dj in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                ii, jj = i + di, j + dj
                if closed:
                    ii %= n
                if not (0 <= ii < n and 0 <= jj < nd):
                    continue
                p = ii * nd + jj
                if flat[p] and label[p] < 0:
                    label[p] = len(out)
                    stack.append(p)
        out.append(np.array(sorted(members)))
    return out


def detrend(g: np.ndarray, asp: np.ndarray, d_axis: np.ndarray) -> np.ndarray:
    """The residual less each station's least-squares line across its
    asphalt cells (``a + b·d``): the surface's shape, without the plane's
    tilt and level at that station."""
    out = np.full_like(g, np.nan)
    for i in range(g.shape[0]):
        m = asp[i] & np.isfinite(g[i])
        if m.sum() < 3:
            continue
        b, a = np.polyfit(d_axis[m], g[i, m], 1)
        out[i] = np.where(asp[i], g[i] - (a + b * d_axis), np.nan)
    return out


def _features(
    g: np.ndarray,
    asp: np.ndarray,
    grid: Grid,
    track: spth.SurveyTrack,
    work: dict[str, Any],
) -> list[dict[str, Any]]:
    """Groups of :data:`FEATURE_MIN_CELLS` or more connected asphalt cells
    beyond ±:data:`FEATURE_MIN_M`, largest first, with the flight strips
    that see each (their own medians over it) and the LAS tiles in it."""
    d_axis = grid.d0 + grid.dd * np.arange(g.shape[1])
    cell, r = work["cell"], work["r"]
    feats = []
    for sign in (1.0, -1.0):
        mask = asp & (sign * np.nan_to_num(g) > FEATURE_MIN_M)
        for comp in _components(mask, grid.closed):
            if len(comp) < FEATURE_MIN_CELLS:
                continue
            ii, jj = np.divmod(comp, g.shape[1])
            vals = g[ii, jj]
            pk = int(np.argmax(sign * vals))
            member = np.zeros(g.size, bool)
            member[comp] = True
            pm = member[cell]
            seen = []
            for sid in np.unique(work["src"][pm]):
                q = pm & (work["src"] == sid)
                if q.sum() >= 10:
                    seen.append(float(np.median(r[q])))
            rows = np.unique(ii)
            width = float(np.mean(track.left_m[rows] + track.right_m[rows]))
            feats.append(
                {
                    "s_from": float(track.s[rows].min()),
                    "s_to": float(track.s[rows].max()),
                    "rows": int(len(rows)),
                    "d_from": float(d_axis[jj].min() - grid.dd / 2),
                    "d_to": float(d_axis[jj].max() + grid.dd / 2),
                    "across": float(len(comp) / len(rows) * grid.dd / width),
                    "cells": int(len(comp)),
                    "mean_mm": float(1000 * vals.mean()),
                    "peak_mm": float(1000 * vals[pk]),
                    "peak_s": float(track.s[ii[pk]]),
                    "peak_d": float(d_axis[jj[pk]]),
                    "strips": len(seen),
                    "strip_spread_mm": float(1000 * (max(seen) - min(seen))) if seen else np.nan,
                    "tiles": int(len(np.unique(work["tile"][pm]))),
                }
            )
    feats.sort(key=lambda f: -abs(f["peak_mm"]) * f["cells"] ** 0.5)
    return feats


def analyse(grid: Grid, track: spth.SurveyTrack, work: dict[str, Any]) -> Analysis:
    """The grid's noise, levels, crowns and features (see the module)."""
    K = spth.RESIDUAL_KIND_CODES
    r, r_raw, level = work["r"], work["r_raw"], work["level"]
    noise = split_half_noise(work, r, level)
    noise_raw = split_half_noise(work, r_raw, level)
    psd = _point_sd(work, r, level)
    psd_raw = _point_sd(work, r_raw, level)
    # each strip's offset from the others before levelling
    cell = work["cell"]
    u, med, _ = _medians(cell[level], r[level])
    dev_raw = r_raw[level] - med[np.searchsorted(u, cell[level])]
    strips = []
    for sid in np.unique(work["src"][level]):
        m = work["src"][level] == sid
        if m.sum() < 1000:
            continue
        v = dev_raw[m]
        p5, p50, p95 = np.percentile(v, [5, 50, 95])
        strips.append((int(sid), float(p50), float((p95 - p5) / 2)))
    # the asphalt's cells
    g = grid.residual_m
    asp = np.isin(grid.kind, (K["asphalt"], K["merge"])) & np.isfinite(g)
    va = g[asp]
    ai = np.unravel_index(np.argmax(np.where(asp, np.abs(g), -1.0)), g.shape)
    d_axis = grid.d0 + grid.dd * np.arange(g.shape[1])
    crown, crown_sd, slope = crowns(grid, track, noise)
    # crown stretches: the crown over 11 stations past CROWN_STRETCH_M for 20 m
    # or more, on the stations where it is well known
    firm = np.where(crown_sd <= CROWN_MAX_SD_M, crown, np.nan)
    c11 = _smooth(firm, 5, grid.closed)
    stretches = []
    for sign in (1.0, -1.0):
        for a, b in sv.runs(np.nan_to_num(sign * c11) >= CROWN_STRETCH_M):
            k = np.arange(a, b) % len(crown)
            if len(k) < CROWN_STRETCH_MIN_M / track.h:
                continue
            stretches.append(
                {
                    "s_from": float(track.s[k[0]]),
                    "s_to": float(track.s[k[-1]]),
                    "crown_mm": float(1000 * np.nanmedian(firm[k])),
                    "peak_mm": float(1000 * firm[k][np.nanargmax(sign * firm[k])]),
                    "sd_mm": float(1000 * np.nanmedian(crown_sd[k])),
                    "slope_bias_pct": float(100 * np.nanmedian(slope[k])),
                }
            )
    stretches.sort(key=lambda x: x["s_from"])
    # coherent features on the asphalt: off the plane, and off each
    # station's own line across (the shape alone, the plane's tilt and level
    # taken out)
    feats = _features(g, asp, grid, track, work)
    detr = detrend(g, asp, d_axis)
    shape = _features(detr, asp, grid, track, work)
    # paint against the asphalt beside it (a range bias of bright returns)
    pb = []
    for i in range(g.shape[0]):
        row, kr = g[i], grid.kind[i]
        for jp in np.flatnonzero(kr == K["paint"]):
            for nb in (jp - 1, jp + 1):
                if 0 <= nb < len(row) and kr[nb] == K["asphalt"] and np.isfinite(row[nb]):
                    if np.isfinite(row[jp]):
                        pb.append(row[jp] - row[nb])
    paint_bias = float(np.median(pb)) if pb else float("nan")
    # steps at tile seams: cells holding points of two tiles, the tiles' medians apart
    tstep = []
    tl = work["tile"]
    key = cell * 64 + tl
    u3, m3, c3 = _medians(key[level], r[level])
    cells3 = u3 // 64
    dup = np.flatnonzero((np.diff(cells3) == 0) & (c3[:-1] >= 5) & (c3[1:] >= 5))
    if len(dup):
        tstep = list(m3[dup + 1] - m3[dup])
    return Analysis(
        noise_m=noise,
        noise_raw_m=noise_raw,
        point_sd_m=psd,
        point_sd_raw_m=psd_raw,
        strip_offsets=strips,
        asphalt_rms_m=float(np.sqrt(np.mean(va**2))) if len(va) else float("nan"),
        asphalt_p95_m=float(np.percentile(np.abs(va), 95)) if len(va) else float("nan"),
        asphalt_max_m=float(g[ai]),
        asphalt_max_at=(float(track.s[ai[0]]), float(d_axis[ai[1]])),
        crown_m=crown,
        crown_sd_m=crown_sd,
        slope_bias=slope,
        crown_stretches=stretches,
        features=feats,
        shape_features=shape,
        shape_rms_m=float(np.sqrt(np.nanmean(detr[asp] ** 2))),
        shape_p95_m=float(np.nanpercentile(np.abs(detr[asp]), 95)),
        paint_bias_m=paint_bias,
        tiles_step_m=float(np.median(np.abs(tstep))) if tstep else float("nan"),
    )


def grid_meta(grid: Grid, track: spth.SurveyTrack, an: Analysis) -> dict[str, Any]:
    """What the committed file says of itself."""
    K = spth.RESIDUAL_KIND_CODES
    return {
        "format": spth.RESIDUAL_FORMAT,
        "table": grid.table,
        "closed": bool(grid.closed),
        "stations": int(grid.residual_m.shape[0]),
        "station_spacing_m": round(float(track.h), 9),
        "length_m": round(float(track.length_m), 6),
        "d0_m": float(grid.d0),
        "dd_m": float(grid.dd),
        "cells_across": int(grid.residual_m.shape[1]),
        "empty": int(spth.RESIDUAL_EMPTY),
        "kinds": {k: int(v) for k, v in K.items()},
        "plane": (
            "residual = ground height - (z_m + d * tan(bank_rad)) at the point's own (s, d) on "
            "the reference line, the height SurveyTrack.path() gives (z Hermite along the "
            "grade between stations, tan(bank) linear); the real surface is that plus the "
            "residual"
        ),
        "cell": (
            f"row i: the station s_m[i] +- half a station; column j: d = d0_m + j * dd_m "
            f"(+- {grid.dd / 2:g} m), positive left; value: the median of the ground points' "
            "residuals in the cell after the flight strips were levelled, in mm (int16; "
            f"{spth.RESIDUAL_EMPTY} where empty: off the surface or fewer than "
            f"{RES_MIN_POINTS} points); count: the points (capped at 255); spread_mm: their "
            "robust spread about the median (1.4826 MAD, capped at 255)"
        ),
        "strips": (
            f"each flight strip's height offset from the others removed first, as the table's "
            f"profiles were fitted (survey_strips.py): per {STRIP_BLOCK_M:g} m of s, the median "
            "over the asphalt cells two or more strips see of its median less the strips' mean, "
            f"smoothed over +-{STRIP_SMOOTH_BLOCKS} blocks, zero-mean per block, "
            f"{STRIP_ITERATIONS} iterations; the level over +-{DATUM_HALF_M:g} m the ground "
            "model's"
        ),
        "noise_mm": round(1000 * an.noise_m, 2),
        "noise_raw_mm": round(1000 * an.noise_raw_m, 2),
        "point_sd_mm": round(1000 * an.point_sd_m, 2),
        "point_sd_raw_mm": round(1000 * an.point_sd_raw_m, 2),
        "attribution": sv.ATTRIBUTION.replace(
            "Changes: ",
            "Changes: the ground points' heights off the per-station plane, gridded "
            "(lapsim/survey_residual.py); ",
        ),
    }


def analysis_items(an: Analysis, *, label: str, track: spth.SurveyTrack) -> tuple[list, list[str]]:
    """The gate report's items and notes for one grid."""
    from .gates import GateItem, md_table

    import pandas as pd

    items = []
    items.append(
        GateItem(
            f"{label}: residual grid's noise",
            None,
            f"a cell's median {1000 * an.noise_m:.1f} mm (split halves; "
            f"{1000 * an.noise_raw_m:.1f} mm before the strips were levelled); the points about "
            f"it {1000 * an.point_sd_m:.1f} mm ({1000 * an.point_sd_raw_m:.1f} mm before)",
            "reported",
            "Flight strips' offsets from the others before levelling (median; half the "
            "5–95 % range), mm: "
            + ", ".join(
                f"{sid}: {1000 * med:+.0f} (±{1000 * spr:.0f})"
                for sid, med, spr in an.strip_offsets
            )
            + ".",
        )
    )
    items.append(
        GateItem(
            f"{label}: the surface off the plane",
            None,
            f"asphalt cells rms {1000 * an.asphalt_rms_m:.1f} mm, 95 % within "
            f"{1000 * an.asphalt_p95_m:.1f} mm, largest {1000 * an.asphalt_max_m:+.0f} mm at s "
            f"{an.asphalt_max_at[0]:.0f} m, d {an.asphalt_max_at[1]:+.1f} m"
            + (
                f"; the painted line {1000 * an.paint_bias_m:+.1f} mm against the asphalt "
                "cell beside it (median)"
                if np.isfinite(an.paint_bias_m)
                else ""
            ),
            "reported",
        )
    )
    c = an.crown_m
    fin = np.isfinite(c)
    if fin.any():
        sig = np.abs(c[fin]) > 3 * an.crown_sd_m[fin]
        detail = (
            "Crown stretches (the crown over 11 stations past ±5 mm for 20 m or more, on "
            f"stations where its noise is under {1000 * CROWN_MAX_SD_M:.0f} mm; sd_mm: its "
            "noise a station):\n\n"
        )
        detail += md_table(pd.DataFrame(an.crown_stretches), floats="{:.1f}")
        items.append(
            GateItem(
                f"{label}: crown across",
                None,
                f"median {1000 * np.median(c[fin]):+.1f} mm (5–95 % {1000 * np.percentile(c[fin], 5):+.1f} "
                f"to {1000 * np.percentile(c[fin], 95):+.1f}); its noise {1000 * np.median(an.crown_sd_m[fin]):.1f} mm "
                f"a station; beyond 3 noise at {sig.mean():.0%} of stations; the plane's "
                f"cross-slope off the residual's by {100 * np.nanmedian(np.abs(an.slope_bias)):.3f} "
                f"points in the median (95 % within {100 * np.nanpercentile(np.abs(an.slope_bias), 95):.3f})",
                "reported",
                detail,
            )
        )
    cols = [
        "s_from",
        "s_to",
        "d_from",
        "d_to",
        "across",
        "cells",
        "mean_mm",
        "peak_mm",
        "peak_s",
        "peak_d",
        "strips",
        "strip_spread_mm",
        "tiles",
    ]

    def table(rows: list[dict[str, Any]]) -> str:
        df = pd.DataFrame(rows[:30])
        return md_table(df[cols] if len(df) else df, floats="{:.1f}")

    legend = (
        "The largest first (across: the share of the asphalt's width it covers; strips: how "
        "many flight strips see it, and their own medians' spread over it; tiles: LAS tiles "
        "in it):\n\n"
    )
    items.append(
        GateItem(
            f"{label}: coherent features",
            None,
            f"off the plane: {len(an.features)} groups of {FEATURE_MIN_CELLS}+ asphalt cells "
            f"past ±{1000 * FEATURE_MIN_M:.0f} mm; off each station's own line across (the "
            f"surface's shape: rms {1000 * an.shape_rms_m:.1f} mm, 95 % within "
            f"{1000 * an.shape_p95_m:.1f} mm): {len(an.shape_features)}",
            "reported",
            "Off the plane. "
            + legend
            + table(an.features)
            + "\n\nOff each station's own line across. "
            + legend
            + table(an.shape_features),
        )
    )
    notes = []
    if np.isfinite(an.tiles_step_m):
        notes.append(
            f"{label}: cells holding points of two LAS tiles: the tiles' medians differ by "
            f"{1000 * an.tiles_step_m:.1f} mm in the median (no seam step)."
        )
    return items, notes


# ------------------------------------------------------------------ the whole


def run_residuals(
    table_path: Path,
    pit_table_path: Path | None,
    las_files: list[Path],
    dem: sv.Raster,
    strips: dict[str, StripModel] | None = None,
    points: dict[str, GroundPoints] | None = None,
) -> tuple[list, list[str], dict[str, Any]]:
    """Both grids from the written tables: written beside them; the gate's
    items and notes, and the workings (for figures). ``strips``: the
    levelling each table was fitted on, by label (``"track"``, ``"pit
    lane"``); ``points``: the ground points already read in each table's
    corridor (else they are read here)."""
    tables = [(Path(table_path), True)]
    if pit_table_path is not None and Path(pit_table_path).exists():
        tables.append((Path(pit_table_path), False))
    tracks = [spth.SurveyTrack.load(p, closed=closed, residuals=False) for p, closed in tables]
    labels = ["pit lane" if not closed else "track" for _, closed in tables]
    if points is None or any(lb not in points for lb in labels):
        both = collect_points([t.columns for t in tracks], las_files, dem)
        points = {lb: both for lb in labels}
    items: list = []
    notes: list[str] = []
    out: dict[str, Any] = {}
    for (path, closed), track in zip(tables, tracks):
        label = "pit lane" if not closed else "track"
        grid, work = build_grid(
            track, points[label], table=path.name, strips=(strips or {}).get(label)
        )
        an = analyse(grid, track, work)
        meta = grid_meta(grid, track, an)
        written = write_grid(residual_path(path), grid, meta)
        size = written.stat().st_size
        it, nt = analysis_items(an, label=label, track=track)
        items += it
        notes += nt
        notes.append(
            f"Residual grid ({label}): {written} ({size / 1024:.0f} kB; "
            f"{grid.residual_m.shape[0]} stations x {grid.residual_m.shape[1]} cells of "
            f"{grid.dd:g} m from d {grid.d0:+.1f} m; {np.isfinite(grid.residual_m).sum()} cells "
            "with a value)."
        )
        out[label] = {"grid": grid, "track": track, "analysis": an, "path": written}
        logger.info("residual grid %s: %s", label, written)
    return items, notes, out
