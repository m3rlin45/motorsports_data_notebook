"""Sportsland SUGO International Racing Course, four-wheel layout from GSI imagery and DEM1A."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_kerbs
from . import survey_okayama as so
from . import survey_sodegaura as sd
from .dem import GsiPngTiles

PLANE = sv.PLANE_X
ATTRIBUTION = sd.ATTRIBUTION


class GsiSurface(so.GsiSurface):
    """Sample DEM1A directly from plane X."""

    def __init__(self, root: Path, *, fetch: bool = True) -> None:
        super().__init__(GsiPngTiles(root / "gsi", fetch=fetch), PLANE)


def ortho_mosaic(
    root: Path,
    east: np.ndarray,
    north: np.ndarray,
    *,
    fetch: bool = True,
    margin_m: float = sd.PHOTO_MARGIN_M,
) -> sv.Ortho:
    return sd.ortho_mosaic(root, east, north, fetch=fetch, margin_m=margin_m, plane=PLANE)


# Gate at the transverse stripe beside the grid. Axis points towards T1.
ORIGIN = -4877 - 206210.5j
AXIS = np.exp(-1j * np.arctan(0.123))

# Search path digitised on the GSI photo in whole metres from
# (-5000, -206000). Take the long right bend past the motorcycle chicane.
GUIDE = (
    247 - 226j,
    351 - 240j,
    374 - 243j,
    392 - 251j,
    403 - 267j,
    404 - 287j,
    403 - 322j,
    400 - 342j,
    388 - 358j,
    370 - 366j,
    351 - 366j,
    301 - 361j,
    261 - 357j,
    241 - 357j,
    223 - 365j,
    208 - 378j,
    187 - 423j,
    170 - 460j,
    162 - 478j,
    153 - 498j,
    143 - 518j,
    143 - 539j,
    157 - 555j,
    178 - 557j,
    200 - 552j,
    221 - 546j,
    242 - 540j,
    259 - 527j,
    262 - 505j,
    270 - 486j,
    289 - 474j,
    307 - 463j,
    326 - 451j,
    345 - 440j,
    364 - 428j,
    382 - 416j,
    401 - 405j,
    420 - 393j,
    438 - 382j,
    457 - 370j,
    478 - 366j,
    498 - 375j,
    513 - 391j,
    529 - 406j,
    544 - 422j,
    559 - 438j,
    568 - 458j,
    565 - 480j,
    553 - 498j,
    533 - 507j,
    512 - 514j,
    491 - 520j,
    470 - 526j,
    449 - 533j,
    428 - 539j,
    287 - 583j,
    153 - 624j,
    18 - 663j,
    -21 - 670j,
    -60 - 677j,
    -100 - 683j,
    -139 - 682j,
    -160 - 650j,
    -148 - 613j,
    -138 - 596j,
    -127 - 575j,
    -116 - 553j,
    -104 - 532j,
    -93 - 511j,
    -82 - 490j,
    -75 - 467j,
    -82 - 445j,
    -97 - 426j,
    -112 - 407j,
    -127 - 388j,
    -142 - 369j,
    -158 - 353j,
    -181 - 345j,
    -205 - 350j,
    -228 - 356j,
    -251 - 362j,
    -274 - 368j,
    -297 - 374j,
    -321 - 379j,
    -344 - 385j,
    -367 - 391j,
    -391 - 396j,
    -414 - 396j,
    -443 - 390j,
    -475 - 370j,
    -494 - 343j,
    -506 - 313j,
    -509 - 288j,
    -507 - 266j,
    -500 - 245j,
    -490 - 225j,
    -476 - 206j,
    -458 - 188j,
    -435 - 174j,
    -410 - 166j,
    -388 - 160j,
    -315 - 161j,
    -241 - 170j,
    -175 - 177j,
    -86 - 187j,
    -16 - 193j,
)

# Approximate metres along the initial walk. Suppress contrast from
# gantries, pit separators, paved junctions and the motorcycle diversion.
BRIDGE = {
    "left": (
        (0, 5),
        (216, 233),
        (786, 810),
        (2460, 2495),
        (2870, 3005),
        (3290, 3317),
        (3575, 3585),
    ),
    "right": (
        (0, 5),
        (216, 233),
        (515, 584),
        (2470, 2515),
        (2880, 2900),
        (2930, 2965),
        (3210, 3307),
        (3575, 3585),
    ),
}
# Width prior for the image search. Negative stations precede the grid.
WIDTH = (
    (0, 12.0),
    (260, 12.0),
    (425, 10.5),
    (570, 9.7),
    (650, 9.5),
    (3065, 9.5),
    (-290, 9.5),
    (-130, 12.0),
)


def seed_line() -> tuple[np.ndarray, np.ndarray]:
    from scipy.interpolate import CubicSpline

    z = np.r_[ORIGIN, np.asarray(GUIDE) - 5000 - 206000j, ORIGIN]
    s = np.r_[0.0, np.cumsum(np.abs(np.diff(z)))]
    path = CubicSpline(s, z, bc_type="periodic")(np.arange(0, s[-1], 1.0))
    return path.real, path.imag


def trace_edges(photo: sv.Ortho, east: np.ndarray, north: np.ndarray) -> sv.Walk:
    """Find both edges and refine ambiguous sections from photo landmarks."""
    walk = sd.trace_edges(
        photo,
        east,
        north,
        nominal_width_m=10.0,
        centred=True,
        width_profile=WIDTH,
        bridge_spans=BRIDGE,
    )
    _refine(walk)
    return walk


def _refine(walk: sv.Walk) -> None:
    from scipy.interpolate import CubicSpline
    from scipy.ndimage import gaussian_filter1d

    # The onset of contrast in the half-metre mosaic lies inboard of the
    # asphalt boundary. Move one bin towards the half-rise.
    for side in ("left", "right"):
        getattr(walk, side)[:] += sd.BIN_M
        getattr(walk, side + "_raw")[:] += sd.BIN_M
    sd._straight_edges(walk, 1400, 1780)

    length = np.sum(
        np.hypot(np.diff(walk.east, append=walk.east[0]), np.diff(walk.north, append=walk.north[0]))
    )
    stations = np.arange(len(walk.east)) * length / len(walk.east)

    def fit(side: str, points: np.ndarray, *, opposite: bool = False) -> None:
        """Fit offsets to the photo picks, blending back over 20 m at each end."""
        s, d = sv.project_closed(walk.east, walk.north, points.real, points.imag)
        s = np.unwrap(s, period=length)
        at = np.where(stations < s[0] - 20, stations + length, stations)
        active = (at >= s[0]) & (at <= s[-1])
        spline = CubicSpline(s, d if side == "left" else -d, bc_type="natural")
        offset = gaussian_filter1d(spline(np.clip(at, s[0], s[-1])), 4.0, mode="wrap")
        blend = np.clip(np.minimum(at - s[0], s[-1] - at) / 20, 0, 1)
        blend = blend**2 * (3 - 2 * blend)

        def apply(name: str, target: np.ndarray) -> None:
            edge = getattr(walk, name)
            edge[:] += blend * (target - edge)
            getattr(walk, name + "_raw")[active] = np.nan

        apply(side, offset)
        if opposite:
            apply("left", 9.6 - offset)

    # The right-hand kerb and verge are clearer than the outer stripe on
    # the final sweeper. Continue the width across both chicane mouths.
    # Circle through the bright blocks on the inside, s 2700–2940 m.
    # Centre and radius from a least-squares fit to 23 image peaks.
    # Move 0.5 m towards the asphalt, and join the less curved exit.
    angle = np.radians(np.arange(90, 221, 5))
    inside = -5396.7 - 206284.9j + 107.0 * np.exp(-1j * angle)
    fit(
        "right",
        np.r_[
            -5345 - 206379j,
            -5369 - 206386j,
            -5385 - 206391j,
            inside,
            -5467 - 206203j,
            -5453 - 206190j,
            -5437 - 206179j,
            -5419 - 206171j,
            -5396 - 206165j,
            -5375 - 206163j,
            -5355 - 206163j,
            -5327 - 206165j,
        ],
        opposite=True,
    )
    # T3 shares the inside of the pit exit island with the pit survey.
    fit(
        "right",
        ORIGIN
        + AXIS
        * np.array(
            [
                180 - 123.5j,
                160 - 123.5j,
                145 - 124.2j,
                132 - 127j,
                120 - 134j,
                110 - 140j,
                101 - 153j,
                93.5 - 171j,
                87 - 190j,
            ]
        ),
    )
    # Read the grid stripes in the local frame of the start line. The
    # pedestrian bridge hides the separator at pit entry.
    x = np.array(
        [-480, -445, -370, -305, -250, -220, -205, -155, -130, -60, 70, 140, 190, 235, 265]
    )
    left = np.array([0.4, 1.6, 1.6, 2.1, 2.5, 3.8, 4.45, 6.1, 6.1, 5.7, 5.6, 5.55, 5.5, 5.1, 4.2])
    right = np.array([10.0, 9.9, 10.2, 8.1, 8.15, 8.1, 7.9, 6.3, 6.25, 6.3, 6.45, 6.6, 7, 7.2, 8.5])
    fit("left", ORIGIN + AXIS * (x + 1j * left))
    fit("right", ORIGIN + AXIS * (x - 1j * right))


def build_survey(root: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    east, north = seed_line()
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = trace_edges(photo, east, north)
    result = sv.derive_table(
        GsiSurface(root, fetch=fetch),
        walk,
        ORIGIN.real,
        ORIGIN.imag,
        plane=PLANE,
        detect_openings=False,
        ordered=True,
    )
    c = result.columns
    if not all(np.isfinite(c[k]).all() for k in ("z_m", "z_section_m", "cross_slope", "bank_rad")):
        raise ValueError("Incomplete GSI DEM1A coverage along SUGO")
    weak_s, _ = sv.project_closed(c["x_m"], c["y_m"], walk.east, walk.north, ordered=True)
    for side in ("left", "right"):
        weak = ~np.isfinite(getattr(walk, f"{side}_raw"))
        on_line = np.interp(c["s_m"], weak_s, weak.astype(float), period=result.length_m) >= 0.5
        c[f"{side}_edge_weak"] = (on_line | c[f"{side}_bridged"].astype(bool)).astype(int)
    survey_kerbs.read_kerbs(result, photo, "sugo")
    return result, photo


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = dict(so.TABLE_COLUMNS)
    columns["x_m"] = ("reference line, easting, JGD2011 plane rectangular X (EPSG:6678), m", 6)
    columns["y_m"] = ("reference line, northing, EPSG:6678, m", 6)
    for side in ("left", "right"):
        columns[f"{side}_line_m"] = ("empty: painted widths are unresolved in the photo", 3)
        columns[f"{side}_uncertain_m"] = (
            f"empty: no numerical uncertainty assigned, see {side}_edge_weak",
            2,
        )
        columns[f"{side}_edge_weak"] = (
            "1 where photo evidence is weak, interpolated or locally fitted",
            0,
        )
    header = [
        "Sportsland SUGO (スポーツランドSUGO), International Racing Course, four-wheel layout.",
        *sv.table_conventions(
            survey,
            precision="Positions use a 0.5 m raster of GSI's July 2022 seamless photo at zoom 18. "
            "Heights use GSI DEM1A (1 m source grid). Numerical precision supports interpolation and differentiation. "
            "Absolute accuracy has not been independently measured.",
        ),
        "The guide and station origin use the same photo. Station zero is at the transverse "
        "stripe beside the starting grid. Edges follow contrast at the inner side of the marking, kerb or verge. "
        "Local fits cover the grid, pit junctions, back straight and final right bend past the motorcycle chicane.",
        survey_kerbs.HEADER,
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_sugo.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/sugo")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/sugo.csv")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--overview", type=Path)
    args = parser.parse_args()
    survey, photo = build_survey(args.cache, fetch=not args.offline)
    print(write_table(survey, args.out))
    if args.overview:
        sv.draw_overview(
            survey,
            photo,
            args.overview,
            title="Sportsland SUGO — International Racing Course, four-wheel layout\n"
            "Processed from GSI seamless imagery, July 2022, and GSI DEM1A (maps.gsi.go.jp)",
            axes=("easting, EPSG:6678 (m)", "northing (m)"),
        )


if __name__ == "__main__":
    main()
