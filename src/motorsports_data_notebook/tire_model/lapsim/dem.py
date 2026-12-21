"""Ground elevation from the GSI elevation tiles (the check of gate B2)."""

from __future__ import annotations

import logging
import math
import urllib.error
import urllib.request
from pathlib import Path

import numpy as np

logger = logging.getLogger(__name__)

GSI_URL = "https://cyberjapandata.gsi.go.jp/xyz/{layer}/{z}/{x}/{y}.txt"
LAYERS: tuple[tuple[str, int], ...] = (("dem5a", 15), ("dem5b", 15), ("dem5c", 15), ("dem", 14))
TILE = 256


def tile_coordinates(lat: np.ndarray, lon: np.ndarray, zoom: int) -> tuple[np.ndarray, np.ndarray]:
    """Fractional web-mercator tile coordinates ``(x, y)`` at ``zoom``."""
    n = 2.0**zoom
    x = (np.asarray(lon, float) + 180.0) / 360.0 * n
    y = (1.0 - np.arcsinh(np.tan(np.radians(np.asarray(lat, float)))) / math.pi) / 2.0 * n
    return x, y


def parse_tile(text: str) -> np.ndarray:
    """A text tile as a 256 × 256 array; ``e`` (no data) becomes NaN."""
    rows = [r for r in text.strip().splitlines() if r]
    out = np.full((TILE, TILE), np.nan)
    for i, row in enumerate(rows[:TILE]):
        vals = row.split(",")[:TILE]
        out[i, : len(vals)] = [np.nan if v.strip() in ("e", "") else float(v) for v in vals]
    return out


