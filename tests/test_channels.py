"""Tests for channels module."""

from types import SimpleNamespace
from unittest.mock import MagicMock

import numpy as np
import pandas as pd
import pyarrow as pa
import pytest

from motorsports_data_notebook._util import MergedLogFile
from motorsports_data_notebook.channels import (
    get_best_lap,
    get_best_lap_channels,
    get_top_laps,
)


def _laps(seconds, lap_types=None):
    ends = np.cumsum(np.array(seconds) * 1000)
    laps = pd.DataFrame(
        {
            "num": range(1, len(seconds) + 1),
            "start_time": np.concatenate(([0], ends[:-1])),
            "end_time": ends,
            "lap_time": pd.to_timedelta(seconds, unit="s"),
        }
    )
    if lap_types is not None:
        laps["lap_type"] = lap_types
    return laps


@pytest.mark.parametrize(
    "durations, best, top",
    [([90], 1, [1]), ([92, 90], 2, [1, 2]), ([90, 92, 95], 1, [1, 2])],
)
def test_untyped_laps_are_eligible_regardless_of_position(durations, best, top):
    laps = _laps(durations)
    assert get_best_lap(laps)["num"] == best
    assert get_top_laps(laps)["num"].tolist() == top


def test_only_positive_timed_full_or_untyped_laps_are_eligible():
    laps = _laps(
        [50, 0, -1, 90, 92, 40, 88, 10],
        ["out", "full", "full", "full", "full", "in", "full", "partial"],
    )
    laps.loc[6, "lap_time"] = pd.NaT
    assert get_best_lap(laps)["num"] == 4
    assert get_top_laps(laps)["num"].tolist() == [4, 5]


@pytest.mark.parametrize(
    "laps", [_laps([60, 50], ["out", "in"]), _laps([0, -5], ["full", "full"]), _laps([90]).iloc[:0]]
)
def test_no_eligible_timed_lap(laps):
    with pytest.raises(ValueError, match="No eligible timed laps"):
        get_best_lap(laps)
    assert get_top_laps(laps).empty


def test_merged_sessions_keep_untyped_laps_eligible():
    first = SimpleNamespace(
        laps=pa.Table.from_pandas(_laps([90, 92])), metadata={}, file_name="first.xrz", channels={}
    )
    second = SimpleNamespace(
        laps=pa.Table.from_pandas(_laps([95, 96], ["full", "full"])),
        metadata={},
        file_name="second.xrz",
        channels={},
    )
    laps = MergedLogFile([first, second], offsets_ms=[0, 182_000]).laps.to_pandas()

    assert get_best_lap(laps)["num"] == 1
    assert get_top_laps(laps)["num"].tolist() == [1, 2]


class TestGetBestLapChannels:
    """Tests for get_best_lap_channels function."""

    def test_returns_best_lap_and_channels(self):
        """Should return best lap info and filtered channels."""
        # Create mock channels
        channels = {
            "speed": pa.table(
                {
                    "timecodes": pa.array([100, 200, 300], type=pa.int64()),
                    "speed": pa.array([10.0, 20.0, 30.0]),
                }
            )
        }

        # Create laps with lap 3 being fastest (58s vs 60s)
        laps = _laps([60, 60, 58, 60, 60], ["out", "full", "full", "full", "in"])

        # Create mock log with filter_by_lap and select_channels methods
        mock_log = MagicMock()
        mock_log.filter_by_lap.return_value = mock_log
        mock_log.select_channels.return_value = mock_log
        mock_log.channels = channels

        best_lap, result_channels = get_best_lap_channels(mock_log, laps, ["speed"])

        # Best lap should be lap 3 (index 2, fastest middle lap)
        assert best_lap["start_time"] == 120000
        assert best_lap["num"] == 3

        # Should have called filter_by_lap with lap number
        mock_log.filter_by_lap.assert_called_once_with(3)
        mock_log.select_channels.assert_called_once_with(["speed"])

        # Should return channels dict
        assert "speed" in result_channels


class TestGetTopLaps:
    """Tests for get_top_laps function."""

    def test_filters_by_threshold_with_lap_type(self):
        """Should return full laps within threshold of best."""
        laps = pd.DataFrame(
            {
                "lap_time": pd.to_timedelta([60, 61, 62, 63, 70, 65], unit="s"),
                "lap_type": ["out", "full", "full", "full", "full", "in"],
            }
        )

        # Full laps: 61, 62, 63, 70. Best is 61s.
        # 103% of 61 = 62.83, so 61, 62 pass
        result = get_top_laps(laps, threshold_pct=1.03)
        assert len(result) == 2

    def test_excludes_non_full_laps(self):
        """Non-full laps should be excluded when lap_type is present."""
        laps = pd.DataFrame(
            {
                "lap_time": pd.to_timedelta([50, 60, 60, 60, 50], unit="s"),
                "lap_type": ["out", "full", "full", "full", "in"],
            }
        )

        result = get_top_laps(laps, threshold_pct=1.5)
        # Only the 3 full laps should be included
        assert len(result) == 3
