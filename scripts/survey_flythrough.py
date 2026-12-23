"""Fly-along inspection video of a circuit's lap and, where surveyed, its pit lane.

Every frame shows, at one station of the survey table (``data/lapsim/survey/``):

- top left, a 3D chase view built from the tables (1:1 vertical, camera 10 m up and 25 m
  behind, 70 degree field of view) over the ground model in the photo's colours, with the
  sources' credit in a band at its foot;
- bottom left, the station's readout (elevation, grade, bank, cross-slope, curvature, width,
  the edges and limits and their types), the flags the table sets there, the elevation
  profile and a north-up minimap;
- right, a heading-up window of the orthophoto, 60 m across and 104 m along (travel up, the
  left of the road on the left), with the table's lines drawn on it, and beside it the same
  window of a second raster: Fuji's LiDAR intensity, or a shaded
  relief of the ground's heights; under them the legend, which lists only what the table has.

The lap runs at 27 m of track a second (30 fps, 0.9 m a frame). Where surveyed, a one-second
PIT LANE card and the pit lane at the same speed follow. A card with the sources' full
attribution ends the video. The titles and credits come from the circuit's :class:`Circuit`
(``lapsim/survey_map.py``). The survey tables supply the geometry and :data:`IMAGERY` names
the photo and raster sources. Run from the repo root::

    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py okayama_gp
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py fuji_gp --out f.mp4
    uv run python scripts/survey_flythrough.py sodegaura --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py sodegaura
    uv run python scripts/survey_flythrough.py suzuka_full --fetch-photo
    uv run --with imageio-ffmpeg python scripts/survey_flythrough.py suzuka_full
    uv run python scripts/survey_flythrough.py okayama_gp --at track:260,pit:20,card,closing

``--at`` writes those frames as PNG (beside ``--out``, or in ``--png-dir``) and no video, so
it needs no encoder. The video is encoded by the ffmpeg that ``imageio-ffmpeg`` ships, which
is not a dependency of the project: hence ``uv run --with imageio-ffmpeg``.

It reads the tables and the tiles the survey commands cached under ``workspace/lapsim/``,
offline, and stops naming the command that fills a missing cache. The photo mosaic and the
ground grids it makes from them are kept in ``workspace/lapsim/flythrough/<layout>/``
(``--rebuild-cache`` remakes them). Where a credit or the attribution has Japanese,
it needs a font that draws it, Noto Sans CJK (``apt install
fonts-noto-cjk``), and stops naming that package if there is none; a credit in Latin
letters alone is drawn without it.
"""

from __future__ import annotations

import argparse
import json
import math
import multiprocessing as mp
import re
import subprocess
import time
import warnings
from dataclasses import dataclass, replace
from pathlib import Path
from types import SimpleNamespace
from typing import TYPE_CHECKING, Any

import numpy as np
from numba import njit  # type: ignore[import-not-found,unused-ignore]
from PIL import Image, ImageDraw, ImageFont

from motorsports_data_notebook.track3d import track3d_from_dict
from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
from motorsports_data_notebook.tire_model.lapsim import survey_map3d as smap3d

if TYPE_CHECKING:
    from survey_previews import PhotoLayer

REPO = Path(__file__).resolve().parents[1]
WORK = REPO / "workspace" / "lapsim"
DEFAULT_OUT_DIR = REPO / "workspace" / "track_map"
RUN = "uv run --with imageio-ffmpeg python scripts/survey_flythrough.py"


@dataclass(frozen=True)
class Imagery:
    """Where a circuit's photo and rasters are read (the cache under
    ``workspace/lapsim/``, :func:`.survey_map3d.terrain_cache`), what they are
    called in the panels' titles, and the commands that fill the cache."""

    photo: str
    ground: str
    intensity: bool
    fill_photo: str
    fill_ground: str
    gsi_photo: bool = False
    depth_scene: bool = False


IMAGERY = {
    "fuji_gp": Imagery(
        photo="VIRTUAL SHIZUOKA orthophoto",
        ground="LiDAR ground model 0.5 m",
        intensity=True,
        fill_photo="just tire-lapsim survey-fuji",
        fill_ground="just tire-lapsim survey-fuji",
    ),
    "okayama_gp": Imagery(
        photo="Okayama iBox orthophoto",
        ground="GSI 1 m heights",
        intensity=False,
        fill_photo="just tire-lapsim survey-okayama",
        fill_ground="just tire-lapsim survey-map-3d okayama_gp --terrain",
        depth_scene=True,
    ),
    "sodegaura": Imagery(
        photo="GSI June 2024 aerial imagery",
        ground="GSI DEM1A (1 m)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py sodegaura --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d sodegaura --terrain",
        gsi_photo=True,
    ),
    "suzuka_full": Imagery(
        photo="GSI Oct–Dec 2023 aerial imagery",
        ground="GSI DEM5A (5 m)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py suzuka_full --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d suzuka_full --terrain",
        gsi_photo=True,
        depth_scene=True,
    ),
    "motegi_full": Imagery(
        photo="GSI May–July 2022 aerial imagery",
        ground="GSI DEM5A (5 m)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py motegi_full --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d motegi_full --terrain",
        gsi_photo=True,
        depth_scene=True,
    ),
    "tsukuba_2000": Imagery(
        photo="GSI May 2021 aerial imagery",
        ground="GSI DEM5A (5 m)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py tsukuba_2000 --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d tsukuba_2000 --terrain",
        gsi_photo=True,
        depth_scene=True,
    ),
    "autopolis": Imagery(
        photo="GSI May 2021 aerial imagery",
        ground="2016 LiDAR (0.5 m grid)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py autopolis --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d autopolis --terrain",
        gsi_photo=True,
        depth_scene=True,
    ),
    "sugo": Imagery(
        photo="GSI July 2022 aerial imagery",
        ground="GSI DEM1A (1 m)",
        intensity=False,
        fill_photo="uv run python scripts/survey_flythrough.py sugo --fetch-photo",
        fill_ground="just tire-lapsim survey-map-3d sugo --terrain",
        gsi_photo=True,
        depth_scene=True,
    ),
}

W, H = 1920, 1080
FPS = 30
SPEED = 27.0  # m of track a second of video
STEP = SPEED / FPS
CARD_S = 1.0  # the PIT LANE card
CLOSING_S = 4.0  # the sources' card

V3_W, V3_H = 960, 540  # 3D view, top left
SS = 2  # supersampling of the 3D view
BEHIND_M = 35.0  # the current station this far above a raster panel's foot
#: The raster panels: (x0, y0, width, height, metres a pixel, source); both 60 m x 104 m.
PANELS = ((960, 36, 600, 1040, 0.1, "photo"), (1560, 36, 360, 624, 0.6 / 3.6, "right"))
LINE_ALPHA = 200
GROUND_CELL = 2.0  # m, the ground grid's samples
GROUND_BLOCK = 8.0  # m, the 3D ground's quads
GROUND_PAD = 600.0  # m round the lines
GROUND_REACH = 450.0  # m from the lines, the 3D ground drawn
RELIEF_CELL = 0.5
RELIEF_PAD = 130.0
TILES_NEAR_M = 150.0  # GSI tiles within this of the lines must be cached
GSI_PHOTO_MARGIN_M = 220.0  # room for the raster panel and near 3D terrain
GSI_PHOTO_LAYOUTS = {layout for layout, img in IMAGERY.items() if img.gsi_photo}
JOINED_TERRAIN_LAYOUTS = {"sugo", "okayama_gp"}
NEAR_Z = 0.8

C_EDGE = (0, 229, 255)
C_BRIDGED = (255, 32, 32)
C_WEAK = (255, 182, 64)
C_UNCERTAIN = (255, 150, 0)
C_LIMIT = {
    "paint": (124, 252, 0),
    "kerb": (255, 230, 0),
    "island": (255, 105, 180),
    "merge": (110, 140, 255),
    "mouth": (235, 235, 235),
}
C_REF = (255, 255, 255)
C_CENTRE = (30, 90, 255)
C_BLEND = (190, 0, 255)
C_PITLINE = (170, 170, 170)
C_ACROSS = (255, 255, 255)
C_GATE = (225, 169, 255)
C_MARK = (255, 255, 0)
C_ASPHALT = (96, 100, 106)
C_MERGE = (112, 104, 140)
C_PIT = (74, 82, 96)
C_PAINT = (240, 240, 240)
C_PAINT_ASSUMED = (178, 178, 178)
C_KERB_RAISED = (210, 30, 30)
C_KERB_FLAT = (235, 150, 140)
C_KERB_ANY = (215, 75, 75)
C_KERB_RED = (218, 42, 49)
C_KERB_WHITE = (248, 241, 227)
KERB_BAND_M = 2.0  # illustrative, not sampled from the photo
C_ISLAND = (200, 90, 200)
C_SKY_TOP = (120, 160, 210)
C_SKY_LOW = (205, 220, 235)
C_FAR = (120, 130, 105)
C_BG = (18, 20, 24)

#: Fonts with Japanese, by file name (the first found is used).
CJK_FONTS = ("NotoSansCJK-Regular.ttc", "NotoSansCJKjp-Regular.otf", "NotoSansJP-Regular.otf")

#: The scene, set up once in the parent and shared with the forked workers.
S: Any = SimpleNamespace()


class MissingCache(SystemExit):
    """A cache the video reads is not there; the message names its command."""


def frame_specs(
    track_len: float, pit_len: float | None, closing: bool = True
) -> list[tuple[str, float]]:
    """The video's frames in order: ``(kind, s)`` with kind ``track`` (s on the lap), ``card`` (the
    PIT LANE card over the lane's first station), ``pit`` (s on the lane) or ``closing``.
    """
    nt = int(math.floor(track_len / STEP))
    specs = [("track", k * STEP) for k in range(nt)]
    if pit_len is not None:
        npit = int(math.floor(pit_len / STEP)) + 1
        specs.extend([("card", 0.0)] * int(round(CARD_S * FPS)))
        specs.extend(("pit", k * STEP) for k in range(npit))
    if closing:
        specs.extend([("closing", 0.0)] * int(round(CLOSING_S * FPS)))
    return specs


def timeline(specs: list[tuple[str, float]]) -> dict[str, tuple[float, float]]:
    """Each part's start and end in seconds of video."""
    out: dict[str, tuple[float, float]] = {}
    for k, (kind, _) in enumerate(specs):
        a, _b = out.get(kind, (k / FPS, k / FPS))
        out[kind] = (a, (k + 1) / FPS)
    return out


def panel_world(
    qx: float, qy: float, psi: float, pw: int, ph: int, res: float
) -> tuple[np.ndarray, np.ndarray]:
    tx, ty = math.cos(psi), math.sin(psi)
    nx, ny = -ty, tx  # the road's left
    row_c = ph - BEHIND_M / res
    rows = np.arange(ph)[:, None] + 0.5
    cols = np.arange(pw)[None, :] + 0.5
    along = (row_c - rows) * res
    left = (pw / 2 - cols) * res
    return qx + along * tx + left * nx, qy + along * ty + left * ny


