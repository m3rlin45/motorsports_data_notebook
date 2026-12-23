"""Suzuka Circuit full car course from GSI photos, DEM5A and logged elevations."""

from __future__ import annotations

import json
from functools import partial
from pathlib import Path

import numpy as np

from . import survey as sv
from . import survey_kerbs
from . import survey_line
from . import survey_okayama as so
from . import survey_sodegaura as sd

PLANE = (36.0, 136.0)  # EPSG:6674
ATTRIBUTION = sd.ATTRIBUTION
PHOTO_MARGIN_M = sd.PHOTO_MARGIN_M


def seed_line(seed_path: Path) -> tuple[np.ndarray, np.ndarray, float, float]:
    return sd.seed_line(seed_path, plane=PLANE)


def ortho_mosaic(
    root: Path,
    east: np.ndarray,
    north: np.ndarray,
    *,
    fetch: bool = True,
    margin_m: float = PHOTO_MARGIN_M,
) -> sv.Ortho:
    return sd.ortho_mosaic(root, east, north, fetch=fetch, margin_m=margin_m, plane=PLANE)


BRIDGE = {
    "left": (
        (30, 43),
        (311, 324),
        (601, 611),
        (2534, 2592),
        (5330, 5350),
        (5390, 5410),
        (5475, 5496),
    ),
    "right": (
        (30, 43),
        (311, 324),
        (360, 513),
        (618, 643),
        (1864, 1897),
        (1977, 2008),
        (2098, 2148),
        (2534, 2592),
        (3174, 3197),
        (3234, 3278),
        (4382, 4412),
        (4550, 4600),
        (5330, 5350),
        (5370, 5392),
        (5550, 5620),
        (5680, 5790),
    ),
}


_observe = partial(sd.observe_contrast, light_scale=45, chroma_scale=25, reach_m=8, spans=BRIDGE)


def trace_edges(photo: sv.Ortho, east: np.ndarray, north: np.ndarray) -> sv.Walk:
    walk = sd.trace_contrast(
        photo,
        east,
        north,
        _observe,
        BRIDGE,
        guide_width_m=10.0,
        passes=((0.035, 120), (0.08, 2200)),
        width_prior=(
            [595, 715, 2875, 2920, 2980, 3060, 5510, 5730],
            [12.6, 9.4, 9.4, 12, 12, 9.4, 9.4, 12.6],
        ),
        ordered=True,
    )
    for start, stop in ((-60, 645), (915, 1075), (2482, 2744), (-1310, -858)):
        sd._straight_edges(walk, start, stop)
    return walk


def _profiles(result: sv.Survey, seed: Path) -> None:
    c = result.columns
    east, north, *_ = seed_line(seed)
    s, _ = sv.project_closed(east, north, c["x_m"], c["y_m"], ordered=True)
    b2 = json.loads(seed.read_text(encoding="utf-8"))
    chord = np.r_[0.0, np.cumsum(np.hypot(np.diff(east), np.diff(north)))]
    chord = np.r_[chord, chord[-1] + np.hypot(east[-1] - east[0], north[-1] - north[0])]
    s = np.interp(s, chord, np.arange(len(east) + 1) * b2["ds_m"])
    gps = np.interp(s, np.arange(len(east)) * b2["ds_m"], b2["alt_m"], period=b2["length_m"])
    z = c["z_section_m"]
    cs = c["cross_slope"]
    raised = np.zeros(len(s), bool)
    # B2 intervals where the bare-earth DEM follows a lower road or
    # underpass. Retain the GPS profile shape, tying its vertical datum
    # independently at each end to the adjacent six metres of road.
    for a, b in [(338, 370), (1969, 2018), (4849, 4921), (5279, 5326)]:
        mask = (s >= a) & (s <= b)
        raised |= mask
        before = (s >= a - 6) & (s < a)
        after = (s > b) & (s <= b + 6)
        z[mask] = gps[mask] + np.interp(
            s[mask], [a, b], [np.median((z - gps)[before]), np.median((z - gps)[after])]
        )
    c["raised"] = raised.astype(int)
    if not np.isfinite(z).all() or not np.isfinite(cs[~raised]).all():
        raise ValueError("Incomplete Suzuka road elevation coverage")
    cs[raised] = np.interp(c["s_m"][raised], c["s_m"][~raised], cs[~raised])
    c["cross_rms_m"][raised] = np.nan
    prof = survey_line.fit_profile(z, cs, c["s_m"][1], closed=True, z_mu=65, cs_mu=2)
    c.update(
        z_m=prof.z,
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )


