"""A surveyed Fuji GP course from the VIRTUAL SHIZUOKA airborne LiDAR (#251).

Shizuoka Prefecture's 2019 airborne survey (flown 4–5 January 2020) is
open data under a dual licence, CC BY 4.0 or ODbL; this project uses it
under CC BY 4.0 (:data:`ATTRIBUTION`, ``data/lapsim/survey/README.md``). This
module turns it into the course's two asphalt edges, a smooth reference
line, width, track limits, kerbs, cross-slope, bank, elevation and grade
every metre (``just tire-lapsim survey-fuji``, :func:`run_survey`):

1. **Tiles.** The 1/500 map sheets (``08ME39rc``: plane VIII, 300 m north
   by 400 m east each) within :data:`TILE_BUFFER_M` of the seed line are
   fetched into ``workspace/lapsim/vshizuoka/<product>/`` and each archive
   is unpacked into its own directory: ``Grid`` (the 0.5 m ground model as
   text), ``Ground`` (LAS 1.2 ground points with return intensity) and
   ``Ortho`` (0.2 m orthophoto, for the kerbs and the figures). Nothing of them is
   committed, and nothing in them is run: LAS is read as a memory map
   with numpy (:func:`read_las`).
2. **Rasters.** The 0.5 m model is mosaicked as it is; the ground returns'
   intensity is averaged into the same cells, the flight lines levelled
   first (:func:`build_mosaics`, :func:`strip_pairs`, :func:`solve_gains`).
3. **Walk.** OpenStreetMap's way of the GP course (:data:`OSM_WAY`) gives a
   line to walk. At every metre a section across it is read, and every
   place where the surface brightens outward is a candidate edge on that
   side (:func:`side_candidates`: a painted line, a kerb, grass, a wall;
   the walk stops at a wall's band of no ground return); the path of least
   cost round the lap picks one per station, continuous and the innermost
   it can hold (:func:`choose_edge`). Each chosen edge is then placed on
   the ground points themselves, at the half-rise of the intensity step
   (:func:`refine_walk`), and what is still out of line or missing is
   bridged and listed (:func:`bridge_edge`). Kerbs, paved run-off and pit
   lanes lie outside the edge. Where a pit lane's blend line cuts into the
   track (a one-sided opening, :func:`openings`) the walk's edge is the
   line; it is kept as a marking, and the edge there is the physical edge
   of the asphalt beyond it (:func:`opening_outer`, placed on the points
   too), closed across a lane's mouth by a taper from the separator's tip
   (:func:`physical_edge`): the merge area is track.
4. **Line.** The centre line is the midpoint of the two edges, smoothed
   and resampled every :data:`DS_M` from the start/finish gate; through a
   one-sided opening it is taken to the edge outside the opening carried
   across, so that it bends with neither the blend line nor the widening.
   Across it the ground model gives the cross-slope (a least-squares line
   across the asphalt, positive where the **left side is higher**, as
   :mod:`.bank`) and the plane's height (:func:`cross_plane`).
5. **Reference line and profiles.** A smooth line is fitted to the
   measured centre line (:func:`.survey_line.fit_line`) and everything is
   re-expressed along it: the edges as offsets, the measured centre line as
   ``centre_m``, the heading and curvature written to differentiate; the
   height (piecewise parabolic), grade, vertical curvature, bank and twist
   are fitted to the sections' planes (:func:`reference_columns`). Any
   line on the track is read along it by :mod:`.survey_path`.
6. **Limits and kerbs.** The painted line's width per run, the kerbs from
   the orthophoto (searched from the paint's outer side), the painted
   islands at the pit lanes' mouths, the track limit and its kind
   (:func:`limit_columns`, :data:`LIMIT_DEFINITION`), and each kerb's
   height profile from the ground points (:func:`kerb_heights`). The photo
   as published lies about half a metre west of the LiDAR (#572), so it is
   moved onto it first: its shift is measured by correlating its brightness
   with the intensity along the lap (:func:`photo_shift`), and the one
   moved photo (:meth:`Ortho.moved`, its corner only) is what the kerbs, the
   islands, the red check, the paint and the figures read.

The table (:func:`write_table`) carries the attribution in its header;
:func:`check_survey` is the gate of #251. After the pit lane's table
(:mod:`.survey_pit`), the road's surface off each table's per-station
plane is gridded beside it as an optional layer (:mod:`.survey_residual`).
Coordinates: JGD2011 plane rectangular VIII (EPSG:6676; ``x`` east and ``y`` north here, as the LAS
files have them) and JGD2011 latitude/longitude (:func:`jpc_to_latlon`,
Krüger's series to 5th order, no external library). JGD2011 is a fixed
frame: where GSI revised coordinates after the 2011 earthquake (Aomori to
Kanagawa, Yamanashi, Nagano, Gifu, Toyama and Ishikawa) its epoch is 2011,
elsewhere it keeps JGD2000's values, epoch 1997.0. Shizuoka is not in
that list as GSI describes it, so the epoch here is probably 1997.0; this
was not checked further. Against a GPS position today the frame is off by
the crustal motion since then (decimetres).
"""

from __future__ import annotations

import json
import logging
import math
import urllib.request
import zipfile
from dataclasses import dataclass, field
from pathlib import Path
from collections.abc import Callable
from typing import Any, Protocol

import numpy as np

from . import survey_line, survey_path
from .gates import Bound, apply_known_misses

logger = logging.getLogger(__name__)

# ------------------------------------------------------------------ sources

BASE_URL = "https://virtual-shizuoka.s3.ap-northeast-1.amazonaws.com/2019/LP"
#: The 1/5000 sheet the circuit lies in (plane VIII).
SHEET = "08ME39"
PRODUCTS = ("Grid", "Ground", "Ortho")
#: The OSM way of the GP course and the version the seed was read from.
OSM_WAY = 148622740
OSM_WAY_VERSION = 9
OSM_URL = "https://api.openstreetmap.org/api/0.6/way/{way}/full.json"
USER_AGENT = "lapsim-survey/1.0 (python-urllib)"

ATTRIBUTION = (
    "Derived from: VIRTUAL SHIZUOKA 静岡県 富士山南東部・伊豆東部 点群データ (2019 LP: Ground, "
    "Grid), Shizuoka Prefecture (静岡県), "
    "https://www.geospatial.jp/ckan/dataset/shizuoka-2019-pointcloud, "
    "licensed CC BY 4.0 (https://creativecommons.org/licenses/by/4.0/; the data is dual-licensed "
    "CC BY 4.0 / ODbL and is used here under CC BY 4.0). Changes: asphalt edges found in the "
    "ground points' return intensity, centre line and a smooth reference line, width, track "
    "limits, kerbs and their heights, cross-slope, bank, elevation and grade derived by this "
    "project (src/motorsports_data_notebook/tire_model/lapsim/survey.py). "
    "Seed line for the search only: OpenStreetMap way 148622740 v9, "
    "(c) OpenStreetMap contributors, ODbL; no OSM coordinate is in this table."
)

# ------------------------------------------------------------------ parameters

#: Plane rectangular coordinate systems: origin (latitude, longitude) and
#: scale. VIII (EPSG:6676 in JGD2011) holds Fuji; V (EPSG:6673), origin
#: 36° N 134° 20′ E, holds Okayama (:mod:`.survey_okayama`).
PLANE_VIII = (36.0, 138.5)
PLANE_V = (36.0, 134.0 + 20.0 / 60.0)
SCALE_M0 = 0.9999
#: 1/500 sheet size within the 1/5000 sheet ``08ME39`` (north, east) and the
#: sheet's north-west corner (plane x north, y east).
TILE_N_M, TILE_E_M = 300.0, 400.0
SHEET_TOP_N, SHEET_LEFT_E = -69000.0, 36000.0
#: A tile is fetched when the seed line passes within this of it.
TILE_BUFFER_M = 100.0
#: A class-1 point within this of the ground model is a ground return.
GROUND_DZ_M = 0.2
#: Raster cell (the ground model's) and the walk's step.
CELL_M = 0.5
DS_M = 1.0
#: The section across the line: out to this either side, in steps of this.
SECTION_HALF_M = 30.0
SECTION_STEP_M = 0.25
#: The seed line is smoothed over ± this before it is walked (OSM's nodes
#: are 7–12 m apart).
SEED_SMOOTH_M = 7.0
#: Continuity of an edge along the lap: a station whose offset leaves the
#: running median over ± ``CONT_WINDOW_M`` by more than ``CONT_JUMP_M`` is an
#: outlier; runs of outliers are bridged.
CONT_WINDOW_M = 25.0
CONT_JUMP_M = 0.75
#: Smoothing of the edges and of the centre line along the lap (± metres,
#: moving mean).
SMOOTH_M = 3.0
#: Cross-slope: a least-squares line through the ground model between the
#: edges, leaving this margin inside each edge (kerbs, the paint).
SLOPE_MARGIN_M = 1.0
#: Grade over ± this along the line.
GRADE_HALF_M = 5.0


# ------------------------------------------------------------------ coordinates

_A_M = 6_378_137.0
_F = 1.0 / 298.257222101  # GRS80 (JGD2011)


def _series(n: float) -> tuple[float, list[float], list[float], list[float]]:
    """Krüger's series to 5th order: rectifying radius over ``a`` and the
    α (forward), β (inverse) and δ (latitude from conformal) coefficients."""
    n2, n3, n4, n5 = n**2, n**3, n**4, n**5
    a_bar = (1 + n2 / 4 + n4 / 64) / (1 + n)
    alpha = [
        n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180 - 127 * n5 / 288,
        13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440 + 281 * n5 / 630,
        61 * n3 / 240 - 103 * n4 / 140 + 15061 * n5 / 26880,
        49561 * n4 / 161280 - 179 * n5 / 168,
        34729 * n5 / 80640,
    ]
    beta = [
        n / 2 - 2 * n2 / 3 + 37 * n3 / 96 - n4 / 360 - 81 * n5 / 512,
        n2 / 48 + n3 / 15 - 437 * n4 / 1440 + 46 * n5 / 105,
        17 * n3 / 480 - 37 * n4 / 840 - 209 * n5 / 4480,
        4397 * n4 / 161280 - 11 * n5 / 504,
        4583 * n5 / 161280,
    ]
    delta = [
        2 * n - 2 * n2 / 3 - 2 * n3 + 116 * n4 / 45 + 26 * n5 / 45,
        7 * n2 / 3 - 8 * n3 / 5 - 227 * n4 / 45 + 2704 * n5 / 315,
        56 * n3 / 15 - 136 * n4 / 35 - 1262 * n5 / 105,
        4279 * n4 / 630 - 332 * n5 / 35,
        4174 * n5 / 315,
    ]
    return a_bar, alpha, beta, delta


_N = _F / (2.0 - _F)
_ABAR, _ALPHA, _BETA, _DELTA = _series(_N)


