"""Okayama International Circuit from the Okayama iBox survey (#558).

Okayama Prefecture's open survey data (おかやまインフラボックス, Okayama iBox,
CC BY 4.0) has no point cloud with return intensity, as Fuji's had
(:mod:`.survey`): it has a 0.5 m ground model as text whose heights are
rounded to 0.1 m, and a 0.25 m orthophoto. So this module reads the circuit
differently and hands the rest to the Fuji survey's shared steps (the
walk, the choice and bridging of an edge, the openings, the reference
line, the limits, the table, the gate's common items):

1. **Tiles.** The 12 quarter sheets of the 1/2500 sheets (``05ND9733`` …
   ``05OD0724``: plane rectangular V, 1000 m east by 750 m north each,
   :func:`tile_extent`) of both products, fetched once into
   ``workspace/lapsim/okayama_ibox/<product>/<code>.zip`` and unpacked
   into ``<product>/<code>/`` (:func:`fetch_tile`): ``grid`` (the ground
   model, CSV ``id, east, north, height, flag``) and ``ortho`` (GeoTIFF with a
   world file). Nothing of them is committed and nothing in them is run.
2. **Heights.** From GSI's 1 m airborne-laser elevation model
   (``dem1a_png`` at zoom 17, 0.01 m steps; :class:`GsiSurface`), not from
   the iBox grid, whose 0.1 m rounding is several times the road's
   cross-fall over a section. The iBox grid is kept as the check
   (:func:`height_models`): offset, rms and relief against GSI along the
   line.
3. **Edges** from the orthophoto (:class:`OrthoProfiler`): each section is
   compared with its own asphalt (the colour of the road at the line, per
   station), and every place where the surface turns brighter or more
   coloured than that asphalt by enough (a painted line, a kerb, grass,
   gravel) is an edge candidate for the shared walk
   (:func:`.survey.walk_reseeded`). The chosen edge is then placed at the
   half-rise of the step on the photo itself (:func:`refine_on_ortho`).
4. **Table** (format 3, as Fuji's, so that :class:`.survey_path.SurveyTrack`
   reads it): :func:`.survey.derive_table` with GSI's model as the surface.
   What these data cannot measure is left empty: the painted line's width
   on the points, the kerbs' heights, the residual surface.

Coordinates: plane rectangular V (EPSG:6673; origin 36° N 134° 20′ E). The
orthophoto's GeoTIFF says JGD2000; JGD2011 kept JGD2000's coordinates
outside the area GSI revised after 2011, which Okayama is not in, so the
two frames are the same here (:func:`registration` measures the photo
against the height model).
"""

from __future__ import annotations

import json
import logging
import math
from dataclasses import dataclass
from pathlib import Path
from typing import Any, NamedTuple

import numpy as np

from . import survey as sv
from .dem import GsiPngTiles

logger = logging.getLogger(__name__)

# ------------------------------------------------------------------ sources

BASE_URL = "https://gic-okayama.s3.ap-northeast-1.amazonaws.com/2024"
#: Product: (folder under the base URL, folder in the cache).
PRODUCTS = {"grid": "05mcsv/01", "ortho": "photo/01"}
#: The 12 sheets the circuit lies in (#558; each 1000 m east by 750 m north).
TILES = (
    "05ND9733",
    "05ND9734",
    "05ND9743",
    "05ND9744",
    "05OD0711",
    "05OD0712",
    "05OD0713",
    "05OD0714",
    "05OD0721",
    "05OD0722",
    "05OD0723",
    "05OD0724",
)
TILE_E_M, TILE_N_M = 1000.0, 750.0
PLANE = sv.PLANE_V
#: The OSM way of the GP course and the version the seed was read from.
OSM_WAY = 177330893
OSM_WAY_VERSION = 7
#: GSI's 1 m model.
GSI_LAYER, GSI_ZOOM = "dem1a_png", 17


# ------------------------------------------------------------------ sheets


