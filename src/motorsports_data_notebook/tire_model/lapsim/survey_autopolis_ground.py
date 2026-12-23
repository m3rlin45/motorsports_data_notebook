"""Autopolis elevations from the Forestry Agency's 2016 airborne LiDAR.

The Hita survey (森林域における航空レーザ計測業務 IV, table 3.2) flew in
September–October 2016. Sheet 02JD4 has centimetre-rounded ground XYZ
only. There is no intensity, strip ID or timestamp for strip levelling.
Use the heights as supplied in JGD2011 plane II (EPSG:6670).
"""

from __future__ import annotations

import hashlib
import shutil
import subprocess
import urllib.request
from pathlib import Path

import numpy as np

from . import survey_line
from .survey import Raster, Survey

GROUND_CREDIT = (
    "出典：林野庁 (https://www.geospatial.jp/ckan/dataset/h28_kumamoto_earthquake_aerial_laser), "
    "PDL1.0 (https://www.digital.go.jp/resources/open_data/public_data_license_v1.0). "
    "Forestry Agency 2016 LiDAR ground points processed by motorsports_data_notebook."
)

URL = (
    "https://gsic-opendata.s3.ap-northeast-1.amazonaws.com/national-gov/maff/forestry-agency/"
    "forest-data/2016/h28_kumamoto_earthquake_aerial_laser/GD_H28_kumamoto_jishin/"
    "ground_data_02jd4_2025.7z"
)
SHEETS = [f"02jd89{i}_grd.txt" for i in range(1, 5)]
SHA256 = "c66edf625285abd9daf2cbdc219237dcb2d46a363f4e7e6e215265b380231ce1"
# Lap, pit and the map's 150 m terrain margin in plane II.
WEST, EAST, SOUTH, NORTH = -3600, -1600, 3300, 4900
CELL_M = 0.5


def _archive(root: Path, fetch: bool) -> Path:
    path = root / URL.rsplit("/", 1)[1]
    src = path
    if not path.exists():
        if not fetch:
            raise FileNotFoundError(f"Missing Autopolis ground data: {path}")
        root.mkdir(parents=True, exist_ok=True)
        src = path.with_suffix(".part")
        with urllib.request.urlopen(URL, timeout=120) as resp, src.open("wb") as out:
            shutil.copyfileobj(resp, out)
    with src.open("rb") as f:
        if hashlib.file_digest(f, "sha256").hexdigest() != SHA256:
            raise ValueError(f"Unexpected Autopolis ground archive checksum: {src}")
    if src != path:
        src.replace(path)
    return path


def _grid(path: Path) -> tuple[np.ndarray, np.ndarray]:
    """Stream just the four 1:2500 sheets into a north-up raster."""
    import pyarrow.csv as csv
    from scipy.ndimage import gaussian_filter

    exe = shutil.which("7zz") or shutil.which("7z")
    if not exe:
        raise FileNotFoundError("Install 7-Zip (7zz or 7z) to read the Autopolis ground archive")
    shape = int((NORTH - SOUTH) / CELL_M), int((EAST - WEST) / CELL_M)
    counts = np.zeros(shape, dtype=np.uint16)
    sums = np.zeros(shape)
    cmd = [exe, "x", "-so", str(path), *SHEETS]
    with subprocess.Popen(cmd, stdout=subprocess.PIPE) as proc:
        assert proc.stdout is not None
        reader = csv.open_csv(
            proc.stdout,
            read_options=csv.ReadOptions(column_names=["id", "east", "north", "z"]),
            convert_options=csv.ConvertOptions(include_columns=["east", "north", "z"]),
        )
        for batch in reader:
            e, n, z = (a.to_numpy() for a in batch.columns)
            keep = (e >= WEST) & (e < EAST) & (n > SOUTH) & (n <= NORTH)
            row = ((NORTH - n[keep]) / CELL_M).astype(int)
            col = ((e[keep] - WEST) / CELL_M).astype(int)
            np.add.at(counts, (row, col), 1)
            np.add.at(sums, (row, col), z[keep])
        if proc.wait():
            raise subprocess.CalledProcessError(proc.returncode, cmd)

    # Normalised convolution averages actual returns, preserving gaps wider
    # than the kernel. The grid remains usable in cells between scan lines.
    weight = gaussian_filter(counts, 1.0, radius=3, output=float)
    total = gaussian_filter(sums, 1.0, radius=3)
    height = np.divide(total, weight, out=np.full(shape, np.nan), where=weight > 0)
    return height.astype(np.float32), counts


class GroundSurface(Raster):
    """Shared offline cache for track and pit cross-sections and the 3D map."""

    def __init__(self, root: Path, *, fetch: bool = True):
        cache = root / "ground_02jd4_v1.npz"
        if not cache.exists():
            height, counts = _grid(_archive(root, fetch))
            with cache.with_suffix(".tmp").open("wb") as out:
                np.savez(out, height=height, counts=counts)
            cache.with_suffix(".tmp").replace(cache)
        with np.load(cache) as grid:
            super().__init__(grid["height"], WEST, NORTH, CELL_M)


# Ground returns drop to the access roads below the first three spans.
# The fourth, under a bridge, has no ground returns. Radii include the
# partial sections and the raster kernel on both approaches.
CROSSINGS = (
    (-2243, 3673, 13),
    (-2612, 4074, 12),
    (-2885, 4038, 12),
    (-2956, 4265, 8),
)


def fit_track_profile(result: Survey) -> None:
    """Fit through the four gaps, retaining the original ground sections."""
    c = result.columns
    hidden = np.zeros(len(c["s_m"]), bool)
    for east, north, radius in CROSSINGS:
        hidden |= np.hypot(c["x_m"] - east, c["y_m"] - north) <= radius
    z = c["z_section_m"]
    slope = c["cross_slope"]
    if not np.isfinite(z[~hidden]).all() or not np.isfinite(slope[~hidden]).all():
        raise ValueError("Missing Autopolis ground sections outside the four crossings")
    prof = survey_line.fit_profile(z, slope, c["s_m"][1], closed=True, weights=~hidden)
    c.update(
        z_m=prof.z,
        height_interpolated=hidden.astype(int),
        grade=prof.grade,
        kappa_v_1_per_m=prof.kappa_v,
        bank_rad=prof.bank,
        twist_rad_per_m=prof.twist,
    )
    result.meta["line"]["z_section_rms_m"] = float(
        np.sqrt(np.mean((z[~hidden] - prof.z[~hidden]) ** 2))
    )