def panel_pixels(
    qx: float, qy: float, psi: float, pw: int, ph: int, res: float, e: Any, n: Any
) -> tuple[np.ndarray, np.ndarray]:
    """Where points ``(e, n)`` fall on the panel of :func:`panel_world`
    (column, row; fractional, from the top-left corner)."""
    tx, ty = math.cos(psi), math.sin(psi)
    rx, ry = np.asarray(e, float) - qx, np.asarray(n, float) - qy
    along = rx * tx + ry * ty
    left = -rx * ty + ry * tx
    return pw / 2 - left / res, ph - BEHIND_M / res - along / res


def track_s_on_pit(track_s: Any, lap_len: float, pit_s: Any, s: float) -> float:
    """The track's arc length beside lane station ``s``: the pit table's
    ``track_s_m`` lerped across the lap's line (where it wraps from the lap's
    length to 0) without passing through the middle of the lap."""
    u = np.unwrap(np.asarray(track_s, float), period=lap_len)
    return float(np.interp(s, np.asarray(pit_s, float), u) % lap_len)


def lap_direction(x: Any, y: Any) -> str:
    """``clockwise`` or ``anticlockwise``, from the closed line's signed area."""
    x, y = np.asarray(x, float), np.asarray(y, float)
    area = 0.5 * np.sum(x * np.roll(y, -1) - np.roll(x, -1) * y)
    return "clockwise" if area < 0 else "anticlockwise"


def text(v: Any) -> str:
    s = str(v)
    return "" if s in ("", "nan", "None") else s


def column(c: dict[str, Any], name: str) -> np.ndarray:
    return np.asarray(c[name], float)


def any_finite(c: dict[str, Any], name: str) -> bool:
    return bool(np.isfinite(column(c, name)).any())


def any_set(c: dict[str, Any], name: str) -> bool:
    return name in c and bool((np.nan_to_num(column(c, name)) > 0).any())


class Route:
    """A line the camera follows (the lap's reference line, closed, or the pit lane's)."""

    def __init__(self, c, closed: bool):
        self.c = c
        self.closed = closed
        self.s = column(c, "s_m")
        self.h = float(self.s[1] - self.s[0])
        self.n = len(self.s)
        self.L = self.s[-1] + self.h if closed else self.s[-1]
        self.x, self.y, self.z = (column(c, k) for k in ("x_m", "y_m", "z_m"))
        hd = column(c, "heading_rad")
        k = 10
        if closed:
            turn = hd[-1] + (hd[-1] - hd[-2]) - hd[0]
            ext = np.r_[hd[-k:] - turn, hd, hd[:k] + turn]
        else:
            ext = np.r_[np.full(k, hd[0]), hd, np.full(k, hd[-1])]
        self.hs = np.convolve(ext, np.ones(2 * k + 1) / (2 * k + 1), "valid")
        self.hd = hd

    def idx(self, s):
        if self.closed:
            s = np.mod(s, self.L)
            u = s / self.h
            i = np.floor(u).astype(int) % self.n
            return i, (i + 1) % self.n, u - np.floor(u)
        u = np.clip(s / self.h, 0, self.n - 1 - 1e-9)
        i = np.floor(u).astype(int)
        return i, i + 1, u - i

    def lerp(self, v, s):
        i, j, t = self.idx(s)
        return v[i] * (1 - t) + v[j] * t

    def at(self, s):
        """The point at ``s`` (on an open line extrapolated along the end's heading)."""
        if not self.closed and (s < 0 or s > self.L):
            e = 0 if s < 0 else self.n - 1
            d = s if s < 0 else s - self.L
            hd = self.hd[e]
            return np.array([self.x[e] + d * math.cos(hd), self.y[e] + d * math.sin(hd), self.z[e]])
        return np.array([self.lerp(self.x, s), self.lerp(self.y, s), self.lerp(self.z, s)])

    def angle(self, v, s):
        """Lerp of an unwrapped angle array (the closing step continues it)."""
        i, j, t = self.idx(s)
        b = v[j]
        if self.closed and j == 0:
            b = v[0] + (self.hd[-1] + (self.hd[-1] - self.hd[-2]) - self.hd[0])
        return v[i] * (1 - t) + b * t


def offset_points(c, d):
    """Points at offset ``d`` (m, + left) from each station, on the road's plane."""
    h = column(c, "heading_rad")
    nx, ny = -np.sin(h), np.cos(h)
    tb = np.tan(column(c, "bank_rad"))
    d = np.asarray(d, float)
    return np.stack([c["x_m"] + d * nx, c["y_m"] + d * ny, column(c, "z_m") + tb * d], axis=1)


def at_s(c, s, d):
    """The point at offset ``d`` (per station, + left) at arc length ``s``."""
    P = offset_points(c, d)
    ss = column(c, "s_m")
    i = int(np.clip(np.searchsorted(ss, s) - 1, 0, len(ss) - 2))
    w = (s - ss[i]) / (ss[i + 1] - ss[i])
    return P[i] * (1 - w) + P[i + 1] * w


