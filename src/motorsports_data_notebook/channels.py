"""Channel extraction and lap filtering utilities.

This module provides functions for finding best/top laps and extracting channel data
using the session loader's filtering and resampling methods.
"""

from __future__ import annotations

from typing import TYPE_CHECKING

import pandas as pd

if TYPE_CHECKING:
    import pyarrow as pa

    from ._types import LogFile


def _eligible_laps(laps: pd.DataFrame) -> pd.DataFrame:
    """Keep positive durations for full laps and laps without a type.

    Current AiM and iRacing parsers provide lap types, and load_session keeps
    full laps by default. A cleaned table may lack types, including for
    individual rows when merging tables with different schemas. Its first
    and last rows are eligible by the same rule as every other row.
    """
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
    """Extract best lap info and channels at their native timebases.

    Uses filter_by_lap and select_channels for efficient
    extraction without expensive merge operations.

    Parameters
    ----------
    log : LogFile
        The loaded log file with channels dict.
    laps : pd.DataFrame
        Loaded laps table with 'lap_time' (Timedelta) and 'num' columns.
    channel_names : list[str]
        Names of channels to extract.

    Returns
    -------
    tuple[pd.Series, dict[str, pa.Table]]
        (best_lap, channels) - best lap info and channel tables for that lap.
        Each channel table has columns: 'timecodes' (int64) and the channel value.

    Examples
    --------
    >>> best_lap, channels = get_best_lap_channels(log, laps, ["GPS Latitude", "GPS Longitude", "speed_kmh"])
    >>> lat = channels["GPS Latitude"].column("GPS Latitude").to_numpy()
    """
    best_lap = get_best_lap(laps)
    lap_num = int(best_lap["num"])
    channels = log.filter_by_lap(lap_num).select_channels(channel_names).channels
    return best_lap, channels


def get_top_laps(laps: pd.DataFrame, threshold_pct: float = 1.03) -> pd.DataFrame:
    """Get laps within threshold percentage of best lap time.

    Uses the same eligibility rule as get_best_lap. Returns an empty table
    if no timed laps qualify.

    Parameters
    ----------
    laps : pd.DataFrame
        Laps table with 'lap_time' column (as Timedelta).
    threshold_pct : float, default=1.03
        Threshold as multiplier (e.g., 1.03 for within 103% of best).

    Returns
    -------
    pd.DataFrame
        DataFrame of qualifying laps.

    Examples
    --------
    >>> top_laps = get_top_laps(laps, threshold_pct=1.03)
    >>> print(f"Using {len(top_laps)} laps for analysis")
    """
    eligible = _eligible_laps(laps)
    if eligible.empty:
        return eligible

    threshold_time = eligible["lap_time"].min() * threshold_pct
    top_laps: pd.DataFrame = eligible.loc[eligible["lap_time"] <= threshold_time]
    return top_laps
