"""Motegi's main pit lane on the road course's ortho and DEM5A grid."""

from __future__ import annotations

from functools import partial
from pathlib import Path

import numpy as np

from . import survey as sv
from . import survey_motegi as sm
from . import survey_okayama as so
from . import survey_pit as sp
from . import survey_sodegaura as ss
from . import survey_sodegaura_pit as sdp

# Photo readings in metres forward and RIGHT of main station zero.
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
    along = np.arange(-246, -13)
    across = np.arange(10.5, 31, 0.1)
    points = origin + direction * (along[:, None] - 1j * across)
    lum = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    gradient = np.gradient(lum, axis=1)

    def edge(start: float, end: float) -> np.ndarray:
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
    from scipy.ndimage import gaussian_filter1d

    point = partial(sdp.edge_point, track, origin, direction)
    curve = partial(sdp.spline_curve, origin, direction)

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
    lane = sdp.lane_walk(guide, left, right)
    walk = lane.walk
    along = ((walk.east + 1j * walk.north - origin) / direction).real
    flare = (along > -298) & (along < -248)
    walk.right[flare] = gaussian_filter1d(walk.right, 2)[flare]  # right_raw is the same array
    lane.wall_left = (along >= -275) & (along <= 16)
    return lane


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
    dem = ss.Dem5aSurface(root, fetch=fetch, strict=False)
    joins = (sp.Join("entry", 4305, 4342), sp.Join("exit", 84, 160))
    lane = _lane(photo, track, origin, direction)
    pit = sdp.derive(dem, photo, lane, t, joins)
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
    sdp.fit_profiles(pit, t, z_mu=12, cs_mu=2)
    return pit, photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = {
        **sdp.PIT_COLUMNS,
        "z_section_m": ("intercept of a plane fitted to each GSI DEM5A cross-section, m", 5),
        "cross_rms_m": ("rms residual of DEM5A samples about that plane, m", 4),
        "covered": ("0 throughout, no covered sections identified", 0),
    }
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
    sdp.build_command(__doc__, build_pit, write_pit_table, "motegi", "motegi_full")


if __name__ == "__main__":
    main()
