"""Motegi's main pit lane on the road course's ortho and DEM5A grid."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_motegi as sm
from . import survey_okayama as so
from . import survey_okayama_pit as sop
from . import survey_pit as sp

# Photo readings in metres forward and RIGHT of main station zero.
# Follow the narrow dogleg alongside the gravel bed to the pit wall,
# crossing the wide link road. The exit follows the hatched island and
# tapers to the track edge before the first corner.
ENTRY_LEFT: list[tuple[float, float]] = [
    (-368, 76.7),
    (-359, 71.5),
    (-350, 64),
    (-342, 56.7),
    (-337, 52.5),
    (-333, 50.6),
    (-330, 50.4),
    (-326, 51.7),
    (-321, 54.2),
    (-316, 55.3),
    (-311, 54.7),
    (-307, 52.1),
    (-303, 47.5),
    (-298, 39.6),
    (-293, 31.5),
    (-288, 23.6),
    (-284, 18.1),
    (-280, 14.5),
    (-275, 12.8),
    (-265, 12.55),
]
ENTRY_RIGHT: list[tuple[float, float]] = [
    (-394, 106.5),
    (-385, 99),
    (-375, 90.7),
    (-365, 82.5),
    (-356, 75.4),
    (-347, 67.6),
    (-340, 61.3),
    (-336, 57.9),
    (-333, 56.2),
    (-330, 56.1),
    (-326, 57.5),
    (-321, 59.6),
    (-316, 60.7),
    (-311, 60.4),
    (-306, 58.4),
    (-301, 54),
    (-296, 47),
    (-289, 36),
    (-284, 30),
    (-280, 27),
    (-274, 25.6),
    (-267, 25.6),
    (-259, 27),
    (-254, 28.7),
]
EXIT_LEFT: list[tuple[float, float]] = [
    (5, 12.7),
    (16, 12.6),
    (24, 12.2),
    (35, 11.2),
    (50, 10),
    (65, 8.6),
    (76, 7.4),
]
EXIT_RIGHT: list[tuple[float, float]] = [
    (6, 26.3),
    (20, 26.4),
    (30, 26),
    (40, 23.3),
    (50, 20.5),
    (60, 18),
    (72, 15.7),
    (85, 14.1),
    (100, 12.8),
    (120, 10.9),
    (140, 8.7),
]


def _garage_edges(
    photo: sv.Ortho, origin: complex, direction: complex
) -> tuple[np.ndarray, np.ndarray]:
    """Locate the wall's inside face and the far side of the light working apron."""
    along = np.arange(-246, -13)
    across = np.arange(10.5, 31, 0.1)
    points = origin + direction * (along[:, None] - 1j * across)
    lum = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    gradient = np.gradient(lum, axis=1)

    def edge(start: float, end: float) -> np.ndarray:
        # The two light bands end at the dark asphalt and the roof respectively.
        scores = np.where((across >= start) & (across <= end), -gradient, -np.inf)
        positions = across[np.argmax(scores, axis=1)]
        use = (np.abs(positions - np.median(positions)) < 0.65) & (scores.max(axis=1) > 1)
        if use.sum() < len(along) / 2:
            raise ValueError("Cannot resolve the Motegi pit frontage")
        return np.polyfit(along[use], positions[use], 1)

    return edge(11.9, 13.8), edge(26, 30)


