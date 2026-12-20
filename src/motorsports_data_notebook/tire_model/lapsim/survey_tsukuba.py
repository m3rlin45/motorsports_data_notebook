"""Tsukuba Circuit Course 2000 car layout from GSI photos and DEM5A."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_line
from . import survey_okayama as so
from . import survey_sodegaura as sd
from .dem import GsiDem, tile_coordinates

PLANE = sd.PLANE
ATTRIBUTION = sd.ATTRIBUTION
ortho_mosaic = sd.ortho_mosaic
seed_line = sd.seed_line


class GsiSurface:
    """Read DEM5A only. Do not silently step down to a different terrain model."""

    def __init__(self, root: Path, *, fetch: bool = True) -> None:
        self.tiles = GsiDem(root / "gsi", fetch=fetch)

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        lat, lon = sv.jpc_to_latlon(np.asarray(east, float), np.asarray(north, float), PLANE)
        tx, ty = tile_coordinates(lat.ravel(), lon.ravel(), 15)
        for x, y in set(zip(tx.astype(int), ty.astype(int))):
            if self.tiles.tile("dem5a", 15, int(x), int(y)) is None:
                raise FileNotFoundError(f"Missing GSI DEM5A tile 15/{x}/{y}")
        return self.tiles._sample("dem5a", 15, lat.ravel(), lon.ravel()).reshape(lat.shape)


# GSI photo in plane IX, rotated into the frame of the front straight.
# The origin near the timing gate and rotation just orient the search.
ORIGIN = 7753.93 + 16655.55j
AXIS = np.exp(1j * np.angle(0.22239 + 0.97496j))

# Stations on the metre-spaced walk. Mask timing and Dunlop gantries,
# shadows of the trees on the back straight, the pit mouths and the
# motorcycle diversion. Keep the broad car-course edge by its blue island.
BRIDGE = {
    "left": (
        (0, 11),
        (895, 914),
        (1655, 1770),
    ),
    "right": ((0, 11), (123, 198), (895, 914), (916, 1032), (1690, 1770), (1960, 2035)),
}


# Approximate station and width (m) from photo strips at changes in taper.
WIDTH_PRIOR = [
    (125, 16),
    (210, 14),
    (320, 10),
    (585, 10),
    (645, 12),
    (690, 12),
    (733, 10),
    (837, 10),
    (893, 11.5),
    (935, 13.2),
    (980, 13.2),
    (1035, 10),
    (1190, 10),
    (1240, 11.5),
    (1290, 11.5),
    (1340, 10),
    (1900, 10),
    (1980, 12.5),
    (2040, 16),
]


def _front_straight(photo: sv.Ortho, walk: sv.Walk) -> None:
    """Fit the bright outside stripe and the dark pit wall.

    The clearest extrema occur near the middle of the stripe and wall.
    Shift each fit toward the track by approximately one photo pixel.
    Continue the wall tangent through the pit exit up to the verge,
    excluding the diagonal merge line from the physical boundary.
    """
    from scipy.interpolate import CubicSpline
    from scipy.ndimage import gaussian_filter1d

    x = np.arange(-50, 120)
    d = np.arange(-10.0, 11.0, 0.1)
    z = ORIGIN + AXIS * (x[:, None] - 1j * d)
    luma = so.colour_parts(so.ortho_bilinear(photo, z.real, z.imag))[0]
    smooth = gaussian_filter1d(luma, 2.0, axis=0)
    z0 = (walk.east + 1j * walk.north - ORIGIN) / AXIS
    nr = 1j * (walk.te + 1j * walk.tn) / AXIS
    s = np.arange(len(z0))
    s = np.where(s > len(z0) // 2, s - len(z0), s)
    for side, sign, window, blend, correction in (
        ("left", 1, (-9, -6), (-109, -67, 183, 217), 0.35),
        ("right", -1, (8, 10), (-157, -135, 130, 185), -0.45),
    ):
        mask = (d >= window[0]) & (d < window[1])
        pos = d[mask][np.argmax(sign * smooth[:, mask], axis=1)]
        good = (abs(pos - np.median(pos)) < 0.6) & ((x < -5) | (x > 30))
        slope, offset = np.polyfit(x[good], pos[good] + correction, 1)
        active = (s > blend[0]) & (s < blend[-1])
        fit = (
            sign
            * (-offset - slope * z0.real[active] - z0.imag[active])
            / (nr.imag[active] + slope * nr.real[active])
        )
        if side == "right":
            # Transition from the final corner via the pale dividing stripe.
            # Fit the stripe in the straight's frame and intersect the normals.
            sx = np.array([-149, -142, -135, -125, -115, -105, -95, -85, -76, -65])
            sy = np.array(
                [
                    44.0,
                    35.7,
                    29.0,
                    22.0,
                    17.0,
                    13.45,
                    11.15,
                    9.2,
                    *np.polyval([slope, offset], sx[-2:]),
                ]
            )
            arc = CubicSpline(sx, sy, bc_type="natural")
            pos = z0[active]
            normal = nr[active]
            before = pos.real < -72
            # Newton steps solve for distance from the walk along each normal.
            fit[before] = 7
            for _ in range(5):
                z1 = (pos - normal * fit)[before]
                fit[before] += (z1.imag + arc(z1.real)) / (
                    normal[before].imag + arc(z1.real, 1) * normal[before].real
                )

        w = np.interp(s, blend, [0.0, 1.0, 1.0, 0.0])
        w = w**2 * (3 - 2 * w)
        edge = getattr(walk, side)
        edge[active] += w[active] * (fit - edge[active])
        getattr(walk, side + "_raw")[w > 0] = np.nan


def _observe(
    photo: sv.Ortho, line: survey_line.SmoothLine, prior: np.ndarray, penalty: float
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    from scipy.ndimage import gaussian_filter1d

    # In places only a faint white stripe precedes a much brighter barrier.
    # Sample a central 3 m strip for the local road colour. Saturate
    # deviations in both brightness and chroma, then pool along the road
    # to keep alternating kerb colours from cancelling one another.
    offsets = np.arange(-11.0, 11.01, sd.BIN_M)
    z = line.x[:, None] + 1j * line.y[:, None] + 1j * np.exp(1j * line.heading[:, None]) * offsets
    y, a, b = so.colour_parts(so.ortho_bilinear(photo, z.real, z.imag))

    def diff(c: np.ndarray) -> np.ndarray:
        return np.asarray(c - np.median(c[:, abs(offsets) <= 1.5], axis=1, keepdims=True))

    chroma = np.hypot(diff(a), diff(b))
    light = diff(y)
    contrast = np.maximum(np.abs(light) / 30, chroma / 16)
    departure = gaussian_filter1d(np.clip(contrast, 0, 1.3), 2.0, axis=0, mode="wrap")

    def side(name: str, sign: int) -> tuple[np.ndarray, np.ndarray]:
        # Prefer a rise across 1 m whose inboard side is still asphalt.
        # At this resolution the rising gradient precedes the stripe.
        # Move one quarter-metre bin towards the bright band.
        mask = departure[:, ::sign]
        rise = np.roll(mask, -2, axis=1) - np.roll(mask, 2, axis=1)
        score = rise - 0.5 * np.roll(mask, 5, axis=1)
        score[:, (offsets < 1.5) | (offsets > 9.5)] = -np.inf
        idx = np.argmax(score - penalty * (offsets + sd.BIN_M - prior[:, None] / 2) ** 2, axis=1)
        weight = np.clip((score[np.arange(len(idx)), idx] - 0.08) / 0.6, 0, 1)
        for a0, b0 in BRIDGE[name]:
            weight[a0:b0] = 0
        return offsets[idx] + sd.BIN_M, weight

    return *side("left", 1), *side("right", -1)


def trace_edges(photo: sv.Ortho, east: np.ndarray, north: np.ndarray) -> sv.Walk:
    from scipy.ndimage import gaussian_filter1d

    # Two readings on successive sets of normals. The photo suggests
    # wider pavement on the front straight and around both hairpins.
    # Use that rough width as a weak prior, especially across gaps.
    line = sd._guide(photo, east, north, 10.5)
    stations, widths = np.asarray(WIDTH_PRIOR).T
    for penalty, mu in ((0.045, 140), (0.10, 1400)):
        prior = np.interp(line.s, stations, widths)
        left, wl, right, wr = _observe(photo, line, prior, penalty)
        weight = wl * wr
        width = survey_line.trend_filter(
            (weight * (left + right) + 0.3 * prior) / (weight + 0.3),
            order=2,
            mu=70,
            closed=True,
            weights=weight + 0.3,
            eps=1e-6,
        )
        width = gaussian_filter1d(width, 5.0, mode="wrap")
        # A single edge can locate the middle, but it takes a pair to
        # measure width. Penalise changes of taper and of curvature rate
        # separately so a gradual widening need not kink the centre line.
        shift = (wl * (left - width / 2) - wr * (right - width / 2)) / (wl + wr + 0.05)
        old = line
        line = survey_line.fit_line(
            old.x - np.sin(old.heading) * shift,
            old.y + np.cos(old.heading) * shift,
            weights=0.01 + wl + wr,
            order=2,
            mu=mu,
            k0=0.004,
        )
    s, displacement = sv.project_closed(line.x, line.y, old.x, old.y)

    def transfer(values: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(line.s, s, values, period=line.length_m))

    half = transfer(width) / 2
    bridges = [
        sv.Bridge(side, start, stop, "photo gap")
        for side, intervals in BRIDGE.items()
        for start, stop in intervals
    ]
    walk = sv.Walk(
        line.x,
        line.y,
        np.cos(line.heading),
        np.sin(line.heading),
        np.where(transfer(wl) >= 0.5, transfer(left + displacement), np.nan),
        np.where(transfer(wr) >= 0.5, transfer(right - displacement), np.nan),
        half.copy(),
        half.copy(),
        bridges,
        0.5,
        (0.0, 0.0),
    )

    sd._straight_edges(walk, -780, -327)
    _front_straight(photo, walk)
    return walk


def _profiles(result: sv.Survey) -> None:
    c = result.columns
    z = c["z_section_m"]
    cs = c["cross_slope"]
    if not np.isfinite(z).all() or not np.isfinite(cs).all():
        raise ValueError("Incomplete Tsukuba road elevation coverage")
    # A 5 m DEM pixel contributes to several sections. Smooth both
    # profiles more strongly than with independent metre samples.
    prof = survey_line.fit_profile(z, cs, c["s_m"][1], closed=True, z_mu=65, cs_mu=2)
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )


def build_survey(root: Path, seed: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    east, north, ge, gn = seed_line(seed)
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = trace_edges(photo, east, north)
    dem = GsiSurface(root, fetch=fetch)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False)
    _profiles(result)
    cols = result.columns
    weak_s, _ = sv.project_closed(cols["x_m"], cols["y_m"], walk.east, walk.north)
    for side in ("left", "right"):
        weak = ~np.isfinite(getattr(walk, f"{side}_raw"))
        weak_on_line = (
            np.interp(cols["s_m"], weak_s, weak.astype(float), period=result.length_m) >= 0.5
        )
        cols[f"{side}_edge_weak"] = (weak_on_line | cols[f"{side}_bridged"].astype(bool)).astype(
            int
        )
    return result, photo


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = dict(so.TABLE_COLUMNS)
    columns.update(
        {
            "x_m": ("reference line, easting, JGD2011 plane rectangular IX (EPSG:6677), m", 6),
            "y_m": ("reference line, northing, EPSG:6677, m", 6),
            "width_m": ("width between the modeled inner edges of the markings or verges, m", 3),
            "z_m": ("reference height on GSI DEM5A datum, m, smoothed from z_section_m", 5),
            "z_section_m": (
                "height at offset zero of the DEM5A cross-section with a 1 m margin, m",
                4,
            ),
            "cross_slope": (
                "rise per metre left on DEM5A cross-sections",
                5,
            ),
            "cross_rms_m": (
                "rms of DEM5A heights about the section plane, m",
                4,
            ),
            "left_line_m": ("empty: painted widths are unresolved in the photo", 3),
            "left_kerb_m": ("empty: kerb extents are unresolved in the photo", 3),
            "right_kerb_m": ("empty, as left_kerb_m", 3),
            "left_uncertain_m": ("empty: no numerical uncertainty assigned. See left_edge_weak", 2),
            "right_uncertain_m": (
                "empty: no numerical uncertainty assigned. See right_edge_weak",
                2,
            ),
            "left_edge_weak": (
                "1 where photo evidence is weak, interpolated or locally fitted",
                0,
            ),
            "right_edge_weak": (
                "1 where photo evidence is weak, interpolated or locally fitted",
                0,
            ),
        }
    )
    header = [
        "Tsukuba Circuit (筑波サーキット), Course 2000, car layout.",
        *sv.table_conventions(
            survey,
            precision="Positions use a 0.5 m raster of the May 2021 GSI seamless photo at zoom 18. "
            "Heights use GSI DEM5A (5 m source grid). Numerical precision supports "
            "interpolation and differentiation. Absolute accuracy has not been independently measured.",
        ),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "The car course passes the motorcycle diversion along the blue island. The pit mouths, junction and interruptions in contrast are bridged and flagged.",
        "The table follows the main racing loop through the junctions. It omits pit lane, "
        "shortcut, blend and kerb geometry. Nominal display limits add the shared 0.26 m paint "
        "allowance. All are assumed. Kerb heights, paint widths and residuals are unavailable.",
        "The repository B2 line supplies the initial search path and the station origin "
        "at its approximate timing gate. The station origin is independent of painted lines.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_tsukuba.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/tsukuba")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/tsukuba_2000.csv")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--overview", type=Path)
    args = parser.parse_args()
    survey, photo = build_survey(
        args.cache, repo / "data/lapsim/tracks/tsukuba_2000.json", fetch=not args.offline
    )
    print(write_table(survey, args.out))
    if args.overview:
        sv.draw_overview(
            survey,
            photo,
            args.overview,
            title="Tsukuba Circuit — GSI seamless aerial imagery, May 2021",
            axes=("easting, EPSG:6677 (m)", "northing (m)"),
        )


if __name__ == "__main__":
    main()
