"""Sportsland SUGO pit lane, including the four-wheel exit before turn 3."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_okayama as so
from . import survey_okayama_pit as sop
from . import survey_pit as sp
from . import survey_sugo as ss

# Photo controls, metres along and right of the main straight from the
# timing line. The lane turns back towards the west after the second bend.
ENTRY_LEFT = [
    (-212, 10.0),
    (-196, 11.8),
    (-180, 13.8),
    (-171, 15),
    (-165, 15.1),
    (-157, 12.6),
    (-150, 11),
    (-143, 10.9),
]
ENTRY_RIGHT = [
    (-356, 12.0),
    (-344, 14.9),
    (-339, 15.6),
    (-325, 15.8),
    (-305, 15.8),
    (-285, 16.3),
    (-266, 16.8),
    (-245, 16.7),
    (-225, 16.1),
    (-212, 16.7),
    (-195, 18),
    (-180, 18.9),
    (-169, 19.6),
    (-162, 19.8),
    (-154, 17.7),
    (-147, 15.3),
    (-141, 14.5),
    (-136, 17.2),
    (-131, 20.3),
]
EXIT_LEFT = [
    (183, 11.8),
    (191, 12.6),
    (206, 14.4),
    (225, 15.2),
    (238, 15.9),
    (250, 16.8),
    (258, 18.0),
    (263, 20.7),
    (267, 25.3),
    (269.7, 31.5),
    (271, 39),
    (273.7, 61),
    (275.6, 77),
    (275.7, 85),
    (274.1, 94),
    (271.1, 101.5),
    (266, 107.6),
    (261.6, 110.5),
    (254, 113.5),
    (245, 116.5),
    (237, 118.5),
    (229, 118.9),
    (203, 118.9),
    (179, 118.9),
    (160, 119.2),
    (153, 120.5),
]
EXIT_RIGHT = [
    (184, 22.6),
    (195, 22.2),
    (205, 21.4),
    (223, 21.5),
    (245, 21.4),
    (251, 21.6),
    (257.6, 24.4),
    (261.5, 28),
    (264.3, 34.3),
    (265.6, 41),
    (268.1, 62),
    (270, 78),
    (269.7, 86),
    (268, 94),
    (265.7, 98.5),
    (259.4, 104.4),
    (253, 108.8),
    (245, 112.2),
    (237, 114),
    (227, 114.9),
    (209, 114.4),
    (180, 113.4),
    (165, 113),
    (157, 114.3),
    # Take the fork left of the chevrons. The outer branch is for bikes.
    (151, 117.4),
    (143, 119.7),
    (136, 122.9),
    (127, 127.2),
    (118, 133),
]


def _joins(track: sp._Track) -> tuple[sp.Join, sp.Join]:
    # Project the tips of the tapers and the islands from the photo onto
    # the course, independent of changes to stationing elsewhere on the lap.
    points = ss.ORIGIN + ss.AXIS * np.array([-365.5 - 10j, -219.5 - 8j, 143 - 124.5j, 110.5 - 140j])
    s, _ = track.foot(points.real, points.imag)
    a, b, c, d = map(float, s)
    return sp.Join("entry", a, b), sp.Join("exit", c, d)


def _frontage(photo: sv.Ortho) -> tuple[np.ndarray, np.ndarray]:
    """Fit the lane side of the wall and the break in brightness at the garage roofs."""
    x = np.r_[np.arange(-121, -14), np.arange(28, 175)]
    d = np.arange(9, 24, 0.1)
    z = ss.ORIGIN + ss.AXIS * (x[:, None] - 1j * d)
    lum = so.colour_parts(so.ortho_bilinear(photo, z.real, z.imag))[0]
    gradient = -np.gradient(lum, axis=1)

    def edge(low: float, high: float) -> np.ndarray:
        scores = np.where((d >= low) & (d <= high), gradient, -np.inf)
        pos = d[scores.argmax(axis=1)]
        use = (abs(pos - np.median(pos)) < 0.8) & (scores.max(axis=1) > 1)
        if use.sum() < len(x) / 2:
            raise ValueError("Cannot resolve the SUGO pit wall or garage frontage")
        return np.polyfit(x[use], pos[use], 1)

    return edge(10, 12.5), edge(21.5, 23.5)


def _lane(photo: sv.Ortho, track: sp._Track, joins: tuple[sp.Join, sp.Join]) -> sp.LaneWalk:
    from scipy.interpolate import CubicSpline

    entry, exit_ = joins
    a, b = entry.track_s_from_m, entry.track_s_to_m
    c, d = exit_.track_s_from_m, exit_.track_s_to_m

    def edge(
        start: list[float], controls: list[tuple[float, float]], end: list[float]
    ) -> np.ndarray:
        points = (
            [complex(*track.right_edge_at(s)) for s in start]
            + [ss.ORIGIN + ss.AXIS * (x - 1j * y) for x, y in controls]
            + [complex(*track.right_edge_at(s)) for s in end]
        )
        s = np.r_[0.0, np.cumsum(np.abs(np.diff(points)))]
        return np.asarray(
            CubicSpline(s, points, bc_type="natural")(np.linspace(0, s[-1], int(s[-1] * 4)))
        )

    def straight(fit: np.ndarray) -> list[tuple[float, float]]:
        return [(x, float(np.polyval(fit, x))) for x in range(-126, 177, 5)]

    wall, roof = _frontage(photo)
    left = edge(
        [a - 20, *np.arange(a, b - 3, 8), b],
        ENTRY_LEFT + straight(wall) + EXIT_LEFT,
        [c, c + 9, c + 18, d, d + 20],
    )
    right = edge([a - 20, a], ENTRY_RIGHT + straight(roof) + EXIT_RIGHT, [d, d + 20])
    # The bend's two sides differ in length. Use the midpoint only for
    # section normals and intersect each normal with both edge splines.
    guide = (
        left + np.interp(np.linspace(0, len(right) - 1, len(left)), np.arange(len(right)), right)
    ) / 2
    e, n, _ = sp.resample_open(guide.real, guide.imag)
    te, tn = sp.tangents_open(e, n)

    def offsets(curve: np.ndarray) -> np.ndarray:
        t, _ = sp._cross(e, n, -tn, te, curve.real, curve.imag)
        return sp._fill(t)

    lo, ro = offsets(left), -offsets(right)
    walk = sv.Walk(e, n, te, tn, lo, ro, lo, ro, [], 0, (0.0, 0.0))
    z = (e + 1j * n - ss.ORIGIN) / ss.AXIS
    wall_left = (z.imag > -25) & (z.real >= -150) & (z.real <= 179)
    return sp.LaneWalk(
        walk,
        np.array([]),
        np.empty((len(e), 0)),
        np.full_like(e, np.nan),
        wall_left,
        np.zeros(len(e), bool),
    )


def _derive(t: dict[str, np.ndarray], photo: sv.Ortho, dem: sv.Surface) -> sp.PitSurvey:
    track = sp._Track(t)
    joins = _joins(track)
    pit = sp.derive_pit_table(
        dem,
        sop.Luminance(photo),
        _lane(photo, track, joins),
        t,
        joins,
        plane=ss.PLANE,
        covered_of=lambda x, y: np.zeros(len(x), bool),
        speed_lines=False,
        cross_ratio=np.inf,
        join_line_m=0.5,
        centre_on_join=True,
        join_pins=True,
    )
    c = pit.columns
    z = (c["x_m"] + 1j * c["y_m"] - ss.ORIGIN) / ss.AXIS
    x = np.where(z.imag > -25, z.real, np.inf)
    garages = ((x >= -126) & (x <= -13)) | ((x >= 24) & (x <= 178))
    c["working_lane"] = garages.astype(int)
    c["covered"] = ((x >= -281) & (x <= -273)).astype(int)
    c["left_bridged"] = ((c["left_join"] > 0) | ((x >= 183) & (x < 236))).astype(int)
    c["right_bridged"] = (
        (c["covered"] > 0)
        | ((x >= -151) & (x < -126))
        | ((x > 178) & (x < 205))
        | ((x > -13) & (x < 24))
    ).astype(int)
    c["left_edge_weak"] = (~garages).astype(int)
    c["right_edge_weak"] = (~garages).astype(int)

    def spans(column: str) -> list[tuple[float, float]]:
        s = c["s_m"]
        return [
            (round(float(s[a]), 1), round(float(s[b - 1]), 1))
            for a, b in sp.open_runs(c[column] > 0)
        ]

    pit.meta["covered"] = spans("covered")
    pit.meta["working_lane"] = spans("working_lane")
    pit.meta["bridges"] = {side: spans(side + "_bridged") for side in ("left", "right")}

    # On the long uphill taper the narrow DEM sections make noisy bank
    # estimates. Smooth the slope before enforcing the shared height.
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        t,
        z_mu=10,
        cs_mu=50,
    )
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    pit.meta["mouth_dz"] = err
    if not np.isfinite(c["cross_rms_m"]).all() or not np.isfinite(pit.meta["z_point"]).all():
        raise ValueError("Incomplete DEM1A coverage on the pit lane")
    if len(sp.open_runs(c["left_join"] > 0)) != 2 or pit.meta["mouth_dz"]["after_max_m"] > 0.01:
        raise ValueError("Pit lane must join the track at both ends within 1 cm vertically")
    return pit


def build_pit(
    table: Path,
    root: Path,
    *,
    fetch: bool = True,
) -> tuple[sp.PitSurvey, sv.Ortho]:
    """Build the pit after the course so the two tables share edges and heights."""
    t = sv.read_table(table)
    photo = ss.ortho_mosaic(root, t["x_m"], t["y_m"], fetch=fetch)
    return _derive(t, photo, ss.GsiSurface(root, fetch=fetch)), photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = dict(sop.PIT_TABLE_COLUMNS)
    columns.update(
        x_m=("reference line easting in JGD2011 plane rectangular X (EPSG:6678), m", 6),
        y_m=("reference line northing in EPSG:6678, m", 6),
        lane_line_m=("empty, lane divider not surveyed", 3),
        left_wall=("1 along the pit wall on the main straight", 0),
        working_lane=("1 alongside the two garage blocks, including the exposed working apron", 0),
        covered=("1 beneath the bridge over pit entry", 0),
        line_s_m=("empty, transverse lines not surveyed", 3),
        line_kind=("0 throughout, no line classifications", 0),
        left_edge_weak=("1 for photo controls, interpolations and inferred joins", 0),
        right_edge_weak=("1 for photo controls and interpolations", 0),
    )
    header = [
        "Sportsland SUGO International Racing Course, four-wheel pit lane from entry to exit.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in sugo.csv. The pit's left edge shares the course's right edge at both joins. "
        "One edge distance may be negative near a tip, where width tapers to zero.",
        "GSI seamless photo, July 2022, resampled at 0.5 m. Image gradients locate the wall and garage roofs. "
        "Splines connect photo controls along the uphill entry, across access roads and past turns 1 and 2. "
        "The car exit takes the left fork before turn 3. The motorcycle lane is excluded.",
        "GSI DEM1A (1 m grid). Smoothed cross-slope and height, constrained to meet the course at the joins. "
        "Bank is approximate, especially on the narrow tapers. Absolute errors unknown. No speed lines inferred.",
        "Rebuild after sugo.csv with python -m motorsports_data_notebook.tire_model.lapsim.survey_sugo_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=ss.ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/sugo")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/sugo_pit.csv")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    pit, _ = build_pit(repo / "data/lapsim/survey/sugo.csv", args.cache, fetch=not args.offline)
    print(write_pit_table(pit, args.out))
    print(pit.meta["joins"], pit.meta["mouth_dz"])


if __name__ == "__main__":
    main()
