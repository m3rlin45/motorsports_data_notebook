"""Miyagi's 20 cm orthophotos for comparing the two SUGO photo surveys.

Coordinates and crop extents are (east, north) in JGD2011 plane X, EPSG:6678.
The GSI survey is the fixed reference. Alignment resamples only Miyagi's photo.
"""

from __future__ import annotations

import hashlib
import io
import math
import zipfile
from collections.abc import Callable
from functools import lru_cache
from pathlib import Path

import numpy as np

from . import survey as sv
from . import survey_sugo as ss

MIYAGI_ATTRIBUTION = (
    "Miyagi Prefecture 2023 orthophotos (10QD8841–10QD8844), CC BY 4.0; "
    "https://miyagi.dataeye.jp/resources/1522; "
    "https://creativecommons.org/licenses/by/4.0/; processed."
)
GSI_ATTRIBUTION = (
    "GSI (国土地理院) seamless aerial imagery, July 2022 at SUGO; "
    "https://maps.gsi.go.jp/development/ichiran.html; processed."
)
MIYAGI_INDEX_URL = "https://miyagi.dataeye.jp/resource_download/1522"
# URLs from the publisher's 2023 resource index, 040002_point_cloud_url_photo.csv.
# Pin the downloads so that a changed sheet cannot silently alter registration.
MIYAGI_URL = "https://gic-miyagi.s3.ap-northeast-1.amazonaws.com/2024/photo/04/{code}.zip"
MIYAGI_SHEETS = {
    "10QD8841": "f0ec76197cb4a0d1c24b2598165f2fbdc63310d6b06a7ec417c6b2bf3658044f",
    "10QD8842": "a048b05a82fd05db584bd34cab12fa19abcc23a87047e960c87b678ec302c639",
    "10QD8843": "cc1e126dba3c6a049f6d70558fe261f2bcfbbebefb19f792f542b8a6436a4ead",
    "10QD8844": "cf88232e8f135788b94fb15d94fb758cb4073b3d45b971397e3f148a20ef14be",
}
MIYAGI_CELL_M = 0.2
MIYAGI_BOUNDS = (-6000.0, -207000.0, -4000.0, -205500.0)
MIYAGI_SHAPE = (3750, 5000)

Bounds = tuple[float, float, float, float]
Displacement = Callable[[np.ndarray], np.ndarray]


def _read_sheet(archive: Path, code: str) -> sv.Ortho:
    """Read the TIFF and the world file directly from a published archive."""
    from PIL import Image

    with zipfile.ZipFile(archive) as zf:
        stem = code.lower()
        world = np.fromstring(zf.read(f"{stem}.tfw").decode("ascii"), sep=" ")
        if world.shape != (6,) or not np.allclose(
            world[:4], [MIYAGI_CELL_M, 0, 0, -MIYAGI_CELL_M], atol=1e-9, rtol=0
        ):
            raise ValueError(f"Unexpected world transform in {archive}: {world}")
        with Image.open(io.BytesIO(zf.read(f"{stem}.tif"))) as image:
            rgb = np.asarray(image.convert("RGB"))
    if rgb.shape[:2] != MIYAGI_SHAPE:
        raise ValueError(f"Unexpected TIFF dimensions in {archive}: {rgb.shape[:2]}")
    # A world file specifies the centre of the north-west pixel.
    return sv.Ortho(
        rgb,
        float(world[4] - MIYAGI_CELL_M / 2),
        float(world[5] + MIYAGI_CELL_M / 2),
        MIYAGI_CELL_M,
    )


