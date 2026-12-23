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
KERB_CREDIT = "Miyagi Prefecture 2023 orthophotos, CC BY 4.0, processed"
KERB_ATTRIBUTION = (
    f" {KERB_CREDIT} (https://miyagi.dataeye.jp/resources/1522; "
    "https://creativecommons.org/licenses/by/4.0/; tiles 10qd8841–10qd8844). "
    "Widths of selected kerbs fitted from the orthophotos."
)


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

# Half-rise of the asphalt-to-marking contrast on the July 2022 photo,
# in the GUIDE coordinate frame. Both edges of T1 widen around the apex.
PHOTO_ORIGIN = -5000 - 206000j
T1_EDGES: dict[str, tuple[complex, ...]] = {
    "left": (
        342 - 232.3j,
        351.7 - 233.7j,
        361.7 - 235j,
        372 - 236.5j,
        376.3 - 237.2j,
        383 - 238.2j,
        389.6 - 240.5j,
        393.7 - 242.9j,
        398.4 - 246.7j,
        402.4 - 251.3j,
        405.2 - 255.4j,
        407.8 - 262.5j,
        409 - 268.3j,
        409.5 - 274j,
        409.7 - 289.3j,
    ),
    "right": (
        340.5 - 244.2j,
        350.6 - 245.5j,
        360.4 - 246.8j,
        369.9 - 248.1j,
        373.4 - 249j,
        378.4 - 250.7j,
        382.9 - 253.2j,
        385.5 - 255.1j,
        388.8 - 257.4j,
        391.6 - 260.1j,
        393.5 - 262.5j,
        395.9 - 266.4j,
        397.1 - 270.3j,
        397.9 - 274.6j,
        398 - 289.3j,
    ),
}
T2_EXIT_EDGE = (
    385.2 - 366.5j,
    374.7 - 370.9j,
    369 - 372.1j,
    363.4 - 372.5j,
    359 - 372.5j,
    354.8 - 372.4j,
    349.8 - 371.9j,
    347.8 - 371.7j,
    337.8 - 370.7j,
    328.9 - 369.8j,
    326.9 - 369.5j,
    318 - 368.7j,
    308 - 367.7j,
    303.1 - 366.9j,
    300.1 - 366.5j,
    293.1 - 365.8j,
    283.2 - 364.9j,
    278.2 - 364.4j,
)

# T4's exit bends onto the short straight. The inside and outside
# stripe picks follow the photo where a width prior obscured the turn.
MIDDLE_EDGES: tuple[tuple[str, tuple[complex, ...]], ...] = (
    (
        "left",  # T4
        (
            147.8 - 538.0j,
            153.9 - 547.0j,
            159.2 - 551.1j,
            163.1 - 552.7j,
            171.7 - 553.9j,
            182.9 - 552.1j,
            195.2 - 548.5j,
            214.4 - 542.9j,
        ),
    ),
    (
        "right",  # T4
        (
            139.5 - 542.6j,
            145.8 - 552.3j,
            151.1 - 556.9j,
            160.5 - 562.1j,
            172.1 - 563.6j,
            177.7 - 563.0j,
            187.9 - 560.5j,
            202.6 - 556.5j,
            223.7 - 550.6j,
            236.2 - 546.8j,
        ),
    ),
    (
        "left",  # T5
        (
            228.9 - 538.9j,
            242.7 - 534.8j,
            247.4 - 531.5j,
            251.4 - 527.8j,
            254.1 - 523.8j,
            256.5 - 517.7j,
            256.8 - 506.2j,
        ),
    ),
    (
        "right",  # T6
        (
            266.0 - 516.8j,
            266.4 - 505.7j,
            267.8 - 499.0j,
            271.0 - 492.4j,
            274.2 - 488.6j,
            278.1 - 485.1j,
            290.9 - 477.9j,
        ),
    ),
)

