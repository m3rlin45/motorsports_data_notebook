"""Fit a visible bright kerb band on any circuit's survey orthophoto."""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
from motorsports_data_notebook.tire_model.lapsim import survey_map3d as smap3d
from motorsports_data_notebook.tire_model.lapsim.survey import Ortho
from motorsports_data_notebook.tire_model.lapsim.survey_kerbs import (
    bright_band_points,
    fit_bright_band_section,
)
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack


def main() -> None:
    from survey_previews import load_photos, limits

    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("layout", choices=sorted(smap.CIRCUITS))
    parser.add_argument("side", choices=["left", "right"])
    parser.add_argument("start", type=float, help="Start station in reference-line metres.")
    parser.add_argument(
        "stop", type=float, help="End station in reference-line metres (exclusive)."
    )
    parser.add_argument(
        "guess", type=float, help="Initial bright band width guess in metres (at least 0.25)."
    )
    parser.add_argument(
        "--section-m", type=float, default=5.0, help="Fit successive sections of this length."
    )
    parser.add_argument(
        "--source",
        default="default",
        help="Photo key from survey_previews (default is the first photo).",
    )
    parser.add_argument(
        "--table", type=Path, help="Survey table (default: the circuit's committed table)."
    )
    parser.add_argument(
        "--cache", type=Path, help="The circuit's photo cache under workspace/lapsim/."
    )
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    if not np.isfinite(args.section_m) or args.section_m <= 0:
        parser.error("--section-m must be positive and finite")
    table = args.table or smap.default_table_path(args.layout)
    track = SurveyTrack.load(table, residuals=False)
    try:
        _, xy = bright_band_points(track, args.side, args.start, args.stop, args.guess)
        bounds = limits(xy, pad=2)
        del xy
        cache = args.cache or root / "workspace/lapsim" / smap3d.terrain_cache(args.layout)
        layers = load_photos(
            args.layout, cache, bounds, offline=args.offline, table=table, source=args.source
        )
    except ValueError as err:
        parser.error(str(err))
    layer = next(iter(layers.values()))
    raster = layer.raster
    photo = Ortho(raster.rgb, raster.bounds[0], raster.bounds[3], raster.cell)
    print(f"{smap.circuit(args.layout).title}, {args.side} edge · {layer.label}")
    print(layer.credit)
    print(
        f"Photo grid spacing {photo.cell:g} m. Offsets outward from the survey edge (m); station ranges in m."
    )
    print(
        "Inspect the visible bright band before accepting widths. Sampling below pixel spacing does not add detail."
    )
    print("from to inner outer width table blur rms_grey contrast_grey flags")
    widths = []
    for start in np.arange(args.start, args.stop, args.section_m):
        stop = min(start + args.section_m, args.stop)
        try:
            fit = fit_bright_band_section(
                track, photo, args.side, float(start), float(stop), args.guess
            )
        except ValueError as err:
            parser.error(str(err))
        flags = []
        if not fit.converged:
            flags.append("unconverged")
        if fit.at_bound:
            flags.append("bound")
        if fit.contrast_grey <= 0:
            flags.append("no-bright-band")
        if fit.width_m < 2 * photo.cell:
            flags.append("under-two-pixels")
        values = " ".join(
            f"{value:.2f}" if np.isfinite(value) else "unknown" for value in fit.values
        )
        print(f"{start:.2f} {stop:.2f} {values} {fit.contrast_grey:.2f} {','.join(flags) or '-'}")
        widths.append(fit.width_m)
    print(
        f"Section median width {np.median(widths):.2f} m; spread {min(widths):.2f}–{max(widths):.2f} m."
    )
    print("Bound-limited, weak-contrast, high-residual and few-pixel fits have uncertain widths.")


if __name__ == "__main__":
    main()
