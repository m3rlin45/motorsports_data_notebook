"""Sodegaura Forest Raceway from GSI imagery and its 1 m elevation model."""

from __future__ import annotations

import argparse
import json
import math
from collections.abc import Callable
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from typing import Any

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_kerbs
from . import survey_line
from . import survey_okayama as so
from .dem import TILE, GsiDem, GsiPngTiles, tile_coordinates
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


class Dem5aSurface:
    """Bilinear DEM5A alone: never a silent step down to a different terrain model. Unless
    ``strict`` is off, a missing tile is an error."""

    def __init__(
        self,
        root: Path,
        plane: tuple[float, float] = PLANE,
        *,
        fetch: bool = True,
        strict: bool = True,
    ) -> None:
        self.tiles = GsiDem(root / "gsi", fetch=fetch)
        self.plane = plane
        self.strict = strict

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        lat, lon = sv.jpc_to_latlon(np.asarray(east, float), np.asarray(north, float), self.plane)
        tx, ty = tile_coordinates(lat.ravel(), lon.ravel(), 15)
        for x, y in set(zip(tx.astype(int), ty.astype(int))) if self.strict else ():
            if self.tiles.tile("dem5a", 15, int(x), int(y)) is None:
                raise FileNotFoundError(f"Missing GSI DEM5A tile 15/{x}/{y}")
        return self.tiles._sample("dem5a", 15, lat.ravel(), lon.ravel()).reshape(lat.shape)


# Measured along the re-centred photo walk, in metres from the B2 gate.
BRIDGE = {
    "left": ((28, 42), (826, 854), (930, 964), (1750, 1780), (1820, 1867)),
    "right": ((28, 42), (1363, 1479), (2040, 2076)),
}
NOMINAL_WIDTH_M = 15.0
BIN_M = 0.25
WEAK_EDGE_SCORE = 0.5


def _departure(rgb: np.ndarray, asphalt: np.ndarray) -> np.ndarray:
    """Soft non-asphalt mask, relative to a sample of the local pavement."""
    from scipy.ndimage import gaussian_filter1d

    y, a, b = so.colour_parts(rgb)
    ry, ra, rb = (np.median(c, axis=1, keepdims=True) for c in so.colour_parts(asphalt))
    chroma = np.hypot(a - ra, b - rb) / 11.0
    light = np.abs(y - ry) / 21.0
    mask = np.clip(np.maximum(chroma, light) - 0.17, 0.0, 1.0)
    return np.asarray(gaussian_filter1d(mask, 2.0, axis=0, mode="wrap"))


def _section_score(mask: np.ndarray) -> np.ndarray:

    def gradient(radius: int) -> np.ndarray:
        return np.asarray(np.roll(mask, -radius, axis=1) - np.roll(mask, radius, axis=1))

    score = gradient(3) + 0.4 * gradient(6) - 0.4 * np.roll(mask, 4, axis=1)
    score[:, :6] = score[:, -6:] = -np.inf
    return np.asarray(score)


def _centre_path(score: np.ndarray) -> np.ndarray:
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
    from scipy.ndimage import gaussian_filter1d

    e, n, te, tn = sv.seed_stations(east, north)
    asphalt = so.ortho_bilinear(photo, e, n)[None, :, :]
    shifts = np.arange(-10.5, 10.51, BIN_M)
    scores = np.zeros((len(e), len(shifts)))
    for sign in (1, -1):
        d = sign * (np.arange(-12, 12.01, BIN_M) + nominal_width_m / 2)
        rgb = so.ortho_bilinear(photo, e[:, None] - tn[:, None] * d, n[:, None] + te[:, None] * d)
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
    centred: bool = False,
    width_profile: tuple[tuple[int, float], ...] = (),
) -> sv.Walk:
    """Trace from image evidence and regularise curvature and width separately."""
    from scipy.ndimage import gaussian_filter1d

    spans = bridge_spans or {}
    if centred:
        # The guide already follows the course between parallel roads.
        line = survey_line.fit_line(east, north, order=1, mu=55, k0=0.02, rounds=3, irls=25)
    else:
        line = _guide(photo, east, north, nominal_width_m)
    for penalty, mu in ((0.075, 100), (0.20, 750)):
        prior = np.full_like(line.s, nominal_width_m - 0.5)
        if width_profile:
            stations, widths = np.asarray(width_profile).T
            prior = np.interp(line.s, stations, widths, period=line.length_m)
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
        old = line
        line = survey_line.fit_line(
            old.x - np.sin(old.heading) * shift,
            old.y + np.cos(old.heading) * shift,
            weights=0.1 + wl + wr,
            order=1,
            mu=mu,
            k0=0.002,
        )

    walk = _walk_on(line, old, width, (left, wl, right, wr), spans)
    if sodegaura:
        for start, stop in ((-255, 135), (211, 356), (463, 668)):
            _straight_edges(walk, start, stop)
        _pit_wall_verge(photo, walk)
    return walk


