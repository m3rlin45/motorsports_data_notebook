"""Suzuka's pit lane from the GSI seamless photo and DEM5A tiles."""

from __future__ import annotations

from functools import partial
from pathlib import Path

import numpy as np

from . import survey as sv
from . import survey_okayama as so
from . import survey_pit as sp
from . import survey_sodegaura_pit as sdp
from . import survey_suzuka as ss
from .survey_sodegaura import Dem5aSurface

ORIGIN = 49261.15343940461 - 127999.10711274849j
DIRECTION = 0.69119512606815 - 0.722668179526146j
FRONT_SLOPE = 0.0675

ENTRY_LEFT: list[tuple[float, float]] = [
    (-201, 47.5),
    (-193, 43.7),
    (-185, 39.8),
    (-175, 35.0),
    (-165, 30.4),
    (-155, 26.9),
    (-145, 23.6),
    (-135, 20.5),
    (-125, 17.7),
    (-115, 15.2),
    (-105, 13.2),
    (-95, 11.8),
    (-85, 10.8),
    (-75, 10.1),
    (-65, 9.9),
    (-55, 10.1),
    (-45, 10.7),
    (-32, 11.6),
    (-20, 12.5),
]
ENTRY_RIGHT: list[tuple[float, float]] = [
    (-211, 59.8),
    (-205, 55),
    (-197, 49.9),
    (-187, 46.3),
    (-176, 42),
    (-165, 37),
    (-155, 33),
    (-145, 29.6),
    (-135, 26),
    (-125, 23.5),
    (-115, 21.1),
    (-105, 19),
    (-95, 17.4),
    (-85, 16.1),
    (-75, 15.6),
    (-65, 15.6),
    (-58, 16.1),
    (-50, 18.1),
    (-41, 22.2),
    (-32, 27.4),
    (-24, 30.3),
    (-16, 30.9),
]
EXIT_LEFT: list[tuple[float, float]] = [
    (319, 34.5),
    (334, 35.4),
    (351, 36.6),
    (366, 37.1),
    (385, 37.3),
    (400, 37.4),
]
EXIT_RIGHT: list[tuple[float, float]] = [
    (302, 51),
    (309, 49.7),
    (316, 46.1),
    (323, 42.8),
    (330, 41.9),
    (340, 42.2),
    (360, 43.3),
    (380, 43.6),
    (400, 43.6),
    (425, 43.4),
    (450, 43.4),
    (475, 43.4),
    (492, 43.4),
]


def _garage_edges(photo: sv.Ortho) -> tuple[np.ndarray, np.ndarray]:
    along = np.arange(-10, 300)
    across = np.arange(12, 34.1, 0.1)
    offset = across + FRONT_SLOPE * along[:, None]
    points = ORIGIN + DIRECTION * (along[:, None] - 1j * offset)
    luminance = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    gradient = np.gradient(luminance, axis=1)

    def detect(low: float, high: float, sign: int) -> np.ndarray:
        scores = np.where((across > low) & (across < high), sign * gradient, -np.inf)
        positions = across[np.argmax(scores, axis=1)]
        use = (np.abs(positions - np.median(positions)) < 0.65) & (np.max(scores, axis=1) > 1)
        if np.count_nonzero(use) < len(along) // 2:
            raise ValueError("Unresolved pit frontage in GSI photo")
        return np.polyfit(along[use], positions[use] + FRONT_SLOPE * along[use], 1)

    return detect(13, 15.7, -1), detect(29, 33, 1)


