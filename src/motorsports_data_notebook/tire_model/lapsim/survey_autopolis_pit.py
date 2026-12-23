"""Autopolis pit lane on the main course's GSI photography and 2016 LiDAR."""

from __future__ import annotations

import argparse
from dataclasses import dataclass, replace
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_autopolis as sa
from . import survey_okayama_pit as sop
from . import survey_pit as sp
from . import survey_sodegaura as sd
from .survey_autopolis_ground import GroundSurface

# Aerial-image controls in plane II metres, ordered by the approximate
# distance along the course from the finish. The outside follows the verge
# then garage frontage. The inside follows the island, wall and exit paint.
# The first and last controls are the tips where the lane and track meet.
OUTSIDE = [
    (-125, -2598.86, 4367.84),
    (-120, -2594.41, 4365.51),
    (-110, -2585.60, 4360.67),
    (-100, -2576.80, 4355.82),
    (-90, -2567.86, 4351.22),
    (-80, -2558.98, 4346.56),
    (-70, -2550.03, 4341.99),
    (-60, -2541.25, 4337.18),
    (-50, -2532.62, 4332.14),
    (-45, -2528.17, 4329.83),
    (-40, -2523.09, 4328.43),
    (-35, -2515.74, 4330.42),
    (-32, -2511.83, 4330.84),
    (-28, -2507.67, 4329.77),
    (-24, -2504.24, 4327.61),
    (-20, -2501.14, 4324.94),
    (-15, -2497.77, 4320.87),
    (-10, -2494.18, 4317.13),
    (-5, -2490.67, 4313.29),
    (0, -2487.05, 4309.62),
    (12, -2477.07, 4302.74),
    (19, -2471.46, 4298.49),
    (50, -2446.30, 4280.60),
    (100, -2405.02, 4252.93),
    (150, -2363.31, 4225.43),
    (200, -2321.66, 4197.80),
    (250, -2279.88, 4170.44),
    (264, -2268.24, 4162.69),
    (270, -2262.78, 4160.08),
    (278, -2255.00, 4157.38),
    (282, -2251.44, 4155.53),
    (290, -2245.29, 4150.33),
    (300, -2237.41, 4144.11),
    (320, -2221.86, 4131.34),
    (340, -2205.98, 4119.08),
    (360, -2190.05, 4106.89),
    (380, -2174.12, 4094.70),
    (400, -2158.89, 4082.31),
    (420, -2143.16, 4070.33),
    (435, -2130.34, 4060.01),
    (450, -2118.73, 4050.48),
    (460, -2110.72, 4044.92),
]
INSIDE = [
    (-65, -2548.66, 4334.99),
    (-60, -2544.10, 4332.83),
    (-50, -2535.41, 4327.87),
    (-45, -2530.41, 4326.40),
    (-40, -2525.77, 4324.33),
    (-35, -2520.19, 4323.66),
    (-31, -2514.89, 4324.36),
    (-27, -2510.70, 4323.38),
    (-24, -2507.95, 4322.03),
    (-20, -2504.75, 4319.54),
    (-15, -2501.50, 4315.31),
    (-10, -2498.22, 4311.17),
    (-5, -2494.94, 4307.01),
    (0, -2491.68, 4302.85),
    (10, -2483.73, 4296.65),
    (20, -2475.60, 4290.77),
    (50, -2451.16, 4273.51),
    (100, -2409.89, 4245.60),
    (150, -2368.22, 4218.00),
    (200, -2326.51, 4190.45),
    (250, -2284.76, 4162.99),
    (264, -2272.95, 4155.49),
    (270, -2267.71, 4152.55),
    (278, -2260.47, 4149.01),
    (285, -2255.05, 4144.51),
    (300, -2242.77, 4135.90),
    (320, -2226.61, 4124.06),
    (340, -2210.19, 4112.63),
    (360, -2193.79, 4101.15),
    (380, -2177.34, 4089.76),
]
# Points beside the entry and exit tapers fix the join stations on the
# completed survey, independently of its fitted lap length.
JOIN_POINTS = [
    (-130, -2607.82, 4363.31),
    (-70, -2557.72, 4330.29),
    (398, -2167.47, 4071.95),
    (465, -2112.01, 4034.56),
]


@dataclass
class ReflectedSurface:
    """Sample the physical (unreflected) height or photo for the pit fit."""

    source: sv.Surface

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        return self.source.sample(east, -north)


def reflect_columns(columns: dict[str, np.ndarray]) -> dict[str, np.ndarray]:
    """Reflect northing, swapping edges and signs of lateral quantities.

    The existing pit fitter expects the lane on the right of the course.
    Reflect both geometries for fitting so its shared left edge becomes
    Autopolis's shared right edge. Arc length, height and grade keep their signs.
    """
    signed = {
        "y_m",
        "left_y_m",
        "right_y_m",
        "heading_rad",
        "kappa_1_per_m",
        "centre_m",
        "cross_slope",
        "bank_rad",
        "twist_rad_per_m",
        "lane_line_m",
    }
    out = {}
    for name, values in columns.items():
        target = name
        if name.startswith("left_"):
            target = "right_" + name[5:]
        elif name.startswith("right_"):
            target = "left_" + name[6:]
        out[target] = -values if name in signed else values.copy()
    return out