class GsiDem:
    """Elevation at points from cached GSI tiles; ``fetch=False`` reads the
    cache only (a tile not in it counts as having no data)."""

    def __init__(self, cache_dir: Path, *, fetch: bool = True, timeout_s: float = 30.0) -> None:
        self.cache_dir = Path(cache_dir)
        self.fetch = fetch
        self.timeout_s = timeout_s
        self._tiles: dict[tuple[str, int, int, int], np.ndarray | None] = {}

    def _path(self, layer: str, z: int, x: int, y: int) -> Path:
        return self.cache_dir / layer / str(z) / str(x) / f"{y}.txt"

    def tile(self, layer: str, z: int, x: int, y: int) -> np.ndarray | None:
        """The tile's values, or None where the layer has no such tile."""
        key = (layer, z, x, y)
        if key in self._tiles:
            return self._tiles[key]
        path = self._path(layer, z, x, y)
        text: str | None = None
        if path.exists():
            text = path.read_text()
        elif self.fetch:
            url = GSI_URL.format(layer=layer, z=z, x=x, y=y)
            try:
                req = urllib.request.Request(url, headers={"User-Agent": "python-urllib"})
                with urllib.request.urlopen(req, timeout=self.timeout_s) as resp:
                    text = resp.read().decode()
            except urllib.error.HTTPError as err:
                if err.code != 404:
                    raise
                text = ""  # the layer has no tile here; remember that
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text)
        arr = parse_tile(text) if text else None
        self._tiles[key] = arr
        return arr

    def _sample(self, layer: str, zoom: int, lat: np.ndarray, lon: np.ndarray) -> np.ndarray:
        x, y = tile_coordinates(lat, lon, zoom)
        out = np.full(len(x), np.nan)
        px, py = x * TILE - 0.5, y * TILE - 0.5
        tx, ty = np.floor(x).astype(int), np.floor(y).astype(int)
        for txi, tyi in {(int(a), int(b)) for a, b in zip(tx, ty)}:
            arr = self.tile(layer, zoom, txi, tyi)
            if arr is None:
                continue
            m = (tx == txi) & (ty == tyi)
            u = np.clip(px[m] - txi * TILE, 0.0, TILE - 1.0)
            v = np.clip(py[m] - tyi * TILE, 0.0, TILE - 1.0)
            u0 = np.minimum(np.floor(u).astype(int), TILE - 2)
            v0 = np.minimum(np.floor(v).astype(int), TILE - 2)
            fu, fv = u - u0, v - v0
            out[m] = (
                arr[v0, u0] * (1 - fu) * (1 - fv)
                + arr[v0, u0 + 1] * fu * (1 - fv)
                + arr[v0 + 1, u0] * (1 - fu) * fv
                + arr[v0 + 1, u0 + 1] * fu * fv
            )
        return out

    def elevation(self, lat: np.ndarray, lon: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
        """``(height_m, layer)`` at each point: bilinear in the first layer
        of :data:`LAYERS` that has data there; NaN and ``""`` where none
        has."""
        lat, lon = np.asarray(lat, float), np.asarray(lon, float)
        height = np.full(lat.shape, np.nan)
        used = np.full(lat.shape, "", dtype=object)
        for layer, zoom in LAYERS:
            todo = ~np.isfinite(height)
            if not todo.any():
                break
            got = self._sample(layer, zoom, lat[todo], lon[todo])
            idx = np.flatnonzero(todo)[np.isfinite(got)]
            height[idx] = got[np.isfinite(got)]
            used[idx] = layer
        return height, used


GSI_PNG_URL = "https://cyberjapandata.gsi.go.jp/xyz/{layer}/{z}/{x}/{y}.png"
PNG_UNIT_M = 0.01
_PNG_NA = 1 << 23


def decode_png_heights(rgb: np.ndarray) -> np.ndarray:
    """Heights (m; NaN where none) from a PNG elevation tile's RGB array."""
    a = np.asarray(rgb, np.int64)
    x = (a[..., 0] << 16) + (a[..., 1] << 8) + a[..., 2]
    h = np.where(x < _PNG_NA, x, x - (1 << 24)).astype(float) * PNG_UNIT_M
    h[x == _PNG_NA] = np.nan
    return h


class GsiPngTiles:
    """One layer of GSI's PNG elevation tiles at one zoom (the 1 m airborne-laser model ``dem1a_png``
    at zoom 17 by default), fetched once into ``<cache_dir>/<layer>/<z>/<x>/<y>.png``; a tile the
    layer does not have is remembered as an empty file. ``fetch=False`` reads the cache only.
    """

    def __init__(
        self,
        cache_dir: Path,
        layer: str = "dem1a_png",
        zoom: int = 17,
        *,
        fetch: bool = True,
        timeout_s: float = 60.0,
        user_agent: str = "python-urllib",
    ) -> None:
        self.cache_dir = Path(cache_dir)
        self.layer = layer
        self.zoom = zoom
        self.fetch = fetch
        self.timeout_s = timeout_s
        self.user_agent = user_agent
        self._tiles: dict[tuple[int, int], np.ndarray | None] = {}

    def path(self, x: int, y: int) -> Path:
        return self.cache_dir / self.layer / str(self.zoom) / str(x) / f"{y}.png"

    def tile(self, x: int, y: int) -> np.ndarray | None:
        """The tile's heights (256 × 256, NaN where none), or None where the
        layer has no such tile."""
        if (x, y) in self._tiles:
            return self._tiles[(x, y)]
        path = self.path(x, y)
        data: bytes | None = None
        if path.exists():
            data = path.read_bytes()
        elif self.fetch:
            url = GSI_PNG_URL.format(layer=self.layer, z=self.zoom, x=x, y=y)
            try:
                req = urllib.request.Request(url, headers={"User-Agent": self.user_agent})
                with urllib.request.urlopen(req, timeout=self.timeout_s) as resp:
                    data = bytes(resp.read())
            except urllib.error.HTTPError as err:
                if err.code != 404:
                    raise
                data = b""
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        arr: np.ndarray | None = None
        if data:
            import io

            from PIL import Image

            arr = decode_png_heights(np.asarray(Image.open(io.BytesIO(data)).convert("RGB")))
        self._tiles[(x, y)] = arr
        return arr

    def elevation(self, lat: np.ndarray, lon: np.ndarray) -> np.ndarray:
        """Bilinear between the pixels' centres; NaN outside the tiles the
        layer has, or next to a pixel with no height."""
        lat, lon = np.asarray(lat, float), np.asarray(lon, float)
        shape = np.broadcast(lat, lon).shape
        x, y = tile_coordinates(lat.ravel(), lon.ravel(), self.zoom)
        px, py = x * TILE - 0.5, y * TILE - 0.5
        i0, j0 = np.floor(px).astype(np.int64), np.floor(py).astype(np.int64)
        fu, fv = px - i0, py - j0
        out = np.zeros(len(px))
        for du, dv, w in ((0, 0, (1 - fu) * (1 - fv)), (1, 0, fu * (1 - fv))) + (
            (0, 1, (1 - fu) * fv),
            (1, 1, fu * fv),
        ):
            out += w * self._pixels(i0 + du, j0 + dv)
        return out.reshape(shape)

    def _pixels(self, gx: np.ndarray, gy: np.ndarray) -> np.ndarray:
        """Heights at global pixel indices (NaN where there is none)."""
        tx, ty = gx // TILE, gy // TILE
        out = np.full(len(gx), np.nan)
        keys = tx * (1 << 31) + ty
        for k in np.unique(keys):
            m = keys == k
            arr = self.tile(int(tx[m][0]), int(ty[m][0]))
            if arr is None:
                continue
            out[m] = arr[gy[m] - ty[m][0] * TILE, gx[m] - tx[m][0] * TILE]
        return out
