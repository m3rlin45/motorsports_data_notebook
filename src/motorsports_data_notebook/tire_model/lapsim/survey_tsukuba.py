"""Tsukuba Circuit Course 2000 car layout from GSI photos and DEM5A."""

from __future__ import annotations

from functools import partial
from pathlib import Path

import numpy as np

from . import survey as sv
from . import survey_kerbs
from . import survey_line
from . import survey_okayama as so
from . import survey_sodegaura as sd

PLANE = sd.PLANE
ATTRIBUTION = sd.ATTRIBUTION
ortho_mosaic = sd.ortho_mosaic
seed_line = sd.seed_line


ORIGIN = 7753.93 + 16655.55j
AXIS = np.exp(1j * np.angle(0.22239 + 0.97496j))

BRIDGE = {
    "left": (
        (0, 11),
        (895, 914),
        (1655, 1770),
    ),
    "right": ((0, 11), (123, 198), (895, 914), (916, 1032), (1690, 1770), (1960, 2035)),
}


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


_observe = partial(sd.observe_contrast, light_scale=30, chroma_scale=16, reach_m=9.5, spans=BRIDGE)


def trace_edges(photo: sv.Ortho, east: np.ndarray, north: np.ndarray) -> sv.Walk:
    walk = sd.trace_contrast(
        photo,
        east,
        north,
        _observe,
        BRIDGE,
        guide_width_m=10.5,
        passes=((0.045, 140), (0.10, 1400)),
        width_prior=tuple(np.asarray(WIDTH_PRIOR).T),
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
    dem = sd.Dem5aSurface(root, fetch=fetch)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False)
    _profiles(result)
    sd.flag_weak_edges(result, walk)
    survey_kerbs.read_kerbs(result, photo, "tsukuba")
    return result, photo


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = {
        **so.TABLE_COLUMNS,
        "x_m": ("reference line, easting, JGD2011 plane rectangular IX (EPSG:6677), m", 6),
        "y_m": ("reference line, northing, EPSG:6677, m", 6),
        "width_m": ("width between the modeled inner edges of the markings or verges, m", 3),
        "z_m": ("reference height on GSI DEM5A datum, m, smoothed from z_section_m", 5),
        "z_section_m": ("height at offset zero of the DEM5A cross-section with a 1 m margin, m", 4),
        "cross_slope": ("rise per metre left on DEM5A cross-sections", 5),
        "cross_rms_m": ("rms of DEM5A heights about the section plane, m", 4),
        **sd.PHOTO_COLUMNS,
        "left_uncertain_m": ("empty: no numerical uncertainty assigned. See left_edge_weak", 2),
        "right_uncertain_m": ("empty: no numerical uncertainty assigned. See right_edge_weak", 2),
    }
    header = [
        "Tsukuba Circuit (筑波サーキット), Course 2000, car layout.",
        *sv.table_conventions(survey, precision=sd.precision_line("May 2021", "DEM5A", 5)),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "The car course passes the motorcycle diversion along the blue island. The pit mouths, junction and interruptions in contrast are bridged and flagged.",
        survey_kerbs.TSUKUBA_HEADER,
        "The repository B2 line supplies the initial search path and the station origin "
        "at its approximate timing gate. The station origin is independent of painted lines.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_tsukuba.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    sd.build_command(
        __doc__,
        build_survey,
        write_table,
        "tsukuba",
        "tsukuba_2000",
        "Tsukuba Circuit — GSI seamless aerial imagery, May 2021",
    )


if __name__ == "__main__":
    main()