class Poly:
    """A polyline over stations, a colour per segment, dashed or dotted."""

    def __init__(self, pts, col, dash=None, closed=False, dot=False, width=1):
        self.p = pts
        n = len(pts)
        self.col = np.asarray(col, np.uint8).reshape(-1, 3)
        if len(self.col) == 1:
            self.col = np.repeat(self.col, n, 0)
        self.dash = np.zeros(n, bool) if dash is None else np.asarray(dash, bool)
        self.raised = np.zeros(n, bool)
        self.dot = dot
        self.width = width
        ok = np.all(np.isfinite(pts), axis=1)
        a = np.arange(n - 1)
        b = a + 1
        if closed:
            a, b = np.r_[a, n - 1], np.r_[b, 0]
        keep = ok[a] & ok[b]
        a, b = a[keep], b[keep]
        drop = self.dash[a] & ((a // 2) % 2 == 1)
        if dot:
            drop |= a % 2 == 1
        self.a, self.b = a[~drop], b[~drop]


def table_traits(t, p) -> SimpleNamespace:
    """What the tables measure, which decides the legend, the readout and the flags."""
    sides = ("left", "right")
    limits = [np.array([text(v) for v in t[f"{sd}_limit_type"]]) for sd in sides]
    solid = [np.nan_to_num(column(t, f"{sd}_limit_assumed")) == 0 for sd in sides]
    paint_typed = [
        (kind == "paint") & measured for kind, measured in zip(limits, solid, strict=True)
    ]
    paint = np.concatenate([column(t, f"{sd}_paint_m") for sd in sides])
    kerbs = [np.isfinite(column(t, f"{sd}_kerb_m")) for sd in sides]
    kinds = [np.array([text(v) for v in t[f"{sd}_kerb_kind"]]) for sd in sides]
    return SimpleNamespace(
        paint_measured=bool(any(m.any() for m in paint_typed)),
        paint_m=float(np.nanmedian(paint)) if np.isfinite(paint).any() else float("nan"),
        kerb_kinds=bool(set(np.concatenate(kinds)) - {"", "island"}),
        kerbs=any(mask.any() for mask in kerbs),
        photo_kerbs=any(
            (mask & (kind == "")).any() for mask, kind in zip(kerbs, kinds, strict=True)
        ),
        islands=any(any_finite(t, f"{sd}_island_m") for sd in sides),
        uncertain=any(any_finite(t, f"{sd}_uncertain_m") for sd in sides),
        weak=any(f"{sd}_edge_weak" in t and any_set(t, f"{sd}_edge_weak") for sd in sides),
        blend=any(any_finite(t, f"{sd}_blend_m") for sd in sides),
        limit_types=set(np.concatenate(limits)) - {""},
        solid_limits={
            k for kind, measured in zip(limits, solid, strict=True) for k in kind[measured]
        },
        pit_lane_line=p is not None and bool(smap.pit_lane_runs(p)),
        pit_lines=p is not None and any_set(p, "line_kind"),
    )


def _missing(what: str, command: str) -> MissingCache:
    return MissingCache(f"{what} is not cached: run `{command}` first (then this again).")


def cache_dir(layout: str) -> Path:
    return WORK / "flythrough" / layout


def load_photo(
    layout: str,
    root: Path,
    rebuild: bool,
    move: tuple[float, float] = (0.0, 0.0),
    *,
    fetch: bool = False,
) -> tuple[np.ndarray, float, float, float]:
    """The orthophoto mosaic (memory-mapped from the cache), its north-west corner and its pixel's
    size. ``move``: how far the survey moved the photo onto its points (east, north; Fuji's, #572,
    from the table's header), so that it is drawn where the table read it.
    """
    img = IMAGERY[layout]
    out = cache_dir(layout)
    f, fj = out / "ortho.npy", out / "ortho.json"
    stale = not fj.exists() or json.loads(fj.read_text()).get("move") != list(move)
    if rebuild or stale or not f.exists():
        if layout == "fuji_gp":
            meta = root / "mosaic.json"
            if not meta.exists():
                raise _missing(str(meta), img.fill_photo)
            codes = json.loads(meta.read_text())["key"]["codes"]
            for code in codes:
                if not any((root / "Ortho" / code).glob("*.tif")):
                    raise _missing(f"the orthophoto sheet {root / 'Ortho' / code}", img.fill_photo)
            o = sv.ortho_mosaic(root, codes, fetch=False)
        elif layout in GSI_PHOTO_LAYOUTS:
            from motorsports_data_notebook.tire_model.lapsim.survey_sodegaura import (
                ortho_mosaic,
                seed_line,
            )

            plane = smap.circuit(layout).plane
            seed = REPO / "data/lapsim/driven_lines" / f"{layout}.json"
            if layout == "autopolis":
                from motorsports_data_notebook.tire_model.lapsim.survey_autopolis import (
                    seed_line as autopolis_seed_line,
                )

                east, north, _, _ = autopolis_seed_line()
            elif seed.exists():
                east, north, _, _ = seed_line(seed, plane=plane)
            else:
                table_path = smap.default_table_path(layout)
                table = sv.read_table(table_path)
                pit = smap.read_pit(table_path)
                east, north = table["x_m"], table["y_m"]
                if pit is not None:
                    east, north = np.r_[east, pit["x_m"]], np.r_[north, pit["y_m"]]
            try:
                o = ortho_mosaic(
                    root, east, north, fetch=fetch, margin_m=GSI_PHOTO_MARGIN_M, plane=plane
                )
            except FileNotFoundError as err:
                raise _missing(f"the aerial photo tile {err.filename}", img.fill_photo) from None
        else:
            from motorsports_data_notebook.tire_model.lapsim import survey_okayama as so

            try:
                o = so.ortho_mosaic(root, fetch=False)
            except FileNotFoundError as err:
                raise _missing(str(err).split(" is not in")[0], img.fill_photo) from None
        out.mkdir(parents=True, exist_ok=True)
        o = o.moved(*move)
        np.save(f, o.rgb)
        fj.write_text(
            json.dumps({"east0": o.east0, "north1": o.north1, "cell": o.cell, "move": list(move)})
        )
    j = json.loads(fj.read_text())
    return np.load(f, mmap_mode="r"), float(j["east0"]), float(j["north1"]), float(j["cell"])


def selected_source(layout: str, source: str | None, miyagi: bool) -> str | None:
    """The historical --miyagi switch is an alias for SUGO's aligned layer."""
    if not miyagi:
        return source
    if layout != "sugo" or source not in (None, "aligned"):
        raise ValueError("--miyagi is available for SUGO only, as an alias for --source aligned")
    return "aligned"


def route_coordinates(t, p) -> tuple[np.ndarray, np.ndarray]:
    xs, ys = column(t, "x_m"), column(t, "y_m")
    if p is not None:
        xs, ys = np.r_[xs, column(p, "x_m")], np.r_[ys, column(p, "y_m")]
    return xs, ys


def load_selected_photo(
    layout: str,
    root: Path,
    table: Path,
    xs: np.ndarray,
    ys: np.ndarray,
    source: str,
    *,
    fetch: bool = False,
) -> tuple[str, PhotoLayer]:
    """Load the same native layer as the preview, with room for the 3D view."""
    from survey_previews import load_photos

    margin = GSI_PHOTO_MARGIN_M
    bounds = (
        math.floor(float(xs.min()) - margin),
        math.floor(float(ys.min()) - margin),
        math.ceil(float(xs.max()) + margin),
        math.ceil(float(ys.max()) + margin),
    )
    try:
        layers = load_photos(layout, root, bounds, offline=not fetch, table=table, source=source)
    except FileNotFoundError as err:
        cmd = (
            "uv run --extra app --extra tire-etl --extra tire-model python "
            f"scripts/survey_flythrough.py {layout} --fetch-photo --source {source}"
        )
        raise _missing(str(err), cmd) from None
    return next(iter(layers.items()))


def ground_surface(layout: str, root: Path, xs: np.ndarray, ys: np.ndarray):
    """The ground model the 3D view and the relief are read on (the 3D
    terrain's, :func:`.survey_map3d.terrain_surface`), offline; GSI's tiles
    within :data:`TILES_NEAR_M` of the lines must be cached."""
    img = IMAGERY[layout]
    try:
        surf = smap3d.terrain_surface(layout, root, fetch=False)
    except FileNotFoundError as err:
        raise _missing(f"the ground model ({err})", img.fill_ground) from None
    tiles = getattr(surf, "tiles", None)
    if tiles is not None:
        from motorsports_data_notebook.tire_model.lapsim.dem import GsiDem, tile_coordinates

        g = np.arange(-TILES_NEAR_M, TILES_NEAR_M + 1, 50.0)
        de, dn = np.meshgrid(g, g)
        pe = (xs[::10, None] + de.ravel()[None, :]).ravel()
        pn = (ys[::10, None] + dn.ravel()[None, :]).ravel()
        lat, lon = sv.jpc_to_latlon(pe, pn, smap.circuit(layout).plane)
        text = isinstance(tiles, GsiDem)
        zoom = 15 if text else tiles.zoom
        tx, ty = tile_coordinates(lat, lon, zoom)
        need = set(zip(np.floor(tx).astype(int).tolist(), np.floor(ty).astype(int).tolist()))
        paths = (tiles._path("dem5a", zoom, *k) if text else tiles.path(*k) for k in need)
        gone = sorted(p for p in paths if not p.exists() or p.stat().st_size == 0)
        if gone:
            raise _missing(f"GSI's tile {gone[0]} (one of {len(gone)})", img.fill_ground)
    return surf


def sample(surf, E: np.ndarray, N: np.ndarray, chunk: int = 1_000_000) -> np.ndarray:
    e, n = E.ravel(), N.ravel()
    out = np.empty(len(e))
    for a in range(0, len(e), chunk):
        out[a : a + chunk] = np.asarray(surf.sample(e[a : a + chunk], n[a : a + chunk]), float)
    return out.reshape(E.shape)


def load_ground(layout, root, oe0, on1, xs, ys, rebuild):
    """The ground model on a :data:`GROUND_CELL` grid whose blocks of
    :data:`GROUND_BLOCK` line up with the photo's pixels, and the right
    panel's raster with its grey scale ``(lo, hi, gamma)``."""
    img = IMAGERY[layout]
    f = cache_dir(layout) / "ground.npz"
    stale = True
    if f.exists():  # its blocks are lined up with the photo's corner, which a move shifts
        with np.load(f) as g:
            stale = "oe0" not in g or (float(g["oe0"]), float(g["on1"])) != (oe0, on1)
    if rebuild or stale:
        surf = ground_surface(layout, root, xs, ys)
        b = GROUND_BLOCK
        e0 = oe0 + b * math.floor((xs.min() - GROUND_PAD - oe0) / b)
        n1 = on1 - b * math.floor((on1 - (ys.max() + GROUND_PAD)) / b)
        k = int(round(b / GROUND_CELL))
        cols = int(math.ceil((xs.max() + GROUND_PAD - e0) / b)) * k
        rows = int(math.ceil((n1 - (ys.min() - GROUND_PAD)) / b)) * k
        EE, NN = np.meshgrid(
            e0 + (np.arange(cols) + 0.5) * GROUND_CELL, n1 - (np.arange(rows) + 0.5) * GROUND_CELL
        )
        try:
            z = sample(surf, EE, NN)
        except FileNotFoundError as err:
            raise _missing(f"the ground model ({err})", img.fill_ground) from None
        if smap3d.TERRAIN_SOURCES[layout][1] == "water":
            z, _ = smap3d.fill_water(z)
        arrays: dict[str, Any] = dict(
            z=z.astype(np.float32), e0=e0, n1=n1, cell=GROUND_CELL, oe0=oe0, on1=on1
        )
        if not img.intensity:
            re0, rn1 = xs.min() - RELIEF_PAD, ys.max() + RELIEF_PAD
            rc = RELIEF_CELL
            RE, RN = np.meshgrid(
                re0 + (np.arange(int((xs.max() + RELIEF_PAD - re0) / rc)) + 0.5) * rc,
                rn1 - (np.arange(int((rn1 - (ys.min() - RELIEF_PAD)) / rc)) + 0.5) * rc,
            )
            arrays.update(shade=hillshade(sample(surf, RE, RN), rc), re0=re0, rn1=rn1, rc=rc)
        f.parent.mkdir(parents=True, exist_ok=True)
        np.savez(f, **arrays)
    g = np.load(f)
    dem = sv.Raster(g["z"], float(g["e0"]), float(g["n1"]), float(g["cell"]))
    if img.intensity:
        # the survey's own intensity mosaic, beside its ground model
        key = json.loads((root / "mosaic.json").read_text())["key"]
        right = sv.Raster(np.load(root / "intensity.npy"), key["east0"], key["north1"], key["cell"])
        fin = right.values[np.isfinite(right.values)]
        lo, hi = np.percentile(fin, [1, 99.5])
        return dem, right, (float(lo), float(hi), 0.8)
    right = sv.Raster(g["shade"], float(g["re0"]), float(g["rn1"]), float(g["rc"]))
    fin = right.values[np.isfinite(right.values)]
    lo, hi = np.percentile(fin, [1, 99])
    return dem, right, (float(lo), float(hi), 1.0)


def hillshade(z: np.ndarray, cell: float) -> np.ndarray:
    """Shading of a north-up grid lit from the north-west (NaN where no height)."""
    gy, gx = np.gradient(z, cell)  # rows run south
    nx, ny, nz = -gx, gy, np.ones_like(z)
    sun = np.array([-0.5, 0.5, 0.7])
    sun /= np.linalg.norm(sun)
    shade = (nx * sun[0] + ny * sun[1] + nz * sun[2]) / np.sqrt(nx**2 + ny**2 + nz**2)
    out: np.ndarray = shade.astype(np.float32)
    return out


def font(size: int, mono: bool = False, bold: bool = False) -> Any:
    import matplotlib

    name = ("DejaVuSansMono" if mono else "DejaVuSans") + ("-Bold" if bold else "")
    return ImageFont.truetype(f"{matplotlib.get_data_path()}/fonts/ttf/{name}.ttf", size)


def find_cjk_font() -> str | None:
    """The path of an installed font that draws Japanese, or None."""
    from matplotlib import font_manager

    found = {Path(f).name: f for f in font_manager.findSystemFonts()}
    return next((found[name] for name in CJK_FONTS if name in found), None)


def has_japanese(s: str) -> bool:
    """Whether ``s`` has kana, kanji or full-width forms (which DejaVu does not draw)."""
    return any(
        0x3000 <= ord(ch) <= 0x30FF or 0x3400 <= ord(ch) <= 0x9FFF or 0xFF00 <= ord(ch) <= 0xFFEF
        for ch in s
    )


def text_font(size: int, text_: str, what: str) -> Any:
    """The font for a credit: Noto Sans CJK where it is installed; else DejaVu
    where ``text_`` needs no Japanese; else stop, naming the package (rather
    than draw empty boxes)."""
    path = find_cjk_font()
    if path is not None:
        return ImageFont.truetype(path, size)
    if not has_japanese(text_):
        return font(size)
    raise SystemExit(
        f"The {what} has Japanese and no installed font draws it: install Noto Sans CJK "
        "(apt install fonts-noto-cjk)."
    )


def wrap(s: str, fnt: Any, width: float) -> list[str]:
    """``s`` broken into lines no wider than ``width`` px, at spaces where it
    can and inside a run of Japanese where it must."""
    lines: list[str] = []
    cur = ""
    for tok in re.findall(r"\S+\s*", s):
        if fnt.getlength(cur + tok.rstrip()) <= width:
            cur += tok
            continue
        if cur:
            lines.append(cur.rstrip())
            cur = ""
        while fnt.getlength(tok.rstrip()) > width:
            k = len(tok)
            while k > 1 and fnt.getlength(tok[:k]) > width:
                k -= 1
            lines.append(tok[:k])
            tok = tok[k:]
        cur = tok
    if cur.strip():
        lines.append(cur.rstrip())
    return lines


def build_scene(t, p, sf_s: float, approximate_gate: bool = False):
    T = S.traits
    n = len(t["s_m"])
    polys_track = []
    lm, rm = column(t, "left_m"), column(t, "right_m")

    def edge_cols(c, side, k):
        col = np.tile(np.array(C_EDGE, np.uint8), (k, 1))
        weak = f"{side}_edge_weak"
        if weak in c:
            col[np.nan_to_num(column(c, weak)) > 0] = C_WEAK
        if f"{side}_uncertain_m" in c:
            col[np.isfinite(column(c, f"{side}_uncertain_m"))] = C_UNCERTAIN
        col[np.nan_to_num(column(c, f"{side}_bridged")) > 0] = C_BRIDGED
        return col

    polys_track.append(Poly(offset_points(t, lm), edge_cols(t, "left", n), closed=True))
    polys_track.append(Poly(offset_points(t, -rm), edge_cols(t, "right", n), closed=True))
    for side, sg in (("left", 1), ("right", -1)):
        lim = column(t, f"{side}_limit_m")
        typ = np.array([text(v) for v in t[f"{side}_limit_type"]])
        col = np.array([C_LIMIT.get(k, (255, 0, 0)) for k in typ], np.uint8)
        ass = np.nan_to_num(column(t, f"{side}_limit_assumed")) > 0
        limit = Poly(offset_points(t, sg * lim), col, dash=ass, closed=True)
        if not S.show_paint_surface:
            # Avoid a diagonal connector between the kerb and nominal limit.
            kerb_limit = typ == "kerb"
            same_boundary = kerb_limit[limit.a] == kerb_limit[limit.b]
            limit.a, limit.b = limit.a[same_boundary], limit.b[same_boundary]
        polys_track.append(limit)
        isl = column(t, f"{side}_island_m")
        polys_track.append(
            Poly(offset_points(t, sg * isl), C_LIMIT["island"], dash=np.ones(n, bool), closed=True)
        )
        polys_track.append(
            Poly(offset_points(t, sg * column(t, f"{side}_blend_m")), C_BLEND, closed=True)
        )
    polys_track.append(Poly(offset_points(t, np.zeros(n)), C_REF, closed=True, dot=True))
    polys_track.append(Poly(offset_points(t, column(t, "centre_m")), C_CENTRE, closed=True))
    if "raised" in t:
        raised = column(t, "raised") > 0
        for poly in polys_track:
            poly.raised = raised
    quads, cols, kerb_overlays = [], [], []

    def strip(c, da, db, colour, mask=None):
        a0, b0 = offset_points(c, da), offset_points(c, db)
        k = len(a0)
        i = np.arange(k - 1)
        j = i + 1
        if c is t:
            i, j = np.r_[i, k - 1], np.r_[j, 0]
        q = np.stack([a0[i], a0[j], b0[j], b0[i]], axis=1)
        ok = np.all(np.isfinite(q), axis=(1, 2))
        if mask is not None:
            ok &= mask[i] & mask[j]
        col = np.asarray(colour, np.uint8)
        q = q[ok]
        col = np.tile(col, (int(ok.sum()), 1)) if col.ndim == 1 else col[i][ok]
        quads.append(q)
        cols.append(col)
        return q, col

    left_blend, right_blend = column(t, "left_blend_m"), column(t, "right_blend_m")
    has_left, has_right = np.isfinite(left_blend), np.isfinite(right_blend)
    split_left = np.where(has_left, left_blend, lm)
    split_right = np.where(has_right, -right_blend, -rm)
    strip(t, split_right, split_left, C_ASPHALT)
    strip(t, -rm, split_right, C_MERGE, mask=has_right)
    strip(t, split_left, lm, C_MERGE, mask=has_left)
    for side, sg, edge in (("left", 1, lm), ("right", -1, rm)):
        paint = np.nan_to_num(column(t, f"{side}_paint_m"))
        po = edge + paint
        strip(
            t,
            sg * edge,
            sg * po,
            C_PAINT if T.paint_measured else C_PAINT_ASSUMED,
            mask=(paint > 0.01) & S.show_paint_surface,
        )
        kerb = column(t, f"{side}_kerb_m")
        kind = np.array([text(v) for v in t[f"{side}_kerb_kind"]])
        photo = (kind == "") & (not S.show_paint_surface)
        if np.any(photo & (kerb > edge)):
            # These photo surveys trace asphalt and the kerb's outer edge. The nominal
            # paint allowance does not measure an inner kerb edge or a painted strip.
            bands = (column(t, "s_m") // KERB_BAND_M).astype(int) % 2
            palette = np.array([C_KERB_RED, C_KERB_WHITE], np.uint8)
            kerb_overlays.append(
                strip(t, sg * edge, sg * kerb, palette[bands], photo & (kerb > edge))
            )
        if T.kerb_kinds:
            kc = np.tile(np.array(C_KERB_FLAT, np.uint8), (n, 1))
            kc[kind == "raised"] = C_KERB_RAISED
        else:
            kc = np.tile(np.array(C_KERB_ANY, np.uint8), (n, 1))
        strip(t, sg * po, sg * kerb, kc, mask=np.isfinite(kerb) & (kind != "island") & ~photo)
        isl = column(t, f"{side}_island_m")
        strip(t, sg * po, sg * isl, C_ISLAND, mask=np.isfinite(isl))
    polys_pit = []
    across_pit = []
    if p is not None:
        m = len(p["s_m"])
        plm, prm = column(p, "left_m"), column(p, "right_m")
        polys_pit = [
            Poly(offset_points(p, plm), edge_cols(p, "left", m)),
            Poly(offset_points(p, -prm), edge_cols(p, "right", m)),
            Poly(offset_points(p, np.zeros(m)), C_REF, dot=True),
            Poly(offset_points(p, column(p, "centre_m")), C_CENTRE),
        ]
        if T.pit_lane_line:
            polys_pit.append(
                Poly(offset_points(p, -column(p, "lane_line_m")), C_PITLINE, dash=np.ones(m, bool))
            )
        strip(p, -prm, plm, C_PIT)
        for k in np.flatnonzero(np.nan_to_num(column(p, "line_kind")) > 0):
            ls = float(p["line_s_m"][k])
            ls = ls if np.isfinite(ls) else float(p["s_m"][k])
            across_pit.append(
                Poly(np.stack([at_s(p, ls, plm), at_s(p, ls, -prm)]), C_ACROSS, width=2)
            )
    Q = np.concatenate(quads).astype(np.float64)
    QC = np.concatenate(cols).astype(np.uint8)
    lines3d = [polys_track[i] for i in (0, 1, 2, 4, 5, 7, 8, 9)] + polys_pit[:3]
    # The cross-track markers run edge to edge square to the route at each
    # station. The table gives no angle, so where the pit lane's
    # reference line runs across the paint at a slant (Okayama's lines
    # near track s 10 and 15) the drawn line is tilted against the painted one.
    s = sf_s % S.track.L
    across_track = np.stack([at_s(t, s, lm), at_s(t, s, -rm)])
    if approximate_gate:
        # A dashed coloured overlay identifies the approximate gate as a marker.
        points = np.linspace(across_track[0], across_track[1], 13)
        gate = Poly(points, C_GATE, dash=np.ones(len(points), bool), width=2)
    else:
        gate = Poly(across_track, C_ACROSS, width=2)
    acr = [gate, *across_pit]
    return polys_track + polys_pit + acr, Q, QC, lines3d + acr, kerb_overlays


def ground_under_roads(EE, NN, zz, routes):
    """Conform to ground-level road planes near the asphalt, including under a deck."""
    from scipy.spatial import cKDTree

    xy = np.column_stack((EE.ravel(), NN.ravel()))
    result = zz.ravel().copy()
    for c in routes:
        if c is None:
            continue
        raised = np.asarray(c.get("raised", np.zeros(len(c["s_m"])))) > 0
        ground = ~raised
        road_xy = np.column_stack((column(c, "x_m")[ground], column(c, "y_m")[ground]))
        if not len(road_xy):
            continue
        _, near = cKDTree(road_xy).query(xy)
        index = np.flatnonzero(ground)[near]
        heading = column(c, "heading_rad")[index]
        delta = xy - road_xy[near]
        side = -delta[:, 0] * np.sin(heading) + delta[:, 1] * np.cos(heading)
        along = delta[:, 0] * np.cos(heading) + delta[:, 1] * np.sin(heading)
        edge = np.where(side > 0, column(c, "left_m")[index], column(c, "right_m")[index])
        outside = np.hypot(np.maximum(0, abs(side) - edge), np.maximum(0, abs(along) - 1.0))
        weight = np.clip(1 - outside / GROUND_BLOCK, 0, 1)
        floor = column(c, "z_m")[index] + np.tan(column(c, "bank_rad")[index]) * side
        result -= weight * np.maximum(0, result - (floor - 0.35))
    return result.reshape(zz.shape)


def lower_crossing_station(route: Route) -> float | None:
    """Find the ground-level branch passing under a distant raised station."""
    from scipy.spatial import cKDTree

    if not any_set(route.c, "raised"):
        return None
    raised = column(route.c, "raised") > 0
    xy = np.column_stack((route.x, route.y))
    lower = np.flatnonzero(~raised)
    upper = np.flatnonzero(raised)
    tree = cKDTree(xy[lower])
    best_dist, crossing = 12.0, None
    for i, hits in zip(upper, tree.query_ball_point(xy[upper], best_dist), strict=True):
        j = lower[hits]
        ds = np.abs(route.s[j] - route.s[i])
        separate = (np.minimum(ds, route.L - ds) > 100.0) & (route.z[i] - route.z[j] > 3.0)
        for k in j[separate]:
            d = float(np.linalg.norm(xy[i] - xy[k]))
            if d < best_dist:
                best_dist, crossing = d, float(route.s[k])
    return crossing


def chase_height(route: Route, camera_s: float, crossing: float | None) -> float:
    if crossing is None:
        return 10.0
    distance = abs((camera_s - crossing + route.L / 2) % route.L - route.L / 2)
    f = float(np.clip((distance - 25.0) / 50.0, 0, 1))
    return 2.8 + 7.2 * f * f * (3 - 2 * f)


def build_terrain(
    dem, rgb, oe0, on1, ocell, centre_pts, untextured=0, ground_routes=(), track_doc=None
):
    """The 3D ground within :data:`GROUND_REACH` of the lines, on a
    :data:`GROUND_BLOCK` grid in the photo's mean colour, shaded.
    With a track document, join the grid to the surveyed road and pit rings.
    """
    from scipy.spatial import cKDTree

    cell = GROUND_BLOCK
    k = int(round(cell / dem.cell))
    a = dem.values
    r, c = a.shape[0] // k, a.shape[1] // k
    ko = int(round(cell / ocell))
    r0 = int(round((on1 - dem.north1) / ocell))
    c0 = int(round((dem.east0 - oe0) / ocell))
    bi0, bj0 = max(0, -(r0 // ko)), max(0, -(c0 // ko))
    bi1, bj1 = min(r, (rgb.shape[0] - r0) // ko), min(c, (rgb.shape[1] - c0) // ko)
    col = np.empty((r, c, 3))
    col[:] = untextured
    if bi1 > bi0 and bj1 > bj0:
        o = np.asarray(rgb[r0 + bi0 * ko : r0 + bi1 * ko, c0 + bj0 * ko : c0 + bj1 * ko])
        col[bi0:bi1, bj0:bj1] = (
            o.astype(np.float32).reshape(bi1 - bi0, ko, bj1 - bj0, ko, 3).mean(axis=(1, 3))
        )
    if track_doc is not None:
        # Join steep hillsides to the surveyed road/kerb rings, as in the
        # packaged 3D terrain. Capping coarse grid vertices still allows
        # triangles between them to rise through the asphalt.
        mesh = smap3d.build_terrain(track_doc, dem, grid_m=cell, crop_m=GROUND_REACH)
        track = track3d_from_dict(track_doc)
        meta = json.loads(bytes(mesh["meta"]))
        lat, lon = track.to_latlon(mesh["x"] / meta["xy_scale"], mesh["y"] / meta["xy_scale"])
        east, north = sv.latlon_to_jpc(lat, lon, smap.circuit(track.layout_id).plane)
        vertices = np.c_[east, north, meta["z_base_m"] + mesh["z"] / meta["z_scale"]]
        # The depth renderer accepts quads; a repeat of the last vertex
        # renders a single triangle with the same shading and depth test.
        v = vertices[mesh["tri"][:, [0, 1, 2, 2]]]
        mid = v[:, :3].mean(axis=1)
        ci = np.clip(((mid[:, 0] - dem.east0) / cell).astype(int), 0, c - 1)
        ri = np.clip(((dem.north1 - mid[:, 1]) / cell).astype(int), 0, r - 1)
        colr = col[ri, ci]
    else:
        with warnings.catch_warnings():  # a block with no height is NaN
            warnings.simplefilter("ignore", RuntimeWarning)
            zz = np.nanmean(a[: r * k, : c * k].reshape(r, k, c, k), axis=(1, 3))
        EE, NN = np.meshgrid(
            dem.east0 + (np.arange(c) + 0.5) * cell, dem.north1 - (np.arange(r) + 0.5) * cell
        )
        if ground_routes:
            zz = ground_under_roads(EE, NN, zz, ground_routes)
        ii, jj = np.meshgrid(np.arange(r - 1), np.arange(c - 1), indexing="ij")
        i, j = ii.ravel(), jj.ravel()
        v = np.stack(
            [
                np.stack([EE[a_, b_], NN[a_, b_], zz[a_, b_]], 1)
                for a_, b_ in ((i, j), (i, j + 1), (i + 1, j + 1), (i + 1, j))
            ],
            1,
        )
        ok = np.all(np.isfinite(v), axis=(1, 2))
        d, _ = cKDTree(centre_pts).query(v[:, :, :2].mean(1))
        ok &= d < GROUND_REACH
        v = v[ok]
        colr = (col[i, j] + col[i, j + 1] + col[i + 1, j + 1] + col[i + 1, j])[ok] / 4
    nrm = np.cross(v[:, 1] - v[:, 0], v[:, 3] - v[:, 0])
    nrm /= np.linalg.norm(nrm, axis=1, keepdims=True)
    nrm *= np.sign(nrm[:, 2:3])
    sun = np.array([-0.5, 0.4, 0.75])
    sun /= np.linalg.norm(sun)
    shade = 0.8 + 0.35 * (nrm @ sun - 0.75)
    return v, np.clip(colr * shade[:, None] * 0.95, 0, 255).astype(np.uint8)


def setup(
    layout: str,
    rebuild: bool = False,
    rasters: bool = True,
    *,
    miyagi: bool = False,
    source: str | None = None,
) -> None:
    """Read the tables (and, with ``rasters``, the photo and the ground) into :data:`S`."""
    source = selected_source(layout, source, miyagi)
    c = smap.circuit(layout)
    table_path = smap.default_table_path(c)
    t = sv.read_table(table_path)
    p = smap.read_pit(table_path)
    S.layout, S.circuit, S.imagery = layout, c, IMAGERY[layout]
    S.photo_source = source
    if layout == "sugo" and source == "aligned":
        S.imagery = replace(S.imagery, photo="Miyagi 2023 (aligned)")
    S.t, S.p = t, p
    S.track, S.pit = Route(t, True), Route(p, False) if p is not None else None
    S.traits = table_traits(t, p)
    S.depth_scene = S.imagery.depth_scene
    S.lower_crossing = lower_crossing_station(S.track) if S.depth_scene else None
    S.direction = (
        "figure eight" if S.lower_crossing is not None else lap_direction(t["x_m"], t["y_m"])
    )
    S.pit_seed = (c.pit_seed or smap.pit_seed_of(table_path)) if p is not None else None
    S.approximate_gate = layout in GSI_PHOTO_LAYOUTS
    S.show_paint_surface = not c.photo_kerbs
    if not rasters:
        return
    root = WORK / smap3d.terrain_cache(layout)
    xs, ys = route_coordinates(t, p)
    layer = None
    key = None
    if source is not None:
        key, layer = load_selected_photo(layout, root, table_path, xs, ys, source)
        S.photo_source = key
        photo = layer.raster
        S.rgb, S.oe0, S.on1, S.ocell = photo.rgb, photo.bounds[0], photo.bounds[3], photo.cell
        label = "Miyagi 2023 (aligned)" if layout == "sugo" and key == "aligned" else layer.label
        S.imagery = replace(S.imagery, photo=label)
    else:
        header = [
            r for r in table_path.read_text(encoding="utf-8").splitlines() if r.startswith("#")
        ]
        move = sv.photo_move(header) or (0.0, 0.0)
        S.rgb, S.oe0, S.on1, S.ocell = load_photo(layout, root, rebuild, move)
    S.dem, S.right, (S.i_lo, S.i_hi, S.i_gamma) = load_ground(
        layout, root, S.oe0, S.on1, xs, ys, rebuild
    )
    S.polys, S.Q, S.QC, S.lines3d, S.kerb_overlays = build_scene(t, p, c.sf_s_m, S.approximate_gate)
    S.Qc = S.Q.mean(1)
    untextured = C_FAR if layout in GSI_PHOTO_LAYOUTS or layer is not None else 0
    track_doc = (
        smap3d.build_track3d(t, pit=p, circuit=c, tolerance_m=0.0)
        if layout in JOINED_TERRAIN_LAYOUTS
        else None
    )
    S.TV, S.TC = build_terrain(
        S.dem,
        S.rgb,
        S.oe0,
        S.on1,
        S.ocell,
        np.c_[xs, ys],
        untextured,
        ground_routes=(t, p) if S.depth_scene and track_doc is None else (),
        track_doc=track_doc,
    )
    S.TVc = S.TV.mean(1)
    if S.depth_scene:
        # Compile once before fork so the encoder workers inherit both kernels.
        rgb, depth = np.zeros((1, 1, 3), np.uint8), np.zeros((1, 1), np.float32)
        colours = np.empty((0, 3), np.uint8)
        indices = np.empty(0, np.int64)
        depth_quads(rgb, depth, np.empty((0, 4, 3)), colours, np.empty(0, bool), 1.0)
        depth_segments(rgb, depth, np.empty((0, 3)), indices, indices, colours, indices)
    S.f_small, S.f_leg = font(15), font(14)
    S.f_mono, S.f_title = font(17, mono=True), font(20, bold=True)
    S.closing = S.circuit.attribution + smap.pit_seed_sentence(S.pit_seed, "video")
    if S.lower_crossing is not None:
        limits = (
            "The photo traces the kerb extents. Elsewhere limits use the nominal paint allowance."
            if S.traits.photo_kerbs
            else "Display limits use the nominal paint allowance."
        )
        S.closing += (
            "\nThe figure-eight decks use fitted GPS elevations on the raised spans and "
            f"interpolated bank. Ground heights use DEM5A. {limits} The B2 timing gate is approximate."
        )
    elif layout == "motegi_full" and any_set(t, "height_interpolated"):
        S.closing += (
            "\nHeight and bank at the two oval underpasses are fitted from the adjoining road. "
            "The 3D map follows the road course and pit lane. The aerial imagery shows the oval."
        )
    elif any_set(t, "height_interpolated"):
        S.closing += "\nFlagged heights and bank are fitted from the adjoining road."
    credit = c.credit_3d
    if layout == "sugo" and key == "aligned":
        credit = credit.replace("kerb widths:", "orthophoto & kerb widths:")
        S.closing += (
            "\nThe 20 cm Miyagi 2023 orthophoto is locally aligned to the GSI July 2022 aerial "
            "imagery for the video panels and terrain colours. The survey geometry stays in the GSI frame."
        )
    elif layer is not None:
        credit += f"; photo: {layer.label}"
        S.closing += f"\nVideo photo: {layer.label}. {layer.credit}"
    S.f_credit = text_font(15, credit, "credit (credit_3d)")
    S.f_card = text_font(20, S.closing, "attribution")
    S.f_card_title = text_font(30, S.closing, "attribution")
    S.credit = wrap(credit.replace("; ", ";  "), S.f_credit, V3_W - 16)
    S.mm_box = (632, 772, 952, 1072)
    x0, y0, x1, y1 = S.mm_box
    sc = min((x1 - x0 - 20) / np.ptp(xs), (y1 - y0 - 20) / np.ptp(ys))
    S.mm = (sc, xs.min(), ys.max(), x0 + 10 + ((x1 - x0 - 20) - sc * np.ptp(xs)) / 2, y0 + 10)
    S.base = static_layer()


def mm_xy(x, y):
    sc, xm, ym, ox, oy = S.mm
    return ox + (x - xm) * sc, oy + (ym - y) * sc


def static_layer():
    img = Image.new("RGB", (W, H), C_BG)
    d = ImageDraw.Draw(img)
    im = S.imagery
    if im.intensity:
        right, sub = "LiDAR intensity 0.5 m", "same window"
    else:
        right = f"Shaded relief, {im.ground}"
        sub = "same window · light from NW · black = missing height"
    d.text(
        (PANELS[0][0] + 6, 2),
        f"{im.photo} {S.ocell:g} m",
        font=S.f_small,
        fill=(230, 230, 230),
    )
    d.text(
        (PANELS[0][0] + 6, 19),
        "heading up (travel ↑, left on the left); 60 m across x 104 m along; "
        "yellow ticks = current station",
        font=font(12),
        fill=(170, 170, 170),
    )
    d.text((PANELS[1][0] + 6, 2), right, font=S.f_small, fill=(230, 230, 230))
    d.text((PANELS[1][0] + 6, 19), sub, font=font(12), fill=(170, 170, 170))
    t, p = S.t, S.p
    x0, y0, _, _ = S.mm_box
    d.rectangle(S.mm_box, outline=(70, 70, 70))
    xs, ys = mm_xy(np.r_[t["x_m"], t["x_m"][:1]], np.r_[t["y_m"], t["y_m"][:1]])
    d.line(list(zip(xs, ys)), fill=(200, 200, 200), width=2)
    if p is not None:
        xs, ys = mm_xy(p["x_m"], p["y_m"])
        d.line(list(zip(xs, ys)), fill=(110, 140, 200), width=1)
    d.text((x0 + 6, y0 + 4), "N↑", font=S.f_small, fill=(180, 180, 180))
    for s0 in range(0, int(S.track.L), 500):
        q = S.track.at(float(s0))
        mx, my = mm_xy(q[0], q[1])
        d.ellipse((mx - 2, my - 2, mx + 2, my + 2), fill=(150, 150, 150))
        gate = "B2 gate" if S.circuit.sf_label.startswith("B2 timing") else "S/F"
        if S.layout == "autopolis":
            gate = "Finish"
        d.text((mx + 4, my - 7), f"{s0}" if s0 else gate, font=font(11), fill=(150, 150, 150))
    legend(d)
    return img


def legend_items():
    """The legend's lines and 3D surfaces: only what the tables have."""
    T = S.traits
    edge_label = "asphalt edge (photo trace)" if T.weak else "asphalt edge (measured)"
    items = [
        (C_EDGE, False, edge_label),
        (C_BRIDGED, False, "edge bridged (interpolated)"),
    ]
    if T.weak:
        items.append((C_WEAK, False, "edge weak or straight-fitted"))
    if T.uncertain:
        items.append((C_UNCERTAIN, False, "edge uncertain (*_uncertain_m)"))
    if not S.show_paint_surface:
        paint = f"display limit ({T.paint_m:.2f} m allowance)"
    else:
        paint = "limit: paint outer side" + (
            "" if T.paint_measured else f" ({T.paint_m:.2f} m assumed)"
        )
    names = {
        "paint": paint,
        "kerb": "kerb outer side (photo trace)",
        "island": "limit: island (dashed: island outer)",
        "merge": "limit: merge area (opening)",
        "mouth": "limit: mouth taper",
    }
    for k in ("paint", "kerb", "island", "merge", "mouth"):
        if k in T.limit_types:
            items.append((C_LIMIT[k], k not in T.solid_limits, names[k]))
    items.append(((200, 200, 200), True, "any limit dashed = limit_assumed"))
    if T.blend:
        items.append((C_BLEND, False, "pit blend line"))
    items += [
        (C_REF, True, "reference line (fitted)"),
        (C_CENTRE, False, "estimated centre line" if S.depth_scene else "measured centre line"),
    ]
    if T.pit_lane_line:
        items.append((C_PITLINE, True, "pit fast/working lane line"))
    if S.approximate_gate:
        items.append((C_GATE, True, S.circuit.sf_label))
        if T.pit_lines:
            items.append((C_ACROSS, False, "pit lane cross-line"))
    else:
        items.append(
            (C_ACROSS, False, "line across (lap line; pit lane's)" if T.pit_lines else "lap line")
        )
    sw = [(C_ASPHALT, "asphalt")]
    if T.blend:
        sw.append((C_MERGE, "merge area"))
    if S.pit is not None:
        sw.append((C_PIT, "pit lane"))
    if S.show_paint_surface and T.paint_m > 0.01:
        sw.append(
            (C_PAINT, "paint") if T.paint_measured else (C_PAINT_ASSUMED, "line (width assumed)")
        )
    if T.kerb_kinds:
        sw += [(C_KERB_RAISED, "kerb raised"), (C_KERB_FLAT, "kerb flat")]
    if T.photo_kerbs and not S.show_paint_surface:
        sw.append((C_KERB_RED, "kerb (photo trace)"))
    elif T.kerbs and not T.kerb_kinds:
        sw.append((C_KERB_ANY, "kerb (no height/kind)"))
    if T.islands:
        sw.append((C_ISLAND, "island"))
    sw.append((C_MARK, "current station"))
    return items, sw


def legend_notes() -> list[str]:
    """The legend's notes, wrapped to its width."""
    camera = (
        "camera 25 m behind, 2.8–10 m up"
        if S.lower_crossing is not None
        else "camera 10 m up, 25 m behind"
    )
    note = (
        f"3D 1:1 vertical (no exaggeration); {camera}; ground: "
        f"{S.imagery.ground} on an {GROUND_BLOCK:g} m grid, photo colours. "
        "Sources: the band under the 3D view; the closing card."
    )
    if S.layout in JOINED_TERRAIN_LAYOUTS:
        note += " Terrain joins the road and kerb edges."
    if S.photo_source is not None and S.layout not in GSI_PHOTO_LAYOUTS:
        note += " Blank photo margins and untextured terrain mark unavailable imagery."
    if S.lower_crossing is not None:
        note += " Raised road heights: GPS fit; bank interpolated."
    elif S.layout == "motegi_full" and any_set(S.t, "height_interpolated"):
        note += " Underpass heights and bank fitted from adjoining road."
    elif any_set(S.t, "height_interpolated"):
        note += " Flagged heights and bank fitted from adjoining road."
    if S.traits.photo_kerbs and not S.show_paint_surface:
        note += (
            " Kerbs follow the road plane. Heights are unknown and band spacing is illustrative."
        )
    return wrap(note, font(11), W - 1566 - 6)


def legend(d):
    x, y = 1566, 668
    items, sw = legend_items()
    notes = legend_notes()
    # the tightest rows that fit the legend above the frame's foot
    for row in (17, 16, 15, 14):
        bottom = y + 21 + len(items) * row + 2 + 20 + ((len(sw) + 1) // 2) * (row + 2) + 6
        if bottom + len(notes) * 14 <= H - 2:
            break
    d.text((x, y), "Lines (raster panels; most also in 3D)", font=S.f_small, fill=(230, 230, 230))
    for k, (c, dash, lab) in enumerate(items):
        cy = y + 21 + k * row
        if dash:
            for u in range(0, 28, 8):
                d.line((x + u, cy + 8, x + u + 4, cy + 8), fill=c, width=3)
        else:
            d.line((x, cy + 8, x + 28, cy + 8), fill=c, width=3)
        d.text((x + 36, cy), lab, font=S.f_leg, fill=(215, 215, 215))
    y2 = y + 21 + len(items) * row + 2
    heading = (
        "Surfaces (kerbs also on rasters)"
        if S.traits.photo_kerbs and not S.show_paint_surface
        else "3D surfaces"
    )
    d.text((x, y2), heading, font=S.f_small, fill=(230, 230, 230))
    for k, (c, lab) in enumerate(sw):
        xx = x + (k % 2) * 175
        yy = y2 + 20 + (k // 2) * (row + 2)
        d.rectangle((xx, yy + 1, xx + 16, yy + 15), fill=c, outline=(150, 150, 150))
        if c == C_KERB_RED:
            d.rectangle((xx + 6, yy + 2, xx + 10, yy + 14), fill=C_KERB_WHITE)
        d.text((xx + 22, yy), lab, font=S.f_leg, fill=(215, 215, 215))
    yn = y2 + 20 + ((len(sw) + 1) // 2) * (row + 2) + 6
    for k, nt in enumerate(notes):
        d.text((x, yn + k * 14), nt, font=font(11), fill=(160, 160, 160))


def sample_photo(E, N):
    u = np.clip((E - S.oe0) / S.ocell - 0.5, 0, S.rgb.shape[1] - 1.001)
    v = np.clip((S.on1 - N) / S.ocell - 0.5, 0, S.rgb.shape[0] - 1.001)
    u0, v0 = np.floor(u).astype(np.int64), np.floor(v).astype(np.int64)
    fu = (u - u0)[..., None].astype(np.float32)
    fv = (v - v0)[..., None].astype(np.float32)
    a = S.rgb
    out = (
        a[v0, u0] * (1 - fu) * (1 - fv)
        + a[v0, u0 + 1] * fu * (1 - fv)
        + a[v0 + 1, u0] * (1 - fu) * fv
        + a[v0 + 1, u0 + 1] * fu * fv
    )
    return np.clip(out, 0, 255).astype(np.uint8)


def raster_panels(img, qx, qy, psi):
    for x0, y0, pw, ph, res, src in PANELS:
        E, N = panel_world(qx, qy, psi, pw, ph, res)
        if src == "photo":
            pan = Image.fromarray(sample_photo(E, N)).convert("RGBA")
        else:
            iv = S.right.sample(E.ravel(), N.ravel()).reshape(E.shape)
            g = np.clip((iv - S.i_lo) / (S.i_hi - S.i_lo), 0, 1) ** S.i_gamma
            g = np.where(np.isfinite(g), g * 255, 0).astype(np.uint8)
            pan = Image.fromarray(np.repeat(g[:, :, None], 3, 2)).convert("RGBA")
        over = Image.new("RGBA", (pw, ph), (0, 0, 0, 0))
        d = ImageDraw.Draw(over)
        reach = 0.75 * max(pw, ph) * res
        for quads, colours in S.kerb_overlays:
            near = (np.abs(quads[:, :, 0] - qx) < reach) & (np.abs(quads[:, :, 1] - qy) < reach)
            visible = np.any(near, axis=1)
            P = quads[visible]
            px, py = panel_pixels(qx, qy, psi, pw, ph, res, P[:, :, 0], P[:, :, 1])
            for xs, ys, colour in zip(px, py, colours[visible], strict=True):
                d.polygon(list(zip(xs, ys, strict=True)), fill=(*map(int, colour), 145))
        for poly in S.polys:
            P = poly.p
            near = (np.abs(P[:, 0] - qx) < reach) & (np.abs(P[:, 1] - qy) < reach)
            sel = near[poly.a] & near[poly.b]
            if not sel.any():
                continue
            px, py = panel_pixels(qx, qy, psi, pw, ph, res, P[:, 0], P[:, 1])
            for a_, b_ in zip(poly.a[sel], poly.b[sel]):
                c = poly.col[a_]
                d.line(
                    (px[a_], py[a_], px[b_], py[b_]),
                    fill=(int(c[0]), int(c[1]), int(c[2]), LINE_ALPHA),
                    width=poly.width,
                )
        pan = Image.alpha_composite(pan, over)
        d = ImageDraw.Draw(pan)
        row_c = ph - BEHIND_M / res
        for xa, xb in ((0, 16), (pw - 16, pw)):
            d.line((xa, row_c, xb, row_c), fill=C_MARK, width=3)
        d.line((8, ph - 12, 8 + 10 / res, ph - 12), fill=(255, 255, 255), width=3)
        d.text((12, ph - 32), "10 m", font=S.f_leg, fill=(255, 255, 255))
        img.paste(pan.convert("RGB"), (x0, y0))


@njit(cache=True)
def depth_triangle(rgb, depth, p, color, top):
    """Rasterize a projected triangle with reciprocal camera depth at the vertices."""
    height, width = depth.shape
    a, b, c = p
    area = (b[0] - a[0]) * (c[1] - a[1]) - (b[1] - a[1]) * (c[0] - a[0])
    if abs(area) < 1e-8:
        return
    x0, x1 = max(0, math.floor(min(a[0], b[0], c[0]))), min(width, math.ceil(max(a[0], b[0], c[0])))
    y0, y1 = max(0, math.floor(min(a[1], b[1], c[1]))), min(
        height, math.ceil(max(a[1], b[1], c[1]))
    )
    for y in range(y0, y1):
        dy = y + 0.5 - a[1]
        for x in range(x0, x1):
            dx = x + 0.5 - a[0]
            u = (dx * (c[1] - a[1]) - dy * (c[0] - a[0])) / area
            v = ((b[0] - a[0]) * dy - (b[1] - a[1]) * dx) / area
            if u >= -1e-8 and v >= -1e-8 and u + v <= 1 + 1e-8:
                inv_z = a[2] + u * (b[2] - a[2]) + v * (c[2] - a[2])
                if inv_z > abs(depth[y, x]):
                    depth[y, x] = inv_z if top else -inv_z
                    rgb[y, x] = color


@njit(cache=True)
def depth_quads(rgb, depth, quads, colours, tops, focal):
    """Clip camera-space quads against the near plane and rasterize both sides."""
    height, width = depth.shape
    projected = np.empty((6, 3))
    for i, quad in enumerate(quads):
        n = 0
        for j in range(4):
            a, b = quad[j - 1], quad[j]
            a_in, b_in = a[2] >= NEAR_Z, b[2] >= NEAR_Z
            if a_in != b_in:
                w = (NEAR_Z - a[2]) / (b[2] - a[2])
                x = a[0] + w * (b[0] - a[0])
                y = a[1] + w * (b[1] - a[1])
                projected[n, 0] = width / 2 + focal * x / NEAR_Z
                projected[n, 1] = height / 2 - focal * y / NEAR_Z
                projected[n, 2] = 1 / NEAR_Z
                n += 1
            if b_in:
                projected[n, 0] = width / 2 + focal * b[0] / b[2]
                projected[n, 1] = height / 2 - focal * b[1] / b[2]
                projected[n, 2] = 1 / b[2]
                n += 1
        # Fan triangulation retains the original diagonal for unclipped quads.
        for j in range(1, n - 1):
            triangle = np.stack((projected[0], projected[j], projected[j + 1]))
            depth_triangle(rgb, depth, triangle, colours[i], tops[i])


@njit(cache=True)
def depth_segments(rgb, depth, points, starts, ends, colours, widths):
    """Draw surveyed overlays only where the underlying surface is visible."""
    height, width = depth.shape
    for i, j, color, line_width in zip(starts, ends, colours, widths):
        a, b = points[i], points[j]
        dx, dy = b[0] - a[0], b[1] - a[1]
        length2 = dx * dx + dy * dy
        if length2 == 0:
            continue
        radius = line_width / 2
        x0 = max(0, math.floor(min(a[0], b[0]) - radius))
        x1 = min(width, math.ceil(max(a[0], b[0]) + radius))
        y0 = max(0, math.floor(min(a[1], b[1]) - radius))
        y1 = min(height, math.ceil(max(a[1], b[1]) + radius))
        for y in range(y0, y1):
            py = y + 0.5 - a[1]
            for x in range(x0, x1):
                px = x + 0.5 - a[0]
                t = min(1.0, max(0.0, (px * dx + py * dy) / length2))
                inv_z = a[2] + t * (b[2] - a[2])
                # Add a bias on top and require clearance under a deck.
                surface = depth[y, x]
                bias = 0.08 * inv_z**2
                visible = inv_z + (bias if surface >= 0 else -bias) >= abs(surface)
                if (px - t * dx) ** 2 + (py - t * dy) ** 2 <= radius**2 and visible:
                    rgb[y, x] = color


def render_3d(route, s):
    Wss, Hss = V3_W * SS, V3_H * SS
    img = Image.new("RGB", (Wss, Hss), C_SKY_LOW)
    d = ImageDraw.Draw(img)
    camera_s = s - 25.0
    height = chase_height(route, camera_s, S.lower_crossing if route is S.track else None)
    cam = route.at(camera_s) + np.array([0, 0, height])
    f = route.at(s + 30.0) - cam
    f /= np.linalg.norm(f)
    r = np.cross(f, [0, 0, 1.0])
    r /= np.linalg.norm(r)
    u = np.cross(r, f)
    F = (Wss / 2) / math.tan(math.radians(70) / 2)
    cx, cy = Wss / 2, Hss / 2
    fh = np.array([f[0], f[1], 0.0])
    fh /= np.linalg.norm(fh)
    yh = cy - F * (fh @ u) / (fh @ f)
    for k in range(0, int(max(0, min(Hss, yh))), 8):
        w = k / max(1, yh)
        d.rectangle(
            (0, k, Wss, k + 8),
            fill=tuple(int(C_SKY_TOP[i] * (1 - w) + C_SKY_LOW[i] * w) for i in range(3)),
        )
    d.rectangle((0, max(0, yh), Wss, Hss), fill=C_FAR)

    def project(V):
        rel = V - cam
        zc = rel @ f
        return (
            cx + F * (rel @ r) / np.maximum(zc, 1e-6),
            cy - F * (rel @ u) / np.maximum(zc, 1e-6),
            zc,
        )

    depth = np.zeros((Hss, Wss), dtype=np.float32) if S.depth_scene else None
    rgb = np.array(img) if depth is not None else None

    def draw_quads(V, C, Vc, reach):
        dist = np.linalg.norm(Vc - cam, axis=1)
        sel = np.flatnonzero(dist < reach)
        if not len(sel):
            return
        if depth is not None:
            vertices = V[sel]
            rel = vertices - cam
            coords = np.stack((rel @ r, rel @ u, rel @ f), axis=-1)
            normal = np.cross(vertices[:, 1] - vertices[:, 0], vertices[:, 3] - vertices[:, 0])
            tops = (np.sum((cam - Vc[sel]) * normal, axis=1) * normal[:, 2]) >= 0
            w = np.clip((dist[sel] - 250.0) / 900.0, 0, 0.75)[:, None]
            colour = C[sel].astype(float) * np.where(tops, 1.0, 0.65)[:, None]
            cols = (colour * (1 - w) + np.array(C_SKY_LOW) * w).astype(np.uint8)
            depth_quads(rgb, depth, coords, cols, tops, F)
            return
        px, py, zc = project(V[sel])
        ok = np.all(zc > 0.8, axis=1)
        ok &= (
            (px.max(1) > -50) & (px.min(1) < Wss + 50) & (py.max(1) > -50) & (py.min(1) < Hss + 50)
        )
        sel2 = np.flatnonzero(ok)
        order = sel2[np.argsort(-zc[sel2].mean(1))]
        w = np.clip((dist[sel[order]] - 250.0) / 900.0, 0, 0.75)[:, None]
        cols = (C[sel[order]].astype(float) * (1 - w) + np.array(C_SKY_LOW) * w).astype(np.uint8)
        for k, q in enumerate(order):
            d.polygon([(px[q, m], py[q, m]) for m in range(4)], fill=tuple(int(v) for v in cols[k]))

    draw_quads(S.TV, S.TC, S.TVc, 1300.0)
    draw_quads(S.Q, S.QC, S.Qc, 900.0)
    for poly in S.lines3d:
        P = poly.p
        dist = np.linalg.norm(P - cam, axis=1)
        px, py, zc = project(P)
        ok = (zc > 0.8) & (dist < 600)
        if depth is not None:
            ok &= ~poly.raised | (cam[2] >= P[:, 2])
        sel = ok[poly.a] & ok[poly.b]
        a_, b_ = poly.a[sel], poly.b[sel]
        keep = (dist[a_] <= 150) | (a_ % 3 == 0)
        if depth is not None:
            a, b = a_[keep], b_[keep]
            widths = np.full(len(a), 2) if poly.dot else np.where(dist[a] < 120, 3, 2)
            depth_segments(
                rgb,
                depth,
                np.column_stack((px, py, 1 / np.maximum(zc, NEAR_Z))),
                a,
                b,
                poly.col[a],
                widths,
            )
            continue
        for i, j in zip(a_[keep], b_[keep]):
            w = 2 if poly.dot else (3 if dist[i] < 120 else 2)
            d.line((px[i], py[i], px[j], py[j]), fill=tuple(int(v) for v in poly.col[i]), width=w)
    c = route.c
    lm = route.lerp(column(c, "left_m"), s) + 1.0
    rm = route.lerp(column(c, "right_m"), s) + 1.0
    hd = route.angle(route.hd, s)
    pnt = route.at(s)
    nrm = np.array([-math.sin(hd), math.cos(hd), 0.0])
    tb = math.tan(route.lerp(column(c, "bank_rad"), s))
    A = pnt + nrm * lm + np.array([0, 0, tb * lm])
    B = pnt - nrm * rm - np.array([0, 0, tb * rm])
    px, py, zc = project(np.stack([A, B]))
    if np.all(zc > 0.8):
        if depth is not None:
            depth_segments(
                rgb,
                depth,
                np.column_stack((px, py, 1 / zc)),
                np.array([0]),
                np.array([1]),
                np.array([C_MARK], np.uint8),
                np.array([5]),
            )
        else:
            d.line((px[0], py[0], px[1], py[1]), fill=C_MARK, width=5)
    if rgb is not None:
        img = Image.fromarray(rgb)
    return img.resize((V3_W, V3_H), Image.Resampling.LANCZOS)


def flags_of(c, k: int, is_pit: bool) -> list[tuple[str, bool]]:
    """The station's flags; a flag no station of the table sets is not shown."""
    if is_pit:
        cand = [
            ("JOIN (edge = track's)", "left_join"),
            ("JOIN (edge = track's)", "right_join"),
            ("PIT WALL left", "left_wall"),
            ("PIT WALL right", "right_wall"),
            ("WORKING LANE", "working_lane"),
            ("COVERED", "covered"),
            ("L BRIDGED", "left_bridged"),
            ("R BRIDGED", "right_bridged"),
            ("L WEAK/FITTED", "left_edge_weak"),
            ("R WEAK/FITTED", "right_edge_weak"),
        ]
        return [
            (lab, float(np.nan_to_num(c[n][k])) > 0) for lab, n in cand if n in c and any_set(c, n)
        ]
    out = []
    for lab, n in (
        ("RAISED (GPS fit)", "raised"),
        (
            (
                "UNDERPASS (height fit)"
                if getattr(S, "layout", None) == "motegi_full"
                else "HEIGHT FIT (interpolated)"
            ),
            "height_interpolated",
        ),
        ("L BRIDGED", "left_bridged"),
        ("R BRIDGED", "right_bridged"),
        ("L WEAK/FITTED", "left_edge_weak"),
        ("R WEAK/FITTED", "right_edge_weak"),
        ("L OPEN (pit blend)", "left_open"),
        ("R OPEN (pit blend)", "right_open"),
        ("L ASSUMED limit", "left_limit_assumed"),
        ("R ASSUMED limit", "right_limit_assumed"),
    ):
        if n in c and any_set(c, n):
            out.append((lab, float(np.nan_to_num(c[n][k])) > 0))
    for side in ("right", "left"):
        if any_finite(c, f"{side}_uncertain_m"):
            un = float(c[f"{side}_uncertain_m"][k])
            on = bool(np.isfinite(un))
            out.append((f"{side[0].upper()} UNCERTAIN" + (f" ±{un:.1f} m" if on else ""), on))
    return out


def hud(img, route, s, is_pit):
    d = ImageDraw.Draw(img)
    c = route.c
    i, j, tt = route.idx(s)
    k = int(i if tt < 0.5 else j)

    def L(name):
        return route.lerp(column(c, name), s)

    x0, y0 = 12, 548
    if is_pit:
        ts = track_s_on_pit(c["track_s_m"], S.track.L, c["s_m"], s)
        title = f"PIT LANE   s = {s:7.1f} m / {route.L:.1f}   (track s {ts:.1f})"
    else:
        title = f"{S.circuit.title.upper()} LAP ({S.direction})   s = {s:7.1f} m / {route.L:.1f}"
    d.text((x0, y0), title, font=S.f_title, fill=(255, 255, 255))
    kap = L("kappa_1_per_m")
    estimated = "raised" in c and float(np.nan_to_num(c["raised"][k])) > 0
    underpass = "height_interpolated" in c and float(np.nan_to_num(c["height_interpolated"][k])) > 0
    slope_label = (
        "est." if estimated else ("raw DEM" if underpass else ("DEM" if S.depth_scene else "meas."))
    )
    if S.layout == "autopolis":
        slope_label = "raw LiDAR" if underpass else "LiDAR"
    rad = (
        f"R {1 / abs(kap):6.0f} m {'right' if kap > 0 else 'left '}"
        if abs(kap) > 1e-4
        else "straight"
    )
    lines = [
        f"elevation z   {L('z_m'):8.2f} m       grade  {100 * L('grade'):+6.2f} %",
        f"bank (fit)    {100 * math.tan(L('bank_rad')):+6.2f} %        "
        f"cross-slope ({slope_label}) {100 * L('cross_slope'):+6.2f} %",
        f"curvature     {kap:+.4f} /m   {rad}",
    ]
    if is_pit:
        lines.append(
            f"width         {L('width_m'):6.2f} m   left {L('left_m'):6.2f}  right {L('right_m'):6.2f}"
        )
    else:
        width = f"width         {L('width_m'):6.2f} m"
        if S.show_paint_surface:
            width += f"   between lines {L('width_lines_m'):6.2f} m"
        lines.append(width)
        for side in ("left", "right"):
            limit_kind = text(c[f"{side}_limit_type"][k])
            typ = f" {limit_kind:6s}" if S.show_paint_surface or limit_kind == "kerb" else ""
            ass = " ASSUMED" if float(np.nan_to_num(c[f"{side}_limit_assumed"][k])) > 0 else ""
            kk = text(c[f"{side}_kerb_kind"][k])
            km = float(c[f"{side}_kerb_m"][k])
            kerb = ""
            if kk:
                kerb = f"  kerb {kk}"
                mid, top = float(c[f"{side}_kerb_mid_m"][k]), float(c[f"{side}_kerb_top_m"][k])
                if np.isfinite(mid):
                    kerb += f" mid {100 * mid:+.1f} top {100 * top:+.1f} cm"
            elif np.isfinite(km) and (S.show_paint_surface or limit_kind != "kerb"):
                kerb = f"  kerb to {km:5.2f} m"
            lines.append(
                f"{side.upper():5s} edge {float(c[f'{side}_m'][k]):5.2f}  limit{typ} "
                f"{float(c[f'{side}_limit_m'][k]):5.2f} m{ass}{kerb}"
            )
    for n, ln in enumerate(lines):
        d.text((x0, y0 + 32 + 24 * n), ln, font=S.f_mono, fill=(225, 225, 225))
    fx, fy = x0, 742
    for lab, on in flags_of(c, k, is_pit):
        w = int(d.textlength(lab, font=S.f_small)) + 14
        if fx + w > 620:
            fx, fy = x0, fy + 30
        d.rectangle(
            (fx, fy, fx + w, fy + 24),
            fill=(200, 40, 40) if on else (45, 47, 52),
            outline=(90, 90, 90),
        )
        d.text(
            (fx + 7, fy + 3), lab, font=S.f_small, fill=(255, 255, 255) if on else (120, 120, 120)
        )
        fx += w + 6
    q = route.at(s)
    mx, my = mm_xy(q[0], q[1])
    d.ellipse((mx - 6, my - 6, mx + 6, my + 6), fill=(255, 60, 60), outline=(255, 255, 255))
    px0, py0, px1, py1 = 12, 812, 620, 1072
    d.rectangle((px0, py0, px1, py1), outline=(70, 70, 70))
    z, zs = column(c, "z_m"), column(c, "s_m")
    zl, zh = z.min() - 1, z.max() + 1
    X = px0 + (zs / route.L) * (px1 - px0)
    Y = py1 - 26 - (z - zl) / (zh - zl) * (py1 - py0 - 34)
    d.line(list(zip(X[::4], Y[::4])), fill=(160, 200, 160), width=2)
    xs = px0 + (s / route.L) * (px1 - px0)
    d.line((xs, py0, xs, py1), fill=(255, 60, 60), width=2)
    d.text(
        (px0 + 6, py1 - 20),
        f"elevation over s ({zl + 1:.0f}-{zh - 1:.0f} m)",
        font=S.f_leg,
        fill=(160, 160, 160),
    )


def pit_card_text() -> str:
    ts = column(S.p, "track_s_m")
    fin = ts[np.isfinite(ts)]
    return f"entry (track s {fin[0]:.0f}) → exit (track s {fin[-1]:.0f})"


def closing_card():
    img = Image.new("RGB", (W, H), C_BG)
    d = ImageDraw.Draw(img)
    d.text((160, 110), "Sources", font=S.f_card_title, fill=(235, 235, 235))
    y = 170
    for paragraph in S.closing.splitlines():
        for ln in wrap(paragraph, S.f_card, W - 320):
            d.text((160, y), ln, font=S.f_card, fill=(235, 235, 235))
            y += 32
    return img


def render_frame(spec: tuple[str, float]) -> Any:
    kind, s = spec
    if kind == "closing":
        return closing_card()
    route = S.track if kind == "track" else S.pit
    if route is None:
        raise SystemExit(f"{S.layout} has no surveyed pit lane; use track:S or closing.")
    img = S.base.copy()
    img.paste(render_3d(route, s), (0, 0))
    d = ImageDraw.Draw(img, "RGBA")
    d.rectangle((0, V3_H - 4 - 20 * len(S.credit), V3_W, V3_H), fill=(0, 0, 0, 170))
    for k, ln in enumerate(S.credit):
        d.text((8, V3_H - 2 - 20 * (len(S.credit) - k)), ln, font=S.f_credit, fill=(235, 235, 235))
    q = route.at(s)
    raster_panels(img, q[0], q[1], route.angle(route.hs, s))
    hud(img, route, s, kind != "track")
    if kind == "card":
        d = ImageDraw.Draw(img, "RGBA")
        d.rectangle((120, 200, 840, 330), fill=(0, 0, 0, 190))
        d.text((150, 215), "PIT LANE", font=font(44, bold=True), fill=(255, 255, 255))
        d.text((150, 275), pit_card_text(), font=font(22), fill=(230, 230, 230))
    return img


def render_bytes(spec: tuple[str, float]) -> bytes:
    data: bytes = render_frame(spec).tobytes()
    return data


def parse_at(arg: str) -> list[tuple[str, float]]:
    """``track:260,pit:20,card,closing`` as frame specs."""
    out = []
    for item in filter(None, (v.strip() for v in arg.split(","))):
        kind, _, s = item.partition(":")
        if kind not in ("track", "pit", "card", "closing"):
            raise ValueError(f"{item!r}: a frame is track:S, pit:S, card or closing")
        out.append((kind, float(s) if s else 0.0))
    return out


def ffmpeg_exe() -> str:
    try:
        import imageio_ffmpeg  # type: ignore[import-not-found]
    except ImportError:
        raise SystemExit(
            "The video is encoded by imageio-ffmpeg's ffmpeg, which is not a dependency of the "
            f"project: run it as `{RUN} ...` (or use --at for single frames)."
        ) from None
    return str(imageio_ffmpeg.get_ffmpeg_exe())


def encode(specs, out: Path, crf: int, workers: int, t0: float) -> None:
    ff = ffmpeg_exe()
    out.parent.mkdir(parents=True, exist_ok=True)
    cmd = [
        ff, "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}",
        "-r", str(FPS), "-i", "-", "-c:v", "libx264", "-preset", "medium", "-crf", str(crf),
        "-pix_fmt", "yuv420p", "-threads", "2", "-movflags", "+faststart", str(out),
    ]  # fmt: skip
    proc = subprocess.Popen(cmd, stdin=subprocess.PIPE)
    assert proc.stdin is not None
    with mp.get_context("fork").Pool(workers) as pool:
        for k, buf in enumerate(pool.imap(render_bytes, specs, chunksize=4)):
            proc.stdin.write(buf)
            if k % 300 == 0:
                print(f"{k}/{len(specs)} frames, {time.time() - t0:.0f} s", flush=True)
    proc.stdin.close()
    if proc.wait() != 0:
        raise SystemExit(f"ffmpeg failed ({proc.returncode})")


def main(argv: list[str] | None = None) -> None:
    ap = argparse.ArgumentParser(description=(__doc__ or "").split("\n\n")[0])
    ap.add_argument("layout", choices=sorted(IMAGERY), help="The circuit.")
    ap.add_argument(
        "--out",
        type=Path,
        default=None,
        help="The video (default: workspace/track_map/LAYOUT_flythrough.mp4).",
    )
    ap.add_argument(
        "--at",
        default="",
        help="Write these frames as PNG instead of the video: track:S, pit:S (S in m on the "
        "lap or the lane), card, closing; comma-separated.",
    )
    ap.add_argument(
        "--png-dir", type=Path, default=None, help="Where --at writes (the video's folder)."
    )
    ap.add_argument("--frames", default="", help="Only frames A:B of the video (a test).")
    ap.add_argument("--crf", type=int, default=27, help="x264's quality (higher: smaller).")
    ap.add_argument("--workers", type=int, default=6, help="Processes drawing frames.")
    ap.add_argument(
        "--rebuild-cache", action="store_true", help="Remake the photo and ground caches."
    )
    ap.add_argument(
        "--fetch-photo",
        action="store_true",
        help="Fetch the selected photo across the wider video window; rendering is offline.",
    )
    ap.add_argument(
        "--source",
        help="Photo layer key from survey_previews.py (or default for its first layer). "
        "Omit to use the flythrough's original photo.",
    )
    ap.add_argument(
        "--miyagi",
        action="store_true",
        help="Alias for SUGO --source aligned (the 2023 Miyagi 20 cm photo).",
    )
    args = ap.parse_args(argv)
    try:
        source = selected_source(args.layout, args.source, args.miyagi)
    except ValueError as err:
        ap.error(str(err))
    if args.fetch_photo:
        root = WORK / smap3d.terrain_cache(args.layout)
        if source is None:
            if args.layout not in GSI_PHOTO_LAYOUTS:
                ap.error(
                    "--fetch-photo requires --source or one of "
                    + ", ".join(sorted(GSI_PHOTO_LAYOUTS))
                )
            load_photo(args.layout, root, True, fetch=True)
        else:
            table = smap.default_table_path(args.layout)
            xs, ys = route_coordinates(sv.read_table(table), smap.read_pit(table))
            try:
                load_selected_photo(args.layout, root, table, xs, ys, source, fetch=True)
            except ValueError as err:
                ap.error(str(err))
        return
    suffix = (
        "_miyagi"
        if args.layout == "sugo" and source == "aligned"
        else (f"_{source}" if source is not None else "")
    )
    out = args.out or DEFAULT_OUT_DIR / f"{args.layout}_flythrough{suffix}.mp4"
    t0 = time.time()
    at = parse_at(args.at)
    if not at:
        ffmpeg_exe()  # before the long setup
    try:
        setup(args.layout, rebuild=args.rebuild_cache, source=source)
    except ValueError as err:
        ap.error(str(err))
    print(f"set up in {time.time() - t0:.1f} s: {len(S.TV)} ground quads, {len(S.Q)} road quads")
    if at:
        folder = args.png_dir or out.parent
        folder.mkdir(parents=True, exist_ok=True)
        for kind, s in at:
            f = folder / f"{args.layout}_{kind}_{s:06.0f}.png"
            render_frame((kind, s)).save(f)
            print(f)
        return
    specs = frame_specs(S.track.L, S.pit.L if S.pit is not None else None)
    for part, (a, b) in timeline(specs).items():
        print(f"{part}: {a:.2f}-{b:.2f} s")
    if args.frames:
        a, b = (int(v) for v in args.frames.split(":"))
        specs = specs[a:b]
    encode(specs, out, args.crf, args.workers, t0)
    print(f"wrote {out} ({len(specs)} frames, {time.time() - t0:.0f} s)")


if __name__ == "__main__":
    main()
