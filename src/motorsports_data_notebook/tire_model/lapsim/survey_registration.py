"""Tie georeferenced orthophotos to a reference using local image correspondences.

Both north-up rasters must be in the same metric projection. Displacements
are inverse offsets from reference east/north to source east/north, in metres.
"""

from __future__ import annotations

import math
from collections.abc import Callable, Sequence
from dataclasses import dataclass

import numpy as np

from . import survey as sv
from .survey_imagery import Bounds, Displacement

SIGMA_M = 25.0
PRIOR_WEIGHT = 0.25
MATERN_SCALE_M = 75.0
MATERN_RIDGE = 0.5
HOLDOUT_RADIUS_M = 20.0

Exclusion = Callable[[int, str, np.ndarray], np.ndarray]
RoadRegions = Sequence[tuple[str, float, float]]


@dataclass(frozen=True)
class MatchConfig:
    """Metric matching window, search spacing and quality thresholds."""

    patch_radius_m: float = 5.0
    search_radius_m: float = 1.0
    search_step_m: float = 0.1
    source_blur_m: float = 0.36
    background_sigma_m: float = 1.5
    min_ncc: float = 0.76
    min_curvature: float = 0.0015
    min_texture: float = 4.0
    max_displacement_m: float = 0.8


def station_stride(station: np.ndarray, interval_m: float) -> int:
    """Closest whole-station stride to a metric spacing on a survey table."""
    if interval_m <= 0:
        raise ValueError("Station interval must be positive")
    return max(1, round(interval_m / float(np.median(np.diff(station))))) if len(station) > 1 else 1


def _correlate(
    reference: np.ndarray,
    target: np.ndarray,
    x: np.ndarray,
    y: np.ndarray,
    ratio: float,
    corner: tuple[float, float],
    patch_radius: int,
    search_steps: int,
    stride: int,
) -> np.ndarray:
    """Normalized cross-correlation on a fine grid shared by all trial patches.

    Each trial starts one fine pixel later; reference samples are ``stride``
    fine pixels apart. Target coordinates include the fractional difference
    between raster corners, in native target pixels.
    """
    from scipy.ndimage import map_coordinates

    window = np.lib.stride_tricks.sliding_window_view
    patch_size = 2 * patch_radius + 1
    patch = window(reference, (patch_size, patch_size))[y - patch_radius, x - patch_radius]
    patch -= patch.mean(axis=(1, 2), keepdims=True)
    norm = np.sqrt((patch**2).sum(axis=(1, 2)))
    scores = []
    radius = patch_radius * stride
    offset = np.arange(-radius - search_steps, radius + search_steps + 1) * (ratio / stride)
    for start in range(0, len(x), 64):
        batch = slice(start, start + 64)
        px = (x[batch, None, None] + 0.5) * ratio - 0.5 + corner[0] + offset[None, None, :]
        py = (y[batch, None, None] + 0.5) * ratio - 0.5 + corner[1] + offset[None, :, None]
        fine = map_coordinates(target, np.broadcast_arrays(py, px), order=1)
        samples = window(fine, (2 * radius + 1, 2 * radius + 1), axis=(1, 2))[
            ..., ::stride, ::stride
        ]
        energy = np.einsum("ijklm,ijklm->ijk", samples, samples)
        energy -= (samples.sum(axis=(-2, -1)) / patch_size) ** 2
        dot = np.einsum("ijklm,ilm->ijk", samples, patch[batch])
        scores.append(
            dot / np.sqrt(np.maximum(energy, 1e-6)) / np.maximum(norm[batch, None, None], 1e-6)
        )
    return np.concatenate(scores)


