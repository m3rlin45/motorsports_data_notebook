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


def seed_line(seed_path: Path) -> tuple[np.ndarray, np.ndarray, float, float]:
    """Project the repository's B2 line into plane IX to guide the image search."""
    seed = json.loads(seed_path.read_text(encoding="utf-8"))
    gate = seed["sf_gate"]
    lat, lon = local_lat_lon(
        np.asarray(seed["x_m"], float), np.asarray(seed["y_m"], float), gate["lat"], gate["lon"]
    )
    east, north = sv.latlon_to_jpc(lat, lon, PLANE)
    ge, gn = sv.latlon_to_jpc(np.array([gate["lat"]]), np.array([gate["lon"]]), PLANE)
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
) -> sv.Ortho:
    """Read the public Web Mercator JPEGs into a half-metre plane-IX raster."""
    from scipy.ndimage import map_coordinates

    west = math.floor(float(np.min(east)) - margin_m)
    top = math.ceil(float(np.max(north)) + margin_m)
    width = math.ceil((float(np.max(east)) + margin_m - west) / PHOTO_CELL_M)
    height = math.ceil((top - float(np.min(north)) + margin_m) / PHOTO_CELL_M)
    pe = west + (np.arange(width) + 0.5) * PHOTO_CELL_M
    pn = top - (np.arange(height) + 0.5) * PHOTO_CELL_M
    lat, lon = sv.jpc_to_latlon(pe[None, :], pn[:, None], PLANE)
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


# Photo transects at one-metre stations. The offsets are independent of the
# nominal-width prior, which only penalizes improbable combinations.
EDGE_OFFSETS_M = np.arange(0.0, 16.01, 0.25)
EDGE_STEP_PENALTY = 12.0
WIDTH_PENALTY = 0.9
WEAK_EDGE_SCORE = 5.0
NOMINAL_WIDTH_M = 15.5

# Visually identified interruptions in the June 2024 image, indexed by the
# one-metre B2 search sections. The footbridge crosses both edges. The two
# shortcut links enter and leave on the left, across otherwise open asphalt.
BRIDGE = {
    "left": (
        (28, 41),
        (443, 477),
        (824, 850),
        (911, 948),
        (1728, 1753),
        (1793, 1823),
        (2253, 2341),
    ),
    "right": ((28, 41), (2253, 2341)),
}


def _section_score(rgb: np.ndarray, asphalt: np.ndarray) -> np.ndarray:
    """Reward brightening or a change in colour heading out of the asphalt."""
    from scipy.ndimage import gaussian_filter1d

    y, a, b = [
        gaussian_filter1d(channel, 1.6, axis=0, mode="wrap") for channel in so.colour_parts(rgb)
    ]
    ref_y, ref_a, ref_b = [
        np.median(channel, axis=1, keepdims=True) for channel in so.colour_parts(asphalt)
    ]
    dy = y - ref_y
    contrast = (
        np.maximum(dy, 0.0) + 1.7 * np.hypot(a - ref_a, b - ref_b) + 0.15 * np.maximum(-dy, 0.0)
    )
    ahead, behind = np.roll(contrast, -2, axis=1), np.roll(contrast, 3, axis=1)
    score = np.clip(ahead - behind - 0.5 * np.maximum(behind - 5.0, 0.0), -10.0, 18.0)
    score[:, :3] = -20.0
    score[:, -2:] = -20.0
    return np.asarray(score)


def _paired_edges(
    left: np.ndarray, right: np.ndarray, offsets: np.ndarray, nominal_width_m: float
) -> tuple[np.ndarray, np.ndarray]:
    """Minimize edge, width and continuity costs jointly around a closed lap.

    Each station's state is a pair of offsets. The transition is separable
    in the two offsets, so we can minimize over one offset at a time. Use
    the middle of three successive laps to avoid weighting the start gate.
    """
    from numpy.lib.stride_tricks import sliding_window_view

    width_cost = WIDTH_PENALTY * (offsets[:, None] + offsets - nominal_width_m) ** 2
    moves = np.arange(-3, 4)
    step_cost = EDGE_STEP_PENALTY * ((offsets[1] - offsets[0]) * moves) ** 2
    radius = len(moves) // 2
    n = len(left)
    cost = np.zeros_like(width_cost)
    prev_left = np.empty((3 * n, *cost.shape), dtype=np.int8)
    prev_right = np.empty_like(prev_left)
    for i in range(3 * n):
        along_left = np.pad(cost, ((radius, radius), (0, 0)), constant_values=np.inf)
        a = sliding_window_view(along_left, len(moves), axis=0) + step_cost
        j = np.argmin(a, axis=-1)
        best_left = np.take_along_axis(a, j[..., None], axis=-1)[..., 0]
        along_right = np.pad(best_left, ((0, 0), (radius, radius)), constant_values=np.inf)
        b = sliding_window_view(along_right, len(moves), axis=1) + step_cost
        k = np.argmin(b, axis=-1)
        cost = np.take_along_axis(b, k[..., None], axis=-1)[..., 0]
        cost += width_cost - left[i % n, :, None] - right[i % n, None, :]
        prev_left[i], prev_right[i] = j - radius, k - radius
    li, ri = np.unravel_index(np.argmin(cost), cost.shape)
    out_left, out_right = np.empty(3 * n, int), np.empty(3 * n, int)
    for i in range(3 * n - 1, -1, -1):
        out_left[i], out_right[i] = li, ri
        ri += prev_right[i, li, ri]
        li += prev_left[i, li, ri]
    return out_left[n : 2 * n], out_right[n : 2 * n]


