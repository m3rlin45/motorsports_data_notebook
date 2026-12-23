"""Crop and resample north-up orthophotos in a common metric projection."""

from __future__ import annotations

import math
from collections.abc import Callable

import numpy as np

from . import survey as sv

Bounds = tuple[float, float, float, float]  # west, south, east, north
Displacement = Callable[[np.ndarray], np.ndarray]


def crop(
    photo: sv.Ortho,
    bounds: Bounds,
    resolution_m: float,
    displacement: Displacement | None = None,
) -> tuple[np.ndarray, Bounds]:
    """Bilinear RGB sampling at pixel centres on the requested north-up grid.

    The optional inverse displacement maps destination east/north pixel centres to
    source coordinates (source = destination + displacement). Out-of-
    coverage samples are black. Work in small strips to limit memory use.
    """
    from scipy.ndimage import map_coordinates

    west, south, east, north = bounds
    if not all(math.isfinite(value) for value in (*bounds, resolution_m)) or not (
        west < east and south < north and resolution_m > 0
    ):
        raise ValueError("Bounds and pixel size must define a positive raster")
    w = max(1, math.ceil((east - west) / resolution_m - 1e-9))
    h = max(1, math.ceil((north - south) / resolution_m - 1e-9))
    actual = (west, north - h * resolution_m, west + w * resolution_m, north)
    x = west + (np.arange(w) + 0.5) * resolution_m
    y = north - (np.arange(h) + 0.5) * resolution_m
    rgb = np.empty((h, w, 3), np.uint8)
    rows = max(1, 32768 // w)
    for r0 in range(0, h, rows):
        r1 = min(r0 + rows, h)
        pe, pn = np.meshgrid(x, y[r0:r1])
        if displacement is not None:
            delta = displacement(np.column_stack((pe.ravel(), pn.ravel())))
            pe += delta[:, 0].reshape(pe.shape)
            pn += delta[:, 1].reshape(pn.shape)
        u = (pe - photo.east0) / photo.cell - 0.5
        v = (photo.north1 - pn) / photo.cell - 0.5
        ph, pw = photo.rgb.shape[:2]
        inside = (u >= -0.5) & (u <= pw - 0.5) & (v >= -0.5) & (v <= ph - 0.5)
        for c in range(3):
            rgb[r0:r1, :, c] = map_coordinates(photo.rgb[..., c], [v, u], order=1, mode="nearest")
        rgb[r0:r1][~inside] = 0
    return rgb, actual


def displacement_grid(predict: Displacement, bounds: Bounds, cell_m: float = 2.0) -> Displacement:
    """Evaluate a fitted inverse field once on an anchored grid and interpolate it."""
    from scipy.ndimage import map_coordinates
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    west, south, east, north = bounds
    if not all(math.isfinite(value) for value in (*bounds, cell_m)) or not (
        west < east and south < north and cell_m > 0
    ):
        raise ValueError("Bounds and cell size must define a positive field grid")
    # Include a complete grid cell at the far edges even when the requested
    # extent isn't an exact multiple of the spacing.
    x = west + np.arange(math.ceil((east - west) / cell_m) + 1) * cell_m
    y = north - np.arange(math.ceil((north - south) / cell_m) + 1) * cell_m
    field = np.empty((len(y), len(x), 2))
    # Bound the intermediate pairwise weight array irrespective of output size.
    rows = max(1, 8192 // len(x))
    with threadpool_limits(limits=1):
        for r0 in range(0, len(y), rows):
            r1 = min(r0 + rows, len(y))
            gx, gy = np.meshgrid(x, y[r0:r1])
            points = np.column_stack((gx.ravel(), gy.ravel()))
            field[r0:r1] = predict(points).reshape(gx.shape + (2,))

    def interpolate(points: np.ndarray) -> np.ndarray:
        u = (points[:, 0] - west) / cell_m
        v = (north - points[:, 1]) / cell_m
        return np.column_stack(
            [map_coordinates(field[..., c], [v, u], order=1, mode="nearest") for c in range(2)]
        )

    return interpolate