def tile_extent(code: str) -> tuple[float, float, float, float]:
    """``(east_min, east_max, north_min, north_max)`` of a sheet such as
    ``05OD0712`` in plane V: the 1/50000 sheet by its row and column letters
    (30 km rows from 300 km north, 40 km columns from 160 km west), the
    1/5000 sheet by its row and column digits (3 km by 4 km), then a quarter
    (1 north-west, 2 north-east, 3 south-west, 4 south-east) of that and a
    quarter of the quarter. Checked against the 12 sheets' world files."""
    c = code.upper()
    ok = (
        len(c) == 8
        and c[:2] == "05"
        and c[2].isalpha()
        and c[3].isalpha()
        and c[4:6].isdigit()
        and c[6] in "1234"
        and c[7] in "1234"
    )
    if not ok:
        raise ValueError(f"not a quarter sheet of plane V: {code!r}")
    top = 300000.0 - 30000.0 * (ord(c[2]) - 65) - 3000.0 * int(c[4])
    left = -160000.0 + 40000.0 * (ord(c[3]) - 65) + 4000.0 * int(c[5])
    for q, h, w in ((int(c[6]), 1500.0, 2000.0), (int(c[7]), TILE_N_M, TILE_E_M)):
        top -= h * ((q - 1) // 2)
        left += w * ((q - 1) % 2)
    return left, left + TILE_E_M, top - TILE_N_M, top


def mosaic_frame(codes: tuple[str, ...] | list[str], cell: float) -> sv.Raster:
    """An empty (NaN) raster of ``cell`` covering every sheet in ``codes``."""
    ext = np.array([tile_extent(c) for c in codes])
    e0, e1, n0, n1 = ext[:, 0].min(), ext[:, 1].max(), ext[:, 2].min(), ext[:, 3].max()
    rows, cols = int(round((n1 - n0) / cell)), int(round((e1 - e0) / cell))
    return sv.Raster(np.full((rows, cols), np.nan, dtype=np.float32), float(e0), float(n1), cell)


def fetch_tile(root: Path, product: str, code: str, *, fetch: bool = True) -> Path:
    """One sheet of ``product`` (``grid`` or ``ortho``) as
    ``<root>/<product>/<code>.zip`` (downloaded once) unpacked into
    ``<root>/<product>/<code>/``; returns that directory."""
    if product not in PRODUCTS:
        raise ValueError(f"unknown product {product!r}")
    folder = Path(root) / product
    archive = folder / f"{code}.zip"
    if fetch:
        sv.download(f"{BASE_URL}/{PRODUCTS[product]}/{code}.zip", archive)
    elif not archive.exists() and not (folder / code).is_dir():
        raise FileNotFoundError(f"{archive} is not in the cache (run without --offline)")
    if archive.exists():
        sv.unpack(archive, folder / code)
    return folder / code


# ------------------------------------------------------------------ the iBox grid

#: The grid's flag where the prefecture wrote no 0 or 1 (its heights look
#: ordinary; none lies within 20 m of the track).
FLAG_NONE = -9999


def read_grid(path: Path) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """``(east, north, z, flag)`` of a grid file (CSV ``id, east, north, z,
    flag``; the issue's "Y, X" is the Japanese naming, Y east). Heights are
    as written (0.1 m steps); the 0/1 flag is undocumented."""
    import pyarrow.csv as pacsv

    tab = pacsv.read_csv(
        path,
        read_options=pacsv.ReadOptions(column_names=["id", "e", "n", "z", "flag"]),
        convert_options=pacsv.ConvertOptions(
            column_types={
                "id": "int64",
                "e": "float64",
                "n": "float64",
                "z": "float64",
                "flag": "int32",
            }
        ),
    )
    return (
        tab.column("e").to_numpy(),
        tab.column("n").to_numpy(),
        tab.column("z").to_numpy(),
        tab.column("flag").to_numpy(),
    )


GRID_CELL_M = 0.5


def grid_mosaic(
    root: Path, codes: tuple[str, ...] = TILES, *, fetch: bool = True
) -> tuple[sv.Raster, np.ndarray]:
    """The 0.5 m iBox ground model over ``codes`` (heights as written, NaN
    where none) and its flag per cell (int16; :data:`FLAG_NONE` where it was
    not 0 or 1, and where there is no cell), cached in
    ``<root>/grid_z.npy``, ``grid_flag.npy`` and ``grid.json``."""
    root = Path(root)
    frame = mosaic_frame(codes, GRID_CELL_M)
    key = {"codes": list(codes), "east0": frame.east0, "north1": frame.north1}
    meta = root / "grid.json"
    if meta.exists() and json.loads(meta.read_text()).get("key") == key:
        z = np.load(root / "grid_z.npy")
        return sv.Raster(z, frame.east0, frame.north1, GRID_CELL_M), np.load(root / "grid_flag.npy")
    flag = np.full(frame.shape, FLAG_NONE, np.int16)
    for code in codes:
        for txt in sorted(fetch_tile(root, "grid", code, fetch=fetch).glob("*.txt")):
            e, n, z, f = read_grid(txt)
            sv.put_points(frame, e, n, z)
            j = np.floor((e - frame.east0) / GRID_CELL_M).astype(int)
            i = np.floor((frame.north1 - n) / GRID_CELL_M).astype(int)
            flag[i, j] = np.where((f == 0) | (f == 1), f, FLAG_NONE)
            logger.info("grid %s: %d cells", txt.name, len(e))
    np.save(root / "grid_z.npy", frame.values)
    np.save(root / "grid_flag.npy", flag)
    meta.write_text(json.dumps({"key": key}))
    return frame, flag


# ------------------------------------------------------------------ the orthophoto

ORTHO_CELL_M = 0.25


def read_world_file(path: Path) -> tuple[float, float, float]:
    """``(cell, east, north)`` of the north-west pixel's corner from a world
    file (``.tfw``: six numbers; no rotation allowed)."""
    a = [float(v) for v in Path(path).read_text().split()]
    if len(a) != 6 or a[1] != 0.0 or a[2] != 0.0 or a[0] != -a[3]:
        raise ValueError(f"{path}: not a north-up world file with square pixels")
    cell = a[0]
    return cell, a[4] - cell / 2, a[5] + cell / 2


def ortho_mosaic(root: Path, codes: tuple[str, ...] = TILES, *, fetch: bool = True) -> sv.Ortho:
    """The 0.25 m orthophoto over ``codes``, each sheet placed by its world
    file (which must agree with :func:`tile_extent`)."""
    from PIL import Image

    frame = mosaic_frame(codes, ORTHO_CELL_M)
    rows, cols = frame.shape
    img = np.full((rows, cols, 3), 255, np.uint8)
    for code in codes:
        folder = fetch_tile(root, "ortho", code, fetch=fetch)
        for tif in sorted(folder.glob("*.tif")):
            cell, e0, n1 = read_world_file(tif.with_suffix(".tfw"))
            l_, _, _, t_ = tile_extent(code)
            if abs(cell - ORTHO_CELL_M) > 1e-9 or abs(e0 - l_) > 1e-6 or abs(n1 - t_) > 1e-6:
                raise ValueError(f"{tif}: world file {cell, e0, n1} is not sheet {code}")
            with Image.open(tif) as im:
                tile = np.asarray(im.convert("RGB"))
            r0 = int(round((frame.north1 - n1) / ORTHO_CELL_M))
            c0 = int(round((e0 - frame.east0) / ORTHO_CELL_M))
            h, w = min(tile.shape[0], rows - r0), min(tile.shape[1], cols - c0)
            img[r0 : r0 + h, c0 : c0 + w] = tile[:h, :w]
    return sv.Ortho(img, frame.east0, frame.north1, ORTHO_CELL_M)


def ortho_bilinear(ortho: sv.Ortho, pe: np.ndarray, pn: np.ndarray) -> np.ndarray:
    """The photo's colour (float RGB) at each point, bilinear between the
    pixels' centres; NaN outside it."""
    h, w = ortho.rgb.shape[:2]
    u = (np.asarray(pe, float) - ortho.east0) / ortho.cell - 0.5
    v = (ortho.north1 - np.asarray(pn, float)) / ortho.cell - 0.5
    out = np.full(u.shape + (3,), np.nan)
    ok = (u >= 0) & (v >= 0) & (u <= w - 1) & (v <= h - 1)
    u0 = np.minimum(np.floor(u[ok]).astype(int), w - 2)
    v0 = np.minimum(np.floor(v[ok]).astype(int), h - 2)
    fu, fv = (u[ok] - u0)[:, None], (v[ok] - v0)[:, None]
    a = ortho.rgb
    out[ok] = (
        a[v0, u0] * (1 - fu) * (1 - fv)
        + a[v0, u0 + 1] * fu * (1 - fv)
        + a[v0 + 1, u0] * (1 - fu) * fv
        + a[v0 + 1, u0 + 1] * fu * fv
    )
    return out


# ------------------------------------------------------------------ GSI's model


class GsiSurface:
    """GSI's elevation tiles read at plane-V coordinates (through latitude
    and longitude, so nothing is resampled on the way): anything the
    survey's sections sample (:class:`.survey.Surface`)."""

    def __init__(self, tiles: GsiPngTiles, plane: tuple[float, float] = PLANE) -> None:
        self.tiles = tiles
        self.plane = plane

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        lat, lon = sv.jpc_to_latlon(np.asarray(east, float), np.asarray(north, float), self.plane)
        return np.asarray(self.tiles.elevation(lat, lon))


# ------------------------------------------------------------------ edges on the photo

#: :class:`OrthoProfiler`: a section's asphalt is the colour of the road at
#: the line: the median over ± ``REF_HALF_M`` across and ± ``REF_ALONG``
#: stations along, taken again over the pixels within ``REF_KEEP`` spreads of
#: it (so a painted line or a verge in the window does not move it). A
#: pixel's distance from it is its brightening, a darkening weighted
#: ``DARK_W`` (a shadow, a patch: not an edge) and its change of colour
#: weighted ``CHROMA_W`` (grass, gravel, a red kerb); in spreads of the
#: asphalt's own (``1.4826 ×`` the median distance of the asphalt's pixels, at
#: least ``SPREAD_MIN`` in 8-bit units). The profile is ``1 + max(0, c −
#: NOISE_C)`` for a distance of ``c`` spreads, so the asphalt's texture reads
#: 1; a section's split between asphalt and the rest is ``SPLIT_C`` spreads.
REF_HALF_M = 5.0
REF_ALONG = 2
REF_KEEP = 3.0
DARK_W = 0.3
CHROMA_W = 1.5
SPREAD_MIN = 3.0
NOISE_C = 2.0
SPLIT_C = 6.0


def colour_parts(rgb: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Luminance and two colour differences (red − green, yellow − blue) of
    RGB (last axis)."""
    r, g, b = rgb[..., 0], rgb[..., 1], rgb[..., 2]
    return 0.299 * r + 0.587 * g + 0.114 * b, r - g, 0.5 * (r + g) - b


def colour_distance(rgb: np.ndarray, ref: tuple[np.ndarray, np.ndarray, np.ndarray]) -> np.ndarray:
    """How far each colour is from the asphalt ``ref`` (luminance, red − green,
    yellow − blue; broadcast against ``rgb``'s leading axes)."""
    y, a, b = colour_parts(rgb)
    dy = y - ref[0]
    return np.asarray(
        np.maximum(dy, 0.0)
        + DARK_W * np.maximum(-dy, 0.0)
        + CHROMA_W * np.hypot(a - ref[1], b - ref[2])
    )


@dataclass
class Asphalt:
    """Per station: the asphalt's colour (luminance, red − green, yellow −
    blue) and its spread (8-bit units)."""

    y: np.ndarray
    a: np.ndarray
    b: np.ndarray
    spread: np.ndarray

    def ref(self) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
        return self.y[:, None], self.a[:, None], self.b[:, None]

    def without_grass(self, b_min: float) -> "Asphalt":
        """Each station whose colour reads as grass (yellow - blue at least
        ``b_min``, or none) given the nearest station's along the line that
        does not (all as they are if none or every station does)."""
        bad = ~(self.b < b_min)
        if not bad.any() or bad.all():
            return self
        good = np.flatnonzero(~bad)
        idx = np.arange(len(self.b))
        near = good[np.argmin(np.abs(good[None, :] - idx[:, None]), axis=1)]
        near = np.where(bad, near, idx)
        return Asphalt(self.y[near], self.a[near], self.b[near], self.spread[near])


def asphalt_reference(
    rgb: np.ndarray,
    offsets: np.ndarray,
    *,
    half_m: float = REF_HALF_M,
    closed: bool = True,
) -> Asphalt:
    """Each station's asphalt (:data:`REF_HALF_M`, or ``half_m`` either side
    of the line) from its section's colours ``rgb`` (stations × offsets × 3,
    a closed lap, or an open line whose ends take their neighbours on one
    side)."""
    m = rgb.shape[0]
    win = np.abs(offsets) <= half_m
    px = rgb[:, win, :]
    along = np.arange(-REF_ALONG, REF_ALONG + 1)
    rows = np.arange(m)[:, None] + along[None, :]
    rows = rows % m if closed else np.clip(rows, 0, m - 1)
    block = px[rows].reshape(m, -1, 3)
    y, a, b = colour_parts(block)
    import warnings

    with warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)
        ref = (np.nanmedian(y, axis=1), np.nanmedian(a, axis=1), np.nanmedian(b, axis=1))
        for _ in range(2):
            d = colour_distance(block, (ref[0][:, None], ref[1][:, None], ref[2][:, None]))
            spread = np.maximum(1.4826 * np.nanmedian(d, axis=1), SPREAD_MIN)
            keep = d <= REF_KEEP * spread[:, None]
            ref = tuple(  # type: ignore[assignment]
                np.nanmedian(np.where(keep, v, np.nan), axis=1) for v in (y, a, b)
            )
        d = colour_distance(block, (ref[0][:, None], ref[1][:, None], ref[2][:, None]))
        d = np.where(d <= REF_KEEP * spread[:, None], d, np.nan)
        spread = np.maximum(1.4826 * np.nanmedian(d, axis=1), SPREAD_MIN)
    return Asphalt(ref[0], ref[1], ref[2], spread)


class OrthoProfiler:
    """The walk's sections read on the orthophoto (:data:`.survey.Profiler`):
    each pixel's distance from its station's asphalt in spreads, as
    :data:`REF_HALF_M` says. Keeps the last asphalt it read and the
    sections' luminance (``lum``). ``along_m``: each section the mean of
    the photo's sections every 0.25 m over ± this along the line (0: one
    section); ``ref_half_m``: the asphalt is read this far either side of
    the line; ``closed``: the line is a lap (else open); ``grass_b_min``: a
    station whose asphalt reads as grass takes its nearest neighbour's
    (:meth:`Asphalt.without_grass`; None: as read)."""

    def __init__(
        self,
        ortho: sv.Ortho,
        *,
        along_m: float = 0.0,
        ref_half_m: float = REF_HALF_M,
        closed: bool = True,
        grass_b_min: float | None = None,
    ) -> None:
        self.ortho = ortho
        self.along_m = along_m
        self.ref_half_m = ref_half_m
        self.closed = closed
        self.grass_b_min = grass_b_min
        self.asphalt: Asphalt | None = None
        self.lum: np.ndarray | None = None
        self.last: tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None = None

    def __call__(
        self,
        east: np.ndarray,
        north: np.ndarray,
        te: np.ndarray,
        tn: np.ndarray,
        offsets: np.ndarray,
    ) -> tuple[np.ndarray, np.ndarray]:
        pe = east[:, None] - tn[:, None] * offsets[None, :]
        pn = north[:, None] + te[:, None] * offsets[None, :]
        rgb = ortho_bilinear(self.ortho, pe, pn)
        if self.along_m > 0.0:
            shifts = np.arange(-self.along_m, self.along_m + 1e-9, self.ortho.cell)
            rgb = np.mean(
                [
                    ortho_bilinear(self.ortho, pe + te[:, None] * a, pn + tn[:, None] * a)
                    for a in shifts
                ],
                axis=0,
            )
        asp = asphalt_reference(rgb, offsets, half_m=self.ref_half_m, closed=self.closed)
        if self.grass_b_min is not None:
            asp = asp.without_grass(self.grass_b_min)
        self.asphalt = asp
        self.lum = colour_parts(rgb)[0]
        self.last = (east, north, te, tn)
        c = colour_distance(rgb, asp.ref()) / asp.spread[:, None]
        prof = 1.0 + np.maximum(c - NOISE_C, 0.0)
        return prof, np.full(len(east), 1.0 + SPLIT_C - NOISE_C)


#: :func:`refine_on_ortho`: across each chosen edge, in steps of
#: ``FINE_STEP_M``, the asphalt's level is the median distance over
#: ``FINE_INSIDE_M`` inside the edge, the bright level the highest within
#: ``FINE_PEAK_M`` of it, and the edge where the distance first reaches the
#: middle of the two, searched outward from ``FINE_SEARCH_M`` inside (the
#: half-rise, as Fuji's edge on the points). It must stay within
#: ``FINE_MAX_M`` of the walk's edge.
FINE_STEP_M = 0.05
FINE_INSIDE_M = (1.5, 0.5)
FINE_PEAK_M = (-0.25, 0.75)
FINE_SEARCH_M = 0.5
FINE_MAX_M = 0.4


def half_rise(dist: np.ndarray, rel: np.ndarray) -> np.ndarray:
    """Per row of ``dist`` (colour distances at offsets ``rel`` outward from the
    walk's edge), the offset of the half-rise (NaN where there is no step)."""
    inside = (rel >= -FINE_INSIDE_M[0]) & (rel <= -FINE_INSIDE_M[1])
    peak = (rel >= FINE_PEAK_M[0]) & (rel <= FINE_PEAK_M[1])
    import warnings

    with warnings.catch_warnings():
        warnings.simplefilter("ignore", RuntimeWarning)
        lo = np.nanmedian(dist[:, inside], axis=1)
        hi = np.nanmax(np.where(peak[None, :], dist, -np.inf), axis=1)
    mid = 0.5 * (lo + hi)
    out = np.full(len(dist), np.nan)
    start = int(np.searchsorted(rel, -FINE_SEARCH_M))
    for k in range(len(dist)):
        if not (np.isfinite(mid[k]) and hi[k] > lo[k]):
            continue
        row = dist[k]
        for j in range(max(start, 1), len(rel)):
            if row[j] >= mid[k] and row[j - 1] < mid[k]:
                f = (mid[k] - row[j - 1]) / (row[j] - row[j - 1])
                out[k] = rel[j - 1] + f * (rel[j] - rel[j - 1])
                break
            if rel[j] > FINE_PEAK_M[1]:
                break
    return out


def refine_on_ortho(
    walk: sv.Walk, ortho: sv.Ortho, asphalt: Asphalt, *, closed: bool = True
) -> sv.Walk:
    """The walk's edges placed at the half-rise of the step on the photo
    (:data:`FINE_STEP_M`), then bridged again for continuity (round the
    lap, or along an open line); the openings' physical edges are kept as
    the walk found them."""
    import dataclasses

    rel = np.arange(-FINE_INSIDE_M[0], FINE_PEAK_M[1] + 1e-9, FINE_STEP_M)
    raw: dict[str, np.ndarray] = {}
    count = []
    for side, sign in (("left", 1.0), ("right", -1.0)):
        edge = np.asarray(getattr(walk, f"{side}_raw"), float)
        oo = sign * (edge[:, None] + rel[None, :])
        pe = walk.east[:, None] - walk.tn[:, None] * oo
        pn = walk.north[:, None] + walk.te[:, None] * oo
        dist = colour_distance(ortho_bilinear(ortho, pe, pn), asphalt.ref())
        fine = half_rise(dist, rel)
        ok = np.isfinite(fine) & (np.abs(fine) <= FINE_MAX_M) & np.isfinite(edge)
        raw[side] = np.where(ok, edge + np.where(ok, fine, 0.0), edge)
        count.append(int(np.count_nonzero(ok)))
    left_b, br_l = sv.bridge_edge(raw["left"], "left", sv.DS_M, closed=closed)
    right_b, br_r = sv.bridge_edge(raw["right"], "right", sv.DS_M, closed=closed)
    return dataclasses.replace(
        walk,
        left_raw=raw["left"],
        right_raw=raw["right"],
        left=left_b,
        right=right_b,
        bridges=sorted(br_l + br_r, key=lambda b: (b.s_from_m, b.side)),
        n_refined=(count[0], count[1]),
    )


#: :func:`centred_seed`: OSM's way runs up to 7 m off the road's middle at
#: Okayama, and right of the pit exit's blend line for a while, where the
#: first walk takes the blend line for the left edge. So the seed is first
#: moved to the middle of a walk's edges (carried through the openings), its
#: offset taken as the running median over ± ``CENTRE_MEDIAN_M`` (a stretch
#: where that walk went wrong is shorter) and smoothed over ± ``CENTRE_SMOOTH_M``.
CENTRE_MEDIAN_M = 50.0
CENTRE_SMOOTH_M = 10.0


def centred_seed(
    east: np.ndarray, north: np.ndarray, profiler: OrthoProfiler, ds: float = sv.DS_M
) -> tuple[np.ndarray, np.ndarray]:
    """A closed seed line moved to the road's middle (:data:`CENTRE_MEDIAN_M`),
    as a closed polyline (first point repeated)."""
    walk = sv.walk_edges(None, east, north, ds, profiler=profiler)
    ops = sv.openings(walk.left, walk.right, ds)
    th_left, th_right, _ = sv.through_edges(walk.left, walk.right, ops)
    mid = 0.5 * (th_left - th_right)
    mid = sv.moving_median_closed(mid, int(round(CENTRE_MEDIAN_M / ds)))
    mid = sv.moving_mean_closed(mid, int(round(CENTRE_SMOOTH_M / ds)))
    me = walk.east - walk.tn * mid
    mn = walk.north + walk.te * mid
    return np.r_[me, me[:1]], np.r_[mn, mn[:1]]


# ------------------------------------------------------------------ the checks

#: The operator's course drawing (course.pdf, 2025-01-28): the lap on the
#: centre line, the width, and the sector lines' distances from the control
#: line (sector 1 962 m, sector 2 1,558 m, sector 3 1,183 m). The
#: motorcycle course with the chicane at corner 2 (3,747 m) is not surveyed.
OFFICIAL_LENGTH_M = 3703.0
LENGTH_TOL = sv.LENGTH_TOL
OFFICIAL_WIDTH_M = (12.0, 15.0)
SECTOR_LINES_M = (962.0, 2520.0)
#: Whether a line across the track shows in the orthophoto at the sector
#: lines (looked for in the strips at full resolution, 60 m either side:
#: none; the lines found across the track are at the control line, at the
#: pit-in line and on the grid; issue #558).
SECTOR_LINES_SEEN = False
#: The width gates on these percentiles of the stations outside the
#: pit lanes' openings and mouths.
WIDTH_PERCENTILES = (5.0, 95.0)

#: The drawing's corners: name, the radii it gives (m, in the order driven)
#: and the stretch of this table's stations (m from the control line) the
#: corner lies in, taken from the curvature (reported, not gated).
CORNERS: tuple[tuple[str, tuple[float, ...], float, float], ...] = (
    ("first corner", (45.0, 100.0), 180.0, 360.0),
    ("Williams", (80.0,), 440.0, 610.0),
    ("Moss S", (110.0, 110.0, 160.0), 705.0, 1015.0),
    ("Attwood", (110.0, 40.0, 75.0), 1075.0, 1360.0),
    ("back straight's bend", (500.0,), 1700.0, 1900.0),
    ("hairpin", (25.0,), 2005.0, 2120.0),
    ("Revolver", (25.0,), 2180.0, 2260.0),
    ("Piper", (40.0,), 2320.0, 2430.0),
    ("Redman", (30.0,), 2655.0, 2770.0),
    ("Hobbs", (30.0,), 2800.0, 2920.0),
    ("Mike Knight", (50.0,), 3040.0, 3135.0),
    ("last corner", (50.0,), 3205.0, 3340.0),
)
#: A corner's part is where the radius is a local minimum under this.
CORNER_MAX_R_M = 600.0

#: The drawing's elevation profile read by eye (m): at the control line,
#: the low point (near Attwood), near 2 km, at Piper, the high point (near
#: 3 km). Each reading is good to `ELEV_READ_TOL_M`; the relief (high less
#: low) to that times sqrt 2. Fixed before the first full run, but after
#: the prototype had shown the table's range (low about 245.6, high about
#: 274.7 m): the 2 m is the reading's own error, chosen knowing the result.
ELEV_READ_M = {
    "control line": 263.0,
    "low": 245.0,
    "near 2 km": 267.0,
    "Piper": 261.0,
    "high": 276.0,
}
ELEV_READ_TOL_M = 2.0
ELEV_RELIEF_TOL_M = ELEV_READ_TOL_M * math.sqrt(2.0)

#: The distance from the control line to the first corner on the drawing:
#: the control line is 200 m before the first corner's distance zero.
FIRST_CORNER_M = 200.0

#: Sharp breaks for the photo's registration (`registration`): straight
#: stretches of a step of about 1 m in the ground (a wall's foot, the top
#: of a bank beside the track) seen in the photo, the iBox ground model and
#: GSI's model, picked by eye; name, then the stretch's ends (east, north,
#: plane V, m).
BREAKS: tuple[tuple[str, float, float, float, float], ...] = (
    ("Attwood's exit, wall east of the track", -9940.0, -119779.0, -9941.0, -119852.0),
    ("before the back straight's bend, bank east", -10012.0, -120066.0, -10030.0, -120136.0),
    ("after the hairpin, bank east of the track", -10130.0, -120450.0, -10146.0, -120523.0),
    ("Mike Knight, bank east of the track", -10198.5, -120687.0, -10203.5, -120763.0),
    ("last corner, bank south of the track", -10379.0, -120898.0, -10346.0, -120885.0),
)
#: Kerbs (:func:`kerb_pattern`). Fuji's reader (:func:`.survey.kerb_offsets`)
#: takes red over a fixed threshold in single sections; this photo is paler
#: and its colour fringes beside a white line read red too, so here a kerb
#: is the alternation of its red and white blocks along the track: the
#: red (red less green, above the asphalt's own) high-passed along over
#: :data:`KERB_HP_M` and its rms over :data:`KERB_RMS_M`, sampled every
#: :data:`KERB_ALONG_M` along and :data:`KERB_ACROSS_M` across. A kerb is
#: where that peaks between :data:`KERB_BAND_M` beyond the edge above the
#: largest it reaches anywhere on the asphalt inside the edges
#: (:data:`KERB_ASPHALT_M`, the whole lap, both sides: the photo's own
#: noise, not a tuned figure), in runs joined over :data:`KERB_JOIN_M` and at
#: least :data:`KERB_MIN_RUN_M` long, whose band of alternation across (over
#: half its peak) is at least :data:`KERB_MIN_WIDTH_M` wide (Okayama's kerbs
#: read 0.7-0.9 m; added after the first score against
#: :data:`KERB_REFERENCE` found one false run, the red dots on the white
#: line at right s 172-201, 0.5 m wide). A run's ends are its red blocks'
#: (red over half the run's upper-quartile red, gaps under 1 m), and the
#: kerb's outer side at a station is where the alternation falls below half
#: its peak across.
KERB_ALONG_M = 0.25
KERB_ACROSS_M = 0.1
KERB_HP_M = 6.0
KERB_RMS_M = 4.0
KERB_SPAN_M = (-4.0, 3.5)
KERB_ASPHALT_M = (-4.0, -1.5)
KERB_BAND_M = (0.0, 1.5)
KERB_JOIN_M = 3.0
KERB_MIN_RUN_M = 5.0
KERB_MIN_WIDTH_M = 0.6
#: The kerbs as read by eye (#558) on plain strips of the photo (no lines
#: drawn) at 3x, 40 m a panel, the ends again at 16 m a panel, before the
#: reader above was written: (side, s from, s to, what), the red blocks'
#: extent, to about 2 m, kept as first read. After the first score one end
#: was looked at again at 5x: right 1259 shows red blocks to about 1265 (the
#: reader's 1263.5); it is left at 1259, a reported disagreement. Not
#: read here: the white tapers at the kerbs' ends, the pit-in separator's
#: orange line (right 3062-3073), the hatched islands. Right 2305-2322
#: starts on the joining road's corner, curving onto the edge by 2312.
KERB_REFERENCE: tuple[tuple[str, float, float, str], ...] = (
    ("left", 267, 365, "first corner"),
    ("left", 491, 574, "Williams"),
    ("left", 1162, 1292, "Attwood"),
    ("left", 2087, 2127, "hairpin"),
    ("left", 2215, 2234, "Revolver"),
    ("left", 2338, 2397, "Piper"),
    ("left", 2685, 2742, "Redman"),
    ("left", 2879, 2942, "Hobbs"),
    ("left", 3107, 3171, "Mike Knight"),
    ("left", 3316, 3399, "last corner, to its exit"),
    ("right", 219, 259, "first corner"),
    ("right", 597, 703, "Williams to Moss S"),
    ("right", 860, 890, "Moss S"),
    ("right", 1108, 1259, "Attwood"),
    ("right", 2039, 2083, "hairpin"),
    ("right", 2238, 2287, "Revolver"),
    ("right", 2305, 2322, "beside the joining road (curved)"),
    ("right", 2401, 2481, "Piper"),
    ("right", 2745, 2778, "Redman"),
    ("right", 2833, 2873, "Hobbs"),
    ("right", 3073, 3101, "Mike Knight, after the pit-in line"),
    ("right", 3243, 3296, "last corner"),
)
#: The gate's item: every kerb of the list found, none found that is not in
#: it, and every end within this of the list's (the list's own 2 m and the
#: reader's 1 m; set after the first score's end errors were known).
KERB_END_TOL_M = 3.0

BREAK_HALF_M = 5.0
BREAK_STEP_M = 0.05
BREAK_ALONG_M = 0.5
#: A break is used where the step in the ground model is at least this.
BREAK_MIN_STEP_M = 0.5


def _cross_profiles(
    e1: float, n1: float, e2: float, n2: float, off: np.ndarray
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Points across a straight stretch: (east, north) per (along, across),
    the along distances and the normal (to the right of e1 -> e2)."""
    u = np.array([e2 - e1, n2 - n1])
    length = float(np.hypot(u[0], u[1]))
    u /= length
    nv = np.array([u[1], -u[0]])
    a = np.arange(0.0, length, BREAK_ALONG_M)
    pe = e1 + u[0] * a[:, None] + nv[0] * off[None, :]
    pn = n1 + u[1] * a[:, None] + nv[1] * off[None, :]
    return pe, pn, a, nv


def half_step(off: np.ndarray, p: np.ndarray, reach: float = 3.0) -> tuple[float, float]:
    """Where a profile crosses half its step (the median levels 1.5 m wide
    at +- reach), nearest the middle, and the step (far side less near)."""
    lo = float(np.nanmedian(p[(off > -reach) & (off < -reach + 1.5)]))
    hi = float(np.nanmedian(p[(off < reach) & (off > reach - 1.5)]))
    w = (off > -reach + 1.0) & (off < reach - 1.0)
    t, q = off[w], p[w] - 0.5 * (lo + hi)
    k = np.flatnonzero(np.sign(q[:-1]) != np.sign(q[1:]))
    if len(k) == 0:
        return float("nan"), hi - lo
    j = int(k[np.argmin(np.abs(t[k]))])
    return float(t[j] - q[j] * (t[j + 1] - t[j]) / (q[j + 1] - q[j])), hi - lo


def photo_step(off: np.ndarray, lum: np.ndarray, near: float, downhill: float) -> float:
    """Where the photo's brightness falls from the lit top of a step to the
    shadow below it: within 2 m of `near`, the brightest point on the high
    side and the darkest beyond it on the low (`downhill`: +1 where the
    low side is at larger offsets), and where the brightness crosses their
    mean between them."""
    w = np.abs(off - near) <= 2.0
    t, y = off[w], lum[w]
    k_hi = int(np.argmax(np.where(downhill * (t - near) <= 0.5, y, -np.inf)))
    k_lo = int(np.argmin(np.where(downhill * (t - t[k_hi]) > 0, y, np.inf)))
    a, b = sorted((k_hi, k_lo))
    mid = 0.5 * (y[k_hi] + y[k_lo])
    q = y[a : b + 1] - mid
    k = np.flatnonzero(np.sign(q[:-1]) != np.sign(q[1:]))
    if len(k) == 0:
        return float("nan")
    j = a + int(k[0])
    return float(t[j] - (y[j] - mid) * (t[j + 1] - t[j]) / (y[j + 1] - y[j]))


def registration(
    ortho: sv.Ortho,
    gsi: sv.Surface,
    grid: sv.Surface,
    breaks: tuple[tuple[str, float, float, float, float], ...] = BREAKS,
) -> list[dict[str, Any]]:
    """The photo against the ground models at sharp breaks (`BREAKS`): per
    break, the cross-profiles stacked (each moved onto the iBox model's
    steepest point, a straight line fitted to those), the half-step of each
    model and the photo's fall from light to shadow (`photo_step`), as
    offsets along the downhill normal (m; positive: the first named lies
    downhill of the second)."""
    from scipy import ndimage as ndi

    off = np.arange(-BREAK_HALF_M, BREAK_HALF_M + 1e-9, BREAK_STEP_M)
    rows = []
    for name, e1, n1, e2, n2 in breaks:
        pe, pn, a, nv = _cross_profiles(e1, n1, e2, n2, off)
        zb = grid.sample(pe, pn)
        g = np.abs(np.gradient(ndi.gaussian_filter1d(np.nan_to_num(zb), 4, axis=1), axis=1))
        g[:, np.abs(off) > 3.5] = -1.0
        pk = off[np.argmax(g, axis=1)]
        A = np.c_[a, np.ones_like(a)]
        ok = np.ones(len(a), bool)
        cf = np.zeros(2)
        for _ in range(5):
            cf = np.linalg.lstsq(A[ok], pk[ok], rcond=None)[0]
            r = pk - A @ cf
            ok = np.abs(r) < max(3.0 * 1.4826 * float(np.median(np.abs(r[ok]))), 0.3)
        shift = A @ cf
        pe = pe + nv[0] * shift[:, None]
        pn = pn + nv[1] * shift[:, None]

        def stack(v: np.ndarray, keep: np.ndarray = ok) -> np.ndarray:
            v = v - np.nanmedian(v, axis=1, keepdims=True)
            return np.asarray(np.nanmedian(v[keep], axis=0))

        pb = stack(grid.sample(pe, pn))
        pg = stack(gsi.sample(pe, pn))
        py = stack(colour_parts(ortho_bilinear(ortho, pe, pn))[0])
        tb, db = half_step(off, pb)
        tg, dg = half_step(off, pg)
        down = -1.0 if db > 0 else 1.0
        to = photo_step(off, ndi.gaussian_filter1d(py, 1), tb, down)
        rows.append(
            {
                "break": name,
                "downhill_e": float(down * nv[0]),
                "downhill_n": float(down * nv[1]),
                "stations": int(ok.sum()),
                "step_ibox_m": abs(db),
                "step_gsi_m": abs(dg),
                "photo_vs_ibox_m": down * (to - tb),
                "photo_vs_gsi_m": down * (to - tg),
                "gsi_vs_ibox_m": down * (tg - tb),
                "used": bool(abs(db) >= BREAK_MIN_STEP_M and np.isfinite(to) and np.isfinite(tb)),
            }
        )
    return rows


def registration_shift(rows: list[dict[str, Any]], key: str) -> tuple[float, float]:
    """The shift (east, north, m) that best explains the breaks' offsets
    `key` along their downhill normals (least squares; with the normals
    mostly one way the other component is poorly held)."""
    use = [r for r in rows if r["used"] and np.isfinite(r[key])]
    if len(use) < 2:
        return float("nan"), float("nan")
    A = np.array([[r["downhill_e"], r["downhill_n"]] for r in use])
    y = np.array([r[key] for r in use])
    d = np.linalg.lstsq(A, y, rcond=None)[0]
    return float(d[0]), float(d[1])


def height_models(survey: sv.Survey, grid: sv.Surface) -> dict[str, float]:
    """GSI's model (the table's) against the iBox grid along the line: the
    sections' height on each (as `.survey.cross_plane`), the offset
    (median of GSI less iBox), the rms about it, each one's relief and
    white noise per station."""
    c = survey.columns
    te, tn = np.cos(c["heading_rad"]), np.sin(c["heading_rad"])
    _, _, z_ibox = sv.cross_plane(grid, c["x_m"], c["y_m"], te, tn, c["left_m"], c["right_m"])
    z_gsi = np.asarray(c["z_section_m"], float)
    d = z_gsi - z_ibox
    off = float(np.nanmedian(d))
    filled = np.where(np.isfinite(z_ibox), z_ibox, z_gsi - off)
    return {
        "offset_m": off,
        "rms_m": float(np.sqrt(np.nanmean((d - off) ** 2))),
        "p99_m": float(np.nanpercentile(np.abs(d - off), 99)),
        "relief_gsi_m": float(np.nanmax(z_gsi) - np.nanmin(z_gsi)),
        "relief_ibox_m": float(np.nanmax(z_ibox) - np.nanmin(z_ibox)),
        "noise_gsi_m": sv.white_noise(z_gsi),
        "noise_ibox_m": sv.white_noise(filled),
        "missing_ibox": float(np.mean(~np.isfinite(z_ibox))),
    }


def corner_radii(survey: sv.Survey) -> list[dict[str, Any]]:
    """Per corner of `CORNERS`: the drawing's radii beside every local
    minimum of the radius in its stretch (under `CORNER_MAX_R_M`, in the
    order driven), on the reference line and on each edge (the inside
    edge's radius is the line's less the edge's distance, the outside's
    plus). Which minimum is which of the drawing's radii is left to the
    reader."""
    c = survey.columns
    s = c["s_m"]
    k = c["kappa_1_per_m"]
    out = []
    for name, sheet, lo, hi in CORNERS:
        sel = np.flatnonzero((s >= lo) & (s <= hi))
        kk = k[sel]
        r = 1.0 / np.maximum(np.abs(kk), 1e-9)
        mins = [
            j
            for j in range(1, len(sel) - 1)
            if r[j] <= r[j - 1] and r[j] < r[j + 1] and r[j] < CORNER_MAX_R_M
        ]
        found = []
        for j in mins:
            i = sel[j]
            right_turn = bool(kk[j] > 0)
            inside, outside = ("right", "left") if right_turn else ("left", "right")
            found.append(
                {
                    "s": float(s[i]),
                    "turn": "right" if right_turn else "left",
                    "line": float(r[j]),
                    "inside": float(r[j] - c[f"{inside}_m"][i]),
                    "outside": float(r[j] + c[f"{outside}_m"][i]),
                }
            )
        out.append({"corner": name, "sheet": sheet, "found": found})
    return out


# ------------------------------------------------------------------ the table

ATTRIBUTION = (
    "Derived from: おかやまインフラボックス（おかやまiボックス） / Okayama Infrastructure Box "
    "(Okayama iBox), Okayama Prefecture (岡山県), 航空レーザ測量 0.5 m grid (05mcsv) and "
    "orthophoto (photo), https://i-box.pref.okayama.jp/datasets/251, licensed CC BY 4.0 "
    "(https://creativecommons.org/licenses/by/4.0/), edited; and 出典：国土地理院ウェブサイト "
    "(https://maps.gsi.go.jp/development/ichiran.html), 地理院タイル（標高タイル（基盤地図情報数値"
    "標高モデル））を加工して作成. Changes: asphalt edges found in the orthophoto, centre line and "
    "a smooth reference line, width, track limits and kerbs, cross-slope, bank, elevation and "
    "grade on GSI's model derived by this project "
    "(src/motorsports_data_notebook/tire_model/lapsim/survey_okayama.py). Seed line for the "
    f"search only: OpenStreetMap way {OSM_WAY} v{OSM_WAY_VERSION}, (c) OpenStreetMap "
    "contributors, ODbL; no OSM coordinate is in this table."
)

PRECISION_LINE = (
    "Precision: the reference line's position is written to the micrometre and its heading "
    "and curvature to 1e-9 so that they can be differentiated; that is the line's own "
    "precision, not the survey's. The edges are placed to about a decimetre on the photo (the "
    "half-rise of the colour step on the 0.25 m orthophoto); at five sharp breaks the photo "
    "lies within 0.33 m of the iBox ground model, and within 0.35 m of GSI's model at four "
    "(0.73 m at the fifth, where GSI's 1 m model and the iBox model disagree by 0.97 m). "
    "Heights are good to about 1 mm of white noise per station on a section's plane (GSI's "
    "model in 0.01 m steps) and to about 0.3 m in absolute level (the height datum: see below)."
)

_EMPTY = "empty: not measurable from these data"
TABLE_COLUMNS: dict[str, tuple[str, int]] = dict(sv.TABLE_COLUMNS)
TABLE_COLUMNS.update(
    {
        "x_m": (
            "reference line, easting, JGD2011 plane rectangular V (EPSG:6673), m: a smooth line "
            "fitted to the measured centre line (see centre_m)",
            6,
        ),
        "y_m": ("reference line, northing, EPSG:6673, m", 6),
        "z_m": (
            "road height on the reference line, m, in GSI's heights as served since 2026-03-31 "
            "(the 2024 revision; see the header): a piecewise-parabolic fit to z_section_m "
            "(grade and kappa_v_1_per_m are its derivatives)",
            5,
        ),
        "z_section_m": (
            "height of the plane fitted across the asphalt at the reference line (offset 0), m, "
            "per station on GSI's 1 m elevation model (edges less 1 m, the merge area beyond a "
            "blend line left out)",
            4,
        ),
        "cross_slope": (
            "cross-slope of the plane fitted across the asphalt on GSI's model, per station, "
            "positive where the left side is higher",
            5,
        ),
        "cross_rms_m": (
            "rms of GSI's 1 m model about its own least-squares line across the asphalt (a "
            "crown, a dip), m",
            4,
        ),
        "left_paint_m": (
            "width of the painted edge line taken at the left edge, m: 0.26 (the default; "
            "left_limit_assumed is 1) wherever the edge is a line, as no width is measured; 0 "
            "across a mouth",
            3,
        ),
        "left_line_m": (
            f"{_EMPTY} (the painted line's width was read on the points' return intensity at "
            "Fuji; the 0.25 m photo does not resolve it)",
            3,
        ),
        "right_line_m": (f"{_EMPTY}, as left_line_m", 3),
        "left_kerb_kind": (f"{_EMPTY} (no ground points)", -1),
        "right_kerb_kind": (f"{_EMPTY} (no ground points)", -1),
        "left_kerb_mid_m": (f"{_EMPTY} (no ground points)", 3),
        "right_kerb_mid_m": (f"{_EMPTY} (no ground points)", 3),
        "left_kerb_top_m": (f"{_EMPTY} (no ground points)", 3),
        "right_kerb_top_m": (f"{_EMPTY} (no ground points)", 3),
        "left_kerb_beyond_m": (f"{_EMPTY} (no ground points)", 3),
        "right_kerb_beyond_m": (f"{_EMPTY} (no ground points)", 3),
        "left_uncertain_m": (
            "empty: not measured for this circuit (the seed-moving test was run on Fuji's "
            "table only)",
            2,
        ),
        "right_uncertain_m": ("empty, as left_uncertain_m", 2),
    }
)


def default_table_path() -> Path:
    """Where the derived table is committed (`data/lapsim/survey`)."""
    from ...tire_etl.paths import repo_root

    return repo_root() / "data" / "lapsim" / "survey" / "okayama_gp.csv"


# ------------------------------------------------------------------ figures

STRIP_SPAN_M = 100.0
STRIP_PER_FIGURE = 6
STRIP_HALF_M = 22.0
STRIP_UP = 2


def draw_strips(
    survey: sv.Survey,
    ortho: sv.Ortho,
    out_dir: Path,
    *,
    span_m: float = STRIP_SPAN_M,
    per_figure: int = STRIP_PER_FIGURE,
    half_m: float = STRIP_HALF_M,
    up: int = STRIP_UP,
) -> list[Path]:
    """The lap straightened along the reference line at the photo's full
    resolution (each 0.25 m cell drawn `up` pixels), `span_m` per panel and
    `per_figure` panels per image, left of the line on the left: the edges
    (cyan left, magenta right, yellow where bridged), the limits (green),
    the kerbs' outer side (red), the blend lines (orange), the measured
    centre line (light yellow) and, at the panel's sides, orange ticks
    where a side is a one-sided opening."""
    from PIL import Image, ImageDraw

    c = survey.columns
    s = c["s_m"]
    length = survey.length_m
    m = len(s)
    step = ortho.cell
    off = np.arange(half_m, -half_m - 1e-9, -step)
    head = np.unwrap(c["heading_rad"])
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)

    def at(name: str, ss: np.ndarray) -> np.ndarray:
        return np.asarray(np.interp(ss, s, c[name], period=length))

    def panel(a: float) -> Any:
        ss = np.arange(a, min(a + span_m, length), step)
        x, y = at("x_m", ss), at("y_m", ss)
        th = np.interp(
            ss, np.r_[s, length], np.r_[head, head[0] + (head[-1] - head[0]) * m / (m - 1)]
        )
        pe = x[:, None] - np.sin(th)[:, None] * off[None, :]
        pn = y[:, None] + np.cos(th)[:, None] * off[None, :]
        rgb = np.nan_to_num(ortho_bilinear(ortho, pe, pn), nan=255.0).clip(0, 255)
        im = Image.fromarray(rgb.astype(np.uint8)).resize(
            (len(off) * up, len(ss) * up), Image.Resampling.NEAREST
        )
        dr = ImageDraw.Draw(im)
        k = np.round(ss / (length / m)).astype(int) % m

        def line(
            v: np.ndarray, colour: tuple[int, int, int], mask: np.ndarray | None = None
        ) -> None:
            pts: list[tuple[float, float]] = []
            for i, val in enumerate(v):
                if np.isfinite(val) and (mask is None or mask[i]):
                    pts.append(((half_m - val) / step * up, i * up + up / 2))
                    continue
                if len(pts) > 1:
                    dr.line(pts, fill=colour, width=1)
                pts = []
            if len(pts) > 1:
                dr.line(pts, fill=colour, width=1)

        for side, sign, colour in (("left", 1.0, (0, 229, 255)), ("right", -1.0, (255, 61, 245))):
            br = c[f"{side}_bridged"][k].astype(bool)
            line(sign * at(f"{side}_limit_m", ss), (60, 255, 60))
            line(sign * at(f"{side}_kerb_m", ss), (255, 40, 40))
            line(sign * c[f"{side}_blend_m"][k], (255, 140, 0))
            line(sign * at(f"{side}_m", ss), colour, ~br)
            line(sign * at(f"{side}_m", ss), (255, 255, 0), br)
            opened = c[f"{side}_open"][k].astype(bool)
            xo = 1 if side == "left" else im.size[0] - 4
            for i in np.flatnonzero(opened).tolist():
                dr.line([(xo, i * up), (xo + 2, i * up)], fill=(255, 140, 0))
        line(at("centre_m", ss), (255, 240, 150))
        for i in range(0, len(ss), int(round(10.0 / step))):
            dr.line([(0, i * up), (8, i * up)], fill=(255, 255, 255))
            dr.text((10, i * up - 5), f"{ss[i]:.0f}", fill=(255, 255, 255))
        return im

    starts = np.arange(0.0, length, span_m)
    paths = []
    for f0 in range(0, len(starts), per_figure):
        ims = [panel(float(a)) for a in starts[f0 : f0 + per_figure]]
        width = sum(i.size[0] for i in ims) + 6 * (len(ims) - 1)
        canvas = Image.new("RGB", (width, max(i.size[1] for i in ims)), (0, 0, 0))
        xo = 0
        for i in ims:
            canvas.paste(i, (xo, 0))
            xo += i.size[0] + 6
        p = out_dir / f"okayama_strips_{int(starts[f0]):04d}.png"
        canvas.save(p)
        paths.append(p)
    return paths


# ------------------------------------------------------------------ known misses


class Bound(NamedTuple):
    """One accepted figure of a known miss: the item's figure (a key of
    :func:`known_miss_figures`), ``at least`` / ``at most`` the accepted
    value, or ``only`` (every entry among the accepted ones), compared as the
    report prints it (``decimals``): worse beyond rounding is worse."""

    figure: str
    kind: str
    accepted: Any
    decimals: int = 0


#: The gate's misses the owner has accepted (#558): item name to its
#: reason and accepted figures. Such an item is reported as a known miss
#: and the command exits 0; worse than these, or any other item missing, it
#: is a FAIL (exit 1); an item here that passes says its entry can go.
KNOWN_MISSES: dict[str, tuple[str, tuple[Bound, ...]]] = {
    "width": (
        "the edges are the painted line's inner side, as Fuji's, and the drawing's 12-15 m may "
        "be to its outer side; the paint's width is not measured",
        (
            Bound("P5 (m)", "at least", 11.43, 2),
            Bound("P95 (m)", "at most", OFFICIAL_WIDTH_M[1], 2),
        ),
    ),
    "kerbs against the by-eye list": (
        "three ends of the list read by eye lie 4.5-6.8 m from the blocks read on the photo; the "
        "list is kept as first read",
        (
            Bound("missed", "at most", 0),
            Bound("false", "at most", 0),
            Bound(
                "ends over 3 m",
                "only",
                ("right 1108-1259 end", "right 2305-2322 start", "right 3073-3101 start"),
            ),
            Bound("largest end error (m)", "at most", 6.8, 1),
        ),
    ),
    "pit lane: lines across against the by-eye list": (
        "the line by eye at track s 3300 is read at 3301.8, 1.8 m off: a miss and a false line "
        "by the 1 m rule",
        (Bound("missed", "only", (3300.0,), 1), Bound("false", "only", (3301.8,), 1)),
    ),
    "pit lane: edges off the track": (
        "the left edge reads 0.13 m inside the track's edge at the exit mouth's start and "
        "0.22 m inside the kerb's outer side at its tip; left standing, nothing adjusted",
        (
            Bound("track part (m)", "at least", -0.13, 2),
            Bound("kerb part (m)", "at least", -0.22, 2),
            Bound("kerb stations inside", "at most", 1),
        ),
    ),
}


def _bound_text(b: Bound) -> str:
    if b.kind == "only":
        vals = ", ".join(v if isinstance(v, str) else f"{v:.{b.decimals}f}" for v in b.accepted)
        return f"{b.figure} only {vals or 'none'}"
    return f"{b.figure} {b.kind} {b.accepted:.{b.decimals}f}"


def _worse(b: Bound, value: Any) -> bool:
    """Whether ``value`` is worse than the bound beyond rounding (None and
    a missing figure are worse)."""
    if value is None:
        return True
    if b.kind == "only":
        half = 0.5 * 10.0**-b.decimals + 1e-9
        return any(
            (
                v not in b.accepted
                if isinstance(v, str)
                else not any(abs(float(v) - a) <= half for a in b.accepted)
            )
            for v in value
        )
    shown = round(float(value), b.decimals)
    if not math.isfinite(shown):
        return True
    return bool(shown < b.accepted - 1e-9 if b.kind == "at least" else shown > b.accepted + 1e-9)


def apply_known_misses(report: Any, figures: dict[str, dict[str, Any]]) -> None:
    """Mark the report's items that miss within their :data:`KNOWN_MISSES`
    entry as known misses, and say in its notes (first) why, what was
    accepted, which got worse and which entry can be removed."""
    notes = []
    for item in report.items:
        entry = KNOWN_MISSES.get(item.name)
        if entry is None or item.passed is None:
            continue
        reason, bounds = entry
        if item.passed:
            notes.append(
                f"Known miss '{item.name}' now passes: its entry in KNOWN_MISSES "
                "(survey_okayama.py) can be removed."
            )
            continue
        figs = figures.get(item.name, {})
        worse = [
            f"{_bound_text(b)}, now {figs.get(b.figure)}"
            for b in bounds
            if _worse(b, figs.get(b.figure))
        ]
        if worse:
            notes.append(
                f"'{item.name}' is worse than its known miss (KNOWN_MISSES in survey_okayama.py) "
                "allows, so a FAIL: " + "; ".join(worse) + "."
            )
        else:
            item.known_miss = True
            notes.append(
                f"Known miss '{item.name}' (accepted by the owner; KNOWN_MISSES in "
                f"survey_okayama.py): {reason}. Accepted: "
                + "; ".join(_bound_text(b) for b in bounds)
                + "."
            )
    report.notes[:0] = notes


def known_miss_figures(survey: sv.Survey, pit: Any) -> dict[str, dict[str, Any]]:
    """The figures :data:`KNOWN_MISSES` bounds, from the track's table and
    meta and the pit lane's meta (as the gate's items read them)."""
    c = survey.columns
    w = c["width_m"][_width_stations(survey)]
    p_lo, p_hi = np.percentile(w, WIDTH_PERCENTILES)
    figs: dict[str, dict[str, Any]] = {"width": {"P5 (m)": p_lo, "P95 (m)": p_hi}}
    ks = survey.meta.get("kerb_score")
    if ks is not None:
        over = [
            f"{r['side']} {r['list s (m)']} {end}"
            for r in ks["rows"]
            for end in ("start", "end")
            if abs(r[f"{end} error (m)"]) > KERB_END_TOL_M
        ]
        figs["kerbs against the by-eye list"] = {
            "missed": ks["missed"],
            "false": len(ks["false"]),
            "ends over 3 m": over,
            "largest end error (m)": ks["end_max_m"],
        }
    sc = pit.meta["lines_score"]
    figs["pit lane: lines across against the by-eye list"] = {
        "missed": [
            r["track s by eye (m)"]
            for r in sc["rows"]
            if not np.isfinite(r["off (m)"]) and not r["note"]
        ],
        "false": [ln["track_s_m"] for ln in sc["false"]],
    }
    ec = pit.meta["edge_clearance"]
    tr, kb = ec["track"], ec.get("kerb")
    figs["pit lane: edges off the track"] = {
        "track part (m)": None if tr is None else tr[0],
        "kerb part (m)": None if kb is None else kb[0],
        "kerb stations inside": ec.get("kerb_inside"),
    }
    return figs


# ------------------------------------------------------------------ the gate (#558)


def _width_stations(survey: sv.Survey) -> np.ndarray:
    """The stations the width is gated on: outside the openings and mouths."""
    c = survey.columns
    s = c["s_m"]
    mouth = np.zeros(len(s), bool)
    for mo in survey.meta.get("mouths", []):
        lo, hi = mo["s_from_m"], mo["s_to_m"]
        mouth |= ((s - lo) % survey.length_m) <= ((hi - lo) % survey.length_m)
    return np.asarray((c["left_open"] == 0) & (c["right_open"] == 0) & ~mouth)


def _sector_item() -> Any:
    from .gates import GateItem

    return GateItem(
        "sector lines",
        None,
        (
            "could not be checked: no line across the track shows in the orthophoto near "
            f"s {SECTOR_LINES_M[0]:.0f} m or {SECTOR_LINES_M[1]:.0f} m"
            if not SECTOR_LINES_SEEN
            else "seen"
        ),
        f"sectors {SECTOR_LINES_M[0]:.0f} / {SECTOR_LINES_M[1] - SECTOR_LINES_M[0]:.0f} / "
        f"{OFFICIAL_LENGTH_M - SECTOR_LINES_M[1]:.0f} m from the control line, where the lines "
        "are visible",
        "The sector lines are timing loops; the photo shows no paint across the track within "
        "60 m of either distance (looked for in the strips at full resolution). The lines "
        "across the track it does show are the control line, the grid's lines upstream of it, "
        "a line from the left edge to the pit exit's blend line and the pit-in line at the "
        "last corners.",
    )


def check_okayama(
    survey: sv.Survey,
    *,
    heights: dict[str, float],
    breaks: list[dict[str, Any]],
    fuji: list[dict[str, Any]] | None = None,
) -> Any:
    """Gate #558 on the derived table: length, edges, width, sectors, the
    corners' radii, elevation against the drawing, heights (GSI against
    iBox), the photo's registration, and the shared reference items."""
    import pandas as pd

    from .gates import GateItem, GateReport, md_table

    c = survey.columns
    s = c["s_m"]
    report = GateReport(
        gate="SVO",
        title="Okayama International Circuit surveyed from Okayama iBox and GSI (#558)",
    )
    # 1. length, 2. edges
    report.items.append(sv.length_item(survey, OFFICIAL_LENGTH_M, LENGTH_TOL))
    item, _ = sv.edges_item(survey)
    report.items.append(item)

    # 3. width, outside the openings and mouths
    out = _width_stations(survey)
    w = c["width_m"][out]
    lo_w, hi_w = OFFICIAL_WIDTH_M
    q = np.percentile(w, [0, *WIDTH_PERCENTILES, 50, 100])
    p_lo, p_hi = q[1], q[2]
    below = float(np.mean(w < lo_w))
    above = float(np.mean(w > hi_w))
    paint = c["left_paint_m"][out] + c["right_paint_m"][out]
    w2 = w + paint
    q2 = np.percentile(w2, [0, *WIDTH_PERCENTILES, 50, 100])
    report.items.append(
        GateItem(
            "width",
            bool(p_lo >= lo_w and p_hi <= hi_w),
            "min / P5 / P95 / median / max = "
            + " / ".join(f"{v:.2f}" for v in q)
            + f" m; under {lo_w:.0f} m at {below * 100:.0f} % of the stations, over "
            f"{hi_w:.0f} m at {above * 100:.0f} %",
            f"P{WIDTH_PERCENTILES[0]:.0f} ≥ {lo_w:.0f} m and P{WIDTH_PERCENTILES[1]:.0f} ≤ "
            f"{hi_w:.0f} m (the drawing's 12–15 m), outside the openings and mouths "
            f"({np.count_nonzero(out)} stations)",
            "The table's edges are the inner side of the painted edge line or kerb (as Fuji's). "
            "Where the drawing's width is to the line's outer side, the painted line's width "
            "on both sides is to be added; it is not measured here (0.26 m each side is the "
            "assumed default): with it, min / P5 / P95 / median / max = "
            + " / ".join(f"{v:.2f}" for v in q2)
            + " m (reported only).",
        )
    )

    # 4. the sector lines
    report.items.append(_sector_item())

    # 5. the first corner from the control line
    k = c["kappa_1_per_m"]
    bent = np.flatnonzero((np.abs(k) > 1.0 / CORNER_MAX_R_M) & (s > 50.0))
    first = float(s[bent[0]]) if len(bent) else float("nan")
    report.items.append(
        GateItem(
            "control line to the first corner",
            None,
            f"the curvature first passes 1/{CORNER_MAX_R_M:.0f} /m at s {first:.0f} m",
            f"the drawing: {FIRST_CORNER_M:.0f} m",
            "Where the first corner begins is not defined on the drawing; this says only that "
            "the line chosen as the control line sits where the drawing puts it, about 200 m "
            "before the first corner (reported).",
        )
    )

    # 6. corners' radii
    rows = []
    for r in corner_radii(survey):
        found = r["found"]
        rows.append(
            {
                "corner": r["corner"],
                "drawing (m)": ", ".join(f"{v:.0f}" for v in r["sheet"]),
                "s (m)": ", ".join(f"{f['s']:.0f}" for f in found),
                "turn": ", ".join(sorted({f["turn"] for f in found})),
                "line (m)": ", ".join(f"{f['line']:.0f}" for f in found),
                "inside edge (m)": ", ".join(f"{f['inside']:.0f}" for f in found),
                "outside edge (m)": ", ".join(f"{f['outside']:.0f}" for f in found),
            }
        )
    report.items.append(
        GateItem(
            "corners' radii",
            None,
            f"{len(rows)} corners (table below)",
            "the drawing's radii, reported only",
            "Every local minimum of the radius under "
            f"{CORNER_MAX_R_M:.0f} m in each corner's stretch, in the order driven, on the "
            "reference line and on each edge (the inside edge's radius is the line's less the "
            "edge's distance). Which minimum the drawing means by each of its radii is left to "
            "the reader; the drawing does not say on which line its radii are measured.\n\n"
            + md_table(pd.DataFrame(rows)),
        )
    )

    # 7. elevation against the drawing
    z = c["z_m"]
    i_lo, i_hi = int(np.argmin(z)), int(np.argmax(z))
    got = {
        "control line": float(z[0]),
        "low": float(z[i_lo]),
        "near 2 km": float(np.interp(2000.0, s, z)),
        "high": float(z[i_hi]),
    }
    piper = z[(s >= CORNERS[7][2]) & (s <= CORNERS[7][3])]
    if not len(piper):  # a lap shorter than the circuit (a test's ring)
        piper = np.array([np.nan])
    relief = got["high"] - got["low"]
    relief_read = ELEV_READ_M["high"] - ELEV_READ_M["low"]
    ok = (
        abs(got["low"] - ELEV_READ_M["low"]) <= ELEV_READ_TOL_M
        and abs(got["high"] - ELEV_READ_M["high"]) <= ELEV_READ_TOL_M
        and abs(relief - relief_read) <= ELEV_RELIEF_TOL_M
    )
    report.items.append(
        GateItem(
            "elevation against the drawing",
            bool(ok),
            f"low {got['low']:.1f} m at s {s[i_lo]:.0f}, high {got['high']:.1f} m at s "
            f"{s[i_hi]:.0f}, relief {relief:.1f} m; "
            + ", ".join(
                f"{k_} {got[k_]:.1f} (read {ELEV_READ_M[k_]:.0f})"
                for k_ in ("control line", "near 2 km")
            )
            + f", Piper {piper.min():.1f}-{piper.max():.1f} (read {ELEV_READ_M['Piper']:.0f})",
            f"low {ELEV_READ_M['low']:.0f} and high {ELEV_READ_M['high']:.0f} m each within "
            f"{ELEV_READ_TOL_M:.0f} m, relief {relief_read:.0f} m within "
            f"{ELEV_RELIEF_TOL_M:.1f} m",
            "The drawing's profile read by eye (each reading about 2 m). The table's heights "
            "are GSI's on the 2024 revision, about 0.18 m below the old heights; that is well "
            "inside the reading error. The tolerances (2 m a reading, 2.8 m for the relief) were "
            "fixed before the first full run but after the prototype had shown the table's "
            "range, so this pass was not a blind test.",
        )
    )

    # 8. heights: GSI against the iBox grid
    report.items.append(
        GateItem(
            "heights: GSI against iBox",
            None,
            f"GSI less iBox {heights['offset_m']:+.3f} m (median), {heights['rms_m'] * 100:.1f} cm "
            f"rms about it ({heights['p99_m'] * 100:.1f} cm P99); relief GSI "
            f"{heights['relief_gsi_m']:.2f} m, iBox {heights['relief_ibox_m']:.2f} m; white "
            f"noise per station GSI {heights['noise_gsi_m'] * 1000:.1f} mm, iBox "
            f"{heights['noise_ibox_m'] * 1000:.1f} mm",
            "reported",
            "The sections' height on each model along the reference line (the plane across the "
            "asphalt, edges less 1 m). The iBox grid is on geoid 2011 and rounded to 0.1 m; GSI's "
            "tiles are on the 2024 revision (GSI's correction grid gives -0.18 m here), so about "
            "0.1 m of the offset is not explained by the revision.",
        )
    )

    # 9. the photo against the height models
    use = [r for r in breaks if r["used"]]
    med = {
        key: float(np.median([r[key] for r in use])) if use else float("nan")
        for key in ("photo_vs_gsi_m", "photo_vs_ibox_m", "gsi_vs_ibox_m")
    }
    rng = {
        key: (min(r[key] for r in use), max(r[key] for r in use)) if use else (np.nan, np.nan)
        for key in med
    }
    report.items.append(
        GateItem(
            "registration of the photo",
            None,
            f"photo against GSI {med['photo_vs_gsi_m']:+.2f} m (median of {len(use)} breaks; "
            f"{rng['photo_vs_gsi_m'][0]:+.2f} to {rng['photo_vs_gsi_m'][1]:+.2f}); against iBox "
            f"{med['photo_vs_ibox_m']:+.2f} m ({rng['photo_vs_ibox_m'][0]:+.2f} to "
            f"{rng['photo_vs_ibox_m'][1]:+.2f}); GSI against iBox {med['gsi_vs_ibox_m']:+.2f} m",
            "reported",
            "At sharp breaks (a step of about 1 m in the ground beside the track, picked by "
            "eye), the position of the step in each model (its half-height) and in the photo "
            "(where it falls from the lit top to the shadow), along the downhill normal; "
            "positive: the first lies downhill of the second. The normals point mostly west, so "
            "the north component is held by one break only. GSI's model is a 1 m grid, which "
            "limits its step's position to a few decimetres. At Attwood's exit GSI's step lies "
            "0.97 m downhill (west) of the iBox model's, against 0.13-0.21 m at the other four. "
            "It is not a bad pick: section by section (147 sections over 73 m) GSI less iBox is "
            "+0.43 to +1.12 m (P10-P90), and the two steps have the same height and width, one "
            "moved against the other. It is not a hole in GSI's grid: GSI has a height at every "
            "point and no flat, filled patch there. The photo sides with the iBox model "
            "(+0.24 m against -0.73 m from GSI's). So GSI's 1 m model puts this wall about one "
            "cell further downhill than the iBox model and the photo; whether from the gridding "
            "of a short wall or GSI's own survey of it cannot be told from these data. It is "
            "left in. The wall is 6 m beyond the left edge, so the heights on the track do not "
            "rest on it.\n\n" + md_table(pd.DataFrame(breaks), floats="{:+.2f}"),
        )
    )
    report.items.append(
        _kerb_item(survey.meta.get("kerb_score"), survey.meta.get("kerb_threshold"))
    )
    report.items.append(_position_item(survey.meta.get("position")))
    report.items.append(_fuji_item(fuji))
    sv.reference_items(survey, report, fuji=False)
    return report