def trace_edges(
    photo: sv.Ortho,
    east: np.ndarray,
    north: np.ndarray,
    *,
    nominal_width_m: float,
    bridge_spans: dict[str, tuple[tuple[int, int], ...]] | None = None,
) -> sv.Walk:
    """Track both edges jointly. Weak contrasts are retained as prior-guided
    positions and reported as uncertain. Explicit gaps are interpolated.
    """
    from scipy.ndimage import gaussian_filter1d

    e, n, te, tn = sv.seed_stations(east, north)

    def solve() -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        offsets = EDGE_OFFSETS_M
        asphalt = so.ortho_bilinear(
            photo, e[:, None] - tn[:, None] * offsets[:5], n[:, None] + te[:, None] * offsets[:5]
        )
        scores = []
        for sign in (1.0, -1.0):
            rgb = so.ortho_bilinear(
                photo,
                e[:, None] - tn[:, None] * sign * offsets,
                n[:, None] + te[:, None] * sign * offsets,
            )
            scores.append(_section_score(rgb, asphalt))
        li, ri = _paired_edges(scores[0], scores[1], offsets, nominal_width_m)
        rows = np.arange(len(e))
        return offsets[li], offsets[ri], scores[0][rows, li], scores[1][rows, ri]

    left, right, _, _ = solve()
    shift = gaussian_filter1d(0.5 * (left - right), 6.0, mode="wrap")
    e, n = e - tn * shift, n + te * shift
    te, tn = sv.tangents_closed(e, n)
    left, right, left_score, right_score = solve()

    bridges: list[sv.Bridge] = []
    raw = {}
    edged = {}
    for side, traced, score in (("left", left, left_score), ("right", right, right_score)):
        edge = traced.copy()
        for a, b in (bridge_spans or {}).get(side, ()):
            edge[a:b] = np.nan
        raw[side] = np.where(score >= WEAK_EDGE_SCORE, edge, np.nan)
        # The coupled trace holds across subtle colour transitions. Only
        # image-inspected gaps are interpolated between the adjacent edges.
        edged[side], spans = sv.bridge_edge(edge, side, jump_m=np.inf)
        bridges.extend(spans)
    return sv.Walk(
        east=e,
        north=n,
        te=te,
        tn=tn,
        left_raw=raw["left"],
        right_raw=raw["right"],
        left=edged["left"],
        right=edged["right"],
        bridges=bridges,
        threshold=WEAK_EDGE_SCORE,
        n_candidates=(0.0, 0.0),
    )


def _straight_edges(walk: sv.Walk) -> None:
    """Fit the visible main-straight edges through the shadow and pit exit.

    Distances are from the one-metre seed sections. The shoulder and pit
    boundary are visible on either side of the section where the contrast
    walk moves onto a strip in the asphalt. Fit points before and after that
    strip and connect to the curved trace over 20 sections at both ends.
    """
    e, n, te, tn = walk.east, walk.north, walk.te, walk.tn
    idx = np.arange(len(e))
    axial = (e - e[0]) * te[0] + (n - n[0]) * tn[0]
    normal = -(e - e[0]) * tn[0] + (n - n[0]) * te[0]
    local_normal = te * te[0] + tn * tn[0]
    local_axial = te * tn[0] - tn * te[0]
    weight = np.maximum(np.clip((idx - 2140) / 20, 0.0, 1.0), np.clip((100 - idx) / 20, 0.0, 1.0))
    weight = weight * weight * (3.0 - 2.0 * weight)
    for sign, side in ((1.0, "left"), (-1.0, "right")):
        edge = getattr(walk, side)
        samples = ((idx >= 2164) & (idx <= 2246)) | ((idx >= 2345) | (idx < 23))
        x = axial[samples] + sign * edge[samples] * local_axial[samples]
        y = normal[samples] + sign * edge[samples] * local_normal[samples]
        slope, offset = np.polyfit(x, y, 1)
        fit = sign * (slope * axial + offset - normal) / (local_normal - slope * local_axial)
        changed = weight > 0.0
        edge[changed] += weight[changed] * (fit[changed] - edge[changed])
        getattr(walk, f"{side}_raw")[changed] = np.nan


def build_survey(root: Path, seed: Path, *, fetch: bool = True) -> tuple[sv.Survey, sv.Ortho]:
    """Trace the closed ribbon and fit its longitudinal and transverse profiles."""
    east, north, ge, gn = seed_line(seed)
    photo = ortho_mosaic(root, east, north, fetch=fetch)
    walk = trace_edges(photo, east, north, nominal_width_m=NOMINAL_WIDTH_M, bridge_spans=BRIDGE)
    _straight_edges(walk)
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
                "1 where photo evidence is weak, interpolated or straight-fitted",
                0,
            ),
            "right_edge_weak": (
                "1 where photo evidence is weak, interpolated or straight-fitted",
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
        "A paired trace favours smooth edges and softly penalizes widths away from 15.5 m. "
        "The main straight is fitted through reliably visible sections. The footbridge, "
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
