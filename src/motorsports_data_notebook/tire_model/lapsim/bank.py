"""Estimate cross-slope from elevation tiles by the Geospatial Information Authority of Japan (GSI).
Positive bank means the left edge is higher. Flag bridges and unreliable sections before
interpolating along the lap.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import TYPE_CHECKING, Protocol

import numpy as np

from ...tire_etl.kinematics import G_MS2
from . import geometry as geo
from . import track as trk

if TYPE_CHECKING:
    from .track import TrackModel

TANGENT_M = 6.0
HALF_WIDTH_M = 5.0
STEP_M = 1.0
SMOOTH_M = 10.0
RESIDUAL_MAX_M = 0.15
SLOPE_MAX = 0.12
NOTCH_M = 2.0
NOTCH_BASE_M = 300.0
NOTCH_WIDEN_M = 30.0
#: The ground line is compared with the logged altitude only where the
#: model covers this share of the track.
COVER_MIN = 0.9
FLAGS = {0: "read", 1: "no data", 2: "bridge", 3: "not a plane"}
STRAIGHT_KAPPA = 0.001
STRAIGHT_MIN_M = 100.0
SOURCE = "GSI elevation tiles (Geospatial Information Authority of Japan)"


class Ground(Protocol):
    """An elevation model: :class:`.dem.GsiDem`, or a stand-in."""

    def elevation(self, lat: np.ndarray, lon: np.ndarray) -> tuple[np.ndarray, np.ndarray]: ...


@dataclass
class RoadBank:
    """A track's bank at its nodes."""

    #: Radians, positive where the left side of the direction of travel is
    #: higher; flagged nodes are filled from their neighbours.
    left_rad: np.ndarray
    flag: np.ndarray
    info: dict = field(default_factory=dict)


def notch_zones(
    ground: np.ndarray, alt_m: np.ndarray, ds: float
) -> tuple[list[tuple[int, int]], np.ndarray]:
    n = len(ground)
    diff = ground - alt_m
    reach = int(round(NOTCH_BASE_M / 2.0 / ds))
    ring = np.concatenate([diff[-reach:], diff, diff[:reach]])
    base = np.array([np.median(ring[i : i + 2 * reach + 1]) for i in range(n)])
    departure = diff - base
    return trk.find_zones(np.abs(departure) > NOTCH_M, ds, NOTCH_WIDEN_M), departure


def zone_nodes(zone: tuple[int, int], n: int) -> np.ndarray:
    """The nodes of a zone of a closed track (one across the seam has
    ``first > last``)."""
    a, b = zone
    return np.arange(a, b + 1) if a <= b else np.arange(a, b + 1 + n) % n