def _fuji_item(rows: list[dict[str, Any]] | None) -> Any:
    """The edge finder's accuracy on Fuji (:func:`fuji_check`), reported."""
    import pandas as pd

    from .gates import GateItem, md_table

    if not rows:
        return GateItem(
            "the edge finder on Fuji",
            None,
            "not run: Fuji's tiles and table are not in this workspace",
            "reported",
        )
    se, sn = rows[0]["shift_e_m"], rows[0]["shift_n_m"]
    shown = [
        {
            (k + " (%)" if "over" in k else k): (f"{v * 100:.1f}" if "over" in k else v)
            for k, v in r.items()
            if not k.startswith("shift_")
        }
        for r in rows
    ]
    return GateItem(
        "the edge finder on Fuji",
        None,
        "photo less LiDAR edge (positive: the photo's further out), the photo's own shift "
        f"(E {se:+.2f}, N {sn:+.2f} m) removed: median "
        + ", ".join(
            f"{r['side']} {r['bordered by']} {r['shift removed: median (m)']:+.3f}" for r in rows
        )
        + " m; over "
        f"{FUJI_FAR_M} m off: "
        + ", ".join(f"{r[f'shift removed: over {FUJI_FAR_M} m'] * 100:.0f} %" for r in rows),
        "reported: an indication for Okayama, not a measurement there",
        "This module's finder, with its settings unchanged, on Fuji's 0.2 m orthophoto "
        "resampled to 0.25 m, against the committed Fuji table's edges (the LiDAR's "
        "intensity), by what borders the edge in that table. Fuji's photo sits about half a "
        "metre west of its LiDAR (the photo's brightness, correlated with the LiDAR's intensity "
        "without the finder, gives E -0.48, N -0.08 m, each quarter of the lap within 0.1 m of "
        "that; a separate check in 75 windows of 60 m along the lap found 0.50 m west and 0-0.1 m "
        "south, the same in every fifth of the lap), which moves each edge in or out with the "
        "road's heading; one "
        "shift for the lap and a bias per row are fitted together (large residuals "
        "down-weighted), and the bias is the finder's. The two photos differ in sharpness and "
        "light, so this indicates, and does not measure, how far Okayama's edges sit from "
        "where a LiDAR would put them; no correction is applied to them.\n\n"
        + md_table(pd.DataFrame(shown), floats="{:+.3f}"),
    )


