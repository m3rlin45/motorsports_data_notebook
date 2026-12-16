"""The ground points with the flight strips levelled, and the profiles
refitted to them (#251).

The prefecture's survey was flown in overlapping strips, and the strips
disagree in height by ±2–3 cm (up to 7 cm), by strip, along it and with the
scan angle. A section's plane read on the ground model, or on the raw
points, mixes them; where the strips over the road change, the road seems
to step by a centimetre or two. This module levels the strips on the road's
own points and measures the sections' planes on the levelled points; the
base pipeline fits the profiles to those (:func:`refit_track`,
:func:`refit_pit`), and the residual grid (:mod:`.survey_residual`, an
optional layer) reads the same levelled points, so the plane and the grid
share one datum.

1. **Points** (:func:`collect_points`): class 2 and the road's class-1
   returns within :data:`.survey.GROUND_DZ_M` of the ground model, in the
   table's corridor, one LAS tile at a time.
2. **Where** (:func:`locate_points`): each point's station and offset on
   the reference line.
3. **Strips** (:func:`adjust_strips`): where two or more strips see the
   same 1 m × 0.5 m cell of asphalt, each strip's median less the mean of
   the strips'; per :data:`STRIP_BLOCK_M` of ``s`` the median of that,
   smoothed over ±:data:`STRIP_SMOOTH_BLOCKS` blocks, held at zero mean per
   block (weighted by the strips' points), iterated. A real surface feature
   is seen by every strip alike and is not taken out.
4. **Datum** (:class:`StripModel`): the levelled points' level is the
   strips' mean, which is not the ground model's. The difference between
   the ground model's section heights and the levelled points' is averaged
   over ±:data:`DATUM_HALF_M` and added back, so the lap's long-wave level
   stays the ground model's (the terrain, GSI, the 544–581 m figures) and
   only the strips' consistent shape comes from the points.
5. **Sections** (:func:`section_planes`): per station a least-squares line
   across the asphalt (edges less :data:`.survey.SLOPE_MARGIN_M`, the merge
   area beyond a blend line left out) through the levelled points: the
   height at the reference line and the cross-slope.
6. **Profiles**: :func:`.survey_line.fit_profile` on those, regularised for
   their noise (:func:`regularisation`).
"""

from __future__ import annotations

import logging
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

import numpy as np

from . import survey as sv
from . import survey_line
from . import survey_path as spth

logger = logging.getLogger(__name__)

#: Flight-strip offsets: per block of s (m), smoothed over ± this many
#: blocks, iterated.
STRIP_BLOCK_M = 10.0
STRIP_SMOOTH_BLOCKS = 2
STRIP_ITERATIONS = 4
#: Points kept: within this of the plane (m); a car or a person is not ground.
POINT_MAX_M = 0.3
#: The asphalt the strips are levelled on stays this far inside the edges
#: (m), clear of the painted line.
EDGE_MARGIN_M = 0.5
#: Cells the strips are compared in: a station by this across (m).
CELL_DD_M = 0.5
#: The datum: the ground model's level is kept over this half-window (m).
#: The strips' disagreements run 30–130 m along the lap; a 500 m window
#: passes under a quarter of the longest, and the lap's long-wave level is
#: the ground model's.
DATUM_HALF_M = 250.0
#: A section's plane needs this many points and this width (m) ...
SECTION_MIN_POINTS = 50
SECTION_MIN_WIDTH_M = 3.0
#: ... and drops points this far off the first line (m): a painted arrow's
#: sheen, a leaf.
SECTION_CLIP_M = 0.04
#: The profiles' regularisation on the levelled points' sections is the
#: ground model's (:data:`.survey_line.Z_MU`, :data:`.survey_line.CS_MU`)
#: scaled by the ratio of the two's white noise per station
#: (:func:`regularisation`: at Fuji about a fifth on the track, 0.36 mm
#: against 1.82 for the height, 0.010 points against 0.047 for the
#: cross-slope, and 0.28 on the pit lane), so that the fit leaves the same
#: share of noise; the ratio is held within these bounds.
MU_RATIO_MIN = 0.1
MU_RATIO_MAX = 1.0

_NS = 256  # flight-line ids are packed with a block number


# ------------------------------------------------------------------ points


