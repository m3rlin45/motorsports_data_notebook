"""Sodegaura's pit lane on the same GSI photo and DEM1A tiles as the main course."""

from __future__ import annotations

import argparse
from collections.abc import Callable
from functools import partial
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_okayama as so
from . import survey_okayama_pit as sop
from . import survey_pit as sp
from . import survey_sodegaura as ss
from .dem import GsiPngTiles

ENTRY_LEFT: list[tuple[float, float]] = [
    (-307.2, 64),
    (-307.4, 61),
    (-306.6, 55),
    (-305.6, 49),
    (-304, 42),
    (-300.7, 35),
    (-296, 29),
    (-290, 23.3),
    (-283, 18.5),
    (-276, 15),
    (-269, 13),
    (-262, 12.2),
    (-255, 12),
    (-245, 12.6),
]
ENTRY_RIGHT: list[tuple[float, float]] = [
    (-299.6, 82),
    (-300.6, 75),
    (-301.4, 68),
    (-301.1, 60),
    (-300.4, 53),
    (-299.5, 47),
    (-297.7, 40),
    (-294.6, 34),
    (-289.9, 28),
    (-282, 22),
    (-275, 18.6),
    (-269, 17.1),
    (-262, 16.8),
    (-257, 17.2),
    (-250, 19.6),
    (-243, 20.5),
]
# Left follows the diagonal marking from the wall. Right follows the
# building shadow and the verge at the footbridge, closing onto the main
# course's right edge just beyond the bridge.
EXIT_LEFT: list[tuple[float, float]] = [
    (-29, 13.4),
    (-22, 13.1),
    (-17, 12),
    (-11, 10.3),
    (-7, 9.2),
    (-4, 8.7),
]
EXIT_RIGHT: list[tuple[float, float]] = [
    (-32, 20.3),
    (-27, 19.5),
    (-15, 19.5),
    (0, 19.5),
    (14, 19.5),
    (19, 19),
    (23, 17.3),
    (28, 14),
    (32, 12.5),
    (40, 10.5),
]
# Only for the direction in which to take sections. Give the walk a
# margin past each end so both tips have a full neighbourhood.
GUIDE: list[tuple[float, float]] = [
    (-302, 78),
    (-304, 67),
    (-304, 57),
    (-302, 44),
    (-298, 35),
    (-292, 27),
    (-285, 21),
    (-275, 16),
    (-262, 14.5),
    (-250, 16),
    (-232, 16.9),
    (-195, 16.9),
    (-140, 16.9),
    (-85, 16.9),
    (-44, 16.9),
    (-28, 16.6),
    (-15, 15.5),
    (-3, 14),
    (13, 14),
    (29, 11),
    (42, 9.4),
    (52, 8.6),
    (64, 8),
]


def edge_point(
    track: sp._Track, origin: complex, direction: complex, s: float
) -> tuple[float, float]:
    """The track's right edge at s, in metres forward and right of origin."""
    local = (complex(*track.right_edge_at(s)) - origin) / direction
    return local.real, -local.imag


def spline_curve(
    origin: complex, direction: complex, knots: list[tuple[float, float]]
) -> np.ndarray:
    """A natural spline through knots given forward and right of origin, every 0.25 m."""
    from scipy.interpolate import CubicSpline

    z = np.array([x - 1j * y for x, y in knots])
    s = np.r_[0.0, np.cumsum(np.abs(np.diff(z)))]
    spline = CubicSpline(s, z, bc_type="natural")
    return np.asarray(origin + direction * spline(np.arange(0, s[-1], 0.25)))


def lane_walk(guide: np.ndarray, left: np.ndarray, right: np.ndarray) -> sp.LaneWalk:
    """Stations along the guide, which only sets the section normals, with both edge curves'
    distances along them. The caller marks wall_left."""
    e, n, _ = sp.resample_open(guide.real, guide.imag)
    te, tn = sp.tangents_open(e, n)

    def offsets(edge: np.ndarray, sign: int) -> np.ndarray:
        t, _ = sp._cross(e, n, -tn, te, edge.real, edge.imag)
        return sign * sp._fill(t)

    lo, ro = offsets(left, 1), offsets(right, -1)
    walk = sv.Walk(e, n, te, tn, lo, ro, lo, ro, [], 0, (0.0, 0.0))
    none = np.zeros(len(e), bool)
    return sp.LaneWalk(
        walk, np.array([]), np.empty((len(e), 0)), np.full_like(e, np.nan), none, none.copy()
    )


