"""Sodegaura Forest Raceway from GSI imagery and its 1 m elevation model."""

from __future__ import annotations

import argparse
import json
import math
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_line
from . import survey_okayama as so
from .dem import TILE, GsiPngTiles, tile_coordinates
from .geometry import local_lat_lon

PLANE = (36.0, 139.0 + 50.0 / 60.0)  # EPSG:6677
PHOTO_LAYER = "seamlessphoto"
PHOTO_ZOOM = 18
PHOTO_URL = "https://cyberjapandata.gsi.go.jp/xyz/{layer}/{z}/{x}/{y}.jpg"
PHOTO_CELL_M = 0.5
PHOTO_MARGIN_M = 45.0
ATTRIBUTION = (
    "出典：国土地理院ウェブサイト (https://maps.gsi.go.jp/development/ichiran.html); "
    "地理院タイル（全国最新写真（シームレス）、標高タイル（基盤地図情報数値標高モデル））を加工して作成. "
    "Reference line, edges and road profiles derived by this project."
)


def seed_line(
    seed_path: Path, *, plane: tuple[float, float] = PLANE
) -> tuple[np.ndarray, np.ndarray, float, float]:
    """Project the repository's B2 line into a local plane to guide the image search."""
    seed = json.loads(seed_path.read_text(encoding="utf-8"))
    gate = seed["sf_gate"]
    lat, lon = local_lat_lon(
        np.asarray(seed["x_m"], float), np.asarray(seed["y_m"], float), gate["lat"], gate["lon"]
    )
    east, north = sv.latlon_to_jpc(lat, lon, plane)
    ge, gn = sv.latlon_to_jpc(np.array([gate["lat"]]), np.array([gate["lon"]]), plane)
    return east, north, float(ge[0]), float(gn[0])


def _photo_tile(root: Path, tx: int, ty: int, fetch: bool) -> np.ndarray:
    from PIL import Image

    path = root / "photo" / PHOTO_LAYER / str(PHOTO_ZOOM) / str(tx) / f"{ty}.jpg"
    if not path.exists() and fetch:
        data = sv._get(PHOTO_URL.format(layer=PHOTO_LAYER, z=PHOTO_ZOOM, x=tx, y=ty))
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)
    with Image.open(path) as tile:
        if tile.size != (TILE, TILE):
            raise ValueError(f"Unexpected tile size in {path}: {tile.size}")
        return np.asarray(tile.convert("RGB"))


def ortho_mosaic(
    root: Path,
    east: np.ndarray,
    north: np.ndarray,
    *,
    fetch: bool = True,
    margin_m: float = PHOTO_MARGIN_M,
    plane: tuple[float, float] = PLANE,
) -> sv.Ortho:
    """Read the public Web Mercator JPEGs into a half-metre raster."""
    from scipy.ndimage import map_coordinates

    west = math.floor(float(np.min(east)) - margin_m)
    top = math.ceil(float(np.max(north)) + margin_m)
    width = math.ceil((float(np.max(east)) + margin_m - west) / PHOTO_CELL_M)
    height = math.ceil((top - float(np.min(north)) + margin_m) / PHOTO_CELL_M)
    pe = west + (np.arange(width) + 0.5) * PHOTO_CELL_M
    pn = top - (np.arange(height) + 0.5) * PHOTO_CELL_M
    lat, lon = sv.jpc_to_latlon(pe[None, :], pn[:, None], plane)
    tx, ty = tile_coordinates(lat, lon, PHOTO_ZOOM)
    # Include both neighbouring pixels for bilinear interpolation at tile seams.
    x0, y0 = math.floor(float(tx.min()) - 0.5 / TILE), math.floor(float(ty.min()) - 0.5 / TILE)
    x1, y1 = math.floor(float(tx.max()) + 0.5 / TILE), math.floor(float(ty.max()) + 0.5 / TILE)
    keys = [(x, y) for y in range(y0, y1 + 1) for x in range(x0, x1 + 1)]
    with ThreadPoolExecutor(max_workers=8) as pool:
        futures = [pool.submit(_photo_tile, root, x, y, fetch) for x, y in keys]
        raw = np.empty(((y1 - y0 + 1) * TILE, (x1 - x0 + 1) * TILE, 3), np.uint8)
        for (x, y), future in zip(keys, futures, strict=True):
            u, v = (x - x0) * TILE, (y - y0) * TILE
            raw[v : v + TILE, u : u + TILE] = future.result()
    indices = [(ty - y0) * TILE - 0.5, (tx - x0) * TILE - 0.5]
    rgb = np.stack([map_coordinates(raw[..., i], indices, order=1) for i in range(3)], axis=-1)
    return sv.Ortho(rgb, float(west), float(top), PHOTO_CELL_M)


