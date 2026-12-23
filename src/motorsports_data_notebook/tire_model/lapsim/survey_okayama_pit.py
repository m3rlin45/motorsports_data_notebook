"""The Okayama pit lane from the iBox orthophoto and GSI's heights (#558)."""

from __future__ import annotations

import json
import logging
from pathlib import Path
from typing import Any, Callable

import numpy as np

from . import survey as sv
from . import survey_okayama as so
from . import survey_pit as sp

logger = logging.getLogger(__name__)

PIT_OSM_WAY = 267173063
PIT_OSM_WAY_VERSION = 8

PIT_ATTRIBUTION = (
    so.ATTRIBUTION.replace(
        "a smooth reference line, width, track limits and kerbs,",
        "a smooth reference line, width, the working lane and the lines across the lane,",
    )
    .replace(
        f"OpenStreetMap way {so.OSM_WAY} v{so.OSM_WAY_VERSION},",
        f"OpenStreetMap way {PIT_OSM_WAY} v{PIT_OSM_WAY_VERSION} (the pit lane),",
    )
    .replace("lapsim/survey_okayama.py)", "lapsim/survey_okayama.py and survey_okayama_pit.py)")
)

ENTRY_TRACK_S_M = (3015.0, 3067.0)
SEED_OFF_M = 2.5
LANE_ALONG_M = 1.0
LANE_REF_HALF_M = 2.0
GRASS_B_MIN = 16.0
ROOF_DY = 25.0
ROOF_RUN_M = 3.0
#: ... or, in a section where the photo shows no roof right of the line, no
#: ground return in runs this long across (the control tower's dark roof,
#: which the photo's brightness misses; where a bright roof shows, the
#: flag's ragged start under the eaves is not used).
ROOF_FLAG_RUN_M = 5.0
COVER_SHARE = 0.5
COVER_MIN_M = 3.0
CROSS_RATIO = 1.10
SF_TRACK_S_M = 0.0
CONTROL_TOL_M = 2.0
MOUTH_TOL_M = 0.01
JOIN_LINE_M = 0.5
LINES_BY_EYE: tuple[tuple[float, str], ...] = (
    (3067.0, "pit-in line, across the track and the lane"),
    (3210.0, "after the entry's S"),
    (3300.0, "beside the tyre barriers"),
    (3393.0, "after the first building"),
    (9.3, "past the pit wall's end"),
    (13.9, "past the pit wall's end"),
)
LINES_TOL_M = 1.0
EDGE_TRACK_TOL_M = 0.10
KERB_CHECK_TRACK_S_M = (3068.0, 3100.0)
GARAGE_FRONT_NOTE = (
    "the front edge of their roofs as the photo shows it (the start of a band at least 3 m "
    "wide clearly brighter than the lane's asphalt): the doors lie under the roof's overhang "
    "or behind it, which the photo does not show, and the photo is not a true orthophoto, so "
    "the roof's edge is drawn displaced from the building's footprint by its height times "
    "the view's slope"
)


def default_pit_table_path() -> Path:
    """Where the pit lane's table is committed, next to the track's."""
    return so.default_table_path().with_name("okayama_gp_pit.csv")


class Luminance:
    """The photo's luminance as a surface (``sample(east, north)``)."""

    def __init__(self, ortho: sv.Ortho) -> None:
        self.ortho = ortho

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        return np.asarray(so.colour_parts(so.ortho_bilinear(self.ortho, east, north))[0])


def _long_runs(mask: np.ndarray, k: int) -> np.ndarray:
    """``mask`` (rows × cells) kept only in runs of ``k`` cells or more
    along each row."""
    out = np.zeros_like(mask, dtype=bool)
    for r in range(mask.shape[0]):
        for a, b in sp.open_runs(mask[r]):
            if b - a >= k:
                out[r, a:b] = True
    return out


class NoReturn:
    """Where the iBox ground model has no laser point: its cells' flag 0."""

    def __init__(self, grid: sv.Raster, flag: np.ndarray) -> None:
        self.grid, self.flag = grid, flag

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        g = self.grid
        col = np.floor((np.asarray(east, float) - g.east0) / g.cell).astype(int)
        row = np.floor((g.north1 - np.asarray(north, float)) / g.cell).astype(int)
        inside = (row >= 0) & (row < self.flag.shape[0]) & (col >= 0) & (col < self.flag.shape[1])
        out = np.zeros(np.shape(col), bool)
        out[inside] = self.flag[row[inside], col[inside]] == 0
        return out


def blocked_cells(
    no_return: NoReturn, profiler: so.OrthoProfiler
) -> Callable[[np.ndarray, np.ndarray], np.ndarray]:

    def blocked(prof: np.ndarray, offsets: np.ndarray) -> np.ndarray:
        if profiler.lum is None or profiler.asphalt is None:  # pragma: no cover
            raise RuntimeError("the profiler has read no sections")
        if profiler.last is None:  # pragma: no cover - set by the walk
            raise RuntimeError("the profiler has read no sections")
        e, n, te, tn = profiler.last
        pe = e[:, None] - tn[:, None] * offsets[None, :]
        pn = n[:, None] + te[:, None] * offsets[None, :]
        step = float(offsets[1] - offsets[0])
        wall = _long_runs(no_return.sample(pe, pn), max(1, int(round(sv.WALL_RUN_M / step))))
        bright = np.nan_to_num(profiler.lum) >= profiler.asphalt.y[:, None] + ROOF_DY
        roof = _long_runs(bright, max(1, int(round(ROOF_RUN_M / step))))
        dark = _long_runs(no_return.sample(pe, pn), max(1, int(round(ROOF_FLAG_RUN_M / step))))
        right = offsets[None, :] < 0.0
        seen = np.any(roof & right, axis=1)
        roof = np.where(seen[:, None], roof, dark)
        return np.where(offsets[None, :] < 0.0, roof, wall)

    return blocked


