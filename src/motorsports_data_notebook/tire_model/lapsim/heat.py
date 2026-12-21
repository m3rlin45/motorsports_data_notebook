"""Run the tire heat chain on logged and simulated lap kinematics. Both feeds use the same per-corner
load and heat conventions.
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import TYPE_CHECKING

import numpy as np

from ..heat_input import DEFAULT_G_CLIP, ShareParams, share_heat_rate

if TYPE_CHECKING:
    from .solver import SimLap

CORNERS = ("fl", "fr", "rl", "rr")
COVERAGE_MIN = 0.98


@dataclass(frozen=True)
class LapBins:
    """One lap as 1 s means, the seconds counted from the lap's start."""

    dur_s: np.ndarray
    v_ms: np.ndarray
    lat_pos: np.ndarray  # right turns (they load the left tyres)
    lat_neg: np.ndarray
    long_pos: np.ndarray  # drive
    long_neg: np.ndarray  # braking
    lap_time_s: float

    @property
    def coverage(self) -> float:
        """Share of the lap's time that lies in a bin with samples."""
        return float(self.dur_s.sum() / self.lap_time_s) if self.lap_time_s > 0 else 0.0


def bin_1s(
    t: np.ndarray,
    v: np.ndarray,
    lat_g: np.ndarray,
    long_g: np.ndarray,
    t_start: float,
    t_end: float,
    *,
    g_clip: float = DEFAULT_G_CLIP,
    phase_s: float = 0.0,
    hard_invalid: bool = False,
) -> LapBins:
    """The samples with ``t_start ≤ t < t_end`` as 1 s means."""
    t = np.asarray(t, float)
    v = np.asarray(v, float)
    lat = np.asarray(lat_g, float)
    lng = np.asarray(long_g, float)
    lap_time = float(t_end - t_start)
    n = max(int(np.ceil(lap_time + phase_s - 1e-9)), 1)
    keep = (
        (not hard_invalid)
        & (t >= t_start)
        & (t < t_end)
        & np.isfinite(v)
        & np.isfinite(lat)
        & np.isfinite(lng)
    )
    b = np.clip(np.floor(t[keep] - t_start + phase_s).astype(np.int64), 0, n - 1)
    lat = np.clip(lat[keep], -g_clip, g_clip)
    lng = np.clip(lng[keep], -g_clip, g_clip)
    cnt = np.bincount(b, minlength=n).astype(float)

    def _mean(x: np.ndarray) -> np.ndarray:
        return np.asarray(np.bincount(b, weights=x, minlength=n) / np.maximum(cnt, 1.0))

    dur = np.ones(n)
    dur[-1] = lap_time + phase_s - (n - 1)
    dur[0] -= phase_s
    return LapBins(
        dur_s=np.where(cnt > 0, dur, 0.0),
        v_ms=_mean(v[keep]),
        lat_pos=_mean(np.maximum(lat, 0.0)),
        lat_neg=_mean(np.maximum(-lat, 0.0)),
        long_pos=_mean(np.maximum(lng, 0.0)),
        long_neg=_mean(np.maximum(-lng, 0.0)),
        lap_time_s=lap_time,
    )


def lap_heat(bins: LapBins, share: ShareParams) -> np.ndarray:
    """Lap-mean heat rate per tyre (``fl, fr, rl, rr``; G·m/s): the share
    model on the bins, weighted by what each bin stands for. NaN when the
    bins cover less than :data:`COVERAGE_MIN` of the lap."""
    if bins.coverage < COVERAGE_MIN:
        return np.full(len(CORNERS), np.nan)
    total = float(bins.dur_s.sum())
    return np.array(
        [
            float(
                np.sum(
                    share_heat_rate(
                        share,
                        bins.lat_pos,
                        bins.lat_neg,
                        bins.long_pos,
                        bins.long_neg,
                        bins.v_ms,
                        c,
                    )
                    * bins.dur_s
                )
                / total
            )
            for c in CORNERS
        ]
    )


def series_heat(
    t: np.ndarray,
    v: np.ndarray,
    lat_g: np.ndarray,
    long_g: np.ndarray,
    share: ShareParams,
    t_start: float,
    t_end: float,
    *,
    hard_invalid: bool = False,
) -> np.ndarray:
    """:func:`lap_heat` of :func:`bin_1s` of a series."""
    return lap_heat(bin_1s(t, v, lat_g, long_g, t_start, t_end, hard_invalid=hard_invalid), share)


#: A simulated lap is put on a clock this fine before it is binned, so
#: that a bin's mean is a mean over time (its steps are even in distance).
SIM_SERIES_HZ = 100.0


def sim_series(
    sim: "SimLap", *, hz: float = SIM_SERIES_HZ
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """A simulated lap as ``(t, v, lat_g, long_g)`` on an even clock from the lap's start: at each
    instant the values of the step the car is in.
    """
    t = (np.arange(int(np.floor(sim.lap_time_s * hz))) + 0.5) / hz
    ends = np.cumsum(sim.dt_s)
    step = np.minimum(np.searchsorted(ends, t, side="right"), len(ends) - 1)
    lat = sim.lat_g if sim.lat_tyre_g is None else sim.lat_tyre_g
    return t, sim.v_ms[step], lat[step], sim.long_sf_g[step]


def sim_heat(sim: "SimLap", share: ShareParams, *, hz: float = SIM_SERIES_HZ) -> np.ndarray:
    """Production's chain on a simulated lap: lap-mean heat rate per tyre
    (``fl, fr, rl, rr``; G·m/s), the seconds counted from the lap's
    start (:func:`sim_series`, :func:`bin_1s`, :func:`lap_heat`)."""
    t, v, lat, lng = sim_series(sim, hz=hz)
    return lap_heat(bin_1s(t, v, lat, lng, 0.0, sim.lap_time_s), share)


__all__ = [
    "CORNERS",
    "COVERAGE_MIN",
    "LapBins",
    "SIM_SERIES_HZ",
    "bin_1s",
    "lap_heat",
    "series_heat",
    "sim_heat",
    "sim_series",
]