def measure_controls(
    reference: sv.Ortho,
    target: sv.Ortho,
    road: dict[str, np.ndarray],
    pit: dict[str, np.ndarray] | None = None,
    *,
    station_interval_m: float = 5.0,
    exclude: Exclusion | None = None,
    config: MatchConfig = MatchConfig(),
) -> np.ndarray:
    """Return east, north, source DE, DN, pit flag, station, NCC, heading.

    The survey locates search windows and gives their headings for reporting
    lateral errors. ``exclude(lane, prefix, station)`` may reject candidate
    stations; lane is 0 for the road and 1 for the pit. The actual search step
    is the closest subdivision of a reference pixel to the requested step.
    Only windows with full coverage in both photos are measured.
    """
    from scipy.ndimage import gaussian_filter

    ratio = reference.cell / target.cell
    height, width = reference.rgb.shape[:2]
    target_h, target_w = target.rgb.shape[:2]
    left = (reference.east0 - target.east0) / target.cell
    top = (target.north1 - reference.north1) / target.cell
    # Preserve the native grid. Retain the same crop for co-aligned north-west
    # corners, and allow one extra boundary pixel for a fractional offset.
    left = float(round(left)) if abs(left - round(left)) < 1e-6 else left
    top = float(round(top)) if abs(top - round(top)) < 1e-6 else top
    l0, t0 = math.floor(left), math.floor(top)
    l1 = min(target_w, l0 + round(width * ratio) + math.ceil(left - l0))
    t1 = min(target_h, t0 + round(height * ratio) + math.ceil(top - t0))
    l0, t0 = max(0, l0), max(0, t0)
    if l0 >= l1 or t0 >= t1:
        raise ValueError("Reference and target photos do not overlap")
    corner = (left - l0, top - t0)
    crop = target.rgb[t0:t1, l0:l1]
    # Match the reference blur approximately and remove background differences
    # on scales larger than the painted markings.
    target_gray = gaussian_filter(
        crop.astype(np.float32).mean(axis=2), round(config.source_blur_m / target.cell, 12)
    )
    ref_gray = reference.rgb.astype(np.float32).mean(axis=2)
    target_gray -= gaussian_filter(target_gray, config.background_sigma_m / target.cell)
    ref_gray -= gaussian_filter(ref_gray, config.background_sigma_m / reference.cell)

    candidates = []
    for lane, table in enumerate((road, pit)):
        if table is None:
            continue
        take = slice(None, None, station_stride(table["s_m"], station_interval_m))
        station = table["s_m"][take]
        for prefix in ("left_", "right_", ""):
            east = table[prefix + "x_m"][take]
            north = table[prefix + "y_m"][take]
            x = np.rint((east - reference.east0) / reference.cell - 0.5)
            y = np.rint((reference.north1 - north) / reference.cell - 0.5)
            keep = (
                np.ones(len(station), dtype=bool)
                if exclude is None
                else ~exclude(lane, prefix, station)
            )
            candidates.append(
                np.column_stack(
                    (x, y, np.full_like(station, lane), station, table["heading_rad"][take])
                )[keep]
            )

    patch_radius = max(1, round(config.patch_radius_m / reference.cell))
    stride = max(1, round(reference.cell / config.search_step_m))
    step_m = reference.cell / stride
    search_steps = max(1, round(config.search_radius_m / step_m))
    margin = patch_radius + math.ceil(search_steps / stride)
    all_candidates = np.concatenate(candidates)
    x, y = all_candidates[:, :2].T
    px, py = (x + 0.5) * ratio - 0.5 + corner[0], (y + 0.5) * ratio - 0.5 + corner[1]
    target_margin = (patch_radius + search_steps / stride) * ratio
    target_h, target_w = target_gray.shape
    keep = (
        (x >= margin)
        & (x < width - margin)
        & (y >= margin)
        & (y < height - margin)
        & (px >= target_margin)
        & (px <= target_w - 1 - target_margin)
        & (py >= target_margin)
        & (py <= target_h - 1 - target_margin)
    )
    col, row, lane_id, s, heading = all_candidates[keep].T
    if not len(col):
        raise ValueError("No candidate image windows inside both photos")
    u, v = col.astype(int), row.astype(int)
    scores = _correlate(
        ref_gray, target_gray, u, v, ratio, corner, patch_radius, search_steps, stride
    )
    # Reject boundary peaks and patches that do not constrain both directions.
    search_size = 2 * search_steps + 1
    r, c = np.unravel_index(scores.reshape(len(u), -1).argmax(axis=1), (search_size, search_size))
    k = np.flatnonzero((r > 0) & (r < search_size - 1) & (c > 0) & (c < search_size - 1))

    def score(dx: int, dy: int) -> np.ndarray:
        return scores[k, r[k] + dy, c[k] + dx]

    peak = score(0, 0)
    xx = 2 * peak - score(1, 0) - score(-1, 0)
    yy = 2 * peak - score(0, 1) - score(0, -1)
    xy = (score(-1, 1) + score(1, -1) - score(-1, -1) - score(1, 1)) / 4
    curvature = (xx + yy - np.hypot(xx - yy, 2 * xy)) / 2
    patch_size = 2 * patch_radius + 1
    texture = np.lib.stride_tricks.sliding_window_view(ref_gray, (patch_size, patch_size))[
        v[k] - patch_radius, u[k] - patch_radius
    ].std(axis=(1, 2))
    good = (
        (peak > config.min_ncc)
        & (curvature > config.min_curvature)
        & (texture >= config.min_texture)
        & (np.hypot(c[k] - search_steps, r[k] - search_steps) < config.max_displacement_m / step_m)
    )
    # Use the best-constrained patch at each station, favouring correlation.
    rank = peak[good] + 0.02 * np.log(curvature[good])
    best = k[good][np.argsort(-rank, kind="stable")]
    _, first = np.unique(np.column_stack((lane_id[best], s[best])), axis=0, return_index=True)
    chosen = best[first]
    if not len(chosen):
        raise ValueError("No usable photo matches")
    matches = np.column_stack(
        (
            reference.east0 + (col + 0.5) * reference.cell,
            reference.north1 - (row + 0.5) * reference.cell,
            (c - search_steps) * step_m,
            (search_steps - r) * step_m,
            lane_id,
            s,
            scores[np.arange(len(u)), r, c],
            heading,
        )
    )
    return np.asarray(matches[chosen])