def off_the_track(
    east: np.ndarray, north: np.ndarray, track_cols: dict[str, np.ndarray]
) -> tuple[np.ndarray, np.ndarray]:
    s_t = np.asarray(track_cols["s_m"], float)
    length = float(s_t[-1] + (s_t[-1] - s_t[-2]))
    s, d = sv.project_closed(track_cols["x_m"], track_cols["y_m"], east, north)
    lim = -(np.interp(s, s_t, track_cols["right_m"], period=length) + SEED_OFF_M)
    if not np.any(d > lim):
        return east, north
    d = np.minimum(d, lim)
    head = np.unwrap(track_cols["heading_rad"])
    th = np.interp(
        s,
        np.r_[s_t, length],
        np.r_[head, head[0] + (head[-1] - head[0]) * len(s_t) / (len(s_t) - 1)],
    )
    e = np.interp(s, s_t, track_cols["x_m"], period=length) - np.sin(th) * d
    n = np.interp(s, s_t, track_cols["y_m"], period=length) + np.cos(th) * d
    half = int(round(sv.SEED_SMOOTH_M / sv.DS_M))
    e, n, _ = sp.resample_open(sp.moving_mean_open(e, half), sp.moving_mean_open(n, half))
    return e, n


def covered_by(no_return: NoReturn) -> Callable[[np.ndarray, np.ndarray], np.ndarray]:
    """Stations with no ground return over more than :data:`COVER_SHARE` of
    the lane's section, in runs of :data:`COVER_MIN_M` along or more."""

    def covered(pe: np.ndarray, pn: np.ndarray) -> np.ndarray:
        out = np.mean(no_return.sample(pe, pn), axis=1) > COVER_SHARE
        keep = np.zeros_like(out)
        for a, b in sp.open_runs(out):
            if (b - a) * sv.DS_M >= COVER_MIN_M:
                keep[a:b] = True
        return keep

    return covered


def joins(mouths: list[dict[str, Any]]) -> tuple[sp.Join, sp.Join]:
    """The entry (:data:`ENTRY_TRACK_S_M`) and the exit: the track survey's
    one lane mouth on the right closed at an opening's start, as at Fuji."""
    exit_ = [
        m
        for m in mouths
        if m["side"] == "right"
        and str(m["reason"]).startswith("lane mouth")
        and str(m["reason"]).endswith("(start)")
    ]
    if len(exit_) != 1:
        raise ValueError(f"expected one pit exit mouth, got {mouths}")
    return (
        sp.Join("entry", *ENTRY_TRACK_S_M),
        sp.Join("exit", float(exit_[0]["s_from_m"]), float(exit_[0]["s_to_m"])),
    )


def exit_seed(
    lane: sp.LaneWalk,
    seed_e: np.ndarray,
    seed_n: np.ndarray,
    track: sp._Track,
    exit_: sp.Join,
) -> tuple[np.ndarray, np.ndarray]:
    """The seed for the walk that is kept."""
    w = lane.walk
    runs = sp.open_runs(np.isfinite(np.asarray(lane.apron, float)))
    if not runs:
        raise ValueError("the first walk found no working lane")
    k0, k = runs[-1][0], runs[-1][1] - 1
    s_mid = exit_.track_s_from_m + 0.5 * float(
        np.mod(exit_.track_s_to_m - exit_.track_s_from_m, track.length)
    )
    m_e, m_n = track.right_edge_at(s_mid)
    gap = float(np.hypot(m_e - w.east[k], m_n - w.north[k]))
    f = np.arange(1, max(2, int(gap / sv.DS_M))) / max(2, int(gap / sv.DS_M))
    s_m, d_m = track.foot(np.array([m_e]), np.array([m_n]))
    tail = track.beside(
        float(s_m[0]) + 1.0, float(s_m[0]) + sp.SEED_MARGIN_M + sp.SEED_EXTEND_M, float(d_m[0])
    )
    half = int(round(sv.SEED_SMOOTH_M / sv.DS_M))
    j = int(np.argmin(np.hypot(seed_e - w.east[k0], seed_n - w.north[k0])))
    j0 = max(1, j - half)
    e = np.r_[seed_e[j0:j], w.east[k0 : k + 1], w.east[k] + f * (m_e - w.east[k]), m_e, tail[0]]
    n = np.r_[seed_n[j0:j], w.north[k0 : k + 1], w.north[k] + f * (m_n - w.north[k]), m_n, tail[1]]
    e, n, _ = sp.resample_open(e, n)
    se, sn = sp.moving_mean_open(e, half), sp.moving_mean_open(n, half)
    wgt = np.clip(np.arange(len(e)) / max(half, 1), 0.0, 1.0)
    e, n, _ = sp.resample_open(e + wgt * (se - e), n + wgt * (sn - n))
    return np.r_[seed_e[:j0], e], np.r_[seed_n[:j0], n]