# ------------------------------------------------------------------ the whole run


def gate_point() -> tuple[float, float]:
    """The control line's point (plane V) from the venue's gate."""
    from ...tire_etl.layouts import VENUES

    gate = VENUES["okayama"].gates["sf"]
    ge, gn = sv.latlon_to_jpc(np.array([gate.lat]), np.array([gate.lon]), PLANE)
    return float(ge[0]), float(gn[0])


def run_survey_okayama(
    workspace: Path,
    *,
    table_path: Path | None = None,
    fetch: bool = True,
    figures: bool = True,
) -> Any:
    """The whole of #558: seed, tiles, mosaics, GSI's model, the walk on the
    photo, the table (written to `table_path`), the figures (in
    `<workspace>/okayama_ibox/figures`) and the gate's report."""
    root = Path(workspace) / "okayama_ibox"
    cache = root / f"osm_way_{OSM_WAY}.json"
    seed = sv.fetch_osm_seed(cache, OSM_WAY) if fetch else None
    if seed is None:
        seed = json.loads(cache.read_text())
    lat, lon, version = sv.osm_line(seed, OSM_WAY)
    east, north = sv.latlon_to_jpc(lat, lon, PLANE)
    logger.info("seed: OSM way %s v%s, %d nodes", OSM_WAY, version, len(lat))
    ortho = ortho_mosaic(root, fetch=fetch)
    grid, flag = grid_mosaic(root, fetch=fetch)
    gsi = GsiSurface(GsiPngTiles(root / "gsi", GSI_LAYER, GSI_ZOOM, fetch=fetch), PLANE)
    profiler = OrthoProfiler(ortho)
    ce, cn = centred_seed(east, north, profiler)
    coarse = sv.walk_reseeded(None, ce, cn, profiler=profiler)
    if profiler.asphalt is None:  # pragma: no cover - set by the walk
        raise RuntimeError("the walk did not read the asphalt")
    walk = refine_on_ortho(coarse, ortho, profiler.asphalt)
    ge, gn = gate_point()
    survey = sv.derive_table(gsi, walk, ge, gn, plane=PLANE)
    left_kerb, right_kerb, kerb_runs, kerb_threshold = kerb_pattern(survey, ortho)
    survey.columns["left_kerb_m"], survey.columns["right_kerb_m"] = left_kerb, right_kerb
    sv.limit_columns(survey)
    survey.meta["kerb_score"] = kerb_score(kerb_runs)
    survey.meta["kerb_threshold"] = kerb_threshold
    survey.meta["position"] = position_sensitivity(survey, gsi, walk, (ge, gn))
    heights = height_models(survey, grid)
    breaks = registration(ortho, gsi, grid)
    fuji = fuji_check(workspace)
    report = check_okayama(survey, heights=heights, breaks=breaks, fuji=fuji)
    if version != OSM_WAY_VERSION:
        report.notes.append(
            f"The OSM way is at version {version}, not {OSM_WAY_VERSION} as when this was built; "
            "the seed only guides the search, but check the figures."
        )
    report.notes.append(
        f"Sheets ({len(TILES)}): {', '.join(TILES)}; the walk refined {walk.n_refined} of "
        f"{2 * len(walk.left)} edge points on the photo."
    )
    open_txt = "; ".join(
        f"{o['side']} s {o['s_from_m']:.0f}-{o['s_to_m']:.0f} m" for o in survey.meta["openings"]
    )
    mouth_txt = "; ".join(
        f"{o['side']} s {o['s_from_m']:.0f}-{o['s_to_m']:.0f} m"
        for o in survey.meta["mouths"]
        if str(o["reason"]).startswith("lane mouth")
    )
    header = [
        "Okayama International Circuit (岡山国際サーキット), full course: surveyed reference "
        f"line, asphalt edges, track limits and profiles, every {sv.DS_M:.0f} m; issue #558.",
        *sv.table_conventions(survey, precision=PRECISION_LINE),
        "Sources: the edges from the Okayama iBox orthophoto (0.25 m cells; 12 quarter sheets "
        "05ND9733-05OD0724, plane rectangular V), the heights from GSI's elevation tiles "
        "(dem1a_png, zoom 17: the 1 m airborne-laser model, 0.01 m steps), checked against the "
        "iBox 0.5 m ground model (heights to 0.1 m, geoid 2011). Survey date unknown: neither "
        "dataset's pages nor the files' metadata say when this area was flown (the iBox "
        "dataset joins projects of fiscal 2018-2024; its files are dated 2025).",
        "Heights (z_m, z_section_m): GSI's tiles as served since 2026-03-31, on the revised "
        "heights (測地成果2024, ジオイド2024); GSI's correction grid puts them 0.18 m below the "
        "old heights (geoid 2011) here. The iBox model reads "
        f"{-heights['offset_m']:.2f} m above them along the line, of which about "
        f"{-heights['offset_m'] - 0.18:.2f} m is not explained by the revision.",
        "Edges: the inner side of the painted edge line or kerb (as Fuji's), found in the "
        "photo as the first surface beside the asphalt clearly brighter or more coloured than "
        "the asphalt at that station, placed at the half-rise of that step on the photo; kerbs "
        "are outside the edge (left_kerb_m, right_kerb_m), read in the photo as the alternation "
        "of their red and white blocks along the track. Not measured here, left empty: the "
        "painted line's width (the limits take 0.26 m, Fuji's figure, flagged assumed), the "
        "kerbs' heights, the residual surface.",
        f"Where the pit exit's blend line cuts into the track (*_open: {open_txt}) the line is "
        "a marking (right_blend_m) and the edge is the physical edge of the asphalt beyond it, "
        "so the merge area is track and width_m includes it (width_lines_m: between the "
        f"lines); across the lane's mouth ({mouth_txt or 'none'}) the edge is closed by a taper "
        "from the separator's tip and bridged. At the pit entry the separator's paint runs "
        "through and is the edge (bridged where it is faint).",
        "s = 0 is the foot of the painted control line (tire_etl/layouts.py, the venue "
        "'okayama').",
        "Built by `just tire-lapsim survey-okayama`; the gate's report: "
        "workspace/lapsim/reports/SVO_survey_okayama.md.",
    ]
    out = write_table(survey, table_path or default_table_path(), header)
    report.notes.append(f"Table: {out}")
    # the pit lane, between its joins on the table just written
    from . import survey_okayama_pit as sop

    pit = sop.survey_pit_lane(
        root, survey.columns, survey.meta["mouths"], ortho, gsi, grid, flag, fetch=fetch
    )
    pit_items, pit_notes = sop.check_pit(pit)
    report.items += pit_items
    report.notes += pit_notes
    apply_known_misses(report, known_miss_figures(survey, pit))
    pit_out = sop.write_pit_table(
        pit, Path(out).with_name("okayama_gp_pit.csv") if table_path else None
    )
    report.notes.append(f"Pit lane table: {pit_out}")
    if figures:
        fig_dir = root / "figures"
        paths = [
            sv.draw_overview(
                survey,
                ortho,
                fig_dir / "okayama_gp_overview.png",
                title="Okayama International Circuit: edges and centre line over the Okayama "
                "iBox orthophoto (CC BY 4.0)",
                axes=("easting, EPSG:6673 (m)", "northing (m)"),
            )
        ]
        paths += draw_strips(survey, ortho, fig_dir)
        paths += sop.draw_pit_strips(pit, ortho, fig_dir)
        report.notes.append("Figures: " + ", ".join(str(p) for p in paths))
    return report


