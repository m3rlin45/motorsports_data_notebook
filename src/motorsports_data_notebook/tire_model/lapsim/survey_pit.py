"""The Fuji GP pit lane, surveyed from the same LiDAR as the track (#251).

The track's table (:mod:`.survey`) stops at the pit lanes' mouths: across
each, the track's right edge is closed by a taper from the painted island's
tip to the lane's outer line. This module surveys the lane between the two
mouths as a second reference line with its own stations, in the same
per-metre form as the track (``data/lapsim/survey/fuji_gp_pit.csv``,
:func:`run_pit_survey`, run by ``just tire-lapsim survey-fuji`` after the
track):

1. **Seed.** OpenStreetMap's pit-lane way (:data:`PIT_OSM_WAY`), cut to the
   stretch between the two mouths and carried :data:`SEED_EXTEND_M` past
   each end along its end segment. The way runs along the lane's left line,
   so the lane is walked twice (:func:`walk_lane`): once along the seed, then
   along the middle of what that walk found.
2. **Edges.** The walk is the track's (:func:`.survey.side_candidates`,
   :func:`.survey.choose_edge`, :func:`.survey.bridge_edge`, placed on the
   ground points by :func:`.survey.refine_walk`), along an open line. The
   lane's left edge is the first bright thing left of the lane: the painted
   island's edge line at the entry and the exit, the line painted at the base
   of the pit wall along the garages. The walk's right edge is the first
   bright thing right of it: the lane's edge line in front of the guard rail
   at the entry and the exit, and along the garages the line between the
   fast lane and the working lane (``lane_line_m``). Along the garages the
   working lane (the pit boxes' apron) is part of the lane: there its right
   edge is where the ground returns end at the garages' roofs
   (:func:`apron_edges`; a stretch where the left is the pit wall and the
   right reaches a building over open, paved ground).
3. **Line.** The centre line is the midpoint of the edges, smoothed over
   :data:`CENTRE_SMOOTH_M` and resampled every metre from the foot of the
   entry mouth's outer end to the foot of the exit mouth's outer end. At each
   mouth the lane's left edge is the track's right edge across the mouth
   (the taper, :class:`Join`): the lane and the track share that line, so the
   asphalt has neither a gap nor an overlap there (``left_join``,
   ``join_track_s_m``).
4. **Lines across the lane** (:func:`cross_lines`): painted lines across the
   fast lane, read on the intensity along the centre line: the pit-entry
   speed-limit line, the control line carried across the lane and the
   pit-exit speed-limit line.

The rest is the track's: elevation, grade, cross-slope from the ground
model. Stations where the lane's own ground has no returns (under a roof or
a bridge) are flagged (``covered``) and their edges bridged.
"""

from __future__ import annotations

import logging
import math
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

from . import survey as sv
from . import survey_line

logger = logging.getLogger(__name__)

#: The OSM way of the pit lane and the version the seed was read from.
PIT_OSM_WAY = 148621414
PIT_OSM_WAY_VERSION = 8

PIT_ATTRIBUTION = sv.ATTRIBUTION.replace(
    "Seed line for the search only: OpenStreetMap way 148622740 v9,",
    f"Seed line for the search only: OpenStreetMap way {PIT_OSM_WAY} v{PIT_OSM_WAY_VERSION} "
    "(the pit lane),",
)

#: The seed: the way's nodes whose foot on the track's centre line is
#: within this of the two mouths (outside them), carried this far past its
#: two ends along the end segments.
SEED_MARGIN_M = 40.0
SEED_EXTEND_M = 20.0
#: The section across the lane: out to this either side.
SECTION_HALF_M = 20.0
#: The centre line is smoothed over ± this.
CENTRE_SMOOTH_M = 10.0
#: The centre line is kept this far inside the lane's edges (a quarter of
#: the width where the lane is narrower than four times it), the clamped
#: stretch smoothed over ``± CENTRE_MARGIN_SMOOTH_M``.
CENTRE_MARGIN_M = 1.0
CENTRE_MARGIN_SMOOTH_M = 2.0
#: The working lane (:func:`apron_edges`): open ground from the walk's right
#: edge to a building's band of no return at least ``APRON_MIN_M`` and at
#: most ``APRON_MAX_M`` beyond it, beside a pit wall (no return within
#: ``WALL_NEAR_M`` beyond the left edge); runs shorter than ``APRON_RUN_M``
#: are dropped, gaps up to ``APRON_GAP_M`` bridged (a passage between two
#: garage blocks).
APRON_MIN_M = 4.0
APRON_MAX_M = 14.0
APRON_RUN_M = 30.0
APRON_GAP_M = 30.0
WALL_NEAR_M = 2.0
#: A station is covered where more than this share of the lane's section
#: (the edges ``COVER_INSET_M`` inside) has no ground return.
COVER_SHARE = 0.3
COVER_INSET_M = 0.5
#: Lines across the lane (:func:`cross_lines`): read every ``CROSS_STEP_M``
#: along the centre line, the median intensity across the fast lane
#: (``CROSS_INSET_M`` inside its sides) at least ``CROSS_RATIO`` times the
#: running median over ± ``CROSS_BACK_M``, the peak no wider than
#: ``CROSS_WIDTH_M`` at half height.
CROSS_STEP_M = 0.1
CROSS_INSET_M = 0.4
CROSS_RATIO = 1.6
CROSS_BACK_M = 4.0
CROSS_WIDTH_M = 0.8


# ------------------------------------------------------------------ open lines


def resample_open(
    east: np.ndarray, north: np.ndarray, ds: float = sv.DS_M
) -> tuple[np.ndarray, ...]:
    """An open line as points every ``ds`` or so of its length, both ends
    kept (the steps evened out): ``(east, north, s)``."""
    e, n = np.asarray(east, float), np.asarray(north, float)
    d = np.r_[0.0, np.cumsum(np.hypot(np.diff(e), np.diff(n)))]
    m = max(2, int(round(d[-1] / ds)) + 1)
    s = np.linspace(0.0, d[-1], m)
    return np.interp(s, d, e), np.interp(s, d, n), s


def moving_mean_open(a: np.ndarray, half: int) -> np.ndarray:
    """Mean over ``± half`` samples of an open series, the window cut at the
    ends."""
    a = np.asarray(a, float)
    if half <= 0:
        return a.copy()
    c = np.r_[0.0, np.cumsum(a)]
    i = np.arange(len(a))
    lo = np.maximum(0, i - half)
    hi = np.minimum(len(a), i + half + 1)
    return np.asarray((c[hi] - c[lo]) / (hi - lo))


def tangents_open(east: np.ndarray, north: np.ndarray, half: int = 3) -> tuple[np.ndarray, ...]:
    """Unit tangent ``(te, tn)`` of an open line, from the chord over
    ``± half`` samples (cut at the ends)."""
    n = len(east)
    i = np.arange(n)
    a, b = np.clip(i - half, 0, n - 1), np.clip(i + half, 0, n - 1)
    te, tn = east[b] - east[a], north[b] - north[a]
    k = np.maximum(np.hypot(te, tn), 1e-12)
    return te / k, tn / k


def grade_open(z: np.ndarray, ds: float, half_m: float) -> np.ndarray:
    """``dz/ds`` of an open profile by the central difference over
    ``± half_m`` (one-sided at the ends)."""
    n = len(z)
    k = max(1, int(round(half_m / ds)))
    i = np.arange(n)
    a, b = np.clip(i - k, 0, n - 1), np.clip(i + k, 0, n - 1)
    return np.asarray((z[b] - z[a]) / ((b - a) * ds))


def _fill(v: np.ndarray) -> np.ndarray:
    """NaNs of an open series filled linearly (held at the ends)."""
    ok = np.isfinite(v)
    if ok.all() or not ok.any():
        return np.asarray(v, float).copy()
    i = np.arange(len(v))
    return np.asarray(np.interp(i, i[ok], v[ok]))


def open_runs(mask: np.ndarray) -> list[tuple[int, int]]:
    """``[start, stop)`` of every run of True in an open series, in order."""
    return sorted(sv.runs(np.r_[np.asarray(mask, bool), False]))


# ------------------------------------------------------------------ the joins


@dataclass(frozen=True)
class Join:
    """Where the lane meets the track: across the lane's mouth the track's
    right edge runs from ``track_s_from_m`` to ``track_s_to_m`` (the track
    table's arc lengths) as a taper between the painted island's tip and the
    lane's outer line; the lane's left edge is that same line. ``name`` is
    ``"entry"`` (the lane leaves the track at the taper's end, the island's
    tip) or ``"exit"`` (it rejoins at the taper's start)."""

    name: str
    track_s_from_m: float
    track_s_to_m: float


