"""Check SUGO kerb-width fits against the 2023 Miyagi orthophotos.

Reproduces the raw-image section fits used to choose the historical survey's
width anchors. The inner and outer transitions are fitted together, so a
shared lateral image shift does not determine the measured width.
"""

from __future__ import annotations

import argparse
from pathlib import Path

import numpy as np
from scipy.ndimage import map_coordinates
from scipy.optimize import least_squares
from scipy.special import erf

from motorsports_data_notebook.tire_etl.paths import repo_root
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
    t = SurveyTrack.load(root / "data/lapsim/survey/sugo.csv").columns
    rows = np.arange(len(t["s_m"]))
    print(MIYAGI_ATTRIBUTION)
    print("Distances measured outwards from the GSI edge (m).")
    for side, start, stop, guess in SECTIONS:
        print(f"\n{side} station indices {start}–{stop}")
        print("index inner outer width table blur rms_grey")
        fits = []
        for a in range(start, stop, 5):
            b = a + 5
            s = np.arange(a, b, 0.10)
            d = np.arange(-0.9, guess + 1, 0.05)
            edge = np.interp(s, rows, t[f"{side}_x_m"]) + 1j * np.interp(s, rows, t[f"{side}_y_m"])
            outward = (1j if side == "left" else -1j) * np.exp(
                1j * np.interp(s, rows, t["heading_rad"])
            )
            xy = edge[None, :] + d[:, None] * outward[None, :]
            pixel = [
                (photo.north1 - xy.imag) / photo.cell - 0.5,
                (xy.real - photo.east0) / photo.cell - 0.5,
            ]
            rgb = np.stack(
                [map_coordinates(c, pixel, order=1) for c in photo.rgb.transpose(2, 0, 1)], axis=-1
            )
            # The 90th percentile emphasizes the white blocks of each band.
            grey = np.percentile(rgb.mean(axis=-1), 90, axis=1)

            def residual(q: np.ndarray) -> np.ndarray:
                inner, width, blur, road, white, verge = q
                predicted = (
                    road
                    + (white - road) * (0.5 + 0.5 * erf((d - inner) / blur))
                    + (verge - white) * (0.5 + 0.5 * erf((d - inner - width) / blur))
                    - grey
                )
                return np.asarray(predicted)

            fit = least_squares(
                residual,
                [0.0, guess, 0.2, grey[0], grey.max(), grey[-1]],
                bounds=([-0.9, 0.25, 0.04, 60, 130, 60], [0.9, guess + 1, 0.7, 220, 280, 240]),
                loss="soft_l1",
                f_scale=3,
            )
            inner, width, blur = fit.x[:3]
            table_width = np.median(t[f"{side}_kerb_m"][a:b] - t[f"{side}_m"][a:b])
            values = [inner, inner + width, width, table_width, blur, np.sqrt(np.mean(fit.fun**2))]
            fits.append(values)
            print(a, " ".join(f"{value:.2f}" for value in values))
        print("median", " ".join(f"{value:.2f}" for value in np.median(fits, axis=0)))


if __name__ == "__main__":
    main()