def lane_walk(track: sp._Track) -> tuple[sp.LaneWalk, tuple[sp.Join, sp.Join]]:
    """The two edge curves in the reflected plane; both tips are pinned
    to the completed track's edge. The guide is their approximate midpoint.
    """
    from scipy.interpolate import PchipInterpolator

    params, pe, pn = np.asarray(JOIN_POINTS).T
    stations, _ = track.foot(pe, -pn)
    entry, exit_ = sp.Join("entry", *stations[:2]), sp.Join("exit", *stations[2:])

    def shared(a: int, b: int) -> list[tuple[float, float, float]]:
        ps = np.arange(params[a], params[b] + 1, 1.0)
        ss = stations[a] + (ps - params[a]) / (params[b] - params[a]) * (
            (stations[b] - stations[a]) % track.length
        )
        return [(float(p), *track.right_edge_at(float(s))) for p, s in zip(ps, ss)]

    first = shared(0, 1)
    last = shared(2, 3)
    inside = first + [(s, e, -n) for s, e, n in INSIDE] + last
    outside = [first[0]] + [(s, e, -n) for s, e, n in OUTSIDE] + [last[-1]]
    p = np.arange(params[0], params[-1] + 0.01, 0.25)

    def curve(controls: list[tuple[float, float, float]]) -> np.ndarray:
        s, e, n = np.asarray(controls).T
        return np.asarray(PchipInterpolator(s, e)(p) + 1j * PchipInterpolator(s, n)(p))

    left, right = curve(inside), curve(outside)
    mid = (left + right) * 0.5
    e, n, _ = sp.resample_open(mid.real, mid.imag)
    te, tn = sp.tangents_open(e, n)
    lo, _ = sp._cross(e, n, -tn, te, left.real, left.imag)
    ro, _ = sp._cross(e, n, -tn, te, right.real, right.imag)
    lo, ro = sp._fill(lo), -sp._fill(ro)
    lo[[0, -1]] = 0.0
    ro[[0, -1]] = 0.0
    walk = sv.Walk(e, n, te, tn, lo, ro, lo, ro, [], 0, (0.0, 0.0))
    ts, _ = track.foot(e, n)
    wall = (ts >= 4) & (ts <= 268)
    lane = sp.LaneWalk(
        walk,
        np.array([]),
        np.empty((len(e), 0)),
        np.full_like(e, np.nan),
        wall,
        np.zeros(len(e), bool),
    )
    return lane, (entry, exit_)