def survey_pit_lane(
    root: Path,
    track_cols: dict[str, np.ndarray],
    mouths: list[dict[str, Any]],
    ortho: sv.Ortho,
    gsi: sv.Surface,
    grid: sv.Raster,
    flag: np.ndarray,
    *,
    fetch: bool = True,
) -> sp.PitSurvey:
    """The whole pit lane: the seed (fetched once into ``root``), the walks
    on the photo, the edges placed on it, the table on GSI's model."""
    cache = Path(root) / f"osm_way_{PIT_OSM_WAY}.json"
    osm = sv.fetch_osm_seed(cache, PIT_OSM_WAY) if fetch else None
    if osm is None:
        osm = json.loads(cache.read_text())
    _, _, version = sv.osm_line(osm, PIT_OSM_WAY)
    jn = joins(mouths)
    track = sp._Track(track_cols)
    seed_e, seed_n = off_the_track(
        *sp.seed_line(osm, track, *jn, way=PIT_OSM_WAY, plane=so.PLANE), track_cols
    )
    profiler = so.OrthoProfiler(
        ortho,
        along_m=LANE_ALONG_M,
        ref_half_m=LANE_REF_HALF_M,
        closed=False,
        grass_b_min=GRASS_B_MIN,
    )
    no_return = NoReturn(grid, flag)

    def walk(e: np.ndarray, n: np.ndarray) -> sp.LaneWalk:
        return sp.walk_lane(
            None,
            e,
            n,
            profiler=profiler,
            empty=blocked_cells(no_return, profiler),
            join_left=lambda e, n, te, tn: sp.join_crossings(track_cols, jn[:1], e, n, -tn, te),
            join_margin_m=JOIN_LINE_M,
            wall_along_m=sv.WALL_RUN_M,
        )

    lane = walk(*exit_seed(walk(seed_e, seed_n), seed_e, seed_n, track, jn[1]))
    if profiler.asphalt is None:  # pragma: no cover - set by the walk
        raise RuntimeError("the walk did not read the asphalt")
    lane.walk = so.refine_on_ortho(lane.walk, ortho, profiler.asphalt, closed=False)
    lum = Luminance(ortho)
    asphalt_y = np.asarray(profiler.asphalt.y, float)
    pit = sp.derive_pit_table(
        gsi,
        lum,
        lane,
        track_cols,
        jn,
        plane=so.PLANE,
        covered_of=covered_by(no_return),
        sf_track_s=SF_TRACK_S_M,
        speed_lines=False,
        cross_ratio=CROSS_RATIO,
        join_line_m=JOIN_LINE_M,
        centre_on_join=True,
        join_pins=True,
        control_tol_m=CONTROL_TOL_M,
        join_bridged=True,
        join_shared=(True, False),
    )
    pit.meta["osm_version"] = version
    pit.meta["asphalt_y"] = float(np.median(asphalt_y))
    pit.meta["track_length_m"] = track.length
    correct_garage_shadow(pit, ortho)
    complete_exit_join(pit, track_cols)
    pit.meta["lines_score"] = score_lines(pit)
    pit.meta["edge_clearance"] = edge_clearance(pit.columns, track_cols)
    return pit


GARAGE_SHADOW_M = (586.0, 600.0)
GARAGE_SUPPORT_GAPS_M = ((358.0, 368.0), (488.0, 492.0), (508.0, 514.0), GARAGE_SHADOW_M)


def _garage_window(s: np.ndarray, span: tuple[float, float]) -> np.ndarray:
    start, stop = span
    distance = np.maximum(start - 0.5 - s, s - stop - 0.5)
    return np.clip(1.0 - distance / 2.0, 0.0, 1.0)


