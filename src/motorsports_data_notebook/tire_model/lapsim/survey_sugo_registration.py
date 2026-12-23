"""Tie Miyagi's SUGO orthophotos to GSI using road markings in both images."""

from __future__ import annotations

from collections.abc import Callable

import numpy as np

from . import survey as sv

SIGMA_M = 25.0
PRIOR_WEIGHT = 0.25
MATERN_SCALE_M = 75.0
MATERN_RIDGE = 0.5
HOLDOUT_RADIUS_M = 20.0
# Station ranges from the SUGO photo comparison panels. Adjacent panels
# intentionally overlap. The pit lane uses its own station axis.
ROAD_REGIONS = (
    ("T1", 225, 355),
    ("T2", 345, 485),
    ("T4", 700, 855),
    ("T5–T6", 840, 995),
    ("Back straight", 1380, 1810),
    ("Final entry", 2550, 2730),
    ("Final inside", 2710, 2970),
    ("Final exit", 2950, 3200),
)


def _correlate(
    reference: np.ndarray, target: np.ndarray, x: np.ndarray, y: np.ndarray
) -> np.ndarray:
    """Normalized cross-correlation on a ±1 m grid at 0.1 m intervals.

    Each reference patch is 21 x 21 GSI pixels (10.5 m square). Sample
    Miyagi at the same pixel centres plus each trial displacement. Share
    interpolated pixels between trials and bound memory by batching.
    """
    from scipy.ndimage import map_coordinates

    window = np.lib.stride_tricks.sliding_window_view
    patch = window(reference, (21, 21))[y - 10, x - 10]
    patch -= patch.mean(axis=(1, 2), keepdims=True)
    norm = np.sqrt((patch**2).sum(axis=(1, 2)))
    scores = []
    offset = np.arange(-60, 61) / 2  # 5 m patch radius + 1 m search in 0.20 m pixels
    for start in range(0, len(x), 64):
        batch = slice(start, start + 64)
        px = (x[batch, None, None] + 0.5) * 2.5 - 0.5 + offset[None, None, :]
        py = (y[batch, None, None] + 0.5) * 2.5 - 0.5 + offset[None, :, None]
        fine = map_coordinates(target, np.broadcast_arrays(py, px), order=1)
        # Each trial starts one fine pixel later; each GSI sample is five apart.
        samples = window(fine, (101, 101), axis=(1, 2))[..., ::5, ::5]
        energy = np.einsum("ijklm,ijklm->ijk", samples, samples)
        energy -= (samples.sum(axis=(-2, -1)) / 21) ** 2
        dot = np.einsum("ijklm,ilm->ijk", samples, patch[batch])
        scores.append(
            dot / np.sqrt(np.maximum(energy, 1e-6)) / np.maximum(norm[batch, None, None], 1e-6)
        )
    return np.concatenate(scores)