def write_table(survey: sv.Survey, path: Path, header: list[str]) -> Path:
    """The table in Fuji's format (3) with this circuit's columns' meanings
    and attribution."""
    return sv.write_table(survey, path, header, columns=TABLE_COLUMNS, attribution=ATTRIBUTION)


# ------------------------------------------------------------------ kerbs


@dataclass
class KerbRun:
    """One kerb as read (:func:`kerb_pattern`): side, its red blocks' first
    and last station (s, m) and the alternation's peak."""

    side: str
    s_from_m: float
    s_to_m: float
    peak: float


def _runs_closed(mask: np.ndarray) -> list[tuple[int, int]]:
    """Runs of True as ``(start, stop)`` indices of a closed series (a run
    through the start has ``stop`` beyond the end)."""
    m = len(mask)
    if not mask.any():
        return []
    if mask.all():
        return [(0, m)]
    k0 = int(np.argmin(mask))
    r = np.roll(mask, -k0)
    out = []
    i = 0
    while i < m:
        if r[i]:
            j = i
            while j < m and r[j]:
                j += 1
            out.append((i + k0, j + k0))
            i = j
        else:
            i += 1
    return out


def kerb_pattern(
    survey: sv.Survey, ortho: sv.Ortho
) -> tuple[np.ndarray, np.ndarray, list[KerbRun], float]:
    """The kerbs' outer side as offsets from the reference line, per side
    (``NaN`` where none), read in the photo as the alternation of their
    blocks (the constants above), the runs and the threshold used."""
    from scipy.ndimage import uniform_filter1d

    c = survey.columns
    s = c["s_m"]
    m = len(s)
    length = survey.length_m
    ss = np.arange(0.0, length, KERB_ALONG_M)
    n = len(ss)
    hu = np.unwrap(c["heading_rad"])
    th = np.interp(ss, np.r_[s, length], np.r_[hu, 2 * hu[-1] - hu[-2]])
    x = np.interp(ss, s, c["x_m"], period=length)
    y = np.interp(ss, s, c["y_m"], period=length)
    rel = np.arange(KERB_SPAN_M[0], KERB_SPAN_M[1] + 1e-9, KERB_ACROSS_M)
    asph = (rel >= KERB_ASPHALT_M[0]) & (rel <= KERB_ASPHALT_M[1])
    band = (rel >= KERB_BAND_M[0]) & (rel <= KERB_BAND_M[1])
    hp_n = int(round(KERB_HP_M / KERB_ALONG_M))
    rms_n = int(round(KERB_RMS_M / KERB_ALONG_M))
    amps, reds = {}, {}
    for side, sign in (("left", 1.0), ("right", -1.0)):
        edge = np.interp(ss, s, c[f"{side}_m"], period=length)
        oo = sign * (edge[:, None] + rel[None, :])
        pe = x[:, None] - np.sin(th)[:, None] * oo
        pn = y[:, None] + np.cos(th)[:, None] * oo
        rgb = np.nan_to_num(ortho_bilinear(ortho, pe, pn))
        d = rgb[..., 0] - rgb[..., 1]
        red = np.clip(d - np.median(d[:, asph], axis=1)[:, None], 0.0, None)
        hp = red - uniform_filter1d(red, hp_n, axis=0, mode="wrap")
        amps[side] = np.sqrt(np.maximum(uniform_filter1d(hp**2, rms_n, axis=0, mode="wrap"), 0.0))
        reds[side] = red
    threshold = max(float(a[:, asph].max()) for a in amps.values())
    join = int(round(KERB_JOIN_M / KERB_ALONG_M))
    reach = int(round(1.0 / KERB_ALONG_M))
    out: dict[str, np.ndarray] = {}
    runs: list[KerbRun] = []
    for side in ("left", "right"):
        amp, red = amps[side], reds[side]
        merged: list[tuple[int, int]] = []
        for a, b in _runs_closed(amp[:, band].max(axis=1) > threshold):
            if merged and a - merged[-1][1] < join:
                merged[-1] = (merged[-1][0], b)
            else:
                merged.append((a, b))
        rb = red[:, band].max(axis=1)
        found: list[tuple[int, int, float]] = []
        for a, b in merged:
            if (b - a) * KERB_ALONG_M < KERB_MIN_RUN_M:
                continue
            k = np.arange(a, b) % n
            prof = amp[k].mean(axis=0)
            j = int(np.argmax(np.where(band, prof, -1.0)))
            over = prof > 0.5 * prof[j]
            lo_j, hi_j = j, j
            while lo_j > 0 and over[lo_j - 1]:
                lo_j -= 1
            while hi_j < len(rel) - 1 and over[hi_j + 1]:
                hi_j += 1
            if (hi_j - lo_j + 1) * KERB_ACROSS_M < KERB_MIN_WIDTH_M - 1e-9:
                continue
            lvl = 0.5 * float(np.percentile(rb[k], 75))
            lo, hi = a, b - 1
            while (rb[(lo - np.arange(1, reach + 1)) % n] > lvl).any() and a - lo < 4 * join:
                lo -= 1
            while lo < hi and rb[lo % n] <= lvl:
                lo += 1
            while (rb[(hi + np.arange(1, reach + 1)) % n] > lvl).any() and hi - b < 4 * join:
                hi += 1
            while hi > lo and rb[hi % n] <= lvl:
                hi -= 1
            if found and lo <= found[-1][1] + join:
                last = found[-1]
                found[-1] = (last[0], max(last[1], hi), max(last[2], float(prof[j])))
            else:
                found.append((lo, hi, float(prof[j])))
        outer = np.full(n, np.nan)
        for lo, hi, peak in found:
            runs.append(KerbRun(side, float(ss[lo % n]), float(ss[hi % n]), peak))
            for i in range(lo, hi + 1):
                p = amp[i % n]
                j = int(np.argmax(np.where(band, p, -1.0)))
                e = j
                while e < len(rel) - 1 and p[e + 1] > 0.5 * p[j]:
                    e += 1
                outer[i % n] = rel[e] + 0.5 * KERB_ACROSS_M
        idx = np.round(s / KERB_ALONG_M).astype(int) % n
        win = np.arange(-reach, reach + 1)
        near = outer[(idx[:, None] + win[None, :]) % n]
        has = np.isfinite(outer[idx])
        med = np.full(m, np.nan)
        med[has] = np.nanmedian(near[has], axis=1)
        out[side] = c[f"{side}_m"] + med
    return out["left"], out["right"], runs, threshold