def correct_garage_shadow(pit: sp.PitSurvey, ortho: sv.Ortho) -> None:
    """Locate the main eave across the #737 shadow on the fixed reference line."""
    from scipy.ndimage import gaussian_filter1d, maximum_filter1d, median_filter
    from scipy.optimize import least_squares

    c = pit.columns
    s = np.round(c["s_m"], 6)
    rows = np.flatnonzero((s >= 360.0) & (s <= 625.0))
    q = s[rows]
    targets = _garage_window(q, GARAGE_SHADOW_M)
    if not np.any((targets > 0) & (c["working_lane"][rows] > 0)):
        return
    blocked = (c["right_bridged"] > 0) | (c["left_join"] > 0) | (c["covered"] > 0)
    blocked |= c["width_m"] < 3.25
    for line in c["line_s_m"][c["line_kind"] > 0]:
        blocked |= np.abs(s - line) <= 2.0
    blocked = maximum_filter1d(blocked, 3, mode="nearest")[rows]

    xy: np.ndarray = np.c_[c["x_m"][rows], c["y_m"][rows]]
    xy = xy.round(6)
    th = np.round(c["heading_rad"][rows], 9)
    normal = np.c_[np.sin(th), -np.cos(th)]
    step = 0.125
    offsets = np.arange(153) * step

    def luminance(d: np.ndarray) -> np.ndarray:
        xy_d = xy[:, None, :] + normal[:, None, :] * d[None, :, None]
        return so.colour_parts(so.ortho_bilinear(ortho, xy_d[..., 0], xy_d[..., 1]))[0]

    central = offsets[offsets <= 1.2]
    across = luminance(offsets)
    asphalt = np.median(np.c_[across[:, : len(central)], luminance(-central)], axis=1)
    asphalt = median_filter(asphalt, size=5, mode="nearest")
    dy = across - asphalt[:, None]
    # Smooth classified pixels along the road. A thin lane marking or the
    # inboard working-lane concrete fails the 3 m roof-band condition.
    pad = round(3.0 / step)
    bright = gaussian_filter1d((dy > 18.0).astype(float), 1.4, axis=0, mode="nearest")
    integral = np.c_[np.zeros(len(rows)), np.cumsum(bright, axis=1)]
    roof_share = (integral[:, pad:] - integral[:, :-pad]) / pad
    bins = np.arange(roof_share.shape[1])
    inboard = np.maximum(0, bins - round(0.55 / step))
    rise = gaussian_filter1d(dy[:, bins] - dy[:, inboard], 1.2, axis=0, mode="nearest")
    usable = (roof_share >= 0.76) & (rise >= 9.0) & (offsets[bins] >= 4.5)
    evidence = np.where(usable, np.clip(rise, 0.0, 52.0) * roof_share, -np.inf)
    k = np.arange(len(rows))
    strongest = np.argmax(evidence, axis=1)
    raw = offsets[strongest] - step
    support = (q >= 369.0) & (q <= 615.0) & (evidence[k, strongest] >= 15.0)
    for span in GARAGE_SUPPORT_GAPS_M:
        support &= _garage_window(q, span) == 0
    if np.count_nonzero(support) < 40 or q[-1] < 615.0:
        return

    # Fit in local map coordinates, then intersect the fitted eave with each
    # original survey normal. A line in metre offsets would follow any drift
    # in the old reference line along the building.
    p = xy + normal * raw[:, None]
    origin = xy[np.searchsorted(q, 500.0)]
    along = xy[np.searchsorted(q, 610.0)] - xy[np.searchsorted(q, 380.0)]
    along /= np.linalg.norm(along)
    outward = np.array([along[1], -along[0]])
    a = (p[support] - origin) @ along
    b = (p[support] - origin) @ outward
    intercept, slope = least_squares(
        lambda v: v[0] + a * v[1] - b,
        [6.0, 0.0],
        loss="soft_l1",
        f_scale=0.24,
    ).x
    eave_normal = outward - slope * along
    denom = normal @ eave_normal
    model = np.divide(
        intercept - (xy - origin) @ eave_normal,
        denom,
        out=np.full_like(denom, np.nan),
        where=np.abs(denom) > 1e-8,
    )
    if np.mean(np.abs(raw[support] - model[support]) <= 0.6) < 0.60:
        return

    near = np.abs(offsets[bins][None, :] - model[:, None]) <= 0.6
    best = np.argmax(np.where(near, evidence, -np.inf), axis=1)
    strength = np.where(near[k, best], evidence[k, best], -np.inf)
    weight = np.clip((strength - 10.0) / 20.0, 0.0, 1.0)
    fitted = model + weight * (offsets[best] - step - model)
    seed = np.round(c["right_m"][rows], 3)
    use = (targets > 0) & (c["working_lane"][rows] > 0) & ~blocked
    use &= np.abs(seed - fitted) >= so.ORTHO_CELL_M
    if not np.any(use):
        return

    idx = rows[use]
    blend = np.where(weight[use] == 1.0, 1.0, targets[use])
    right = seed[use] + blend * (fitted[use] - seed[use])
    c["right_m"][idx] = right
    c["right_x_m"][idx] = c["x_m"][idx] + np.sin(c["heading_rad"][idx]) * right
    c["right_y_m"][idx] = c["y_m"][idx] - np.cos(c["heading_rad"][idx]) * right
    c["width_m"][idx] = c["left_m"][idx] + right
    c["right_bridged"][idx[weight[use] < 0.5]] = 1
    pit.meta["bridges"]["right"] = [
        (round(float(s[a]), 1), round(float(s[b - 1]), 1))
        for a, b in sp.open_runs(c["right_bridged"] > 0)
    ]
    pit.meta["garage_shadow"] = (float(s[idx[0]]), float(s[idx[-1]]))


def complete_exit_join(pit: sp.PitSurvey, track_cols: dict[str, np.ndarray]) -> None:
    """Intersect the first exit taper section at the island's tip.

    The two photos place the end of the separating stripe within a metre
    of the nominal mouth start. The taper crosses the preceding pit
    station's normal just upstream of that start, which the initial join
    search excludes. Extend the search one survey station and use the road
    edge itself when it crosses that section within the pit asphalt.
    """
    c = pit.columns
    entry, exit_ = pit.joins
    runs = sp.open_runs(c["left_join"] > 0)
    if len(runs) != 2 or runs[-1][0] == 0:
        return
    i = runs[-1][0] - 1
    track = sp._Track(track_cols)
    extended = sp.Join("exit", exit_.track_s_from_m - sv.DS_M, exit_.track_s_to_m)
    pe, pn, ps = track.right_edge_between(extended)
    th = c["heading_rad"][i : i + 1]
    nx, ny = -np.sin(th), np.cos(th)
    t, k = sp._cross(c["x_m"][i : i + 1], c["y_m"][i : i + 1], nx, ny, pe, pn)
    if not np.isfinite(t[0]) or not -c["right_m"][i] < t[0] < c["left_m"][i]:
        return
    segment = min(int(k[0]), len(ps) - 2)
    join_s = float(ps[segment] + (k[0] - segment) * (ps[segment + 1] - ps[segment]))
    c["left_m"][i] = t[0]
    c["left_x_m"][i] = c["x_m"][i] + nx[0] * t[0]
    c["left_y_m"][i] = c["y_m"][i] + ny[0] * t[0]
    c["width_m"][i] = c["left_m"][i] + c["right_m"][i]
    c["left_join"][i] = 1
    c["join_track_s_m"][i] = join_s
    c["left_bridged"][i] = 1
    c["left_wall"][i] = 0
    start = min(exit_.track_s_from_m, join_s)
    pit.joins = entry, sp.Join("exit", start, exit_.track_s_to_m)
    pit.meta["joins"][-1].update(
        track_s_from_m=round(start, 2), s_from_m=round(float(c["s_m"][i]), 2)
    )
    for flag, meta in (("left_bridged", pit.meta["bridges"]), ("left_wall", pit.meta)):
        key = "left" if flag == "left_bridged" else flag
        meta[key] = [
            (round(float(c["s_m"][a]), 1), round(float(c["s_m"][b - 1]), 1))
            for a, b in sp.open_runs(c[flag] > 0)
        ]
    # At such a narrow section derive_pit_table extends the DEM fit across
    # the shared road to its left. The raw cross-section is still valid.
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        track_cols,
    )
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    pit.meta["mouth_dz"] = err