def invert_controls(controls: np.ndarray) -> np.ndarray:
    """Swap reference and source roles, keeping each feature's station and heading."""
    inverted = controls.copy()
    inverted[:, :2] += inverted[:, 2:4]
    inverted[:, 2:4] *= -1
    return inverted


def _smooth(
    distance2: np.ndarray, delta: np.ndarray, prior: np.ndarray, sigma_m: float, prior_weight: float
) -> np.ndarray:
    """Shrink estimates towards the shared mean when local matches are sparse."""
    weights = np.exp(-0.5 * distance2 / sigma_m**2)
    predicted = (weights @ delta + prior_weight * prior) / (
        weights.sum(axis=1, keepdims=True) + prior_weight
    )
    return np.asarray(predicted)


def _matern_kernel(a: np.ndarray, b: np.ndarray, scale_m: float) -> np.ndarray:
    from scipy.spatial.distance import cdist

    distance = cdist(a, b) * (np.sqrt(3.0) / scale_m)
    return np.asarray((1 + distance) * np.exp(-distance))


def fit_displacement(
    controls: np.ndarray, *, scale_m: float = MATERN_SCALE_M, ridge: float = MATERN_RIDGE
) -> Displacement:
    """Fit a regularized Matérn-3/2 spatial field around the shared translation.

    Reuse the solved coefficients when evaluating subsequent image strips.
    """
    from scipy.linalg import solve

    xy = controls[:, :2].copy()
    delta = controls[:, 2:4]
    mean = delta.mean(axis=0)
    kernel = _matern_kernel(xy, xy, scale_m)
    kernel.flat[:: len(kernel) + 1] += ridge
    coefficients = solve(kernel, delta - mean, assume_a="pos")

    def predict(points: np.ndarray) -> np.ndarray:
        return np.asarray(mean + _matern_kernel(points, xy, scale_m) @ coefficients)

    return predict


def predict_displacement(
    points: np.ndarray,
    controls: np.ndarray,
    *,
    scale_m: float = MATERN_SCALE_M,
    ridge: float = MATERN_RIDGE,
) -> np.ndarray:
    """Return source offsets at reference east/north points, in metres."""
    return fit_displacement(controls, scale_m=scale_m, ridge=ridge)(points)