# Measured along the re-centred photo walk, in metres from the B2 gate.
# Do not use the colour of a joining road, a bridge deck or the apron as
# evidence of the outside edge. The *other* side still constrains the fit.
BRIDGE = {
    "left": ((28, 42), (826, 854), (930, 964), (1750, 1780), (1820, 1867)),
    "right": ((28, 42), (1363, 1479), (2040, 2076)),
}
NOMINAL_WIDTH_M = 15.0
BIN_M = 0.25
WEAK_EDGE_SCORE = 0.5


def _departure(rgb: np.ndarray, asphalt: np.ndarray) -> np.ndarray:
    """Soft non-asphalt mask, relative to a sample of the local pavement.

    Grass often has the *same* brightness as the road. Use two opponent
    colours in addition to light and dark markings. On this 8-bit imagery
    even 11 levels in chroma or ~20 in luminance give a clear separation.
    Saturate there so a distant wall cannot swamp a nearer verge. Average
    *after* classification so alternating kerb blocks reinforce each other.
    """
    from scipy.ndimage import gaussian_filter1d

    y, a, b = so.colour_parts(rgb)
    ry, ra, rb = (np.median(c, axis=1, keepdims=True) for c in so.colour_parts(asphalt))
    chroma = np.hypot(a - ra, b - rb) / 11.0
    light = np.abs(y - ry) / 21.0
    mask = np.clip(np.maximum(chroma, light) - 0.17, 0.0, 1.0)
    return np.asarray(gaussian_filter1d(mask, 2.0, axis=0, mode="wrap"))


def _section_score(mask: np.ndarray) -> np.ndarray:
    """Prefer the first sustained departure from asphalt, moving outward."""

    # A local gradient at ±0.75 m plus persistence at ±1.5 m. Penalise
    # candidates with an already non-asphalt interior one metre inboard.
    def gradient(radius: int) -> np.ndarray:
        return np.asarray(np.roll(mask, -radius, axis=1) - np.roll(mask, radius, axis=1))

    score = gradient(3) + 0.4 * gradient(6) - 0.4 * np.roll(mask, 4, axis=1)
    score[:, :6] = score[:, -6:] = -np.inf
    return np.asarray(score)


def _centre_path(score: np.ndarray) -> np.ndarray:
    """Best sequence of centre bins with a quadratic side-step cost.

    Three laps, retaining the middle one so the timing gate has the same
    continuity constraint as every other station.
    """
    from numpy.lib.stride_tricks import sliding_window_view

    cost = np.zeros(score.shape[1])
    n = len(score)
    previous = np.empty((3 * n, len(cost)), dtype=np.int8)
    penalty = 0.1 * np.arange(-3, 4) ** 2
    for i in range(3 * n):
        options = sliding_window_view(np.pad(cost, 3, constant_values=np.inf), 7) + penalty
        previous[i] = np.argmin(options, axis=1) - 3
        cost = options.min(axis=1) - score[i % n]
    path = np.empty(3 * n, dtype=int)
    j = int(np.argmin(cost))
    for i in range(3 * n - 1, -1, -1):
        path[i] = j
        j += int(previous[i, j])
    return path[n : 2 * n]


def _guide(
    photo: sv.Ortho,
    east: np.ndarray,
    north: np.ndarray,
    nominal_width_m: float,
    *,
    ordered: bool = False,
) -> survey_line.SmoothLine:
    """Locate a road-width strip even where the seed leaves the pavement."""
    from scipy.ndimage import gaussian_filter1d

    e, n, te, tn = sv.seed_stations(east, north)
    # The median over the lap tolerates patches of grass under the seed.
    asphalt = so.ortho_bilinear(photo, e, n)[None, :, :]
    shifts = np.arange(-10.5, 10.51, BIN_M)
    scores = np.zeros((len(e), len(shifts)))
    for sign in (1, -1):
        d = sign * (np.arange(-12, 12.01, BIN_M) + nominal_width_m / 2)
        rgb = so.ortho_bilinear(photo, e[:, None] - tn[:, None] * d, n[:, None] + te[:, None] * d)
        # At a given centre bin the two edges slide in opposite directions.
        scores += _section_score(_departure(rgb, asphalt))[:, 6:-6][:, ::sign]
    shift = gaussian_filter1d(shifts[_centre_path(scores)], 3.0, mode="wrap")
    return survey_line.fit_line(
        e - tn * shift, n + te * shift, order=1, mu=55, k0=0.02, rounds=3, irls=25, ordered=ordered
    )