def edge_clearance(
    pit_cols: dict[str, np.ndarray], track_cols: dict[str, np.ndarray]
) -> dict[str, Any]:
    """How far the lane's edges stay off the track, outside the joins: each edge point's distance
    beyond the track's right edge (negative: inside the track), and beside the track's kerb
    (:data:`KERB_CHECK_TRACK_S_M`) the left edge's beyond the kerb's outer side (``right_kerb_m``).
    """
    s_t = np.asarray(track_cols["s_m"], float)
    length = float(s_t[-1] + np.median(np.diff(s_t)))
    free = ~(np.asarray(pit_cols["left_join"]) > 0)
    out: dict[str, Any] = {}
    worst: tuple[float, float, str] | None = None
    for side in ("left", "right"):
        ts, d = sv.project_closed(
            track_cols["x_m"], track_cols["y_m"], pit_cols[f"{side}_x_m"], pit_cols[f"{side}_y_m"]
        )
        beyond = -d - np.interp(ts, s_t, track_cols["right_m"], period=length)
        k = np.flatnonzero(free)
        if k.size:
            j = k[np.argmin(beyond[k])]
            if worst is None or beyond[j] < worst[0]:
                worst = (float(beyond[j]), float(pit_cols["s_m"][j]), side)
        if side == "left":
            kerb = np.interp(
                ts, s_t, np.nan_to_num(track_cols["right_kerb_m"], nan=-1e9), period=length
            )
            a, b = KERB_CHECK_TRACK_S_M
            near = free & (ts >= a) & (ts <= b) & (kerb > -1e8)
            kk = np.flatnonzero(near)
            if kk.size:
                gap = -d[kk] - kerb[kk]
                j2 = int(np.argmin(gap))
                out["kerb"] = (float(gap[j2]), float(pit_cols["s_m"][kk[j2]]), int(kk.size))
                out["kerb_inside"] = int(np.sum(gap < -EDGE_TRACK_TOL_M))
    out["track"] = worst
    return out


def score_lines(pit: sp.PitSurvey) -> dict[str, Any]:
    """The lines across the lane found against :data:`LINES_BY_EYE`: each
    list line matched to the nearest found line within
    :data:`LINES_TOL_M` (track s), the found lines matched to none
    (false), the list lines on a join (where the reader does not look)."""
    track_len = float(pit.meta.get("track_length_m", 0.0)) or None
    found = [dict(ln) for ln in pit.meta["lines"]]
    c = pit.columns
    joined_ts = c["track_s_m"][c["left_join"] > 0]
    rows: list[dict[str, Any]] = []
    used: set[int] = set()

    def dist(a: float, b: float) -> float:
        d = a - b
        if track_len:
            d = (d + track_len / 2) % track_len - track_len / 2
        return abs(d)

    for ts, what in LINES_BY_EYE:
        on_join = bool(joined_ts.size) and min(dist(ts, float(v)) for v in joined_ts) <= 1.0
        best = None
        for k, ln in enumerate(found):
            d = dist(ts, float(ln["track_s_m"]))
            if d <= LINES_TOL_M and (best is None or d < best[1]):
                best = (k, d)
        if best is not None:
            used.add(best[0])
        rows.append(
            {
                "track s by eye (m)": ts,
                "what": what,
                "found at track s (m)": (
                    float(found[best[0]]["track_s_m"]) if best is not None else float("nan")
                ),
                "lane s (m)": float(found[best[0]]["s_m"]) if best is not None else float("nan"),
                "off (m)": best[1] if best is not None else float("nan"),
                "note": "on the entry's join: not read there" if on_join and best is None else "",
            }
        )
    false = [ln for k, ln in enumerate(found) if k not in used]
    missed = [r for r in rows if not np.isfinite(r["off (m)"]) and not r["note"]]
    return {"rows": rows, "false": false, "missed": len(missed)}


PIT_TABLE_COLUMNS: dict[str, tuple[str, int]] = dict(sp.PIT_TABLE_COLUMNS)
PIT_TABLE_COLUMNS.update(
    {
        "x_m": (
            "reference line, easting, JGD2011 plane rectangular V (EPSG:6673), m: a smooth line "
            "fitted to the lane's measured centre line (see centre_m), its ends on it",
            6,
        ),
        "y_m": ("reference line, northing, EPSG:6673, m", 6),
        "right_x_m": ("right edge of the lane (the garages' side), easting, m", 3),
        "z_m": (
            "road height on the reference line, m, in GSI's heights as the track's table: a "
            "piecewise-parabolic fit to z_section_m, held across each join to the track's height "
            "on the line the two share",
            5,
        ),
        "z_section_m": (
            "height of the plane fitted across the lane at the reference line, per station on "
            "GSI's 1 m elevation model (over at least 4 m of asphalt: at a join carried on over "
            "the track's), m",
            4,
        ),
        "cross_slope": (
            "cross-slope of the plane fitted across the lane on GSI's model, per station, "
            "positive where the left side is higher",
            5,
        ),
        "cross_rms_m": (
            "rms of GSI's 1 m model about its own least-squares line across the lane (a crown, a "
            "dip), m",
            4,
        ),
        "join_track_s_m": (
            "across a join, where the left edge lies on the track's right edge: the track "
            "table's arc length of that point; empty elsewhere, m",
            3,
        ),
        "left_join": ("1 where the left edge is the track's right edge (a join)", 0),
        "left_wall": (
            "1 where a wall stands beyond the left edge (within 2 m of it, a band at least 1.5 m "
            "wide of the iBox ground model's cells without a laser point)",
            0,
        ),
        "working_lane": (
            "1 along the garages, where the lane is the fast lane and the working lane (pit "
            "boxes) and the right edge is the garages' front (the front edge of their roof on the "
            "photo)",
            0,
        ),
        "covered": (
            "1 where a roof or a bridge covers the lane (over half the section without a laser "
            "point in the iBox ground model, over 3 m or more)",
            0,
        ),
        "line_kind": (
            "that line: 2 the control line carried across the lane, 4 another line across it; 0 "
            "elsewhere (no line is named a speed-limit line: see the header)",
            0,
        ),
    }
)