# At the final bend's entry the left stripe and kerb move outward
# before the long right-handed arc. The outer exit stripe follows
# the photo into the straight instead of inheriting the 9.6 m prior.
FINAL_ENTRY_EDGE = (
    -290.0 - 376.9j,
    -309.6 - 381.6j,
    -324.0 - 385.3j,
    -338.6 - 389.0j,
    -357.9 - 393.9j,
    -367.1 - 396.3j,
    -377.1 - 398.8j,
    -387.6 - 400.9j,
)
FINAL_EXIT_LEFT = (
    -487.0 - 212.0j,
    -480.3 - 204.3j,
    -473.2 - 197.0j,
    -465.7 - 190.1j,
    -457.8 - 183.6j,
    -449.3 - 177.8j,
    -440.6 - 172.5j,
    -431.4 - 167.9j,
    -422.0 - 163.8j,
    -412.5 - 160.2j,
    -402.5 - 157.6j,
    -392.5 - 155.6j,
    -382.3 - 154.4j,
    -372.1 - 153.3j,
    -362.0 - 152.8j,
    -352.0 - 152.5j,
    -341.9 - 152.7j,
    -331.5 - 153.2j,
    -321.3 - 154.4j,
    -311.4 - 155.6j,
    -301.5 - 156.8j,
    -281.7 - 159.2j,
)
FINAL_EXIT_RIGHT = (
    -473.0 - 210.8j,
    -466.2 - 203.8j,
    -459.0 - 197.3j,
    -451.6 - 191.1j,
    -443.9 - 185.7j,
    -435.9 - 180.9j,
    -427.5 - 176.7j,
    -418.8 - 172.9j,
    -409.8 - 169.6j,
    -400.6 - 167.0j,
    -391.2 - 164.8j,
    -381.6 - 163.5j,
    -371.9 - 162.8j,
    -362.0 - 162.6j,
    -352.0 - 162.5j,
    -342.0 - 162.6j,
    -332.5 - 163.5j,
    -322.8 - 164.8j,
    # Blend onto the grid-fit verge beyond the bend.
    -298.1 - 169.3j,
    -283.2 - 171.3j,
)

# Outer edges of the missed or partially detected kerbs. The T2 exit
# has two rows of blocks along its middle section. Pick the outer row.
KERB_PICKS: tuple[tuple[str, tuple[complex, ...]], ...] = (
    (
        "right",  # T1
        (
            382.4 - 254j,
            383.7 - 255.1j,
            385 - 256j,
            388 - 258.2j,
            390.6 - 260.9j,
            392.4 - 263.1j,
            393.8 - 264.9j,
            395 - 266.7j,
        ),
    ),
    (
        "left",  # T2 exit
        (
            363.4 - 372.8j,
            359 - 373.3j,
            354.8 - 373.3j,
            349.7 - 372.9j,
            347.6 - 373.6j,
            337.6 - 372.8j,
            328.7 - 372j,
            326.8 - 370.8j,
            317.8 - 370j,
            307.9 - 368.9j,
            303 - 368j,
            300 - 367.4j,
        ),
    ),
    (
        "left",  # T5
        (
            243.1 - 533.7j,
            244.7 - 531.5j,
            249.1 - 527.8j,
            251.8 - 524.4j,
            254.1 - 519.7j,
            255.2 - 518.3j,
        ),
    ),
    (
        "right",  # T6
        (
            267.0 - 505.7j,
            268.4 - 504.1j,
            270.9 - 496.0j,
            273.7 - 491.4j,
            277.7 - 487.6j,
            278.7 - 486.1j,
        ),
    ),
)

