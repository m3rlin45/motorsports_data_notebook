"""Check SUGO kerb-width fits against the 2023 Miyagi orthophotos.

Reproduces the raw-image section fits used to choose the historical survey's
width anchors. The inner and outer transitions are fitted together, so a
shared lateral image shift does not determine the measured width.
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_etl.paths import repo_root
from motorsports_data_notebook.tire_model.lapsim.survey_kerbs import fit_bright_band_section
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack
from motorsports_data_notebook.tire_model.lapsim.survey_sugo_miyagi import (
    MIYAGI_ATTRIBUTION,
    load_miyagi_mosaic,
)

# The original section indices (~1 m apart) and starting guesses in metres.
SECTIONS = (
    ("right", 270, 285, 1.2),
    ("left", 430, 450, 1.9),
    ("right", 775, 820, 1.9),
    ("right", 821, 846, 1.0),
    ("left", 870, 890, 1.7),
    ("right", 910, 930, 1.7),
    ("left", 2615, 2670, 1.0),
    ("right", 2700, 2870, 0.6),
    ("right", 2890, 2930, 0.6),
)


def main() -> None:
    root = repo_root()
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--cache-dir", type=Path, default=root / "workspace/lapsim/sugo")
    parser.add_argument("--offline", action="store_true")
    args = parser.parse_args()
    photo = load_miyagi_mosaic(args.cache_dir, offline=args.offline)
    track = SurveyTrack.load(root / "data/lapsim/survey/sugo.csv")
    print(MIYAGI_ATTRIBUTION)
    print("Distances measured outwards from the GSI edge (m).")
    for side, start, stop, guess in SECTIONS:
        print(f"\n{side} station indices {start}–{stop}")
        print("index inner outer width table blur rms_grey")
        fits = []
        for a in range(start, stop, 5):
            values = fit_bright_band_section(
                track, photo, side, a, a + 5, guess, station_indices=True
            ).values
            fits.append(values)
            print(a, " ".join(f"{value:.2f}" for value in values))
        print("median", " ".join(f"{value:.2f}" for value in np.median(fits, axis=0)))


if __name__ == "__main__":
    main()