def _paint_chord(
    photo: sv.Ortho, edge: np.ndarray, normal: np.ndarray, visible: np.ndarray
) -> np.ndarray:
    """Fit the inboard half-contrast crossing and return offsets from the old edge."""
    if visible.sum() < 2:
        raise ValueError("Incomplete Suzuka front straight stripe coverage")
    offsets = np.linspace(-4.15, 2.0, 124)
    points = edge[visible, None] + normal[visible, None] * offsets
    light = so.colour_parts(so.ortho_bilinear(photo, points.real, points.imag))[0]
    rows = np.arange(len(light))
    peak_bin = np.argmax(np.where(offsets >= -2, light, -np.inf), axis=1)
    peak = light[rows, peak_bin]
    asphalt = np.median(light[:, (offsets > -4.1) & (offsets < -2.1)], axis=1)
    half = (asphalt + peak) / 2
    bins = np.arange(len(offsets))
    below = (light < half[:, None]) & (bins < peak_bin[:, None])
    inner = np.maximum(0, np.where(below, bins, -1).max(axis=1))
    rise = light[rows, inner + 1] - light[rows, inner]
    fraction = (half - light[rows, inner]) / np.where(rise > 0, rise, 1)
    crossing = offsets[inner] + (offsets[inner + 1] - offsets[inner]) * np.clip(fraction, 0, 1)
    valid = (
        (peak - asphalt > 10)
        & (offsets[peak_bin] > -1.925)
        & (offsets[peak_bin] < 1.925)
        & below.any(axis=1)
        & (crossing > offsets[peak_bin] - 1.1)
        & (crossing < offsets[peak_bin])
    )

    middle = np.flatnonzero(visible)[len(rows) // 2]
    rotation = -1j * normal[middle]
    base = (edge - edge[middle]) / rotation
    outward = normal / rotation
    measured = base[visible] + outward[visible] * crossing
    keep = valid.copy()
    for tolerance in (1.0, 0.45, 0.31, 0.31):
        if keep.sum() < 0.75 * len(rows):
            raise ValueError("Incomplete Suzuka front straight stripe coverage")
        slope, intercept = np.polyfit(measured.real[keep], measured.imag[keep], 1)
        correction = (slope * base.real + intercept - base.imag) / (
            outward.imag - slope * outward.real
        )
        keep = valid & (abs(crossing - correction[visible]) < tolerance)
    if (
        keep.sum() < 0.75 * len(rows)
        or np.sqrt(np.mean((crossing[keep] - correction[visible][keep]) ** 2)) > 0.15
    ):
        raise ValueError("Inconsistent Suzuka front straight stripe")
    return np.asarray(correction)


def _refine_front_straight(photo: sv.Ortho, survey: sv.Survey) -> None:
    """Adjust the left stripe through the gate and on the approach to Turn 1."""
    from scipy.interpolate import BPoly

    c = survey.columns
    station = c["s_m"]
    signed = np.where(station > survey.length_m / 2, station - survey.length_m, station)
    idx = np.flatnonzero((signed > -65) & (signed < 654))
    idx = idx[np.argsort(signed[idx])]
    s = signed[idx]
    edge = c["left_x_m"][idx] + 1j * c["left_y_m"][idx]
    normal = 1j * np.exp(1j * c["heading_rad"][idx])

    def fit(start: float, end: float, gaps: tuple[tuple[int, int], ...] = ()) -> np.ndarray:
        visible = (s >= start) & (s <= end)
        for a, b in gaps:
            visible &= (s < a) | (s > b)
        return _paint_chord(photo, edge, normal, visible)

    def blend(start: float, end: float) -> np.ndarray:
        t = np.clip((s - start) / (end - start), 0, 1)
        return t**3 * (10 + t * (-15 + 6 * t))

    gate = fit(-35, 335, ((30, 43), (311, 324)))
    approach = fit(360, 620, ((601, 611),))
    connector = fit(325, 375)
    correction = gate + blend(303, 333) * (connector - gate)
    correction += blend(367, 397) * (approach - correction)

    step = survey.length_m / len(station)
    for outer, inner in ((-65, -41), (654, 629)):
        direction = np.sign(inner - outer)
        distance = direction * (s - outer)
        j = int(np.argmin(abs(s - inner)))
        before, middle, after = correction[j - 1 : j + 2]
        slope = direction * (after - before) / (2 * step)
        curvature = (after - 2 * middle + before) / step**2
        taper = BPoly.from_derivatives([0, distance[j]], [[0, 0, 0], [middle, slope, curvature]])
        part = distance < distance[j]
        correction[part] = taper(distance[part])

    corrected_edge = edge + normal * correction
    c["left_x_m"][idx] = corrected_edge.real
    c["left_y_m"][idx] = corrected_edge.imag
    for key in ("left_m", "left_limit_m", "width_m", "width_lines_m"):
        c[key][idx] += correction
    c["centre_m"][idx] += correction / 2
    survey.meta["line"]["centre_rms_m"] = float(np.sqrt(np.mean(c["centre_m"] ** 2)))
    c["left_edge_weak"][idx] = 1


def build_survey(root: Path, seed: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    east, north, ge, gn = seed_line(seed)
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = trace_edges(photo, east, north)
    dem = sd.Dem5aSurface(root, PLANE, fetch=fetch)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False, ordered=True)
    _profiles(result, seed)
    sd.flag_weak_edges(result, walk, ordered=True)
    _refine_front_straight(photo, result)
    survey_kerbs.read_kerbs(result, photo, "suzuka")
    return result, photo


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = {
        **so.TABLE_COLUMNS,
        "raised": ("1 for road height inferred above lower terrain, including approaches", 0),
        "x_m": ("reference line, easting, JGD2011 plane rectangular VI (EPSG:6674), m", 6),
        "y_m": ("reference line, northing, EPSG:6674, m", 6),
        "heading_rad": (
            "heading, rad counter-clockwise from east, unwrapped with zero net turn",
            9,
        ),
        "width_m": ("width between the modeled inner edges of the markings or verges, m", 3),
        "z_m": ("reference height on GSI DEM5A datum, m, smoothed from z_section_m", 5),
        "z_section_m": (
            "height at offset zero of the DEM5A cross-section with a 1 m margin, m, or GPS-based estimate where raised",
            4,
        ),
        "cross_slope": (
            "rise per metre left on DEM5A cross-sections, interpolated where raised",
            5,
        ),
        "cross_rms_m": ("rms of DEM5A heights about the section plane, m, empty where raised", 4),
        **sd.PHOTO_COLUMNS,
    }
    header = [
        "Suzuka Circuit (鈴鹿サーキット), full course.",
        *sv.table_conventions(
            survey,
            direction="figure eight, lower crossing first",
            precision=sd.precision_line("October-December 2023", "DEM5A", 5),
        ),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "Four straights are fitted through visible sections. On the left of the front straight, "
        "local chords follow the inside of the paint through the gate and before Turn 1. "
        "The hidden edges below the "
        "overpass, pit mouths, shortcuts and interruptions in contrast are bridged and flagged.",
        "GPS supplies the height profile over four lower roads or terrain cuts. Each end is "
        "leveled to the adjoining DEM5A road. The figure-eight crossing has two stations "
        "at the same plan position. Use lap order to distinguish the lower and upper roads.",
        survey_kerbs.HEADER,
        "The repository B2 line supplies the initial search path and the station origin "
        "at its approximate timing gate. The station origin is independent of painted lines.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_suzuka.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    sd.build_command(
        __doc__,
        build_survey,
        write_table,
        "suzuka",
        "suzuka_full",
        "Suzuka Circuit — GSI seamless aerial imagery, October-December 2023",
        epsg=6674,
    )


if __name__ == "__main__":
    main()