def assess_controls(
    controls: np.ndarray,
    *,
    road_regions: RoadRegions = (),
    holdout_radius_m: float = HOLDOUT_RADIUS_M,
    scale_m: float = MATERN_SCALE_M,
    ridge: float = MATERN_RIDGE,
    sigma_m: float = SIGMA_M,
    prior_weight: float = PRIOR_WEIGHT,
) -> dict[str, object]:
    """Predict each match with neighbouring controls held out.

    Exclude even the neighbouring lane. The default 20 m separation exceeds
    the diagonal of the default 10.5 m patch including its 1 m search border.
    These are relative errors between photographs, not absolute accuracy.
    """
    from scipy.spatial.distance import cdist
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    xy = controls[:, :2]
    delta = controls[:, 2:4]
    distance = cdist(xy, xy)
    train = distance > holdout_radius_m
    n = train.sum(axis=1, keepdims=True)
    if np.any(n == 0):
        raise ValueError("Not enough spatially separated photo controls")
    uniform = train @ delta / n
    local = _smooth(np.where(train, distance**2, np.inf), delta, uniform, sigma_m, prior_weight)
    # Refit both the shared translation and the coefficients for each spatial
    # exclusion, including controls on the other lane.
    with threadpool_limits(limits=1, user_api="blas"):
        matern = np.vstack(
            [
                predict_displacement(point[None, :], controls[use], scale_m=scale_m, ridge=ridge)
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
    for name, start, stop in road_regions:
        use = road & (station >= start) & (station <= stop)
        regions[name] = {
            "station_range_m": [start, stop],
            "matches": int(use.sum()),
            **methods(use),
        }
    regions["Pit"] = {"station_range_m": None, "matches": int((~road).sum()), **methods(~road)}
    return {
        "held_out_radius_m": holdout_radius_m,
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


def registration_report(
    controls: np.ndarray,
    displacement: Displacement,
    bounds: Bounds,
    *,
    cell_m: float = 2.0,
    road_regions: RoadRegions = (),
    holdout_radius_m: float = HOLDOUT_RADIUS_M,
    scale_m: float = MATERN_SCALE_M,
    ridge: float = MATERN_RIDGE,
    sigma_m: float = SIGMA_M,
    prior_weight: float = PRIOR_WEIGHT,
    inverse_mapping: str = "source east/north = destination east/north + displacement",
) -> dict[str, object]:
    """Report spatial holdout errors and the sampled inverse field's distortion.

    ``bounds`` (west, south, east, north) limit the distortion check to the
    area of the survey. The displacement is the deployed grid interpolator.
    """
    report = assess_controls(
        controls,
        road_regions=road_regions,
        holdout_radius_m=holdout_radius_m,
        scale_m=scale_m,
        ridge=ridge,
        sigma_m=sigma_m,
        prior_weight=prior_weight,
    )
    error = displacement(controls[:, :2]) - predict_displacement(
        controls[:, :2], controls, scale_m=scale_m, ridge=ridge
    )
    # A nonpositive Jacobian determinant would indicate a folded image.
    west, south, east, north = bounds
    x = np.arange(west, east, cell_m)
    y = np.arange(south, north, cell_m)
    gx, gy = np.meshgrid(x, y)
    field = displacement(np.column_stack((gx.ravel(), gy.ravel()))).reshape(gx.shape + (2,))
    dy, dx = np.gradient(field, cell_m, cell_m, axis=(0, 1))
    determinant = (1 + dx[..., 0]) * (1 + dy[..., 1]) - dx[..., 1] * dy[..., 0]
    return {
        "method": "Regularized Matérn-3/2 image displacement around the global mean",
        "inverse_mapping": inverse_mapping,
        "matern_scale_m": scale_m,
        "matern_ridge": ridge,
        "gaussian_baseline": {"sigma_m": sigma_m, "prior_weight": prior_weight},
        "field_grid_m": cell_m,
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
