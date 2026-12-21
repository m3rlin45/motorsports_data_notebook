"""Channel extraction and lap filtering utilities."""

from __future__ import annotations

from typing import TYPE_CHECKING

import pandas as pd

if TYPE_CHECKING:
    import pyarrow as pa

    from ._types import LogFile


def _eligible_laps(laps: pd.DataFrame) -> pd.DataFrame:
    """Keep positive durations for full laps and laps without a type."""
    if "lap_time" not in laps:
        raise ValueError("Expected lap_time column in laps table")

    eligible = laps["lap_time"] > pd.Timedelta(0)
    if "lap_type" in laps:
        lap_type = laps["lap_type"]
        eligible &= lap_type.isna() | lap_type.isin(["full", ""])
    return laps.loc[eligible]


def find_best_lap(laps: pd.DataFrame) -> pd.Series | None:
    """Return the first fastest eligible lap, or None if there is none."""
    eligible = _eligible_laps(laps)
    if eligible.empty:
        return None
    return eligible.iloc[eligible["lap_time"].argmin()]


def get_best_lap(laps_df: pd.DataFrame) -> pd.Series:
    """Return the fastest eligible lap, raising ValueError if none exist."""
    best_lap = find_best_lap(laps_df)
    if best_lap is None:
        raise ValueError("No eligible timed laps found")
    return best_lap


def get_best_lap_channels(
    log: "LogFile",
    laps: pd.DataFrame,
    channel_names: list[str],
) -> tuple[pd.Series, dict[str, pa.Table]]:
    """Return the best eligible lap and Arrow channel tables at their native rates. Each table
    contains timecodes and the named value column.
    """
    best_lap = get_best_lap(laps)
    lap_num = int(best_lap["num"])
    channels = log.filter_by_lap(lap_num).select_channels(channel_names).channels
    return best_lap, channels


def get_top_laps(laps: pd.DataFrame, threshold_pct: float = 1.03) -> pd.DataFrame:
    """Return eligible laps within the threshold multiplier of the best time (1.03 means 103%). Return
    an empty table if none qualify.
    """
    eligible = _eligible_laps(laps)
    if eligible.empty:
        return eligible

    threshold_time = eligible["lap_time"].min() * threshold_pct
    top_laps: pd.DataFrame = eligible.loc[eligible["lap_time"] <= threshold_time]
    return top_laps