def _tm_raw(lat: np.ndarray, dlon: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Gauss–Krüger ``(north, east)`` in metres on the unit scale, from the
    equator and the central meridian."""
    phi = np.radians(lat)
    lam = np.radians(dlon)
    k = 2.0 * math.sqrt(_N) / (1.0 + _N)
    t = np.sinh(np.arctanh(np.sin(phi)) - k * np.arctanh(k * np.sin(phi)))
    xi_p = np.arctan2(t, np.cos(lam))
    eta_p = np.arctanh(np.sin(lam) / np.sqrt(1.0 + t * t))
    xi, eta = xi_p.copy(), eta_p.copy()
    for j, a in enumerate(_ALPHA, start=1):
        xi = xi + a * np.sin(2 * j * xi_p) * np.cosh(2 * j * eta_p)
        eta = eta + a * np.cos(2 * j * xi_p) * np.sinh(2 * j * eta_p)
    return _A_M * _ABAR * xi, _A_M * _ABAR * eta


_NORTH0 = float(_tm_raw(np.array([PLANE_VIII[0]]), np.array([0.0]))[0][0])


def _north0(plane: tuple[float, float]) -> float:
    """The meridian arc from the equator to the plane's origin (unit scale)."""
    if plane[0] == PLANE_VIII[0]:
        return _NORTH0
    return float(_tm_raw(np.array([plane[0]]), np.array([0.0]))[0][0])


def latlon_to_jpc(
    lat: np.ndarray, lon: np.ndarray, plane: tuple[float, float] = PLANE_VIII
) -> tuple[np.ndarray, np.ndarray]:
    """JGD2011 latitude/longitude to plane rectangular ``plane`` (VIII by
    default): ``(east, north)`` in metres (for VIII EPSG:6676's easting and
    northing, for :data:`PLANE_V` EPSG:6673's)."""
    north, east = _tm_raw(np.asarray(lat, float), np.asarray(lon, float) - plane[1])
    return SCALE_M0 * east, SCALE_M0 * (north - _north0(plane))


def jpc_to_latlon(
    east: np.ndarray, north: np.ndarray, plane: tuple[float, float] = PLANE_VIII
) -> tuple[np.ndarray, np.ndarray]:
    """The inverse of :func:`latlon_to_jpc`: ``(lat, lon)`` in degrees."""
    xi = (np.asarray(north, float) / SCALE_M0 + _north0(plane)) / (_A_M * _ABAR)
    eta = np.asarray(east, float) / SCALE_M0 / (_A_M * _ABAR)
    xi_p, eta_p = xi.copy(), eta.copy()
    for j, b in enumerate(_BETA, start=1):
        xi_p = xi_p - b * np.sin(2 * j * xi) * np.cosh(2 * j * eta)
        eta_p = eta_p - b * np.cos(2 * j * xi) * np.sinh(2 * j * eta)
    chi = np.arcsin(np.sin(xi_p) / np.cosh(eta_p))
    phi = chi.copy()
    for j, d in enumerate(_DELTA, start=1):
        phi = phi + d * np.sin(2 * j * chi)
    lam = np.arctan2(np.sinh(eta_p), np.cos(xi_p))
    return np.degrees(phi), plane[1] + np.degrees(lam)


# ------------------------------------------------------------------ map sheets


def tile_code(row: int, col: int) -> str:
    """The 1/500 sheet ``row`` sheets south and ``col`` east of the 1/5000
    sheet's north-west corner (0–9 each)."""
    if not (0 <= row <= 9 and 0 <= col <= 9):
        raise ValueError(f"sheet ({row}, {col}) is outside {SHEET}")
    return f"{SHEET}{row}{col}"


def tile_extent(code: str) -> tuple[float, float, float, float]:
    """``(east_min, east_max, north_min, north_max)`` of a 1/500 sheet."""
    if not code.startswith(SHEET) or len(code) != len(SHEET) + 2:
        raise ValueError(f"not a 1/500 sheet of {SHEET}: {code!r}")
    row, col = int(code[-2]), int(code[-1])
    top = SHEET_TOP_N - TILE_N_M * row
    left = SHEET_LEFT_E + TILE_E_M * col
    return left, left + TILE_E_M, top - TILE_N_M, top


def tiles_near(east: np.ndarray, north: np.ndarray, buffer_m: float = TILE_BUFFER_M) -> list[str]:
    """The sheets that a line through the points (closed or not, densified
    to 1 m here) passes within ``buffer_m`` of, sorted."""
    e, n = _densify(np.asarray(east, float), np.asarray(north, float), 1.0)
    out: set[str] = set()
    for de in (-buffer_m, 0.0, buffer_m):
        for dn in (-buffer_m, 0.0, buffer_m):
            rows = np.floor((SHEET_TOP_N - (n + dn)) / TILE_N_M).astype(int)
            cols = np.floor((e + de - SHEET_LEFT_E) / TILE_E_M).astype(int)
            ok = (rows >= 0) & (rows <= 9) & (cols >= 0) & (cols <= 9)
            out |= {tile_code(int(r), int(c)) for r, c in zip(rows[ok], cols[ok])}
    return sorted(out)


def _densify(x: np.ndarray, y: np.ndarray, step: float) -> tuple[np.ndarray, np.ndarray]:
    xs, ys = [x[:1]], [y[:1]]
    for i in range(len(x) - 1):
        d = math.hypot(x[i + 1] - x[i], y[i + 1] - y[i])
        k = max(1, int(math.ceil(d / step)))
        f = np.arange(1, k + 1) / k
        xs.append(x[i] + (x[i + 1] - x[i]) * f)
        ys.append(y[i] + (y[i + 1] - y[i]) * f)
    return np.concatenate(xs), np.concatenate(ys)


# ------------------------------------------------------------------ fetching


def _get(url: str, timeout_s: float = 120.0) -> bytes:
    req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
    with urllib.request.urlopen(req, timeout=timeout_s) as resp:
        return bytes(resp.read())


def fetch_tile(root: Path, product: str, code: str) -> Path:
    """Download one sheet of ``product`` (once) into
    ``<root>/<product>/<code>.zip`` and unpack it into its own directory
    ``<root>/<product>/<code>/``; returns that directory. Members are
    unpacked by their base name only (no paths from the archive)."""
    if product not in PRODUCTS:
        raise ValueError(f"unknown product {product!r}")
    folder = Path(root) / product
    folder.mkdir(parents=True, exist_ok=True)
    archive = folder / f"{code}.zip"
    download(f"{BASE_URL}/{product}/08/ME/{code[4:6]}/{code}.zip", archive)
    return unpack(archive, folder / code)


def download(url: str, archive: Path) -> Path:
    """Fetch ``url`` into ``archive`` once (through a ``.part`` file, so that an
    interrupted download is not taken for a whole one)."""
    archive = Path(archive)
    if not archive.exists():
        archive.parent.mkdir(parents=True, exist_ok=True)
        logger.info("fetching %s", url)
        part = archive.with_suffix(archive.suffix + ".part")
        req = urllib.request.Request(url, headers={"User-Agent": USER_AGENT})
        with urllib.request.urlopen(req, timeout=300) as resp, part.open("wb") as out:
            while chunk := resp.read(1 << 20):
                out.write(chunk)
        part.rename(archive)
    return archive


def unpack(archive: Path, target: Path) -> Path:
    """Unpack a zip archive into its own directory ``target`` (once): members
    by their base name only (no paths from the archive, no hidden files);
    nothing in it is run."""
    target = Path(target)
    if not target.exists() or not any(target.iterdir()):
        target.mkdir(parents=True, exist_ok=True)
        with zipfile.ZipFile(archive) as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                name = Path(info.filename).name
                if not name or name.startswith("."):
                    continue
                with zf.open(info) as src, (target / name).open("wb") as dst:
                    while chunk := src.read(1 << 20):
                        dst.write(chunk)
    return target


def fetch_osm_seed(cache: Path, way: int = OSM_WAY) -> dict[str, Any]:
    """The OSM way ``way`` (default :data:`OSM_WAY`) with its nodes (the
    API's ``full.json``), fetched once and cached; :func:`run_survey` notes
    it when the way is no longer at the version it was built from."""
    cache = Path(cache)
    if not cache.exists():
        cache.parent.mkdir(parents=True, exist_ok=True)
        cache.write_bytes(_get(OSM_URL.format(way=way)))
    data: dict[str, Any] = json.loads(cache.read_text())
    return data


def osm_line(data: dict[str, Any], way: int = OSM_WAY) -> tuple[np.ndarray, np.ndarray, int]:
    """``(lat, lon, version)`` of the way's nodes in order, from an OSM API
    ``/full.json`` answer."""
    nodes = {e["id"]: e for e in data["elements"] if e["type"] == "node"}
    ways = [e for e in data["elements"] if e["type"] == "way" and e["id"] == way]
    if not ways:
        raise ValueError(f"way {way} is not in the answer")
    ids = ways[0]["nodes"]
    lat = np.array([nodes[i]["lat"] for i in ids], float)
    lon = np.array([nodes[i]["lon"] for i in ids], float)
    return lat, lon, int(ways[0].get("version", -1))


# ------------------------------------------------------------------ reading tiles

_LAS_FORMATS = {
    # format id: (record length, offset of RGB or None)
    0: 20,
    1: 28,
    2: 26,
    3: 34,
}


@dataclass
class LasPoints:
    east: np.ndarray
    north: np.ndarray
    z: np.ndarray
    intensity: np.ndarray
    classification: np.ndarray
    #: The flight line a point was recorded on (LAS point source ID).
    source: np.ndarray
    #: Scan angle rank, degrees (negative: left of the flight direction).
    scan_angle: np.ndarray


def read_las(path: Path, *, mmap: bool = True) -> LasPoints:
    """The points of a LAS 1.0–1.4 file of point format 0–3 (coordinates
    scaled, intensity, the class's low five bits). Reads the file as a
    memory map; nothing is executed or interpreted beyond the header."""
    path = Path(path)
    with path.open("rb") as fh:
        head = fh.read(375)
    if head[:4] != b"LASF":
        raise ValueError(f"{path} is not a LAS file")
    offset = int.from_bytes(head[96:100], "little")
    fmt = head[104] & 0x3F
    rec_len = int.from_bytes(head[105:107], "little")
    n = int.from_bytes(head[107:111], "little")
    if n == 0 and head[25] >= 4 and len(head) >= 255:
        n = int.from_bytes(head[247:255], "little")
    if fmt not in _LAS_FORMATS or rec_len < _LAS_FORMATS[fmt]:
        raise ValueError(f"{path}: point format {fmt} / record {rec_len} B not supported")
    scale = np.frombuffer(head[131:155], "<f8")
    origin = np.frombuffer(head[155:179], "<f8")
    dtype = np.dtype(
        {
            "names": ["x", "y", "z", "intensity", "flags", "cls", "angle", "source"],
            "formats": ["<i4", "<i4", "<i4", "<u2", "u1", "u1", "i1", "<u2"],
            "offsets": [0, 4, 8, 12, 14, 15, 16, 18],
            "itemsize": rec_len,
        }
    )
    rec: np.ndarray
    if mmap:
        rec = np.memmap(path, dtype=dtype, mode="r", offset=offset, shape=(n,))
    else:
        with path.open("rb") as fh:
            fh.seek(offset)
            rec = np.frombuffer(fh.read(n * rec_len), dtype=dtype, count=n)
    return LasPoints(
        east=rec["x"] * scale[0] + origin[0],
        north=rec["y"] * scale[1] + origin[1],
        z=rec["z"] * scale[2] + origin[2],
        intensity=np.asarray(rec["intensity"], dtype=np.float32),
        classification=np.asarray(rec["cls"]) & 0x1F,
        source=np.asarray(rec["source"]),
        scan_angle=np.asarray(rec["angle"]),
    )


class Surface(Protocol):
    """Anything heights are read from at plane coordinates: a :class:`Raster`,
    or GSI's tiles read through latitude and longitude
    (:class:`.survey_okayama.GsiSurface`)."""

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray: ...


@dataclass
class Raster:
    """A north-up grid: ``values[i, j]`` is the cell whose centre is
    ``east0 + (j + 0.5)·cell`` east and ``north1 − (i + 0.5)·cell`` north."""

    values: np.ndarray
    east0: float
    north1: float
    cell: float = CELL_M

    @property
    def shape(self) -> tuple[int, int]:
        return (int(self.values.shape[0]), int(self.values.shape[1]))

    def sample(self, east: np.ndarray, north: np.ndarray) -> np.ndarray:
        """Bilinear between cell centres; NaN outside the grid or next to a
        NaN cell."""
        east, north = np.asarray(east, float), np.asarray(north, float)
        u = (east - self.east0) / self.cell - 0.5
        v = (self.north1 - north) / self.cell - 0.5
        rows, cols = self.shape
        out = np.full(np.broadcast(u, v).shape, np.nan)
        ok = (u >= 0) & (v >= 0) & (u <= cols - 1) & (v <= rows - 1)
        u0 = np.minimum(np.floor(u[ok]).astype(int), cols - 2)
        v0 = np.minimum(np.floor(v[ok]).astype(int), rows - 2)
        fu, fv = u[ok] - u0, v[ok] - v0
        a = self.values
        out[ok] = (
            a[v0, u0] * (1 - fu) * (1 - fv)
            + a[v0, u0 + 1] * fu * (1 - fv)
            + a[v0 + 1, u0] * (1 - fu) * fv
            + a[v0 + 1, u0 + 1] * fu * fv
        )
        return out


def mosaic_frame(codes: list[str], cell: float = CELL_M) -> Raster:
    """An empty (NaN) raster covering every sheet in ``codes``."""
    ext = np.array([tile_extent(c) for c in codes])
    e0, e1, n0, n1 = ext[:, 0].min(), ext[:, 1].max(), ext[:, 2].min(), ext[:, 3].max()
    rows, cols = int(round((n1 - n0) / cell)), int(round((e1 - e0) / cell))
    return Raster(np.full((rows, cols), np.nan, dtype=np.float32), float(e0), float(n1), cell)


def put_points(raster: Raster, east: np.ndarray, north: np.ndarray, value: np.ndarray) -> None:
    """Write point values into the cells containing them (the last value
    wins; for gridded data whose points are cell centres)."""
    j = np.floor((np.asarray(east) - raster.east0) / raster.cell).astype(int)
    i = np.floor((raster.north1 - np.asarray(north)) / raster.cell).astype(int)
    rows, cols = raster.shape
    ok = (i >= 0) & (i < rows) & (j >= 0) & (j < cols)
    raster.values[i[ok], j[ok]] = np.asarray(value)[ok]


def read_grid_text(path: Path) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """The ground model's text tile: ``east north height`` per line."""
    arr = np.loadtxt(path, dtype=np.float64, ndmin=2)
    if arr.shape[1] < 3:
        raise ValueError(f"{path}: expected three columns")
    return arr[:, 0], arr[:, 1], arr[:, 2]


def near_ground(pts: LasPoints, dem: Raster | None, max_dz_m: float = GROUND_DZ_M) -> np.ndarray:
    """Points of class 1 or 2 within ``max_dz_m`` of the ground model (the
    Ground product leaves a share of the road's own returns in class 1;
    measured on the main straight: about half, at a median of 6 mm above
    the model). Without a model, class 2 only."""
    if dem is None:
        return np.asarray(pts.classification == 2)
    keep = np.isin(pts.classification, (1, 2))
    dz = np.full(len(keep), np.inf)
    dz[keep] = np.abs(pts.z[keep] - dem.sample(pts.east[keep], pts.north[keep]))
    return np.asarray(keep & (dz <= max_dz_m))


def _cells(raster: Raster, east: np.ndarray, north: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    """Flat cell index of each point and whether it is inside ``raster``."""
    j = np.floor((east - raster.east0) / raster.cell).astype(np.int64)
    i = np.floor((raster.north1 - north) / raster.cell).astype(np.int64)
    rows, cols = raster.shape
    ok = (i >= 0) & (i < rows) & (j >= 0) & (j < cols)
    return np.where(ok, i * cols + j, -1), ok


def strip_pairs(
    raster: Raster, pts: LasPoints, keep: np.ndarray, *, min_points: int = 3
) -> list[tuple[int, int, float, int]]:
    """Where two flight lines both put ``min_points`` or more points in a
    cell: ``(source_a, source_b, median log ratio of their cell means a/b,
    cells)`` per pair of lines. The return intensity is not calibrated
    between flight lines (one line reads 0.3–0.6 of its neighbours on the
    same asphalt), so the lines are levelled before they are averaged."""
    flat, ok = _cells(raster, pts.east, pts.north)
    sel = keep & ok & (pts.intensity > 0)
    flat, src = flat[sel], pts.source[sel].astype(np.int64)
    logi = np.log(pts.intensity[sel].astype(np.float64))
    sources = np.unique(src)
    if len(sources) < 2:
        return []
    size = raster.shape[0] * raster.shape[1]
    means: dict[int, np.ndarray] = {}
    for s_id in sources:
        m = src == s_id
        cnt = np.bincount(flat[m], minlength=size)
        tot = np.bincount(flat[m], weights=logi[m], minlength=size)
        mean = np.full(size, np.nan)
        good = cnt >= min_points
        mean[good] = tot[good] / cnt[good]
        means[int(s_id)] = mean
    out = []
    ids = sorted(means)
    for a_i, a in enumerate(ids):
        for b in ids[a_i + 1 :]:
            d = means[a] - means[b]
            d = d[np.isfinite(d)]
            if d.size >= 50:
                out.append((a, b, float(np.median(d)), int(d.size)))
    return out


def solve_gains(pairs: list[tuple[int, int, float, int]]) -> dict[int, float]:
    """Multiplicative gains per flight line from :func:`strip_pairs`'
    ratios (least squares on the logs, weighted by the square root of the
    cells; the lines' geometric mean gain is 1). A line in no pair gets 1."""
    ids = sorted({p[0] for p in pairs} | {p[1] for p in pairs})
    if not ids:
        return {}
    col = {s: k for k, s in enumerate(ids)}
    rows = []
    rhs = []
    w = []
    for a, b, d, n in pairs:
        r = np.zeros(len(ids))
        # gain_a·I_a = gain_b·I_b  →  log g_a − log g_b = −(log I_a − log I_b)
        r[col[a]], r[col[b]] = 1.0, -1.0
        rows.append(r)
        rhs.append(-d)
        w.append(math.sqrt(n))
    rows.append(np.ones(len(ids)))
    rhs.append(0.0)
    w.append(float(max(w)) if w else 1.0)
    A = np.array(rows) * np.array(w)[:, None]
    b_vec = np.array(rhs) * np.array(w)
    sol, *_ = np.linalg.lstsq(A, b_vec, rcond=None)
    return {s: float(math.exp(sol[col[s]])) for s in ids}


def intensity_raster(
    raster: Raster,
    pts: LasPoints,
    keep: np.ndarray | None = None,
    gains: dict[int, float] | None = None,
) -> None:
    """Add a tile's points to ``raster``: each cell's value becomes the
    mean intensity (times its flight line's gain) of the points in it
    that ``keep`` selects (default: class 2). Cells this tile does not
    reach keep their value."""
    if keep is None:
        keep = np.asarray(pts.classification == 2)
    flat, ok = _cells(raster, pts.east, pts.north)
    sel = keep & ok
    w = pts.intensity[sel].astype(np.float64)
    if gains:
        src = pts.source[sel]
        g = np.ones(len(w))
        for s_id, gain in gains.items():
            g[src == s_id] = gain
        w = w * g
    size = raster.shape[0] * raster.shape[1]
    count = np.bincount(flat[sel], minlength=size)
    total = np.bincount(flat[sel], weights=w, minlength=size)
    hit = count > 0
    vals = raster.values.reshape(-1)
    vals[hit] = (total[hit] / count[hit]).astype(np.float32)


# ------------------------------------------------------------------ mosaics


def build_mosaics(root: Path, codes: list[str], *, fetch: bool = True) -> tuple[Raster, Raster]:
    """``(dem, intensity)`` over the sheets ``codes``, cached in ``root`` as
    ``dem.npy``, ``intensity.npy`` and ``mosaic.json`` (with the flight
    lines' gains); LAS tiles are read one at a time, twice (the gains,
    then the raster)."""
    root = Path(root)
    meta_path = root / "mosaic.json"
    frame = mosaic_frame(codes)
    key = {"codes": codes, "east0": frame.east0, "north1": frame.north1, "cell": frame.cell}
    if meta_path.exists():
        meta = json.loads(meta_path.read_text())
        if meta.get("key") == key:
            return (
                Raster(np.load(root / "dem.npy"), frame.east0, frame.north1, frame.cell),
                Raster(np.load(root / "intensity.npy"), frame.east0, frame.north1, frame.cell),
            )
    dem = mosaic_frame(codes)
    for code in codes:
        folder = fetch_tile(root, "Grid", code) if fetch else root / "Grid" / code
        for txt in sorted(folder.glob("*.txt")):
            put_points(dem, *read_grid_text(txt))
    las_files = []
    for code in codes:
        folder = fetch_tile(root, "Ground", code) if fetch else root / "Ground" / code
        las_files += sorted(folder.glob("*.las"))
    pairs: list[tuple[int, int, float, int]] = []
    for las in las_files:
        pts = read_las(las)
        pairs += strip_pairs(frame, pts, near_ground(pts, dem))
        logger.info("flight lines of %s", las.name)
    gains = solve_gains(pairs)
    inten = mosaic_frame(codes)
    for las in las_files:
        pts = read_las(las)
        intensity_raster(inten, pts, near_ground(pts, dem), gains)
        logger.info("intensity of %s", las.name)
    root.mkdir(parents=True, exist_ok=True)
    np.save(root / "dem.npy", dem.values)
    np.save(root / "intensity.npy", inten.values)
    meta_path.write_text(
        json.dumps({"key": key, "gains": {str(k): v for k, v in gains.items()}, "pairs": pairs})
    )
    return dem, inten


# ------------------------------------------------------------------ the walk


def moving_mean_closed(a: np.ndarray, half: int) -> np.ndarray:
    """Mean over ``± half`` samples of a closed (periodic) series."""
    a = np.asarray(a, float)
    if half <= 0:
        return a.copy()
    k = 2 * half + 1
    ext = np.concatenate([a[-half:], a, a[:half]])
    c = np.concatenate([[0.0], np.cumsum(ext)])
    return np.asarray((c[k:] - c[:-k]) / k)


def moving_median_closed(a: np.ndarray, half: int, *, closed: bool = True) -> np.ndarray:
    """NaN-ignoring median over ``± half`` samples of a closed series (with
    ``closed`` False an open one: the window is cut at the ends)."""
    a = np.asarray(a, float)
    n = len(a)
    idx = np.arange(n)[:, None] + np.arange(-half, half + 1)[None, :]
    if closed:
        idx %= n
    else:
        a = np.r_[a, np.nan]
        idx = np.where((idx < 0) | (idx >= n), n, idx)
    with np.errstate(all="ignore"):
        import warnings

        with warnings.catch_warnings():
            warnings.simplefilter("ignore", RuntimeWarning)
            return np.asarray(np.nanmedian(a[idx], axis=1))


def resample_closed(
    east: np.ndarray, north: np.ndarray, ds: float = DS_M
) -> tuple[np.ndarray, np.ndarray, float]:
    """A closed line (first point not repeated, or repeated: either) as
    points every ``ds`` of its length (the last step is stretched to close
    exactly); ``(east, north, length)``."""
    e, n = np.asarray(east, float), np.asarray(north, float)
    if math.hypot(e[-1] - e[0], n[-1] - n[0]) > 1e-9:
        e, n = np.r_[e, e[0]], np.r_[n, n[0]]
    d = np.r_[0.0, np.cumsum(np.hypot(np.diff(e), np.diff(n)))]
    length = float(d[-1])
    m = max(3, int(round(length / ds)))
    s = np.arange(m) * (length / m)
    return np.interp(s, d, e), np.interp(s, d, n), length


def tangents_closed(
    east: np.ndarray, north: np.ndarray, half: int = 3
) -> tuple[np.ndarray, np.ndarray]:
    """Unit tangent ``(te, tn)`` of a closed line, from the chord over
    ``± half`` samples. The left normal is ``(−tn, te)``."""
    te = np.roll(east, -half) - np.roll(east, half)
    tn = np.roll(north, -half) - np.roll(north, half)
    norm = np.hypot(te, tn)
    return te / norm, tn / norm


def sections(
    raster: Surface,
    east: np.ndarray,
    north: np.ndarray,
    te: np.ndarray,
    tn: np.ndarray,
    offsets: np.ndarray,
) -> np.ndarray:
    """``raster`` across the line: row i, column j is the value at
    ``offsets[j]`` to the left of point i (negative: to the right)."""
    pe = east[:, None] - tn[:, None] * offsets[None, :]
    pn = north[:, None] + te[:, None] * offsets[None, :]
    return raster.sample(pe, pn)


@dataclass
class Candidate:
    """A place on one side of a station where the surface brightens
    outward: the offset of the edge (metres from the line, positive
    outwards) and the step's size (``log`` of the outside's intensity over
    the inside's)."""

    offset_m: float
    step: float


#: What a cell with no ground return counts as (a wall, a barrier, a
#: building: brighter than any surface).
NO_RETURN = 4000.0
#: Medians either side of a boundary over this; a step of at least
#: ``MIN_STEP`` (a ratio) is a candidate; candidates closer than
#: ``SUPPRESS_M`` keep the larger; the walk ends after ``STOP_RUN_M`` of
#: surface brighter than the asphalt's threshold (grass, a building), or at
#: ``WALL_RUN_M`` of no ground return (a wall: a pit wall is about 2.5 m of
#: no return, which the bright-run rule walked through into the pit lane).
#: One empty 0.5 m cell reads as up to 1 m of no return in a bilinear
#: section, two as 1.5 m.
STEP_SPAN_M = 1.0
LINE_SPAN_M = 0.5
MIN_STEP = 1.35
SUPPRESS_M = 0.75
STOP_RUN_M = 4.0
WALL_RUN_M = 1.5
#: The walk starts at the darkest-side cell nearest the line within this.
ANCHOR_M = 5.0


def side_candidates(
    profile: np.ndarray,
    step_m: float,
    threshold: float,
    *,
    start: int = 0,
) -> list[Candidate]:
    """Edge candidates walking outward along ``profile`` (index 0 at the
    line, one sample every ``step_m``) from ``start``: every place where
    the median intensity outside is at least :data:`MIN_STEP` times the
    median over :data:`STEP_SPAN_M` inside (a painted line, a kerb, a
    change of surface, grass, a wall), at its largest within
    :data:`SUPPRESS_M`. Outside is the larger of the medians over
    :data:`STEP_SPAN_M` and :data:`LINE_SPAN_M`, so that a narrow line with
    asphalt beyond it is as strong a step as its contrast. The walk ends
    once :data:`STOP_RUN_M` of the surface is brighter than ``threshold``
    (the split between asphalt and grass) or :data:`WALL_RUN_M` has no
    ground return (a wall). The edge is placed where the profile crosses
    the mean of the two levels (in log), between samples; this is only
    the walk's estimate, :func:`refine_edges` places it on the points."""
    raw = np.asarray(profile, float)
    p = raw.copy()
    p[~np.isfinite(p)] = NO_RETURN
    p = np.log(np.maximum(p, 1.0))
    n = len(p)
    k = max(1, int(round(STEP_SPAN_M / step_m)))
    k_line = max(1, int(round(LINE_SPAN_M / step_m)))
    bright = p > math.log(threshold)
    stop_k = max(1, int(round(STOP_RUN_M / step_m)))
    wall_k = max(1, int(round(WALL_RUN_M / step_m)))
    empty = ~np.isfinite(raw)
    # the end of the walk: the first run of stop_k bright samples, or of
    # wall_k samples with no return, after start
    end = n
    run = 0
    wall = 0
    for i in range(start, n):
        run = run + 1 if bright[i] else 0
        wall = wall + 1 if empty[i] else 0
        if run >= stop_k:
            end = i - stop_k + 1 + k  # keep the step into it
            break
        if wall >= wall_k:
            end = i - wall_k + 1 + 1
            break
    steps = np.full(n, -np.inf)
    for i in range(max(start + 1, 1), min(end, n - 1) + 1):
        lo = max(start, i - k)
        if i - lo < 1 or i >= n:
            continue
        inside = float(np.median(p[lo:i]))
        outside = float(np.median(p[i : min(n, i + k)]))
        if not empty[i : min(n, i + k_line)].any():  # a line is paint, not a gap
            outside = max(outside, float(np.median(p[i : min(n, i + k_line)])))
        steps[i] = outside - inside
    floor = math.log(MIN_STEP)
    supp = max(1, int(round(SUPPRESS_M / step_m)))
    out: list[Candidate] = []
    order = np.argsort(-steps)
    taken = np.zeros(n, bool)
    for i in order:
        if not steps[i] >= floor:
            break
        if taken[max(0, i - supp) : i + supp + 1].any():
            continue
        taken[i] = True
        lo = max(start, i - k)
        inside = float(np.median(p[lo:i]))
        mid = inside + 0.5 * float(steps[i])
        # the crossing of mid nearest the boundary, between samples i-k .. i+k
        pos = float(i) - 0.5
        best = math.inf
        for j in range(max(lo, 1), min(n, i + k)):
            a, b = p[j - 1], p[j]
            if (a - mid) * (b - mid) <= 0 and a != b:
                cand = j - 1 + (mid - a) / (b - a)
                if abs(cand - (i - 0.5)) < best:
                    best, pos = abs(cand - (i - 0.5)), cand
        out.append(Candidate(offset_m=pos * step_m, step=float(steps[i])))
    out.sort(key=lambda c: c.offset_m)
    return out


#: The edge path's costs (per 1 m station): an edge whose step is under
#: ``FULL_STEP`` (a ratio) costs up to ``WEAK_COST`` (a faint line is a weaker
#: edge than grass or a kerb); every candidate the edge lies outside costs
#: ``SKIP_COST`` (the edge is the *first* bright thing beside the asphalt:
#: a painted line before the wall or the grass behind it); the offset
#: changing by ``d`` from one station to the next costs
#: ``(d / STEP_SIGMA_M)²``, at most ``JUMP_COST``; a station with no
#: candidate costs ``NONE_COST``.
FULL_STEP = 4.0
WEAK_COST = 1.0
SKIP_COST = 1.5
STEP_SIGMA_M = 0.25
JUMP_COST = 40.0
NONE_COST = 4.0


def choose_edge(cands: list[list[Candidate]], *, closed: bool = True) -> np.ndarray:
    """One edge offset per station (NaN where none) from each station's
    candidates, as the path of least cost round the closed lap
    (dynamic programming over three laps, the middle one kept; with
    ``closed`` False along an open line, once): an edge
    that moves smoothly, keeps to the innermost continuous boundary and
    stops at a real interruption. A path that steps out onto a run-off or
    into the pit lane and back pays two jumps; one that stays on the line
    through it pays a little at every station. Candidates must be sorted
    by offset (:func:`side_candidates` returns them so)."""
    n = len(cands)
    seq = [cands[i % n] for i in range(3 * n)] if closed else list(cands)
    offs = [np.array([c.offset_m for c in cs] + [np.nan]) for cs in seq]
    unary = [
        np.array(
            [
                WEAK_COST * max(0.0, 1.0 - c.step / math.log(FULL_STEP)) + SKIP_COST * j
                for j, c in enumerate(cs)
            ]
            + [NONE_COST]
        )
        for cs in seq
    ]
    cost = unary[0].copy()
    back: list[np.ndarray] = []
    for t in range(1, len(seq)):
        prev, cur = offs[t - 1], offs[t]
        d = cur[:, None] - prev[None, :]
        pair = np.minimum((d / STEP_SIGMA_M) ** 2, JUMP_COST)
        # to or from "no edge": half a jump each way, nothing to stay there
        pair = np.where(np.isnan(d), JUMP_COST / 2, pair)
        pair[-1, -1] = 0.0
        total = cost[None, :] + pair
        arg = np.argmin(total, axis=1)
        cost = total[np.arange(len(cur)), arg] + unary[t]
        back.append(arg)
    k = int(np.argmin(cost))
    path = np.empty(len(seq), dtype=int)
    path[-1] = k
    for t in range(len(seq) - 1, 0, -1):
        k = int(back[t - 1][k])
        path[t - 1] = k
    chosen = np.array([offs[t][path[t]] for t in range(len(seq))])
    return chosen[n : 2 * n] if closed else chosen


@dataclass
class Bridge:
    """A stretch where an edge was not taken from the walk but interpolated
    along the lap between the stations either side."""

    side: str
    s_from_m: float
    s_to_m: float
    reason: str
    max_dev_m: float = float("nan")

    @property
    def length_m(self) -> float:
        return self.s_to_m - self.s_from_m


def runs(mask: np.ndarray) -> list[tuple[int, int]]:
    """``[start, stop)`` of every run of True in a closed series (a run
    through the end continues at the start: stop may exceed the length)."""
    mask = np.asarray(mask, bool)
    n = len(mask)
    if mask.all():
        return [(0, n)]
    if not mask.any():
        return []
    first_false = int(np.argmin(mask))
    rolled = np.roll(mask, -first_false)
    out = []
    i = 0
    while i < n:
        if rolled[i]:
            j = i
            while j < n and rolled[j]:
                j += 1
            out.append((i + first_false, j + first_false))
            i = j
        else:
            i += 1
    return [(a % n, a % n + (b - a)) for a, b in out]


def bridge_edge(
    offset: np.ndarray,
    side: str,
    ds: float = DS_M,
    *,
    window_m: float = CONT_WINDOW_M,
    jump_m: float = CONT_JUMP_M,
    closed: bool = True,
) -> tuple[np.ndarray, list[Bridge]]:
    """Hold one side's offsets to continuity round the lap: a station with
    no edge, or more than ``jump_m`` from the running median over
    ``± window_m``, is replaced by a straight interpolation between the
    good stations either side. Returns the offsets and the bridges. With
    ``closed`` False the stations are an open line (a run at an end is
    held at the nearest good station)."""
    o = np.asarray(offset, float)
    n = len(o)
    med = moving_median_closed(o, int(round(window_m / ds)), closed=closed)
    missing = ~np.isfinite(o)
    with np.errstate(invalid="ignore"):
        jumped = np.abs(o - med) > jump_m
    bad = missing | jumped
    out = o.copy()
    bridges: list[Bridge] = []
    good = np.flatnonzero(~bad)
    if good.size < 2:
        raise ValueError(f"{side} edge: fewer than two stations hold")
    if closed:
        x = np.r_[good - n, good, good + n].astype(float)
        y = np.r_[o[good], o[good], o[good]]
    else:
        x, y = good.astype(float), o[good]
    idx = np.flatnonzero(bad)
    out[idx] = np.interp(idx.astype(float), x, y)
    for a, b in runs(bad) if closed else runs(np.r_[bad, False]):
        sl = np.arange(a, b) % n
        reason = (
            "no edge found"
            if missing[sl].all()
            else ("edge jumps out of line" if not missing[sl].any() else "no edge / jumps")
        )
        with np.errstate(invalid="ignore"):
            dev = np.nanmax(np.abs(o[sl] - out[sl])) if np.isfinite(o[sl]).any() else np.nan
        bridges.append(Bridge(side, a * ds, b * ds, reason, float(dev)))
    return out, bridges


def otsu_threshold(values: np.ndarray, bins: int = 256) -> float:
    """Otsu's threshold on ``log10`` of the finite positive ``values``,
    returned in the values' units: the split between the dark (asphalt)
    and bright (grass, paint) returns that maximises the variance between
    the two classes."""
    v = np.asarray(values, float)
    v = np.log10(v[np.isfinite(v) & (v > 0)])
    if v.size < 2:
        raise ValueError("not enough values for a threshold")
    hist, edges = np.histogram(v, bins=bins)
    mids = 0.5 * (edges[:-1] + edges[1:])
    w0 = np.cumsum(hist)
    w1 = w0[-1] - w0
    m0 = np.cumsum(hist * mids)
    mu0 = np.divide(m0, w0, out=np.zeros_like(m0), where=w0 > 0)
    mu1 = np.divide(m0[-1] - m0, w1, out=np.zeros_like(m0), where=w1 > 0)
    between = w0 * w1 * (mu0 - mu1) ** 2
    k = int(np.argmax(between[:-1]))
    return float(10 ** edges[k + 1])


# ------------------------------------------------------------------ edges to a table


@dataclass
class Walk:
    """The seed line walked: stations every :data:`DS_M`, the raw edge
    offsets the path chose (``NaN``: none), the bridged ones (positive
    outwards on each side) and the bridges."""

    east: np.ndarray
    north: np.ndarray
    te: np.ndarray
    tn: np.ndarray
    left_raw: np.ndarray
    right_raw: np.ndarray
    left: np.ndarray
    right: np.ndarray
    bridges: list[Bridge]
    threshold: float
    n_candidates: tuple[float, float]
    #: The painted line's width where its outer side shows (asphalt beyond
    #: it), per station, from :func:`refine_walk`; ``None`` before it.
    left_line: np.ndarray | None = None
    right_line: np.ndarray | None = None
    #: Stations whose edge :func:`refine_walk` placed on the points, per side.
    n_refined: tuple[int, int] = (0, 0)
    #: The physical edge of the asphalt beyond a blend line, over each
    #: one-sided opening and a margin (:func:`opening_outer`; NaN
    #: elsewhere); ``None``: not sought.
    left_outer: np.ndarray | None = None
    right_outer: np.ndarray | None = None

    def edge_points(self) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
        """``(left_e, left_n, right_e, right_n)`` of the bridged edges."""
        le = self.east - self.tn * self.left
        ln = self.north + self.te * self.left
        re = self.east + self.tn * self.right
        rn = self.north - self.te * self.right
        return le, ln, re, rn


def seed_stations(
    east: np.ndarray, north: np.ndarray, ds: float = DS_M
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """A closed seed line as smoothed stations every ``ds`` with their unit
    tangents: ``(east, north, te, tn)``."""
    e, n, _ = resample_closed(east, north, ds)
    half = int(round(SEED_SMOOTH_M / ds))
    e, n = moving_mean_closed(e, half), moving_mean_closed(n, half)
    e, n, _ = resample_closed(e, n, ds)
    te, tn = tangents_closed(e, n, max(1, int(round(3.0 / ds))))
    return e, n, te, tn


#: A reader of the sections the walk looks at, in place of a raster of the
#: LiDAR's intensity (:func:`walk_edges`): given the stations, their unit
#: tangents and the offsets across (left +), it returns the profile at each
#: (rows: stations; positive, larger where the surface is less like asphalt,
#: NaN where nothing came back) and, per station, the split between the
#: asphalt and the rest that the walk's stop rule and anchor use.
Profiler = Callable[
    [np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray], tuple[np.ndarray, np.ndarray]
]


def walk_edges(
    intensity: Raster | None,
    east: np.ndarray,
    north: np.ndarray,
    ds: float = DS_M,
    *,
    profiler: Profiler | None = None,
) -> Walk:
    """Find both edges along a closed seed line (:func:`side_candidates`
    on each side of every station, :func:`choose_edge`,
    :func:`bridge_edge`). The sections are the intensity raster's, split at
    its Otsu threshold, or what ``profiler`` reads (:data:`Profiler`)."""
    e, n, te, tn = seed_stations(east, north, ds)
    offsets = np.arange(-SECTION_HALF_M, SECTION_HALF_M + 1e-9, SECTION_STEP_M)
    if profiler is None:
        if intensity is None:
            raise ValueError("walk_edges needs an intensity raster or a profiler")
        prof = sections(intensity, e, n, te, tn, offsets)
        threshold = otsu_threshold(prof)
        splits = np.full(len(e), threshold)
    else:
        prof, splits = profiler(e, n, te, tn, offsets)
        threshold = float(np.nanmedian(splits))
    i0 = int(np.argmin(np.abs(offsets)))
    left: list[list[Candidate]] = []
    right: list[list[Candidate]] = []
    for row, split in zip(prof, splits):
        dark = np.isfinite(row) & (row <= split) & (np.abs(offsets) <= ANCHOR_M)
        near = np.flatnonzero(dark)
        if near.size == 0:
            left.append([])
            right.append([])
            continue
        a = int(near[np.argmin(np.abs(near - i0))])
        left.append(
            [
                Candidate(offsets[a] + c.offset_m, c.step)
                for c in side_candidates(row[a:], SECTION_STEP_M, float(split))
            ]
        )
        right.append(
            [
                Candidate(-offsets[a] + c.offset_m, c.step)
                for c in side_candidates(row[a::-1], SECTION_STEP_M, float(split))
            ]
        )
    left_raw, right_raw = choose_edge(left), choose_edge(right)
    left_b, br_l = bridge_edge(left_raw, "left", ds)
    right_b, br_r = bridge_edge(right_raw, "right", ds)
    left_out, right_out = opening_outer(left, right, left_b, right_b, ds)
    return Walk(
        east=e,
        north=n,
        te=te,
        tn=tn,
        left_raw=left_raw,
        right_raw=right_raw,
        left=left_b,
        right=right_b,
        bridges=sorted(br_l + br_r, key=lambda b: (b.s_from_m, b.side)),
        threshold=threshold,
        n_candidates=(
            float(np.mean([len(c) for c in left])),
            float(np.mean([len(c) for c in right])),
        ),
        left_outer=left_out,
        right_outer=right_out,
    )


#: :func:`walk_reseeded`: walks in all, each after the first seeded by the
#: middle of the last one's edges, except over a one-sided opening and
#: ``RESEED_KEEP_M`` either side (the seed as it was), blended over
#: ``RESEED_BLEND_M``.
SEED_PASSES = 2
RESEED_KEEP_M = 100.0
RESEED_BLEND_M = 20.0


def _distance_to(mask: np.ndarray, ds: float) -> np.ndarray:
    """Distance along a closed line (m) from each station to the nearest
    station of ``mask`` (infinite without any)."""
    n = len(mask)
    idx = np.flatnonzero(mask)
    if idx.size == 0:
        return np.full(n, np.inf)
    i = np.arange(n)
    pos = np.searchsorted(idx, i) % idx.size
    a, b = idx[pos], idx[pos - 1]
    da = np.abs(i - a)
    db = np.abs(i - b)
    return np.asarray(np.minimum(np.minimum(da, n - da), np.minimum(db, n - db)) * ds)


def walk_reseeded(
    intensity: Raster | None,
    east: np.ndarray,
    north: np.ndarray,
    ds: float = DS_M,
    *,
    profiler: Profiler | None = None,
) -> Walk:
    """:func:`walk_edges` from the seed, then again from the middle of the
    edges it found (:data:`SEED_PASSES` in all), so that where the seed
    runs off the middle of the road (OSM's way is up to a few metres off)
    the sections are read from the road's middle and the edge chosen does
    not depend on where the seed lay. Over a one-sided opening the seed is
    kept: the walk's jump onto the blend line depends on it, and walked
    from the middle the pit exit's opening was lost. Measured on the GP
    course (the readiness review of 2026-12-12), rebuilt with the seed
    1.5 m to either side: the single walk moved the right edge by up to
    1.2 m at s 1723–1757 and found 69 m more of opening; walked twice, the
    edges are within 0.1 m at 99.7 / 99.5 % of the stations on the left
    and 98.5 / 99.0 % on the right (99.8 / 99.3 % outside the pit lanes'
    mouths, where the pit exit's opening starts 10 m later or not), the
    openings the same to that 10 m (:data:`UNCERTAIN_EDGES`)."""
    walk = walk_edges(intensity, east, north, ds, profiler=profiler)
    n = len(walk.east)
    for _ in range(SEED_PASSES - 1):
        ops = openings(walk.left, walk.right, ds)
        # the middle as the table's measured centre line takes it: through a
        # one-sided opening to the edge carried across, not to the blend line
        th_left, th_right, _ = through_edges(walk.left, walk.right, ops)
        mid = 0.5 * (th_left - th_right)
        # but over an opening (and RESEED_KEEP_M either side) the seed as it
        # was, which the walk's jump onto the blend line depends on, blended
        # over RESEED_BLEND_M
        keep = np.zeros(n, bool)
        reach = int(round(RESEED_KEEP_M / ds))
        for op in ops:
            keep[np.arange(op.start - reach, op.stop + reach) % n] = True
        dist = _distance_to(keep, ds)
        w = np.clip(dist / RESEED_BLEND_M, 0.0, 1.0)
        w = w * w * (3.0 - 2.0 * w)
        mid = mid * w
        me = walk.east - walk.tn * mid
        mn = walk.north + walk.te * mid
        walk = walk_edges(intensity, np.r_[me, me[:1]], np.r_[mn, mn[:1]], ds, profiler=profiler)
    return walk


# ------------------------------------------------------------------ the edge on the points

#: :func:`refine_offsets`: the points within ``REFINE_ALONG_M`` of a station
#: along the line (its own and its neighbours' strips) and ``REFINE_HALF_M``
#: of the walk's edge across it, in bins of ``REFINE_BIN_M``; the asphalt's
#: level is the median over ``REFINE_INSIDE_M`` inside, the bright level the
#: highest bin within ``REFINE_PEAK_M`` of the walk's edge; the edge is where
#: the bins first reach the mean of the two (linear, not log: the half-rise
#: of the step, where a symmetric blur leaves it), searched from
#: ``REFINE_SEARCH_M`` inside the walk's edge.
REFINE_ALONG_M = 1.5
REFINE_HALF_M = 1.5
REFINE_BIN_M = 0.1
REFINE_INSIDE_M = (1.5, 0.5)
REFINE_PEAK_M = (-0.4, 0.8)
REFINE_SEARCH_M = 0.6
REFINE_MIN_POINTS = 3
#: This many empty bins in a row (no ground return) are a wall.
REFINE_WALL_BINS = 3


def refine_offsets(
    st_e: np.ndarray,
    st_n: np.ndarray,
    te: np.ndarray,
    tn: np.ndarray,
    coarse: np.ndarray,
    sign: float,
    pe: np.ndarray,
    pn: np.ndarray,
    pi: np.ndarray,
) -> tuple[np.ndarray, np.ndarray]:
    """One side's edge placed on the ground points: ``(offset, line_width)``
    per station (``NaN`` where the points do not show a step, or no line's
    outer side). ``coarse`` is the walk's offset (positive outward, ``NaN``:
    none), ``sign`` +1 for the left side and -1 for the right; ``pe, pn,
    pi`` are the points' position and levelled intensity.

    Across each edge the points of a strip ``2 · REFINE_ALONG_M`` long are
    binned every :data:`REFINE_BIN_M` and each bin's median taken (a bin
    with no point counts as :data:`NO_RETURN`: a wall). The edge is the
    first crossing outward of the mid-level between the asphalt and the
    brightest bin beside the walk's edge, between bin centres. Where the
    bins fall back below the mid-level within a metre and stay there (a
    painted line with asphalt beyond), the distance between the two
    crossings is the line's width."""
    from scipy.spatial import cKDTree

    n = len(st_e)
    coarse = np.asarray(coarse, float)
    nx, ny = -tn * sign, te * sign  # outward normal
    off_out = np.full(n, np.nan)
    width_out = np.full(n, np.nan)
    ok_st = np.flatnonzero(np.isfinite(coarse))
    if ok_st.size == 0 or len(pe) == 0:
        return off_out, width_out
    edge_e = st_e[ok_st] + nx[ok_st] * coarse[ok_st]
    edge_n = st_n[ok_st] + ny[ok_st] * coarse[ok_st]
    tree = cKDTree(np.c_[edge_e, edge_n])
    reach = math.hypot(REFINE_ALONG_M, REFINE_HALF_M)
    # every station within reach of a point (stations are about a metre
    # apart, so at most a few)
    kq = int(2 * math.ceil(REFINE_ALONG_M) + 3)
    _, near = tree.query(np.c_[pe, pn], k=kq, distance_upper_bound=reach)
    hit = near < len(ok_st)
    pt = np.nonzero(hit)[0]
    st = ok_st[near[hit]]
    dx, dy = pe[pt] - st_e[st], pn[pt] - st_n[st]
    along = dx * te[st] + dy * tn[st]
    across = dx * nx[st] + dy * ny[st]
    keep = (np.abs(along) <= REFINE_ALONG_M) & (np.abs(across - coarse[st]) <= REFINE_HALF_M)
    st, across, val = st[keep], across[keep], np.asarray(pi, float)[pt[keep]]
    order = np.argsort(st, kind="stable")
    st, across, val = st[order], across[order], val[order]
    starts = np.searchsorted(st, np.arange(n))
    ends = np.searchsorted(st, np.arange(n), side="right")
    nb = int(round(2 * REFINE_HALF_M / REFINE_BIN_M))
    for k in ok_st:
        a, b = starts[k], ends[k]
        if b - a < 20:
            continue
        o = across[a:b] - coarse[k]
        v = val[a:b]
        inside = v[(o >= -REFINE_INSIDE_M[0]) & (o <= -REFINE_INSIDE_M[1])]
        if inside.size < 5:
            continue
        base = float(np.median(inside))
        idx = np.clip(np.floor((o + REFINE_HALF_M) / REFINE_BIN_M).astype(int), 0, nb - 1)
        cnt = np.bincount(idx, minlength=nb)
        med = np.full(nb, np.nan)
        srt = np.lexsort((v, idx))
        vs, ids = v[srt], idx[srt]
        first = np.searchsorted(ids, np.arange(nb))
        for jb in np.flatnonzero(cnt >= REFINE_MIN_POINTS):
            h = int(first[jb] + cnt[jb] // 2)
            med[jb] = vs[h] if cnt[jb] % 2 else 0.5 * (vs[h - 1] + vs[h])
        # a bin with one or two points is not a wall; take its points' mean
        few = (cnt > 0) & (cnt < REFINE_MIN_POINTS)
        if few.any():
            sums = np.bincount(idx, weights=v, minlength=nb)
            med[few] = sums[few] / cnt[few]
        # a run of empty bins is a wall; a lone empty bin is chance, filled
        for ra, rb in runs(np.r_[cnt == 0, False]):
            if rb - ra >= REFINE_WALL_BINS:
                med[ra:rb] = NO_RETURN
        gap = np.isnan(med)
        if gap.any():
            med[gap] = np.interp(np.flatnonzero(gap), np.flatnonzero(~gap), med[~gap])
        centre = -REFINE_HALF_M + (np.arange(nb) + 0.5) * REFINE_BIN_M
        pk = (centre >= REFINE_PEAK_M[0]) & (centre <= REFINE_PEAK_M[1])
        peak = float(np.max(med[pk]))
        if peak < base * MIN_STEP:
            continue
        mid = 0.5 * (base + peak)
        j0 = int(np.searchsorted(centre, -REFINE_SEARCH_M))
        rise = np.nan
        jr = -1
        for j in range(max(j0, 1), nb):
            if centre[j] > REFINE_PEAK_M[1]:
                break
            if med[j] >= mid and med[j - 1] < mid:
                rise = centre[j - 1] + (mid - med[j - 1]) / (med[j] - med[j - 1]) * REFINE_BIN_M
                jr = j
                break
        if jr < 0:
            continue
        off_out[k] = coarse[k] + rise
        # the line's outer side: back under mid within a metre, and staying there
        for j in range(jr + 1, nb):
            if centre[j] > rise + 1.0:
                break
            if med[j] < mid and med[j - 1] >= mid:
                fall = centre[j - 1] + (med[j - 1] - mid) / (med[j - 1] - med[j]) * REFINE_BIN_M
                beyond = med[(centre > fall + 0.1) & (centre < fall + 0.6)]
                if beyond.size and np.median(beyond) < mid:
                    width_out[k] = fall - rise
                break
    return off_out, width_out


def corridor_mask(raster: Raster, east: np.ndarray, north: np.ndarray, half_m: float) -> np.ndarray:
    """Cells of ``raster`` within about ``half_m`` of any of the points."""
    rows, cols = raster.shape
    mask = np.zeros((rows, cols), bool)
    fin = np.isfinite(east) & np.isfinite(north)
    east, north = np.asarray(east, float)[fin], np.asarray(north, float)[fin]
    j = np.floor((east - raster.east0) / raster.cell).astype(int)
    i = np.floor((raster.north1 - north) / raster.cell).astype(int)
    ok = (i >= 0) & (i < rows) & (j >= 0) & (j < cols)
    mask[i[ok], j[ok]] = True
    r = int(math.ceil(half_m / raster.cell))
    out = np.zeros_like(mask)
    for di in range(-r, r + 1):
        for dj in range(-r, r + 1):
            if di * di + dj * dj > r * r:
                continue
            src = mask[max(0, -di) : rows - max(0, di), max(0, -dj) : cols - max(0, dj)]
            out[max(0, di) : rows - max(0, -di), max(0, dj) : cols - max(0, -dj)] |= src
    return out


def refine_walk(
    walk: Walk,
    las_files: list[Path],
    dem: Raster,
    gains: dict[int, float],
    ds: float = DS_M,
    *,
    closed: bool = True,
) -> Walk:
    """The walk's edges placed on the ground points (:func:`refine_offsets`;
    LAS tiles read one at a time, only the points near an edge kept), then
    bridged again (:func:`bridge_edge`). A station whose points show no
    step keeps the walk's edge."""
    sides = {"left": (walk.left_raw, 1.0), "right": (walk.right_raw, -1.0)}
    nan = np.full(len(walk.east), np.nan)
    outers = {
        "left": walk.left_outer if walk.left_outer is not None else nan,
        "right": walk.right_outer if walk.right_outer is not None else nan,
    }
    pts: dict[str, list[np.ndarray]] = {"e": [], "n": [], "i": []}
    edges = []
    for side, (raw, sign) in sides.items():
        edges.append((walk.east - walk.tn * sign * raw, walk.north + walk.te * sign * raw))
        o = outers[side]
        ok = np.isfinite(o)
        edges.append(
            (
                walk.east[ok] - walk.tn[ok] * sign * o[ok],
                walk.north[ok] + walk.te[ok] * sign * o[ok],
            )
        )
    ee = np.concatenate([e for e, _ in edges])
    nn = np.concatenate([n for _, n in edges])
    mask = corridor_mask(dem, ee, nn, REFINE_HALF_M + REFINE_ALONG_M + 0.5)
    for las in las_files:
        p = read_las(las)
        flat, ok = _cells(dem, p.east, p.north)
        sel = ok & np.isin(p.classification, (1, 2))
        sel[sel] = mask.reshape(-1)[flat[sel]]
        idx = np.flatnonzero(sel)
        sub = LasPoints(
            p.east[idx],
            p.north[idx],
            p.z[idx],
            p.intensity[idx],
            p.classification[idx],
            p.source[idx],
            p.scan_angle[idx],
        )
        keep = near_ground(sub, dem) & (sub.intensity > 0)
        g = np.ones(int(keep.sum()))
        src = sub.source[keep]
        for s_id, gain in gains.items():
            g[src == int(s_id)] = gain
        pts["e"].append(sub.east[keep])
        pts["n"].append(sub.north[keep])
        pts["i"].append(sub.intensity[keep].astype(np.float64) * g)
        logger.info("edge points of %s: %d", las.name, int(keep.sum()))
    pe, pn, pi = (np.concatenate(pts[k]) if pts[k] else np.zeros(0) for k in ("e", "n", "i"))
    out: dict[str, tuple[np.ndarray, np.ndarray, int]] = {}
    for side, (raw, sign) in sides.items():
        off, width = refine_offsets(walk.east, walk.north, walk.te, walk.tn, raw, sign, pe, pn, pi)
        done = np.isfinite(off)
        out[side] = (np.where(done, off, raw), width, int(done.sum()))
    refined_outer: dict[str, np.ndarray | None] = {"left": None, "right": None}
    for side, (_, sign) in sides.items():
        o = outers[side]
        if np.isfinite(o).any():
            off, _ = refine_offsets(walk.east, walk.north, walk.te, walk.tn, o, sign, pe, pn, pi)
            refined_outer[side] = np.where(np.isfinite(off), off, o)
    left_b, br_l = bridge_edge(out["left"][0], "left", ds, closed=closed)
    right_b, br_r = bridge_edge(out["right"][0], "right", ds, closed=closed)
    return Walk(
        east=walk.east,
        north=walk.north,
        te=walk.te,
        tn=walk.tn,
        left_raw=out["left"][0],
        right_raw=out["right"][0],
        left=left_b,
        right=right_b,
        bridges=sorted(br_l + br_r, key=lambda b: (b.s_from_m, b.side)),
        threshold=walk.threshold,
        n_candidates=walk.n_candidates,
        left_line=out["left"][1],
        right_line=out["right"][1],
        n_refined=(out["left"][2], out["right"][2]),
        left_outer=refined_outer["left"],
        right_outer=refined_outer["right"],
    )


def project_closed(
    line_e: np.ndarray,
    line_n: np.ndarray,
    pe: np.ndarray,
    pn: np.ndarray,
    chunk: int = 512,
    *,
    closed: bool = True,
    ordered: bool = False,
) -> tuple[np.ndarray, np.ndarray]:
    """Points onto a closed polyline (stations every metre or so): ``(s,
    d)``, the arc length of the foot of the perpendicular and the signed
    distance, positive to the **left** of the line's direction. With
    ``closed`` False the line is open (no segment from its last point back
    to its first; a point beyond an end has its foot at that end). For two
    laps sampled in the same direction from the same gate,
    ordered=True restricts projection to a neighbourhood in lap order.
    This keeps the two roads of a figure eight separate."""
    le, ln = np.asarray(line_e, float), np.asarray(line_n, float)
    seg_e = np.roll(le, -1) - le
    seg_n = np.roll(ln, -1) - ln
    seg_len = np.hypot(seg_e, seg_n)
    s0 = np.r_[0.0, np.cumsum(seg_len)[:-1]]
    pe, pn = np.asarray(pe, float), np.asarray(pn, float)
    if ordered:
        # Both sequences cover one lap. Allow the correspondence to drift
        # by up to 100 stations (e.g. a racing line versus a road centre).
        if not closed:
            raise ValueError("Ordered projection requires a closed lap")
        radius = min(100, max(2, len(le) // 8))
        j = np.rint(np.arange(len(pe)) * len(le) / len(pe)).astype(int)
        k = (j[:, None] + np.arange(-radius, radius + 1)) % len(le)
        dx, dy = pe[:, None] - le[k], pn[:, None] - ln[k]
        t = np.clip((dx * seg_e[k] + dy * seg_n[k]) / np.maximum(seg_len[k] ** 2, 1e-12), 0, 1)
        dist2 = (dx - t * seg_e[k]) ** 2 + (dy - t * seg_n[k]) ** 2
        col = np.argmin(dist2, axis=1)
        if np.any((col == 0) | (col == k.shape[1] - 1)):
            raise ValueError("Laps too far out of register to project in order")
        idx = np.arange(len(pe)), col
        seg = k[idx]
        cross = seg_e[seg] * dy[idx] - seg_n[seg] * dx[idx]
        return s0[seg] + t[idx] * seg_len[seg], np.sign(cross) * np.sqrt(dist2[idx])
    s_out = np.empty(len(pe))
    d_out = np.empty(len(pe))
    for a in range(0, len(pe), chunk):
        qe, qn = pe[a : a + chunk, None], pn[a : a + chunk, None]
        t = ((qe - le) * seg_e + (qn - ln) * seg_n) / np.maximum(seg_len**2, 1e-12)
        t = np.clip(t, 0.0, 1.0)
        fe, fn = le + t * seg_e, ln + t * seg_n
        dist2 = (qe - fe) ** 2 + (qn - fn) ** 2
        if not closed:
            dist2[:, -1] = np.inf  # no segment back from the last point to the first
        k = np.argmin(dist2, axis=1)
        rows = np.arange(len(k))
        tk = t[rows, k]
        s_out[a : a + chunk] = s0[k] + tk * seg_len[k]
        cross = seg_e[k] * (qn[:, 0] - ln[k]) - seg_n[k] * (qe[:, 0] - le[k])
        d_out[a : a + chunk] = np.sign(cross) * np.sqrt(dist2[rows, k])
    return s_out, d_out


def offsets_along(
    line_e: np.ndarray,
    line_n: np.ndarray,
    length: float,
    edge_e: np.ndarray,
    edge_n: np.ndarray,
    s_query: np.ndarray,
    *,
    ordered: bool = False,
) -> np.ndarray:
    """The signed offset (positive left) of a closed edge polyline from a
    closed line, at the line's arc lengths ``s_query``: the edge's points
    projected onto the line, then interpolated by arc length round the
    lap."""
    if ordered:
        # In a tight hairpin, projecting an inner edge to the nearest
        # chord alternates feet on the chords and at their vertices.
        # Subdivide the smooth reference to suppress that ripple.
        line_e, line_n, _ = survey_line.hermite_resample(line_e, line_n, ds=0.25, closed=True)
    s, d = project_closed(line_e, line_n, edge_e, edge_n, ordered=ordered)
    order = np.argsort(s)
    s, d = s[order], d[order]
    s_ext = np.r_[s - length, s, s + length]
    d_ext = np.r_[d, d, d]
    return np.asarray(np.interp(s_query, s_ext, d_ext))


def rotate_to_gate(
    east: np.ndarray, north: np.ndarray, gate_e: float, gate_n: float, ds: float = DS_M
) -> tuple[np.ndarray, np.ndarray]:
    """A closed line resampled every ``ds`` so that its first station is
    the foot of the perpendicular from the gate."""
    e, n, _ = resample_closed(east, north, ds)
    ee, nn = np.r_[e, e[0]], np.r_[n, n[0]]
    d = np.r_[0.0, np.cumsum(np.hypot(np.diff(ee), np.diff(nn)))]
    s0, _ = project_closed(e, n, np.array([gate_e]), np.array([gate_n]))
    q = (s0[0] + d[:-1]) % d[-1]
    return np.interp(q, d, ee), np.interp(q, d, nn)


def cross_slope(
    dem: Surface,
    east: np.ndarray,
    north: np.ndarray,
    te: np.ndarray,
    tn: np.ndarray,
    left_m: np.ndarray,
    right_m: np.ndarray,
    margin_m: float = SLOPE_MARGIN_M,
    step_m: float = 0.5,
) -> tuple[np.ndarray, np.ndarray]:
    """``(slope, rms_m)`` across the asphalt at each station: the slope of a
    least-squares line through the ground model from ``right_m − margin``
    right to ``left_m − margin`` left (positive where the **left side is
    higher**) and the heights' rms residual from it (a crown, a dip)."""
    slope, rms, _ = cross_plane(dem, east, north, te, tn, left_m, right_m, margin_m, step_m)
    return slope, rms


def cross_plane(
    dem: Surface,
    east: np.ndarray,
    north: np.ndarray,
    te: np.ndarray,
    tn: np.ndarray,
    left_m: np.ndarray,
    right_m: np.ndarray,
    margin_m: float = SLOPE_MARGIN_M,
    step_m: float = 0.5,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """:func:`cross_slope` with the line's height at the station (offset
    0): ``(slope, rms_m, z_m)``. That height is a least-squares fit to the
    whole section, so it has a quarter of the noise of the ground model
    sampled at the point (1.8 mm against 7.3 mm per station at Fuji)."""
    reach = float(np.nanmax(np.r_[left_m, right_m]))
    offsets = np.arange(-reach, reach + 1e-9, step_m)
    z = sections(dem, east, north, te, tn, offsets)
    use = (
        (offsets[None, :] <= (left_m - margin_m)[:, None])
        & (offsets[None, :] >= -(right_m - margin_m)[:, None])
        & np.isfinite(z)
    )
    w = use.astype(float)
    cnt = w.sum(axis=1)
    zz = np.where(use, z, 0.0)
    mo = (w * offsets).sum(axis=1) / np.maximum(cnt, 1)
    mz = zz.sum(axis=1) / np.maximum(cnt, 1)
    do = (offsets[None, :] - mo[:, None]) * w
    slope = (do * (zz - mz[:, None])).sum(axis=1) / np.maximum((do**2).sum(axis=1), 1e-12)
    resid = (zz - mz[:, None] - slope[:, None] * (offsets[None, :] - mo[:, None])) * w
    rms = np.sqrt((resid**2).sum(axis=1) / np.maximum(cnt, 1))
    z0 = mz - slope * mo
    bad = cnt < 3
    slope[bad] = np.nan
    rms[bad] = np.nan
    z0[bad] = np.nan
    return slope, rms, z0


def grade_closed(z: np.ndarray, ds: float, half_m: float) -> np.ndarray:
    """``dz/ds`` of a closed profile by the central difference over
    ``± half_m``."""
    k = max(1, int(round(half_m / ds)))
    return np.asarray((np.roll(z, -k) - np.roll(z, k)) / (2 * k * ds))


@dataclass
class Survey:
    """The derived table, one row per station of the centre line, and what
    it was built from."""

    columns: dict[str, np.ndarray]
    length_m: float
    walk: Walk
    meta: dict[str, Any] = field(default_factory=dict)


#: A one-sided opening (:func:`openings`): one edge moves by more than
#: ``OPEN_STEP_M`` within ``OPEN_RAMP_M`` while the other moves by less than
#: ``OPEN_OTHER`` of that (a pit lane's line starting inside the track, the
#: mouth where a lane joins); it lasts until the width is back within
#: ``OPEN_TOL_M`` of what it was on the far side of the step, at most
#: ``OPEN_MAX_M``.
OPEN_STEP_M = 2.0
OPEN_RAMP_M = 15.0
OPEN_OTHER = 0.5
OPEN_TOL_M = 0.5
OPEN_MAX_M = 400.0


@dataclass
class Opening:
    """A stretch (seed stations ``[start, stop)``, ``stop`` may pass the
    lap's end) where one side's edge leaves the road's run and comes back:
    the edge is kept as found and the centre line is taken to the edge
    carried through (the width interpolated across, from the other side)."""

    side: str
    start: int
    stop: int
    width_before_m: float
    width_after_m: float
    #: how far that edge moves over the ramp (positive outward)
    step_m: float


def openings(left: np.ndarray, right: np.ndarray, ds: float = DS_M) -> list[Opening]:
    """The one-sided openings of a closed pair of edge offsets (positive
    outward on each side, no NaN): see :data:`OPEN_STEP_M`. A width that
    narrows within the ramp opens forward until it is back to the width
    before; one that widens opens backward to where it was the width
    after. Where it does not come back within :data:`OPEN_MAX_M` it is a
    change of the road's width, not an opening."""
    n = len(left)
    k = max(1, int(round(OPEN_RAMP_M / ds)))
    cap = int(round(OPEN_MAX_M / ds))
    width = left + right
    sides = {"left": (left, right), "right": (right, left)}
    found: list[Opening] = []
    taken = {"left": np.zeros(n, bool), "right": np.zeros(n, bool)}
    for side, (e, other) in sides.items():
        de = np.roll(e, -k) - e
        do = np.roll(other, -k) - other
        cand = np.flatnonzero((np.abs(de) > OPEN_STEP_M) & (np.abs(do) < OPEN_OTHER * np.abs(de)))
        # the largest move first: its ramp holds the whole step
        for i in cand[np.argsort(-np.abs(de[cand]), kind="stable")]:
            if taken[side][np.arange(i, i + k + 1) % n].any():
                continue
            ramp = np.arange(i, i + k + 1)
            w = width[ramp % n]
            if de[i] < 0:  # narrows: from where it drops, forward until it is back
                ref = float(w[0])
                start = int(ramp[np.argmax(w < ref - OPEN_TOL_M)])
                t = next(
                    (m for m in range(1, cap) if width[(start + m) % n] >= ref - OPEN_TOL_M),
                    None,
                )
                if t is None:
                    continue
                stop = start + t
                wb, wa = ref, float(width[stop % n])
            else:  # widens: from where it reaches the width after, back until it was that
                ref = float(w[-1])
                stop = int(ramp[np.argmax(w >= ref - OPEN_TOL_M)])
                t = next(
                    (m for m in range(1, cap) if width[(stop - 1 - m) % n] >= ref - OPEN_TOL_M),
                    None,
                )
                if t is None:
                    continue
                start = stop - t
                wb, wa = float(width[(start - 1) % n]), ref
            idx = np.arange(start, stop) % n
            if len(idx) == 0 or taken[side][idx].any():
                continue
            taken[side][idx] = True
            found.append(Opening(side, start % n, start % n + (stop - start), wb, wa, float(de[i])))
    return sorted(found, key=lambda o: o.start)


#: In a one-sided opening (a pit lane's blend line cutting into the track)
#: the asphalt's edge is not the blend line: the road beyond it is track.
#: The edge there is the physical edge of the asphalt beyond the line
#: (:func:`outer_edges`): of the walk's candidates outside the blend line,
#: the first that runs unbroken along the road (followed from station to
#: station within ``OUTER_TOL_M``, found at ``OUTER_SOLID`` of the stations
#: within ``OUTER_RUN_M`` either side, so that a dashed lane line is
#: crossed): the
#: lane's edge line, grass, a wall's base or a kerb.
#: It is sought over each opening and ``OUTER_MARGIN_M`` either side.
OUTER_TOL_M = 0.4
OUTER_SOLID = 0.8
OUTER_RUN_M = 6.0
OUTER_MARGIN_M = 40.0
#: Where the physical edge at an end of an opening lies more than
#: ``CLOSE_MIN_M`` outside the edge beyond that end (a lane's mouth: the
#: separator, a painted island, a wall or grass, ends there and nothing
#: stands between the lane and the track; a lane is 3 m or more wide, and
#: less is a line converging into the edge where the walk lost it), the
#: edge is closed across the mouth by a straight taper of ``CLOSE_TAPER``
#: metres along per metre across, from the separator's tip at the
#: opening's end; those stations are bridged (:func:`physical_edge`).
CLOSE_MIN_M = 2.0
CLOSE_TAPER = 4.0
#: The blend line is left out of the table (``*_blend_m``) where the walk's
#: edge was bridged over more than ``BLEND_GAP_M`` or moves more than
#: ``BLEND_STEP_M`` from one metre to the next: there it is no line (a jump
#: onto it, a ramp back off its end); so is a run of it under
#: ``BLEND_MIN_M``.
BLEND_STEP_M = 0.5
BLEND_GAP_M = 3.0
BLEND_MIN_M = 10.0
#: :func:`physical_edge`: a value of the physical edge more than
#: ``OUTER_JUMP_M`` from its running median over ``OUTER_MEDIAN_M`` either
#: side is dropped; an opening's end is moved out to where the edge beyond
#: it moves less than ``SETTLE_STEP_M`` from one station to the next, within
#: ``SETTLE_M``.
OUTER_JUMP_M = 1.0
OUTER_MEDIAN_M = 15.0
SETTLE_STEP_M = 0.1
SETTLE_M = 10.0


def outer_edges(
    candidates: list[list[Candidate]], beyond: np.ndarray, ds: float = DS_M
) -> np.ndarray:
    """The physical edge of the asphalt (offset, positive outward) at
    consecutive stations of one side, beyond the offsets ``beyond`` (the
    edge the walk chose there, a blend line), from each station's edge
    candidates (:func:`side_candidates`): the first more than half a metre
    outside ``beyond`` that is unbroken along the road
    (:data:`OUTER_SOLID`); NaN where there is none."""
    n = len(candidates)
    cands: list[np.ndarray] = []
    for found, b in zip(candidates, np.asarray(beyond, float)):
        v = np.sort(np.array([k.offset_m for k in found], float))
        cands.append(v[v > b + 0.5] if np.isfinite(b) else v[:0])
    run = max(1, int(round(OUTER_RUN_M / ds)))
    out = np.full(n, np.nan)
    for r, here in enumerate(cands):
        if here.size == 0:
            continue
        lo, hi = max(0, r - run), min(n, r + run + 1)
        for v in here:
            seen = 1
            for qs in (range(r + 1, hi), range(r - 1, lo - 1, -1)):
                cur = v  # followed station to station, so a line may slant
                for q in qs:
                    if cands[q].size:
                        d = np.abs(cands[q] - cur)
                        j = int(np.argmin(d))
                        if d[j] <= OUTER_TOL_M:
                            cur = float(cands[q][j])
                            seen += 1
            if seen >= OUTER_SOLID * (hi - lo):
                out[r] = v
                break
    return out


def opening_outer(
    left_cands: list[list[Candidate]],
    right_cands: list[list[Candidate]],
    left: np.ndarray,
    right: np.ndarray,
    ds: float = DS_M,
) -> tuple[np.ndarray, np.ndarray]:
    """Each side's physical edge (:func:`outer_edges`) over its openings
    (:func:`openings` of ``left, right``) and :data:`OUTER_MARGIN_M` either
    side; NaN elsewhere."""
    n = len(left)
    out = {"left": np.full(n, np.nan), "right": np.full(n, np.nan)}
    edge = {"left": np.asarray(left, float), "right": np.asarray(right, float)}
    cands = {"left": left_cands, "right": right_cands}
    m = int(round(OUTER_MARGIN_M / ds))
    for op in openings(edge["left"], edge["right"], ds):
        idx = np.arange(op.start - m, op.stop + m) % n
        out[op.side][idx] = outer_edges([cands[op.side][i] for i in idx], edge[op.side][idx], ds)
    return out["left"], out["right"]


def physical_edge(
    edge: np.ndarray, outer: np.ndarray | None, op: Opening, ds: float = DS_M
) -> tuple[np.ndarray, np.ndarray, list[tuple[int, int, str]]]:
    """One side's edge (positive outward) with the opening ``op`` taken to
    the physical edge ``outer`` beyond the blend line ``edge``.

    Values of ``outer`` more than :data:`OUTER_JUMP_M` from their running
    median (:data:`OUTER_MEDIAN_M`) are dropped and the gaps interpolated
    (bridged). The opening is widened at each end to where ``edge`` has settled (its step from one
    station to the next under :data:`SETTLE_STEP_M`, within
    :data:`SETTLE_M`), since the walk's edge can still be moving back to the
    road's run there. At an end where the physical edge lies more than
    :data:`CLOSE_MIN_M` outside the settled edge (a lane's mouth) the edge
    is closed across by a taper of :data:`CLOSE_TAPER` from there
    (bridged); else the two are joined by a straight line over the ramp.
    Returns the edge, the mask of the stations bridged and the runs
    ``(first, stop, reason)`` of those stations (station numbers, not
    wrapped: ``first`` can be negative or ``stop`` past the last)."""
    n = len(edge)
    edge = np.asarray(edge, float)
    new = edge.copy()
    mask = np.zeros(n, bool)
    if outer is None:
        return new, mask, []
    settle = int(round(SETTLE_M / ds))
    jb = op.start - 1
    while jb > op.start - 1 - settle and abs(edge[jb % n] - edge[(jb - 1) % n]) >= SETTLE_STEP_M:
        jb -= 1
    ja = op.stop
    while ja < op.stop + settle and abs(edge[(ja + 1) % n] - edge[ja % n]) >= SETTLE_STEP_M:
        ja += 1
    span = np.arange(jb + 1, ja)
    idx = span % n
    inside = (span >= op.start) & (span < op.stop)
    o = np.asarray(outer, float)[idx].copy()
    o[~inside] = np.nan
    run = max(1, int(round(OUTER_MEDIAN_M / ds)))
    med = np.array(
        [
            (
                np.nanmedian(o[max(0, i - run) : i + run + 1])
                if np.isfinite(o[max(0, i - run) : i + run + 1]).any()
                else np.nan
            )
            for i in range(len(o))
        ]
    )
    o[np.abs(o - med) > OUTER_JUMP_M] = np.nan
    inner = edge[idx]
    ok = np.isfinite(o) & (o > inner)
    if not ok.any():
        return new, mask, []
    before, after = float(edge[jb % n]), float(edge[ja % n])
    close_start = float(o[ok][0]) - before > CLOSE_MIN_M
    close_end = float(o[ok][-1]) - after > CLOSE_MIN_M
    pos = np.arange(len(span))
    xp = np.flatnonzero(ok).astype(float)
    fp = o[ok]
    if not close_start:
        xp, fp = np.r_[-1.0, xp], np.r_[before, fp]
    if not close_end:
        xp, fp = np.r_[xp, float(len(span))], np.r_[fp, after]
    vals = np.maximum(np.interp(pos, xp, fp), inner)
    found = ok | ~inside
    reason = np.full(len(span), "", dtype=object)
    reason[~found] = "no edge beyond the blend line"
    step = ds / CLOSE_TAPER
    if close_start:
        line = before + (pos + 1) * step
        cut = line < vals
        reason[cut] = "lane mouth closed (start)"
        vals = np.where(cut, np.maximum(line, inner), vals)
        found &= ~cut
    if close_end:
        line = after + (len(span) - pos) * step
        cut = line < vals
        reason[cut] = "lane mouth closed (end)"
        vals = np.where(cut, np.maximum(line, inner), vals)
        found &= ~cut
    new[idx] = vals
    mask[idx] = ~found
    spans: list[tuple[int, int, str]] = []
    i = 0
    while i < len(span):  # runs of one reason, not wrapped
        j = i + 1
        if not found[i]:
            while j < len(span) and not found[j] and reason[j] == reason[i]:
                j += 1
            spans.append((int(span[i]), int(span[i]) + (j - i), str(reason[i])))
        i = j
    return new, mask, spans


def through_edges(
    left: np.ndarray, right: np.ndarray, ops: list[Opening]
) -> tuple[np.ndarray, np.ndarray, dict[str, np.ndarray]]:
    """The edges carried through the openings: across each, that side is
    the other side's edge plus a width interpolated from one end of the
    opening to the other. Returns them and each side's mask of stations
    inside an opening."""
    n = len(left)
    out = {"left": np.asarray(left, float).copy(), "right": np.asarray(right, float).copy()}
    mask = {"left": np.zeros(n, bool), "right": np.zeros(n, bool)}
    for op in ops:
        idx = np.arange(op.start, op.stop) % n
        other = out["right" if op.side == "left" else "left"]
        frac = (np.arange(len(idx)) + 0.5) / len(idx)
        out[op.side][idx] = (
            op.width_before_m + frac * (op.width_after_m - op.width_before_m) - other[idx]
        )
        mask[op.side][idx] = True
    return out["left"], out["right"], mask


def reference_columns(
    survey: Survey,
    line: Any,
    dem: Surface,
    centre_e: np.ndarray,
    centre_n: np.ndarray,
    *,
    ordered: bool = False,
) -> None:
    """The columns of the smooth reference line (``line``, a
    :class:`.survey_line.SmoothLine`, along which ``survey`` was laid out):
    its heading and curvature, the measured centre line's offset from it,
    and the profiles fitted to the cross-sections' planes
    (:func:`.survey_line.fit_profile`): height, grade, vertical curvature,
    bank and twist."""
    c = survey.columns
    s = c["s_m"]
    c["heading_rad"] = np.asarray(line.heading, float)
    c["kappa_1_per_m"] = np.asarray(line.kappa, float)
    c["centre_m"] = offsets_along(
        line.x, line.y, line.length_m, centre_e, centre_n, s, ordered=ordered
    )
    prof = survey_line.fit_profile(c["z_section_m"], c["cross_slope"], line.h, closed=True)
    survey.meta["z_point"] = np.asarray(c["z_m"], float).copy()
    c["z_m"] = prof.z
    c["grade"] = prof.grade
    c["kappa_v_1_per_m"] = prof.kappa_v
    c["bank_rad"] = prof.bank
    c["twist_rad_per_m"] = prof.twist
    survey.meta["line"] = {
        **line.meta,
        "spacing_m": line.h,
        "centre_rms_m": float(np.sqrt(np.mean(c["centre_m"] ** 2))),
        "z_section_rms_m": float(np.sqrt(np.nanmean((c["z_section_m"] - prof.z) ** 2))),
    }


def derive_table(
    dem: Surface,
    walk: Walk,
    gate_e: float,
    gate_n: float,
    ds: float = DS_M,
    *,
    ortho: Ortho | None = None,
    plane: tuple[float, float] = PLANE_VIII,
    detect_openings: bool = True,
    ordered: bool = False,
) -> Survey:
    """The centre line (midpoint of the edges carried through the one-sided
    openings, smoothed, resampled every ``ds`` from the foot of the
    start/finish gate), the edges as found as offsets from it, the width,
    the elevation, the grade, the cross-slope, the painted line's width
    where it shows and, with ``ortho``, the kerbs' outer side. ``plane`` is
    the plane rectangular system the coordinates are in (for latitude and
    longitude). Set ``detect_openings=False`` for a walk already traced
    through its junctions. Set ordered=True for a figure eight whose walk
    starts at the gate, so neither edge is projected onto the other road."""
    ops = openings(walk.left, walk.right, ds) if detect_openings else []
    th_left, th_right, open_mask = through_edges(walk.left, walk.right, ops)
    half = int(round(SMOOTH_M / ds))
    # the asphalt's edges: in an opening the physical edge beyond the blend
    # line, closed across a lane's mouth
    phys = {"left": np.asarray(walk.left, float), "right": np.asarray(walk.right, float)}
    mouth: list[tuple[str, int, int, str]] = []
    for op in ops:
        outer = walk.left_outer if op.side == "left" else walk.right_outer
        phys[op.side], _, op_spans = physical_edge(phys[op.side], outer, op, ds)
        mouth += [(op.side, a, b, r) for a, b, r in op_spans]
    # the painted line's width was measured at the walk's edge, not this one
    line: dict[str, np.ndarray | None] = {"left": walk.left_line, "right": walk.right_line}
    for side, edge in (("left", walk.left), ("right", walk.right)):
        moved = np.abs(phys[side] - np.asarray(edge, float)) > 1e-9
        got = line[side]
        if got is not None and moved.any():
            line[side] = np.where(moved, np.nan, got)

    def points(lo: np.ndarray, ro: np.ndarray) -> tuple[np.ndarray, ...]:
        le = walk.east - walk.tn * lo
        ln = walk.north + walk.te * lo
        re = walk.east + walk.tn * ro
        rn = walk.north - walk.te * ro
        return tuple(moving_mean_closed(a, half) for a in (le, ln, re, rn))

    le, ln, re, rn = points(phys["left"], phys["right"])
    ble, bln, bre, brn = points(walk.left, walk.right)
    tle, tln, tre, trn = points(th_left, th_right)
    me = moving_mean_closed(0.5 * (tle + tre), half)
    mn = moving_mean_closed(0.5 * (tln + trn), half)
    me, mn = rotate_to_gate(me, mn, gate_e, gate_n)
    ce0, cn0, length0 = resample_closed(me, mn, ds)

    def on_line(
        ce: np.ndarray, cn: np.ndarray, length: float, te: np.ndarray, tn: np.ndarray
    ) -> Survey:
        """Everything as offsets from, and stations along, one line."""
        m = len(ce)
        s = np.arange(m) * (length / m)
        left = offsets_along(ce, cn, length, le, ln, s, ordered=ordered)
        right = -offsets_along(ce, cn, length, re, rn, s, ordered=ordered)
        blend_left = offsets_along(ce, cn, length, ble, bln, s, ordered=ordered)
        blend_right = -offsets_along(ce, cn, length, bre, brn, s, ordered=ordered)
        z = dem.sample(ce, cn)
        grade = grade_closed(z, length / m, GRADE_HALF_M)
        slope, rms, z_sec = cross_plane(dem, ce, cn, te, tn, left, right)
        lat, lon = jpc_to_latlon(ce, cn, plane)
        l_e, l_n = ce - tn * left, cn + te * left
        r_e, r_n = ce + tn * right, cn - te * right
        # the seed's stations on the centre line's own arc length
        seed_s, _ = project_closed(ce, cn, walk.east, walk.north, ordered=ordered)
        step = length / m
        nseed = len(walk.east)

        def to_table(i0: int, i1: int) -> tuple[np.ndarray, float, float]:
            idx = np.arange(i0, max(i1, i0 + 1)) % nseed
            a_s, b_s = float(seed_s[idx[0]]), float(seed_s[idx[-1]])
            if b_s < a_s:  # through the start
                k = np.r_[
                    np.arange(int(np.floor(a_s / step)), m),
                    np.arange(0, int(np.ceil(b_s / step)) + 1),
                ]
            else:
                k = np.arange(int(np.floor(a_s / step)), int(np.ceil(b_s / step)) + 1)
            return k % m, a_s, b_s

        bridged = {"left": np.zeros(m, bool), "right": np.zeros(m, bool)}
        spans = []
        for b in walk.bridges:
            k, a_s, b_s = to_table(int(round(b.s_from_m / ds)), int(round(b.s_to_m / ds)))
            bridged[b.side][k] = True
            spans.append(
                {
                    "side": b.side,
                    "s_from_m": a_s,
                    "s_to_m": b_s,
                    "length_m": b.length_m,
                    "reason": b.reason,
                    "largest departure (m)": b.max_dev_m,
                }
            )
        # the walk's bridges longer than a gap in a line
        walk_bridged = {"left": np.zeros(m, bool), "right": np.zeros(m, bool)}
        for b in walk.bridges:
            if b.length_m > BLEND_GAP_M:
                k, _, _ = to_table(int(round(b.s_from_m / ds)), int(round(b.s_to_m / ds)))
                walk_bridged[b.side][k] = True
        mouths = []
        for side, i0, i1, reason in mouth:
            k, a_s, b_s = to_table(i0, i1)
            bridged[side][k] = True
            row = {
                "side": side,
                "s_from_m": a_s,
                "s_to_m": b_s,
                "length_m": (i1 - i0) * ds,
                "reason": reason,
                "largest departure (m)": float("nan"),
            }
            spans.append(row)
            mouths.append(row)
        opened = {"left": np.zeros(m, bool), "right": np.zeros(m, bool)}
        open_rows = []
        for op in ops:
            # with the smoothings' reach either side (the edge's and the centre
            # line's), where the step shows
            k, a_s, b_s = to_table(op.start - 2 * half - 1, op.stop + 2 * half + 1)
            opened[op.side][k] = True
            open_rows.append(
                {
                    "side": op.side,
                    "s_from_m": a_s,
                    "s_to_m": b_s,
                    "edge moves (m, + outward)": op.step_m,
                    "width before (m)": op.width_before_m,
                    "width after (m)": op.width_after_m,
                }
            )
        # the blend lines where they are lines: not where the walk's edge was
        # bridged or jumps (from the edge onto the line, from the line's end back)
        blend = {}
        for side, b_off in (("left", blend_left), ("right", blend_right)):
            b_col = np.where(opened[side] & ~walk_bridged[side], b_off, np.nan)
            jump = np.abs(np.r_[b_col[1:], b_col[:1]] - b_col) > BLEND_STEP_M
            b_col[jump | np.roll(jump, 1)] = np.nan
            for r0, r1 in runs(np.isfinite(b_col)):
                if (r1 - r0) * step < BLEND_MIN_M:
                    b_col[np.arange(r0, r1) % m] = np.nan
            blend[side] = b_col
        # per-station values of the seed's stations, read at the nearest one
        order = np.argsort(seed_s)
        s_sorted = seed_s[order]
        pos = np.searchsorted(s_sorted, s) % nseed
        prev = (pos - 1) % nseed
        use_prev = np.abs(((s - s_sorted[prev] + length / 2) % length) - length / 2) < np.abs(
            ((s_sorted[pos] - s + length / 2) % length) - length / 2
        )
        nearest = order[np.where(use_prev, prev, pos)]

        def seed_value(a: np.ndarray | None) -> np.ndarray:
            return np.full(m, np.nan) if a is None else np.asarray(a, float)[nearest]

        cols = {
            "s_m": s,
            "x_m": ce,
            "y_m": cn,
            "lat": lat,
            "lon": lon,
            "left_x_m": l_e,
            "left_y_m": l_n,
            "right_x_m": r_e,
            "right_y_m": r_n,
            "left_m": left,
            "right_m": right,
            "width_m": left + right,
            "width_lines_m": np.where(np.isfinite(blend["left"]), blend["left"], left)
            + np.where(np.isfinite(blend["right"]), blend["right"], right),
            "z_m": z,
            "z_section_m": z_sec,
            "grade": grade,
            "cross_slope": slope,
            "cross_rms_m": rms,
            "left_line_m": seed_value(line["left"]),
            "right_line_m": seed_value(line["right"]),
            "left_kerb_m": np.full(m, np.nan),
            "right_kerb_m": np.full(m, np.nan),
            "left_bridged": bridged["left"].astype(int),
            "right_bridged": bridged["right"].astype(int),
            "left_open": opened["left"].astype(int),
            "right_open": opened["right"].astype(int),
            "left_blend_m": blend["left"],
            "right_blend_m": blend["right"],
        }
        spans.sort(key=lambda r: (r["s_from_m"], r["side"]))
        open_rows.sort(key=lambda r: (r["s_from_m"], r["side"]))
        mouths.sort(key=lambda r: (r["s_from_m"], r["side"]))
        survey = Survey(
            columns=cols,
            length_m=length,
            walk=walk,
            meta={"bridges": spans, "openings": open_rows, "mouths": mouths},
        )
        return survey

    # the measured centre line, then the smooth reference line fitted to it
    # (:mod:`.survey_line`), the edges and all else re-expressed against it
    first = on_line(ce0, cn0, length0, *tangents_closed(ce0, cn0, max(1, int(round(3.0 / ds)))))
    c0 = first.columns
    made = (c0["left_open"] + c0["right_open"] + c0["left_bridged"] + c0["right_bridged"]) > 0
    weak = survey_line.grown(made, survey_line.LINE_WEAK_REACH, closed=True)
    ref = survey_line.fit_line(
        ce0,
        cn0,
        closed=True,
        ds=ds,
        weights=np.where(weak, survey_line.LINE_WEAK, 1.0),
        ordered=ordered,
    )
    survey = on_line(ref.x, ref.y, ref.length_m, np.cos(ref.heading), np.sin(ref.heading))
    reference_columns(survey, ref, dem, ce0, cn0, ordered=ordered)
    cols = survey.columns
    step = survey.length_m / len(cols["s_m"])
    paint = {side: paint_widths(cols[f"{side}_line_m"], step)[0] for side in ("left", "right")}
    if ortho is not None:
        cols["left_kerb_m"], cols["right_kerb_m"] = kerb_offsets(survey, ortho, paint)
    limit_columns(survey)
    for side in ("left", "right"):
        cols[f"{side}_kerb_kind"] = np.full(len(cols["s_m"]), "", dtype=object)
        for part in KERB_PARTS:
            cols[f"{side}_kerb_{part}_m"] = np.full(len(cols["s_m"]), np.nan)
        cols[f"{side}_uncertain_m"] = np.full(len(cols["s_m"]), np.nan)
    return survey


#: Stretches where an edge is known to be uncertain (side, from, to, by how
#: much either way, m): where a rebuild with the walk's seed moved by
#: ± 1.5 m moves the edge by more than 0.1 m (the readiness review of
#: 2026-12-12; docs §2.12 B2c; ``tests/tire_model/lapsim/test_survey_seed.py``
#: holds the walk to it). Right s 505–555: where the pit exit's painted
#: island ends and the opening begins (the opening's start moves by 10 m);
#: 4343–4368: the pit entry's mouth; 776–794: T1's exit; 1564–1578: found
#: by the review with the single walk (not moved by the two-pass walk).
UNCERTAIN_EDGES: list[tuple[str, float, float, float]] = [
    ("right", 505.0, 555.0, 3.7),
    ("right", 776.0, 794.0, 0.6),
    ("right", 1564.0, 1578.0, 0.3),
    ("right", 4343.0, 4368.0, 0.5),
]


#: :func:`kerb_offsets`: a kerb is red paint (red over green by more than
#: ``KERB_RED``) within ``KERB_START_M`` of the edge (from 0.3 m inside it);
#: its red and white blocks are joined along by ``KERB_JOIN_M`` and its
#: outer side is the last red before a gap over ``KERB_GAP_M``, at most
#: ``KERB_MAX_M`` beyond the edge. A kerb's outer side lies beyond the
#: edge: red that ends at or inside it (a red-fringed pixel of a line
#: painted across the track, #572) is no kerb.
KERB_RED = 35
KERB_START_M = 0.9
KERB_JOIN_M = 5
KERB_GAP_M = 0.3
KERB_MAX_M = 4.0


def kerb_offsets(
    survey: Survey,
    ortho: Ortho,
    paint: dict[str, np.ndarray] | None = None,
) -> tuple[np.ndarray, np.ndarray]:
    """The kerbs' outer side as an offset from the centre line, per side
    (``NaN`` where no kerb borders the edge), read in the orthophoto. The
    red must start within :data:`KERB_START_M` of the painted line's outer
    side (``paint``: its width per station and side; 0 without), so a kerb
    laid beyond a white margin (a double row) is found. Red whose last
    pixel is not beyond the edge is not a kerb (:data:`KERB_RED`)."""
    c = survey.columns
    m = len(c["s_m"])
    te, tn = tangents_closed(c["x_m"], c["y_m"], 3)
    step = 0.1
    rel = np.arange(-0.3, KERB_MAX_M + 1e-9, step)
    out = []
    for side, sign in (("left", 1.0), ("right", -1.0)):
        oo = sign * (c[f"{side}_m"][:, None] + rel[None, :])
        rgb = ortho.sample(
            c["x_m"][:, None] - tn[:, None] * oo, c["y_m"][:, None] + te[:, None] * oo
        ).astype(np.int32)
        red = (rgb[..., 0] - rgb[..., 1]) > KERB_RED
        joined = red.copy()
        for d in range(1, KERB_JOIN_M + 1):
            joined |= np.roll(red, d, axis=0) | np.roll(red, -d, axis=0)
        reach = np.zeros(m) if paint is None else np.nan_to_num(paint[side])
        first = rel[None, :] <= (reach + KERB_START_M)[:, None]
        gap = int(round(KERB_GAP_M / step))
        res = np.full(m, np.nan)
        for k in np.flatnonzero((joined & first).any(axis=1)):
            row = joined[k]
            j = int(np.argmax(row))
            last = j
            while j < len(row):
                if row[j]:
                    last = j
                elif j - last > gap:
                    break
                j += 1
            if rel[last] + 0.5 * step <= 0.0:
                continue  # its outer side not beyond the edge: no kerb
            res[k] = c[f"{side}_m"][k] + rel[last] + 0.5 * step
        out.append(res)
    return out[0], out[1]


# ------------------------------------------------------------------ the track's limits

#: The painted edge line's width where it was not measured (the median on
#: the points, :func:`paint_lines`), and how far apart two measured stations
#: may be and still be one run of paint (whose median width the run takes).
PAINT_DEFAULT_M = 0.26
PAINT_JOIN_M = 30.0
#: A red run in the orthophoto that touches a lane's mouth (within this of
#: it, on the mouth's side) is the painted island between the lane and the
#: track (hatched in red and white), not a kerb.
ISLAND_REACH_M = 15.0
#: The kinds of limit (``*_limit_type``).
LIMIT_TYPES = ("paint", "kerb", "island", "merge", "mouth")
#: The track limit, as written in the table's header and README.
#: The definition (kept with the reader, :mod:`.survey_path`, which needs no
#: scipy).
LIMIT_DEFINITION = survey_path.LIMIT_DEFINITION


def paint_widths(line_m: np.ndarray, step: float) -> tuple[np.ndarray, np.ndarray]:
    """``(width, assumed)`` of the painted edge line at every station of a
    closed table: stations where it was measured (``line_m`` finite) within
    :data:`PAINT_JOIN_M` of one another are a run and take its median;
    elsewhere :data:`PAINT_DEFAULT_M`, flagged ``assumed``."""
    v = np.asarray(line_m, float)
    m = len(v)
    out = np.full(m, PAINT_DEFAULT_M)
    assumed = np.ones(m, bool)
    have = np.isfinite(v)
    if not have.any():
        return out, assumed
    join = int(round(PAINT_JOIN_M / step))
    idx = np.flatnonzero(have)
    gaps = (np.r_[idx[1:], idx[0] + m] - idx) - 1
    # a run starts after each gap over the join (round the lap)
    breaks = np.flatnonzero(gaps > join)
    if breaks.size == 0:
        out[:] = float(np.median(v[idx]))
        assumed[:] = False
        return out, assumed
    starts = idx[(breaks + 1) % len(idx)]
    ends = idx[breaks]
    for a, b in zip(starts, np.roll(ends, -1)):
        k = np.arange(a, b + 1 if b >= a else b + 1 + m) % m
        out[k] = float(np.nanmedian(v[k]))
        assumed[k] = False
    return out, assumed


def island_mask(
    kerb_m: np.ndarray, s: np.ndarray, length: float, mouths: list[dict[str, Any]], side: str
) -> np.ndarray:
    """Stations of the runs of ``kerb_m`` on ``side`` that touch one of that
    side's lane mouths (within :data:`ISLAND_REACH_M`): the painted islands
    between a pit lane and the track."""
    has = np.isfinite(kerb_m)
    out = np.zeros(len(s), bool)
    step = length / len(s)
    for a, b in runs(has):
        k = np.arange(a, b) % len(s)
        lo, hi = float(s[k[0]]), float(s[k[-1]])
        for mo in mouths:
            if mo["side"] != side or not str(mo["reason"]).startswith("lane mouth"):
                continue
            for end in (mo["s_from_m"], mo["s_to_m"]):
                near = min(
                    abs(((end - lo + length / 2) % length) - length / 2),
                    abs(((end - hi + length / 2) % length) - length / 2),
                )
                inside = ((end - lo) % length) <= ((hi - lo) % length) + step
                if near <= ISLAND_REACH_M or inside:
                    out[k] = True
    return out


def limit_columns(survey: Survey) -> None:
    """The track limits (:data:`LIMIT_DEFINITION`): per side the paint's
    width (``*_paint_m``), the limit's offset from the reference line
    (``*_limit_m``, outward like ``left_m`` and ``right_m``), its kind
    (``*_limit_type``), whether the paint's width there is the default
    (``*_limit_assumed``) and a painted island's outer side
    (``*_island_m``). Needs the kerbs (``*_kerb_m``) and the mouths."""
    c = survey.columns
    s = c["s_m"]
    step = survey.length_m / len(s)
    mouths = survey.meta.get("mouths", [])
    for side in ("left", "right"):
        edge = c[f"{side}_m"]
        paint, assumed = paint_widths(c[f"{side}_line_m"], step)
        kerb = c[f"{side}_kerb_m"]
        island = island_mask(kerb, s, survey.length_m, mouths, side)
        c[f"{side}_island_m"] = np.where(island, kerb, np.nan)
        kerb = np.where(island, np.nan, kerb)
        c[f"{side}_kerb_m"] = kerb
        mouth = np.zeros(len(s), bool)
        for mo in mouths:
            if mo["side"] == side and str(mo["reason"]).startswith("lane mouth"):
                lo, hi = mo["s_from_m"], mo["s_to_m"]
                mouth |= ((s - lo) % survey.length_m) <= ((hi - lo) % survey.length_m)
        kind = np.full(len(s), "paint", dtype=object)
        kind[c[f"{side}_open"] == 1] = "merge"
        kind[island] = "island"
        has_kerb = np.isfinite(kerb)
        kind[has_kerb] = "kerb"
        kind[mouth] = "mouth"
        limit = edge + paint
        limit = np.where(has_kerb, np.maximum(kerb, limit), limit)
        limit = np.where(mouth, edge, limit)
        c[f"{side}_paint_m"] = np.where(mouth, 0.0, paint)
        c[f"{side}_limit_m"] = limit
        c[f"{side}_limit_type"] = kind
        c[f"{side}_limit_assumed"] = (assumed | mouth).astype(int)


#: :func:`kerb_heights`: a kerb (or island) is cut in pieces of this
#: length along; its profile is the median height of the ground points
#: above the section's plane in bins of :data:`KERB_BIN_M` across, from
#: :data:`KERB_INSIDE_M` inside the edge (the asphalt's level, taken as
#: zero) to :data:`KERB_BEYOND_M` beyond the kerb's outer side; a bin needs
#: :data:`KERB_BIN_MIN` points. Raised: the middle at least
#: :data:`KERB_RAISED_M` above the asphalt, or the highest bin
#: :data:`KERB_RAISED_OUTER_M`.
KERB_PIECE_M = 10.0
KERB_PARTS = ("mid", "top", "beyond")
KERB_BIN_M = 0.1
KERB_INSIDE_M = 1.0
KERB_BEYOND_M = 0.8
KERB_BIN_MIN = 5
KERB_RAISED_M = 0.015
KERB_RAISED_OUTER_M = 0.025


def kerb_profile(
    beyond: np.ndarray, height: np.ndarray, width: float
) -> tuple[float, float, float, int]:
    """``(mid, top, beyond, points)`` of one piece of kerb from its points'
    offsets beyond the edge and heights above the plane: the median height
    over the kerb (0.3 m from the edge to 0.1 m short of its outer side),
    its highest bin there (a ramped kerb's outer lip) and the lowest bin
    from there to :data:`KERB_BEYOND_M` beyond its outer side (a drop, a
    gutter or a drain), each above the asphalt's level inside the edge
    (``NaN`` where a part has no bin)."""
    lo = -KERB_INSIDE_M - 0.2
    hi = width + KERB_BEYOND_M + 0.05
    k = (beyond > lo) & (beyond < hi)
    b, h = beyond[k], height[k]
    edges = np.arange(lo, hi + KERB_BIN_M, KERB_BIN_M)
    idx = np.digitize(b, edges) - 1
    centre = edges[:-1] + 0.5 * KERB_BIN_M
    prof = np.full(len(centre), np.nan)
    for i in range(len(centre)):
        sel = idx == i
        if sel.sum() >= KERB_BIN_MIN:
            prof[i] = float(np.median(h[sel]))

    def part(a: float, z: float) -> np.ndarray:
        return np.asarray((centre > a) & (centre < z) & np.isfinite(prof))

    inside, on = part(-KERB_INSIDE_M, -0.1), part(0.3, max(width - 0.1, 0.35))
    if not inside.any() or not on.any():
        return float("nan"), float("nan"), float("nan"), int(k.sum())
    base = float(np.median(prof[inside]))
    mid = float(np.median(prof[on])) - base
    j = int(np.flatnonzero(on)[np.argmax(prof[on])])
    top = float(prof[j]) - base
    after = part(centre[j] - 1e-9, width + KERB_BEYOND_M)
    drop = float(np.min(prof[after])) - base
    return mid, top, drop, int(k.sum())


def kerb_heights(survey: Survey, las_files: list[Path], dem: Raster) -> None:
    """The kerbs' and islands' height profile from the ground points, per
    piece of :data:`KERB_PIECE_M` (:func:`kerb_profile`): per side
    ``*_kerb_kind`` (``raised``, ``flat`` or ``island``), ``*_kerb_mid_m``,
    ``*_kerb_top_m`` and ``*_kerb_beyond_m`` (heights above the asphalt
    inside the edge, on the section's plane). LAS tiles are read one at a
    time and only the points in the kerbs' corridors kept."""
    from scipy.spatial import cKDTree

    c = survey.columns
    n = len(c["s_m"])
    step = survey.length_m / n
    hd = c["heading_rad"]
    tx, ty = np.cos(hd), np.sin(hd)
    outer: dict[str, np.ndarray] = {}
    ee, nn = [], []
    for side, sign in (("left", 1.0), ("right", -1.0)):
        o = np.where(np.isfinite(c[f"{side}_kerb_m"]), c[f"{side}_kerb_m"], c[f"{side}_island_m"])
        outer[side] = o
        k = np.flatnonzero(np.isfinite(o))
        for off in np.arange(-KERB_INSIDE_M - 0.3, 5.0, 0.5):
            d = sign * np.minimum(c[f"{side}_m"][k] + off, o[k] + KERB_BEYOND_M + 0.3)
            ee.append(c["x_m"][k] - ty[k] * d)
            nn.append(c["y_m"][k] + tx[k] * d)
        for side_k in KERB_PARTS:
            c[f"{side}_kerb_{side_k}_m"] = np.full(n, np.nan)
        c[f"{side}_kerb_kind"] = np.full(n, "", dtype=object)
    if not ee:
        return
    mask = corridor_mask(dem, np.concatenate(ee), np.concatenate(nn), 0.6)
    pe, pn, pz, ps = [], [], [], []
    for las in las_files:
        p = read_las(las)
        flat, ok = _cells(dem, p.east, p.north)
        sel = ok & np.isin(p.classification, (1, 2))
        sel[sel] = mask.reshape(-1)[flat[sel]]
        idx = np.flatnonzero(sel)
        sub = LasPoints(
            p.east[idx],
            p.north[idx],
            p.z[idx],
            p.intensity[idx],
            p.classification[idx],
            p.source[idx],
            p.scan_angle[idx],
        )
        keep = near_ground(sub, dem)
        pe.append(sub.east[keep])
        pn.append(sub.north[keep])
        pz.append(sub.z[keep])
        ps.append(sub.source[keep])
    if not pe:
        return
    px, py, pzz = np.concatenate(pe), np.concatenate(pn), np.asarray(np.concatenate(pz), float)
    _, i = cKDTree(np.c_[c["x_m"], c["y_m"]]).query(np.c_[px, py])
    dx, dy = px - c["x_m"][i], py - c["y_m"][i]
    along = dx * tx[i] + dy * ty[i]
    d = -dx * ty[i] + dy * tx[i]
    ok = np.abs(along) <= 0.5 * step + 0.05
    strips = survey.meta.get("strips")
    if strips is not None:  # the flight strips levelled (:mod:`.survey_strips`)
        pzz = pzz - strips.correction(
            np.mod(c["s_m"][i] + along, survey.length_m), np.concatenate(ps)
        )
    plane = c["z_section_m"][i] + c["cross_slope"][i] * d
    h = pzz - plane
    piece = max(1, int(round(KERB_PIECE_M / step)))
    for side, sign in (("left", 1.0), ("right", -1.0)):
        o = outer[side]
        island = np.isfinite(c[f"{side}_island_m"])
        on_side = ok & (sign * d > 0)
        beyond_all = sign * d - c[f"{side}_m"][i]
        for a, b in runs(np.isfinite(o)):
            for p0 in range(a, b, piece):
                k = np.arange(p0, min(p0 + piece, b)) % n
                if len(k) < max(2, piece // 3) and p0 > a:
                    k = np.arange(p0 - piece, b) % n  # a short tail joins the piece before
                member = np.zeros(n, bool)
                member[k] = True
                sel = on_side & member[i]
                width = float(np.nanmedian(o[k] - c[f"{side}_m"][k]))
                mid, out_h, drop, count = kerb_profile(beyond_all[sel], h[sel], width)
                c[f"{side}_kerb_mid_m"][k] = mid
                c[f"{side}_kerb_top_m"][k] = out_h
                c[f"{side}_kerb_beyond_m"][k] = drop
                if island[k].any():
                    kind = "island"
                elif not np.isfinite(mid) and not np.isfinite(out_h):
                    kind = ""
                elif (np.nan_to_num(mid) >= KERB_RAISED_M) or (
                    np.nan_to_num(out_h) >= KERB_RAISED_OUTER_M
                ):
                    kind = "raised"
                else:
                    kind = "flat"
                c[f"{side}_kerb_kind"][k] = kind


#: :func:`kerb_red_check`: red in the orthophoto (red over green by more
#: than :data:`KERB_RED`, as the kerbs are read) at least 0.2 m wide that
#: starts within :data:`RED_CHECK_REACH_M` of the painted line's outer side,
#: in 2 of 5 neighbouring stations (a kerb's red and white blocks are each
#: 1–3 m long); a run of :data:`RED_CHECK_MIN_M` or more of it with no kerb
#: (or island) within 4 stations, or of kerb with no such red within 4
#: stations, disagrees.
RED_CHECK_MIN_M = 5.0
RED_CHECK_REACH_M = 1.5


def kerb_red_check(survey: Survey, ortho: Ortho) -> dict[str, dict[str, list[tuple[float, float]]]]:
    """Where the kerb columns and the red in the orthophoto disagree, per
    side: ``missing`` (red with no kerb or island in the table) and
    ``false`` (a kerb with no red), as runs of stations ``(s_from, s_to)``
    at least :data:`RED_CHECK_MIN_M` long."""
    c = survey.columns
    s = c["s_m"]
    m = len(s)
    te, tn = tangents_closed(c["x_m"], c["y_m"], 3)
    bo = np.arange(0.0, 4.0 + 1e-9, 0.2)

    def grow(a: np.ndarray, r: int) -> np.ndarray:
        return np.asarray(
            np.convolve(np.r_[a[-r:], a, a[:r]].astype(float), np.ones(2 * r + 1), "valid") > 0
        )

    out: dict[str, dict[str, list[tuple[float, float]]]] = {}
    for side, sign in (("left", 1.0), ("right", -1.0)):
        oo = sign * (c[f"{side}_m"][:, None] + bo[None, :])
        rgb = ortho.sample(
            c["x_m"][:, None] - tn[:, None] * oo, c["y_m"][:, None] + te[:, None] * oo
        ).astype(np.int32)
        paint = c.get(f"{side}_paint_m", np.zeros(m))
        reach = np.nan_to_num(paint, nan=PAINT_DEFAULT_M) + RED_CHECK_REACH_M
        red = (rgb[..., 0] - rgb[..., 1]) > KERB_RED
        starts = np.where(red.any(axis=1), bo[np.argmax(red, axis=1)], np.inf)
        wide = (red.sum(axis=1) * 0.2 >= 0.2) & (starts <= reach)
        share = np.convolve(np.r_[wide[-2:], wide, wide[:2]].astype(float), np.ones(5) / 5, "valid")
        redrun = grow(share >= 0.4, 3)
        has = np.isfinite(c[f"{side}_kerb_m"])
        if f"{side}_island_m" in c:
            has = has | np.isfinite(c[f"{side}_island_m"])
        res: dict[str, list[tuple[float, float]]] = {}
        for name, mask in (("missing", redrun & ~grow(has, 4)), ("false", has & ~grow(redrun, 4))):
            res[name] = [
                (float(s[a % m]), float(s[(b - 1) % m]))
                for a, b in runs(mask)
                if (b - a) * survey.length_m / m >= RED_CHECK_MIN_M
            ]
        out[side] = res
    return out


#: The table's format (``# format:`` in its header): 2 since the smooth
#: reference line, its profiles, the limits and the kerbs' heights.
TABLE_FORMAT = 3

#: Columns as written, with their units and the decimals kept (``-1``: text).
TABLE_COLUMNS: dict[str, tuple[str, int]] = {
    "s_m": (
        "station: arc length along the reference line from the start/finish gate in the "
        "direction of travel, m (stations evenly spaced; the closing station is not repeated)",
        6,
    ),
    "x_m": (
        "reference line, easting, JGD2011 plane rectangular VIII (EPSG:6676), m: a smooth line "
        "fitted to the measured centre line (see centre_m)",
        6,
    ),
    "y_m": ("reference line, northing, EPSG:6676, m", 6),
    "lat": ("reference line, latitude, JGD2011, degrees", 8),
    "lon": ("reference line, longitude, JGD2011, degrees", 8),
    "heading_rad": (
        "reference line's heading, rad, counter-clockwise from east (mathematical), unwrapped "
        "(it falls by 2 pi over the clockwise lap)",
        9,
    ),
    "kappa_1_per_m": (
        "reference line's curvature, 1/m, positive in a RIGHT turn (the lap simulation's sign); "
        "linear between stations, which are joined by clothoids (see the header)",
        9,
    ),
    "centre_m": (
        "the measured centre line (the middle of the measured edges, carried through the "
        "openings) as an offset from the reference line, m, positive left",
        4,
    ),
    "left_x_m": ("left asphalt edge (as driven, as measured), easting, m", 3),
    "left_y_m": ("left asphalt edge, northing, m", 3),
    "right_x_m": ("right asphalt edge, easting, m", 3),
    "right_y_m": ("right asphalt edge, northing, m", 3),
    "left_m": ("distance from the reference line to the left edge, m (outward positive)", 3),
    "right_m": ("distance from the reference line to the right edge, m (outward positive)", 3),
    "width_m": (
        "asphalt width, m; in a one-sided opening it includes the merge area beyond the blend "
        "line (see width_lines_m)",
        3,
    ),
    "width_lines_m": (
        "width between the lines, m: width_m, except where a blend line is given "
        "(left_blend_m, right_blend_m), which is then taken as that side's edge",
        3,
    ),
    "left_limit_m": (
        "distance from the reference line to the left track limit, m (outward positive; the "
        "definition is in the header)",
        3,
    ),
    "right_limit_m": ("the same on the right, m", 3),
    "left_limit_type": (
        "what the left limit is: paint, kerb, island, merge or mouth (see the header)",
        -1,
    ),
    "right_limit_type": ("the same on the right", -1),
    "left_limit_assumed": (
        "1 where the left limit rests on the paint's default width (not measured near there) "
        "or on a mouth's taper",
        0,
    ),
    "right_limit_assumed": ("the same on the right", 0),
    "left_paint_m": (
        "width of the painted edge line taken at the left edge, m: the median of the run where "
        "it was measured, else 0.26 (left_limit_assumed); 0 across a mouth",
        3,
    ),
    "right_paint_m": ("the same on the right, m", 3),
    "z_m": (
        "road height on the reference line, JGD2011 orthometric, m: a piecewise-parabolic fit "
        "to z_section_m (grade and kappa_v_1_per_m are its derivatives); since format 3 on the "
        "ground points with the flight strips levelled, the lap's level over +-250 m the "
        "ground model's",
        5,
    ),
    "z_section_m": (
        "height of the plane fitted across the asphalt at the reference line (offset 0), m, "
        "per station as measured on the LiDAR ground points with the flight strips levelled "
        "(edges less 1 m, the merge area beyond a blend line left out), the level over +-250 m "
        "the ground model's (the ground model's own where the points are too few)",
        4,
    ),
    "grade": ("dz/ds of z_m (positive uphill in the direction of travel)", 6),
    "kappa_v_1_per_m": (
        "vertical curvature d(grade)/ds of z_m, 1/m (positive in a sag, negative over a crest)",
        8,
    ),
    "cross_slope": (
        "cross-slope of the plane fitted across the asphalt, per station as measured on the "
        "levelled ground points (as z_section_m), positive where the left side is higher",
        5,
    ),
    "bank_rad": (
        "bank, rad, positive where the LEFT side is higher: atan of a piecewise-linear fit to "
        "cross_slope",
        7,
    ),
    "twist_rad_per_m": ("d(bank_rad)/ds, rad/m", 9),
    "cross_rms_m": (
        "rms of the 0.5 m ground model about its own least-squares line across the asphalt (a "
        "crown, a dip), m",
        4,
    ),
    "left_line_m": (
        "width of the painted line at the left edge where its outer side shows (asphalt "
        "beyond it), from the LiDAR points; empty elsewhere, m",
        3,
    ),
    "right_line_m": ("the same at the right edge, m", 3),
    "left_kerb_m": (
        "distance from the reference line to the outer side of a kerb bordering the left "
        "edge, from the orthophoto; empty where there is none, m",
        3,
    ),
    "right_kerb_m": ("the same on the right, m", 3),
    "left_island_m": (
        "distance from the reference line to the outer side of a painted island (hatched, "
        "between a pit lane and the track) beyond the left edge; empty elsewhere, m",
        3,
    ),
    "right_island_m": ("the same on the right, m", 3),
    "left_kerb_kind": (
        "the left kerb or island from the ground points, per piece of 10 m: raised, flat or "
        "island; empty where there is none",
        -1,
    ),
    "right_kerb_kind": ("the same on the right", -1),
    "left_kerb_mid_m": (
        "median height of the left kerb above the asphalt inside the edge (0.3 m from the "
        "edge to 0.1 m short of its outer side), m",
        3,
    ),
    "right_kerb_mid_m": ("the same on the right, m", 3),
    "left_kerb_top_m": ("highest point of the left kerb there above the asphalt, m", 3),
    "right_kerb_top_m": ("the same on the right, m", 3),
    "left_kerb_beyond_m": (
        "lowest point from the kerb's top to 0.8 m beyond its outer side, above the asphalt, "
        "m (a drop, a gutter or a drain where negative)",
        3,
    ),
    "right_kerb_beyond_m": ("the same on the right, m", 3),
    "left_bridged": ("1 where the left edge was interpolated (no edge or a jump)", 0),
    "right_bridged": ("1 where the right edge was interpolated", 0),
    "left_open": (
        "1 where the left side is a one-sided opening (a pit lane's blend line cutting into the "
        "track): the edge is the physical edge of the asphalt beyond the line (the merge area "
        "is track), the centre line was taken to the edge outside the opening carried across",
        0,
    ),
    "right_open": ("the same on the right", 0),
    "left_blend_m": (
        "in a one-sided opening on the left, distance from the reference line to the blend "
        "line (a painted marking on the track, not its edge; negative across the reference "
        "line); empty elsewhere and where the walk jumped onto or off the line (no line "
        "there), m",
        3,
    ),
    "right_blend_m": ("the same on the right", 3),
    "left_uncertain_m": (
        "where the left edge is known to be uncertain (the walk moves it when its seed is "
        "moved), how far either way, m; empty elsewhere",
        2,
    ),
    "right_uncertain_m": ("the same on the right, m", 2),
}


#: Fuji's columns: :data:`TABLE_COLUMNS` (which Okayama's table builds on)
#: with the kerbs' and islands' photo said to be moved onto the LiDAR.
FUJI_COLUMNS: dict[str, tuple[str, int]] = dict(TABLE_COLUMNS)
FUJI_COLUMNS.update(
    {
        "left_kerb_m": (
            "distance from the reference line to the outer side of a kerb bordering the left "
            "edge, from the orthophoto's red, the photo moved onto the LiDAR (the move is in "
            "the header); its outer side lies beyond the edge; empty where there is none, m",
            3,
        ),
        "left_island_m": (
            "distance from the reference line to the outer side of a painted island (hatched, "
            "between a pit lane and the track) beyond the left edge, from the orthophoto moved "
            "as the kerbs' is; empty elsewhere, m",
            3,
        ),
    }
)


def write_table(
    survey: Any,
    path: Path,
    header: list[str],
    *,
    columns: dict[str, tuple[str, int]] | None = None,
    attribution: str = ATTRIBUTION,
) -> Path:
    """The table as CSV with ``#`` comment lines first (the attribution,
    the columns' meanings and ``header``). ``survey`` is anything with a
    ``columns`` dict (a :class:`Survey`, the pit lane's table);
    ``columns`` defaults to :data:`TABLE_COLUMNS`."""
    spec = TABLE_COLUMNS if columns is None else columns
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    lines = [f"# {attribution}", *[f"# {h}" for h in header], "# columns:"]
    lines += [f"#   {k}: {desc}" for k, (desc, _) in spec.items()]
    lines.append(",".join(spec))
    cols = [survey.columns[k] for k in spec]
    fmts = ["text" if dec < 0 else (f"{{:.{dec}f}}" if dec else "{:d}") for _, dec in spec.values()]
    for i in range(len(cols[0])):
        cells = []
        for c, f in zip(cols, fmts):
            v = c[i]
            if f == "text":
                cells.append("" if v is None or (isinstance(v, float) and v != v) else str(v))
            elif f == "{:d}":
                cells.append(str(int(v)))
            elif np.isfinite(v):
                cells.append(f.format(float(v)))
            else:
                cells.append("")
        lines.append(",".join(cells))
    path.write_text("\n".join(lines) + "\n", encoding="utf-8")
    return path


def read_table(path: Path) -> dict[str, np.ndarray]:
    """A table written by :func:`write_table`, as arrays by column (a text
    column as an object array of strings, ``""`` where empty)."""
    text = Path(path).read_text(encoding="utf-8")
    rows = [r for r in text.splitlines() if r and not r.startswith("#")]
    names = rows[0].split(",")
    cells = np.array([r.split(",") for r in rows[1:]], dtype=object).reshape(-1, len(names))
    out: dict[str, np.ndarray] = {}
    for i, k in enumerate(names):
        col = cells[:, i]
        try:
            out[k] = np.array([float(v) if v != "" else np.nan for v in col], dtype=float)
        except ValueError:
            out[k] = np.asarray(col, dtype=object)
    return out


# ------------------------------------------------------------------ figures

ORTHO_CELL_M = 0.2


@dataclass
class Ortho:
    """The orthophoto mosaic: RGB, north-up, its north-west corner and its
    pixel's size (Fuji's 0.2 m, Okayama's 0.25 m)."""

    rgb: np.ndarray
    east0: float
    north1: float
    cell: float = ORTHO_CELL_M

    def extent(self) -> tuple[float, float, float, float]:
        h, w = self.rgb.shape[:2]
        return (
            self.east0,
            self.east0 + w * self.cell,
            self.north1 - h * self.cell,
            self.north1,
        )

    def sample(self, pe: np.ndarray, pn: np.ndarray) -> np.ndarray:
        """The nearest pixel's colour at each point."""
        h, w = self.rgb.shape[:2]
        j = np.clip(np.floor((pe - self.east0) / self.cell).astype(int), 0, w - 1)
        i = np.clip(np.floor((self.north1 - pn) / self.cell).astype(int), 0, h - 1)
        return np.asarray(self.rgb[i, j])

    def moved(self, east_m: float, north_m: float) -> Ortho:
        """The same pixels with everything on them moved ``east_m`` east and
        ``north_m`` north: only the corner moves, so a shift of a fraction
        of a pixel is applied exactly and the pixels are not resampled."""
        return Ortho(self.rgb, self.east0 + east_m, self.north1 + north_m, self.cell)


def ortho_mosaic(root: Path, codes: list[str], *, fetch: bool = True) -> Ortho:
    """The 0.2 m orthophoto over ``codes``, read one sheet at a time."""
    from PIL import Image

    frame = mosaic_frame(codes, cell=ORTHO_CELL_M)
    rows, cols = frame.shape
    frame.values = np.zeros((0, 0), np.float32)
    img = np.full((rows, cols, 3), 255, np.uint8)
    for code in codes:
        folder = fetch_tile(root, "Ortho", code) if fetch else root / "Ortho" / code
        for tif in sorted(folder.glob("*.tif")):
            tile = np.asarray(Image.open(tif).convert("RGB"))
            e0, _, _, n1 = tile_extent(code)
            r0 = int(round((frame.north1 - n1) / ORTHO_CELL_M))
            c0 = int(round((e0 - frame.east0) / ORTHO_CELL_M))
            h, w = min(tile.shape[0], rows - r0), min(tile.shape[1], cols - c0)
            img[r0 : r0 + h, c0 : c0 + w] = tile[:h, :w]
    return Ortho(img, frame.east0, frame.north1)


# ------------------------------------------------------------------ the photo on the LiDAR

#: :func:`photo_shift`: the photo's luminance against the LiDAR's intensity
#: raster, in windows of ``SHIFT_WINDOW_M`` along the line and
#: ``SHIFT_HALF_M`` either side of it; the photo is averaged over each
#: intensity cell's square (exactly, through its summed-area table) moved by
#: a trial shift, and each window's correlation is read on a grid of shifts
#: ``SHIFT_COARSE_M`` apart within ``SHIFT_SEARCH_M``, then
#: ``SHIFT_FINE_M`` apart within ``SHIFT_FINE_HALF_M`` of the lap's best; a
#: peak is placed between the grid's points by a quadratic fitted to the
#: 5 × 5 about it. The lap's shift (and each of ``SHIFT_PARTS`` parts of the lap)
#: is the peak of its windows' summed correlation.
SHIFT_WINDOW_M = 60.0
SHIFT_HALF_M = 15.0
SHIFT_SEARCH_M = 1.2
SHIFT_COARSE_M = 0.2
SHIFT_FINE_M = 0.1
SHIFT_FINE_HALF_M = 0.6
SHIFT_PARTS = 5
#: The shift applied to the photo is the measured one rounded to this (m),
#: so that a rebuild applies the same one to the last bit.
SHIFT_ROUND_M = 0.01
#: The gate: what is left of the shift, measured again on the moved photo,
#: at most this (m).
SHIFT_TOL_M = 0.1
SHIFT_THREADS = 8


@dataclass
class PhotoShift:
    """Where the photo puts things less where the LiDAR does (m east and
    north), for the lap (``east_m``, ``north_m``, the summed correlation's
    peak ``corr``), per part of the lap (``parts``: ``s_from_m``,
    ``s_to_m``, ``east_m``, ``north_m``) and per window (``windows``: the
    same and ``corr``; NaN where the window's peak lies on the search's
    edge)."""

    east_m: float
    north_m: float
    corr: float
    parts: list[dict[str, float]]
    windows: list[dict[str, float]]


def _quadratic_peak(
    z: np.ndarray, xs: np.ndarray, ys: np.ndarray, half: int = 2
) -> tuple[float, float, float]:
    """The peak of ``z[a, b]`` (at ``xs[a]``, ``ys[b]``, evenly spaced)
    between the grid's points: a quadratic surface fitted by least squares
    to the ``2·half + 1`` square about the largest value (5 × 5: a ridge,
    where one direction is weakly held, still has a maximum). NaN where that
    square reaches the grid's edge, the surface has no maximum or the
    maximum lies outside the square."""
    a, b = np.unravel_index(int(np.nanargmax(z)), z.shape)
    if min(a, b) < half or a >= z.shape[0] - half or b >= z.shape[1] - half:
        return float("nan"), float("nan"), float(z[a, b])
    g = np.arange(-half, half + 1, dtype=float)
    u, v = (q.ravel() for q in np.meshgrid(g, g, indexing="ij"))
    f = z[a - half : a + half + 1, b - half : b + half + 1].ravel()
    k = np.linalg.lstsq(np.c_[np.ones(len(u)), u, v, u * u, u * v, v * v], f, rcond=None)[0]
    hess = np.array([[2 * k[3], k[4]], [k[4], 2 * k[5]]])
    if not (np.linalg.det(hess) > 0 and hess[0, 0] < 0):
        return float("nan"), float("nan"), float(z[a, b])
    du, dv = np.linalg.solve(hess, -k[1:3])
    if abs(du) > half or abs(dv) > half:
        return float("nan"), float("nan"), float(z[a, b])
    peak = k[0] + k[1] * du + k[2] * dv + k[3] * du * du + k[4] * du * dv + k[5] * dv * dv
    dx, dy = float(xs[1] - xs[0]), float(ys[1] - ys[0])
    return float(xs[a] + du * dx), float(ys[b] + dv * dy), float(peak)


def photo_shift(
    ortho: Ortho,
    intensity: Raster,
    east: np.ndarray,
    north: np.ndarray,
    *,
    window_m: float = SHIFT_WINDOW_M,
    half_m: float = SHIFT_HALF_M,
    search_m: float = SHIFT_SEARCH_M,
) -> PhotoShift:
    """The photo's shift against the LiDAR along a closed line (``east``,
    ``north``; stations about a metre apart): see :data:`SHIFT_WINDOW_M`.
    The photo is read where ``ortho`` places it, so a moved :class:`Ortho`
    gives what is left of the shift. Deterministic: each trial shift is
    computed on its own."""
    from concurrent.futures import ThreadPoolExecutor

    from scipy.spatial import cKDTree

    east, north = np.asarray(east, float), np.asarray(north, float)
    s = np.r_[0.0, np.cumsum(np.hypot(np.diff(east), np.diff(north)))]
    rgb = ortho.rgb
    lum = 0.299 * rgb[..., 0] + 0.587 * rgb[..., 1] + 0.114 * rgb[..., 2]
    h, w = lum.shape
    sat = np.zeros((h + 1, w + 1))
    sat[1:, 1:] = lum.cumsum(axis=0).cumsum(axis=1)
    del lum
    # the intensity's cells within half_m of the line, by window
    c = intensity.cell
    rows, cols = intensity.shape
    reach = half_m + c
    j = np.arange(
        max(0, int(np.floor((east.min() - reach - intensity.east0) / c))),
        min(cols, int(np.ceil((east.max() + reach - intensity.east0) / c))),
    )
    i = np.arange(
        max(0, int(np.floor((intensity.north1 - north.max() - reach) / c))),
        min(rows, int(np.ceil((intensity.north1 - north.min() + reach) / c))),
    )
    jj, ii = (a.ravel() for a in np.meshgrid(j, i))
    ce = intensity.east0 + (jj + 0.5) * c
    cn = intensity.north1 - (ii + 0.5) * c
    dist, near = cKDTree(np.c_[east, north]).query(np.c_[ce, cn])
    val = np.asarray(intensity.values[ii, jj], float)
    keep = (dist <= half_m) & np.isfinite(val)
    ce, cn, val = ce[keep], cn[keep], val[keep]
    win = (s[near[keep]] // window_m).astype(int)
    nw = int(win.max()) + 1
    count = np.bincount(win, minlength=nw).astype(float)
    vv = val - (np.bincount(win, val, nw) / count)[win]
    v2 = np.bincount(win, vv * vv, nw)
    area = (c / ortho.cell) ** 2

    def table(e: np.ndarray, n: np.ndarray) -> np.ndarray:
        u = np.clip((e - ortho.east0) / ortho.cell, 0.0, w)
        v = np.clip((ortho.north1 - n) / ortho.cell, 0.0, h)
        u0 = np.minimum(u.astype(np.int64), w - 1)
        v0 = np.minimum(v.astype(np.int64), h - 1)
        fu, fv = u - u0, v - v0
        top = sat[v0, u0] * (1 - fu) + sat[v0, u0 + 1] * fu
        bottom = sat[v0 + 1, u0] * (1 - fu) + sat[v0 + 1, u0 + 1] * fu
        return np.asarray(top * (1 - fv) + bottom * fv)

    def corr(shift: tuple[float, float]) -> np.ndarray:
        e, n = ce + shift[0], cn + shift[1]
        q = 0.5 * c
        p = table(e + q, n - q) - table(e - q, n - q) - table(e + q, n + q) + table(e - q, n + q)
        p = p / area
        pp = p - (np.bincount(win, p, nw) / count)[win]
        with np.errstate(invalid="ignore", divide="ignore"):
            return np.asarray(
                np.bincount(win, pp * vv, nw) / np.sqrt(np.bincount(win, pp * pp, nw) * v2)
            )

    def surface(xs: np.ndarray, ys: np.ndarray) -> np.ndarray:
        grid = [(float(x), float(y)) for x in xs for y in ys]
        with ThreadPoolExecutor(SHIFT_THREADS) as ex:
            got = list(ex.map(corr, grid))
        return np.asarray(got).T.reshape(nw, len(xs), len(ys))

    def axis(centre: float, half: float, step: float) -> np.ndarray:
        k = int(round(half / step))
        return np.round(centre + step * np.arange(-k, k + 1), 6)

    xs = axis(0.0, search_m, SHIFT_COARSE_M)
    coarse = surface(xs, xs)
    a, b = np.unravel_index(int(np.nanargmax(np.nansum(coarse, axis=0))), coarse.shape[1:])
    fx = axis(float(xs[a]), SHIFT_FINE_HALF_M, SHIFT_FINE_M)
    fy = axis(float(xs[b]), SHIFT_FINE_HALF_M, SHIFT_FINE_M)
    fine = surface(fx, fy)
    good = np.isfinite(fine).all(axis=(1, 2))
    lap_e, lap_n, lap_c = _quadratic_peak(fine[good].sum(axis=0) / good.sum(), fx, fy)
    length = float(s[-1] + np.hypot(east[0] - east[-1], north[0] - north[-1]))
    parts = []
    for p in range(SHIFT_PARTS):
        lo, hi = p * length / SHIFT_PARTS, (p + 1) * length / SHIFT_PARTS
        mid = (np.arange(nw) + 0.5) * window_m
        sel = good & (mid >= lo) & (mid < hi)
        pe, pn, _ = _quadratic_peak(fine[sel].sum(axis=0), fx, fy)
        parts.append({"s_from_m": lo, "s_to_m": hi, "east_m": pe, "north_m": pn})
    windows = []
    for k in range(nw):
        if good[k]:
            we, wn, wc = _quadratic_peak(fine[k], fx, fy)
        else:
            we = wn = wc = float("nan")
        windows.append(
            {
                "s_from_m": k * window_m,
                "s_to_m": min((k + 1) * window_m, length),
                "east_m": we,
                "north_m": wn,
                "corr": wc,
            }
        )
    return PhotoShift(lap_e, lap_n, lap_c, parts, windows)


def applied_shift(shift: PhotoShift) -> tuple[float, float]:
    """The move that puts the photo on the LiDAR: the measured shift's
    opposite, rounded to :data:`SHIFT_ROUND_M`."""

    def r(v: float) -> float:
        return float(round(round(-v / SHIFT_ROUND_M) * SHIFT_ROUND_M, 6)) + 0.0

    return r(shift.east_m), r(shift.north_m)


#: The overview's title (Fuji's; :func:`draw_overview` takes another).
OVERVIEW_TITLE = (
    "Fuji Speedway GP: asphalt edges and centre line from VIRTUAL SHIZUOKA 2019 LiDAR\n"
    "orthophoto and derived lines: (c) Shizuoka Prefecture, CC BY 4.0; labels: s (m)"
)
OVERVIEW_AXES = ("easting, EPSG:6676 (m)", "northing (m)")


def draw_overview(
    survey: Survey,
    ortho: Ortho,
    path: Path,
    *,
    title: str = OVERVIEW_TITLE,
    axes: tuple[str, str] = OVERVIEW_AXES,
) -> Path:
    """The edges and the centre line over the orthophoto, the whole lap."""
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    c = survey.columns
    fig, ax = plt.subplots(figsize=(16, 16))
    step = 5
    ax.imshow(ortho.rgb[::step, ::step], extent=ortho.extent(), interpolation="bilinear")
    close = lambda a: np.r_[a, a[:1]]  # noqa: E731
    ax.plot(close(c["left_x_m"]), close(c["left_y_m"]), color="#00e5ff", lw=0.6, label="left edge")
    ax.plot(
        close(c["right_x_m"]), close(c["right_y_m"]), color="#ff3df5", lw=0.6, label="right edge"
    )
    ax.plot(close(c["x_m"]), close(c["y_m"]), color="#ffe14d", lw=0.5, label="centre line")
    for k in range(0, len(c["s_m"]), 500):
        ax.annotate(
            f"{c['s_m'][k]:.0f}",
            (c["x_m"][k], c["y_m"][k]),
            color="white",
            fontsize=8,
            bbox={"facecolor": "black", "alpha": 0.6, "pad": 1, "lw": 0},
        )
    pad = 40.0
    ax.set_xlim(np.min(c["x_m"]) - pad, np.max(c["x_m"]) + pad)
    ax.set_ylim(np.min(c["y_m"]) - pad, np.max(c["y_m"]) + pad)
    ax.set_xlabel(axes[0])
    ax.set_ylabel(axes[1])
    ax.set_title(title)
    ax.legend(loc="lower right")
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    fig.savefig(path, dpi=110, bbox_inches="tight")
    plt.close(fig)
    return path


def draw_strips(
    survey: Survey,
    ortho: Ortho,
    intensity: Raster,
    out_dir: Path,
    *,
    span_m: float = 250.0,
    per_figure: int = 6,
    b2_offset: np.ndarray | None = None,
) -> list[Path]:
    """The lap straightened along the centre line, ``span_m`` per panel,
    orthophoto and intensity side by side, with both edges, the bridged
    stretches (dotted) and, where given, the B2 line's offset."""
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    c = survey.columns
    s = c["s_m"]
    te, tn = tangents_closed(c["x_m"], c["y_m"], 3)
    off = np.arange(-20.0, 20.0 + 1e-9, ORTHO_CELL_M)
    pe = c["x_m"][:, None] - tn[:, None] * off[None, :]
    pn = c["y_m"][:, None] + te[:, None] * off[None, :]
    rgb = ortho.sample(pe, pn)
    inten = intensity.sample(pe, pn)
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    starts = np.arange(0.0, s[-1] + 1.0, span_m)
    paths = []
    for f0 in range(0, len(starts), per_figure):
        group = starts[f0 : f0 + per_figure]
        fig, axs = plt.subplots(1, 2 * len(group), figsize=(3.2 * 2 * len(group), 15))
        axs = np.atleast_1d(axs)
        for g, a in enumerate(group):
            sel = (s >= a) & (s < a + span_m)
            ss = s[sel]
            for h, (ax, data) in enumerate(((axs[2 * g], rgb[sel]), (axs[2 * g + 1], inten[sel]))):
                if h == 0:
                    ax.imshow(data, aspect="auto", extent=(off[0], off[-1], ss[-1], ss[0]))
                else:
                    ax.imshow(
                        data,
                        cmap="gray",
                        vmin=0,
                        vmax=2500,
                        aspect="auto",
                        extent=(off[0], off[-1], ss[-1], ss[0]),
                        interpolation="nearest",
                    )
                for side, sign, col in (("left", 1, "#00e5ff"), ("right", -1, "#ff3df5")):
                    o = sign * c[f"{side}_m"][sel]
                    br = c[f"{side}_bridged"][sel].astype(bool)
                    op = c[f"{side}_open"][sel].astype(bool)
                    ax.plot(np.where(br | op, np.nan, o), ss, color=col, lw=0.9)
                    ax.plot(np.where(br, o, np.nan), ss, color="yellow", lw=1.6, ls=":")
                    ax.plot(np.where(op & ~br, o, np.nan), ss, color="#7cff4d", lw=1.2, ls="--")
                    ax.plot(sign * c[f"{side}_kerb_m"][sel], ss, color="red", lw=0.6)
                if b2_offset is not None:
                    ax.plot(b2_offset[sel], ss, color="#ff8c00", lw=0.7)
                ax.set_xticks(range(-20, 21, 10))
                ax.tick_params(labelsize=7)
            axs[2 * g].set_title(f"s {a:.0f}–{a + span_m:.0f} m", fontsize=9)
        fig.suptitle(
            "straightened along the centre line: left of each pair orthophoto, right intensity; "
            "x = offset (m, left +), y = s (m); cyan left edge, magenta right edge, yellow dotted "
            "bridged, green dashed a one-sided opening, red a kerb's outer side, orange the B2 "
            "line. Data (c) Shizuoka Prefecture, CC BY 4.0",
            fontsize=10,
        )
        p = out_dir / f"strips_{int(group[0]):04d}.png"
        fig.savefig(p, dpi=70, bbox_inches="tight")
        plt.close(fig)
        paths.append(p)
    return paths


def paint_lines(survey: Survey, ortho: Ortho, every: int = 3) -> dict[str, float]:
    """The painted edge line's width, read in the orthophoto where it lies
    between darker surface on both sides: within ± 1.5 m of each edge, the
    widest run of white pixels (mean of RGB over 175, spread under 30)
    with grey on either side. The table's edges stop at the paint's inner
    side, so a width to the paint's outer side is about twice this more.
    ``count``, ``width_m`` (median), ``centre_out_m`` (median distance of the
    line's middle outside the edge, which carries the orthophoto's
    registration against the LiDAR as well)."""
    c = survey.columns
    te, tn = tangents_closed(c["x_m"], c["y_m"], 3)
    step = 0.1
    rel = np.arange(-1.5, 1.5 + 1e-9, step)
    widths, centres = [], []
    for side, sign in (("left", 1.0), ("right", -1.0)):
        for k in range(0, len(c["s_m"]), every):
            oo = sign * (c[f"{side}_m"][k] + rel)
            rgb = ortho.sample(c["x_m"][k] - tn[k] * oo, c["y_m"][k] + te[k] * oo).astype(float)
            bright = rgb.mean(axis=1)
            spread = rgb.max(axis=1) - rgb.min(axis=1)
            white = (bright > 175) & (spread < 30)
            if not white.any():
                continue
            a, b = max(runs(np.r_[white, False]), key=lambda r: r[1] - r[0])
            if a == 0 or b >= len(white) or b - a >= 10:
                continue
            grey = lambda i: 60 < bright[i] < 160 and spread[i] < 25  # noqa: E731
            if grey(a - 1) and grey(b):
                widths.append((b - a) * step)
                centres.append(rel[0] + 0.5 * (a + b - 1) * step)
    if not widths:
        return {"count": 0.0, "width_m": float("nan"), "centre_out_m": float("nan")}
    return {
        "count": float(len(widths)),
        "width_m": float(np.median(widths)),
        "centre_out_m": float(np.median(centres)),
    }


# ------------------------------------------------------------------ the gate (#251)

#: The operator's figures (Fuji Speedway): the official lap length (measured
#: on the centre line), the width range, the altitude range and the steepest
#: grades.
OFFICIAL_LENGTH_M = 4563.0
LENGTH_TOL = 0.005
OFFICIAL_WIDTH_M = (15.0, 25.0)
OFFICIAL_ALT_M = (545.0, 585.0)
OFFICIAL_GRADE = (-0.1005, 0.0888)
#: Set before the numbers were read: the operator's altitudes are round
#: to 5 m, so each extreme passes within half of that; a steepest grade
#: (the table's ± 5 m difference) within half a percentage point.
ALT_TOL_M = 2.5
GRADE_TOL = 0.005
#: The pit straight: the stations round the start/finish where the left
#: edge (the clean side, a wall and grass) stays within this of the line
#: fitted to it over ± ``PIT_FIT_M`` of the gate.
PIT_FIT_M = 200.0
PIT_TOL_M = 1.0
#: An edge moving more than this from one metre to the next is a step.
STEP_REPORT_M = 0.5
#: Set with the analyst's review (2026-12-11), before the second run: the
#: centre line's curvature on the pit straight (over ± 5 m), whose road is
#: straight, is at most this; a width to the paint's outer side has this
#: tolerance for the line's width; the relief along the centre line is
#: within this of the B2 track's logged relief (the median of the laps' GPS
#: altitude along the driven line, not the centre line).
STRAIGHT_KAPPA_MAX = 0.01
PAINT_TOL_M = 0.2
RELIEF_TOL_M = 1.0


def pit_straight(cols: dict[str, np.ndarray]) -> tuple[float, float]:
    """``(s_from, s_to)`` of the pit straight (``s_from`` before the gate,
    so larger than ``s_to``): see :data:`PIT_TOL_M`."""
    x, y, s = cols["left_x_m"], cols["left_y_m"], cols["s_m"]
    n = len(x)
    ds = s[1] - s[0]
    k = int(round(PIT_FIT_M / ds))
    idx = np.r_[n - k : n, 0:k]
    pts = np.c_[x[idx], y[idx]]
    mean = pts.mean(axis=0)
    _, _, vt = np.linalg.svd(pts - mean)
    d = vt[0]

    def off(i: int) -> float:
        return float(abs((x[i % n] - mean[0]) * d[1] - (y[i % n] - mean[1]) * d[0]))

    a = 0
    while off(a - 1) < PIT_TOL_M and a > -n // 2:
        a -= 1
    b = 0
    while off(b + 1) < PIT_TOL_M and b < n // 2:
        b += 1
    return float(s[a % n]), float(s[b % n])


def pit_range(cols: dict[str, np.ndarray]) -> tuple[float, float]:
    """The pit straight (:func:`pit_straight`) with the one-sided openings
    that overlap it (the pit lanes' blend lines run on past it)."""
    p0, p1 = pit_straight(cols)
    s = cols["s_m"]
    n = len(s)
    ds = float(s[1] - s[0])
    mask = in_range_closed(s, p0, p1)
    opened = (cols["left_open"] + cols["right_open"]).astype(bool)
    for a, b in runs(opened):
        idx = np.arange(a, b) % n
        if mask[idx].any():
            mask[idx] = True
    if mask.all():
        return p0, p1
    a, b = max(runs(mask), key=lambda r: r[1] - r[0])
    return float(s[a % n]), float(s[(b - 1) % n] if b - a < n else s[-1] + ds)


def centre_curvature(cols: dict[str, np.ndarray], half_m: float = 5.0) -> np.ndarray:
    """The centre line's curvature (1/m, left turn +) from its heading over
    ± ``half_m``."""
    s = cols["s_m"]
    ds = float(s[1] - s[0])
    h = max(1, int(round(half_m / ds)))
    te, tn = tangents_closed(cols["x_m"], cols["y_m"], h)
    th = np.unwrap(np.arctan2(tn, te))
    n = len(th)
    turn = 2 * np.pi * np.round((th[-1] - th[0]) / (2 * np.pi))
    ext = np.r_[th[-h:] - turn, th, th[:h] + turn]
    return np.asarray((ext[2 * h :] - ext[:n]) / (2 * h * ds))


def in_range_closed(s: np.ndarray, s_from: float, s_to: float) -> np.ndarray:
    """Whether each ``s`` lies in the closed-lap interval from ``s_from`` to
    ``s_to`` (through the start when ``s_from > s_to``)."""
    if s_from <= s_to:
        return np.asarray((s >= s_from) & (s <= s_to))
    return np.asarray((s >= s_from) | (s <= s_to))


def b2_line(track_json: dict[str, Any]) -> tuple[np.ndarray, np.ndarray]:
    """The B2 track's line (``x_m, y_m``: metres east and north of its
    start/finish gate on the WGS84 ellipsoid) in EPSG:6676. WGS84 is taken
    as JGD2011: the frames differ by the crustal motion since JGD2011's
    epoch at Fuji (probably 1997.0, see the module's docstring; decimetres),
    which is in the margin as an error. The review of 2026-12-11 fitted the
    line to the edges and found no shift beyond that (E +0.08 ± 0.17 m,
    N −0.03 ± 0.19 m)."""
    from .geometry import local_lat_lon

    gate = track_json["sf_gate"]
    lat, lon = local_lat_lon(
        np.asarray(track_json["x_m"], float),
        np.asarray(track_json["y_m"], float),
        float(gate["lat"]),
        float(gate["lon"]),
    )
    return latlon_to_jpc(lat, lon)


def line_margins(
    cols: dict[str, np.ndarray], length: float, pe: np.ndarray, pn: np.ndarray
) -> dict[str, np.ndarray]:
    """Each point of a line against the table: its station ``s``, its
    offset ``d`` (left +), the distance inside the left and the right edge
    there and the smaller of the two (negative: outside)."""
    s, d = project_closed(cols["x_m"], cols["y_m"], pe, pn)
    ss = cols["s_m"]
    ext = np.r_[ss - length, ss, ss + length]
    left = np.interp(s, ext, np.r_[cols["left_m"], cols["left_m"], cols["left_m"]])
    right = np.interp(s, ext, np.r_[cols["right_m"], cols["right_m"], cols["right_m"]])
    in_left, in_right = left - d, right + d
    return {
        "s": s,
        "d": d,
        "in_left": in_left,
        "in_right": in_right,
        "margin": np.minimum(in_left, in_right),
    }


def _stretches(mask: np.ndarray, s: np.ndarray, ds: float) -> list[tuple[float, float]]:
    return [(float(s[a % len(s)]), float(s[a % len(s)] + (b - a) * ds)) for a, b in runs(mask)]


def _figure_result(met: bool, restated: bool) -> bool | None:
    """An item against the operator's figure as #251 words it: reported
    (None) where its restated check runs beside it and gates, else gated."""
    return None if restated else met


def _figure_threshold(figure: str, restated: bool) -> str:
    """The threshold of an item against the operator's figure; where it is
    reported, it says so and that the restated check gates."""
    if not restated:
        return figure
    return f"the operator's figure, {figure}: reported; the restated check below gates"


def _figure_measured(met: bool, restated: bool) -> str:
    """Appended to a reported item's measured: whether the figure is met,
    which its result ("reported") no longer shows."""
    if not restated:
        return ""
    return "; meets the operator's figure" if met else "; **misses the operator's figure**"


def length_item(survey: Survey, official_m: float, tol: float) -> Any:
    """The gate's item on the centre line's length against the operator's
    official length, within the fraction ``tol``."""
    from .gates import GateItem

    err = survey.length_m / official_m - 1.0
    return GateItem(
        "centre-line length",
        abs(err) <= tol,
        f"{survey.length_m:.1f} m ({err * 100:+.2f} %)",
        f"{official_m:.0f} m ± {tol * 100:.1f} %",
    )


def edges_item(survey: Survey) -> tuple[Any, list[dict[str, Any]]]:
    """The gate's item on the edges' continuity, the bridges and the
    one-sided openings, and the steps of an edge over :data:`STEP_REPORT_M`
    per metre (each with whether it lies in a flagged stretch)."""
    import pandas as pd

    from .gates import GateItem, md_table

    c = survey.columns
    s = c["s_m"]
    ds = float(s[1] - s[0])
    n = len(s)
    bridges = survey.walk.bridges
    mouths = survey.meta.get("mouths", [])
    n_mouth = sum(1 for r in mouths if str(r["reason"]).startswith("lane mouth"))
    total = {
        side: sum(b.length_m for b in bridges if b.side == side)
        + sum(r["length_m"] for r in mouths if r["side"] == side)
        for side in ("left", "right")
    }
    flagged = {
        side: (c[f"{side}_bridged"] + c[f"{side}_open"]).astype(bool) for side in ("left", "right")
    }
    big_steps: list[dict[str, Any]] = []
    for side in ("left", "right"):
        step = np.abs(np.diff(np.r_[c[f"{side}_m"], c[f"{side}_m"][:1]]))
        for a, b in runs(step > STEP_REPORT_M):
            idx = np.arange(a, b + 1) % n
            big_steps.append(
                {
                    "side": side,
                    "s_from_m": float(s[a % n]),
                    "s_to_m": float(s[a % n] + (b - a) * ds),
                    "largest step (m per m)": float(np.max(step[np.arange(a, b) % n])),
                    "flagged": bool(flagged[side][idx].all()),
                }
            )
    missing = sum(int(np.count_nonzero(~np.isfinite(c[f"{side}_m"]))) for side in ("left", "right"))
    unexplained = [r for r in big_steps if not r["flagged"]]
    btab = pd.DataFrame(survey.meta.get("bridges", []))
    otab = pd.DataFrame(survey.meta.get("openings", []))
    item = GateItem(
        "edges continuous, bridges listed",
        missing == 0 and not unexplained,
        f"{'every station has both edges' if missing == 0 else f'{missing} edges missing'}; "
        f"bridged {len(bridges) + len(mouths)} times ({n_mouth} across a lane's mouth, "
        f"{len(mouths) - n_mouth} gaps in the edge beyond a blend line), left "
        f"{total['left']:.0f} m and right "
        f"{total['right']:.0f} m of the lap; none by hand; {len(otab)} one-sided openings; "
        f"{len(big_steps)} steps over {STEP_REPORT_M} m per m, "
        f"{len(unexplained)} of them outside a flagged stretch",
        "an edge at every station; every bridge listed; no step over "
        f"{STEP_REPORT_M} m per m outside a bridge or an opening",
        "Bridges (centre-line s; the table's `*_bridged` columns mark them; the length is "
        "on the seed line walked). An edge is bridged where no edge was found, or where it "
        f"left the running median over ± {CONT_WINDOW_M:.0f} m by more than "
        f"{CONT_JUMP_M} m: a departure of a few decimetres is the edge moving faster than "
        "the median follows (a kerb's start), one of metres a lane or a run-off the "
        "path stepped into:\n\n"
        + md_table(btab, floats="{:.1f}")
        + "\n\nOne-sided openings (`*_open`): the edge the walk takes leaves the road's run "
        "and comes back (a pit lane's blend line cutting into the track). The blend line is "
        "a marking, not the edge (`*_blend_m`): the edge there is the physical edge of the "
        "asphalt beyond it (the first unbroken line or step outside it: the lane's edge "
        "line, grass, a wall's base), so the merge area counts as track. The centre line is "
        "taken to the edge outside the opening carried across (the other edge plus a width "
        "interpolated between the opening's ends), so it does not follow the blend line or "
        "the widening:\n\n"
        + md_table(otab, floats="{:.1f}")
        + "\n\nWhere a separator (a painted island, a wall, grass) ends at an opening's end "
        "and the lane joins the track with nothing between (a lane's mouth), the edge is "
        f"closed across the mouth by a straight taper ({CLOSE_TAPER:.0f} m along per m "
        "across) from the separator's tip; those stations are bridged, as are the gaps in "
        "the physical edge, interpolated (centre-line s, already in the bridges above):\n\n"
        + md_table(pd.DataFrame(mouths), floats="{:.1f}")
        + "\n\nSteps of the smoothed edge of more than "
        f"{STEP_REPORT_M} m from one metre to the next (centre-line s):\n\n"
        + md_table(pd.DataFrame(big_steps), floats="{:.2f}"),
    )
    return item, big_steps


def check_survey(
    survey: Survey,
    *,
    b2_track: dict[str, Any] | None = None,
) -> Any:
    """Gate #251 on the derived table: the centre line's length, the edges'
    continuity and bridges, the width outside the pit straight, altitude
    and grades against the operator's figures, and the B2 line between
    the edges. Returns a :class:`.gates.GateReport`.

    The width and the altitude against the operator's figures as the issue
    words them are reported (``passed`` None, the threshold and the measured
    saying whether the figure is met) where their *restated* check runs
    beside them and gates instead: the width to the paint's outer side
    where the painted line's width was read, the low point and relief where
    ``b2_track`` has altitudes. Where it cannot run, they gate."""
    import pandas as pd

    from .gates import GateItem, GateReport, md_table

    c = survey.columns
    s = c["s_m"]
    ds = float(s[1] - s[0])
    n = len(s)
    report = GateReport(
        gate="SV",
        title="Fuji GP surveyed from the VIRTUAL SHIZUOKA 2019 LiDAR (#251)",
    )

    # 1. length
    report.items.append(length_item(survey, OFFICIAL_LENGTH_M, LENGTH_TOL))

    # 2. edges: continuity, bridges and openings
    item, big_steps = edges_item(survey)
    report.items.append(item)

    # 3. the centre line on the pit straight
    p0, p1 = pit_straight(c)
    straight = in_range_closed(s, p0, p1)
    kappa = centre_curvature(c)
    kmax = float(np.max(np.abs(kappa[straight])))
    k_at = float(s[straight][np.argmax(np.abs(kappa[straight]))])
    steps_here = [r for r in big_steps if straight[int(round(r["s_from_m"] / ds)) % n]]
    report.items.append(
        GateItem(
            "centre line on the pit straight (added on review)",
            kmax <= STRAIGHT_KAPPA_MAX and not any(not r["flagged"] for r in steps_here),
            f"largest curvature {kmax:.4f} /m at s {k_at:.0f} m; "
            f"{len(steps_here)} edge steps over {STEP_REPORT_M} m per m there "
            f"({sum(1 for r in steps_here if not r['flagged'])} unflagged)",
            f"|curvature| ≤ {STRAIGHT_KAPPA_MAX} /m (± 5 m) from s {p0:.0f} to {p1:.0f} m; no "
            "unflagged step",
            "The road is straight there; a centre line taken through a one-sided step bends "
            "where the road does not (the first table had 0.10 /m).",
        )
    )

    # 4. width outside the pit straight
    q0, q1 = pit_range(c)
    pit = in_range_closed(s, q0, q1)
    w = c["width_m"][~pit]
    lo, hi = OFFICIAL_WIDTH_M
    below = (c["width_m"] < lo) & ~pit
    above = (c["width_m"] > hi) & ~pit
    q = np.percentile(w, [0, 5, 50, 95, 100])
    detail = (
        f"Pit straight: s {q0:.0f} m to {q1:.0f} m through the line ({p0:.0f}–{p1:.0f} m where "
        f"the left edge is within {PIT_TOL_M} m of a straight line, with the pit lanes' "
        f"openings that run on from it), {np.count_nonzero(pit)} stations, left out. "
        f"Width there: {np.min(c['width_m'][pit]):.1f}–{np.max(c['width_m'][pit]):.1f} m (the "
        "right edge is the edge line with the pit wall behind it; where the pit lanes' blend "
        "lines cut into the track the width includes the merge area beyond them; between the "
        f"lines: {np.min(c['width_lines_m'][pit]):.1f}–{np.max(c['width_lines_m'][pit]):.1f} m).\n\n"
        "Elsewhere: min / P5 / median / P95 / max = "
        + " / ".join(f"{v:.2f}" for v in q)
        + f" m; under {lo:.0f} m at {np.count_nonzero(below)} of {np.count_nonzero(~pit)} "
        f"stations, over {hi:.0f} m at {np.count_nonzero(above)}.\n\n"
        "Stretches over 25 m:\n\n"
        + md_table(
            pd.DataFrame(_stretches(above, s, ds), columns=["s_from_m", "s_to_m"]), floats="{:.0f}"
        )
    )
    # the painted line's width, for 4a; without it the operator's figure gates
    lines = np.r_[c["left_line_m"], c["right_line_m"]]
    lines = lines[np.isfinite(lines)]
    line_w = float(np.median(lines)) if lines.size else float("nan")
    survey.meta["line_width_m"] = line_w
    width_met = bool(not below.any() and not above.any())
    report.items.append(
        GateItem(
            "width outside the pit straight",
            _figure_result(width_met, bool(lines.size)),
            f"{q[0]:.2f}–{q[-1]:.2f} m (median {q[2]:.2f}); under {lo:.0f} m at "
            f"{np.count_nonzero(below) / max(1, int(np.count_nonzero(~pit))) * 100:.0f} % of "
            "stations" + _figure_measured(width_met, bool(lines.size)),
            _figure_threshold(f"{lo:.0f}–{hi:.0f} m everywhere", bool(lines.size)),
            detail,
        )
    )

    # 4a. restated: to the paint's outer side
    paint = survey.meta.get("paint") or {}
    if lines.size:
        wp = w + 2.0 * line_w
        qp = np.percentile(wp, [0, 5, 50, 95, 100])
        report.items.append(
            GateItem(
                "width to the paint's outer side (restated)",
                bool(np.all(wp >= lo - PAINT_TOL_M) and np.all(wp <= hi + PAINT_TOL_M)),
                f"{qp[0]:.2f}–{qp[-1]:.2f} m (median {qp[2]:.2f}); under {lo - PAINT_TOL_M:.1f} m "
                f"at {np.count_nonzero(wp < lo - PAINT_TOL_M) / max(1, wp.size) * 100:.0f} % of "
                "stations",
                f"{lo:.0f}–{hi:.0f} m, ± {PAINT_TOL_M} m for the line's width",
                "The issue's 15–25 m read as measured over the painted lines (the operator's "
                "width is not defined; the table's edges are the lines' inner side). Each width "
                f"outside the pit straight plus twice the line's width, {line_w:.2f} m: the "
                f"median of {lines.size} stations where the line's outer side shows on the "
                f"points (P25–P75 {np.percentile(lines, 25):.2f}–{np.percentile(lines, 75):.2f} "
                "m; the width at half the step, so a line's dim edge counts outside it). The "
                "orthophoto reads "
                + (
                    f"{paint['width_m']:.2f} m (white pixels of 0.2 m, {paint['count']:.0f} "
                    "sections)"
                    if paint.get("count")
                    else "nothing (not loaded)"
                )
                + "; at that width the median would be "
                + (
                    f"{np.median(w) + 2 * float(paint['width_m']):.2f} m."
                    if paint.get("count")
                    else "unknown."
                ),
            )
        )

    # 5. altitude and grades
    z = c["z_m"]
    zmin, zmax = float(np.nanmin(z)), float(np.nanmax(z))
    # the B2 track's altitudes, for the restated item; without them the operator's figure gates
    b2_alt = b2_track.get("alt_m") if b2_track is not None else None
    alt_met = bool(
        abs(zmin - OFFICIAL_ALT_M[0]) <= ALT_TOL_M and abs(zmax - OFFICIAL_ALT_M[1]) <= ALT_TOL_M
    )
    report.items.append(
        GateItem(
            "altitude range",
            _figure_result(alt_met, bool(b2_alt)),
            f"{zmin:.1f}–{zmax:.1f} m (relief {zmax - zmin:.1f} m) at s {s[np.nanargmin(z)]:.0f} "
            f"and {s[np.nanargmax(z)]:.0f} m" + _figure_measured(alt_met, bool(b2_alt)),
            _figure_threshold(
                f"{OFFICIAL_ALT_M[0]:.0f}–{OFFICIAL_ALT_M[1]:.0f} m, each ± {ALT_TOL_M} m",
                bool(b2_alt),
            ),
        )
    )
    if b2_alt:
        alt = np.asarray(b2_alt, float)
        relief_b2 = float(np.nanmax(alt) - np.nanmin(alt))
        relief = zmax - zmin
        report.items.append(
            GateItem(
                "altitude: low point and relief (restated)",
                abs(zmin - OFFICIAL_ALT_M[0]) <= ALT_TOL_M
                and abs(relief - relief_b2) <= RELIEF_TOL_M,
                f"low point {zmin:.1f} m; relief {relief:.1f} m against the logs' "
                f"{relief_b2:.1f} m",
                f"low point {OFFICIAL_ALT_M[0]:.0f} ± {ALT_TOL_M} m; relief within "
                f"{RELIEF_TOL_M} m of the B2 track's",
                "The operator's 585 m is not reached on the track (the ground beside it rises "
                "higher); the relief is held to the B2 track's own, the median over its laps "
                "of the loggers' GPS altitude along the driven line (an ellipsoidal height, so "
                "only its relief compares).",
            )
        )
    g = grade_closed(z, ds, GRADE_HALF_M)
    gmin, gmax = float(np.nanmin(g)), float(np.nanmax(g))
    rows = []
    for half in (5.0, 10.0, 25.0, 50.0):
        gg = grade_closed(z, ds, half)
        rows.append(
            {
                "baseline_m": 2 * half,
                "steepest down": float(np.nanmin(gg)) * 100,
                "at s_m": float(s[np.nanargmin(gg)]),
                "steepest up": float(np.nanmax(gg)) * 100,
                "at s_m ": float(s[np.nanargmax(gg)]),
            }
        )
    report.items.append(
        GateItem(
            "steepest grades",
            abs(gmin - OFFICIAL_GRADE[0]) <= GRADE_TOL
            and abs(gmax - OFFICIAL_GRADE[1]) <= GRADE_TOL,
            f"{gmin * 100:+.2f} % / {gmax * 100:+.2f} % (over 10 m)",
            f"{OFFICIAL_GRADE[0] * 100:+.2f} % / {OFFICIAL_GRADE[1] * 100:+.2f} %, each ± "
            f"{GRADE_TOL * 100:.1f} points",
            "Grade over other baselines (per cent):\n\n"
            + md_table(pd.DataFrame(rows), floats="{:.2f}"),
        )
    )

    # 6. the B2 line
    if b2_track is None:
        report.items.append(
            GateItem("B2 line between the edges", None, "no B2 track given", "every bin inside")
        )
    else:
        be, bn = b2_line(b2_track)
        m = line_margins(c, survey.length_m, be, bn)
        worst = int(np.argmin(m["margin"]))
        out = m["margin"] < 0
        k_b2 = np.arange(len(be))
        detail_rows = pd.DataFrame(
            {
                "b2_bin": k_b2[out],
                "b2_s_m": k_b2[out] * float(b2_track["ds_m"]),
                "survey_s_m": m["s"][out],
                "offset_m (left +)": m["d"][out],
                "inside left by": m["in_left"][out],
                "inside right by": m["in_right"][out],
            }
        )
        pit_b2 = in_range_closed(m["s"], p0, p1)
        report.items.append(
            GateItem(
                "B2 line between the edges",
                bool(not out.any()),
                f"{np.count_nonzero(~out)} of {len(out)} bins inside; smallest margin "
                f"{m['margin'][worst]:+.2f} m (bin {worst}, survey s {m['s'][worst]:.0f} m, "
                f"{'left' if m['in_left'][worst] < m['in_right'][worst] else 'right'} edge); "
                f"outside the pit straight {np.min(m['margin'][~pit_b2]):+.2f} m",
                "every bin inside",
                "The B2 line (data/lapsim/tracks/fuji_gp.json, built from the logs' GPS) is placed "
                "by its own start/finish gate with WGS84 taken as JGD2011; the logged GPS and the "
                "frames' difference (crustal motion since 2011) together are good to perhaps "
                "0.5–1 m, so a margin under about 1 m is not resolved. Margin = distance inside "
                "the nearer edge; offset median "
                f"{np.median(m['d']):+.2f} m, P5–P95 {np.percentile(m['d'], 5):+.2f} to "
                f"{np.percentile(m['d'], 95):+.2f} m.\n\nBins outside:\n\n"
                + md_table(detail_rows, floats="{:.2f}"),
            )
        )
        survey.meta["b2_margin"] = m
        # restated: within the edge and the paint or kerb beyond it
        L = survey.length_m
        ext = np.r_[s - L, s, s + L]
        lw = survey.meta.get("line_width_m", float("nan"))
        lw = 0.0 if not np.isfinite(lw) else lw
        beyond = {}
        for side, sign in (("left", 1.0), ("right", -1.0)):
            kerb = np.interp(m["s"], ext, np.tile(np.nan_to_num(c[f"{side}_kerb_m"], nan=-1.0), 3))
            edge = np.interp(m["s"], ext, np.tile(c[f"{side}_m"], 3))
            outer = np.maximum(edge + lw, kerb)
            beyond[side] = (
                sign * m["d"] - edge,
                sign * m["d"] - (edge + lw),
                outer - sign * m["d"],
                kerb > edge,
            )
        margin2 = np.minimum(beyond["left"][2], beyond["right"][2])
        over_paint = (beyond["left"][1] > 0) | (beyond["right"][1] > 0)
        rows2 = []
        for i in np.flatnonzero(over_paint):
            side = "left" if beyond["left"][1][i] > 0 else "right"
            rows2.append(
                {
                    "b2_bin": int(i),
                    "survey_s_m": float(m["s"][i]),
                    "side": side,
                    "beyond the edge (m)": float(beyond[side][0][i]),
                    "beyond the paint (m)": float(beyond[side][1][i]),
                    "kerb there": bool(beyond[side][3][i]),
                    "inside the kerb or paint by (m)": float(beyond[side][2][i]),
                }
            )
        worst2 = int(np.argmin(margin2))
        report.items.append(
            GateItem(
                "B2 line within the edges, paint and kerbs (restated)",
                bool(np.all(margin2 >= 0)),
                f"{len(rows2)} bins beyond the paint, "
                f"{sum(1 for r in rows2 if r['kerb there'])} of them on a kerb; smallest margin "
                f"to the kerb's or paint's outer side {margin2[worst2]:+.2f} m (survey s "
                f"{m['s'][worst2]:.0f} m)",
                "every bin inside the edge, plus the painted line, or the kerb where there is one",
                "A car may run over the line and the kerb; the bins beyond the paint are listed "
                f"(line {lw:.2f} m; kerbs from the orthophoto's red, `*_kerb_m`):\n\n"
                + md_table(pd.DataFrame(rows2), floats="{:.2f}"),
            )
        )
        # the bank the B2 track carries (GSI 5 m model) against the surveyed cross-slope
        bank = np.asarray(b2_track.get("bank_rad") or [], float)
        if bank.size == len(be):
            ext = np.r_[s - survey.length_m, s, s + survey.length_m]
            xs = np.interp(m["s"], ext, np.tile(c["cross_slope"], 3))
            gsi = np.tan(bank)
            ok = np.isfinite(xs) & np.isfinite(gsi)
            diff = xs[ok] - gsi[ok]
            slope_fit, icpt = np.polyfit(xs[ok], gsi[ok], 1)
            report.items.append(
                GateItem(
                    "cross-slope against the B2 bank (GSI 5 m model)",
                    None,
                    f"rms difference {np.sqrt(np.mean(diff**2)) * 100:.2f} points; GSI = "
                    f"{slope_fit:.3f} × survey {icpt * 100:+.2f} points; "
                    f"r {np.corrcoef(xs[ok], gsi[ok])[0, 1]:.3f}",
                    "reported",
                    "At the B2 line's bins: the B2 track's `bank_rad` (GSI 5 m mesh, ± 5 m across "
                    "the driven line, ± 10 m mean along it) against the surveyed cross-slope (a "
                    "line across the whole asphalt at the nearest station, no smoothing along). "
                    "The footprints differ, so this is a comparison, not a calibration.",
                )
            )

    reference_items(survey, report)
    if "photo_shift" in survey.meta:  # Fuji's run (#572)
        shift = survey.meta["photo_shift"]
        report.items.append(photo_item(shift))
        got = shift["measured"]
        report.items.append(kerb_heading_item(c, (got.east_m, got.north_m)))

    xs_all = c["cross_slope"]
    report.notes.append(
        f"Cross-slope (left side higher +) {np.nanmin(xs_all) * 100:+.1f} % to "
        f"{np.nanmax(xs_all) * 100:+.1f} %; median rms of the ground about the fitted line "
        f"{np.nanmedian(c['cross_rms_m']) * 100:.1f} cm. Intensity threshold (Otsu) "
        f"{survey.walk.threshold:.0f}; candidates per station left / right "
        f"{survey.walk.n_candidates[0]:.2f} / {survey.walk.n_candidates[1]:.2f}."
    )
    figures = {}
    if "left_kerb_mid_m" in c and np.isfinite(c["left_kerb_mid_m"]).any():
        figures["kerbs' heights"] = kerb_reference_misses(c)
    apply_known_misses(report, figures, KNOWN_MISSES, "survey.py")
    return report


#: The reference line's checks (the readiness review of the table for a lap
#: simulation, 2026-12-12): its curvature on the pit straight (s from
#: ``STRAIGHT_S`` round the start to its end) at most ``STRAIGHT_KAPPA_RMS``
#: rms; Dunlop's tightest curvature (within ``DUNLOP_S``) within
#: ``DUNLOP_TOL`` of ``DUNLOP_KAPPA`` (a circle through the measured centre
#: line over ± 3–5 m at its apex gives 0.0749–0.0754); the measured centre
#: line within ``CENTRE_RMS_M`` rms and ``CENTRE_MAX_M`` of it where it was
#: measured (not where it was carried through an opening or a bridge); the
#: section's height at most ``Z_NOISE_M`` of white noise per station.
STRAIGHT_S = (3950.0, 400.0)
STRAIGHT_KAPPA_RMS = 5e-5
DUNLOP_S = (2800.0, 2900.0)
DUNLOP_KAPPA = 0.075
DUNLOP_TOL = 0.03
CENTRE_RMS_M = 0.03
CENTRE_MAX_M = 0.10
Z_NOISE_M = 0.002
#: The kerbs' heights checked against readings of the ground points (side,
#: from, to, what, median, top, beyond; NaN: not stated), each within
#: ``KERB_REFERENCE_TOL_M``. The readiness review (2026-12-12) first read
#: them at the kerbs' widths of the time, which the photo's half-metre
#: shift had moved (#572). They were re-read on 2026-12-17 (#572) over each
#: kerb's painted part only, as :func:`kerb_profile` reads a piece, per
#: 10 m piece, on the ground points with each flight strip less its own
#: asphalt level. The painted part's outer side is taken from the LiDAR
#: intensity, not from the reader: per 0.1 m across, the spread of the
#: intensity along the stretch (the median absolute deviation of its 1 m
#: medians) is high on the red and white blocks; the outer side is the
#: largest fall in it from 0.3 m beyond the edge outward. Dunlop 1.3 m,
#: before T1 1.0, 100R 1.0, the last corner 1.3, the hairpin 1.0, the 13th
#: 1.3. The review's figures are in the comments. The pit-exit island's is
#: still the review's: its hatching shows no blocks in the intensity, so its
#: painted part cannot be read that way. Where the table misses a figure for
#: a known reason, :data:`KNOWN_MISSES` says so.
KERB_REFERENCE: list[tuple[str, float, float, str, float, float, float]] = [
    ("left", 2888, 2904, "Dunlop apex", 0.005, 0.034, float("nan")),  # review 0.028, 0.076
    ("left", 640, 720, "before T1", 0.027, 0.044, float("nan")),  # review 0.040, 0.054
    # review: top 0.046, beyond -0.004
    ("right", 1160, 1280, "Coca-Cola / 100R (lip, then a gutter)", float("nan"), 0.045, -0.002),
    # review: beyond -0.05
    ("left", 3770, 3860, "last corner (flat, a drain)", float("nan"), float("nan"), -0.052),
    ("left", 1972, 1990, "hairpin entry", 0.008, float("nan"), float("nan")),  # review 0.015
    ("right", 3320, 3400, "13th", 0.015, float("nan"), float("nan")),  # review 0.015
    ("right", 462, 500, "pit-exit island", 0.0, float("nan"), float("nan")),  # the review's
]
KERB_REFERENCE_TOL_M = 0.01


def kerb_reference_rows(c: dict[str, np.ndarray]) -> list[dict[str, Any]]:
    """Each :data:`KERB_REFERENCE` stretch read on the table: per figure
    (``mid``, ``top``, ``beyond``) the median over the stretch, the
    reading and how far off it is (NaN where the reading states none);
    ``label`` names a figure as :data:`KNOWN_MISSES` does (``left
    2888-2904 top``)."""
    s = c["s_m"]
    rows = []
    for side, lo, hi, what, mid, top, beyond in KERB_REFERENCE:
        sel = (s >= lo) & (s <= hi)
        kinds = sorted(set(str(v) for v in c[f"{side}_kerb_kind"][sel]) - {""})
        figs = {}
        for name, want in (("mid", mid), ("top", top), ("beyond", beyond)):
            got = float(np.nanmedian(c[f"{side}_kerb_{name}_m"][sel]))
            figs[name] = {
                "label": f"{side} {lo:.0f}-{hi:.0f} {name}",
                "got": got,
                "want": want,
                "off": abs(got - want) if np.isfinite(want) else float("nan"),
            }
        rows.append({"side": side, "s": f"{lo:.0f}-{hi:.0f}", "what": what, "kinds": kinds, **figs})
    return rows


def kerb_reference_misses(c: dict[str, np.ndarray]) -> dict[str, Any]:
    """The figures :data:`KNOWN_MISSES` bounds for the kerbs' heights: the
    labels of the figures off by more than :data:`KERB_REFERENCE_TOL_M`,
    and each stated figure's distance off its reading (cm)."""
    figs = [f for r in kerb_reference_rows(c) for f in (r["mid"], r["top"], r["beyond"])]
    out: dict[str, Any] = {
        "figures off over 1 cm": [
            f["label"]
            for f in figs
            if np.isfinite(f["want"]) and not f["off"] <= KERB_REFERENCE_TOL_M
        ]
    }
    out.update({f"{f['label']} off (cm)": f["off"] * 100 for f in figs if np.isfinite(f["want"])})
    return out


#: Fuji's gate's misses the owner has accepted (#572): item name to its
#: reason and accepted figures (:class:`.gates.Bound`). Such an item is
#: reported as a known miss and the command exits 0; worse than these, or
#: another figure missing, it is a FAIL; an item here that passes says its
#: entry can go.
KNOWN_MISSES: dict[str, tuple[str, tuple[Bound, ...]]] = {
    "kerbs' heights": (
        "at Dunlop's apex the reader puts the kerb's outer side at 1.55-1.65 m, past the "
        "painted part (1.3 m) onto the raised verge, so the table's top is the verge's: the "
        "reader's outward bias (#627). Every other figure is held to 1 cm",
        (
            Bound("figures off over 1 cm", "only", ("left 2888-2904 top",)),
            Bound("left 2888-2904 top off (cm)", "at most", 3.5, 1),
        ),
    ),
}


def white_noise(v: np.ndarray) -> float:
    """The white noise of a closed series per sample: the median absolute
    second difference, scaled to a standard deviation (``1.4826 / √1.5``)."""
    v = np.asarray(v, float)
    q = v - 0.5 * (np.roll(v, 1) + np.roll(v, -1))
    return float(1.4826 * np.nanmedian(np.abs(q)) / np.sqrt(1.5))


def reference_items(survey: Survey, report: Any, *, fuji: bool | None = None) -> None:
    """The gate's items on the reference line, the heights, the kerbs and
    the limits (the table's readiness for a lap simulation). ``fuji``: whether
    to check Fuji's pit straight and Dunlop as well (None: when the table
    reaches them, as Fuji's GP course does)."""
    import pandas as pd

    from .gates import GateItem, md_table

    c = survey.columns
    if "kappa_1_per_m" not in c:
        return
    s = c["s_m"]
    n = len(s)
    k = c["kappa_1_per_m"]
    made = (c["left_open"] + c["right_open"] + c["left_bridged"] + c["right_bridged"]) > 0
    weak = survey_line.grown(made, survey_line.LINE_WEAK_REACH, closed=True)
    cm = c["centre_m"]
    measured = np.flatnonzero(~weak) if (~weak).any() else np.arange(n)
    rms_in = float(np.sqrt(np.mean(cm[measured] ** 2)))
    i_in = int(measured[np.argmax(np.abs(cm[measured]))])
    max_in = float(abs(cm[i_in]))
    rms_all, i_all = float(np.sqrt(np.mean(cm**2))), int(np.argmax(np.abs(cm)))
    centre_txt = (
        f"measured centre line {rms_in * 100:.1f} cm rms, {max_in * 100:.1f} cm at most where "
        f"measured (s {s[i_in]:.0f} m; {rms_all * 100:.1f} cm rms over the lap, "
        f"{abs(cm[i_all]) * 100:.0f} cm at most, at s {s[i_all]:.0f} m)"
    )
    centre_ok = rms_in <= CENTRE_RMS_M and max_in <= CENTRE_MAX_M
    straight = (s >= STRAIGHT_S[0]) | (s <= STRAIGHT_S[1])
    dun = (s >= DUNLOP_S[0]) & (s <= DUNLOP_S[1])
    if fuji is None:
        fuji = bool(survey.length_m > STRAIGHT_S[0] and dun.any())
    if fuji:
        k_rms = float(np.sqrt(np.mean(k[straight] ** 2)))
        k_dun = float(np.max(np.abs(k[dun])))
        passed: bool | None = bool(
            k_rms <= STRAIGHT_KAPPA_RMS
            and abs(k_dun / DUNLOP_KAPPA - 1) <= DUNLOP_TOL
            and centre_ok
        )
        measured_txt = (
            f"curvature on the pit straight {k_rms:.1e} /m rms; Dunlop {k_dun:.4f} /m "
            f"({(k_dun / DUNLOP_KAPPA - 1) * 100:+.1f} %); " + centre_txt
        )
    else:  # not Fuji's GP course (a test's ring): the centre line only
        passed = bool(centre_ok)
        measured_txt = centre_txt
    report.items.append(
        GateItem(
            "reference line",
            passed,
            measured_txt,
            (
                f"pit straight (s {STRAIGHT_S[0]:.0f} to {STRAIGHT_S[1]:.0f}) ≤ "
                f"{STRAIGHT_KAPPA_RMS:.0e} /m rms; Dunlop within {DUNLOP_TOL * 100:.0f} % of "
                f"{DUNLOP_KAPPA} /m; "
                if fuji
                else ""
            )
            + f"the measured centre line within {CENTRE_RMS_M * 100:.0f} cm rms "
            f"and {CENTRE_MAX_M * 100:.0f} cm where it was measured",
            "The reference line is fitted to the measured centre line "
            "(`lapsim/survey_line.py`); where the measured line was carried through a pit "
            "lane's opening or a bridge (and 10 m either side) it pulls with a weight of "
            f"{survey_line.LINE_WEAK}, so the reference line does not follow the construction's "
            "steps (the largest, at the end of the pit exit's opening, is a jog of 25–30 cm "
            "over 10 m in the measured line).",
        )
    )
    # the wrap: the closing step against the others
    hd = c["heading_rad"]
    turns = float(2 * np.pi * np.round((hd[-1] - hd[0]) / (2 * np.pi)))
    step = survey.length_m / n
    close = float(np.hypot(c["x_m"][0] - c["x_m"][-1], c["y_m"][0] - c["y_m"][-1]))
    steps = np.hypot(np.diff(c["x_m"]), np.diff(c["y_m"]))
    jumps = {}
    for name, v in (
        ("heading", np.r_[hd, hd[0] + turns]),
        ("kappa", np.r_[k, k[0]]),
        ("z", np.r_[c["z_m"], c["z_m"][0]]),
        ("left_m", np.r_[c["left_m"], c["left_m"][0]]),
        ("right_m", np.r_[c["right_m"], c["right_m"][0]]),
    ):
        dv = np.abs(np.diff(v))
        jumps[name] = (float(dv[-1]), float(np.percentile(dv[:-1], 99.9)))
    wrap_ok = abs(close - float(np.median(steps))) < 1e-3 and all(
        a <= b + 1e-12 for a, b in jumps.values()
    )
    report.items.append(
        GateItem(
            "the lap closes",
            wrap_ok,
            f"closing step {close:.6f} m (others {steps.min():.6f}–{steps.max():.6f}); "
            + "; ".join(
                f"{k_}: {a:.2e} (others' 99.9th percentile {b:.2e})" for k_, (a, b) in jumps.items()
            ),
            "the step from the last station to the first like any other, and no value jumps "
            "there more than 99.9 % of the steps elsewhere",
        )
    )
    zn = white_noise(c["z_section_m"])
    report.items.append(
        GateItem(
            "heights",
            zn <= Z_NOISE_M,
            f"the sections' height {zn * 1000:.1f} mm of white noise per station (the ground "
            f"model at the point {white_noise(np.asarray(survey.meta.get('z_point', c['z_section_m']))) * 1000:.1f} mm); "
            f"z_m within {survey.meta.get('line', {}).get('z_section_rms_m', float('nan')) * 1000:.1f} "
            "mm rms of it",
            f"≤ {Z_NOISE_M * 1000:.0f} mm per station",
        )
    )
    red = survey.meta.get("kerb_red")
    if red is not None:
        bad = {side: red[side]["missing"] + red[side]["false"] for side in red}
        rows = [
            {"side": side, "kind": kind, "s_from_m": a, "s_to_m": b}
            for side in red
            for kind in ("missing", "false")
            for a, b in red[side][kind]
        ]
        report.items.append(
            GateItem(
                "kerbs against the orthophoto's red",
                not any(bad.values()),
                f"{sum(len(v) for v in bad.values())} runs of {RED_CHECK_MIN_M:.0f} m or more "
                "disagree",
                f"no run of {RED_CHECK_MIN_M:.0f} m or more of red with no kerb or island, or of "
                "kerb with no red",
                "Red (as the kerbs are read) at least 0.2 m wide starting within "
                f"{RED_CHECK_REACH_M} m of the paint's outer side, in 2 of 5 stations"
                + (":\n\n" + md_table(pd.DataFrame(rows), floats="{:.1f}") if rows else "."),
            )
        )
    types = {side: c.get(f"{side}_limit_type") for side in ("left", "right")}
    if all(t is not None for t in types.values()):
        full = all(
            np.all(np.isfinite(c[f"{side}_limit_m"])) and np.all(types[side] != "")
            for side in ("left", "right")
        )
        counts = "; ".join(
            f"{side}: "
            + ", ".join(f"{t} {int(np.sum(types[side] == t))}" for t in LIMIT_TYPES)
            + f" (assumed {np.mean(c[f'{side}_limit_assumed']) * 100:.0f} %)"
            for side in ("left", "right")
        )
        report.items.append(
            GateItem(
                "track limits",
                full,
                counts,
                "a limit and its kind at every station on both sides",
                f"Definition: {LIMIT_DEFINITION}.",
            )
        )
    if "left_kerb_mid_m" in c and np.isfinite(c["left_kerb_mid_m"]).any():
        rows = []
        ok = True
        for r in kerb_reference_rows(c):
            for name in ("mid", "top", "beyond"):
                if np.isfinite(r[name]["want"]) and not r[name]["off"] <= KERB_REFERENCE_TOL_M:
                    ok = False
            rows.append(
                {
                    "side": r["side"],
                    "s": r["s"],
                    "what": r["what"],
                    "kind": ", ".join(r["kinds"]),
                    "mid (cm)": r["mid"]["got"] * 100,
                    "reading": r["mid"]["want"] * 100,
                    "top (cm)": r["top"]["got"] * 100,
                    "reading ": r["top"]["want"] * 100,
                    "beyond (cm)": r["beyond"]["got"] * 100,
                    "reading  ": r["beyond"]["want"] * 100,
                }
            )
        kinds_all = {
            side: {
                t: int(np.sum(c[f"{side}_kerb_kind"] == t)) for t in ("raised", "flat", "island")
            }
            for side in ("left", "right")
        }
        report.items.append(
            GateItem(
                "kerbs' heights",
                ok,
                "; ".join(
                    f"{side}: " + ", ".join(f"{t} {v}" for t, v in kk.items())
                    for side, kk in kinds_all.items()
                ),
                "the readings of the points over the kerbs' painted part (#572) within "
                f"± {KERB_REFERENCE_TOL_M * 100:.0f} cm",
                "Median over each stretch of the 10 m pieces (above the asphalt inside the "
                "edge; 'beyond' is the lowest point from the kerb's top to 0.8 m beyond it), "
                "against the reading of the points over the kerb's painted part "
                "(KERB_REFERENCE):\n\n" + md_table(pd.DataFrame(rows), floats="{:+.1f}"),
            )
        )


#: The header's line on the photo's move (:func:`run_survey`), and how
#: :func:`photo_move` reads it back (``scripts/survey_flythrough.py``).
PHOTO_MOVE_LINE = (
    "Kerbs and painted islands (*_kerb_m, *_island_m; the kerbs' kind and heights are read on "
    "the points across the width these give): the red of the 0.2 m orthophoto, moved "
    "E {east:+.2f} m, N {north:+.2f} m onto the LiDAR. As published the photo lies "
    "E {got_e:+.2f} m, N {got_n:+.2f} m off the LiDAR (its brightness correlated with the "
    "ground points' intensity in {windows} windows of {window:.0f} m along the lap); measured "
    "again after the move, E {left_e:+.2f} m, N {left_n:+.2f} m is left."
)
_PHOTO_MOVE_RE = r"orthophoto, moved E ([+-]\d+\.\d+) m, N ([+-]\d+\.\d+) m onto the LiDAR"


def photo_move(header: list[str]) -> tuple[float, float] | None:
    """The move applied to the photo, as a table's header states it
    (:data:`PHOTO_MOVE_LINE`); None where it states none."""
    import re

    for line in header:
        got = re.search(_PHOTO_MOVE_RE, line)
        if got:
            return float(got.group(1)), float(got.group(2))
    return None


def photo_item(meta: dict[str, Any]) -> Any:
    """The gate's item on the photo's position (#572): the shift measured,
    the move applied and what is left, measured again on the moved photo."""
    import pandas as pd

    from .gates import GateItem, md_table

    got: PhotoShift = meta["measured"]
    left: PhotoShift = meta["left"]
    move = meta["applied"]
    rest = float(np.hypot(left.east_m, left.north_m))
    win = pd.DataFrame(got.windows)
    ok = win["east_m"].notna()
    pe, pn = (np.percentile(win.loc[ok, k], [10, 90]) for k in ("east_m", "north_m"))
    rows = [
        {
            "s (m)": f"{p['s_from_m']:.0f}-{q['s_to_m']:.0f}",
            "as published: east (m)": p["east_m"],
            "north (m)": p["north_m"],
            "left after the move: east (m)": q["east_m"],
            "north (m) ": q["north_m"],
        }
        for p, q in zip(got.parts, left.parts)
    ]
    rows.append(
        {
            "s (m)": "the lap",
            "as published: east (m)": got.east_m,
            "north (m)": got.north_m,
            "left after the move: east (m)": left.east_m,
            "north (m) ": left.north_m,
        }
    )
    return GateItem(
        "the orthophoto on the LiDAR (#572)",
        bool(np.isfinite(rest) and rest < SHIFT_TOL_M),
        f"as published E {got.east_m:+.2f}, N {got.north_m:+.2f} m (windows P10-P90: E "
        f"{pe[0]:+.2f} to {pe[1]:+.2f}, N {pn[0]:+.2f} to {pn[1]:+.2f}, {int(ok.sum())} of "
        f"{len(win)} with a peak); moved E {move[0]:+.2f}, N {move[1]:+.2f} m; left E "
        f"{left.east_m:+.3f}, N {left.north_m:+.3f} m ({rest:.3f} m)",
        f"what is left, measured again on the moved photo, under {SHIFT_TOL_M} m",
        "The kerbs, the islands, the red check and the figures read the 0.2 m orthophoto; the "
        "edges, heights and paint come from the LiDAR. Their shift: the photo's luminance, "
        f"averaged over each 0.5 m intensity cell within {SHIFT_HALF_M:.0f} m of the walk's "
        "middle line and moved by a trial shift, correlated with the ground points' intensity "
        f"in windows of {SHIFT_WINDOW_M:.0f} m (a grid {SHIFT_COARSE_M} m apart, then "
        f"{SHIFT_FINE_M} m apart about the best, the peak placed by a quadratic fitted to the "
        "5 × 5 about it). Positive: the "
        "photo puts things east or north of where the LiDAR does. The photo is moved by the "
        f"lap's shift's opposite rounded to {SHIFT_ROUND_M} m, by its corner only (no pixel "
        "is resampled; reading stays the nearest pixel, so a point is read to ± 0.1 m as "
        "before), and that one moved photo is read everywhere. Correlation at the lap's "
        f"peak {got.corr:.2f} (after the move {left.corr:.2f}).\n\n"
        + md_table(pd.DataFrame(rows), floats="{:+.3f}"),
    )


def kerb_heading(c: dict[str, np.ndarray]) -> dict[str, float]:
    """Kerb widths (the kerb's outer side less the edge, both sides) against
    the east and north parts of that side's outward normal: least squares,
    ``width = a + b_e·n_e + b_n·n_n``, with standard errors robust to the
    stations of one kerb being alike (clustered by kerb). A photo lying
    ``(e, n)`` off the LiDAR gives ``b ≈ (e, n)``."""
    hd = c["heading_rad"]
    xs, ys, groups = [], [], []
    g0 = 0
    for side, sign in (("left", 1.0), ("right", -1.0)):
        kerb = c[f"{side}_kerb_m"]
        width = kerb - c[f"{side}_m"]
        ne, nn = -sign * np.sin(hd), sign * np.cos(hd)
        for a, b in runs(np.isfinite(kerb)):
            k = np.arange(a, b) % len(kerb)
            xs.append(np.c_[np.ones(len(k)), ne[k], nn[k]])
            ys.append(width[k])
            groups.append(np.full(len(k), g0))
            g0 += 1
    if g0 < 4:
        nan = float("nan")
        return {"b_e": nan, "se_e": nan, "b_n": nan, "se_n": nan, "stations": 0.0, "kerbs": g0}
    x, y, g = np.concatenate(xs), np.concatenate(ys), np.concatenate(groups)
    xtx_inv = np.linalg.inv(x.T @ x)
    beta = xtx_inv @ x.T @ y
    r = y - x @ beta
    meat = np.zeros((3, 3))
    for q in range(g0):
        sel = g == q
        u = x[sel].T @ r[sel]
        meat += np.outer(u, u)
    cov = xtx_inv @ meat @ xtx_inv * g0 / (g0 - 1)
    se = np.sqrt(np.diag(cov))
    return {
        "b_e": float(beta[1]),
        "se_e": float(se[1]),
        "b_n": float(beta[2]),
        "se_n": float(se[2]),
        "stations": float(len(y)),
        "kerbs": float(g0),
    }


def kerb_heading_item(c: dict[str, np.ndarray], expected: tuple[float, float] | None) -> Any:
    """The gate's reported item: :func:`kerb_heading` on the table, and what
    a photo left at ``expected`` (the shift as published) would have
    given."""
    from .gates import GateItem

    k = kerb_heading(c)
    exp = (
        f"; a photo left where it was published would give about E {expected[0]:+.2f}, N "
        f"{expected[1]:+.2f}"
        if expected is not None
        else ""
    )
    return GateItem(
        "kerbs' width against the heading (#572)",
        None,
        f"width = a + b·outward normal: b east {k['b_e']:+.3f} ± {k['se_e']:.3f} m, north "
        f"{k['b_n']:+.3f} ± {k['se_n']:.3f} m ({k['stations']:.0f} stations, {k['kerbs']:.0f} "
        "kerbs)" + exp,
        "reported",
        "Each side's kerb width (outer side less edge) against the east and north parts of "
        "that side's outward normal, least squares with the standard error clustered by kerb. "
        "Kerbs differ from corner to corner, so the slope is only as good as the kerbs are "
        "alike: it shows a shift common to all of them, not each kerb's own.",
    )


# ------------------------------------------------------------------ the whole run


#: The table's precision as Fuji's header states it (:func:`table_conventions`).
PRECISION_LINE = (
    "Precision: the reference line's position is written to the micrometre and its heading "
    "and curvature to 1e-9 so that they can be differentiated; that is the line's own "
    "precision, not the survey's. The edges are good to a few centimetres (the half-rise of "
    "the intensity on the ground points, 0.5 m cells), heights to about 2 mm per station on "
    "a section's plane (z_section_m) and the kerbs' heights to about 1 cm."
)


def table_conventions(
    survey: Survey,
    *,
    precision: str = PRECISION_LINE,
    direction: str = "clockwise (seen from above)",
) -> list[str]:
    """The header lines that say how to read the table (format, direction,
    signs, the closed loop, precision, flags, the track limit); ``precision``
    is the line on what the survey resolves."""
    n = len(survey.columns["s_m"])
    return [
        f"format: {TABLE_FORMAT}. Direction of travel: {direction}; s grows in "
        "the direction of travel. Closed loop: the last station is followed by the first (not "
        f"repeated); {n} stations {survey.length_m / n:.9f} m apart, lap {survey.length_m:.6f} m "
        "on the reference line.",
        "Signs: kappa_1_per_m is positive in a RIGHT turn and heading_rad is mathematical "
        "(counter-clockwise from east); bank_rad and cross_slope are positive where the LEFT "
        "side is higher; grade is positive uphill and kappa_v_1_per_m positive in a sag; "
        "centre_m and the blend lines are offsets positive to the left; left_m, right_m, the "
        "limits, kerbs and islands are distances outward from the reference line.",
        "Reference line: a smooth line fitted to the measured centre line (its curvature "
        "piecewise quadratic with a continuous slope; lapsim/survey_line.py). Between two "
        "stations it is a clothoid (curvature linear in s) whose mean direction is the chord's, "
        "which the stations' heading and curvature are written to agree with; read it with "
        "lapsim/survey_path.py (SurveyTrack: any line at an offset d(s), its curvature, height, "
        "grade, vertical curvature and bank, and the inverse). The road across a station is a "
        "plane: height z_m + d * tan(bank_rad).",
        precision,
        "Flags: *_bridged 1 where the edge was interpolated; *_open 1 in a pit lane's "
        "one-sided opening; *_limit_assumed 1 where the limit rests on the paint's default "
        "width or a mouth's taper; *_uncertain_m where the edge is known to move with the "
        "walk's seed, by how much either way.",
        f"Track limit: {LIMIT_DEFINITION}.",
    ]


def default_table_path() -> Path:
    """Where the derived table is committed (``data/lapsim/survey``)."""
    from ...tire_etl.paths import repo_root

    return repo_root() / "data" / "lapsim" / "survey" / "fuji_gp.csv"


def run_survey(
    workspace: Path,
    *,
    tracks_dir: Path | None = None,
    table_path: Path | None = None,
    fetch: bool = True,
    figures: bool = True,
) -> Any:
    """The whole of #251 for the GP course: seed, tiles, mosaics, the walk,
    the table (written to ``table_path``), the figures (in
    ``<workspace>/vshizuoka/figures``) and the gate's report."""
    from ...tire_etl.layouts import VENUES

    root = Path(workspace) / "vshizuoka"
    seed = fetch_osm_seed(root / f"osm_way_{OSM_WAY}.json") if fetch else None
    if seed is None:
        seed = json.loads((root / f"osm_way_{OSM_WAY}.json").read_text())
    lat, lon, version = osm_line(seed)
    east, north = latlon_to_jpc(lat, lon)
    codes = tiles_near(east, north)
    logger.info("seed: OSM way %s v%s, %d nodes; sheets: %s", OSM_WAY, version, len(lat), codes)
    dem, intensity = build_mosaics(root, codes, fetch=fetch)
    coarse = walk_reseeded(intensity, east, north)
    gains = {
        int(k): float(v)
        for k, v in json.loads((root / "mosaic.json").read_text()).get("gains", {}).items()
    }
    las_files = [f for code in codes for f in sorted((root / "Ground" / code).glob("*.las"))]
    walk = refine_walk(coarse, las_files, dem, gains)
    gate = VENUES["fuji"].gates["sf"]
    ge, gn = latlon_to_jpc(np.array([gate.lat]), np.array([gate.lon]))
    # the photo moved onto the LiDAR (#572), and that one moved photo read
    # everywhere: the kerbs, the islands, the red check, the paint, the figures
    raw = ortho_mosaic(root, codes, fetch=fetch)
    le, ln, re, rn = walk.edge_points()
    mid_e, mid_n = 0.5 * (le + re), 0.5 * (ln + rn)
    measured = photo_shift(raw, intensity, mid_e, mid_n)
    move = applied_shift(measured)
    ortho = raw.moved(*move)
    left = photo_shift(ortho, intensity, mid_e, mid_n)
    logger.info(
        "photo: E %+.3f N %+.3f m off the LiDAR; moved E %+.2f N %+.2f; left E %+.3f N %+.3f",
        measured.east_m,
        measured.north_m,
        *move,
        left.east_m,
        left.north_m,
    )
    survey = derive_table(dem, walk, float(ge[0]), float(gn[0]), ortho=ortho)
    survey.meta["photo_shift"] = {"measured": measured, "applied": move, "left": left}
    # the heights and the bank again on the ground points, the strips levelled
    from . import survey_strips

    survey_strips.refit_track(survey, las_files, dem)
    kerb_heights(survey, las_files, dem)
    for side, lo, hi, by in UNCERTAIN_EDGES:  # the GP course's, measured
        k = (survey.columns["s_m"] >= lo) & (survey.columns["s_m"] <= hi)
        survey.columns[f"{side}_uncertain_m"][k] = by
    survey.meta["kerb_red"] = kerb_red_check(survey, ortho)
    survey.meta["coarse_shift"] = {
        side: float(np.nanmedian(getattr(walk, f"{side}_raw") - getattr(coarse, f"{side}_raw")))
        for side in ("left", "right")
    }
    survey.meta["paint"] = paint_lines(survey, ortho)
    b2 = None
    if tracks_dir is not None and (Path(tracks_dir) / "fuji_gp.json").exists():
        b2 = json.loads((Path(tracks_dir) / "fuji_gp.json").read_text())
    report = check_survey(survey, b2_track=b2)
    report.items += survey_strips.refit_items(survey.meta, survey.columns, label="track")
    if version != OSM_WAY_VERSION:
        report.notes.append(
            f"The OSM way is at version {version}, not {OSM_WAY_VERSION} as when this was built; "
            "the seed only guides the search, but check the figures."
        )
    report.notes.append(
        f"Sheets ({len(codes)}): {', '.join(codes)}. Flight lines levelled by gains "
        f"{min(gains.values(), default=1):.2f}–{max(gains.values(), default=1):.2f}."
    )
    open_txt = "; ".join(
        f"{o['side']} s {o['s_from_m']:.0f}-{o['s_to_m']:.0f} m" for o in survey.meta["openings"]
    )
    mouth_txt = "; ".join(
        f"{o['side']} s {o['s_from_m']:.0f}-{o['s_to_m']:.0f} m"
        for o in survey.meta["mouths"]
        if str(o["reason"]).startswith("lane mouth")
    )
    lw = survey.meta.get("line_width_m", float("nan"))
    header = [
        f"Fuji Speedway, GP course: surveyed reference line, asphalt edges, track limits and "
        f"profiles, every {DS_M:.0f} m; issue #251.",
        *table_conventions(survey),
        "Survey flown 2020-01-05 (sheets 08ME3945-47 also 2020-01-04). Edges: the inner side of "
        "the first bright feature beside the asphalt (a painted edge line, a kerb, grass, the "
        "base of a wall), placed at the half-rise of the LiDAR return intensity on the ground "
        f"points; the painted line is about {lw:.2f} m wide on the points (left_line_m, "
        "right_line_m where it shows), kerbs are outside the edge (left_kerb_m, right_kerb_m).",
        "On the pit straight the right edge is the edge line in front of the pit wall. Where a "
        f"pit lane's blend line cuts into the track (*_open: {open_txt}) the line is a marking "
        "(right_blend_m) and the edge is the physical edge of the asphalt beyond it, so the "
        "merge area is track and width_m includes it (width_lines_m: between the lines); "
        f"across a lane's mouth ({mouth_txt}) the edge is closed by a taper from the "
        "separator's tip and bridged. The measured centre line (centre_m) there is taken to the "
        "edge outside the opening carried across (the other edge plus a width interpolated "
        "between the opening's ends), so it bends with neither; the reference line is fitted "
        "to it with a low weight within 10 m of an opening or a bridge, and left_m and right_m "
        "are not equal there.",
        PHOTO_MOVE_LINE.format(
            east=move[0],
            north=move[1],
            got_e=measured.east_m,
            got_n=measured.north_m,
            windows=len(measured.windows),
            window=SHIFT_WINDOW_M,
            left_e=left.east_m,
            left_n=left.north_m,
        ),
        "Built by `just tire-lapsim survey-fuji`; the gate's report: "
        "workspace/lapsim/reports/SV_survey_fuji.md.",
    ]
    out = write_table(survey, table_path or default_table_path(), header, columns=FUJI_COLUMNS)
    report.notes.append(f"Table: {out}")
    # the pit lane, between the mouths just found
    from . import survey_pit

    pit = survey_pit.survey_pit_lane(
        root, survey.columns, survey.meta["mouths"], dem, intensity, gains, fetch=fetch
    )
    pit_items, pit_notes = survey_pit.check_pit(pit)
    report.items += pit_items
    report.items += survey_strips.refit_items(pit.meta, pit.columns, label="pit lane")
    report.notes += pit_notes
    pit_out = survey_pit.write_pit_table(
        pit, Path(out).with_name("fuji_gp_pit.csv") if table_path else None
    )
    report.notes.append(f"Pit lane table: {pit_out}")
    # the surface off the plane: an optional layer beside each table
    from . import survey_residual

    res_items, res_notes, _ = survey_residual.run_residuals(
        Path(out),
        Path(pit_out),
        las_files,
        dem,
        strips={"track": survey.meta["strips"], "pit lane": pit.meta["strips"]},
        points={"track": survey.meta.pop("ground"), "pit lane": pit.meta.pop("ground")},
    )
    report.items += res_items
    report.notes += res_notes
    if figures:
        fig_dir = root / "figures"
        b2_off = None
        if "b2_margin" in survey.meta:
            mm = survey.meta["b2_margin"]
            order = np.argsort(mm["s"])
            s_tab = survey.columns["s_m"]
            L = survey.length_m
            s_ext = np.r_[mm["s"][order] - L, mm["s"][order], mm["s"][order] + L]
            d_ext = np.tile(mm["d"][order], 3)
            b2_off = np.interp(s_tab, s_ext, d_ext)
        paths = [draw_overview(survey, ortho, fig_dir / "fuji_gp_overview.png")]
        paths += draw_strips(survey, ortho, intensity, fig_dir, b2_offset=b2_off)
        report.notes.append("Figures: " + ", ".join(str(p) for p in paths))
    report.notes.append(
        f"Rasters (EPSG:6676, {CELL_M} m cells, north-up; numpy arrays, corner in mosaic.json): "
        f"{root / 'dem.npy'}, {root / 'intensity.npy'}."
    )
    return report
