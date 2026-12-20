"""Mobility Resort Motegi's road course from GSI imagery and DEM5A elevations."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_line
from . import survey_okayama as so
from . import survey_sodegaura as ss
from .dem import GsiDem
from .survey_sodegaura import ATTRIBUTION as ATTRIBUTION
from .survey_sodegaura import PLANE as PLANE
from .survey_sodegaura import ortho_mosaic as ortho_mosaic


class GsiSurface:
    """Bilinear DEM5A in plane IX. DEM1A has only tiny patches at this site."""

    def __init__(self, root: Path, *, fetch: bool = True) -> None:
        self.tiles = GsiDem(root / "gsi", fetch=fetch)

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        lat, lon = sv.jpc_to_latlon(east, north, PLANE)
        return self.tiles._sample("dem5a", 15, lat.ravel(), lon.ravel()).reshape(lat.shape)


# Metres along the initial photo fit. The oval passes over the road twice.
# Also exclude gantries, paved connections and the aprons of the two pits
# (main straight and the eastern short course) from their respective edges.
OVAL = ((1740, 1837), (4118, 4186))
BRIDGE = {
    "left": (*OVAL, (13, 24), (982, 1033), (3476, 3492), (3810, 3860)),
    "right": (
        *OVAL,
        (13, 24),
        (68, 186),
        (886, 916),
        (972, 1052),
        (2955, 3080),
        (3360, 3610),
        (4185, 4222),
        (4315, 4382),
    ),
}

# Final survey stations on the left before the pit entry, opposite its mouth.
_PIT_APPROACH_LEFT_M = (4256.0, 4344.0)


def _turn_three_exit(photo: sv.Ortho, walk: sv.Walk) -> None:
    """At T3–4 several parallel bands of paint border the gravel on the right.

    Find the bright course-side stripe within the asphalt apron and the
    fainter line opposite. Re-centre on that pair, retaining the width
    carried through the access road from the two unambiguous turns.
    """
    from scipy.ndimage import gaussian_filter1d

    idx = np.arange(948, 1060)
    z = walk.east[idx] + 1j * walk.north[idx]
    normal = -walk.tn[idx] + 1j * walk.te[idx]

    def stripe(start: float, stop: float) -> np.ndarray:
        offsets = np.arange(start, stop, ss.BIN_M)
        points = z[:, None] + normal[:, None] * offsets
        y = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
        return np.asarray(offsets[gaussian_filter1d(y, 1, axis=0).argmax(axis=1)])

    shift = (stripe(-7.5, -1.0) + stripe(4.0, 11.0)) / 2
    fade = np.clip(np.minimum(idx - idx[0], idx[-1] - idx) / 22, 0, 1)
    delta = gaussian_filter1d(shift, 5) * fade**2 * (3 - 2 * fade)
    walk.left[idx] += delta
    walk.right[idx] -= delta
    walk.left_raw[idx] = walk.right_raw[idx] = np.nan


def _second_underpass(photo: sv.Ortho, walk: sv.Walk) -> None:
    """Constrain the straight below the oval from both visible approaches.

    The approach and departure markings lie on the same chord. The first
    walk can bow towards the B2 racing line under the bridge, so sample
    both stripes at distances from that chord. Convert the
    inboard half-contrast positions back to offsets for the straight fit.
    """
    z = walk.east + 1j * walk.north
    direction = z[-566] - z[-735]
    direction /= abs(direction)
    idx = np.r_[-735:-686, -606:-566]
    t = walk.te[idx] + 1j * walk.tn[idx]
    lateral = ((z[idx] - z[-735]) / direction).imag
    d = np.arange(3, 7.51, ss.BIN_M)
    for sign, raw in ((1, walk.left_raw), (-1, walk.right_raw)):
        distances = (d - sign * lateral[:, None]) / (t / direction).real[:, None]
        points = z[idx, None] + sign * 1j * t[:, None] * distances
        y = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
        asphalt = np.median(y[:, :5], axis=1)
        peak = y.max(axis=1)
        edge = (y >= ((peak + asphalt) / 2)[:, None]).argmax(axis=1)
        valid = (peak - asphalt > 10) & (d[edge] >= 4.75) & (d[edge] <= 6.5)
        if not all(np.any(valid & approach) for approach in (idx < -700, idx >= -606)):
            raise ValueError("Cannot locate both approaches to the second oval crossing")
        raw[idx] = np.where(valid, distances[np.arange(len(idx)), edge] - ss.BIN_M / 2, np.nan)
    ss._straight_edges(walk, -748, -558)


def _pit_approach_left(photo: sv.Ortho, survey: sv.Survey) -> np.ndarray:
    """Fit the left boundary stripe and return the affected station indices."""
    c = survey.columns
    s = c["s_m"]
    start, stop = _PIT_APPROACH_LEFT_M
    idx = np.flatnonzero((s > start) & (s < stop))
    z = c["x_m"][idx] + 1j * c["y_m"][idx]
    t = np.exp(1j * c["heading_rad"][idx])
    left = c["left_m"][idx]

    # Read the paint independently of the width fit. The stripe stays straight
    # here while the opposite edge curves away towards the pit entry.
    sample = (s[idx] >= 4280) & (s[idx] <= 4330)
    if sample.sum() < 2:
        raise ValueError("Missing Motegi pit approach reference stations")
    d = np.arange(-3.5, 3.01, ss.BIN_M / 2)
    points = z[sample, None] + 1j * t[sample, None] * (left[sample, None] + d)
    y = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    asphalt = np.median(y[:, d < -1.5], axis=1)
    peak = np.max(y, axis=1)
    half = (asphalt + peak) / 2
    cross = (y >= half[:, None]).argmax(axis=1)
    valid = (peak - asphalt > 10) & (d[cross] > -0.75)
    if valid.sum() < 0.75 * len(y):
        raise ValueError("Cannot locate the left boundary stripe approaching Motegi pit entry")
    # Interpolate the inboard half-contrast crossing between adjacent samples.
    rows = np.flatnonzero(valid)
    j = cross[rows]
    inner, outer = y[rows, j - 1], y[rows, j]
    edge = d[j - 1] + (d[j] - d[j - 1]) * (half[rows] - inner) / (outer - inner)
    measured = z[sample][rows] + 1j * t[sample][rows] * (left[sample][rows] + edge)

    # Fit in a local frame and intersect the resulting chord with each normal.
    mid = len(idx) // 2
    local = (measured - z[mid]) / t[mid]
    slope, offset = np.polyfit(local.real, local.imag, 1)
    if np.sqrt(np.mean((local.imag - (slope * local.real + offset)) ** 2)) > 0.15:
        raise ValueError("Inconsistent left boundary stripe approaching Motegi pit entry")
    normal = 1j * t / t[mid]
    reference = (z - z[mid]) / t[mid]
    fit = (slope * reference.real + offset - reference.imag) / (normal.imag - slope * normal.real)
    # A quintic taper matches the trace's slope and curvature at both ends.
    fade = np.clip(np.minimum(s[idx] - start, stop - s[idx]) / 16, 0, 1)
    delta = (fit - left) * (fade**3 * (10 + fade * (-15 + 6 * fade)))
    corrected = left + delta
    edge_xy = z + 1j * t * corrected
    c["left_m"][idx] = corrected
    c["left_x_m"][idx] = edge_xy.real
    c["left_y_m"][idx] = edge_xy.imag
    c["width_m"][idx] = c["width_lines_m"][idx] = corrected + c["right_m"][idx]
    c["centre_m"][idx] += delta / 2
    survey.meta["line"]["centre_rms_m"] = float(np.sqrt(np.mean(c["centre_m"] ** 2)))
    c["left_limit_m"][idx] = corrected + c["left_paint_m"][idx]
    return idx


def _road_profiles(c: dict[str, np.ndarray]) -> None:
    """Preserve raw DEM sections but bridge both underpasses in the fitted surface."""
    # DEM5A has just two to three source samples across the course. At
    # the oval the grid gives spurious banking and a terrace in the
    # downhill grade. Extend the adjoining trends through these gaps.
    s = c["s_m"]
    hidden = ((s >= 1730) & (s <= 1845)) | ((s >= 4105) & (s <= 4190))
    prof = survey_line.fit_profile(
        c["z_section_m"],
        c["cross_slope"],
        float(s[1]),
        closed=True,
        weights=~hidden,
        z_mu=20,
        cs_mu=2,
    )
    c.update(
        z_m=prof.z,
        height_interpolated=hidden.astype(int),
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )


def build_survey(root: Path, seed: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    east, north, ge, gn = ss.seed_line(seed)
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = ss.trace_edges(photo, east, north, nominal_width_m=14, bridge_spans=BRIDGE)
    _turn_three_exit(photo, walk)
    _second_underpass(photo, walk)
    # Signed walk distances from the timing gate, negative in the second half.
    for start, stop in (
        (-345, 238),
        (396, 925),
        (1136, 1630),
        (1698, 1885),
        (-2010, -1645),
        (-1550, -792),
    ):
        ss._straight_edges(walk, start, stop)
    dem = GsiSurface(root, fetch=fetch)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False)
    pit_approach_left = _pit_approach_left(photo, result)
    _road_profiles(result.columns)
    if not all(
        np.isfinite(result.columns[key]).all()
        for key in ("z_m", "bank_rad", "z_section_m", "cross_slope")
    ):
        raise ValueError("The GSI DEM5A coverage is incomplete along the circuit")
    cols = result.columns
    weak_s, _ = sv.project_closed(cols["x_m"], cols["y_m"], walk.east, walk.north)
    order = np.argsort(weak_s)
    for side in ("left", "right"):
        weak = ~np.isfinite(getattr(walk, f"{side}_raw"))
        weak_on_line = (
            np.interp(cols["s_m"], weak_s[order], weak[order].astype(float), period=result.length_m)
            >= 0.5
        )
        if side == "left":
            weak_on_line[pit_approach_left] = True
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
            "height_interpolated": ("1 where height and bank bridge the oval underpasses", 0),
            "z_m": (
                "road height on the reference line in GSI DEM5A, piecewise parabolic fit, m",
                5,
            ),
            "z_section_m": ("intercept of a plane fitted to each GSI DEM5A cross-section, m", 5),
            "cross_rms_m": ("rms residual of DEM5A samples about that plane, m", 4),
            "left_line_m": ("empty: painted widths are unresolved in the photo", 3),
            "left_kerb_m": ("empty: kerb extents are unresolved in the photo", 3),
            "right_kerb_m": ("empty, as left_kerb_m", 3),
            "left_uncertain_m": ("empty: no numerical uncertainty assigned; see left_edge_weak", 2),
            "right_uncertain_m": (
                "empty: no numerical uncertainty assigned; see right_edge_weak",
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
        "Mobility Resort Motegi, full road course.",
        *sv.table_conventions(
            survey,
            precision="Positions use a 0.5 m raster of the May to July 2022 GSI seamless photo at zoom 18. "
            "Heights use GSI DEM5A (5 m source grid). Numerical precision supports "
            "interpolation and differentiation. Absolute accuracy has not been independently measured.",
        ),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "Seven straights are fitted through visible sections. At turns 3–4 the fit uses the inner stripe beside the runoff. Both oval crossings, "
        "shortcuts and interruptions in contrast are bridged and flagged.",
        "At the pit approach the left edge follows a straight fit to the inboard side of "
        "the boundary stripe, blended into the traced edge from 4256 to 4344 m.",
        "The fitted height and bank interpolate beneath the oval at 1730–1845 and 4105–4190 m. Raw DEM sections there are unreliable. Bank is approximate throughout given the coarse grid.",
        "The table follows the main racing loop through the junctions. It omits pit lane, "
        "shortcut, blend and kerb geometry. Nominal display limits add the shared 0.26 m paint "
        "allowance; all are assumed. Kerb heights, paint widths and residuals are unavailable.",
        "The repository B2 line supplies the initial search path and the station origin "
        "at its timing gate. The survey does not assign a painted control line.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_motegi.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/motegi")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/motegi_full.csv")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--overview", type=Path)
    args = parser.parse_args()
    survey, photo = build_survey(
        args.cache, repo / "data/lapsim/tracks/motegi_full.json", fetch=not args.offline
    )
    print(write_table(survey, args.out))
    if args.overview:
        sv.draw_overview(
            survey,
            photo,
            args.overview,
            title="Mobility Resort Motegi — GSI seamless aerial imagery, May to July 2022",
            axes=("easting, EPSG:6677 (m)", "northing (m)"),
        )


if __name__ == "__main__":
    main()