def measure_controls(
    gsi: sv.Ortho,
    miyagi: sv.Ortho,
    road: dict[str, np.ndarray],
    pit: dict[str, np.ndarray],
) -> np.ndarray:
    """Return east, north, source DE, DN, pit flag, station, NCC, heading.

    The survey only locates candidate search windows and gives the axis
    for reporting lateral errors. No surveyed point is a target for a fit.
    """
    from scipy.ndimage import gaussian_filter

    if gsi.cell != 0.5 or miyagi.cell != 0.2:
        raise ValueError("Expected 0.5 m GSI and 0.2 m Miyagi rasters")
    # Align the raster corners before computing pixel-centre coordinates.
    left = round((gsi.east0 - miyagi.east0) / miyagi.cell)
    top = round((miyagi.north1 - gsi.north1) / miyagi.cell)
    height, width = gsi.rgb.shape[:2]
    if (
        left < 0
        or top < 0
        or (
            top + round(height * 2.5) > miyagi.rgb.shape[0]
            or left + round(width * 2.5) > miyagi.rgb.shape[1]
        )
    ):
        raise ValueError("Miyagi mosaic does not cover the GSI reference raster")
    if not np.allclose(
        [gsi.east0, gsi.north1],
        [miyagi.east0 + left * miyagi.cell, miyagi.north1 - top * miyagi.cell],
        rtol=0,
        atol=1e-6,
    ):
        raise ValueError("Expected common GSI and Miyagi raster corner coordinates")
    crop = miyagi.rgb[top : top + round(height * 2.5), left : left + round(width * 2.5)]
    # Match GSI's blur approximately, then remove brightness differences
    # on scales larger than the kerbs and painted markings (sigma 1.5 m).
    target = gaussian_filter(crop.astype(np.float32).mean(axis=2), 1.8)
    reference = gsi.rgb.astype(np.float32).mean(axis=2)
    target -= gaussian_filter(target, 7.5)
    reference -= gaussian_filter(reference, 3.0)

    candidates = []
    for lane, table in enumerate((road, pit)):
        station = table["s_m"][::5]
        for prefix in ("left_", "right_", ""):
            east = table[prefix + "x_m"][::5]
            north = table[prefix + "y_m"][::5]
            x = np.rint((east - gsi.east0) / gsi.cell - 0.5)
            y = np.rint((gsi.north1 - north) / gsi.cell - 0.5)
            # Exclude the pit-entry footbridge, the pit wall beside the grid
            # and the shadow across the road near the end of the uphill straight.
            if lane:
                keep = (station < 70) | (station > 105)
            else:
                keep = ~(
                    ((station > 3275) & (station < 3315))
                    | ((station > 1200) & (station < 1240))
                    | ((station < 10) & (prefix == "right_"))
                )
            candidates.append(
                np.column_stack(
                    (
                        x,
                        y,
                        np.full_like(station, lane),
                        station,
                        table["heading_rad"][::5],
                    )
                )[keep]
            )
    col, row, lane_id, s, heading = np.concatenate(candidates).T
    u, v = col.astype(int), row.astype(int)
    if np.any((u < 12) | (u >= width - 12) | (v < 12) | (v >= height - 12)):
        raise ValueError("Candidate patches need a GSI reference margin of at least 6 m")
    scores = _correlate(reference, target, u, v)
    # Reject boundary peaks, repeated kerb matches a block away and
    # patches that do not constrain motion in both directions.
    r, c = np.unravel_index(scores.reshape(len(u), -1).argmax(axis=1), (21, 21))
    k = np.flatnonzero((r > 0) & (r < 20) & (c > 0) & (c < 20))

    def score(dx: int, dy: int) -> np.ndarray:
        return scores[k, r[k] + dy, c[k] + dx]

    peak = score(0, 0)
    xx = 2 * peak - score(1, 0) - score(-1, 0)
    yy = 2 * peak - score(0, 1) - score(0, -1)
    xy = (score(-1, 1) + score(1, -1) - score(-1, -1) - score(1, 1)) / 4
    curvature = (xx + yy - np.hypot(xx - yy, 2 * xy)) / 2
    texture = np.lib.stride_tricks.sliding_window_view(reference, (21, 21))[
        v[k] - 10, u[k] - 10
    ].std(axis=(1, 2))
    good = (
        (peak > 0.76) & (curvature > 0.0015) & (texture >= 4) & (np.hypot(c[k] - 10, r[k] - 10) < 8)
    )
    # Use the best-constrained patch at each station, favouring correlation.
    rank = peak[good] + 0.02 * np.log(curvature[good])
    best = k[good][np.argsort(-rank, kind="stable")]
    _, first = np.unique(np.column_stack((lane_id[best], s[best])), axis=0, return_index=True)
    chosen = best[first]
    if not len(chosen):
        raise ValueError("No usable SUGO photo matches")
    matches = np.column_stack(
        (
            gsi.east0 + (col + 0.5) * gsi.cell,
            gsi.north1 - (row + 0.5) * gsi.cell,
            (c - 10) * 0.1,
            (10 - r) * 0.1,
            lane_id,
            s,
            scores[np.arange(len(u)), r, c],
            heading,
        )
    )
    return np.asarray(matches[chosen])


def _smooth(distance2: np.ndarray, delta: np.ndarray, prior: np.ndarray) -> np.ndarray:
    """Shrink estimates towards the shared mean when local matches are sparse."""
    weights = np.exp(-0.5 * distance2 / SIGMA_M**2)
    predicted = (weights @ delta + PRIOR_WEIGHT * prior) / (
        weights.sum(axis=1, keepdims=True) + PRIOR_WEIGHT
    )
    return np.asarray(predicted)