def pit_header(pit: sp.PitSurvey) -> list[str]:
    """The table's header lines (after the attribution)."""
    c = pit.columns
    entry, exit_ = pit.meta["joins"]
    wl = pit.meta["working_lane"]
    wall = pit.meta["left_wall"]
    lines = (
        "; ".join(
            f"{ln['name']} at s {ln['s_m']:.1f} m (track s {ln['track_s_m']:.1f})"
            for ln in pit.meta["lines"]
        )
        or "none"
    )
    w = c["width_m"][~(c["left_join"] > 0)]
    m = len(c["s_m"])
    narrow_ends = [
        (float(c["s_m"][a]), float(c["s_m"][b - 1]))
        for a, b in sp.open_runs(c["width_m"] < sp.MOUTH_SECTION_M)
        if a == 0 or b == m
    ]
    dz = pit.meta.get("mouth_dz", {}).get("after_max_m", float("nan"))
    past = (
        " and ".join(
            f"{ln['track_s_m']:.1f}"
            for ln in pit.meta["lines"]
            if 0.0 < ln["track_s_m"] < exit_["track_s_from_m"]
        )
        or "none"
    )
    cov = pit.meta["covered"]
    roof_shadow = pit.meta.get("garage_shadow")
    return [
        "Okayama International Circuit (岡山国際サーキット): the pit lane surveyed as its own line, "
        f"every {sv.DS_M:.0f} m (length {pit.length_m:.1f} m), between its two joins on the "
        "track's table (okayama_gp.csv); issue #558.",
        "Sources as the track's: the edges from the Okayama iBox orthophoto (0.25 m), the "
        "heights from GSI's 1 m elevation tiles (dem1a_png, zoom 17), on the track's datum (see "
        "okayama_gp.csv). The lane runs from the pit entry, where it leaves the track (track s "
        f"{entry['track_s_from_m']:.1f}-{entry['track_s_to_m']:.1f} m), across the lap's start, "
        "past the garages, to the pit exit, where it rejoins at the track's lane mouth (track s "
        f"{exit_['track_s_from_m']:.1f}-{exit_['track_s_to_m']:.1f} m). The exit is as Fuji's: "
        "from the pit wall's end the lane runs between two painted lines, on its left the line "
        "from the wall's end to the track's right edge (met at about track s 62-79), on its "
        "right the line right of the fast lane carried on, onto which the track's mouth closes "
        "its right edge; the mouth is a taper across the lane's whole width (lane s "
        f"{exit_['s_from_m']:.1f}-{exit_['s_to_m']:.1f} m, the lane's left edge on the track's "
        "right edge). The paved strip outside that right line, from about the wall's end to about "
        "track s 185, lies outside the lane's edge line and is in neither table. Unlike Fuji's, "
        "the entry is no taper: the lane runs beside the track parted only by a painted line "
        "that is the track's right edge (the track's table has no mouth there), the separator's "
        "dashed paint, from where the lane's outer edge leaves the track's to the pit-in line, "
        "where the kerb and then the hatched separator start between the two, its ends read by "
        "eye on the photo to about 3 m; along it (lane s "
        f"{entry['s_from_m']:.1f}-{entry['s_to_m']:.1f} m) the lane and the track share that "
        "line (the lane's left edge on the track's right edge). Joined stations: left_join, "
        "join_track_s_m. The lane's right edge starts and ends on the track's right edge.",
        "Edges found on the photo as the track's (the first surface beside the asphalt clearly "
        "brighter or more coloured than it, at the half-rise of that step), each section the "
        f"mean over +-{LANE_ALONG_M:.0f} m along the lane: the left edge is the inner side of the "
        "line beside the kerb and the hatched separator at the entry, of the line at the "
        f"base of the pit wall along the garages (left_wall, s {sp._stretch_text(wall)} m) and "
        "of the line from the wall's end at the exit; the right edge is the inner side of the "
        "lane's edge line, at the exit of the line right of the fast lane. Along the garages "
        f"(working_lane, s {sp._stretch_text(wl)} m) the lane is the fast lane and the working "
        f"lane: the right edge is the garages' front, {GARAGE_FRONT_NOTE}; lane_line_m is the "
        "first line right of the fast lane (a second line runs about 1.5 m beyond it). Where the "
        "working lane ends, beside the control tower, the right edge goes from the tower's "
        "front onto that first line, as the table's edges are smoothed (over about 5 m). Width "
        f"{np.nanmin(w):.1f}-{np.nanmax(w):.1f} m outside the joins."
        + (
            f" At pit s {roof_shadow[0]:.1f}-{roof_shadow[1]:.1f} m (#737), "
            "the right edge follows a sustained bright roof band and the straight eave "
            "through the shadow. Inferred stations are flagged right_bridged."
            if roof_shadow
            else ""
        ),
        "After the entry's join the left edge is the lane-side line of what parts the lane from "
        "the track: the lane's own line beside Mike Knight's inside kerb, which starts at the "
        "kerb's tip at the pit-in line and leaves it (the wedge between the two and the hatched "
        "area after it are a painted separator, neither track nor lane); no walk takes a left "
        "edge past a join's line (on the track), so none is carried past the join's end. "
        + (
            f"Where the lane is narrower than {sp.MOUTH_SECTION_M:.0f} m at its ends (s "
            f"{sp._stretch_text(narrow_ends)} m: at the entry it widens from a point beside the "
            "track, at the exit it closes to one across the mouth) the "
            f"plane across each station is fitted over {sp.MOUTH_SECTION_M:.0f} m of road plus "
            f"{sv.SLOPE_MARGIN_M:.0f} m each side, carried to the left over the track's asphalt "
            "along the joins, as at Fuji's mouths: z_section_m and cross_slope there are the "
            "track side's as much as the lane's."
            if narrow_ends
            else "The lane is nowhere narrower than " f"{sp.MOUTH_SECTION_M:.0f} m at its ends."
        ),
        f"format: {sv.TABLE_FORMAT}. An open line in the direction of travel (entry to exit), "
        f"{len(c['s_m'])} stations {pit.length_m / (len(c['s_m']) - 1):.9f} m apart on the "
        f"reference line, length {pit.length_m:.6f} m. Signs and precision as the track's table "
        "(kappa_1_per_m positive in a right turn, bank_rad positive where the left side is "
        "higher, offsets positive outward from the reference line); the road across a station "
        "is a plane: height z_m + d * tan(bank_rad), d positive left. Read it with "
        "lapsim/survey_path.py (SurveyTrack.load on this file is open). Across each join the "
        f"lane's plane meets the track's on the line they share to within {dz * 100:.1f} cm.",
        f"Lines across the lane, read on the photo's luminance: {lines}. None is named a "
        "speed-limit line: neither its position nor the operator's drawing (course.pdf, "
        "2025-01-28) says which is one. None is named the control line: the track's (s 0) "
        f"carried straight across would lie within {CONTROL_TOL_M:.0f} m of it; the lines past "
        f"the pit wall's end lie at track s {past} m. The drawing shows the pit signal at the "
        "control line; on the photo it stands on the pit wall's end at track s 3-5.",
        (
            "Nothing covers the lane (covered: none); "
            if not cov
            else f"Covered (under a roof or the footbridge: over {COVER_SHARE * 100:.0f} % of "
            "the section without a laser point in the iBox ground model, over "
            f"{COVER_MIN_M:.0f} m or more): s {sp._stretch_text(cov)} m; "
        )
        + "bridged edges: left s "
        f"{sp._stretch_text(pit.meta['bridges']['left'])} m, right s "
        f"{sp._stretch_text(pit.meta['bridges']['right'])} m.",
        "Built by `just tire-lapsim survey-okayama` (src/motorsports_data_notebook/tire_model/"
        "lapsim/survey_okayama_pit.py, the steps of survey_pit.py); the gate's report: "
        "workspace/lapsim/reports/SVO_survey_okayama.md.",
    ]