@dataclass
class GroundPoints:
    east: np.ndarray
    north: np.ndarray
    z: np.ndarray
    source: np.ndarray
    tile: np.ndarray


def collect_points(
    tables: list[dict[str, np.ndarray]], las_files: list[Path], dem: sv.Raster
) -> GroundPoints:
    """The ground points within each table's corridor (the outermost of its
    limits, kerbs, islands and edges, plus a metre), one tile at a time."""
    ee, nn = [], []
    for c in tables:
        nx, ny = -np.sin(c["heading_rad"]), np.cos(c["heading_rad"])
        left, right = _outer(c, "left"), _outer(c, "right")
        for f in np.linspace(0.0, 1.0, 64):
            d = -(right + 1.0) + f * (left + right + 2.0)
            ee.append(c["x_m"] + nx * d)
            nn.append(c["y_m"] + ny * d)
    mask = sv.corridor_mask(dem, np.concatenate(ee), np.concatenate(nn), 0.8).reshape(-1)
    cols: dict[str, list[np.ndarray]] = {k: [] for k in ("e", "n", "z", "src", "tile")}
    for ti, las in enumerate(las_files):
        p = sv.read_las(las)
        flat, ok = sv._cells(dem, p.east, p.north)
        sel = ok & np.isin(p.classification, (1, 2))
        sel[sel] = mask[flat[sel]]
        idx = np.flatnonzero(sel)
        sub = sv.LasPoints(
            p.east[idx],
            p.north[idx],
            p.z[idx],
            p.intensity[idx],
            p.classification[idx],
            p.source[idx],
            p.scan_angle[idx],
        )
        keep = sv.near_ground(sub, dem)
        cols["e"].append(np.asarray(sub.east[keep], float))
        cols["n"].append(np.asarray(sub.north[keep], float))
        cols["z"].append(np.asarray(sub.z[keep], float))
        cols["src"].append(np.asarray(sub.source[keep], np.int64))
        cols["tile"].append(np.full(int(keep.sum()), ti, np.int64))
    cat = {k: (np.concatenate(v) if v else np.zeros(0)) for k, v in cols.items()}
    return GroundPoints(cat["e"], cat["n"], cat["z"], cat["src"].astype(int), cat["tile"])


def _col(c: dict[str, np.ndarray], name: str, n: int) -> np.ndarray:
    return np.asarray(c[name], float) if name in c else np.full(n, np.nan)


def _outer(c: dict[str, np.ndarray], side: str) -> np.ndarray:
    """How far the surface reaches on ``side`` (m, outward): the outermost of
    the edge (plus its paint), the limit, a kerb and an island."""
    n = len(c["s_m"])
    edge = _col(c, f"{side}_m", n)
    parts = [edge + np.nan_to_num(_col(c, f"{side}_paint_m", n))]
    for name in (f"{side}_limit_m", f"{side}_kerb_m", f"{side}_island_m"):
        parts.append(_col(c, name, n))
    return np.asarray(np.nanmax(np.c_[tuple(parts)], axis=1))