def cross_sections(
    track: "TrackModel", ground: Ground, *, half_width_m: float = HALF_WIDTH_M
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """The ground across the track's line at every node: ``(offsets, heights, layer)``. ``offsets``
    (m) are positive to the left of the direction of travel, ``heights`` is offsets × nodes (NaN
    where the model has no data) and ``layer`` names the model's layer under the line itself.
    """
    x, y = np.asarray(track.x_m, float), np.asarray(track.y_m, float)
    k = max(int(round(TANGENT_M / track.ds_m)), 1)
    tx, ty = np.roll(x, -k) - np.roll(x, k), np.roll(y, -k) - np.roll(y, k)
    norm = np.hypot(tx, ty)
    norm = np.where(norm > 0.0, norm, 1.0)
    left_x, left_y = -ty / norm, tx / norm  # x is east and y north: travel turned a quarter left
    offsets = np.arange(-half_width_m, half_width_m + 0.5 * STEP_M, STEP_M)
    heights = np.full((len(offsets), len(x)), np.nan)
    layer = np.full(len(x), "", dtype=object)
    for j, off in enumerate(offsets):
        lat, lon = geo.local_lat_lon(
            x + off * left_x, y + off * left_y, track.gate["lat"], track.gate["lon"]
        )
        heights[j], used = ground.elevation(lat, lon)
        if j == len(offsets) // 2:
            layer = np.asarray(used, dtype=object)
    return offsets, heights, layer


def _slope(offsets: np.ndarray, heights: np.ndarray) -> np.ndarray:
    o = offsets - offsets.mean()
    return np.asarray((o[:, None] * (heights - heights.mean(axis=0))).sum(axis=0) / (o * o).sum())


def road_bank(track: "TrackModel", ground: Ground) -> RoadBank | None:
    """The bank of ``track`` from ``ground`` (see the module docstring); None where the model reads no
    node of it.
    """
    n, ds = track.n, float(track.ds_m)
    offsets, heights, layer = cross_sections(track, ground)
    have = np.isfinite(heights).all(axis=0)
    if not have.any():
        return None
    with np.errstate(invalid="ignore"):
        slope = _slope(offsets, heights)
        fitted = heights.mean(axis=0) + (offsets - offsets.mean())[:, None] * slope
        residual = np.sqrt(np.mean((heights - fitted) ** 2, axis=0))
        crown = np.abs(
            _slope(offsets[offsets >= 0], heights[offsets >= 0])
            - _slope(offsets[offsets <= 0], heights[offsets <= 0])
        )
    flag = np.where(have, 0, 1)
    centre = heights[len(offsets) // 2]
    alt = np.asarray(track.alt_m, float)
    if np.isfinite(centre).mean() > COVER_MIN and np.isfinite(alt).mean() > COVER_MIN:
        line = trk._periodic_mean(
            trk._fill_nan_periodic(centre), int(round(trk.ALT_SMOOTH_M / 2.0 / ds))
        )
        for zone in notch_zones(line, trk._fill_nan_periodic(alt), ds)[0]:
            idx = zone_nodes(zone, n)
            flag[idx] = np.where(flag[idx] == 0, 2, flag[idx])
    with np.errstate(invalid="ignore"):
        rough = (residual > RESIDUAL_MAX_M) | (np.abs(slope) > SLOPE_MAX)
    flag[(flag == 0) & rough] = 3
    good = np.flatnonzero(flag == 0)
    if not good.size:
        return None
    filled = np.interp(np.arange(n), good, slope[good], period=n)
    left = np.arctan(trk._periodic_mean(filled, max(int(round(SMOOTH_M / ds)), 1)))

    kappa = np.nan_to_num(np.asarray(track.kappa_heat, float))
    into = into_turn(left, kappa)
    parts = []
    for zone in trk.find_zones(np.abs(kappa) < STRAIGHT_KAPPA, ds):
        idx = zone_nodes(zone, n)
        idx = idx[flag[idx] == 0]
        if len(idx) * ds >= STRAIGHT_MIN_M:
            parts.append(left[idx] - left[idx].mean())
    corner = np.abs(kappa) >= trk.CORNER_APEX_KAPPA
    names, counts = np.unique(layer[layer != ""].astype(str), return_counts=True)
    info = {
        "source": SOURCE,
        "half_width_m": HALF_WIDTH_M,
        "smooth_m": SMOOTH_M,
        "nodes": int(n),
        "no_data": int((flag == 1).sum()),
        "bridge": int((flag == 2).sum()),
        "not_plane": int((flag == 3).sum()),
        "layers": {str(k): round(float(v) / n, 4) for k, v in zip(names, counts)},
        "residual_med_m": float(np.nanmedian(residual)),
        "crown_p90": float(np.nanpercentile(crown[flag == 0], 90)),
        "straights": len(parts),
        "straight_sd_rad": (
            float(np.sqrt(np.mean(np.concatenate(parts) ** 2))) if parts else float("nan")
        ),
        "into_corners_mean_rad": float(into[corner].mean()) if corner.any() else float("nan"),
        "into_corners_sd_rad": float(into[corner].std()) if corner.any() else float("nan"),
        "max_abs_rad": float(np.abs(left).max()),
    }
    return RoadBank(left_rad=left, flag=flag.astype(np.int64), info=info)


def into_turn(left_rad: np.ndarray, kappa: np.ndarray) -> np.ndarray:
    """The bank as the lean into the turn (rad): the left-side-higher
    angle with the sign of the curvature, which is positive in a right
    turn. Where the road is straight the sign is the right turn's; only
    the size of the lean matters there."""
    return np.asarray(left_rad * np.where(np.asarray(kappa, float) >= 0.0, 1.0, -1.0))


def tyre_lateral_g(
    kappa: np.ndarray, speed: np.ndarray, left_rad: np.ndarray | None = None
) -> np.ndarray:
    """What the tyres hold sideways (g, positive in a right turn) at ``speed`` on the curvature
    ``kappa``: ``V²κ / g`` on a flat road, and ``V²κ·cos b / g − sin b`` where the left side is
    higher by the angle ``b`` (``left_rad``).
    """
    lat = np.asarray(speed, float) ** 2 * np.asarray(kappa, float) / G_MS2
    if left_rad is None:
        return np.asarray(lat)
    lean = np.asarray(left_rad, float)
    return np.asarray(lat * np.cos(lean) - np.sin(lean))


def to_tyres_frame(lat_g: np.ndarray | float, left_rad: np.ndarray | float) -> np.ndarray:
    """A measured ground-frame lateral (g, positive in a right turn) as what the tyres hold on a road
    whose left side is higher by ``left_rad``: ``L·cos b − sin b``, the same rule as
    :func:`tyre_lateral_g`.
    """
    lean = np.asarray(left_rad, float)
    return np.asarray(np.asarray(lat_g, float) * np.cos(lean) - np.sin(lean))


def road_arrays(track: "TrackModel") -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """``(left, cos, kv)`` at the nodes of ``track``: its bank (rad, positive where the left side is
    higher; zeros on a track without one), and the two arrays the load on the tyres is made of,
    ``cos θ·cos b`` and ``κ_v + |κ|·sin b`` with b the lean into the turn.
    """
    n = track.n
    kappa = np.abs(np.nan_to_num(np.asarray(track.kappa_heat, float)))
    grade = np.nan_to_num(np.asarray(track.grade, float))
    kv = np.nan_to_num(np.asarray(track.kappa_v, float)) if len(track.kappa_v) == n else np.zeros(n)
    cos = 1.0 / np.sqrt(1.0 + grade**2)
    if len(track.bank) != n:
        return np.zeros(n), cos, kv
    left = np.nan_to_num(np.asarray(track.bank, float))
    lean = into_turn(left, np.nan_to_num(np.asarray(track.kappa_heat, float)))
    return left, cos * np.cos(lean), kv + kappa * np.sin(lean)


def attach(track: "TrackModel", ground: Ground | None) -> RoadBank | None:
    """Give ``track`` its bank from ``ground`` (``bank``, ``bank_flag`` and
    ``meta["bank"]``) and return it; a track the model does not read, or
    no model, is left without one."""
    got = road_bank(track, ground) if ground is not None else None
    if got is None:
        return None
    track.bank = got.left_rad
    track.bank_flag = got.flag
    track.meta["bank"] = {
        k: ((round(v, 5) if np.isfinite(v) else None) if isinstance(v, float) else v)
        for k, v in got.info.items()
    }
    return got


__all__ = [
    "FLAGS",
    "Ground",
    "RoadBank",
    "attach",
    "cross_sections",
    "into_turn",
    "notch_zones",
    "road_arrays",
    "road_bank",
    "to_tyres_frame",
    "tyre_lateral_g",
    "zone_nodes",
]