def _lane(
    photo: sv.Ortho,
    track: sp._Track,
    origin: complex,
    direction: complex,
) -> sp.LaneWalk:
    from scipy.interpolate import CubicSpline
    from scipy.ndimage import gaussian_filter1d

    def point(s: float) -> tuple[float, float]:
        local = (complex(*track.right_edge_at(s)) - origin) / direction
        return local.real, -local.imag

    def curve(knots: list[tuple[float, float]]) -> np.ndarray:
        z = np.array([x - 1j * y for x, y in knots])
        s = np.r_[0.0, np.cumsum(np.abs(np.diff(z)))]
        spline = CubicSpline(s, z, bc_type="natural")
        return np.asarray(origin + direction * spline(np.arange(0, s[-1], 0.25)))

    def straight(fit: np.ndarray) -> list[tuple[float, float]]:
        return [
            (x, float(np.polyval(fit, x)))
            for x in (-250, -245, -235, -210, -160, -100, -50, -30, -20, -14)
        ]

    wall, front = _garage_edges(photo, origin, direction)
    left = curve(
        [point(s) for s in (4280, 4305, 4325, 4342)]
        + ENTRY_LEFT
        + straight(wall)
        + EXIT_LEFT
        + [point(s) for s in (84, 105, 130, 160, 178)]
    )
    right = curve(
        [point(4280), point(4305)]
        + ENTRY_RIGHT
        + straight(front)
        + EXIT_RIGHT
        + [point(160), point(178)]
    )
    # Midpoints give section directions only. Include spare stations
    # past both tips for the open-line tangent calculation.
    guide = curve(
        [
            point(4280),
            point(4305),
            (-390, 101),
            (-379, 90),
            (-367, 80),
            (-355, 70.8),
            (-346, 63),
            (-340, 58),
            (-335, 54.4),
            (-331, 54),
            (-325, 56.4),
            (-320, 58),
            (-314, 57.6),
            (-308, 55),
            (-303, 51.6),
            (-296, 42),
            (-289, 30.6),
            (-283, 22),
            (-276, 20),
            (-261, 19.5),
            (-243, 20.5),
            (-210, 20.5),
            (-160, 20.5),
            (-100, 20.5),
            (-40, 20.5),
            (0, 20),
            (20, 19),
            (40, 17),
            (60, 14),
            (90, 10),
            (120, 9),
            (145, 7.5),
            point(160),
            point(178),
        ]
    )
    e, n, _ = sp.resample_open(guide.real, guide.imag)
    te, tn = sp.tangents_open(e, n)
    local = (e + 1j * n - origin) / direction

    def offsets(edge: np.ndarray, sign: int) -> np.ndarray:
        t, _ = sp._cross(e, n, -tn, te, edge.real, edge.imag)
        return sign * sp._fill(t)

    lo, ro = offsets(left, 1), offsets(right, -1)
    # Soften the right edge as the narrow entry opens onto the much
    # wider working lane. Keep the tips on their original tapers.
    flare = (local.real > -298) & (local.real < -248)
    ro[flare] = gaussian_filter1d(ro, 2)[flare]
    walk = sv.Walk(e, n, te, tn, lo, ro, lo, ro, [], 0, (0.0, 0.0))
    wall_left = (local.real >= -275) & (local.real <= 16)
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
    origin = complex(t["x_m"][0], t["y_m"][0])
    direction = complex(np.exp(1j * t["heading_rad"][0]))
    photo = sm.ortho_mosaic(root, t["x_m"], t["y_m"], fetch=fetch)
    dem = sm.GsiSurface(root, fetch=fetch)
    joins = (sp.Join("entry", 4305, 4342), sp.Join("exit", 84, 160))
    lane = _lane(photo, track, origin, direction)
    pit = sp.derive_pit_table(
        dem,
        sop.Luminance(photo),
        lane,
        t,
        joins,
        plane=sm.PLANE,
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
    along = ((c["x_m"] + 1j * c["y_m"] - origin) / direction).real
    c["working_lane"] = ((along >= -250) & (along <= -6)).astype(int)
    c["left_edge_weak"] = ((along < -250) | (along > -14)).astype(int)
    c["right_edge_weak"] = c["left_edge_weak"].copy()
    c["right_bridged"] = ((along < -351) | ((along > -283) & (along < -250)) | (along > 20)).astype(
        int
    )
    c["left_bridged"] = ((along < -351) | ((along > -283) & (along < -250)) | (along > 16)).astype(
        int
    )
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        t,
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
        z_section_m=("intercept of a plane fitted to each GSI DEM5A cross-section, m", 5),
        cross_rms_m=("rms residual of DEM5A samples about that plane, m", 4),
        lane_line_m=("empty, lane divider not surveyed", 3),
        covered=("0 throughout, no covered sections identified", 0),
        left_wall=("1 alongside the pit wall", 0),
        working_lane=("1 alongside the garage block, including the exposed working lane", 0),
        line_s_m=("empty, no lines across the pit lane surveyed", 3),
        line_kind=("0 throughout, no line classifications", 0),
        left_edge_weak=("1 for photo controls, interpolations and inferred joins", 0),
        right_edge_weak=("1 for photo controls, interpolations and inferred joins", 0),
    )
    header = [
        "Mobility Resort Motegi, main pit lane from entry to exit. See motegi_full.csv for the road course.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in motegi_full.csv. The lane narrows to a point at both tips, "
        "where one edge distance may be negative. At each join the lane's left edge shares "
        "the course's right edge.",
        "GSI seamless photo at zoom 18, May to July 2022, resampled at 0.5 m. Wall and garage "
        "frontage fitted to image gradients, elsewhere splines through aerial photo controls. "
        "Includes the light working apron. The exit taper and the entry across the service roads "
        "are inferred from adjacent markings and verges.",
        "GSI DEM5A (5 m grid). Heights constrained at both joins. Bank is approximate on this "
        "coarse grid, especially at the narrow entry. Absolute errors unknown. No speed limits inferred.",
        "Rebuild after motegi_full.csv with python -m motorsports_data_notebook.tire_model.lapsim.survey_motegi_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=sm.ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/motegi")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/motegi_full_pit.csv")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    pit, _ = build_pit(
        repo / "data/lapsim/survey/motegi_full.csv", args.cache, fetch=not args.offline
    )
    print(write_pit_table(pit, args.out))
    print(pit.meta["joins"], pit.meta["mouth_dz"])


if __name__ == "__main__":
    main()