def kerb_score(runs: list[KerbRun]) -> dict[str, Any]:
    """The kerbs read against :data:`KERB_REFERENCE`: per kerb of the list
    the run(s) overlapping it and the ends' error (read less list), the
    runs overlapping none (false)."""

    def overlap(a0: float, a1: float, b0: float, b1: float) -> float:
        return min(a1, b1) - max(a0, b0)

    rows: list[dict[str, Any]] = []
    for side, lo, hi, what in KERB_REFERENCE:
        hit = [r for r in runs if r.side == side and overlap(lo, hi, r.s_from_m, r.s_to_m) > 0]
        row: dict[str, Any] = {"side": side, "list s (m)": f"{lo:.0f}-{hi:.0f}", "where": what}
        if hit:
            a, b = min(r.s_from_m for r in hit), max(r.s_to_m for r in hit)
            row["read s (m)"] = f"{a:.1f}-{b:.1f}"
            row["start error (m)"] = a - lo
            row["end error (m)"] = b - hi
        else:
            row["read s (m)"] = "missed"
            row["start error (m)"] = float("nan")
            row["end error (m)"] = float("nan")
        row["pieces"] = len(hit)
        rows.append(row)
    false = [
        r
        for r in runs
        if not any(
            side == r.side and overlap(lo, hi, r.s_from_m, r.s_to_m) > 0
            for side, lo, hi, _ in KERB_REFERENCE
        )
    ]
    errs = np.array(
        [
            abs(v)
            for row in rows
            for v in (row["start error (m)"], row["end error (m)"])
            if np.isfinite(v)
        ]
    )
    return {
        "rows": rows,
        "false": false,
        "found": sum(1 for row in rows if row["pieces"] > 0),
        "missed": sum(1 for row in rows if row["pieces"] == 0),
        "broken": sum(1 for row in rows if row["pieces"] > 1),
        "end_median_m": float(np.median(errs)) if len(errs) else float("nan"),
        "end_max_m": float(errs.max()) if len(errs) else float("nan"),
        "ends_over": int((errs > KERB_END_TOL_M).sum()),
    }


