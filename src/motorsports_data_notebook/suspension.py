"""Suspension velocity analysis module."""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import TYPE_CHECKING

import numpy as np
import pandas as pd

from ._util import get_channel_unit as _get_channel_unit
from ._util import validate_channel_names as _validate_channel_names

if TYPE_CHECKING:
    from ._types import LogFile


@dataclass
class MotionRatios:
    """Pot travel divided by wheel travel. This equals the damper-to-wheel ratio only when the pot is
    mounted on the damper.
    """

    front_left: float = 0.997
    front_right: float = 0.997
    rear_left: float = 0.768
    rear_right: float = 0.768

    @classmethod
    def toyota_86_zn6(cls) -> "MotionRatios":
        """Return default pot/wheel motion ratios for Toyota 86 ZN6."""
        return cls(
            front_left=0.997,
            front_right=0.997,
            rear_left=0.768,
            rear_right=0.768,
        )


@dataclass
class AxleShockCalibration:
    """Slopes measured with the spring and anti-roll bar removed. Points are [wheel_mm, damper_mm,
    sensor_mm]. The direct damper/wheel fit avoids compounding the errors of two slopes.
    """

    wheel_per_sensor: float
    damper_per_sensor: float
    damper_per_wheel_fit: float | None = None
    wheel_r2: float | None = None
    damper_r2: float | None = None
    damper_wheel_r2: float | None = None
    points: list[list[float]] = field(default_factory=list)
    excluded_points: list[int] = field(default_factory=list)

    @property
    def pot_per_wheel(self) -> float:
        """Pot travel per mm of wheel travel: the :class:`MotionRatios` value used in analysis."""
        return 1.0 / self.wheel_per_sensor

    @property
    def damper_per_wheel(self) -> float:
        """Damper travel per mm of wheel travel (the damper-to-wheel geometry ratio)."""
        if self.damper_per_wheel_fit is not None:
            return self.damper_per_wheel_fit
        return self.damper_per_sensor / self.wheel_per_sensor

    @property
    def damper_per_sensor_ratio(self) -> float:
        """Alias of :attr:`damper_per_sensor` (sensor-to-damper gain)."""
        return self.damper_per_sensor

    def describe(self) -> str:
        """One-line summary."""
        r2 = ""
        if self.wheel_r2 is not None and self.damper_r2 is not None:
            r2 = f", R² {self.wheel_r2:.3f}/{self.damper_r2:.3f}"
            if self.damper_wheel_r2 is not None:
                r2 += f"/{self.damper_wheel_r2:.3f}"
        return (
            f"pot/wheel {self.pot_per_wheel:.3f} (wheel/pot {self.wheel_per_sensor:.3f}), "
            f"damper/pot {self.damper_per_sensor:.3f}, damper/wheel "
            f"{self.damper_per_wheel:.3f}{r2}"
        )


@dataclass
class ShockCalibration:
    """Front and rear :class:`AxleShockCalibration` for one vehicle."""

    front: AxleShockCalibration
    rear: AxleShockCalibration

    def pot_wheel_ratios(self) -> MotionRatios:
        """Pot/wheel ratios as :class:`MotionRatios` for the suspension analysis."""
        f = self.front.pot_per_wheel
        r = self.rear.pot_per_wheel
        return MotionRatios(front_left=f, front_right=f, rear_left=r, rear_right=r)

    def describe(self) -> str:
        """Summary of both axles."""
        return f"front: {self.front.describe()} | rear: {self.rear.describe()}"


@dataclass
class VelocityRanges:

    friction: float = 5.0
    slow: float = 25.0
    fast: float = 200.0


@dataclass
class CornerVelocityData:

    corner_name: str
    velocity: np.ndarray
    bin_edges: np.ndarray
    bin_centers: np.ndarray
    histogram: np.ndarray
    skew: float
    kurtosis: float
    mean: float
    std: float
    pct_friction: float
    pct_slow_bump: float
    pct_slow_rebound: float
    pct_fast_bump: float
    pct_fast_rebound: float
    pct_curb: float
    pct_zero_bin: float


@dataclass
class VelocityHistogramResult:

    front_left: CornerVelocityData
    front_right: CornerVelocityData
    rear_left: CornerVelocityData
    rear_right: CornerVelocityData
    velocity_ranges: VelocityRanges = field(default_factory=VelocityRanges)