@lru_cache(maxsize=1)
def load_miyagi_mosaic(cache_dir: Path, *, offline: bool = False) -> sv.Ortho:
    """Native georeferenced mosaic of all four sheets. No image warping here.

    ``cache_dir`` is ``workspace/lapsim/sugo``. The publisher's ZIP files
    are cached under ``miyagi_2023/``; use ``offline=True`` to require them
    locally. Combining the sheets before resampling also permits interpolation
    across the native sheet boundaries.
    """
    west, south, east, north = MIYAGI_BOUNDS
    rows = round((north - south) / MIYAGI_CELL_M)
    cols = round((east - west) / MIYAGI_CELL_M)
    rgb = np.empty((rows, cols, 3), dtype=np.uint8)
    occupied = set()
    for code, digest in MIYAGI_SHEETS.items():
        archive = cache_dir / "miyagi_2023" / f"{code}.zip"
        if not offline:
            sv.download(MIYAGI_URL.format(code=code), archive)
        if not archive.is_file():
            raise FileNotFoundError(f"Missing Miyagi sheet {archive}; retry with downloads enabled")
        with archive.open("rb") as file:
            actual = hashlib.file_digest(file, "sha256").hexdigest()
        if actual != digest:
            raise ValueError(f"SHA-256 mismatch for Miyagi sheet {archive}")
        tile = _read_sheet(archive, code)
        r0 = round((north - tile.north1) / MIYAGI_CELL_M)
        c0 = round((tile.east0 - west) / MIYAGI_CELL_M)
        h, w = tile.rgb.shape[:2]
        # The sheet extent must be one of the four disjoint grid quadrants.
        if (
            not math.isclose(north - r0 * MIYAGI_CELL_M, tile.north1, abs_tol=1e-6, rel_tol=0)
            or not math.isclose(west + c0 * MIYAGI_CELL_M, tile.east0, abs_tol=1e-6, rel_tol=0)
            or r0 not in (0, rows - h)
            or c0 not in (0, cols - w)
            or (r0, c0) in occupied
        ):
            raise ValueError(f"Unexpected sheet position in {archive}: {tile.east0}, {tile.north1}")
        occupied.add((r0, c0))
        rgb[r0 : r0 + h, c0 : c0 + w] = tile.rgb
    return sv.Ortho(rgb, west, north, MIYAGI_CELL_M)