def _lane(photo: sv.Ortho, track: sp._Track, joins: tuple[sp.Join, sp.Join]) -> sp.LaneWalk:
    point = partial(sdp.edge_point, track, ORIGIN, DIRECTION)
    curve = partial(sdp.spline_curve, ORIGIN, DIRECTION)

    def straight(fit: np.ndarray) -> list[tuple[float, float]]:
        return [(x, float(np.polyval(fit, x))) for x in (0, 30, 80, 140, 200, 260, 290)]

    wall, front = _garage_edges(photo)
    start, stop = joins[0].track_s_from_m, joins[1].track_s_to_m
    approach = [point(start - 20), point(start - 10), point(start)]
    left = curve(
        approach
        + [point(start + 10), point(joins[0].track_s_to_m)]
        + ENTRY_LEFT
        + straight(wall)
        + EXIT_LEFT
        + [point(s) for s in (joins[1].track_s_from_m, 450, 485, stop, stop + 20)]
    )
    right = curve(
        approach + ENTRY_RIGHT + straight(front) + EXIT_RIGHT + [point(stop), (528, 43.5)]
    )
    guide = curve(
        approach
        + [
            (-202, 51),
            (-180, 38),
            (-150, 27),
            (-120, 19),
            (-95, 14),
            (-70, 13),
            (-45, 16),
            (-22, 21),
            (0, 22.5),
            (100, 29),
            (200, 36),
            (295, 42),
            (330, 39),
            (360, 40),
            (420, 40),
            (480, 42),
            (524, 44),
        ]
    )
    lane = sdp.lane_walk(guide, left, right)
    along = ((lane.walk.east + 1j * lane.walk.north - ORIGIN) / DIRECTION).real
    lane.wall_left = (along >= -167) & (along <= 365)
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
    photo = ss.ortho_mosaic(root, t["x_m"], t["y_m"], fetch=fetch)
    dem = Dem5aSurface(root, ss.PLANE, fetch=fetch)
    joins = (sp.Join("entry", track.length - 243, track.length - 225), sp.Join("exit", 422, 508))
    lane = _lane(photo, track, joins)
    pit = sdp.derive(dem, photo, lane, t, joins, ss.PLANE)
    c = pit.columns
    along = ((c["x_m"] + 1j * c["y_m"] - ORIGIN) / DIRECTION).real
    garage = (along >= -20) & (along <= 310)
    c["working_lane"] = garage.astype(int)
    c["right_bridged"] = (
        ((along >= -60) & (along <= -15)) | ((along >= 300) & (along <= 386))
    ).astype(int)
    c["left_bridged"] = ((along >= 345) & (along <= 370)).astype(int)
    c["left_edge_weak"] = ((along < -10) | (along > 298)).astype(int)
    c["right_edge_weak"] = ((along < -10) | (along > 298)).astype(int)
    s = c["s_m"]
    missing = (along > 334) & (along < 373)
    if not np.isfinite(c["cross_rms_m"][~missing]).all():
        raise ValueError("Incomplete DEM5A coverage on the pit lane")
    for name in ("z_section_m", "cross_slope"):
        c[name][missing] = np.interp(s[missing], s[~missing], c[name][~missing])
    c["cross_rms_m"][missing] = np.nan

    def spans(name: str) -> list[tuple[float, float]]:
        return [(float(s[a]), float(s[b - 1])) for a, b in sp.open_runs(c[name] > 0)]

    pit.meta["bridges"] = {side: spans(f"{side}_bridged") for side in ("left", "right")}
    pit.meta["working_lane"] = spans("working_lane")
    sdp.fit_profiles(pit, t, cs_mu=2.0, z_mu=12)
    return pit, photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = {
        **sdp.PIT_COLUMNS,
        "x_m": ("reference line easting in JGD2011 plane rectangular VI (EPSG:6674), m", 6),
        "y_m": ("reference line northing in EPSG:6674, m", 6),
        "z_section_m": (
            "DEM5A section height at the reference line, m, interpolated over the crossing",
            4,
        ),
        "cross_slope": (
            "slope fitted to DEM5A, positive for higher left, interpolated over the crossing",
            5,
        ),
        "cross_rms_m": ("rms of DEM5A about the fitted section, m, empty over the crossing", 4),
        "covered": ("0 throughout, no overhead cover inferred", 0),
    }
    header = [
        "Suzuka Circuit, pit lane from entry to exit. See suzuka_full.csv for the main course.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in suzuka_full.csv. The lane narrows to a point at both tips, "
        "where one edge distance may be negative. At each join the lane's left edge shares "
        "the course's right edge.",
        "GSI seamless photo, October-December 2023, resampled at 0.5 m. Wall and garage-front brightness "
        "transitions fitted along the straight. Elsewhere splines connect points read by eye. "
        "The trackside branch excludes the paddock road. The garage roofline approximates "
        "the apron edge. The exit taper ends at the verge, before the blend marking ends.",
        "GSI DEM5A (5 m grid). Height and cross-slope interpolated near main course "
        "station 350 m. Heights constrained at both joins. Precision supports "
        "interpolation. Absolute errors are unknown. No painted lines or speed limits inferred.",
        "Rebuild after suzuka_full.csv with uv run --extra tire-etl --extra tire-model --extra app python -m motorsports_data_notebook.tire_model.lapsim.survey_suzuka_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=ss.ATTRIBUTION)


def main() -> None:
    sdp.build_command(__doc__, build_pit, write_pit_table, "suzuka", "suzuka_full")


if __name__ == "__main__":
    main()