def _observe(
    photo: sv.Ortho,
    line: survey_line.SmoothLine,
    prior: np.ndarray,
    spans: dict[str, tuple[tuple[int, int], ...]],
    penalty: float,
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Read both edges on fresh normals to a smooth guide, returning distances and weights."""

    def sample(d: np.ndarray) -> np.ndarray:
        x = line.x[:, None] - np.sin(line.heading)[:, None] * d
        y = line.y[:, None] + np.cos(line.heading)[:, None] * d
        return so.ortho_bilinear(photo, x, y)

    asphalt = sample(np.arange(-3.0, 3.01, 0.5))
    offsets = np.arange(0.0, 13.01, BIN_M)

    def side(name: str, sign: int) -> tuple[np.ndarray, np.ndarray]:
        scores = _section_score(_departure(sample(sign * offsets), asphalt))
        scores[:, offsets < 4.0] = -np.inf
        idx = np.argmax(scores - penalty * (offsets - prior[:, None] / 2) ** 2, axis=1)
        strength = scores[np.arange(len(idx)), idx]
        weight = np.clip((strength - 0.10) / 0.8, 0, 1)
        for start, stop in spans.get(name, ()):
            weight[start:stop] = 0.0
        return offsets[idx], weight

    return *side("left", 1), *side("right", -1)


def trace_edges(
    photo: sv.Ortho,
    east: np.ndarray,
    north: np.ndarray,
    *,
    nominal_width_m: float,
    bridge_spans: dict[str, tuple[tuple[int, int], ...]] | None = None,
    sodegaura: bool = False,
) -> sv.Walk:
    """Trace from image evidence and regularise curvature and width separately."""
    from scipy.ndimage import gaussian_filter1d

    spans = bridge_spans or {}
    line = _guide(photo, east, north, nominal_width_m)
    # First re-centre from a wider search, then re-read on the new normals.
    for penalty, mu in ((0.075, 100), (0.20, 750)):
        prior = np.full_like(line.s, nominal_width_m - 0.5)
        if sodegaura:
            prior += np.interp(line.s, [110, 205, 2150, 2220], [2, 0, 0, 2])
        left, wl, right, wr = _observe(photo, line, prior, spans, penalty)
        # Only two visible edges give a width. Penalise changes in taper,
        # rounding its joins over five metres. One edge alone can still
        # locate the centre using the interpolated width.
        width = survey_line.trend_filter(
            left + right, order=2, mu=200, closed=True, weights=wl * wr, eps=1e-6
        )
        width = gaussian_filter1d(width, 5.0, mode="wrap")
        shift = (wl * (left - width / 2) - wr * (right - width / 2)) / (wl + wr + 0.05)
        # Total variation of curvature favours tangent straights and arcs.
        # Relax it in bends to preserve the two tight hairpins.
        old = line
        line = survey_line.fit_line(
            old.x - np.sin(old.heading) * shift,
            old.y + np.cos(old.heading) * shift,
            weights=0.1 + wl + wr,
            order=1,
            mu=mu,
            k0=0.002,
        )

    s, displacement = sv.project_closed(line.x, line.y, old.x, old.y)

    def transfer(values: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(line.s, s, values, period=line.length_m))

    half = transfer(width) / 2
    bridges = [
        sv.Bridge(side, start, stop, "photo gap")
        for side, intervals in spans.items()
        for start, stop in intervals
    ]
    walk = sv.Walk(
        east=line.x,
        north=line.y,
        te=np.cos(line.heading),
        tn=np.sin(line.heading),
        left_raw=np.where(transfer(wl) >= WEAK_EDGE_SCORE, transfer(left + displacement), np.nan),
        right_raw=np.where(transfer(wr) >= WEAK_EDGE_SCORE, transfer(right - displacement), np.nan),
        left=half.copy(),
        right=half.copy(),
        bridges=bridges,
        threshold=WEAK_EDGE_SCORE,
        n_candidates=(0.0, 0.0),
    )
    if sodegaura:
        # The pit straight and the two long straights after turns 1 and 2.
        for start, stop in ((-255, 135), (211, 356), (463, 668)):
            _straight_edges(walk, start, stop)
        _pit_wall_verge(photo, walk)
    return walk


def _straight_edges(walk: sv.Walk, start: int, stop: int) -> None:
    """Fit both edges through a straight, including through gaps."""
    e, n, te, tn = walk.east, walk.north, walk.te, walk.tn
    # Fit a straight in the local frame of the midpoint and intersect
    # it with the walk's normals. Blend only on the approaches to the bends.
    idx = np.arange(len(e))
    s = np.where(idx > len(e) // 2, idx - len(e), idx)
    blend = np.clip(np.minimum(s - start, stop - s) / 35, 0.0, 1.0)
    blend = blend**2 * (3.0 - 2.0 * blend)
    mid = (start + stop) // 2
    along = (e - e[mid]) * te[mid] + (n - n[mid]) * tn[mid]
    across = -(e - e[mid]) * tn[mid] + (n - n[mid]) * te[mid]
    for sign, side in ((1.0, "left"), (-1.0, "right")):
        edge = getattr(walk, side)
        raw = getattr(walk, f"{side}_raw")
        use = (blend == 1.0) & np.isfinite(raw)
        x = along + sign * raw * (te * tn[mid] - tn * te[mid])
        y = across + sign * raw * (te * te[mid] + tn * tn[mid])
        slope, offset = np.polyfit(x[use], y[use], 1)
        active = blend > 0
        scale = te * te[mid] + tn * tn[mid] - slope * (te * tn[mid] - tn * te[mid])
        fit = sign * (slope * along + offset - across)[active] / scale[active]
        edge[active] += blend[active] * (fit - edge[active])
        raw[active] = np.nan


def _pit_wall_verge(photo: sv.Ortho, walk: sv.Walk) -> None:
    """Pick up the narrow grass strip between the final kerb and the pit wall.

    The grass here is in shadow. Green overtakes blue before the strong
    gradient at the barrier. Follow that crossing, blending back into the
    main straight once the wall runs parallel to the track.
    """
    from scipy.ndimage import gaussian_filter1d

    idx = np.arange(2130, 2210)
    d = np.arange(4.0, 11.01, BIN_M)
    e = walk.east[idx, None] + walk.tn[idx, None] * d
    n = walk.north[idx, None] - walk.te[idx, None] * d
    rgb = so.ortho_bilinear(photo, e, n)
    green = gaussian_filter1d(rgb[..., 1] - rgb[..., 2], 3.0, axis=0)
    crossing = green >= 0
    valid = crossing.any(axis=1) & ~crossing[:, 0]
    edge = np.where(valid, d[crossing.argmax(axis=1)] - BIN_M / 2, walk.right[idx])
    change = gaussian_filter1d(edge - walk.right[idx], 6.0)
    blend = np.clip(np.minimum(idx - 2130, 2210 - idx) / 22, 0.0, 1.0)
    walk.right[idx] += blend**2 * (3 - 2 * blend) * change
    walk.right_raw[idx] = np.nan


def build_survey(root: Path, seed: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    """Trace the closed ribbon and fit its longitudinal and transverse profiles."""
    east, north, ge, gn = seed_line(seed)
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = trace_edges(
        photo, east, north, nominal_width_m=NOMINAL_WIDTH_M, bridge_spans=BRIDGE, sodegaura=True
    )
    dem = so.GsiSurface(GsiPngTiles(root / "gsi", fetch=fetch), PLANE)
    result = sv.derive_table(dem, walk, ge, gn, plane=PLANE, detect_openings=False)
    if not all(
        np.isfinite(result.columns[key]).all()
        for key in ("z_m", "bank_rad", "z_section_m", "cross_slope")
    ):
        raise ValueError("The GSI DEM1A coverage is incomplete along the circuit")
    cols = result.columns
    weak_s, _ = sv.project_closed(cols["x_m"], cols["y_m"], walk.east, walk.north)
    order = np.argsort(weak_s)
    for side in ("left", "right"):
        weak = ~np.isfinite(getattr(walk, f"{side}_raw"))
        weak_on_line = (
            np.interp(cols["s_m"], weak_s[order], weak[order].astype(float), period=result.length_m)
            >= 0.5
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
        "Sodegaura Forest Raceway (袖ヶ浦フォレストレースウェイ), full course.",
        *sv.table_conventions(
            survey,
            precision="Positions use a 0.5 m raster of the June 2024 GSI seamless photo at zoom 18. "
            "Heights use GSI DEM1A (1 m source grid). Numerical precision supports "
            "interpolation and differentiation. Absolute accuracy has not been independently measured.",
        ),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "Three straights are fitted through visible sections, with a separate grass edge near the pit wall. The footbridge, "
        "shortcuts and interruptions in contrast are bridged and flagged.",
        "The table follows the main racing loop through the junctions. It omits pit lane, "
        "shortcut, blend and kerb geometry. Nominal display limits add the shared 0.26 m paint "
        "allowance; all are assumed. Kerb heights, paint widths and residuals are unavailable.",
        "The repository B2 line supplies the initial search path and the station origin "
        "at its timing gate. A painted control line is unresolved in this image.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_sodegaura.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def main() -> None:
    repo = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim/sodegaura")
    parser.add_argument("--out", type=Path, default=repo / "data/lapsim/survey/sodegaura.csv")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--overview", type=Path)
    args = parser.parse_args()
    survey, photo = build_survey(
        args.cache, repo / "data/lapsim/tracks/sodegaura.json", fetch=not args.offline
    )
    print(write_table(survey, args.out))
    if args.overview:
        sv.draw_overview(
            survey,
            photo,
            args.overview,
            title="Sodegaura Forest Raceway — GSI seamless aerial imagery, June 2024",
            axes=("easting, EPSG:6677 (m)", "northing (m)"),
        )


if __name__ == "__main__":
    main()