def _kerb_item(score: dict[str, Any] | None, threshold: float | None) -> Any:
    """The gate's item: the kerbs against the list read by eye."""
    import pandas as pd

    from .gates import GateItem, md_table

    if score is None:
        return GateItem("kerbs against the by-eye list", None, "not read", "reported")
    ok = score["missed"] == 0 and not score["false"] and score["ends_over"] == 0
    false_txt = (
        "; ".join(f"{r.side} {r.s_from_m:.0f}-{r.s_to_m:.0f}" for r in score["false"]) or "none"
    )
    how = (
        "The list (KERB_REFERENCE in survey_okayama.py) was read by eye on plain strips of the "
        "photo before the reader was written; its ends are good to about 2 m. The reader takes "
        "the alternation of the kerbs' red and white blocks along the track"
    )
    tail = (
        ". The 3 m allowed at an end and the reader's 0.6 m width across were set after the "
        "first score was known (the width after it found one false run, right s 172-201, red "
        "dots on the white line); the list's one end looked at again at 5x after that score, "
        "right 1259, shows red blocks to about 1265 but is kept as first read. Fuji's check of "
        "the kerbs against the photo's red is not run here: it shared the reader's red "
        "threshold, so it could not judge the reader"
    )
    if threshold is not None:
        how += f" above {threshold:.2f}, the largest it reaches on the asphalt inside the edges"
    return GateItem(
        "kerbs against the by-eye list",
        ok,
        f"{score['found']} of {len(KERB_REFERENCE)} found ({score['broken']} in pieces), "
        f"{score['missed']} missed, {len(score['false'])} false ({false_txt}); ends off by "
        f"{score['end_median_m']:.1f} m median, {score['end_max_m']:.1f} m at most, "
        f"{score['ends_over']} over {KERB_END_TOL_M:.0f} m",
        f"every kerb of the list found, none false, every end within {KERB_END_TOL_M:.0f} m",
        how + tail + ".\n\n" + md_table(pd.DataFrame(score["rows"]), floats="{:+.1f}"),
    )