def locate_points(
    track: spth.SurveyTrack, east: np.ndarray, north: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """``(s, d, plane, along_miss)``: each point's station and offset on the
    reference line (the nearest station, then Newton steps on the smooth
    line, as :meth:`.survey_path.SurveyTrack.locate`), the plane's height
    there (``z + d·tan(bank)``, the path's) and how far the foot misses the
    line's ends (m; 0 on a closed line)."""
    from scipy.spatial import cKDTree

    _, k = cKDTree(np.c_[track.x, track.y]).query(np.c_[east, north])
    hd = track.heading[k]
    s = track.s[k] + (east - track.x[k]) * np.cos(hd) + (north - track.y[k]) * np.sin(hd)
    for _ in range(3):
        r = track.reference(s)
        tx, ty = np.cos(r["heading"]), np.sin(r["heading"])
        ex, ey = east - r["x"], north - r["y"]
        along = ex * tx + ey * ty
        d = -ex * ty + ey * tx
        s = s + along / np.maximum(1.0 - (-r["kappa"]) * d, 1e-3)
    miss = np.zeros_like(s)
    if track.closed:
        s = np.mod(s, track.length_m)
    else:
        miss = np.maximum(0.0, -s) + np.maximum(0.0, s - track.length_m)
        s = np.clip(s, 0.0, track.length_m)
    r = track.reference(s)
    d = -(east - r["x"]) * np.sin(r["heading"]) + (north - r["y"]) * np.cos(r["heading"])
    return s, d, r["z"] + r["cross"] * d, miss


# ------------------------------------------------------------------ strips


def _medians(key: np.ndarray, v: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Per distinct key: the key, the median of ``v`` and the count."""
    if len(key) == 0:
        return np.zeros(0, np.int64), np.zeros(0), np.zeros(0, np.int64)
    o = np.lexsort((v, key))
    kk, vv = key[o], v[o]
    u, st, cnt = np.unique(kk, return_index=True, return_counts=True)
    return u, 0.5 * (vv[st + (cnt - 1) // 2] + vv[st + cnt // 2]), cnt


@dataclass
class StripAdjustment:
    """Per point, the height taken off (m), and the offsets per block."""

    correction: np.ndarray
    offsets: np.ndarray  # (blocks, _NS), m
    weights: np.ndarray  # (blocks, _NS), points
    steps: list[float] = field(default_factory=list)  # rms change per iteration, m


def adjust_strips(
    s: np.ndarray,
    cell: np.ndarray,
    residual: np.ndarray,
    source: np.ndarray,
    level_on: np.ndarray,
    length_m: float,
    closed: bool,
) -> StripAdjustment:
    """Each flight strip's height offset from the others, read where
    ``level_on`` (the asphalt) in the cells two or more strips see: there,
    each strip's median in the cell less the mean of the strips' medians;
    per block of :data:`STRIP_BLOCK_M`, the median of that over the cells,
    smoothed along ``s`` over ± :data:`STRIP_SMOOTH_BLOCKS` blocks
    (weighted by cells), with the mean per block weighted by the strips'
    points held at zero (the level stays the mixture's), linear between
    block centres; :data:`STRIP_ITERATIONS` times."""
    nb = max(1, int(np.ceil(length_m / STRIP_BLOCK_M)))
    blk = np.minimum((s // STRIP_BLOCK_M).astype(np.int64), nb - 1)
    src = np.asarray(source, np.int64) % _NS
    r = residual.copy()
    corr = np.zeros_like(r)
    off_tot = np.zeros((nb, _NS))
    steps: list[float] = []
    lv = np.flatnonzero(level_on)
    # the strips' points per block: the gauge's weights
    pw = np.zeros((nb, _NS))
    np.add.at(pw, (blk[lv], src[lv]), 1.0)
    # each cell's block (from its first point)
    cells_lv, first_pt = np.unique(cell[lv], return_index=True)
    blk_of = blk[lv][first_pt]
    for _ in range(STRIP_ITERATIONS):
        # each strip's median in each cell it has 3 points in
        key = cell[lv] * _NS + src[lv]
        ucs, mcs, ncs = _medians(key, r[lv])
        ok = ncs >= 3
        ucs, mcs = ucs[ok], mcs[ok]
        c_of = ucs // _NS
        uc, first, nstrips = np.unique(c_of, return_index=True, return_counts=True)
        mean = np.add.reduceat(mcs, first) / nstrips
        many = np.repeat(nstrips >= 2, nstrips)
        dev = (mcs - np.repeat(mean, nstrips))[many]
        k_src = (ucs % _NS)[many]
        k_blk = blk_of[np.searchsorted(cells_lv, c_of[many])]
        u2, med2, cnt2 = _medians(k_blk * _NS + k_src, dev)
        off = np.zeros((nb, _NS))
        w = np.zeros((nb, _NS))
        off[u2 // _NS, u2 % _NS] = med2
        w[u2 // _NS, u2 % _NS] = cnt2
        sm = np.zeros_like(off)
        sw = np.zeros_like(w)
        for sh in range(-STRIP_SMOOTH_BLOCKS, STRIP_SMOOTH_BLOCKS + 1):
            if closed:
                sm += np.roll(off * w, sh, axis=0)
                sw += np.roll(w, sh, axis=0)
            else:
                a, b = max(0, sh), nb + min(0, sh)
                sm[a:b] += (off * w)[a - sh : b - sh]
                sw[a:b] += w[a - sh : b - sh]
        est = sw > 0
        off_s = np.where(est, sm / np.maximum(sw, 1.0), 0.0)
        gauge = (off_s * pw).sum(axis=1) / np.maximum(pw.sum(axis=1), 1.0)
        off_s = np.where(est, off_s - gauge[:, None], 0.0)
        off_tot += off_s
        u_ = s / STRIP_BLOCK_M - 0.5
        b0 = np.floor(u_).astype(np.int64)
        t = u_ - b0
        if closed:
            b1 = (b0 + 1) % nb
            b0 = b0 % nb
        else:
            b1 = np.clip(b0 + 1, 0, nb - 1)
            b0 = np.clip(b0, 0, nb - 1)
        step = off_s[b0, src] * (1.0 - t) + off_s[b1, src] * t
        corr += step
        r -= step
        steps.append(float(np.sqrt(np.mean(step[lv] ** 2))) if len(lv) else 0.0)
    return StripAdjustment(corr, off_tot, pw, steps)


# ------------------------------------------------------------------ the model


@dataclass
class StripModel:
    """What is taken off each point's height: its strip's offset (per block
    of ``s``, linear between block centres) less the datum (per station,
    linear between them): ``correction(s, source)``."""

    offsets: np.ndarray  # (blocks, _NS), m
    datum_m: np.ndarray  # per station, m, added to every point
    spacing_m: float
    length_m: float
    closed: bool
    meta: dict[str, Any] = field(default_factory=dict)

    def strip_offset(self, s: np.ndarray, source: np.ndarray) -> np.ndarray:
        nb = self.offsets.shape[0]
        src = np.asarray(source, np.int64) % _NS
        u_ = np.asarray(s, float) / STRIP_BLOCK_M - 0.5
        b0 = np.floor(u_).astype(np.int64)
        t = u_ - b0
        if self.closed:
            b1 = (b0 + 1) % nb
            b0 = b0 % nb
        else:
            b1 = np.clip(b0 + 1, 0, nb - 1)
            b0 = np.clip(b0, 0, nb - 1)
        return np.asarray(self.offsets[b0, src] * (1.0 - t) + self.offsets[b1, src] * t)

    def datum(self, s: np.ndarray) -> np.ndarray:
        n = len(self.datum_m)
        st = np.arange(n) * self.spacing_m
        if self.closed:
            return np.asarray(np.interp(s, st, self.datum_m, period=self.length_m))
        return np.asarray(np.interp(s, st, self.datum_m))

    def correction(self, s: np.ndarray, source: np.ndarray) -> np.ndarray:
        """The height to take off a point at ``s`` of strip ``source`` (m)."""
        return np.asarray(self.strip_offset(s, source) - self.datum(s))


def moving_mean(v: np.ndarray, half: int, *, closed: bool) -> np.ndarray:
    """The mean of the finite samples within ± ``half`` (round the lap when
    closed; the window cut at the ends when open)."""
    v = np.asarray(v, float)
    ok = np.isfinite(v)
    k = np.ones(2 * half + 1)
    if closed:
        reps = int(np.ceil(half / len(v))) + 1
        a = np.tile(np.where(ok, v, 0.0), 2 * reps + 1)
        o = np.tile(ok.astype(float), 2 * reps + 1)
        num = np.convolve(a, k, "same")[reps * len(v) : (reps + 1) * len(v)]
        den = np.convolve(o, k, "same")[reps * len(v) : (reps + 1) * len(v)]
    else:
        cv = np.r_[0.0, np.cumsum(np.where(ok, v, 0.0))]
        co = np.r_[0.0, np.cumsum(ok.astype(float))]
        i = np.arange(len(v))
        a, b = np.maximum(i - half, 0), np.minimum(i + half + 1, len(v))
        num, den = cv[b] - cv[a], co[b] - co[a]
    return np.asarray(np.where(den > 0, num / np.maximum(den, 1.0), np.nan))


def section_planes(
    st: np.ndarray,
    d: np.ndarray,
    z: np.ndarray,
    lo: np.ndarray,
    hi: np.ndarray,
    n: int,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """``(height, slope, points)`` per station: a least-squares line
    ``z = a + b·d`` through the points of station ``st`` with ``lo ≤ d ≤
    hi`` (``a`` the height at the reference line, ``b`` the cross-slope,
    positive where the left is higher), fitted again without the points
    more than :data:`SECTION_CLIP_M` off the first; NaN where there are
    fewer than :data:`SECTION_MIN_POINTS` points or they span under
    :data:`SECTION_MIN_WIDTH_M`."""
    use = (d >= lo[st]) & (d <= hi[st])
    a = b = np.full(n, np.nan)
    cnt = np.zeros(n)
    for _ in range(2):
        w = use.astype(float)

        def tot(v: Any) -> np.ndarray:
            return np.bincount(st, weights=w * v, minlength=n)

        s0 = tot(1.0)
        md = tot(d) / np.maximum(s0, 1.0)
        mz = tot(z) / np.maximum(s0, 1.0)
        vdd = tot(d * d) / np.maximum(s0, 1.0) - md * md
        cdz = tot(d * z) / np.maximum(s0, 1.0) - md * mz
        b = cdz / np.maximum(vdd, 1e-9)
        a = mz - b * md
        cnt = s0
        fit = a[st] + b[st] * d
        use = use & (np.abs(z - fit) <= SECTION_CLIP_M)
    width = hi - lo
    bad = (cnt < SECTION_MIN_POINTS) | ~(width >= SECTION_MIN_WIDTH_M)
    a = np.where(bad, np.nan, a)
    b = np.where(bad, np.nan, b)
    return a, b, cnt


@dataclass
class Levelled:
    """A table's levelled points and sections."""

    model: StripModel
    height: np.ndarray  # per station, at the reference line, on the datum
    slope: np.ndarray
    points: np.ndarray  # per station, in the section
    dem_height: np.ndarray  # the ground model's section height (as measured before)
    ground: GroundPoints  # the points read (the table's corridor)
    noise: dict[str, float] = field(default_factory=dict)


def _white_noise(v: np.ndarray) -> float:
    q = v - 0.5 * (np.roll(v, 1) + np.roll(v, -1))
    return float(1.4826 * np.nanmedian(np.abs(q[1:-1])) / np.sqrt(1.5))


def level(
    track: spth.SurveyTrack,
    pts: GroundPoints,
    lo: np.ndarray,
    hi: np.ndarray,
    dem_height: np.ndarray,
    dem_slope: np.ndarray,
) -> Levelled:
    """The strips levelled on ``track``'s asphalt, the datum tied to
    ``dem_height`` (the ground model's section heights) and the sections'
    planes between ``lo`` and ``hi`` (offsets, positive left)."""
    n = len(track.s)
    s, d, plane, miss = locate_points(track, pts.east, pts.north)
    st = np.round(s / track.h).astype(np.int64)
    st = st % n if track.closed else np.clip(st, 0, n - 1)
    res = pts.z - plane
    left, right = _outer(track.columns, "left"), _outer(track.columns, "right")
    on = (miss <= 0.5 * track.h) & (d <= left[st]) & (d >= -right[st])
    on &= np.abs(res) <= POINT_MAX_M
    s, d, res, st, z = s[on], d[on], res[on], st[on], pts.z[on]
    src = pts.source[on]
    j_lo = int(np.floor(np.nanmin(-right) / CELL_DD_M + 0.5))
    nd = int(np.ceil(np.nanmax(left) / CELL_DD_M - 0.5)) - j_lo + 1
    jj = np.clip(np.round(d / CELL_DD_M).astype(np.int64) - j_lo, 0, nd - 1)
    cell = st * nd + jj
    lv = (d < track.left_m[st] - EDGE_MARGIN_M) & (d > -track.right_m[st] + EDGE_MARGIN_M)
    adj = adjust_strips(s, cell, res, src, lv, track.length_m, track.closed)
    model = StripModel(
        offsets=adj.offsets,
        datum_m=np.zeros(n),
        spacing_m=track.h,
        length_m=track.length_m,
        closed=track.closed,
    )
    zl = z - model.strip_offset(s, src)
    height, slope, cnt = section_planes(st, d, zl, lo, hi, n)
    half = int(round(DATUM_HALF_M / track.h))
    model.datum_m = np.nan_to_num(moving_mean(dem_height - height, half, closed=track.closed))
    height = height + model.datum_m
    model.meta = {
        "strips": sorted(int(v) for v in np.unique(src % _NS)),
        "steps_mm": [round(1000 * v, 3) for v in adj.steps],
        "correction_rms_mm": float(1000 * np.sqrt(np.mean(adj.correction**2))),
        "datum_mm": [float(1000 * np.min(model.datum_m)), float(1000 * np.max(model.datum_m))],
    }
    return Levelled(
        model=model,
        height=height,
        slope=slope,
        points=cnt,
        dem_height=np.asarray(dem_height, float),
        ground=pts,
        noise={
            "height_m": _white_noise(height),
            "slope": _white_noise(slope),
            "dem_height_m": _white_noise(np.asarray(dem_height, float)),
            "dem_slope": _white_noise(np.asarray(dem_slope, float)),
        },
    )


def regularisation(lev: Levelled) -> tuple[float, float]:
    """``(z_mu, cs_mu)`` for :func:`.survey_line.fit_profile` on the points'
    sections: the ground model's scaled by the ratio of the white noise."""

    def ratio(a: float, b: float) -> float:
        r = a / b if b > 0 and np.isfinite(a / b) else MU_RATIO_MAX
        return float(np.clip(r, MU_RATIO_MIN, MU_RATIO_MAX))

    nz = lev.noise
    return (
        survey_line.Z_MU * ratio(nz["height_m"], nz["dem_height_m"]),
        survey_line.CS_MU * ratio(nz["slope"], nz["dem_slope"]),
    )


def _span(c: dict[str, np.ndarray], *, merge: bool) -> tuple[np.ndarray, np.ndarray]:
    """The asphalt a section's plane is read on: the edges less
    :data:`.survey.SLOPE_MARGIN_M`, and on a side with a blend line the line
    less the margin unless ``merge``."""
    n = len(c["s_m"])
    out = []
    for side in ("left", "right"):
        edge = _col(c, f"{side}_m", n)
        blend = _col(c, f"{side}_blend_m", n)
        if not merge:
            edge = np.where(np.isfinite(blend) & (blend < edge), blend, edge)
        out.append(edge - sv.SLOPE_MARGIN_M)
    return -out[1], out[0]


def _measured(lev: Levelled, dem_z: np.ndarray, dem_slope: np.ndarray) -> tuple[np.ndarray, ...]:
    """The sections' heights and slopes from the points, the ground model's
    where the points are too few (a bridge's shadow): ``(z, slope, from_points)``."""
    ok = np.isfinite(lev.height) & np.isfinite(lev.slope)
    z = np.where(ok, lev.height, dem_z)
    slope = np.where(ok, lev.slope, dem_slope)
    return z, slope, ok


def refit_track(survey: Any, las_files: list[Path], dem: sv.Raster) -> Levelled:
    """The track's sections and profiles from the levelled points: the
    columns ``z_section_m``, ``cross_slope``, ``z_m``, ``grade``,
    ``kappa_v_1_per_m``, ``bank_rad``, ``twist_rad_per_m`` replaced (the
    plan geometry is not touched); the model in ``survey.meta["strips"]``."""
    c = survey.columns
    track = spth.SurveyTrack.from_columns(c, closed=True)
    pts = collect_points([c], las_files, dem)
    lo, hi = _span(c, merge=False)
    dem_z = np.asarray(c["z_section_m"], float).copy()
    dem_slope = np.asarray(c["cross_slope"], float).copy()
    lev = level(track, pts, lo, hi, dem_z, dem_slope)
    z, slope, ok = _measured(lev, dem_z, dem_slope)
    z_mu, cs_mu = regularisation(lev)
    prof = survey_line.fit_profile(z, slope, track.h, closed=True, z_mu=z_mu, cs_mu=cs_mu)
    survey.meta["strips"] = lev.model
    survey.meta["ground"] = lev.ground
    survey.meta["strip_refit"] = {
        "mu": (z_mu, cs_mu),
        "dem_z_section_m": dem_z,
        "dem_cross_slope": dem_slope,
        "dem_z_m": np.asarray(c["z_m"], float).copy(),
        "dem_bank_rad": np.asarray(c["bank_rad"], float).copy(),
        "from_points": ok,
        "noise": lev.noise,
    }
    c["z_section_m"] = z
    c["cross_slope"] = slope
    c["z_m"] = prof.z
    c["grade"] = prof.grade
    c["kappa_v_1_per_m"] = prof.kappa_v
    c["bank_rad"] = prof.bank
    c["twist_rad_per_m"] = prof.twist
    survey.meta.setdefault("line", {})["z_section_rms_m"] = float(
        np.sqrt(np.nanmean((z - prof.z) ** 2))
    )
    return lev


def refit_pit(
    pit: Any,
    track_cols: dict[str, np.ndarray],
    las_files: list[Path],
    dem: sv.Raster,
) -> Levelled:
    """The pit lane's the same way, its height held to the track's across
    each mouth as before (:func:`.survey_pit.pit_profiles`)."""
    from . import survey_pit

    c = pit.columns
    track = spth.SurveyTrack.from_columns(c, closed=False)
    pts = collect_points([c], las_files, dem)
    left, right = np.asarray(c["left_m"], float), np.asarray(c["right_m"], float)
    left_sec = np.maximum(left, survey_pit.MOUTH_SECTION_M + 2 * sv.SLOPE_MARGIN_M - right)
    lo, hi = -(right - sv.SLOPE_MARGIN_M), left_sec - sv.SLOPE_MARGIN_M
    dem_z = np.asarray(c["z_section_m"], float).copy()
    dem_slope = np.asarray(c["cross_slope"], float).copy()
    lev = level(track, pts, lo, hi, dem_z, dem_slope)
    z, slope, ok = _measured(lev, dem_z, dem_slope)
    z_mu, cs_mu = regularisation(lev)
    prof, mouth_dz = survey_pit.pit_profiles(
        z,
        slope,
        track.h,
        left,
        np.asarray(c["join_track_s_m"], float),
        track_cols,
        z_mu=z_mu,
        cs_mu=cs_mu,
    )
    pit.meta["strips"] = lev.model
    pit.meta["ground"] = lev.ground
    pit.meta["strip_refit"] = {
        "mu": (z_mu, cs_mu),
        "dem_z_section_m": dem_z,
        "dem_z_m": np.asarray(c["z_m"], float).copy(),
        "dem_bank_rad": np.asarray(c["bank_rad"], float).copy(),
        "from_points": ok,
        "noise": lev.noise,
    }
    pit.meta["mouth_dz"] = mouth_dz
    c["z_section_m"] = z
    c["cross_slope"] = slope
    c["z_m"] = prof.z
    c["grade"] = prof.grade
    c["kappa_v_1_per_m"] = prof.kappa_v
    c["bank_rad"] = prof.bank
    c["twist_rad_per_m"] = prof.twist
    return lev


def refit_items(meta: dict[str, Any], columns: dict[str, np.ndarray], *, label: str) -> list:
    """The gate's item on the refit: the strips, the datum and how far the
    fitted height is from the ground model's sections."""
    from .gates import GateItem

    r = meta["strip_refit"]
    model: StripModel = meta["strips"]
    off = np.asarray(columns["z_m"], float) - r["dem_z_section_m"]
    old = r["dem_z_m"] - r["dem_z_section_m"]
    k = int(np.nanargmax(np.abs(off)))
    return [
        GateItem(
            f"{label}: heights on the levelled strips",
            None,
            f"{len(model.meta['strips'])} flight strips levelled (corrections "
            f"{model.meta['correction_rms_mm']:.1f} mm rms); the sections from the points at "
            f"{np.mean(r['from_points']):.1%} of stations (the ground model's elsewhere); their "
            f"white noise {1000 * r['noise']['height_m']:.2f} mm and "
            f"{100 * r['noise']['slope']:.4f} points (the ground model's "
            f"{1000 * r['noise']['dem_height_m']:.2f} mm and {100 * r['noise']['dem_slope']:.4f}; "
            f"so the fit's regularisation {r['mu'][0]:.2f} and {r['mu'][1]:.3f}); datum: the ground model's level over "
            f"±{DATUM_HALF_M:.0f} m (added {model.meta['datum_mm'][0]:+.1f} to "
            f"{model.meta['datum_mm'][1]:+.1f} mm); z_m off the ground model's sections: mean "
            f"{1000 * np.nanmean(off):+.1f} mm, rms {1000 * np.sqrt(np.nanmean(off**2)):.1f}, "
            f"largest {1000 * off[k]:+.1f} at s {float(columns['s_m'][k]):.0f} m (before: rms "
            f"{1000 * np.sqrt(np.nanmean(old**2)):.1f}, largest "
            f"{1000 * np.nanmax(np.abs(old)):.1f})",
            "reported",
        )
    ]