def write_pit_table(pit: sp.PitSurvey, path: Path | None = None) -> Path:
    """The pit lane's table at ``path`` (:func:`default_pit_table_path`)."""
    return sp.write_pit_table(
        pit,
        Path(path) if path is not None else default_pit_table_path(),
        header=pit_header(pit),
        columns=PIT_TABLE_COLUMNS,
        attribution=PIT_ATTRIBUTION,
    )


def check_pit(pit: sp.PitSurvey) -> tuple[list[Any], list[str]]:
    import pandas as pd

    from .gates import GateItem, md_table

    items, notes = sp.check_pit(
        pit,
        mouth_tol_m=MOUTH_TOL_M,
        speed_lines=False,
        way=PIT_OSM_WAY,
        way_version=PIT_OSM_WAY_VERSION,
    )
    ec = pit.meta["edge_clearance"]
    tr = ec["track"]
    kb = ec.get("kerb")
    ok_t = tr is not None and tr[0] >= -EDGE_TRACK_TOL_M
    ok_k = kb is not None and kb[0] >= -EDGE_TRACK_TOL_M
    items.append(
        GateItem(
            "pit lane: edges off the track",
            ok_t and ok_k,
            (
                f"smallest distance of an edge beyond the track's right edge {tr[0]:+.2f} m "
                f"({tr[2]} edge, lane s {tr[1]:.0f})"
                if tr is not None
                else "no edge outside the joins"
            )
            + "; "
            + (
                f"of the left edge beyond the kerb's outer side (track s "
                f"{KERB_CHECK_TRACK_S_M[0]:.0f}-{KERB_CHECK_TRACK_S_M[1]:.0f}) {kb[0]:+.2f} m "
                f"(lane s {kb[1]:.0f}; {ec['kerb_inside']} of {kb[2]} stations more than "
                f"{EDGE_TRACK_TOL_M:.2f} m inside)"
                if kb is not None
                else "no left edge beside the kerb"
            ),
            f"outside the joins no edge more than {EDGE_TRACK_TOL_M:.2f} m inside the track's "
            "right edge; beside the track's kerb the left edge not more than "
            f"{EDGE_TRACK_TOL_M:.2f} m inside its outer side",
            "Each edge point is placed on the track's reference line by its nearest point; "
            "negative: inside the track (or the kerb). The threshold was set by the lead before "
            "the run that first reported it.",
        )
    )
    sc = pit.meta["lines_score"]
    false_txt = (
        "; ".join(f"track s {ln['track_s_m']:.1f} (lane s {ln['s_m']:.1f})" for ln in sc["false"])
        or "none"
    )
    found = sum(1 for r in sc["rows"] if np.isfinite(r["off (m)"]))
    offs = [r["off (m)"] for r in sc["rows"] if np.isfinite(r["off (m)"])]
    items.append(
        GateItem(
            "pit lane: lines across against the by-eye list",
            sc["missed"] == 0 and not sc["false"],
            f"{found} of {len(LINES_BY_EYE)} found"
            + (f" (off by {max(offs):.1f} m at most)" if offs else "")
            + f", {sc['missed']} missed, {len(sc['false'])} false ({false_txt})",
            f"every line of the list found within {LINES_TOL_M:.0f} m (but on a join, where the "
            "reader does not look), none found that is not in it",
            "The list (LINES_BY_EYE in survey_okayama_pit.py) was read by eye on plain strips of "
            "the photo at full resolution before the reader was run.\n\n"
            + md_table(pd.DataFrame(sc["rows"]), floats="{:.1f}"),
        )
    )
    return items, notes