def joins_from_mouths(mouths: list[dict[str, Any]]) -> tuple[Join, Join]:
    """The entry and the exit from the track survey's closed mouths
    (``Survey.meta["mouths"]``): on the right, closed at an opening's end
    (the lane leaves the track) and at an opening's start (it rejoins)."""
    entry = [m for m in mouths if m["side"] == "right" and str(m["reason"]).endswith("(end)")]
    exit_ = [m for m in mouths if m["side"] == "right" and str(m["reason"]).endswith("(start)")]
    if len(entry) != 1 or len(exit_) != 1:
        raise ValueError(f"expected one pit entry and one pit exit mouth, got {mouths}")
    return (
        Join("entry", float(entry[0]["s_from_m"]), float(entry[0]["s_to_m"])),
        Join("exit", float(exit_[0]["s_from_m"]), float(exit_[0]["s_to_m"])),
    )


class _Track:
    """The track's table: centre line, right edge and its lap length."""

    def __init__(self, cols: dict[str, np.ndarray]):
        self.c = cols
        self.s = np.asarray(cols["s_m"], float)
        self.length = float(self.s[-1] + np.median(np.diff(self.s)))

    def foot(self, e: np.ndarray, n: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """``(s, d)`` of points on the track's centre line."""
        return sv.project_closed(self.c["x_m"], self.c["y_m"], e, n)

    def beside(self, s_from: float, s_to: float, d: float) -> tuple[np.ndarray, np.ndarray]:
        """Points every metre from ``s_from`` to ``s_to`` at ``d`` metres left
        of the centre line."""
        ss = np.mod(np.linspace(s_from, s_to, max(2, int(round(s_to - s_from)) + 1)), self.length)
        te, tn = sv.tangents_closed(self.c["x_m"], self.c["y_m"], 3)
        cx = np.interp(ss, self.s, self.c["x_m"], period=self.length)
        cy = np.interp(ss, self.s, self.c["y_m"], period=self.length)
        nx = np.interp(ss, self.s, -tn, period=self.length)
        ny = np.interp(ss, self.s, te, period=self.length)
        k = np.hypot(nx, ny)
        return cx + nx / k * d, cy + ny / k * d

    def right_edge_at(self, s: float) -> tuple[float, float]:
        """The right edge's point at arc length ``s``."""
        ss = float(np.mod(s, self.length))
        return (
            float(np.interp(ss, self.s, self.c["right_x_m"], period=self.length)),
            float(np.interp(ss, self.s, self.c["right_y_m"], period=self.length)),
        )

    def right_edge_between(self, join: Join) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        """The right edge from the join's start to its end as a polyline
        (its two ends interpolated, the stations between kept):
        ``(east, north, s)``."""
        a, b = join.track_s_from_m, join.track_s_to_m
        span = float(np.mod(b - a, self.length))
        inner = np.mod(self.s - a, self.length)
        k = np.flatnonzero((inner > 1e-9) & (inner < span - 1e-9))
        k = k[np.argsort(inner[k])]
        ss = np.r_[a, a + inner[k], a + span]
        pts = [self.right_edge_at(v) for v in ss]
        return np.array([p[0] for p in pts]), np.array([p[1] for p in pts]), np.mod(ss, self.length)


# ------------------------------------------------------------------ the walk


def seed_line(
    osm: dict[str, Any],
    track: _Track,
    entry: Join,
    exit_: Join,
    *,
    way: int = PIT_OSM_WAY,
    plane: tuple[float, float] = sv.PLANE_VIII,
) -> tuple[np.ndarray, np.ndarray]:
    """The pit lane's seed: the OSM way's nodes (``way``, in plane
    rectangular ``plane``) from :data:`SEED_MARGIN_M` before the entry's
    mouth to as far past the exit's, carried :data:`SEED_EXTEND_M` past
    both ends, every metre, smoothed."""
    lat, lon, _ = sv.osm_line(osm, way)
    e, n = sv.latlon_to_jpc(lat, lon, plane)
    s, _ = track.foot(e, n)
    start = entry.track_s_from_m - SEED_MARGIN_M
    span = float(np.mod(exit_.track_s_to_m + SEED_MARGIN_M - start, track.length))
    keep = np.mod(s - start, track.length) <= span
    e, n = e[keep], n[keep]
    if len(e) < 3:
        raise ValueError("the pit lane's way has too few nodes between the mouths")
    # carried on beside the track, at the end nodes' offsets from it
    s0, d0 = track.foot(e[:1], n[:1])
    s1, d1 = track.foot(e[-1:], n[-1:])
    head = track.beside(float(s0[0]) - SEED_EXTEND_M, float(s0[0]) - 1.0, float(d0[0]))
    tail = track.beside(float(s1[0]) + 1.0, float(s1[0]) + SEED_EXTEND_M, float(d1[0]))
    e = np.r_[head[0], e, tail[0]]
    n = np.r_[head[1], n, tail[1]]
    e, n = sv._densify(e, n, 1.0)
    e, n, _ = resample_open(e, n)
    half = int(round(sv.SEED_SMOOTH_M / sv.DS_M))
    e, n, _ = resample_open(moving_mean_open(e, half), moving_mean_open(n, half))
    return e, n


@dataclass
class LaneWalk:
    """The walk along the lane: the track's :class:`.survey.Walk` (open), the
    sections' offsets and intensity, and the working lane's edge."""

    walk: sv.Walk
    offsets: np.ndarray
    profiles: np.ndarray
    apron: np.ndarray
    wall_left: np.ndarray
    apron_bridged: np.ndarray
    meta: dict[str, Any] = field(default_factory=dict)


def _candidates(
    prof: np.ndarray, offsets: np.ndarray, threshold: float | np.ndarray
) -> tuple[list[list[sv.Candidate]], list[list[sv.Candidate]], np.ndarray]:
    """Each station's candidates on each side (as :func:`.survey.walk_edges`)
    and the section index the walk started from (-1: none). ``threshold``:
    one split for every station or one per station."""
    splits = np.broadcast_to(np.asarray(threshold, float), (len(prof),))
    i0 = int(np.argmin(np.abs(offsets)))
    left: list[list[sv.Candidate]] = []
    right: list[list[sv.Candidate]] = []
    anchors = np.full(len(prof), -1)
    step = float(offsets[1] - offsets[0])
    for r, row in enumerate(prof):
        threshold = float(splits[r])
        dark = np.isfinite(row) & (row <= threshold) & (np.abs(offsets) <= sv.ANCHOR_M)
        near = np.flatnonzero(dark)
        if near.size == 0:
            left.append([])
            right.append([])
            continue
        a = int(near[np.argmin(np.abs(near - i0))])
        anchors[r] = a
        left.append(
            [
                sv.Candidate(offsets[a] + c.offset_m, c.step)
                for c in sv.side_candidates(row[a:], step, threshold)
            ]
        )
        right.append(
            [
                sv.Candidate(-offsets[a] + c.offset_m, c.step)
                for c in sv.side_candidates(row[a::-1], step, threshold)
            ]
        )
    return left, right, anchors


def walk_once(
    intensity: sv.Raster | None,
    e: np.ndarray,
    n: np.ndarray,
    threshold: float | None = None,
    *,
    profiler: sv.Profiler | None = None,
    left_max: Any = None,
) -> tuple[sv.Walk, np.ndarray, np.ndarray]:
    """One walk along an open line: ``(walk, offsets, profiles)``. The
    sections are the intensity raster's, split at its Otsu threshold (or
    ``threshold``), or what ``profiler`` reads (:data:`.survey.Profiler`:
    a split per station). ``left_max``: a function of the stations (``east,
    north, te, tn``) giving the furthest left a left edge may be (NaN: no
    limit); candidates beyond it are not taken."""
    te, tn = tangents_open(e, n, max(1, int(round(3.0 / sv.DS_M))))
    offsets = np.arange(-SECTION_HALF_M, SECTION_HALF_M + 1e-9, sv.SECTION_STEP_M)
    splits: float | np.ndarray
    if profiler is None:
        if intensity is None:
            raise ValueError("walk_once needs an intensity raster or a profiler")
        prof = sv.sections(intensity, e, n, te, tn, offsets)
        th = sv.otsu_threshold(prof) if threshold is None else threshold
        splits = th
    else:
        prof, splits = profiler(e, n, te, tn, offsets)
        th = float(np.nanmedian(splits))
    left, right, _ = _candidates(prof, offsets, splits)
    if left_max is not None:
        lim = np.asarray(left_max(e, n, te, tn), float)
        left = [
            [c for c in cs if not (np.isfinite(lim[r]) and c.offset_m > lim[r])]
            for r, cs in enumerate(left)
        ]
    left_raw = sv.choose_edge(left, closed=False)
    right_raw = sv.choose_edge(right, closed=False)
    left_b, br_l = sv.bridge_edge(left_raw, "left", closed=False)
    right_b, br_r = sv.bridge_edge(right_raw, "right", closed=False)
    walk = sv.Walk(
        east=e,
        north=n,
        te=te,
        tn=tn,
        left_raw=left_raw,
        right_raw=right_raw,
        left=left_b,
        right=right_b,
        bridges=sorted(br_l + br_r, key=lambda b: (b.s_from_m, b.side)),
        threshold=th,
        n_candidates=(
            float(np.mean([len(c) for c in left])),
            float(np.mean([len(c) for c in right])),
        ),
    )
    return walk, offsets, prof


def apron_edges(
    prof: np.ndarray,
    offsets: np.ndarray,
    left: np.ndarray,
    right: np.ndarray,
    *,
    empty: np.ndarray | None = None,
    wall_along_m: float = 0.0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """The working lane's outer edge, metres right of the line (NaN where
    there is none), whether a wall stands beyond the left edge and whether
    the edge was bridged, per station. The edge is the start of the first band of no ground return
    (:data:`.survey.WALL_RUN_M`: a building) right of the walk's right edge,
    from :data:`APRON_MIN_M` to :data:`APRON_MAX_M` beyond it, with returns
    all the way to it; it is kept beside a pit wall on the left, over runs
    of :data:`APRON_RUN_M` or more (gaps up to :data:`APRON_GAP_M`
    bridged), and placed at the band's start (half a cell outside the last
    return). ``empty``: the cells that count as no return (a building, a
    wall), per section; by default where ``prof`` has none; ``wall_along_m``:
    the working lane is kept only beside a wall seen over at least this
    along the lane (a station's flag alone is not a pit wall)."""
    step = float(offsets[1] - offsets[0])
    wall_k = max(1, int(round(sv.WALL_RUN_M / step)))
    m = len(prof)
    apron = np.full(m, np.nan)
    wall = np.zeros(m, bool)
    blocked = ~np.isfinite(prof) if empty is None else np.asarray(empty, bool)
    for r in range(m):
        empty_r = blocked[r]
        # the wall beyond the left edge
        lo = np.searchsorted(offsets, left[r])
        hi = np.searchsorted(offsets, left[r] + WALL_NEAR_M + sv.WALL_RUN_M)
        seg = empty_r[lo:hi]
        run = 0
        for v in seg:
            run = run + 1 if v else 0
            if run >= wall_k:
                wall[r] = True
                break
        # the building beyond the right edge (offsets negative to the right)
        start = -right[r] - 0.5
        j = int(np.searchsorted(offsets, start, side="right")) - 1
        run = 0
        while j >= 0 and offsets[j] >= -right[r] - APRON_MAX_M - sv.WALL_RUN_M:
            if empty_r[j]:
                run += 1
                if run >= wall_k:
                    first = j + run - 1  # the band's first cell, nearest the lane
                    edge = offsets[first] + 0.5 * step
                    if -right[r] - APRON_MAX_M <= edge <= -right[r] - APRON_MIN_M:
                        apron[r] = -edge
                    break
            elif run:
                break  # a gap of no return shorter than a wall: not open ground
            j -= 1
    beside = wall.copy()
    if wall_along_m > 0.0:
        for a, b in open_runs(wall):
            if (b - a) * sv.DS_M < wall_along_m:
                beside[a:b] = False
    ok = np.isfinite(apron) & beside
    for a, b in open_runs(~ok):
        if 0 < a and b < m and (b - a) * sv.DS_M <= APRON_GAP_M:
            ok[a:b] = True
    keep = np.zeros(m, bool)
    for a, b in open_runs(ok):
        if (b - a) * sv.DS_M >= APRON_RUN_M:
            keep[a:b] = True
    out = np.where(keep, apron, np.nan)
    filled = keep & ~np.isfinite(out)
    for a, b in open_runs(keep):
        out[a:b] = _fill(out[a:b])
    return out, wall, filled


#: The lane is walked this many times: along the seed, then each time along
#: the middle of the last walk's edges.
WALKS = 3


def walk_lane(
    intensity: sv.Raster | None,
    seed_e: np.ndarray,
    seed_n: np.ndarray,
    *,
    profiler: sv.Profiler | None = None,
    empty: Any = None,
    join_left: Any = None,
    join_margin_m: float | None = None,
    wall_along_m: float = 0.0,
) -> LaneWalk:
    """Walk the lane :data:`WALKS` times: along the seed, then along the
    middle of the last walk's edges (where its left edge held; elsewhere
    its right edge and half the lane's median width), smoothed over
    :data:`CENTRE_SMOOTH_M`. The seed runs along the lane's left line, where
    a walk can start on the wrong side of it; from the middle it cannot.
    ``profiler``: the sections' reader where there is no intensity
    (:func:`walk_once`); ``empty``: a function of the last walk's
    profiles and offsets giving the cells that count as no return for
    :func:`apron_edges` (by default the cells with none); ``join_left``: a
    function of a walk's stations (``east, north, te, tn``) giving the
    offset of a join's line left of each (NaN where none), which caps the
    left edge the next walk is centred on (a join along the lane, where the
    walk may not see the track's edge as the lane's: :func:`join_crossings`);
    ``join_margin_m``: if given, no walk takes a left edge further than this
    beyond a join's line (on the track, past the line the two share), so
    that its edge is not carried from the track past the join's end;
    ``wall_along_m``: :func:`apron_edges`'s."""
    left_max = None
    if join_left is not None and join_margin_m is not None:
        jl, jm = join_left, join_margin_m

        def left_max(e: np.ndarray, n: np.ndarray, te: np.ndarray, tn: np.ndarray) -> np.ndarray:
            return np.asarray(jl(e, n, te, tn), float) + jm

    walk, offsets, prof = walk_once(intensity, seed_e, seed_n, profiler=profiler, left_max=left_max)
    half = int(round(CENTRE_SMOOTH_M / sv.DS_M))
    half_widths = []
    for _ in range(WALKS - 1):
        held = np.ones(len(walk.east), bool)
        for b in walk.bridges:
            if b.side == "left":
                held[int(b.s_from_m) : int(b.s_to_m)] = False
        left_w = walk.left
        if join_left is not None:
            cap = np.asarray(join_left(walk.east, walk.north, walk.te, walk.tn), float)
            capped = np.isfinite(cap)
            left_w = np.where(capped, np.minimum(walk.left, np.where(capped, cap, 0.0)), walk.left)
            held |= capped
        half_w = float(np.median((left_w + walk.right)[held])) / 2.0
        half_widths.append(round(half_w, 3))
        mid = np.where(held, (left_w - walk.right) / 2.0, -walk.right + half_w)
        mid = moving_mean_open(mid, half)
        e = walk.east - walk.tn * mid
        n = walk.north + walk.te * mid
        e, n, _ = resample_open(e, n)
        e, n, _ = resample_open(moving_mean_open(e, half), moving_mean_open(n, half))
        walk, offsets, prof = walk_once(
            intensity, e, n, walk.threshold, profiler=profiler, left_max=left_max
        )
    apron, wall, apron_bridged = apron_edges(
        prof,
        offsets,
        walk.left,
        walk.right,
        empty=None if empty is None else empty(prof, offsets),
        wall_along_m=wall_along_m,
    )
    walk.right_outer = apron
    return LaneWalk(
        walk=walk,
        offsets=offsets,
        profiles=prof,
        apron=apron,
        wall_left=wall,
        apron_bridged=apron_bridged,
        meta={"half_widths_m": half_widths},
    )


# ------------------------------------------------------------------ the table


def _cross(
    ce: np.ndarray,
    cn: np.ndarray,
    nx: np.ndarray,
    ny: np.ndarray,
    pe: np.ndarray,
    pn: np.ndarray,
) -> tuple[np.ndarray, np.ndarray]:
    """Where each station's normal line (``c + t·n``) crosses the polyline
    ``pe, pn``: ``(t, k + f)``, the offset along the normal and the polyline's
    segment index plus the fraction along it (NaN where it does not)."""
    ax, ay = pe[:-1], pn[:-1]
    dx, dy = np.diff(pe), np.diff(pn)
    # c + t n = a + f d  ->  t n - f d = a - c
    det = nx[:, None] * (-dy[None, :]) - ny[:, None] * (-dx[None, :])
    rx, ry = ax[None, :] - ce[:, None], ay[None, :] - cn[:, None]
    with np.errstate(divide="ignore", invalid="ignore"):
        t = (rx * (-dy[None, :]) - ry * (-dx[None, :])) / det
        f = (nx[:, None] * ry - ny[:, None] * rx) / det
    hit = (np.abs(det) > 1e-12) & (f >= -1e-9) & (f <= 1 + 1e-9)
    t = np.where(hit, t, np.nan)
    out_t = np.full(len(ce), np.nan)
    out_k = np.full(len(ce), np.nan)
    for i in range(len(ce)):
        ok = np.flatnonzero(np.isfinite(t[i]))
        if ok.size:
            j = ok[np.argmin(np.abs(t[i, ok]))]
            out_t[i] = t[i, j]
            out_k[i] = j + np.clip(f[i, j], 0.0, 1.0)
    return out_t, out_k


@dataclass
class PitSurvey:
    """The pit lane's table, one row per station of its centre line, and
    what it was built from."""

    columns: dict[str, np.ndarray]
    length_m: float
    lane: LaneWalk
    joins: tuple[Join, Join]
    meta: dict[str, Any] = field(default_factory=dict)


def cross_lines(
    intensity: sv.Surface,
    cols: dict[str, np.ndarray],
    *,
    ratio_min: float = CROSS_RATIO,
) -> list[dict[str, Any]]:
    """The painted lines across the lane (:data:`CROSS_RATIO` and the rest):
    ``{"s_m", "width_m", "ratio"}`` in order along the lane. ``intensity``:
    anything that samples a brightness at points (the return intensity, a
    photo's luminance); ``ratio_min``: :data:`CROSS_RATIO` for it."""
    s = cols["s_m"]
    te, tn = tangents_open(cols["x_m"], cols["y_m"], 3)
    ss = np.arange(s[0], s[-1], CROSS_STEP_M)
    ce, cn = np.interp(ss, s, cols["x_m"]), np.interp(ss, s, cols["y_m"])
    nx, ny = -np.interp(ss, s, tn), np.interp(ss, s, te)
    k = np.hypot(nx, ny)
    nx, ny = nx / k, ny / k
    left = np.interp(ss, s, cols["left_m"]) - CROSS_INSET_M
    inner = np.where(np.isfinite(cols["lane_line_m"]), cols["lane_line_m"], cols["right_m"])
    right = np.interp(ss, s, inner) - CROSS_INSET_M
    frac = np.linspace(0.0, 1.0, 17)
    off = left[:, None] + (-right[:, None] - left[:, None]) * frac[None, :]
    v = intensity.sample(ce[:, None] + nx[:, None] * off, cn[:, None] + ny[:, None] * off)
    with np.errstate(all="ignore"):
        import warnings

        with warnings.catch_warnings():
            warnings.simplefilter("ignore", RuntimeWarning)
            across = np.nanmedian(v, axis=1)
    across = _fill(across)
    half = int(round(CROSS_BACK_M / CROSS_STEP_M))
    back = sv.moving_median_closed(across, half, closed=False)
    ratio = across / np.maximum(back, 1.0)
    out = []
    last_b = -1
    i = 0
    m = len(ss)
    while i < m:
        if ratio[i] < ratio_min:
            i += 1
            continue
        j = i
        while j < m and ratio[j] >= ratio_min:
            j += 1
        pk = i + int(np.argmax(across[i:j]))
        level = 0.5 * (across[pk] + back[pk])
        a = pk
        while a > 0 and across[a - 1] >= level:
            a -= 1
        b = pk
        while b < m - 1 and across[b + 1] >= level:
            b += 1
        width = (b - a + 1) * CROSS_STEP_M
        # two runs above the ratio either side of a dip in one line widen to
        # the same or overlapping half-level extents: one line
        if width <= CROSS_WIDTH_M and a > last_b:
            last_b = b
            out.append(
                {
                    "s_m": round(float(0.5 * (ss[a] + ss[b])), 1),
                    "width_m": round(width, 2),
                    "ratio": round(float(ratio[pk]), 2),
                }
            )
        i = j
    return out


#: The plane across the lane is fitted over at least this width of asphalt
#: (inside the margins): at a mouth the lane narrows to a point and the
#: section is carried on to the left over the track's asphalt.
MOUTH_SECTION_M = 4.0
#: Across a mouth the lane's height on the line it shares with the track is
#: held to the track's (:func:`pit_profiles`): the weight of those stations
#: and the rounds.
MOUTH_WEIGHT = 50.0
MOUTH_ROUNDS = 3
#: A station's left edge is put on a mouth's line only where its foot on
#: the track lies within this of the mouth.
JOIN_REACH_M = 20.0


def track_height_at(
    track_cols: dict[str, np.ndarray], track_s: np.ndarray, d: np.ndarray
) -> np.ndarray:
    """The track's road height at arc length ``track_s`` and offset ``d``
    (positive left) on its plane: ``z_m + d·tan(bank_rad)``, linear between
    stations."""
    s = np.asarray(track_cols["s_m"], float)
    length = float(s[-1] + (s[-1] - s[-2]))
    z = np.interp(track_s, s, track_cols["z_m"], period=length)
    cs = np.interp(track_s, s, np.tan(track_cols["bank_rad"]), period=length)
    return np.asarray(z + cs * d)


def pit_profiles(
    z_sec: np.ndarray,
    slope: np.ndarray,
    h: float,
    left: np.ndarray,
    join_s: np.ndarray,
    track_cols: dict[str, np.ndarray],
    *,
    z_mu: float = survey_line.Z_MU,
    cs_mu: float = survey_line.CS_MU,
) -> tuple[survey_line.Profiles, dict[str, float]]:
    """The lane's fitted height and bank (:func:`.survey_line.fit_profile`)
    with one height on the line it shares with the track across each mouth:
    there the section's height is replaced by the track's road height at the
    shared point less the lane's fitted cross-slope times the offset, weighted
    :data:`MOUTH_WEIGHT`, and fitted again (:data:`MOUTH_ROUNDS`). Returns
    the profiles and the largest and rms height difference on the shared
    line before and after."""
    joined = np.isfinite(join_s)
    w = np.where(joined, MOUTH_WEIGHT, 1.0)
    prof = survey_line.fit_profile(z_sec, slope, h, closed=False, z_mu=z_mu, cs_mu=cs_mu)
    out: dict[str, float] = {}
    if not joined.any() or "bank_rad" not in track_cols:
        return prof, out
    rows = np.flatnonzero(joined)
    rmat = np.asarray(track_cols["right_m"], float)
    s_tab = np.asarray(track_cols["s_m"], float)
    length = float(s_tab[-1] + (s_tab[-1] - s_tab[-2]))
    d_track = -np.interp(join_s[rows], s_tab, rmat, period=length)
    zt = track_height_at(track_cols, join_s[rows], d_track)

    def miss(p: survey_line.Profiles) -> np.ndarray:
        return np.asarray(p.z[rows] + np.tan(p.bank[rows]) * left[rows] - zt)

    before = miss(prof)
    out["before_max_m"] = float(np.max(np.abs(before)))
    target = z_sec.copy()
    for _ in range(MOUTH_ROUNDS):
        target[rows] = zt - np.tan(prof.bank[rows]) * left[rows]
        prof = survey_line.fit_profile(
            target, slope, h, closed=False, weights=w, z_mu=z_mu, cs_mu=cs_mu
        )
    after = miss(prof)
    out["after_max_m"] = float(np.max(np.abs(after)))
    out["after_rms_m"] = float(np.sqrt(np.mean(after**2)))
    return prof, out


def bridged_stations(
    bridges: list[Any], ws: np.ndarray, s: np.ndarray, ds: float, by_walk_s: bool
) -> dict[str, np.ndarray]:
    """Per side, the lane's stations (arc lengths ``s``) that a walk's
    bridges cover: the walk's stations (each at lane arc length ``ws``)
    within a bridge, which runs over the walk's own arc length (its station
    index times ``ds``) if ``by_walk_s``; otherwise its bounds are read
    as the lane's arc length (Fuji's table was built so)."""
    out = {"left": np.zeros(len(s), bool), "right": np.zeros(len(s), bool)}
    walk_s = np.arange(len(ws)) * ds
    for b in bridges:
        if by_walk_s:
            sl = (walk_s >= b.s_from_m - 1e-6) & (walk_s < b.s_to_m - 1e-6)
        else:
            sl = (ws >= b.s_from_m - 0.5) & (ws <= b.s_to_m - 0.5)
        hit = np.unique(np.clip(np.searchsorted(s, ws[sl]), 0, len(s) - 1))
        out[b.side][hit] = True
    return out


def join_crossings(
    track_cols: dict[str, np.ndarray],
    joins: tuple[Join, ...],
    east: np.ndarray,
    north: np.ndarray,
    nx: np.ndarray,
    ny: np.ndarray,
) -> np.ndarray:
    """Per point, the offset along its normal (``nx, ny``) at which the
    normal line crosses a join's line (the track's right edge between the
    join's ends), for the points whose foot on the track lies within
    :data:`JOIN_REACH_M` of the join; NaN elsewhere."""
    track = _Track(track_cols)
    out = np.full(len(east), np.nan)
    foot, _ = track.foot(east, north)
    for jn in joins:
        pe, pn, _ = track.right_edge_between(jn)
        t, _ = _cross(east, north, nx, ny, pe, pn)
        span = float(np.mod(jn.track_s_to_m - jn.track_s_from_m, track.length))
        rel = np.mod(foot - jn.track_s_from_m + JOIN_REACH_M, track.length)
        ok = np.isfinite(t) & (rel <= span + 2 * JOIN_REACH_M)
        out[ok] = t[ok]
    return out


def derive_pit_table(
    dem: sv.Surface,
    intensity: sv.Surface,
    lane: LaneWalk,
    track_cols: dict[str, np.ndarray],
    joins: tuple[Join, Join],
    ds: float = sv.DS_M,
    *,
    plane: tuple[float, float] = sv.PLANE_VIII,
    covered_of: Any = None,
    sf_track_s: float | None = None,
    speed_lines: bool = True,
    cross_ratio: float = CROSS_RATIO,
    join_line_m: float = 0.0,
    centre_on_join: bool = False,
    join_pins: bool = False,
    control_tol_m: float | None = None,
    bridges_by_walk_s: bool = False,
    join_bridged: bool = False,
    join_shared: tuple[bool, bool] = (True, True),
) -> PitSurvey:
    """The pit lane's table from the walk (see the module's docstring).
    ``intensity`` is read for the lines across the lane
    (:func:`cross_lines`) and, unless ``covered_of`` is given (a function
    of the section's points, ``(east, north)`` arrays of stations by
    points, giving whether each station is covered), for where the lane has
    no ground returns. ``plane``: the plane rectangular system of the
    coordinates; ``sf_track_s``: the track's s of its line across it that
    the lane's control line continues (:data:`SF_TRACK_S_M` by default);
    ``speed_lines``: name the first and last other line the pit-entry and
    pit-exit speed-limit lines (Fuji, where their positions say so), or
    leave every other line a line across the lane; ``cross_ratio``: the lines'
    contrast on ``intensity`` (:func:`cross_lines`); ``join_line_m``: across a
    join the left edge is put on the track's right edge also where that lies
    up to this right of it (a painted line between the two, the track's edge
    on one side of it and the lane's on the other: the lane takes the line;
    Fuji's taper crosses the lane, 0); ``centre_on_join``: the centre line is
    taken from the join's line where the walk's normals cross it (a join that
    runs along the lane), not from the walk's left edge held across the
    mouth (Fuji's, a taper across the lane); ``join_pins``: the first and last
    stations are on the joins even where their normals miss the joins' lines
    by the feet's rounding, and a bridge of the right edge that reaches the
    lane's first or last station runs from A or D; ``control_tol_m``: how near the track's line
    the lane's control line lies (:data:`CONTROL_TOL_M` by default);
    ``bridges_by_walk_s``: a walk's bridges are placed by the walk's own arc
    length (its station index), which is what they carry; by default they
    are read as the lane's arc length, which shifts them by the walk's start
    before the lane's (Fuji's table was built so); ``join_bridged``: a
    station whose foot lies between a join's ends and whose left edge the
    walk did not read (bridged) is joined, its edge the join's line, however
    far the bridge lies from it (a join's line too faint for the walk);
    ``join_shared``: for the entry and the exit, whether ``join_line_m``,
    ``centre_on_join`` and ``join_bridged`` apply to it (a line the lane
    shares with the track); a join they do not apply to is Fuji's taper
    across the lane."""
    walk = lane.walk
    track = _Track(track_cols)
    entry, exit_ = joins
    # the lane's right edge: the working lane's where there is one
    apron = np.asarray(lane.apron, float)
    has_apron = np.isfinite(apron)
    right_edge = np.where(has_apron, apron, walk.right)
    # the centre: the left edge held across each mouth, from beyond the
    # island's tip (the walk's left edge there is the track's)
    a_e, a_n = track.right_edge_at(entry.track_s_from_m)
    b_e, b_n = track.right_edge_at(entry.track_s_to_m)
    c_e, c_n = track.right_edge_at(exit_.track_s_from_m)
    d_e, d_n = track.right_edge_at(exit_.track_s_to_m)
    walk_s = np.arange(len(walk.east)) * ds
    sw, _ = sv.project_closed(
        walk.east,
        walk.north,
        np.array([a_e, b_e, c_e, d_e]),
        np.array([a_n, b_n, c_n, d_n]),
        closed=False,
    )
    s_a, s_b, s_c, s_d = (float(v) for v in sw)
    held_left = np.asarray(walk.left, float).copy()
    on_line = tuple(j for j, sh in zip(joins, join_shared) if sh) if centre_on_join else ()
    if on_line:
        tj = join_crossings(track_cols, on_line, walk.east, walk.north, -walk.tn, walk.te)
        on = np.isfinite(tj)
        on[on] &= tj[on] < held_left[on] + join_line_m + 1e-9
        held_left[on] = tj[on]
        # before the entry's line (the lane is not there yet) and past the
        # exit's, the left edge is held from its first or last station on
        # it, as Fuji's is held from beyond the taper
        k_on = np.flatnonzero(on)
        if k_on.size and entry in on_line:
            held_left[: k_on[0]] = held_left[k_on[0]]
        if k_on.size and exit_ in on_line:
            held_left[k_on[-1] + 1 :] = held_left[k_on[-1]]
    guard = 5.0
    if entry not in on_line:
        i_b = int(np.searchsorted(walk_s, s_b + guard))
        held_left[:i_b] = held_left[i_b]
    if exit_ not in on_line:
        i_c = int(np.searchsorted(walk_s, s_c - guard))
        held_left[i_c:] = held_left[max(i_c - 1, 0)]
    mid = (held_left - right_edge) / 2.0
    half = int(round(CENTRE_SMOOTH_M / ds))
    mid = moving_mean_open(mid, half)
    me = walk.east - walk.tn * mid
    mn = walk.north + walk.te * mid
    me, mn = moving_mean_open(me, half), moving_mean_open(mn, half)
    # kept inside the edges where the lane narrows faster than the smoothing
    # follows (the end of the working lane: the right edge steps in by 8 m)
    off = (me - walk.east) * -walk.tn + (mn - walk.north) * walk.te
    margin = np.minimum(CENTRE_MARGIN_M, 0.25 * (held_left + right_edge))
    held = np.clip(off, -right_edge + margin, held_left - margin)
    if np.any(held != off):
        held = moving_mean_open(held, int(round(CENTRE_MARGIN_SMOOTH_M / ds)))
        me, mn = me + -walk.tn * (held - off), mn + walk.te * (held - off)
    # carried straight on past both ends, so that the mouths' feet are on it
    for _ in range(2):
        ue, un = me[-1] - me[-2], mn[-1] - mn[-2]
        k = max(math.hypot(ue, un), 1e-9)
        steps = np.arange(1, int(SEED_EXTEND_M / ds) + 1) * ds
        me, mn = np.r_[me, me[-1] + ue / k * steps], np.r_[mn, mn[-1] + un / k * steps]
        me, mn = me[::-1].copy(), mn[::-1].copy()
    # stations from the foot of the entry's outer end (A) to the exit's (D)
    s_line = np.r_[0.0, np.cumsum(np.hypot(np.diff(me), np.diff(mn)))]
    sf, _ = sv.project_closed(me, mn, np.array([a_e, d_e]), np.array([a_n, d_n]), closed=False)
    m = max(2, int(round((sf[1] - sf[0]) / ds)) + 1)
    q = np.linspace(sf[0], sf[1], m)
    ce0, cn0 = np.interp(q, s_line, me), np.interp(q, s_line, mn)
    # the smooth reference line through it (its ends where the measured
    # line's are), as the track's (:mod:`.survey_line`)
    ref = survey_line.fit_line(ce0, cn0, closed=False, ds=float(q[1] - q[0]))
    ce, cn = ref.x, ref.y
    s = ref.s
    m = len(s)
    length = float(s[-1])
    te, tn = np.cos(ref.heading), np.sin(ref.heading)
    nx, ny = -tn, te

    def offsets_of(oe: np.ndarray, on: np.ndarray) -> np.ndarray:
        ps, pd = sv.project_closed(ce, cn, oe, on, closed=False)
        order = np.argsort(ps, kind="stable")
        return np.asarray(np.interp(s, ps[order], pd[order]))

    le, ln = walk.east - walk.tn * walk.left, walk.north + walk.te * walk.left
    re_, rn = walk.east + walk.tn * right_edge, walk.north - walk.te * right_edge
    left = offsets_of(moving_mean_open(le, 1), moving_mean_open(ln, 1))
    right = -offsets_of(moving_mean_open(re_, 1), moving_mean_open(rn, 1))
    lle, lln = walk.east + walk.tn * walk.right, walk.north - walk.te * walk.right
    lane_line = -offsets_of(lle, lln)
    # the lane's own stations' flags, read at the nearest walk station
    ws, _ = sv.project_closed(ce, cn, walk.east, walk.north, closed=False)
    nearest = np.clip(np.searchsorted(ws, s), 0, len(ws) - 1)
    apron_here = has_apron[nearest]
    lane_line = np.where(apron_here, lane_line, np.nan)
    bridged = {"left": np.zeros(m, bool), "right": np.zeros(m, bool)}
    for side, rows in bridged_stations(walk.bridges, ws, s, ds, bridges_by_walk_s).items():
        bridged[side] |= rows
    bridged["right"] |= np.asarray(lane.apron_bridged, bool)[nearest]
    # the ends: the right edge through the mouths' outer ends exactly
    right[0] = -((a_e - ce[0]) * nx[0] + (a_n - cn[0]) * ny[0])
    right[-1] = -((d_e - ce[-1]) * nx[-1] + (d_n - cn[-1]) * ny[-1])
    if join_pins:
        # a bridge of the right edge that reaches an end is bridged from that
        # end's point (A, D), not from the walk's edge held past the bridge
        runs = open_runs(bridged["right"])
        if runs and runs[0][0] <= 1 and runs[0][1] < m:
            k = runs[0][1]
            right[: k + 1] = np.interp(s[: k + 1], [s[0], s[k]], [right[0], right[k]])
            bridged["right"][:k] = True
        if runs and runs[-1][1] >= m - 1 and runs[-1][0] > 0:
            k = runs[-1][0] - 1
            right[k:] = np.interp(s[k:], [s[k], s[-1]], [right[k], right[-1]])
            bridged["right"][k + 1 :] = True
    # the mouths: the left edge on the track's right edge across them (the
    # stations whose foot on the track is within JOIN_REACH_M of the mouth:
    # a lane that bends away may cross the line's extension far from it)
    join_s = np.full(m, np.nan)
    join_rows = []
    foot_s, _ = track.foot(ce, cn)
    for jn, shared in zip(joins, join_shared):
        pe, pn, ps = track.right_edge_between(jn)
        t, kf = _cross(ce, cn, nx, ny, pe, pn)
        span_j = float(np.mod(jn.track_s_to_m - jn.track_s_from_m, track.length))
        rel = np.mod(foot_s - jn.track_s_from_m + JOIN_REACH_M, track.length)
        near = rel <= span_j + 2 * JOIN_REACH_M
        cut = np.isfinite(t) & (t < left + (join_line_m if shared else 0.0) + 1e-9) & near
        if join_bridged and shared:
            inside = (rel > JOIN_REACH_M) & (rel < span_j + JOIN_REACH_M)
            cut |= np.isfinite(t) & inside & bridged["left"]
        idx = np.flatnonzero(cut)
        left[cut] = t[cut]
        kk = np.floor(kf[cut]).astype(int)
        kk = np.minimum(kk, len(ps) - 2)
        fr = kf[cut] - kk
        span = np.mod(ps[kk + 1] - ps[kk], track.length)
        join_s[cut] = np.mod(ps[kk] + fr * span, track.length)
        join_rows.append(
            {
                "name": jn.name,
                "track_s_from_m": round(jn.track_s_from_m, 2),
                "track_s_to_m": round(jn.track_s_to_m, 2),
                "s_from_m": round(float(s[idx[0]]), 2) if idx.size else float("nan"),
                "s_to_m": round(float(s[idx[-1]]), 2) if idx.size else float("nan"),
            }
        )
    # the lane's ends are the feet of A and D, on the joins' outer ends: where
    # the crossing misses its line by the foot's rounding, the end is joined
    if join_pins and not np.isfinite(join_s[0]):
        join_s[0] = np.mod(entry.track_s_from_m, track.length)
    if join_pins and not np.isfinite(join_s[-1]):
        join_s[-1] = np.mod(exit_.track_s_to_m, track.length)
    joined = np.isfinite(join_s)
    if joined[0]:
        left[0] = right[0] * -1.0  # the lane starts on a point: A
    if joined[-1]:
        left[-1] = -right[-1]
    width = left + right
    z = dem.sample(ce, cn)
    # the plane across the lane, over at least MOUTH_SECTION_M of asphalt:
    # where a mouth leaves the lane narrower, carried on to the left over the
    # track's asphalt (the same road surface)
    left_sec = np.maximum(left, MOUTH_SECTION_M + 2 * sv.SLOPE_MARGIN_M - right)
    slope, rms, z_sec = sv.cross_plane(dem, ce, cn, te, tn, left_sec, right)
    slope, z_sec = _fill(slope), _fill(z_sec)
    prof, mouth_dz = pit_profiles(z_sec, slope, ref.h, left, join_s, track_cols)
    lat, lon = sv.jpc_to_latlon(ce, cn, plane)
    l_e, l_n = ce + nx * left, cn + ny * left
    r_e, r_n = ce - nx * right, cn - ny * right
    # covered: no ground returns across the lane
    frac = np.linspace(0.0, 1.0, 21)
    lo = left - COVER_INSET_M
    hi = -(right - COVER_INSET_M)
    oo = lo[:, None] + (hi - lo)[:, None] * frac[None, :]
    pe_c, pn_c = ce[:, None] + nx[:, None] * oo, cn[:, None] + ny[:, None] * oo
    if covered_of is None:
        iv = intensity.sample(pe_c, pn_c)
        empty = np.mean(~np.isfinite(iv), axis=1)
        covered = (empty > COVER_SHARE) & (width > 2 * COVER_INSET_M + 1.0)
    else:
        covered = np.asarray(covered_of(pe_c, pn_c), bool) & (width > 2 * COVER_INSET_M + 1.0)
    track_s, _ = track.foot(ce, cn)
    wall_here = np.asarray(lane.wall_left, bool)[nearest] & ~joined
    cols = {
        "s_m": s,
        "x_m": ce,
        "y_m": cn,
        "lat": lat,
        "lon": lon,
        "left_x_m": l_e,
        "left_y_m": l_n,
        "right_x_m": r_e,
        "right_y_m": r_n,
        "left_m": left,
        "right_m": right,
        "width_m": width,
        "lane_line_m": lane_line,
        "heading_rad": np.asarray(ref.heading, float),
        "kappa_1_per_m": np.asarray(ref.kappa, float),
        "centre_m": offsets_of(ce0, cn0),
        "z_m": prof.z,
        "z_section_m": z_sec,
        "grade": prof.grade,
        "kappa_v_1_per_m": prof.kappa_v,
        "cross_slope": slope,
        "bank_rad": prof.bank,
        "twist_rad_per_m": prof.twist,
        "cross_rms_m": rms,
        "track_s_m": track_s,
        "join_track_s_m": join_s,
        "left_join": joined.astype(int),
        "left_wall": wall_here.astype(int),
        "working_lane": apron_here.astype(int),
        "left_bridged": bridged["left"].astype(int),
        "right_bridged": bridged["right"].astype(int),
        "covered": covered.astype(int),
        "line_s_m": np.full(m, np.nan),
        "line_kind": np.zeros(m, int),
    }
    # lines across the lane itself, not across a mouth (the track's paint)
    lines = [
        ln
        for ln in cross_lines(intensity, cols, ratio_min=cross_ratio)
        if not joined[int(np.clip(np.searchsorted(s, ln["s_m"]), 0, m - 1))]
    ]
    sf = np.mod(SF_TRACK_S_M if sf_track_s is None else sf_track_s, track.length)
    for k, ln in enumerate(lines):
        i = int(np.argmin(np.abs(s - ln["s_m"])))
        ts = float(track_s[i])
        tol = CONTROL_TOL_M if control_tol_m is None else control_tol_m
        if abs((ts - sf + track.length / 2) % track.length - track.length / 2) <= tol:
            kind = LINE_CONTROL
        elif speed_lines and k == 0:
            kind = LINE_ENTRY
        elif speed_lines and k == len(lines) - 1:
            kind = LINE_EXIT
        else:
            kind = LINE_OTHER
        ln["kind"] = kind
        ln["name"] = LINE_NAMES[kind]
        ln["track_s_m"] = round(ts, 1)
        cols["line_s_m"][i] = ln["s_m"]
        cols["line_kind"][i] = kind

    def spans(mask: np.ndarray) -> list[tuple[float, float]]:
        return [(round(float(s[a]), 1), round(float(s[b - 1]), 1)) for a, b in open_runs(mask)]

    meta: dict[str, Any] = {
        "joins": join_rows,
        "bridges": {side: spans(bridged[side]) for side in ("left", "right")},
        "covered": spans(covered),
        "working_lane": spans(apron_here),
        "left_wall": spans(wall_here),
        "threshold": walk.threshold,
        "lines": lines,
        "line": {**ref.meta, "spacing_m": ref.h},
        "mouth_dz": mouth_dz,
        "z_point": z,
        "walks": lane.meta,
    }
    return PitSurvey(columns=cols, length_m=length, lane=lane, joins=joins, meta=meta)


#: The track's painted line across it (``survey_map.SF_LINE_S_M``): the
#: line across the lane nearest it is the control line carried across.
SF_TRACK_S_M = -4.9
CONTROL_TOL_M = 10.0
LINE_ENTRY, LINE_CONTROL, LINE_EXIT, LINE_OTHER = 1, 2, 3, 4
LINE_NAMES = {
    LINE_ENTRY: "pit-entry speed-limit line",
    LINE_CONTROL: "control line (the line across the track carried across the lane)",
    LINE_EXIT: "pit-exit speed-limit line",
    LINE_OTHER: "line across the lane",
}

#: Columns as written, with their units and the decimals kept.
PIT_TABLE_COLUMNS: dict[str, tuple[str, int]] = {
    "s_m": (
        "arc length along the lane's reference line from the foot of the pit entry's mouth "
        "(its outer end), m (an open line: the last station is the exit's foot)",
        6,
    ),
    "x_m": (
        "reference line, easting, JGD2011 plane rectangular VIII (EPSG:6676), m: a smooth line "
        "fitted to the lane's measured centre line (see centre_m), its ends on it",
        6,
    ),
    "y_m": ("reference line, northing, EPSG:6676, m", 6),
    "lat": ("reference line, latitude, JGD2011, degrees", 8),
    "lon": ("reference line, longitude, JGD2011, degrees", 8),
    "heading_rad": (
        "reference line's heading, rad, counter-clockwise from east (mathematical), unwrapped",
        9,
    ),
    "kappa_1_per_m": (
        "reference line's curvature, 1/m, positive in a RIGHT turn; linear between stations "
        "(clothoids, as the track's)",
        9,
    ),
    "centre_m": (
        "the lane's measured centre line as an offset from the reference line, m, positive left",
        4,
    ),
    "left_x_m": ("left edge of the lane (the track's side), easting, m", 3),
    "left_y_m": ("left edge, northing, m", 3),
    "right_x_m": ("right edge of the lane (the garages' side), easting, m", 3),
    "right_y_m": ("right edge, northing, m", 3),
    "left_m": (
        "distance from the centre line to the left edge, m (negative where a mouth's line "
        "crosses to the right of the centre line)",
        3,
    ),
    "right_m": ("distance from the centre line to the right edge, m", 3),
    "width_m": ("width of the lane, edge to edge, m (0 at the entry's first station)", 3),
    "lane_line_m": (
        "along the garages, distance from the centre line to the left side of the painted line "
        "between the fast lane and the working lane, positive to the right (negative: left of "
        "the centre line); empty elsewhere, m",
        3,
    ),
    "z_m": (
        "road height on the reference line, JGD2011 orthometric, m: a piecewise-parabolic fit to "
        "z_section_m, held across each mouth to the track's height on the line the two share",
        5,
    ),
    "z_section_m": (
        "height of the plane fitted across the lane at the reference line, per station as "
        "measured (over at least 4 m of asphalt: at a mouth carried on over the track's) on the "
        "LiDAR ground points with the flight strips levelled, the level over +-250 m the ground "
        "model's (the ground model's own where the points are too few), m",
        4,
    ),
    "grade": ("dz/ds of z_m (positive uphill in the driving direction)", 6),
    "kappa_v_1_per_m": ("vertical curvature d(grade)/ds of z_m, 1/m (positive in a sag)", 8),
    "cross_slope": (
        "cross-slope of the plane fitted across the lane, per station as measured on the "
        "levelled ground points, positive where the left side is higher",
        5,
    ),
    "bank_rad": (
        "bank, rad, positive where the LEFT side is higher: atan of a piecewise-linear fit to "
        "cross_slope",
        7,
    ),
    "twist_rad_per_m": ("d(bank_rad)/ds, rad/m", 9),
    "cross_rms_m": (
        "rms of the 0.5 m ground model about its own least-squares line across the lane (a "
        "crown, a dip), m",
        4,
    ),
    "track_s_m": ("the track table's arc length (s_m) at the foot of this station, m", 3),
    "join_track_s_m": (
        "across a mouth, where the left edge lies on the track's right edge: the track table's "
        "arc length of that point; empty elsewhere, m",
        3,
    ),
    "left_join": ("1 where the left edge is the track's right edge (a mouth)", 0),
    "left_wall": ("1 where the pit wall stands beyond the left edge", 0),
    "working_lane": (
        "1 along the garages, where the lane is the fast lane and the working lane (pit boxes) "
        "and the right edge is the garages' front",
        0,
    ),
    "left_bridged": ("1 where the left edge was interpolated (no edge or a jump)", 0),
    "right_bridged": ("1 where the right edge was interpolated", 0),
    "covered": ("1 where the lane has no ground returns (under a roof or a bridge)", 0),
    "line_s_m": (
        "at the station nearest a painted line across the lane, that line's arc length; empty "
        "elsewhere, m",
        2,
    ),
    "line_kind": (
        "that line: 1 the pit-entry speed-limit line, 2 the control line carried across the lane, "
        "3 the pit-exit speed-limit line, 4 another line; 0 elsewhere",
        0,
    ),
}


def default_pit_table_path() -> Path:
    """Where the pit lane's table is committed, next to the track's."""
    return sv.default_table_path().with_name("fuji_gp_pit.csv")


def read_pit_table(path: Path | None = None) -> dict[str, np.ndarray]:
    """The committed pit lane table (or one at ``path``), by column."""
    return sv.read_table(Path(path) if path is not None else default_pit_table_path())


def _stretch_text(spans: list[tuple[float, float]]) -> str:
    return ", ".join(f"{a:.0f}-{b:.0f}" for a, b in spans) or "none"


def pit_header(pit: PitSurvey) -> list[str]:
    """The table's header lines (after the attribution)."""
    c = pit.columns
    entry, exit_ = pit.meta["joins"]
    wl = pit.meta["working_lane"]
    wall = pit.meta["left_wall"]
    lines = "; ".join(f"{ln['name']} at s {ln['s_m']:.1f} m" for ln in pit.meta["lines"]) or "none"
    w = c["width_m"][~(c["left_join"] > 0)]
    return [
        f"Fuji Speedway, GP course: the pit lane surveyed as its own line, every {sv.DS_M:.0f} m "
        f"(length {pit.length_m:.1f} m), between its two mouths on the track table "
        "(fuji_gp.csv); issue #251.",
        "Survey flown 2020-01-05 (sheets 08ME3945-47 also 2020-01-04). The lane runs from the "
        f"pit entry, where it leaves the track (track s {entry['track_s_from_m']:.1f}-"
        f"{entry['track_s_to_m']:.1f} m), past the garages to the pit exit, where it rejoins "
        f"(track s {exit_['track_s_from_m']:.1f}-{exit_['track_s_to_m']:.1f} m). Across each "
        "mouth the lane's left edge is the track's right edge (a taper from the painted "
        "island's tip to the lane's outer line, left_join, join_track_s_m: lane s "
        f"{entry['s_from_m']:.1f}-{entry['s_to_m']:.1f} and {exit_['s_from_m']:.1f}-"
        f"{exit_['s_to_m']:.1f} m), so the two share that line; the lane's right edge starts "
        "and ends on the track's right edge.",
        "Edges as found on the LiDAR return intensity (the track's method): the left edge is "
        "the inner side of the painted island's edge line at the entry and the exit, and of the "
        f"line at the base of the pit wall along the garages (left_wall, s {_stretch_text(wall)} "
        "m); the right edge is the inner side of the lane's edge line in front of the guard "
        "rail at the entry and the exit. Along the garages (working_lane, s "
        f"{_stretch_text(wl)} m) the lane is the fast lane and the working lane: the right edge "
        "is the garages' front as the ground returns end under their roofs and canopies (the "
        "doors may lie a little further in, under cover), bridged across the passage between "
        "the garage blocks, and lane_line_m is the line between the two lanes. Width "
        f"{np.nanmin(w):.1f}-{np.nanmax(w):.1f} m outside the mouths. Where the working lane "
        "ends the right edge steps in from the garages' front to the lane's edge line over "
        "about 5 m (a real corner of the asphalt, not a fault of the walk; working_lane goes "
        "from 1 to 0 there).",
        f"format: {sv.TABLE_FORMAT}. An open line in the direction of travel (entry to exit), "
        f"{len(c['s_m'])} stations {pit.length_m / (len(c['s_m']) - 1):.9f} m apart on the "
        f"reference line, length {pit.length_m:.6f} m. Signs and precision as the track's table "
        "(kappa_1_per_m positive in a right turn, bank_rad positive where the left side is "
        "higher, offsets positive outward from the reference line); the road across a station "
        "is a plane: height z_m + d * tan(bank_rad), d positive left. Read it with "
        "lapsim/survey_path.py (SurveyTrack.load on this file is open). Across each mouth the "
        "lane's plane meets the track's on the line they share to within "
        f"{pit.meta.get('mouth_dz', {}).get('after_max_m', float('nan')) * 100:.1f} cm.",
        f"Lines across the lane, read on the intensity: {lines}.",
        (
            "No stretch of the lane lacks ground returns (nothing covers it in the survey); "
            if not pit.meta["covered"]
            else f"Stretches without ground returns (covered): s {_stretch_text(pit.meta['covered'])} "
            "m, the edges bridged across them; "
        )
        + "bridged edges: left s "
        f"{_stretch_text(pit.meta['bridges']['left'])} m, right s "
        f"{_stretch_text(pit.meta['bridges']['right'])} m.",
        "Built by `just tire-lapsim survey-fuji` (src/motorsports_data_notebook/tire_model/"
        "lapsim/survey_pit.py); the gate's report: workspace/lapsim/reports/SV_survey_fuji.md.",
    ]


def write_pit_table(
    pit: PitSurvey,
    path: Path | None = None,
    *,
    header: list[str] | None = None,
    columns: dict[str, tuple[str, int]] | None = None,
    attribution: str = PIT_ATTRIBUTION,
) -> Path:
    """The pit lane's table at ``path`` (Fuji's by default), with Fuji's
    header, columns and attribution unless others are given."""
    return sv.write_table(
        pit,
        Path(path) if path is not None else default_pit_table_path(),
        pit_header(pit) if header is None else header,
        columns=PIT_TABLE_COLUMNS if columns is None else columns,
        attribution=attribution,
    )


def survey_pit_lane(
    root: Path,
    track_cols: dict[str, np.ndarray],
    mouths: list[dict[str, Any]],
    dem: sv.Raster,
    intensity: sv.Raster,
    gains: dict[int, float],
    *,
    fetch: bool = True,
) -> PitSurvey:
    """The whole pit lane: the seed (fetched once into ``root``), the walks,
    the edges on the ground points, the table."""
    cache = Path(root) / f"osm_way_{PIT_OSM_WAY}.json"
    osm = sv.fetch_osm_seed(cache, PIT_OSM_WAY) if fetch else None
    if osm is None:
        import json

        osm = json.loads(cache.read_text())
    _, _, version = sv.osm_line(osm, PIT_OSM_WAY)
    joins = joins_from_mouths(mouths)
    track = _Track(track_cols)
    seed_e, seed_n = seed_line(osm, track, *joins)
    lane = walk_lane(intensity, seed_e, seed_n)
    codes = sv.tiles_near(lane.walk.east, lane.walk.north)
    las = [f for code in codes for f in sorted((Path(root) / "Ground" / code).glob("*.las"))]
    walk = sv.refine_walk(lane.walk, las, dem, gains, closed=False)
    if walk.right_outer is not None:
        lane.apron = np.where(np.isfinite(lane.apron), walk.right_outer, np.nan)
    lane.walk = walk
    pit = derive_pit_table(dem, intensity, lane, track_cols, joins)
    # the sections and profiles again on the ground points, the strips levelled
    from . import survey_strips

    survey_strips.refit_pit(pit, track_cols, las, dem)
    pit.meta["osm_version"] = version
    pit.meta["sheets"] = codes
    return pit


def check_pit(
    pit: PitSurvey,
    *,
    mouth_tol_m: float = 0.01,
    speed_lines: bool = True,
    way: int = PIT_OSM_WAY,
    way_version: int = PIT_OSM_WAY_VERSION,
) -> tuple[list[Any], list[str]]:
    """The pit lane's items for the survey's gate report and its notes.
    ``speed_lines``: the two speed-limit lines are a check (Fuji's);
    otherwise the lines across the lane are reported."""
    from .gates import GateItem

    c = pit.columns
    items: list[Any] = []
    notes: list[str] = []
    joins = pit.meta["joins"]
    m = len(c["s_m"])
    open_w = c["width_m"][c["left_join"] == 0]
    items.append(
        GateItem(
            name="pit lane: edges and joins",
            threshold="an edge at every station; the lane joins the track at both mouths",
            measured=(
                f"{m} stations, {pit.length_m:.1f} m; width {np.nanmin(open_w):.1f}-"
                f"{np.nanmax(open_w):.1f} m outside the mouths; joins at track s "
                + ", ".join(
                    f"{j['name']} {j['track_s_from_m']:.1f}-{j['track_s_to_m']:.1f}" for j in joins
                )
            ),
            passed=bool(
                np.isfinite(c["left_m"]).all()
                and np.isfinite(c["right_m"]).all()
                and all(np.isfinite(j["s_from_m"]) for j in joins)
                and c["left_join"][0] == 1
                and c["left_join"][-1] == 1
            ),
        )
    )
    dz = pit.meta.get("mouth_dz", {})
    if dz:
        items.append(
            GateItem(
                name="pit lane: one height across each mouth",
                threshold=(
                    "the lane's and the track's planes within "
                    f"{mouth_tol_m * 100:.0f} cm on the line they share"
                ),
                measured=(
                    f"largest difference {dz['after_max_m'] * 100:.2f} cm "
                    f"(rms {dz['after_rms_m'] * 100:.2f}; each fitted alone "
                    f"{dz['before_max_m'] * 100:.1f} cm)"
                ),
                passed=bool(dz["after_max_m"] <= mouth_tol_m),
            )
        )
    kinds = sorted(ln["kind"] for ln in pit.meta["lines"])
    items.append(
        GateItem(
            name="pit lane: lines across",
            threshold=(
                "the pit-entry and pit-exit speed-limit lines found"
                if speed_lines
                else "reported: the lines across the lane found"
            ),
            measured="; ".join(f"{ln['name']} s {ln['s_m']:.1f} m" for ln in pit.meta["lines"])
            or "none",
            passed=(LINE_ENTRY in kinds and LINE_EXIT in kinds) if speed_lines else None,
        )
    )
    notes.append(
        f"Pit lane: seed OSM way {way} v{pit.meta.get('osm_version')} (built from "
        f"v{way_version}); working lane s {_stretch_text(pit.meta['working_lane'])} m; "
        f"covered s {_stretch_text(pit.meta['covered'])} m; bridged left "
        f"{_stretch_text(pit.meta['bridges']['left'])} m, right "
        f"{_stretch_text(pit.meta['bridges']['right'])} m."
    )
    return items, notes
