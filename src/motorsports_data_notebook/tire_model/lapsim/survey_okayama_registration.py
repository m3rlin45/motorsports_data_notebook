"""Compare the Okayama iBox survey photo with GSI imagery in the iBox frame.

Both rasters use JGD2011 plane V (EPSG:6673). The shared matcher measures
features in the coarser GSI image first, then swaps the correspondences so
only the GSI image is resampled into the survey's native iBox frame.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
from functools import lru_cache
from pathlib import Path

import numpy as np

from ...tire_etl.paths import repo_root
from . import survey as sv
from . import survey_okayama as so
from . import survey_registration as registration
from . import survey_sodegaura as sd
from .survey_imagery import Bounds, Displacement, crop, displacement_grid
from .survey_path import SurveyTrack

IBOX_ATTRIBUTION = (
    "Okayama Infrastructure Box (おかやまiボックス), Okayama Prefecture (岡山県), "
    "orthophoto; https://i-box.pref.okayama.jp/datasets/251; CC BY 4.0 "
    "(https://creativecommons.org/licenses/by/4.0/); processed."
)
GSI_ATTRIBUTION = (
    "GSI (国土地理院) seamless aerial imagery; "
    "https://maps.gsi.go.jp/development/ichiran.html; processed."
)
# Five native photo sheets cover both surveyed lanes and their comparison windows.
IBOX_SHEETS = ("05ND9734", "05ND9743", "05OD0712", "05OD0714", "05OD0721")
STATION_INTERVAL_M = 5.0
FIELD_CELL_M = 2.0
DEFAULT_CACHE = repo_root() / "workspace/lapsim/okayama_ibox"


@lru_cache(maxsize=1)
def load_ibox_mosaic(cache_dir: Path, *, offline: bool = False) -> sv.Ortho:
    """Read the survey's own iBox photos with their native world files."""
    return so.ortho_mosaic(cache_dir, IBOX_SHEETS, fetch=not offline)


def load_ibox_crop(
    cache_dir: Path,
    bounds: Bounds,
    *,
    resolution_m: float = so.ORTHO_CELL_M,
    offline: bool = False,
) -> tuple[np.ndarray, Bounds]:
    """Native iBox image, RGB and actual bounds (west, south, east, north)."""
    return crop(load_ibox_mosaic(cache_dir, offline=offline), bounds, resolution_m)


def load_gsi_crop(
    cache_dir: Path,
    bounds: Bounds,
    *,
    aligned: bool,
    resolution_m: float = sd.PHOTO_CELL_M,
    offline: bool = False,
) -> tuple[np.ndarray, Bounds]:
    """Raw or iBox-aligned GSI image with the same extent convention."""
    west, south, east, north = bounds
    photo = sd.ortho_mosaic(
        cache_dir,
        np.array([west, east]),
        np.array([south, north]),
        fetch=not offline,
        plane=so.PLANE,
        # Include the neighbouring source pixels when the image is warped.
        margin_m=2.0 if aligned else 0.0,
    )
    displacement = registration_displacement(cache_dir, offline=offline) if aligned else None
    return crop(photo, bounds, resolution_m, displacement)


def _read_tables() -> tuple[dict[str, np.ndarray], dict[str, np.ndarray]]:
    tables = repo_root() / "data/lapsim/survey"
    road = SurveyTrack.load(tables / "okayama_gp.csv").columns
    pit = SurveyTrack.load(tables / "okayama_gp_pit.csv").columns
    return road, pit


@lru_cache(maxsize=1)
def _controls(cache_dir: Path, offline: bool) -> tuple[np.ndarray, Bounds, dict[str, object]]:
    road, pit = _read_tables()
    # GSI's matching mosaic has a 45 m margin around the main road, which
    # also covers the entire pit lane. The fitted frame is inverted to iBox.
    gsi = sd.ortho_mosaic(cache_dir, road["x_m"], road["y_m"], fetch=not offline, plane=so.PLANE)
    ibox = load_ibox_mosaic(cache_dir, offline=offline)
    matches = registration.measure_controls(
        gsi, ibox, road, pit, station_interval_m=STATION_INTERVAL_M
    )
    controls = registration.invert_controls(matches)
    west, east, south, north = gsi.extent()
    bounds = (west, south, east, north)
    archive_hashes: dict[str, str | None] = {}
    for code in IBOX_SHEETS:
        archive = cache_dir / "ortho" / f"{code}.zip"
        if archive.is_file():
            with archive.open("rb") as file:
                archive_hashes[code] = hashlib.file_digest(file, "sha256").hexdigest()
        else:
            archive_hashes[code] = None  # The existing survey supports unpacked-only caches.
    metadata = {
        "gsi_matching_raster_sha256": hashlib.sha256(gsi.rgb).hexdigest(),
        "gsi_matching_extent": bounds,
        "gsi_cell_m": gsi.cell,
        "ibox_reference_raster_sha256": hashlib.sha256(ibox.rgb).hexdigest(),
        "ibox_cell_m": ibox.cell,
        "ibox_sheet_sha256": archive_hashes,
        "candidate_windows_before_exclusions": 3
        * sum(
            len(table["s_m"][:: registration.station_stride(table["s_m"], STATION_INTERVAL_M)])
            for table in (road, pit)
        ),
    }
    return controls, bounds, metadata


@lru_cache(maxsize=1)
def registration_displacement(cache_dir: Path, *, offline: bool = False) -> Displacement:
    """Fit the inverse field used to sample raw GSI pixels in the iBox frame."""
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    controls, _, _ = _controls(cache_dir, offline)
    ibox = load_ibox_mosaic(cache_dir, offline=offline)
    west, east, south, north = ibox.extent()
    with threadpool_limits(limits=1):
        fitted = registration.fit_displacement(controls)
    return displacement_grid(fitted, (west, south, east, north), FIELD_CELL_M)


def registration_report(cache_dir: Path, *, offline: bool = False) -> dict[str, object]:
    """Re-measure the correspondence field and report spatially held-out errors."""
    controls, bounds, metadata = _controls(cache_dir, offline)
    displacement = registration_displacement(cache_dir, offline=offline)
    road, _ = _read_tables()
    end = math.ceil(float(road["s_m"][-1]))
    regions = [
        (f"{start:,}–{min(start + 500, end):,} m", start, min(start + 500, end))
        for start in range(0, end, 500)
    ]
    return {
        **metadata,
        "gsi": GSI_ATTRIBUTION,
        "ibox": IBOX_ATTRIBUTION,
        "crs": "EPSG:6673",
        **registration.registration_report(
            controls,
            displacement,
            bounds,
            cell_m=FIELD_CELL_M,
            road_regions=regions,
            inverse_mapping="source GSI east/north = destination iBox east/north + displacement",
        ),
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache-dir", type=Path, default=DEFAULT_CACHE)
    parser.add_argument("--offline", action="store_true", help="Require the raw photos in cache")
    parser.add_argument(
        "--report", type=Path, help="Write the control and validation report as JSON"
    )
    args = parser.parse_args()
    report = registration_report(args.cache_dir, offline=args.offline)
    content = json.dumps(report, ensure_ascii=False, indent=2, allow_nan=False)
    if args.report is None:
        print(content)
    else:
        args.report.parent.mkdir(parents=True, exist_ok=True)
        args.report.write_text(content + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