def build_pit(table: Path, root: Path, *, fetch: bool = True) -> tuple[sp.PitSurvey, sv.Ortho]:
    """Fit the open pit lane and tie its right edge to the track at both tapers."""
    t = sv.read_table(table)
    photo = sd.ortho_mosaic(root, t["x_m"], t["y_m"], plane=sa.PLANE, fetch=fetch)
    ground = GroundSurface(root, fetch=fetch)
    reflected = reflect_columns(t)
    lane, joins = lane_walk(sp._Track(reflected))
    pit = sp.derive_pit_table(
        ReflectedSurface(ground),
        ReflectedSurface(sop.Luminance(photo)),
        lane,
        reflected,
        joins,
        plane=sa.PLANE,
        covered_of=lambda x, y: np.zeros(len(x), bool),
        speed_lines=False,
        cross_ratio=np.inf,
        join_line_m=1.0,
        centre_on_join=True,
        join_pins=True,
    )
    c = pit.columns
    # The clothoid fit may shift the tip's foot a few millimetres along the
    # shared edge. Locate the fitted tip itself before tying its height.
    ex, ey = reflected["right_x_m"], reflected["right_y_m"]
    arc = np.r_[0.0, np.cumsum(np.hypot(np.diff(np.r_[ex, ex[:1]]), np.diff(np.r_[ey, ey[:1]])))]
    ep, _ = sv.project_closed(ex, ey, c["left_x_m"][[0, -1]], c["left_y_m"][[0, -1]])
    c["join_track_s_m"][[0, -1]] = np.interp(
        ep, arc, np.r_[reflected["s_m"], sp._Track(reflected).length]
    )
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        reflected,
        z_mu=12,
        cs_mu=2,
    )
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    pit.columns = c = reflect_columns(c)
    c["lat"], c["lon"] = sv.jpc_to_latlon(c["x_m"], c["y_m"], sa.PLANE)
    ts = c["track_s_m"]
    c["working_lane"] = ((ts >= 19) & (ts <= 264)).astype(int)
    # The controls on the narrow dogleg, tips and shadowed frontage are
    # interpolations of the visible boundaries, with no independent edge check.
    c["left_edge_weak"] = np.ones(len(ts), int)
    c["right_edge_weak"] = np.ones(len(ts), int)
    shadow = (ts > 264) & (ts < 282)
    c["left_bridged"] = (
        shadow | ((ts >= 12) & (ts <= 19)) | (c["s_m"] < 5) | (c["s_m"] > pit.length_m - 5)
    ).astype(int)
    c["right_bridged"] = (shadow | c["right_join"].astype(bool)).astype(int)
    pit.meta["mouth_dz"] = err
    pit.meta.pop("left_wall")

    def spans(name: str) -> list[tuple[float, float]]:
        return [(float(c["s_m"][a]), float(c["s_m"][b - 1])) for a, b in sp.open_runs(c[name] > 0)]

    pit.meta["right_wall"] = spans("right_wall")
    pit.meta["working_lane"] = spans("working_lane")
    pit.meta["bridges"] = {side: spans(f"{side}_bridged") for side in ("left", "right")}
    joined = sp.open_runs(c["right_join"] > 0)
    if len(joined) != 2 or err["after_max_m"] > 0.01:
        raise ValueError(f"Pit lane must join the road twice within 1 cm vertically: {err}")
    for join, (a, b) in zip(pit.meta["joins"], joined, strict=True):
        join.update(
            s_from_m=float(c["s_m"][a]),
            s_to_m=float(c["s_m"][b - 1]),
            track_s_from_m=float(c["join_track_s_m"][a]),
            track_s_to_m=float(c["join_track_s_m"][b - 1]),
        )
    if not np.all(np.isfinite(c["z_m"])) or np.any(c["width_m"][1:-1] <= 0):
        raise ValueError("Pit lane has invalid height or width")
    # Keep the returned walk in the same plane as the table and photo.
    walk = lane.walk
    pit.lane = replace(
        lane,
        walk=replace(
            walk,
            north=-walk.north,
            tn=-walk.tn,
            left=walk.right,
            right=walk.left,
            left_raw=walk.right_raw,
            right_raw=walk.left_raw,
        ),
        wall_left=np.zeros_like(lane.wall_left),
    )
    return pit, photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = dict(sop.PIT_TABLE_COLUMNS)
    columns.pop("left_join")
    columns.pop("left_wall")
    columns.update(
        x_m=("reference line easting in JGD2011 plane rectangular II (EPSG:6670), m", 6),
        y_m=("reference line northing in EPSG:6670, m", 6),
        left_x_m=("left edge, the garage side, easting, m", 3),
        right_x_m=("right edge, the track side, easting, m", 3),
        left_m=(
            "distance outwards from the reference line to the left edge, m (may be negative at a tip)",
            3,
        ),
        right_m=(
            "distance outwards from the reference line to the right edge, m (may be negative at a tip)",
            3,
        ),
        z_m=("fitted road height, in the Forestry Agency ground points' vertical datum, m", 5),
        z_section_m=("plane intercept fitted to the 0.5 m LiDAR ground grid, m", 5),
        cross_slope=(
            "measured cross-slope of the LiDAR ground grid, positive where left higher",
            5,
        ),
        cross_rms_m=("rms of the ground grid about the cross-section plane, m", 4),
        join_track_s_m=("track station on the shared (pit right, track left) edge, m", 3),
        right_join=("1 where the pit lane's right edge shares the track's left edge", 0),
        right_wall=("1 where the pit wall borders the right edge", 0),
        working_lane=("1 along the garage block including the exposed working lane", 0),
        lane_line_m=("empty, lane divider unresolved", 3),
        covered=("0 throughout, no covered lane section identified", 0),
        line_s_m=("empty, no transverse markings classified", 3),
        line_kind=("0 throughout, no speed or control lines identified", 0),
        left_edge_weak=("1 for image control points or fitted edges", 0),
        right_edge_weak=("1 for image control points or fitted edges", 0),
    )
    header = [
        "Autopolis International Racing Course, main pit lane. See autopolis.csv for the main course.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in autopolis.csv. The lane narrows to a point at both tips. "
        "At each join its right edge shares the course's left edge. No current racing-limit or speed-line inference.",
        f"GSI seamless photo, {sa.PHOTO_DATE}, zoom 18, resampled at 0.5 m. Edges fitted to "
        "photo controls, excluding the chevron islands, paddock accesses and garage roof. "
        "Wall and garage frontage inferred from shadows where obscured.",
        "Heights from the Forestry Agency's 2016 LiDAR ground points gridded at 0.5 m. "
        "Bank and grade fitted to cross sections and constrained at joins. Absolute accuracy unknown.",
        "Rebuild after autopolis.csv with python -m motorsports_data_notebook.tire_model.lapsim.survey_autopolis_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=sa.ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/autopolis")
    parser.add_argument("--table", type=Path, default=repo / "data/lapsim/survey/autopolis.csv")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/autopolis_pit.csv")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    pit, _ = build_pit(args.table, args.cache, fetch=not args.offline)
    print(write_pit_table(pit, args.out))
    print(pit.meta["joins"], pit.meta["mouth_dz"])


if __name__ == "__main__":
    main()