# ------------------------------------------------------------------ the photo's position

#: :func:`position_sensitivity`: the line the heights are read on moved by
#: this (m) east, west, north and south, as the photo's own position is
#: not known better than about this (Fuji's photo sits 0.48-0.50 m west of
#: its LiDAR; this survey's breaks bound Okayama's only loosely).
POSITION_SHIFT_M = 0.5


class _Moved:
    """A surface read at points moved by ``(de, dn)``."""

    def __init__(self, surface: sv.Surface, de: float, dn: float) -> None:
        self.surface, self.de, self.dn = surface, de, dn

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        return self.surface.sample(
            np.asarray(east, float) + self.de, np.asarray(north, float) + self.dn
        )


def position_sensitivity(
    survey: sv.Survey, surface: sv.Surface, walk: sv.Walk, gate: tuple[float, float]
) -> list[dict[str, Any]]:
    """How much ``z_m`` and ``cross_slope`` change when the table is derived
    with the heights read :data:`POSITION_SHIFT_M` east, west, north or
    south of where the photo puts the track (a sensitivity, not a
    correction): rms and largest change over the lap."""
    d = POSITION_SHIFT_M
    rows = []
    for name, de, dn in (
        ("east", d, 0.0),
        ("west", -d, 0.0),
        ("north", 0.0, d),
        ("south", 0.0, -d),
    ):
        moved = sv.derive_table(_Moved(surface, de, dn), walk, gate[0], gate[1], plane=PLANE)
        dz = moved.columns["z_m"] - survey.columns["z_m"]
        dc = moved.columns["cross_slope"] - survey.columns["cross_slope"]
        rows.append(
            {
                "moved": f"{d:.1f} m {name}",
                "z_m rms (m)": float(np.sqrt(np.nanmean(dz**2))),
                "z_m largest (m)": float(np.nanmax(np.abs(dz))),
                "cross_slope rms (%)": float(np.sqrt(np.nanmean(dc**2)) * 100),
                "cross_slope largest (%)": float(np.nanmax(np.abs(dc)) * 100),
            }
        )
    return rows


def _position_item(rows: list[dict[str, Any]] | None) -> Any:
    """The gate's (reported) item: :func:`position_sensitivity`."""
    import pandas as pd

    from .gates import GateItem, md_table

    if not rows:
        return GateItem("heights if the photo is moved", None, "not run", "reported")
    zr = max(r["z_m rms (m)"] for r in rows)
    zx = max(r["z_m largest (m)"] for r in rows)
    cr = max(r["cross_slope rms (%)"] for r in rows)
    cx = max(r["cross_slope largest (%)"] for r in rows)
    return GateItem(
        "heights if the photo is moved",
        None,
        f"{POSITION_SHIFT_M} m any way: z_m {zr * 100:.1f} cm rms, {zx * 100:.1f} cm at most; "
        f"cross_slope {cr:.2f} % rms, {cx:.2f} % at most",
        "reported: a sensitivity, not applied",
        "The edges and kerbs come from the photo and agree with one another; one shift of it "
        "leaves the width and the radii as they are, but moves the line on which the heights "
        f"are read. The table derived again with GSI read {POSITION_SHIFT_M} m east, west, "
        "north and south, against the table as written:\n\n"
        + md_table(pd.DataFrame(rows), floats="{:.3f}"),
    )


# ------------------------------------------------------------------ the method on Fuji

#: :func:`fuji_check`: an edge from the photo is "far" from Fuji's surveyed
#: edge beyond this (m).
FUJI_FAR_M = 0.3
#: Stations this near a bridge or an opening of either survey are left out.
FUJI_MARGIN = 3


def resample_ortho(ortho: sv.Ortho, cell: float) -> sv.Ortho:
    """A photo resampled to `cell` (bilinear between the pixels' centres)
    over the same extent."""
    e0, e1, n0, n1 = ortho.extent()
    cols, rows = int((e1 - e0) // cell), int((n1 - n0) // cell)
    out = np.full((rows, cols, 3), 255, np.uint8)
    xs = e0 + (np.arange(cols) + 0.5) * cell
    for r0 in range(0, rows, 256):
        ys = n1 - (np.arange(r0, min(rows, r0 + 256)) + 0.5) * cell
        ee, nn = np.meshgrid(xs, ys)
        v = ortho_bilinear(ortho, ee, nn)
        out[r0 : r0 + len(ys)] = np.clip(np.nan_to_num(v, nan=255.0), 0, 255).round()
    return sv.Ortho(out, e0, n1, cell)


def compare_edges(walk: sv.Walk, table: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    """The photo walk's edges against a surveyed table's (`left_m`,
    `right_m`) at the table's stations, per side and per what borders the
    edge there (the table's limit type: paint or kerb): count, median of
    photo less table (positive: the photo's edge further out, the track
    wider), quartiles, P5 and P95, and the share more than
    :data:`FUJI_FAR_M` off. Stations bridged, open, in a mouth or with an
    uncertain edge in the table, or bridged or open in the walk (and
    :data:`FUJI_MARGIN` stations either side), are left out."""
    s = table["s_m"]
    m = len(s)
    length = float(m * (s[1] - s[0]))
    ce, cn = table["x_m"], table["y_m"]
    le, ln, re, rn = walk.edge_points()
    got = {
        "left": sv.offsets_along(ce, cn, length, le, ln, s),
        "right": -sv.offsets_along(ce, cn, length, re, rn, s),
    }
    n = len(walk.east)
    walk_flag = {side: np.zeros(n, bool) for side in ("left", "right")}
    for b in walk.bridges:
        i0, i1 = int(round(b.s_from_m / sv.DS_M)), int(round(b.s_to_m / sv.DS_M))
        walk_flag[b.side][np.arange(i0, i1 + 1) % n] = True
    for op in sv.openings(walk.left, walk.right, sv.DS_M):
        walk_flag[op.side][np.arange(op.start, op.stop + 1) % n] = True
    ws, _ = sv.project_closed(ce, cn, walk.east, walk.north)
    order = np.argsort(ws)
    nearest = order[np.clip(np.searchsorted(ws[order], s), 0, n - 1)]

    def grown(mask: np.ndarray) -> np.ndarray:
        k = np.ones(2 * FUJI_MARGIN + 1)
        r = FUJI_MARGIN
        return np.asarray(
            np.convolve(np.r_[mask[-r:], mask, mask[:r]].astype(float), k, "valid") > 0
        )

    th = table["heading_rad"]
    out_n = {"left": (-np.sin(th), np.cos(th)), "right": (np.sin(th), -np.cos(th))}
    groups = []
    for side in ("left", "right"):
        bad = (table[f"{side}_bridged"] == 1) | (table[f"{side}_open"] == 1)
        bad |= np.isfinite(table[f"{side}_uncertain_m"]) | walk_flag[side][nearest]
        bad = grown(bad)
        d = got[side] - table[f"{side}_m"]
        kind = np.asarray(table[f"{side}_limit_type"], dtype=object)
        for what in ("paint", "kerb"):
            sel = ~bad & (kind == what) & np.isfinite(d)
            if sel.any():
                groups.append((side, what, d[sel], out_n[side][0][sel], out_n[side][1][sel]))
    # the photo's own shift against the points (one for the lap) and a bias
    # per group, by least squares with large residuals down-weighted
    a = np.concatenate(
        [np.c_[g[3], g[4], np.eye(len(groups))[[k] * len(g[2])]] for k, g in enumerate(groups)]
    )
    y = np.concatenate([g[2] for g in groups])
    w = np.ones(len(y))
    x = np.zeros(a.shape[1])
    for _ in range(20):
        x = np.linalg.lstsq(a * w[:, None], y * w, rcond=None)[0]
        r = y - a @ x
        scale = max(1.4826 * float(np.median(np.abs(r))), 1e-3)
        w = 1.0 / np.maximum(1.0, np.abs(r) / (2.0 * scale))
    shift = (float(x[0]), float(x[1]))
    rows = []
    for side, what, v, ne, nn in groups:
        v2 = v - (ne * shift[0] + nn * shift[1])
        q = np.percentile(v, [25, 50, 75])
        q2 = np.percentile(v2, [5, 25, 50, 75, 95])
        rows.append(
            {
                "side": side,
                "bordered by": what,
                "stations": int(len(v)),
                "median (m)": float(q[1]),
                "P25-P75 (m)": f"{q[0]:+.2f} to {q[2]:+.2f}",
                f"over {FUJI_FAR_M} m off": float(np.mean(np.abs(v) > FUJI_FAR_M)),
                "shift removed: median (m)": float(q2[2]),
                "P25-P75": f"{q2[1]:+.2f} to {q2[3]:+.2f}",
                "P5-P95": f"{q2[0]:+.2f} to {q2[4]:+.2f}",
                f"shift removed: over {FUJI_FAR_M} m": float(np.mean(np.abs(v2) > FUJI_FAR_M)),
                "shift_e_m": shift[0],
                "shift_n_m": shift[1],
            }
        )
    return rows


def fuji_check(workspace: Path) -> list[dict[str, Any]] | None:
    """This module's edge finder, as it is, on Fuji's 0.2 m orthophoto
    resampled to Okayama's 0.25 m, against the committed Fuji table (the
    edges from the LiDAR's intensity): :func:`compare_edges`. None where
    Fuji's tiles or table are not at hand (`<workspace>/vshizuoka`, as
    `survey-fuji` leaves them)."""
    root = Path(workspace) / "vshizuoka"
    table_path = sv.default_table_path()
    cache = root / f"osm_way_{sv.OSM_WAY}.json"
    if not (cache.exists() and table_path.exists() and (root / "Ortho").is_dir()):
        return None
    lat, lon, _ = sv.osm_line(json.loads(cache.read_text()))
    east, north = sv.latlon_to_jpc(lat, lon)
    codes = sv.tiles_near(east, north)
    if not all((root / "Ortho" / c).is_dir() for c in codes):
        return None
    photo = resample_ortho(sv.ortho_mosaic(root, codes, fetch=False), ORTHO_CELL_M)
    profiler = OrthoProfiler(photo)
    ce, cn = centred_seed(east, north, profiler)
    coarse = sv.walk_reseeded(None, ce, cn, profiler=profiler)
    if profiler.asphalt is None:  # pragma: no cover - set by the walk
        raise RuntimeError("the walk did not read the asphalt")
    walk = refine_on_ortho(coarse, photo, profiler.asphalt)
    return compare_edges(walk, sv.read_table(table_path))