def derive(
    dem: sv.Surface,
    photo: sv.Ortho,
    lane: sp.LaneWalk,
    t: dict[str, np.ndarray],
    joins: tuple[sp.Join, sp.Join],
    plane: tuple[float, float] = ss.PLANE,
) -> sp.PitSurvey:
    """An open lane sharing an edge with the track at both joins, with no covered sections or
    speed lines read from the photo."""
    return sp.derive_pit_table(
        dem,
        sop.Luminance(photo),
        lane,
        t,
        joins,
        plane=plane,
        covered_of=lambda x, y: np.zeros(len(x), bool),
        speed_lines=False,
        cross_ratio=np.inf,
        join_line_m=0.5,
        centre_on_join=True,
        join_pins=True,
        join_bridged=True,
    )


def fit_profiles(
    pit: sp.PitSurvey, t: dict[str, np.ndarray], dem: str = "DEM5A", **mu: float
) -> None:
    """Fit the lane's profiles, tied to the track at the joins, and require both joins."""
    c = pit.columns
    prof, err = sp.pit_profiles(
        c["z_section_m"],
        c["cross_slope"],
        float(c["s_m"][1]),
        c["left_m"],
        c["join_track_s_m"],
        t,
        **mu,
    )
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    if not np.isfinite(prof.z).all() or not np.isfinite(c["z_section_m"]).all():
        raise ValueError(f"Incomplete {dem} coverage on the pit lane")
    if len(sp.open_runs(c["left_join"] > 0)) != 2 or err["after_max_m"] > 0.01:
        raise ValueError("Pit lane must join the track at both ends within 1 cm vertically")
    pit.meta["mouth_dz"] = err


# Every GSI pit lane's, in plane IX; the two flags are new columns, written last in this order.
PIT_COLUMNS = {
    **sop.PIT_TABLE_COLUMNS,
    "x_m": ("reference line easting in JGD2011 plane rectangular IX (EPSG:6677), m", 6),
    "y_m": ("reference line northing in EPSG:6677, m", 6),
    "lane_line_m": ("empty, lane divider not surveyed", 3),
    "left_wall": ("1 alongside the pit wall", 0),
    "working_lane": ("1 alongside the garage block, including the exposed working lane", 0),
    "line_s_m": ("empty, no lines across the pit lane surveyed", 3),
    "line_kind": ("0 throughout, no line classifications", 0),
    "left_edge_weak": ("1 for photo controls, interpolations and inferred joins", 0),
    "right_edge_weak": ("1 for photo controls, interpolations and inferred joins", 0),
}


def build_command(
    doc: str | None,
    build: Callable[..., tuple[sp.PitSurvey, sv.Ortho]],
    write: Callable[[sp.PitSurvey, Path], Path],
    cache: str,
    layout: str,
) -> None:
    """A GSI pit lane builder's command line: the lane of the committed table of layout."""
    tables = repo_root() / "data/lapsim/survey"
    parser = argparse.ArgumentParser(description=doc)
    parser.add_argument("--cache", type=Path, default=repo_root() / "workspace/lapsim" / cache)
    parser.add_argument("--out", type=Path, default=tables / f"{layout}_pit.csv")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    pit, _ = build(tables / f"{layout}.csv", args.cache, fetch=not args.offline)
    print(write(pit, args.out))
    print(pit.meta["joins"], pit.meta["mouth_dz"])


def _garage_edges(
    photo: sv.Ortho, origin: complex, direction: complex
) -> tuple[np.ndarray, np.ndarray]:
    along = np.arange(-235, -35)
    across = np.arange(11, 22.1, 0.1)
    points = origin + direction * (along[:, None] - 1j * across)
    luminance = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    gradient = np.gradient(luminance, axis=1)

    def detect(low: float, high: float, sign: int) -> np.ndarray:
        scores = np.where((across > low) & (across < high), sign * gradient, -np.inf)
        positions = across[np.argmax(scores, axis=1)]
        use = np.abs(positions - np.median(positions)) < 0.6
        if np.count_nonzero(use) < len(along) // 2:
            raise ValueError("Unresolved pit frontage in GSI photo")
        return np.polyfit(along[use], positions[use], 1)

    return detect(12, 14, -1), detect(19.5, 21.5, 1)