def _matern_kernel(a: np.ndarray, b: np.ndarray) -> np.ndarray:
    from scipy.spatial.distance import cdist

    distance = cdist(a, b) * (np.sqrt(3.0) / MATERN_SCALE_M)
    return np.asarray((1 + distance) * np.exp(-distance))


def fit_displacement(controls: np.ndarray) -> Callable[[np.ndarray], np.ndarray]:
    """Fit a regularized Matérn-3/2 spatial field around the shared translation.

    Reuse the solved coefficients when evaluating subsequent image strips.
    """
    from scipy.linalg import solve

    xy = controls[:, :2].copy()
    delta = controls[:, 2:4]
    mean = delta.mean(axis=0)
    kernel = _matern_kernel(xy, xy)
    kernel.flat[:: len(kernel) + 1] += MATERN_RIDGE
    coefficients = solve(kernel, delta - mean, assume_a="pos")

    def predict(points: np.ndarray) -> np.ndarray:
        return np.asarray(mean + _matern_kernel(points, xy) @ coefficients)

    return predict


def predict_displacement(points: np.ndarray, controls: np.ndarray) -> np.ndarray:
    """Return Miyagi source offsets at GSI east/north points, in metres."""
    return fit_displacement(controls)(points)


def assess_controls(controls: np.ndarray) -> dict[str, object]:
    """Predict each match with all controls inside a 20 m radius excluded.

    Exclude even the neighbouring lane. The 20 m separation exceeds
    the diagonal of a 10.5 m patch including its 1 m search border.
    These are relative errors between photographs, not absolute accuracy.
    """
    from scipy.spatial.distance import cdist
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    xy = controls[:, :2]
    delta = controls[:, 2:4]
    distance = cdist(xy, xy)
    train = distance > HOLDOUT_RADIUS_M
    n = train.sum(axis=1, keepdims=True)
    if np.any(n == 0):
        raise ValueError("Not enough spatially separated SUGO controls")
    uniform = train @ delta / n
    local = _smooth(np.where(train, distance**2, np.inf), delta, uniform)
    # Refit both the shared translation and the coefficients for each spatial
    # exclusion, including controls on the other lane.
    with threadpool_limits(limits=1, user_api="blas"):
        matern = np.vstack(
            [
                predict_displacement(point[None, :], controls[use])
                for point, use in zip(xy, train, strict=True)
            ]
        )
    predictions = {
        "raw": np.zeros_like(delta),
        "uniform": uniform,
        "local": local,
        "matern": matern,
    }
    angle = controls[:, 7]
    normal = np.column_stack((-np.sin(angle), np.cos(angle)))

    def summarize(errors: np.ndarray) -> dict[str, float]:
        return {
            "median_m": float(np.median(errors)),
            "p90_m": float(np.percentile(errors, 90)),
            "rms_m": float(np.sqrt(np.mean(errors**2))),
            "max_m": float(np.max(errors)),
        }

    def residuals(predicted: np.ndarray, use: np.ndarray) -> dict[str, dict[str, float]] | None:
        if not use.any():
            return None
        diff = (delta - predicted)[use]
        return {
            "distance": summarize(np.linalg.norm(diff, axis=1)),
            "lateral": summarize(np.abs(np.sum(diff * normal[use], axis=1))),
        }

    def methods(use: np.ndarray) -> dict[str, object]:
        return {name: residuals(values, use) for name, values in predictions.items()}

    road = controls[:, 4] == 0
    station = controls[:, 5]
    regions = {}
    for name, start, stop in ROAD_REGIONS:
        use = road & (station >= start) & (station <= stop)
        regions[name] = {
            "station_range_m": [start, stop],
            "matches": int(use.sum()),
            **methods(use),
        }
    regions["Pit"] = {"station_range_m": None, "matches": int((~road).sum()), **methods(~road)}
    return {
        "held_out_radius_m": HOLDOUT_RADIUS_M,
        "road_matches": int(road.sum()),
        "pit_matches": int((~road).sum()),
        **methods(np.ones(len(controls), dtype=bool)),
        "regions": regions,
        "prediction_columns": [
            "uniform_de_m",
            "uniform_dn_m",
            "local_de_m",
            "local_dn_m",
            "matern_de_m",
            "matern_dn_m",
        ],
        "predictions": np.column_stack((uniform, local, matern)).tolist(),
    }