def _crop(
    photo: sv.Ortho,
    bounds: Bounds,
    resolution_m: float,
    displacement: Displacement | None = None,
) -> tuple[np.ndarray, Bounds]:
    """Bilinear RGB sampling at pixel centres on the requested north-up grid.

    The optional inverse displacement maps GSI east/north pixel centres to
    Miyagi source coordinates (source = destination + displacement). Out-of-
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


def load_gsi_crop(
    cache_dir: Path, bounds: Bounds, *, resolution_m: float = 0.5, offline: bool = False
) -> tuple[np.ndarray, Bounds]:
    """Existing GSI survey imagery in the same extent convention as Miyagi.

    The 0.5 m GSI survey raster is the reference; a finer grid interpolates
    it without recovering new detail.
    """
    west, south, east, north = bounds
    photo = ss.ortho_mosaic(
        cache_dir, np.array([west, east]), np.array([south, north]), fetch=not offline, margin_m=0
    )
    return _crop(photo, bounds, resolution_m)


def load_miyagi_crop(
    cache_dir: Path,
    bounds: Bounds,
    *,
    aligned: bool,
    resolution_m: float = MIYAGI_CELL_M,
    offline: bool = False,
) -> tuple[np.ndarray, Bounds]:
    """Read the raw or GSI-aligned Miyagi RGB raster for a comparison panel.

    Bounds are (west, south, east, north). Actual bounds may extend the east
    or south side to complete a pixel. Rows run north to south.
    """
    photo = load_miyagi_mosaic(cache_dir, offline=offline)
    displacement = registration_displacement(cache_dir, offline=offline) if aligned else None
    return _crop(photo, bounds, resolution_m, displacement)


@lru_cache(maxsize=1)
def _controls(cache_dir: Path, offline: bool) -> tuple[np.ndarray, dict[str, object]]:
    from ...tire_etl.paths import repo_root
    from .survey_path import SurveyTrack
    from .survey_sugo_registration import measure_controls

    tables = repo_root() / "data/lapsim/survey"
    road = SurveyTrack.load(tables / "sugo.csv").columns
    pit = SurveyTrack.load(tables / "sugo_pit.csv").columns
    gsi = ss.ortho_mosaic(cache_dir, *ss.seed_line(), fetch=not offline)
    miyagi = load_miyagi_mosaic(cache_dir, offline=offline)
    controls = measure_controls(gsi, miyagi, road, pit)
    if len(controls) == 0:
        raise ValueError("No usable SUGO image correspondences")
    metadata = {
        "gsi_reference_raster_sha256": hashlib.sha256(gsi.rgb).hexdigest(),
        "gsi_reference_extent": [gsi.extent()[i] for i in (0, 2, 1, 3)],
        "gsi_cell_m": gsi.cell,
        "miyagi_cell_m": miyagi.cell,
        "miyagi_sheet_sha256": MIYAGI_SHEETS,
        "candidate_windows_before_exclusions": 3
        * sum(len(table["s_m"][::5]) for table in (road, pit)),
    }
    return controls, metadata


# Evaluate the smooth field on an anchored 2 m grid, then interpolate
# bilinearly. All output crops share the same displacement at a location.
FIELD_CELL_M = 2.0


@lru_cache(maxsize=1)
def registration_displacement(cache_dir: Path, *, offline: bool = False) -> Displacement:
    """Fit from photo correspondences and return an inverse displacement in metres."""
    from scipy.ndimage import map_coordinates
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    from .survey_sugo_registration import fit_displacement

    controls, _ = _controls(cache_dir, offline)
    west, south, east, north = MIYAGI_BOUNDS
    x = np.arange(west, east + FIELD_CELL_M / 2, FIELD_CELL_M)
    y = np.arange(north, south - FIELD_CELL_M / 2, -FIELD_CELL_M)
    field = np.empty((len(y), len(x), 2))
    # Bound the intermediate pairwise weight array irrespective of output size.
    rows = max(1, 8192 // len(x))
    with threadpool_limits(limits=1):
        predict = fit_displacement(controls)
        for r0 in range(0, len(y), rows):
            r1 = min(r0 + rows, len(y))
            gx, gy = np.meshgrid(x, y[r0:r1])
            points = np.column_stack((gx.ravel(), gy.ravel()))
            field[r0:r1] = predict(points).reshape(gx.shape + (2,))

    def interpolate(points: np.ndarray) -> np.ndarray:
        u = (points[:, 0] - west) / FIELD_CELL_M
        v = (north - points[:, 1]) / FIELD_CELL_M
        return np.column_stack(
            [map_coordinates(field[..., c], [v, u], order=1, mode="nearest") for c in range(2)]
        )

    return interpolate


def registration_report(cache_dir: Path, *, offline: bool = False) -> dict[str, object]:
    """Re-measure image controls and assess out-of-sample relative alignment."""
    from .survey_sugo_registration import (
        MATERN_RIDGE,
        MATERN_SCALE_M,
        PRIOR_WEIGHT,
        SIGMA_M,
        assess_controls,
        predict_displacement,
    )

    controls, metadata = _controls(cache_dir, offline)
    report = assess_controls(controls)
    displacement = registration_displacement(cache_dir, offline=offline)
    error = displacement(controls[:, :2]) - predict_displacement(controls[:, :2], controls)
    # Check the local scale and orientation of the inverse warp around the
    # course. A nonpositive determinant would indicate a folded image.
    east, north = ss.seed_line()
    x = np.arange(east.min() - 45.0, east.max() + 45.0, FIELD_CELL_M)
    y = np.arange(north.min() - 45.0, north.max() + 45.0, FIELD_CELL_M)
    gx, gy = np.meshgrid(x, y)
    field = displacement(np.column_stack((gx.ravel(), gy.ravel()))).reshape(gx.shape + (2,))
    dy, dx = np.gradient(field, FIELD_CELL_M, FIELD_CELL_M, axis=(0, 1))
    determinant = (1 + dx[..., 0]) * (1 + dy[..., 1]) - dx[..., 1] * dy[..., 0]
    return {
        **metadata,
        "gsi": GSI_ATTRIBUTION,
        "miyagi": MIYAGI_ATTRIBUTION,
        "crs": "EPSG:6678",
        "method": "Regularized Matérn-3/2 image displacement around the global mean",
        "inverse_mapping": "source Miyagi east/north = destination GSI east/north + displacement",
        "matern_scale_m": MATERN_SCALE_M,
        "matern_ridge": MATERN_RIDGE,
        "gaussian_baseline": {"sigma_m": SIGMA_M, "prior_weight": PRIOR_WEIGHT},
        "field_grid_m": FIELD_CELL_M,
        "field_interpolation_max_error_m": float(np.max(np.linalg.norm(error, axis=1))),
        "field_max_displacement_m": float(np.max(np.linalg.norm(field, axis=2))),
        "field_jacobian_determinant_range": [float(determinant.min()), float(determinant.max())],
        "controls": controls.tolist(),
        "control_columns": [
            "east_m",
            "north_m",
            "de_m",
            "dn_m",
            "pit_flag",
            "station_m",
            "peak_ncc",
            "heading_rad",
        ],
        "assessment": report,
    }


def main() -> None:
    import argparse
    import json

    from ...tire_etl.paths import repo_root

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache-dir", type=Path, default=repo_root() / "workspace/lapsim/sugo")
    parser.add_argument("--offline", action="store_true", help="Require the raw photos in cache")
    parser.add_argument(
        "--report", type=Path, help="Write the control and validation report as JSON"
    )
    args = parser.parse_args()
    report = registration_report(args.cache_dir, offline=args.offline)
    content = json.dumps(report, ensure_ascii=False, indent=2, allow_nan=False)
    if args.report is not None:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(content + "\n", encoding="utf-8")
    else:
        print(content)


if __name__ == "__main__":
    main()