def _lane(
    photo: sv.Ortho,
    track: sp._Track,
    origin: complex,
    direction: complex,
) -> sp.LaneWalk:
    point = partial(edge_point, track, origin, direction)
    curve = partial(spline_curve, origin, direction)

    def straight(fit: np.ndarray) -> list[tuple[float, float]]:
        return [(x, float(np.polyval(fit, x))) for x in (-236, -220, -180, -130, -90, -55, -40)]

    wall, front = _garage_edges(photo, origin, direction)
    left = curve(
        [point(s) for s in (2015, 2038, 2055, 2061)]
        + ENTRY_LEFT
        + straight(wall)
        + EXIT_LEFT
        + [point(s) for s in (-1, 2, 12, 25, 40, 50, 67)]
    )
    right = curve(
        [point(2015), point(2038)]
        + ENTRY_RIGHT
        + straight(front)
        + EXIT_RIGHT
        + [point(50), (70, 7)]
    )
    lane = lane_walk(curve([point(2018), point(2038)] + GUIDE), left, right)
    along = ((lane.walk.east + 1j * lane.walk.north - origin) / direction).real
    lane.wall_left = (along >= -242) & (along <= -19)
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
    photo = ss.ortho_mosaic(root, t["x_m"], t["y_m"], fetch=fetch)
    dem = so.GsiSurface(GsiPngTiles(root / "gsi", fetch=fetch), ss.PLANE)
    joins = (sp.Join("entry", 2038, 2061), sp.Join("exit", track.length - 1, 50))
    lane = _lane(photo, track, origin, direction)
    pit = derive(dem, photo, lane, t, joins)
    c = pit.columns
    along = ((c["x_m"] + 1j * c["y_m"] - origin) / direction).real
    c["working_lane"] = ((along >= -240) & (along <= -32)).astype(int)
    c["covered"] = ((along >= 30) & (along <= 37)).astype(int)
    c["right_bridged"] = (
        ((c["s_m"] >= 33) & (c["s_m"] <= 54)) | ((along >= 29) & (along <= 39))
    ).astype(int)
    c["left_edge_weak"] = ((along < -240) | (along > -22)).astype(int)
    c["right_edge_weak"] = ((along < -240) | (along > -32)).astype(int)
    # The narrow sections use only a few 1 m elevation pixels. Smooth
    # their noisy transverse slopes before tying the two surfaces together.
    fit_profiles(pit, t, "DEM1A", cs_mu=2.0)
    return pit, photo


def write_pit_table(pit: sp.PitSurvey, path: Path) -> Path:
    columns = {**PIT_COLUMNS, "covered": ("1 at the footbridge", 0)}
    header = [
        "Sodegaura Forest Raceway, pit lane from entry to exit. See sodegaura.csv for the main course.",
        f"format: 3. Open line, {len(pit.columns['s_m'])} stations {pit.columns['s_m'][1]:.9f} m apart, length {pit.length_m:.6f} m.",
        "Distances and signs as in sodegaura.csv. The lane narrows to a point at both tips, "
        "where one edge distance may be negative. At each join the lane's left edge shares "
        "the course's right edge. Track station wraps at the timing gate in the exit join.",
        "GSI seamless photo, June 2024, resampled at 0.5 m. Wall and garage-front brightness "
        "transitions fitted along the straight. Elsewhere splines connect points read by eye. "
        "The trackside branch excludes the paddock road. The exit taper past the building "
        "shadow and under the footbridge is inferred from the adjoining verge.",
        "GSI DEM1A (1 m grid). Heights constrained at both joins. Precision supports "
        "interpolation. Absolute errors are unknown. No painted lines or speed limits inferred.",
        "Rebuild after sodegaura.csv with python -m motorsports_data_notebook.tire_model.lapsim.survey_sodegaura_pit.",
    ]
    return sp.write_pit_table(pit, path, header=header, columns=columns, attribution=ss.ATTRIBUTION)


def main() -> None:
    build_command(__doc__, build_pit, write_pit_table, "sodegaura", "sodegaura")


if __name__ == "__main__":
    main()