def _walk_on(
    line: survey_line.SmoothLine,
    old: survey_line.SmoothLine,
    width: np.ndarray,
    observed: tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray],
    spans: dict[str, tuple[tuple[int, int], ...]],
    *,
    ordered: bool = False,
) -> sv.Walk:
    """The walk on the refitted line, from the width and the edges observed on the old one."""
    left, wl, right, wr = observed
    s, displacement = sv.project_closed(line.x, line.y, old.x, old.y, ordered=ordered)

    def transfer(values: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(line.s, s, values, period=line.length_m))

    half = transfer(width) / 2
    bridges = [
        sv.Bridge(side, start, stop, "photo gap")
        for side, intervals in spans.items()
        for start, stop in intervals
    ]
    return sv.Walk(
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


def observe_contrast(
    photo: sv.Ortho,
    line: survey_line.SmoothLine,
    prior: np.ndarray,
    penalty: float,
    *,
    light_scale: float,
    chroma_scale: float,
    reach_m: float,
    spans: dict[str, tuple[tuple[int, int], ...]],
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Read both edges by contrast with the road's middle: in places only a faint white stripe
    precedes a much brighter barrier."""
    from scipy.ndimage import gaussian_filter1d

    offsets = np.arange(-11.0, 11.01, BIN_M)
    z = line.x[:, None] + 1j * line.y[:, None] + 1j * np.exp(1j * line.heading[:, None]) * offsets
    y, a, b = so.colour_parts(so.ortho_bilinear(photo, z.real, z.imag))

    def diff(c: np.ndarray) -> np.ndarray:
        return np.asarray(c - np.median(c[:, abs(offsets) <= 1.5], axis=1, keepdims=True))

    chroma = np.hypot(diff(a), diff(b))
    light = diff(y)
    contrast = np.maximum(np.abs(light) / light_scale, chroma / chroma_scale)
    departure = gaussian_filter1d(np.clip(contrast, 0, 1.3), 2.0, axis=0, mode="wrap")

    def side(name: str, sign: int) -> tuple[np.ndarray, np.ndarray]:
        mask = departure[:, ::sign]
        rise = np.roll(mask, -2, axis=1) - np.roll(mask, 2, axis=1)
        score = rise - 0.5 * np.roll(mask, 5, axis=1)
        score[:, (offsets < 1.5) | (offsets > reach_m)] = -np.inf
        idx = np.argmax(score - penalty * (offsets + BIN_M - prior[:, None] / 2) ** 2, axis=1)
        weight = np.clip((score[np.arange(len(idx)), idx] - 0.08) / 0.6, 0, 1)
        for a0, b0 in spans[name]:
            weight[a0:b0] = 0
        return offsets[idx] + BIN_M, weight

    return *side("left", 1), *side("right", -1)


def trace_contrast(
    photo: sv.Ortho,
    east: np.ndarray,
    north: np.ndarray,
    observe: Callable[..., tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]],
    spans: dict[str, tuple[tuple[int, int], ...]],
    *,
    guide_width_m: float,
    passes: tuple[tuple[float, int], tuple[float, int]],
    width_prior: tuple[Any, Any],
    ordered: bool = False,
) -> sv.Walk:
    """As trace_edges, reading the edges with observe (observe_contrast) and with a prior width
    (stations and widths, m) that also stands in where an edge is not seen."""
    from scipy.ndimage import gaussian_filter1d

    line = _guide(photo, east, north, guide_width_m, ordered=ordered)
    for penalty, mu in passes:
        prior = np.interp(line.s, *width_prior)
        left, wl, right, wr = observe(photo, line, prior, penalty)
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
        shift = (wl * (left - width / 2) - wr * (right - width / 2)) / (wl + wr + 0.05)
        old = line
        line = survey_line.fit_line(
            old.x - np.sin(old.heading) * shift,
            old.y + np.cos(old.heading) * shift,
            weights=0.01 + wl + wr,
            order=2,
            mu=mu,
            k0=0.004,
            ordered=ordered,
        )
    return _walk_on(line, old, width, (left, wl, right, wr), spans, ordered=ordered)


def _straight_edges(walk: sv.Walk, start: int, stop: int) -> None:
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
    flag_weak_edges(result, walk, sort=True)
    survey_kerbs.read_kerbs(result, photo, "sodegaura")
    return result, photo


def flag_weak_edges(
    result: sv.Survey, walk: sv.Walk, *, sort: bool = False, ordered: bool = False
) -> None:
    """Flag each side's stations whose edge the walk did not read in the photo, or bridged."""
    cols = result.columns
    weak_s, _ = sv.project_closed(cols["x_m"], cols["y_m"], walk.east, walk.north, ordered=ordered)
    order = np.argsort(weak_s) if sort else slice(None)
    for side in ("left", "right"):
        weak = ~np.isfinite(getattr(walk, f"{side}_raw"))
        weak_on_line = (
            np.interp(cols["s_m"], weak_s[order], weak[order].astype(float), period=result.length_m)
            >= 0.5
        )
        cols[f"{side}_edge_weak"] = (weak_on_line | cols[f"{side}_bridged"].astype(bool)).astype(
            int
        )


# After a circuit's own columns: the flags are new columns, written in this order.
PHOTO_COLUMNS = {
    "left_line_m": ("empty: painted widths are unresolved in the photo", 3),
    "left_uncertain_m": ("empty: no numerical uncertainty assigned; see left_edge_weak", 2),
    "right_uncertain_m": ("empty: no numerical uncertainty assigned; see right_edge_weak", 2),
    "left_edge_weak": ("1 where photo evidence is weak, interpolated or locally fitted", 0),
    "right_edge_weak": ("1 where photo evidence is weak, interpolated or locally fitted", 0),
}


def precision_line(photo: str, dem: str, grid_m: int) -> str:
    return (
        f"Positions use a 0.5 m raster of the {photo} GSI seamless photo at zoom 18. "
        f"Heights use GSI {dem} ({grid_m} m source grid). Numerical precision supports "
        "interpolation and differentiation. Absolute accuracy has not been independently measured."
    )


def write_table(survey: sv.Survey, path: Path) -> Path:
    columns = {
        **so.TABLE_COLUMNS,
        "x_m": ("reference line, easting, JGD2011 plane rectangular IX (EPSG:6677), m", 6),
        "y_m": ("reference line, northing, EPSG:6677, m", 6),
        **PHOTO_COLUMNS,
    }
    header = [
        "Sodegaura Forest Raceway (袖ヶ浦フォレストレースウェイ), full course.",
        *sv.table_conventions(survey, precision=precision_line("June 2024", "DEM1A", 1)),
        "Edges follow image contrast at the course marking, kerb or asphalt-verge transition. "
        "The photo fit penalizes changes of curvature and changes in width taper. "
        "Three straights are fitted through visible sections, with a separate grass edge near the pit wall. The footbridge, "
        "shortcuts and interruptions in contrast are bridged and flagged.",
        survey_kerbs.HEADER,
        "The repository B2 line supplies the initial search path and the station origin "
        "at its timing gate. A painted control line is unresolved in this image.",
        "Rebuild with uv run --extra tire-etl --extra tire-model --extra app python -m "
        "motorsports_data_notebook.tire_model.lapsim.survey_sodegaura.",
    ]
    return sv.write_table(survey, path, header, columns=columns, attribution=ATTRIBUTION)


def build_command(
    doc: str | None,
    build: Callable[..., tuple[sv.Survey, sv.Ortho]],
    write: Callable[[sv.Survey, Path], Path],
    cache: str,
    layout: str,
    title: str,
    epsg: int = 6677,
) -> None:
    """A GSI circuit builder's command line: ``layout``'s table from the tiles cached in
    ``workspace/lapsim/<cache>``, and the overview titled ``title`` where asked for."""
    repo = repo_root()
    parser = argparse.ArgumentParser(description=doc)
    parser.add_argument("--cache", type=Path, default=repo / "workspace/lapsim" / cache)
    parser.add_argument("--out", type=Path, default=repo / f"data/lapsim/survey/{layout}.csv")
    parser.add_argument("--offline", action="store_true")
    parser.add_argument("--overview", type=Path)
    args = parser.parse_args()
    seed = repo / f"data/lapsim/driven_lines/{layout}.json"
    survey, photo = build(args.cache, seed, fetch=not args.offline)
    print(write(survey, args.out))
    if args.overview:
        sv.draw_overview(
            survey,
            photo,
            args.overview,
            title=title,
            axes=(f"easting, EPSG:{epsg} (m)", "northing (m)"),
        )


def main() -> None:
    build_command(
        __doc__,
        build_survey,
        write_table,
        "sodegaura",
        "sodegaura",
        "Sodegaura Forest Raceway — GSI seamless aerial imagery, June 2024",
    )


if __name__ == "__main__":
    main()
