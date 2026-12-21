"""Corner detection and curvature analysis for race tracks."""

from dataclasses import dataclass
from typing import Literal

import numpy as np
import pandas as pd


@dataclass
class Corner:
    """A corner numbered from one, with distances in metres. The apex is the index of maximum
    curvature.
    """

    id: int
    name: str
    direction: Literal["L", "R"]
    start_idx: int
    end_idx: int
    start_dist: float
    end_dist: float
    apex_idx: int
    apex_dist: float
    max_curvature: float

    @property
    def length(self) -> float:
        """Corner length in meters."""
        return self.end_dist - self.start_dist

    @property
    def radius(self) -> float:
        """Approximate corner radius in meters (at apex)."""
        if self.max_curvature > 1e-6:
            return 1.0 / self.max_curvature
        return 10000.0


def compute_lap_distance(timecodes, speed):
    """Integrate speed in m/s over millisecond timestamps and return cumulative metres."""
    timecodes = pd.Series(timecodes)
    speed = pd.Series(speed)

    time_s = (timecodes - timecodes.iloc[0]) / 1000.0

    dt = time_s.diff().fillna(0)

    distance_m = (speed * dt).cumsum()

    return distance_m.values


def gps_to_local_xy(lat, lon):
    """Project latitude and longitude in degrees to local east and north coordinates in metres,
    centred on their mean.
    """
    lat = np.array(lat)
    lon = np.array(lon)

    lat_rad = np.radians(lat)
    lon_rad = np.radians(lon)

    lat0 = np.radians(lat.mean())
    lon0 = np.radians(lon.mean())

    R = 6371000

    x = R * (lon_rad - lon0) * np.cos(lat0)
    y = R * (lat_rad - lat0)

    return x, y


def compute_curvature(x, y, pos_smooth_window=15, curv_smooth_window=30):
    """Return absolute curvature, signed curvature (left positive), and radius in metres. Position and
    curvature windows smooth GPS noise in separate passes.
    """
    x = np.array(x)
    y = np.array(y)

    if pos_smooth_window > 1:
        x_smooth = pd.Series(x).rolling(pos_smooth_window, center=True, min_periods=1).mean().values
        y_smooth = pd.Series(y).rolling(pos_smooth_window, center=True, min_periods=1).mean().values
    else:
        x_smooth, y_smooth = x, y

    dx = np.gradient(x_smooth)  # type: ignore[arg-type]
    dy = np.gradient(y_smooth)  # type: ignore[arg-type]

    ddx = np.gradient(dx)
    ddy = np.gradient(dy)

    # Signed curvature formula: κ = (x'y'' - y'x'') / (x'^2 + y'^2)^(3/2)
    # Sign indicates direction: positive = turning left, negative = turning right
    numerator_signed = dx * ddy - dy * ddx
    denominator = (dx**2 + dy**2) ** 1.5

    signed_curvature = np.where(denominator > 1e-10, numerator_signed / denominator, 0)

    if curv_smooth_window > 1:
        signed_curvature = (
            pd.Series(signed_curvature)
            .rolling(curv_smooth_window, center=True, min_periods=1)
            .mean()
            .values  # type: ignore[assignment]
        )

    curvature = np.abs(signed_curvature)

    radius = np.where(curvature > 1e-4, 1 / curvature, 10000)
    radius = np.clip(radius, 0, 10000)

    return curvature, signed_curvature, radius


def identify_corners(
    lat,
    lon,
    threshold: float = 0.006,
    min_corner_length: float = 15,
    min_gap: float = 80,
    pos_smooth_window: int = 15,
    curv_smooth_window: int = 30,
) -> list[Corner]:
    """Identify corners from GPS coordinates in degrees. The threshold is in inverse metres, and
    nearby turns in the same direction merge across gaps shorter than min_gap metres.
    """
    lat = np.array(lat, dtype=np.float64)
    lon = np.array(lon, dtype=np.float64)

    # Filter out invalid GPS samples (e.g. iRacing reports (0,0) before car is on track)
    valid = (lat != 0.0) | (lon != 0.0)
    if not np.all(valid):
        lat = lat[valid]
        lon = lon[valid]

    x, y = gps_to_local_xy(lat, lon)

    dx = np.diff(x, prepend=x[0])
    dy = np.diff(y, prepend=y[0])
    distance = np.cumsum(np.sqrt(dx**2 + dy**2))

    curvature, signed_curvature, _ = compute_curvature(
        x, y, pos_smooth_window=pos_smooth_window, curv_smooth_window=curv_smooth_window
    )

    return identify_corners_from_curvature(
        distance=distance,
        curvature=curvature,
        signed_curvature=signed_curvature,
        threshold=threshold,
        min_corner_length=min_corner_length,
        min_gap=min_gap,
    )


