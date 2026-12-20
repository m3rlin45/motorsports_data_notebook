"""Tsukuba Course 2000 pit lane on the main survey's GSI photo and DEM5A tiles."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_okayama as so
from . import survey_okayama_pit as sop
from . import survey_pit as sp
from . import survey_tsukuba as ss

# Photo controls through the final turn. Read both sides of the narrow
# tarmac between the grass median and the water in a strip rectified on
# the main survey (station, metres right of the track reference).
BEND_LEFT = [
    (1773, 6.4),
    (1783, 7.1),
    (1800, 7.2),
    (1822, 7),
    (1841, 7.3),
    (1860, 8),
    (1878, 8.7),
    (1900, 8.7),
    (1925, 8.7),
    (1945, 8.6),
    (1962, 8.2),
]
BEND_RIGHT = [
    (1701, 6.5),
    (1714, 8.2),
    (1736, 8.3),
    (1760, 8.5),
    (1774, 9.25),
    (1790, 9.8),
    (1803, 9.7),
    (1821, 9.4),
    (1840, 9.9),
    (1860, 10.7),
    (1878, 11.4),
    (1900, 11.3),
    (1925, 11.6),
    (1937, 11.7),
    (1952, 12.8),
    (1966, 12.35),
]


def _garage_edges(photo: sv.Ortho) -> tuple[np.ndarray, np.ndarray]:
    """Find the rise from wall to lane and the rise into bright garage frontage."""
    x = np.arange(-49, 119)
    d = np.arange(8.0, 14.0, 0.1)
    z = ss.ORIGIN + ss.AXIS * (x[:, None] - 1j * d)
    luminance = so.colour_parts(so.ortho_bilinear(photo, z.real, z.imag))[0]
    gradient = np.gradient(luminance, axis=1)

    def detect(low: float, high: float, start: int) -> np.ndarray:
        scores = np.where((d > low) & (d < high), gradient, -np.inf)
        positions = d[np.argmax(scores, axis=1)]
        use = ((x < -6) | (x > 32)) & (x >= start)
        use &= abs(positions - np.median(positions[use])) < 0.5
        if np.count_nonzero(use) < 60 or np.median(scores[use].max(axis=1)) <= 0:
            raise ValueError("Unresolved pit frontage in GSI photo")
        return np.polyfit(x[use], positions[use], 1)

    return detect(8.6, 10, -50), detect(12, 13.8, 32)


def _lane(photo: sv.Ortho, track: sp._Track) -> sp.LaneWalk:
    from scipy.interpolate import CubicSpline

    def point(s: float) -> complex:
        return complex(*track.right_edge_at(s))

    def bend(controls: list[tuple[int, float]]) -> list[complex]:
        c = track.c
        return [
            complex(c["x_m"][i], c["y_m"][i]) - 1j * np.exp(1j * c["heading_rad"][i]) * d
            for i, d in controls
        ]

    def straight(controls: list[tuple[float, float]]) -> list[complex]:
        return [ss.ORIGIN + ss.AXIS * (x - 1j * y) for x, y in controls]

    def curve(knots: list[complex]) -> np.ndarray:
        s = np.r_[0.0, np.cumsum(np.abs(np.diff(knots)))]
        return np.asarray(CubicSpline(s, knots, bc_type="natural")(np.arange(0, s[-1], 0.25)))

    wall, front = _garage_edges(photo)
    # In the straight's frame (along, right), metres. Continue the lane
    # past the service access behind the bend and the tower at the gate.
    left = curve(
        [point(s) for s in (1670, 1690, 1710, 1730, 1750, 1761, 1764)]
        + bend(BEND_LEFT)
        + straight(
            [
                (-131, 27.6),
                (-121, 20.9),
                (-110, 15.9),
                (-99, 12.9),
                (-89, 10.9),
                (-80, 10.1),
                *((x, float(np.polyval(wall, x))) for x in (-65, -45, 0, 50, 100, 122)),
                (133, 9.45),
                (141, 8.65),
            ]
        )
        + [point(s) for s in (145, 155, 165, 176, 195)]
    )
    right = curve(
        [point(1670), point(1690)]
        + bend(BEND_RIGHT)
        + straight(
            [
                (-130, 32.7),
                (-120, 25.5),
                (-110, 21.1),
                (-100, 18.5),
                (-85, 17.1),
                (-72, 16),
                (-60, 14),
                (-48, 12.7),
                (-25, 12.7),
                (-5, 12.8),
                (20, 13.1),
                *((x, float(np.polyval(front, x))) for x in (38, 64, 95, 116)),
                (130, 13.3),
                (142, 13.6),
                (150, 12.8),
                (160, 10.9),
                (170, 8.8),
            ]
        )
        + [point(176), point(195)]
    )
    # Use the middle only to choose section normals. Recover both
    # distances from actual intersections with the two edge splines.
    guide = (
        left + np.interp(np.linspace(0, len(right) - 1, len(left)), np.arange(len(right)), right)
    ) / 2
    e, n, _ = sp.resample_open(guide.real, guide.imag)
    te, tn = sp.tangents_open(e, n)

    def offsets(edge: np.ndarray, sign: int) -> np.ndarray:
        t, _ = sp._cross(e, n, -tn, te, edge.real, edge.imag)
        return sign * sp._fill(t)

    lo, ro = offsets(left, 1), offsets(right, -1)
    walk = sv.Walk(e, n, te, tn, lo, ro, lo, ro, [], 0, (0.0, 0.0))
    local = (e + 1j * n - ss.ORIGIN) / ss.AXIS
    wall_left = (local.imag > -19) & (local.real >= -85) & (local.real <= 143)
    return sp.LaneWalk(
        walk,
        np.array([]),
        np.empty((len(e), 0)),
        np.full_like(e, np.nan),
        wall_left,
        np.zeros(len(e), bool),
    )


def build_pit(
    table: Path,
    root: Path,
    *,
    fetch: bool = True,
) -> tuple[sp.PitSurvey, sv.Ortho]:
    """Read the completed track table and build an open lane with two shared edges."""
    t = sv.read_table(table)
    track = sp._Track(t)
    photo = ss.ortho_mosaic(root, t["x_m"], t["y_m"], fetch=fetch)
    dem = ss.GsiSurface(root, fetch=fetch)
    joins = (sp.Join("entry", 1690, 1761), sp.Join("exit", 145, 176))
    lane = _lane(photo, track)
    pit = sp.derive_pit_table(
        dem,
        sop.Luminance(photo),
        lane,
        t,
        joins,
        plane=ss.PLANE,
        covered_of=lambda x, y: np.zeros(len(x), bool),
        speed_lines=False,
        cross_ratio=np.inf,
        join_line_m=0.5,
        centre_on_join=True,
        join_pins=True,
        bridges_by_walk_s=True,
        join_bridged=True,
    )
    c = pit.columns
    local = (c["x_m"] + 1j * c["y_m"] - ss.ORIGIN) / ss.AXIS
    x = np.where(local.imag > -19, local.real, -np.inf)
    c["working_lane"] = ((x >= -56) & (x <= 123)).astype(int)
    c["covered"] = ((x >= 0) & (x <= 8)).astype(int)
    c["right_bridged"] = (
        ((x >= -5) & (x <= 33))
        | ((x >= 122) & (x <= 144))
        | ((c["track_s_m"] >= 1940) & (c["track_s_m"] <= 1955))
    ).astype(int)
    c["left_bridged"] |= ((x >= -5) & (x <= 33)).astype(int)
    c["left_edge_weak"] = ((x < -50) | (x > 120) | (c["left_bridged"] > 0)).astype(int)
    c["right_edge_weak"] = ((x <= 33) | (x > 119)).astype(int)
    # The narrow sections are smaller than one terrain cell. Smooth
    # correlated transverse slopes before tying the surfaces together.
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        t,
        z_mu=30.0,
        cs_mu=2.0,
    )
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    if not np.isfinite(prof.z).all() or not np.isfinite(c["z_section_m"]).all():
        raise ValueError("Incomplete DEM5A coverage on the pit lane")
    if len(sp.open_runs(c["left_join"] > 0)) != 2 or err["after_max_m"] > 0.01:
        raise ValueError("Pit lane must join the track at both ends within 1 cm vertically")
    pit.meta["mouth_dz"] = err
    return pit, photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = dict(sop.PIT_TABLE_COLUMNS)
    columns.update(
        x_m=("reference line easting in JGD2011 plane rectangular IX (EPSG:6677), m", 6),
        y_m=("reference line northing in EPSG:6677, m", 6),
        lane_line_m=("empty, lane divider not surveyed", 3),
        covered=("1 at the timing gantry", 0),
        z_section_m=("DEM5A cross-section height at the reference, m", 4),
        cross_rms_m=("rms deviation from fitted section on DEM5A, m", 4),
        left_wall=("1 alongside the pit wall", 0),
        working_lane=("1 alongside the garage block, extent of working apron unresolved", 0),
        line_s_m=("empty, no lines across the pit lane surveyed", 3),
        line_kind=("0 throughout, no line classifications", 0),
        left_edge_weak=("1 for photo controls, interpolations and inferred joins", 0),
        right_edge_weak=("1 for photo controls, interpolations and inferred joins", 0),
    )
    header = [
        "Tsukuba Course 2000, pit lane from entry to exit. See tsukuba_2000.csv for the main course.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in tsukuba_2000.csv. The lane narrows to a point at both tips, "
        "where one edge distance may be negative. At each join the lane's left edge shares "
        "the course's right edge.",
        "GSI seamless photo, May 2021, resampled at 0.5 m. Brightness gradients locate "
        "the pit wall and the near edge of the bright garage frontage. Elsewhere splines "
        "connect photo controls around the final turn, across access roads and past the gantry. "
        "The exit continues the wall tangent toward the verge, ignoring internal paint.",
        "GSI DEM5A (5 m grid). Heights constrained at both joins. The lane is narrower than "
        "one cell in places. Treat transverse slopes as approximate terrain trends. Precision "
        "supports interpolation. Absolute errors are unknown. No speed limits inferred.",
        "Rebuild after tsukuba_2000.csv with python -m motorsports_data_notebook.tire_model.lapsim.survey_tsukuba_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=ss.ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/tsukuba")
    parser.add_argument(
        "--out", type=Path, default=repo / "data/lapsim/survey/tsukuba_2000_pit.csv"
    )
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    pit, _ = build_pit(
        repo / "data/lapsim/survey/tsukuba_2000.csv", args.cache, fetch=not args.offline
    )
    print(write_pit_table(pit, args.out))
    print(pit.meta["joins"], pit.meta["mouth_dz"])


if __name__ == "__main__":
    main()
