"""Autopolis International Racing Course from GSI photos and Forestry Agency LiDAR."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_kerbs, survey_line
from . import survey_okayama as so
from . import survey_sodegaura as sd
from .survey_autopolis_ground import GROUND_CREDIT, GroundSurface, fit_track_profile

PLANE = (33.0, 131.0)  # JGD2011 II (EPSG:6670)
PHOTO_DATE = "May 2021"
ATTRIBUTION = (
    "出典：国土地理院ウェブサイト (https://maps.gsi.go.jp/development/ichiran.html); "
    "地理院タイル（全国最新写真（シームレス））を加工して作成. " + GROUND_CREDIT
)

# Hand-picked search points from GSI's seamless photo, clockwise from the
# finish stripe in front of the tower. Follow the full course past the shortcut.
SEED = (
    (-2499.14, 4292),
    (-2294, 4158),
    (-2104, 4031),
    (-1938, 3921),
    (-1925, 3910),
    (-1918, 3890),
    (-1920, 3868),
    (-1928, 3853),
    (-1971, 3803),
    (-2005, 3769),
    (-2040, 3744),
    (-2085, 3722),
    (-2135, 3707),
    (-2365, 3642),
    (-2384, 3639),
    (-2402, 3644),
    (-2418, 3656),
    (-2427, 3676),
    (-2451, 3737),
    (-2465, 3757),
    (-2483, 3768),
    (-2501, 3772),
    (-2544, 3776),
    (-2559, 3774),
    (-2574, 3768),
    (-2586, 3757),
    (-2622, 3696),
    (-2636, 3685),
    (-2651, 3683),
    (-2665, 3687),
    (-2675, 3697),
    (-2679, 3711),
    (-2677, 3724),
    (-2656, 3769),
    (-2641, 3792),
    (-2619, 3811),
    (-2595, 3823),
    (-2532, 3848),
    (-2505, 3864),
    (-2487, 3882),
    (-2475, 3907),
    (-2469, 3936),
    (-2471, 3966),
    (-2481, 3992),
    (-2497, 4011),
    (-2519, 4026),
    (-2580, 4053),
    (-2620, 4076),
    (-2654, 4107),
    (-2682, 4144),
    (-2701, 4183),
    (-2714, 4227),
    (-2769, 4395),
    (-2779, 4411),
    (-2797, 4420),
    (-2814, 4416),
    (-2825, 4405),
    (-2830, 4390),
    (-2890, 3990),
    (-2895, 3971),
    (-2910, 3949),
    (-2934, 3936),
    (-2963, 3931),
    (-3042, 3920),
    (-3073, 3925),
    (-3098, 3938),
    (-3118, 3959),
    (-3128, 3980),
    (-3131, 4013),
    (-3125, 4040),
    (-3106, 4113),
    (-3106, 4142),
    (-3117, 4169),
    (-3150, 4199),
    (-3163, 4223),
    (-3166, 4246),
    (-3161, 4269),
    (-3146, 4291),
    (-3127, 4309),
    (-3105, 4315),
    (-3084, 4312),
    (-3067, 4302),
    (-3054, 4285),
    (-3038, 4274),
    (-3018, 4270),
    (-2954, 4266),
    (-2932, 4269),
    (-2914, 4280),
    (-2900, 4299),
    (-2890, 4321),
    (-2885, 4347),
    (-2877, 4447),
    (-2870, 4471),
    (-2855, 4493),
    (-2836, 4508),
    (-2815, 4517),
    (-2786, 4520),
    (-2761, 4515),
    (-2739, 4503),
    (-2721, 4485),
    (-2712, 4467),
    (-2703, 4438),
    (-2694, 4423),
    (-2676, 4409),
)


def seed_line() -> tuple[np.ndarray, np.ndarray, float, float]:
    east, north = np.asarray(SEED).T
    return east, north, *SEED[0]


# Occluded stripes at the gantries, pit mouths, glare in the southeast,
# the shortcut junction and the bridge crossing the course.
BRIDGE = {
    "left": (
        (0, 5),
        (260, 275),
        (392, 466),
        (777, 874),
        (3189, 3225),
        (3931, 3954),
        (4523, 4602),
        (-9, 0),
    ),
    "right": (
        (0, 5),
        (260, 275),
        (777, 874),
        (2612, 2643),
        (3189, 3225),
        (3931, 3954),
        (4351, 4395),
        (-9, 0),
    ),
}


def _edge(
    photo: sv.Ortho, line: survey_line.SmoothLine, side: str
) -> tuple[np.ndarray, np.ndarray]:
    from scipy.ndimage import gaussian_filter1d

    sign = 1 if side == "left" else -1
    d = np.arange(1.0, 13.0, 0.1)
    z = line.x[:, None] + 1j * line.y[:, None] + 1j * sign * np.exp(1j * line.heading[:, None]) * d
    grey = so.ortho_bilinear(photo, z.real, z.imag).mean(axis=2)
    grey = gaussian_filter1d(grey, 2, axis=0, mode="wrap")
    # Seek a rise near the nominal 12 m road (15 m on the straight).
    # Blur spreads a thin stripe about a metre across the raster, so use
    # its brightness peak minus half the assumed marking. For broad bands
    # (still bright 0.7 m farther out), take the rising edge itself.
    slope = np.roll(grey, -4, axis=1) - np.roll(grey, 4, axis=1)
    prior = np.interp(line.s, [640, 727, 4410, 4490], [7.5, 6, 6, 7.5])
    score = np.clip(slope, 0, 35) - 5 * (d + 0.4 - prior[:, None]) ** 2
    score[:, (d < 2.5) | (d > 10.5)] = -np.inf
    i = np.arange(len(line.x))
    k = score.argmax(axis=1)
    peak = k + grey[i[:, None], k[:, None] + np.arange(0, 12)].argmax(axis=1)
    base = grey[i, k - 10]
    contrast = grey[i, peak] - base
    broad = grey[i, peak + 7] > base + 0.6 * contrast
    edge = np.where(broad, d[k], d[peak] - sv.PAINT_DEFAULT_M / 2)
    weight = np.clip((contrast - 10) / 25, 0, 1)
    for start, stop in BRIDGE[side]:
        weight[np.arange(start, stop)] = 0
    return edge, weight


def _front_straight(photo: sv.Ortho, walk: sv.Walk) -> None:
    """Fit the local positions of the edge stripes across the two pit joins."""
    from scipy.ndimage import gaussian_filter1d

    # A single straight through the entire image misses both stripes by
    # about a metre near the finish. Measure relative to its long chord,
    # retaining slow changes in position. Exclude gantries, pit openings,
    # chevrons and grid boxes from the stripe search.
    z = walk.east + 1j * walk.north
    t = np.exp(1j * np.angle(z[630] - z[-155]))
    s = np.arange(-190, 673)
    mid = (z[-155] + z[630]) / 2
    along = s - (-155 + 630) / 2
    d = np.arange(5.0, 10.0, 0.1)
    fade = np.clip(np.minimum(s + 190, 673 - s) / 35, 0, 1)
    fade = fade**2 * (3 - 2 * fade)
    normal = (walk.te[s] + 1j * walk.tn[s]) / t
    for side, sign in (("left", 1), ("right", -1)):
        points = mid + t * (along[:, None] + 1j * sign * d)
        intensity = so.ortho_bilinear(photo, points.real, points.imag).mean(axis=2)
        level = gaussian_filter1d(intensity, 2, axis=0)
        # The pit wall forms a second, sometimes brighter band within 3 m.
        search = level[:, d < 8.45] if side == "left" else level
        peak = d[search.argmax(axis=1)] - sv.PAINT_DEFAULT_M / 2
        good = (
            (np.ptp(level, axis=1) > 15)
            & (abs(peak - 7.5) < 1.7)
            & (abs(s) > 7)
            & (abs(s - 269) > 8)
        )
        if side == "left":
            good &= ((s < -136) | (s > -38)) & ((s < 388) | (s > 465))
        else:
            good &= s > -145  # kerb
        if good.sum() < 500:
            raise ValueError(f"Cannot resolve the {side} stripe on the front straight")
        fit = gaussian_filter1d(np.interp(s, s[good], peak[good]), 16.0)
        offset = (fit - sign * ((z[s] - mid) / t).imag) / normal.real
        edge = getattr(walk, side)
        edge[s] += fade * (offset - edge[s])
        getattr(walk, side + "_raw")[s] = np.nan


def trace_edges(photo: sv.Ortho, east: np.ndarray, north: np.ndarray) -> sv.Walk:
    from scipy.ndimage import gaussian_filter1d

    line = sd._guide(photo, east, north, 12.5)
    # Estimate the width only where both sides are visible. Re-centre
    # using either side and refine the normals for a second image pass.
    for mu in (110, 1100):
        left, wl = _edge(photo, line, "left")
        right, wr = _edge(photo, line, "right")
        width = survey_line.trend_filter(
            left + right, order=2, mu=100, closed=True, weights=wl * wr, eps=1e-6
        )
        width = gaussian_filter1d(width, 5, mode="wrap")
        shift = (wl * (left - width / 2) - wr * (right - width / 2)) / (wl + wr + 0.05)
        old = line
        line = survey_line.fit_line(
            old.x - np.sin(old.heading) * shift,
            old.y + np.cos(old.heading) * shift,
            weights=0.01 + wl + wr,
            order=1,
            mu=mu,
            k0=0.002,
        )
    s, displacement = sv.project_closed(line.x, line.y, old.x, old.y)

    def transfer(values: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(line.s, s, values, period=line.length_m))

    half = transfer(width) / 2
    bridges = [
        sv.Bridge(side, a, b, "photo gap")
        for side, intervals in BRIDGE.items()
        for a, b in intervals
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
    _front_straight(photo, walk)
    return walk


def build_survey(root: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    east, north, ge, gn = seed_line()
    photo = sd.ortho_mosaic(root, east, north, fetch=fetch, plane=PLANE)
    walk = trace_edges(photo, east, north)
    dem = GroundSurface(root, fetch=fetch)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False)
    fit_track_profile(result)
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
    survey_kerbs.read_kerbs(result, photo, "autopolis")
    return result, photo


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = dict(so.TABLE_COLUMNS)
    columns.update(
        x_m=("reference line, easting, JGD2011 plane rectangular II (EPSG:6670), m", 6),
        y_m=("reference line, northing, EPSG:6670, m", 6),
        width_m=("width between the modelled inner edges of the markings or kerbs, m", 3),
        z_m=(
            "reference height on the supplied 2016 Forestry Agency datum, m, fitted from unmasked "
            "sections",
            5,
        ),
        z_section_m=(
            "raw LiDAR cross-section height at offset zero, excluding 1 m at each edge, m",
            4,
        ),
        cross_slope=("raw LiDAR cross-section rise per metre left", 5),
        cross_rms_m=("rms of LiDAR grid heights about the section plane, m", 4),
        height_interpolated=(
            "1 at crossings where raw sections are missing or may sample a lower road and are "
            "excluded from the height and bank fits",
            0,
        ),
    )
    for side in ("left", "right"):
        columns[f"{side}_line_m"] = ("empty, painted line widths unresolved", 3)
        columns[f"{side}_uncertain_m"] = ("empty, no numerical uncertainty assigned", 2)
        columns[f"{side}_edge_weak"] = (
            "1 where photo evidence is weak, interpolated or locally fitted",
            0,
        )
        columns[f"{side}_kerb_kind"] = ("empty, kerb profile unknown", -1)
        for part in sv.KERB_PARTS:
            columns[f"{side}_kerb_{part}_m"] = ("empty, kerb height unknown", 3)
    header = [
        "Autopolis (オートポリス), International Racing Course, full course.",
        *sv.table_conventions(
            survey,
            precision=f"Positions use a 0.5 m raster of the {PHOTO_DATE} GSI seamless photo at "
            "zoom 18. Heights use Forestry Agency 2016 LiDAR ground points gridded at 0.5 m. "
            "Absolute accuracy has not been independently measured.",
        ),
        "The finish stripe by the control tower fixes station zero. The start grid ends about 243 "
        "m farther along the straight. Search points were picked from the aerial imagery.",
        "Edges follow image contrast at the course markings or kerbs. The pit table shares the "
        "left edge at the joins. Exclude the hatched islands and shortcut from the course.",
        "Kerb footprints follow repeating blocks on the photo. Widths include the painted margin. "
        "Kerb heights, paint widths and residuals are unavailable.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_autopolis.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/autopolis")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/autopolis.csv")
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
            title=f"Autopolis — GSI seamless aerial imagery, {PHOTO_DATE}, processed",
            axes=("easting, EPSG:6670 (m)", "northing (m)"),
        )


if __name__ == "__main__":
    main()