PIT_STRIP_SPAN_M = 60.0
PIT_STRIP_PER_FIGURE = 6
PIT_STRIP_HALF_M = 16.0
PIT_STRIP_UP = 3


def draw_pit_strips(
    pit: sp.PitSurvey,
    ortho: sv.Ortho,
    out_dir: Path,
    *,
    span_m: float = PIT_STRIP_SPAN_M,
    per_figure: int = PIT_STRIP_PER_FIGURE,
    half_m: float = PIT_STRIP_HALF_M,
    up: int = PIT_STRIP_UP,
) -> list[Path]:
    from PIL import Image, ImageDraw

    c = pit.columns
    s = c["s_m"]
    step = ortho.cell
    off = np.arange(half_m, -half_m - 1e-9, -step)
    head = np.asarray(c["heading_rad"], float)
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    def at(name: str, ss: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(ss, s, c[name]))

    def panel(a: float) -> Any:
        ss = np.arange(a, min(a + span_m, float(s[-1]) + 1e-9), step)
        x, y, th = at("x_m", ss), at("y_m", ss), np.interp(ss, s, head)
        pe = x[:, None] - np.sin(th)[:, None] * off[None, :]
        pn = y[:, None] + np.cos(th)[:, None] * off[None, :]
        rgb = np.nan_to_num(so.ortho_bilinear(ortho, pe, pn), nan=255.0).clip(0, 255)
        im = Image.fromarray(rgb.astype(np.uint8)).resize(
            (len(off) * up, len(ss) * up), Image.Resampling.NEAREST
        )
        dr = ImageDraw.Draw(im)
        k = np.clip(np.round(ss).astype(int), 0, len(s) - 1)

        def line(v: np.ndarray, colour: tuple[int, int, int], mask: np.ndarray) -> None:
            pts: list[tuple[float, float]] = []
            for i, val in enumerate(v):
                if np.isfinite(val) and mask[i]:
                    pts.append(((half_m - val) / step * up, i * up + up / 2))
                    continue
                if len(pts) > 1:
                    dr.line(pts, fill=colour, width=1)
                pts = []
            if len(pts) > 1:
                dr.line(pts, fill=colour, width=1)

        everywhere = np.ones(len(ss), bool)
        joined = c["left_join"][k].astype(bool)
        lb, rb = c["left_bridged"][k].astype(bool), c["right_bridged"][k].astype(bool)
        left, right = at("left_m", ss), -at("right_m", ss)
        line(left, (0, 229, 255), ~lb & ~joined)
        line(left, (255, 140, 0), joined)
        line(left, (255, 255, 0), lb & ~joined)
        line(right, (255, 61, 245), ~rb)
        line(right, (255, 255, 0), rb)
        line(-c["lane_line_m"][k], (60, 255, 60), everywhere)
        line(at("centre_m", ss), (255, 240, 150), everywhere)
        for i in np.flatnonzero(c["line_kind"] > 0):
            ls = float(c["line_s_m"][i])
            if ss[0] <= ls < ss[-1] + step:
                yy = (ls - ss[0]) / step * up
                xa = (half_m - float(c["left_m"][i])) / step * up
                xb = (half_m + float(c["right_m"][i])) / step * up
                dr.line([(xa, yy), (xb, yy)], fill=(255, 40, 40), width=1)
        for j in range(0, len(ss), int(round(10.0 / step))):
            dr.line([(0, j * up), (8, j * up)], fill=(255, 255, 255))
            dr.text((10, j * up - 5), f"{ss[j]:.0f}", fill=(255, 255, 255))
            dr.text((10, j * up + 5), f"{float(c['track_s_m'][k[j]]):.0f}", fill=(170, 170, 170))
        return im

    starts = np.arange(0.0, float(s[-1]), span_m)
    paths = []
    for f0 in range(0, len(starts), per_figure):
        ims = [panel(float(a)) for a in starts[f0 : f0 + per_figure]]
        width = sum(i.size[0] for i in ims) + 6 * (len(ims) - 1)
        canvas = Image.new("RGB", (width, max(i.size[1] for i in ims)), (0, 0, 0))
        xo = 0
        for i in ims:
            canvas.paste(i, (xo, 0))
            xo += i.size[0] + 6
        p = out_dir / f"okayama_pit_strips_{int(starts[f0]):04d}.png"
        canvas.save(p)
        paths.append(p)
    return paths