# Default channel names for suspension analysis
SUSPENSION_CHANNEL_NAMES = {
    "shock_fl": "LF_Shock_Pot",
    "shock_fr": "RF_Shock_Pot",
    "shock_rl": "LR_Shock_Pot",
    "shock_rr": "RR_Shock_Pot",
}


def compute_shock_velocity(
    displacement: np.ndarray,
    timecodes: np.ndarray,
    smoothing_window: int = 5,
) -> np.ndarray:
    """Differentiate pot displacement in mm on the millisecond clock. Return mm/s, positive in
    compression. Use a smoothing window of 1 to disable smoothing.
    """
    # Convert timecodes from ms to seconds for proper velocity units
    time_seconds = timecodes / 1000.0

    # Compute velocity using numpy gradient (handles varying sample rates)
    velocity: np.ndarray = np.gradient(displacement, time_seconds)

    if smoothing_window > 1 and len(velocity) >= smoothing_window:
        kernel = np.ones(smoothing_window) / smoothing_window
        # Use 'same' mode and handle edges by padding
        velocity_padded = np.pad(
            velocity, (smoothing_window // 2, smoothing_window // 2), mode="edge"
        )
        velocity = np.asarray(np.convolve(velocity_padded, kernel, mode="valid"))

    return velocity


def compute_wheel_velocity(
    shock_velocity: np.ndarray,
    motion_ratio: float,
) -> np.ndarray:
    """Divide pot velocity in mm/s by pot travel per unit wheel travel. Return wheel velocity in mm/s."""
    return shock_velocity / motion_ratio


def compute_velocity_histogram(
    velocity: np.ndarray,
    bin_size: float = 5.0,
    max_velocity: float = 300.0,
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """Return percentages, edges and centres for a histogram with one bin centred on zero. Velocities
    and bin size are in mm/s.
    """
    # Create zero-centered bins
    # Bins are arranged so that zero is at the center of a bin
    # e.g., with bin_size=10: edges at -5, 5, 15, ... so centers are at 0, 10, 20, ...
    half_bin = bin_size / 2
    # Create edges: -max - half_bin, ..., -half_bin, half_bin, ..., max + half_bin
    positive_edges = np.arange(half_bin, max_velocity + bin_size, bin_size)
    negative_edges = -positive_edges[::-1]
    bin_edges = np.concatenate([negative_edges, positive_edges])

    # Clip velocities to the histogram range
    clipped_velocity = np.clip(velocity, -max_velocity, max_velocity)

    counts, _ = np.histogram(clipped_velocity, bins=bin_edges)

    total_samples = len(velocity)
    if total_samples > 0:
        histogram = counts / total_samples * 100.0
    else:
        histogram = counts.astype(float)

    bin_centers = (bin_edges[:-1] + bin_edges[1:]) / 2

    return histogram, bin_edges, bin_centers


def compute_velocity_stats(
    velocity: np.ndarray,
    ranges: VelocityRanges,
) -> dict[str, float]:
    n = len(velocity)
    if n == 0:
        return {
            "skew": 0.0,
            "kurtosis": 0.0,
            "mean": 0.0,
            "std": 0.0,
            "pct_friction": 0.0,
            "pct_slow_bump": 0.0,
            "pct_slow_rebound": 0.0,
            "pct_fast_bump": 0.0,
            "pct_fast_rebound": 0.0,
            "pct_curb": 0.0,
        }

    mean = float(np.mean(velocity))
    std = float(np.std(velocity))

    if std > 0:
        centered = velocity - mean
        skew = float(np.mean((centered / std) ** 3))
        kurtosis = float(np.mean((centered / std) ** 4) - 3)  # Excess kurtosis
    else:
        skew = 0.0
        kurtosis = 0.0

    abs_velocity = np.abs(velocity)

    # Friction range: |v| < friction threshold
    friction_mask = abs_velocity < ranges.friction
    pct_friction = float(np.sum(friction_mask) / n * 100)

    # Slow range: friction <= |v| < slow
    slow_mask = (abs_velocity >= ranges.friction) & (abs_velocity < ranges.slow)
    slow_bump_mask = slow_mask & (velocity > 0)
    slow_rebound_mask = slow_mask & (velocity < 0)
    pct_slow_bump = float(np.sum(slow_bump_mask) / n * 100)
    pct_slow_rebound = float(np.sum(slow_rebound_mask) / n * 100)

    # Fast range: slow <= |v| < fast
    fast_mask = (abs_velocity >= ranges.slow) & (abs_velocity < ranges.fast)
    fast_bump_mask = fast_mask & (velocity > 0)
    fast_rebound_mask = fast_mask & (velocity < 0)
    pct_fast_bump = float(np.sum(fast_bump_mask) / n * 100)
    pct_fast_rebound = float(np.sum(fast_rebound_mask) / n * 100)

    # Curb range: |v| >= fast
    curb_mask = abs_velocity >= ranges.fast
    pct_curb = float(np.sum(curb_mask) / n * 100)

    return {
        "skew": skew,
        "kurtosis": kurtosis,
        "mean": mean,
        "std": std,
        "pct_friction": pct_friction,
        "pct_slow_bump": pct_slow_bump,
        "pct_slow_rebound": pct_slow_rebound,
        "pct_fast_bump": pct_fast_bump,
        "pct_fast_rebound": pct_fast_rebound,
        "pct_curb": pct_curb,
    }


def _channels_are_velocity(log: "LogFile", channel_name: str) -> bool:
    """Check if shock channel contains velocity data (vs displacement)."""
    table = log.channels.get(channel_name)
    if table is None:
        return False
    return "/s" in _get_channel_unit(table, channel_name)  # m/s, mm/s, etc.


def _build_corner_data(
    velocity_mms: np.ndarray,
    corner_name: str,
    bin_size: float,
    max_velocity: float,
    ranges: VelocityRanges,
) -> CornerVelocityData:
    """Build CornerVelocityData from velocity array in mm/s."""
    histogram, bin_edges, bin_centers = compute_velocity_histogram(
        velocity_mms, bin_size, max_velocity
    )
    zero_bin_idx = int(np.argmin(np.abs(bin_centers)))
    pct_zero_bin = float(histogram[zero_bin_idx]) if len(histogram) > 0 else 0.0
    stats = compute_velocity_stats(velocity_mms, ranges)

    return CornerVelocityData(
        corner_name=corner_name,
        velocity=velocity_mms,
        bin_edges=bin_edges,
        bin_centers=bin_centers,
        histogram=histogram,
        pct_zero_bin=pct_zero_bin,
        **stats,
    )


def _process_corner(
    displacement: np.ndarray,
    timecodes: np.ndarray,
    motion_ratio: float,
    corner_name: str,
    smoothing_window: int,
    bin_size: float,
    max_velocity: float,
    ranges: VelocityRanges,
) -> CornerVelocityData:
    shock_velocity = compute_shock_velocity(displacement, timecodes, smoothing_window)
    wheel_velocity = compute_wheel_velocity(shock_velocity, motion_ratio)
    return _build_corner_data(wheel_velocity, corner_name, bin_size, max_velocity, ranges)


def _process_corner_velocity(
    velocity_ms: np.ndarray,
    corner_name: str,
    bin_size: float,
    max_velocity: float,
    ranges: VelocityRanges,
) -> CornerVelocityData:
    """Process a single corner when velocity is already in m/s (iRacing)."""
    return _build_corner_data(velocity_ms * 1000.0, corner_name, bin_size, max_velocity, ranges)


def analyze_suspension_velocity(
    log: "LogFile",
    channel_names: dict | None = None,
    motion_ratios: MotionRatios | None = None,
    velocity_ranges: VelocityRanges | None = None,
    smoothing_window: int = 5,
    bin_size: float = 10.0,
    max_velocity: float = 300.0,
) -> VelocityHistogramResult:
    """Analyze all four corners of a log filtered to one lap. Use pot/wheel ratios from the vehicle
    profile where available. The default ratios are for the Toyota 86 ZN6.
    """
    if channel_names is None:
        channel_names = SUSPENSION_CHANNEL_NAMES.copy()
    if motion_ratios is None:
        motion_ratios = MotionRatios.toyota_86_zn6()
    if velocity_ranges is None:
        velocity_ranges = VelocityRanges()

    required_keys = ["shock_fl", "shock_fr", "shock_rl", "shock_rr"]
    _validate_channel_names(channel_names, required_keys, "analyze_suspension_velocity")

    shock_fl_name = channel_names["shock_fl"]
    shock_fr_name = channel_names["shock_fr"]
    shock_rl_name = channel_names["shock_rl"]
    shock_rr_name = channel_names["shock_rr"]

    # Use libxrk 0.5.0 methods to select and resample channels
    aligned = (
        log.select_channels([shock_fl_name, shock_fr_name, shock_rl_name, shock_rr_name])
        .resample_to_channel(shock_fl_name)
        .channels
    )

    # Check if channels contain velocity data (iRacing) or displacement (AIM)
    is_velocity = _channels_are_velocity(log, shock_fl_name)

    if is_velocity:
        # Velocity channels (iRacing): convert m/s to mm/s, skip derivation
        fl_vel = aligned[shock_fl_name].column(shock_fl_name).to_numpy()
        fr_vel = aligned[shock_fr_name].column(shock_fr_name).to_numpy()
        rl_vel = aligned[shock_rl_name].column(shock_rl_name).to_numpy()
        rr_vel = aligned[shock_rr_name].column(shock_rr_name).to_numpy()

        fl_data = _process_corner_velocity(fl_vel, "FL", bin_size, max_velocity, velocity_ranges)
        fr_data = _process_corner_velocity(fr_vel, "FR", bin_size, max_velocity, velocity_ranges)
        rl_data = _process_corner_velocity(rl_vel, "RL", bin_size, max_velocity, velocity_ranges)
        rr_data = _process_corner_velocity(rr_vel, "RR", bin_size, max_velocity, velocity_ranges)
    else:
        # Displacement channels (AIM): derive pot velocity, apply pot/wheel ratios
        timecodes = aligned[shock_fl_name].column("timecodes").to_numpy()
        fl_disp = aligned[shock_fl_name].column(shock_fl_name).to_numpy()
        fr_disp = aligned[shock_fr_name].column(shock_fr_name).to_numpy()
        rl_disp = aligned[shock_rl_name].column(shock_rl_name).to_numpy()
        rr_disp = aligned[shock_rr_name].column(shock_rr_name).to_numpy()

        fl_data = _process_corner(
            fl_disp,
            timecodes,
            motion_ratios.front_left,
            "FL",
            smoothing_window,
            bin_size,
            max_velocity,
            velocity_ranges,
        )
        fr_data = _process_corner(
            fr_disp,
            timecodes,
            motion_ratios.front_right,
            "FR",
            smoothing_window,
            bin_size,
            max_velocity,
            velocity_ranges,
        )
        rl_data = _process_corner(
            rl_disp,
            timecodes,
            motion_ratios.rear_left,
            "RL",
            smoothing_window,
            bin_size,
            max_velocity,
            velocity_ranges,
        )
        rr_data = _process_corner(
            rr_disp,
            timecodes,
            motion_ratios.rear_right,
            "RR",
            smoothing_window,
            bin_size,
            max_velocity,
            velocity_ranges,
        )

    return VelocityHistogramResult(
        front_left=fl_data,
        front_right=fr_data,
        rear_left=rl_data,
        rear_right=rr_data,
        velocity_ranges=velocity_ranges,
    )


def analyze_suspension_velocity_multi_lap(
    log: "LogFile",
    lap_numbers: list[int],
    channel_names: dict | None = None,
    motion_ratios: MotionRatios | None = None,
    velocity_ranges: VelocityRanges | None = None,
    smoothing_window: int = 5,
    bin_size: float = 10.0,
    max_velocity: float = 300.0,
) -> VelocityHistogramResult:
    """Aggregate four-corner suspension histograms and statistics across the selected laps. Pot motion
    ratios convert the logged stroke velocities to wheel velocities.
    """
    if not lap_numbers:
        raise ValueError("lap_numbers cannot be empty")

    if channel_names is None:
        channel_names = SUSPENSION_CHANNEL_NAMES.copy()
    if motion_ratios is None:
        motion_ratios = MotionRatios.toyota_86_zn6()
    if velocity_ranges is None:
        velocity_ranges = VelocityRanges()

    required_keys = ["shock_fl", "shock_fr", "shock_rl", "shock_rr"]
    _validate_channel_names(channel_names, required_keys, "analyze_suspension_velocity_multi_lap")

    shock_fl_name = channel_names["shock_fl"]
    shock_fr_name = channel_names["shock_fr"]
    shock_rl_name = channel_names["shock_rl"]
    shock_rr_name = channel_names["shock_rr"]
    shock_names = [shock_fl_name, shock_fr_name, shock_rl_name, shock_rr_name]
    corner_labels = ["FL", "FR", "RL", "RR"]
    mr_values = [
        motion_ratios.front_left,
        motion_ratios.front_right,
        motion_ratios.rear_left,
        motion_ratios.rear_right,
    ]

    is_velocity = _channels_are_velocity(log, shock_fl_name)

    all_velocities: dict[str, list[np.ndarray]] = {c: [] for c in corner_labels}

    for lap_num in lap_numbers:
        try:
            lap_log = log.filter_by_lap(lap_num)
            aligned = (
                lap_log.select_channels(shock_names).resample_to_channel(shock_fl_name).channels
            )

            if is_velocity:
                # iRacing: channels are velocity in m/s, convert to mm/s
                for name, label in zip(shock_names, corner_labels):
                    vel_ms = aligned[name].column(name).to_numpy()
                    all_velocities[label].append(vel_ms * 1000.0)
            else:
                # AIM: channels are displacement in mm, derive velocity
                timecodes = aligned[shock_fl_name].column("timecodes").to_numpy()
                for name, label, mr in zip(shock_names, corner_labels, mr_values):
                    disp = aligned[name].column(name).to_numpy()
                    shock_vel = compute_shock_velocity(disp, timecodes, smoothing_window)
                    wheel_vel = compute_wheel_velocity(shock_vel, mr)
                    all_velocities[label].append(wheel_vel)

        except Exception:
            continue

    results = {}
    for label in corner_labels:
        vel_list = all_velocities[label]
        combined = np.concatenate(vel_list) if vel_list else np.array([])
        results[label] = _build_corner_data(
            combined, label, bin_size, max_velocity, velocity_ranges
        )

    return VelocityHistogramResult(
        front_left=results["FL"],
        front_right=results["FR"],
        rear_left=results["RL"],
        rear_right=results["RR"],
        velocity_ranges=velocity_ranges,
    )


def format_suspension_stats_table(
    result: VelocityHistogramResult,
) -> pd.DataFrame:
    corners = {
        "FL": result.front_left,
        "FR": result.front_right,
        "RL": result.rear_left,
        "RR": result.rear_right,
    }

    data = []
    for corner_name, corner_data in corners.items():
        data.append(
            {
                "Corner": corner_name,
                "Skew": corner_data.skew,
                "Kurtosis": corner_data.kurtosis,
                "Mean (mm/s)": corner_data.mean,
                "Std (mm/s)": corner_data.std,
                "Zero Bin %": corner_data.pct_zero_bin,
                "Friction %": corner_data.pct_friction,
                "Slow Bump %": corner_data.pct_slow_bump,
                "Slow Rebound %": corner_data.pct_slow_rebound,
                "Fast Bump %": corner_data.pct_fast_bump,
                "Fast Rebound %": corner_data.pct_fast_rebound,
                "Curb %": corner_data.pct_curb,
            }
        )

    return pd.DataFrame(data)


def format_symmetry_table(result: VelocityHistogramResult) -> pd.DataFrame:
    corners = {
        "FL": result.front_left,
        "FR": result.front_right,
        "RL": result.rear_left,
        "RR": result.rear_right,
    }

    data = []
    for corner_name, corner_data in corners.items():
        total_bump = corner_data.pct_slow_bump + corner_data.pct_fast_bump
        total_rebound = corner_data.pct_slow_rebound + corner_data.pct_fast_rebound
        symmetry = (
            total_bump / (total_bump + total_rebound) * 100
            if (total_bump + total_rebound) > 0
            else 50.0
        )

        data.append(
            {
                "Corner": corner_name,
                "Total Bump %": total_bump,
                "Total Rebound %": total_rebound,
                "Bump/Total %": symmetry,
                "Slow Bump %": corner_data.pct_slow_bump,
                "Slow Rebound %": corner_data.pct_slow_rebound,
                "Fast Bump %": corner_data.pct_fast_bump,
                "Fast Rebound %": corner_data.pct_fast_rebound,
            }
        )

    return pd.DataFrame(data)


def format_comparison_table(result: VelocityHistogramResult) -> pd.DataFrame:
    fl = result.front_left
    fr = result.front_right
    rl = result.rear_left
    rr = result.rear_right

    # Compute averages for each group
    # Left (FL + RL) vs Right (FR + RR)
    left_zero = (fl.pct_zero_bin + rl.pct_zero_bin) / 2
    right_zero = (fr.pct_zero_bin + rr.pct_zero_bin) / 2
    left_friction = (fl.pct_friction + rl.pct_friction) / 2
    right_friction = (fr.pct_friction + rr.pct_friction) / 2
    left_slow_bump = (fl.pct_slow_bump + rl.pct_slow_bump) / 2
    right_slow_bump = (fr.pct_slow_bump + rr.pct_slow_bump) / 2
    left_slow_rebound = (fl.pct_slow_rebound + rl.pct_slow_rebound) / 2
    right_slow_rebound = (fr.pct_slow_rebound + rr.pct_slow_rebound) / 2
    left_fast_bump = (fl.pct_fast_bump + rl.pct_fast_bump) / 2
    right_fast_bump = (fr.pct_fast_bump + rr.pct_fast_bump) / 2
    left_fast_rebound = (fl.pct_fast_rebound + rl.pct_fast_rebound) / 2
    right_fast_rebound = (fr.pct_fast_rebound + rr.pct_fast_rebound) / 2
    left_curb = (fl.pct_curb + rl.pct_curb) / 2
    right_curb = (fr.pct_curb + rr.pct_curb) / 2

    # Front (FL + FR) vs Rear (RL + RR)
    front_zero = (fl.pct_zero_bin + fr.pct_zero_bin) / 2
    rear_zero = (rl.pct_zero_bin + rr.pct_zero_bin) / 2
    front_friction = (fl.pct_friction + fr.pct_friction) / 2
    rear_friction = (rl.pct_friction + rr.pct_friction) / 2
    front_slow_bump = (fl.pct_slow_bump + fr.pct_slow_bump) / 2
    rear_slow_bump = (rl.pct_slow_bump + rr.pct_slow_bump) / 2
    front_slow_rebound = (fl.pct_slow_rebound + fr.pct_slow_rebound) / 2
    rear_slow_rebound = (rl.pct_slow_rebound + rr.pct_slow_rebound) / 2
    front_fast_bump = (fl.pct_fast_bump + fr.pct_fast_bump) / 2
    rear_fast_bump = (rl.pct_fast_bump + rr.pct_fast_bump) / 2
    front_fast_rebound = (fl.pct_fast_rebound + fr.pct_fast_rebound) / 2
    rear_fast_rebound = (rl.pct_fast_rebound + rr.pct_fast_rebound) / 2
    front_curb = (fl.pct_curb + fr.pct_curb) / 2
    rear_curb = (rl.pct_curb + rr.pct_curb) / 2

    data = [
        {
            "Comparison": "Left vs Right",
            "Zero Bin Diff": left_zero - right_zero,
            "Friction Diff": left_friction - right_friction,
            "Slow Bump Diff": left_slow_bump - right_slow_bump,
            "Slow Rebound Diff": left_slow_rebound - right_slow_rebound,
            "Fast Bump Diff": left_fast_bump - right_fast_bump,
            "Fast Rebound Diff": left_fast_rebound - right_fast_rebound,
            "Curb Diff": left_curb - right_curb,
        },
        {
            "Comparison": "Front vs Rear",
            "Zero Bin Diff": front_zero - rear_zero,
            "Friction Diff": front_friction - rear_friction,
            "Slow Bump Diff": front_slow_bump - rear_slow_bump,
            "Slow Rebound Diff": front_slow_rebound - rear_slow_rebound,
            "Fast Bump Diff": front_fast_bump - rear_fast_bump,
            "Fast Rebound Diff": front_fast_rebound - rear_fast_rebound,
            "Curb Diff": front_curb - rear_curb,
        },
    ]

    return pd.DataFrame(data)