def identify_corners_from_curvature(
    distance, curvature, signed_curvature, threshold=0.006, min_corner_length=15, min_gap=80
) -> list[Corner]:
    distance = np.array(distance)
    curvature = np.array(curvature)
    signed_curvature = np.array(signed_curvature)

    in_corner = curvature > threshold

    direction = np.sign(signed_curvature)

    # Find corner boundaries (transitions) - split on direction change too
    corners = []
    corner_start = None
    corner_direction = None

    for i in range(len(in_corner)):
        if in_corner[i]:
            current_dir = direction[i]

            if corner_start is None:
                corner_start = i
                corner_direction = current_dir
            elif current_dir != corner_direction and current_dir != 0:
                corner_end = i - 1
                corner_length = distance[corner_end] - distance[corner_start]

                if corner_length >= min_corner_length:
                    apex_idx = corner_start + np.argmax(curvature[corner_start : corner_end + 1])
                    corners.append(
                        Corner(
                            id=0,  # Will be set after merging
                            name="",  # Will be set after merging
                            direction="L" if corner_direction > 0 else "R",  # type: ignore[operator]
                            start_idx=corner_start,
                            end_idx=corner_end,
                            start_dist=float(distance[corner_start]),
                            end_dist=float(distance[corner_end]),
                            apex_idx=int(apex_idx),
                            apex_dist=float(distance[apex_idx]),
                            max_curvature=float(curvature[apex_idx]),
                        )
                    )

                corner_start = i
                corner_direction = current_dir

        elif corner_start is not None:
            corner_end = i - 1
            corner_length = distance[corner_end] - distance[corner_start]

            if corner_length >= min_corner_length:
                apex_idx = corner_start + np.argmax(curvature[corner_start : corner_end + 1])
                corners.append(
                    Corner(
                        id=0,  # Will be set after merging
                        name="",  # Will be set after merging
                        direction="L" if corner_direction > 0 else "R",  # type: ignore[operator]
                        start_idx=corner_start,
                        end_idx=corner_end,
                        start_dist=float(distance[corner_start]),
                        end_dist=float(distance[corner_end]),
                        apex_idx=int(apex_idx),
                        apex_dist=float(distance[apex_idx]),
                        max_curvature=float(curvature[apex_idx]),
                    )
                )
            corner_start = None
            corner_direction = None

    if corner_start is not None:
        corner_end = len(distance) - 1
        corner_length = distance[corner_end] - distance[corner_start]
        if corner_length >= min_corner_length:
            apex_idx = corner_start + np.argmax(curvature[corner_start : corner_end + 1])
            corners.append(
                Corner(
                    id=0,  # Will be set after merging
                    name="",  # Will be set after merging
                    direction="L" if corner_direction > 0 else "R",  # type: ignore[operator]
                    start_idx=corner_start,
                    end_idx=corner_end,
                    start_dist=float(distance[corner_start]),
                    end_dist=float(distance[corner_end]),
                    apex_idx=int(apex_idx),
                    apex_dist=float(distance[apex_idx]),
                    max_curvature=float(curvature[apex_idx]),
                )
            )

    merged_corners: list[Corner] = []
    for corner in corners:
        if (
            merged_corners
            and (corner.start_dist - merged_corners[-1].end_dist) < min_gap
            and corner.direction == merged_corners[-1].direction
        ):
            prev = merged_corners[-1]
            prev.end_dist = corner.end_dist
            prev.end_idx = corner.end_idx
            if corner.max_curvature > prev.max_curvature:
                prev.apex_dist = corner.apex_dist
                prev.apex_idx = corner.apex_idx
                prev.max_curvature = corner.max_curvature
        else:
            merged_corners.append(
                Corner(
                    id=corner.id,
                    name=corner.name,
                    direction=corner.direction,
                    start_idx=corner.start_idx,
                    end_idx=corner.end_idx,
                    start_dist=corner.start_dist,
                    end_dist=corner.end_dist,
                    apex_idx=corner.apex_idx,
                    apex_dist=corner.apex_dist,
                    max_curvature=corner.max_curvature,
                )
            )

    for i, corner in enumerate(merged_corners):
        corner.id = i + 1
        corner.name = f"Turn {i + 1}"

    return merged_corners