# Widths from the 0.20 m Miyagi Prefecture 2023 orthophotos, measured
# by fitting the two half-height boundaries of the bright kerb band in
# 5 m sections. Use the physical width from each fit on our GSI road
# edge, as the photo registration varies. Station anchors are metres
# along the GSI reference line. Tapered ends retain the GSI footprint
# proportions, and the existing strip extents and openings are kept.
KERB_WIDTHS = (
    (
        "right",  # T4 exit
        (148.8 - 556.1j, 228.6 - 549.8j),
        (
            (770, 0.75),
            (777.5, 1.89),
            (787.5, 1.95),
            (797.5, 1.90),
            (807.5, 1.87),
            (817.5, 1.96),
            (823.5, 1.52),
            (828.5, 1.52),
            (833.5, 1.11),
            (838.5, 1.01),
            (843.5, 0.93),
            (848, 0.65),
        ),
    ),
    (
        "left",  # Final bend entry
        (-310.4 - 382.3j, -370.8 - 397.9j),
        (
            (2612, 0.5),
            (2617.5, 0.96),
            (2627.5, 0.87),
            (2642.5, 0.92),
            (2652.5, 0.95),
            (2657.5, 0.86),
            (2667.5, 0.90),
            (2674, 0.50),
        ),
    ),
    (
        "right",  # Final bend before the motorcycle diversion
        (-391.6 - 391.1j, -502.5 - 286.9j),
        (
            (2694, 0.30),
            (2702.5, 0.40),
            (2717.5, 0.48),
            (2727.5, 0.37),
            (2742.5, 0.50),
            (2752.5, 0.45),
            (2767.5, 0.70),
            (2782.5, 0.58),
            (2797.5, 0.69),
            (2807.5, 0.56),
            (2822.5, 0.63),
            (2837.5, 0.67),
            (2852.5, 0.70),
            (2867.5, 0.67),
            (2873, 0.67),
        ),
    ),
    (
        "right",  # Final bend after the motorcycle diversion
        (-501.9 - 270.8j, -488.4 - 231.5j),
        (
            (2890, 0.70),
            (2902.5, 0.57),
            (2917.5, 0.69),
            (2927.5, 0.61),
            (2934, 0.50),
        ),
    ),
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

    z = np.r_[ORIGIN, np.asarray(GUIDE) + PHOTO_ORIGIN, ORIGIN]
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

    for side, points in T1_EDGES.items():
        fit(side, PHOTO_ORIGIN + np.asarray(points))
    fit("left", PHOTO_ORIGIN + np.asarray(T2_EXIT_EDGE))
    for side, points in MIDDLE_EDGES:
        fit(side, PHOTO_ORIGIN + np.asarray(points))
    fit("left", PHOTO_ORIGIN + np.asarray(FINAL_ENTRY_EDGE))
    fit("left", PHOTO_ORIGIN + np.asarray(FINAL_EXIT_LEFT))
    fit("right", PHOTO_ORIGIN + np.asarray(FINAL_EXIT_RIGHT))


def _refine_kerbs(survey: sv.Survey) -> None:
    """Project outer photo picks onto the fitted line and complete the strips."""
    from scipy.interpolate import PchipInterpolator

    c = survey.columns
    for side, points in KERB_PICKS:
        z = PHOTO_ORIGIN + np.asarray(points)
        s, d = sv.project_closed(c["x_m"], c["y_m"], z.real, z.imag)
        on_kerb = (c["s_m"] >= s[0]) & (c["s_m"] <= s[-1])
        outer = PchipInterpolator(s, d if side == "left" else -d)(c["s_m"][on_kerb])
        c[f"{side}_kerb_m"][on_kerb] = outer
    for side, endpoints, width_points in KERB_WIDTHS:
        z = PHOTO_ORIGIN + np.asarray(endpoints)
        limits, _ = sv.project_closed(c["x_m"], c["y_m"], z.real, z.imag)
        stations, widths = np.asarray(width_points).T
        kerb = c[f"{side}_kerb_m"]
        s = c["s_m"]
        use = (s >= limits[0]) & (s <= limits[-1])
        # The detector occasionally finds another station or two from
        # the same strip's end. Keep those where the width fit covers it.
        use |= np.isfinite(kerb) & (s >= stations[0]) & (s <= stations[-1])
        kerb[use] = c[f"{side}_m"][use] + np.interp(s[use], stations, widths)
    sv.limit_columns(survey)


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
    _refine_kerbs(result)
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
        "Local fits cover the grid, pit junctions, turns 1–6, back straight and final right bend past the motorcycle chicane.",
        survey_kerbs.HEADER.replace(
            "repeating blocks", "repeating blocks and photo picks of the outer boundaries"
        ),
        "T4 exit and final bend kerb widths use fitted bright band widths from Miyagi Prefecture's "
        "2023 orthophotos (0.20 m pixels), applied relative to the GSI road edges.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_sugo.",
    ]
    return sv.write_table(
        survey, path, header, columns=columns, attribution=ATTRIBUTION + KERB_ATTRIBUTION
    )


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
