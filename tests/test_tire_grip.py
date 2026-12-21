from __future__ import annotations

import numpy as np
import pandas as pd
import plotly.graph_objects as go
import pyarrow as pa
import pytest

from helpers import MockLogFile, make_table_with_unit
from motorsports_data_notebook.tire_grip import (
    CornerTireGripData,
    TireGripResult,
    _compute_corner,
    _get_channel_unit,
    analyze_tire_grip,
    analyze_tire_grip_multi_lap,
    format_tire_grip_stats_table,
)
from motorsports_data_notebook.visualization import plot_tire_grip_scatter

_DEFAULT_CHANNEL_NAMES = {
    "lateral_g": "LateralAcc",
    "inline_g": "InlineAcc",
    "tpms_press_fl": "TPMS_Press_LF",
    "tpms_press_fr": "TPMS_Press_RF",
    "tpms_press_rl": "TPMS_Press_LR",
    "tpms_press_rr": "TPMS_Press_RR",
    "tpms_temp_fl": "TPMS_Temp_LF",
    "tpms_temp_fr": "TPMS_Temp_RF",
    "tpms_temp_rl": "TPMS_Temp_LR",
    "tpms_temp_rr": "TPMS_Temp_RR",
}


def _make_pressure_log(
    lateral: np.ndarray,
    inline: np.ndarray,
    press_fl: np.ndarray,
    press_fr: np.ndarray,
    press_rl: np.ndarray,
    press_rr: np.ndarray,
) -> MockLogFile:
    n = len(lateral)
    timecodes = np.arange(0, n * 10, 10, dtype=np.int64)
    channels = {
        "LateralAcc": make_table_with_unit(timecodes, "LateralAcc", lateral, "g"),
        "InlineAcc": make_table_with_unit(timecodes, "InlineAcc", inline, "g"),
        "TPMS_Press_LF": make_table_with_unit(timecodes, "TPMS_Press_LF", press_fl, "bar"),
        "TPMS_Press_RF": make_table_with_unit(timecodes, "TPMS_Press_RF", press_fr, "bar"),
        "TPMS_Press_LR": make_table_with_unit(timecodes, "TPMS_Press_LR", press_rl, "bar"),
        "TPMS_Press_RR": make_table_with_unit(timecodes, "TPMS_Press_RR", press_rr, "bar"),
    }
    return MockLogFile(channels=channels)


def _make_temperature_log(
    lateral: np.ndarray,
    inline: np.ndarray,
    temp_fl: np.ndarray,
    temp_fr: np.ndarray,
    temp_rl: np.ndarray,
    temp_rr: np.ndarray,
) -> MockLogFile:
    n = len(lateral)
    timecodes = np.arange(0, n * 10, 10, dtype=np.int64)
    channels = {
        "LateralAcc": make_table_with_unit(timecodes, "LateralAcc", lateral, "g"),
        "InlineAcc": make_table_with_unit(timecodes, "InlineAcc", inline, "g"),
        "TPMS_Temp_LF": make_table_with_unit(timecodes, "TPMS_Temp_LF", temp_fl, "C"),
        "TPMS_Temp_RF": make_table_with_unit(timecodes, "TPMS_Temp_RF", temp_fr, "C"),
        "TPMS_Temp_LR": make_table_with_unit(timecodes, "TPMS_Temp_LR", temp_rl, "C"),
        "TPMS_Temp_RR": make_table_with_unit(timecodes, "TPMS_Temp_RR", temp_rr, "C"),
    }
    return MockLogFile(channels=channels)


class TestAnalyzeTireGrip:

    def test_pressure_mode(self):
        n = 100
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        press = np.random.normal(32.0, 0.5, n)
        log = _make_pressure_log(lateral, inline, press, press, press, press)

        result = analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="pressure")

        assert isinstance(result, TireGripResult)
        assert isinstance(result.front_left, CornerTireGripData)
        assert isinstance(result.front_right, CornerTireGripData)
        assert isinstance(result.rear_left, CornerTireGripData)
        assert isinstance(result.rear_right, CornerTireGripData)
        assert result.metric_mode == "pressure"
        assert result.metric_unit == "bar"
        assert result.accel_unit == "g"

    def test_temperature_mode(self):
        n = 100
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        temp = np.random.normal(180.0, 5.0, n)
        log = _make_temperature_log(lateral, inline, temp, temp, temp, temp)

        result = analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="temperature")

        assert isinstance(result, TireGripResult)
        assert result.metric_mode == "temperature"
        assert result.metric_unit == "C"
        assert result.accel_unit == "g"
        assert result.front_left.corner_name == "FL"
        assert result.rear_right.corner_name == "RR"

    def test_total_g_computation(self):
        n = 50
        lateral = np.full(n, 3.0)
        inline = np.full(n, 4.0)
        press = np.full(n, 30.0)
        log = _make_pressure_log(lateral, inline, press, press, press, press)

        result = analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="pressure")

        np.testing.assert_array_almost_equal(result.front_left.total_g, np.full(n, 5.0))
        np.testing.assert_array_almost_equal(result.front_right.total_g, np.full(n, 5.0))
        np.testing.assert_array_almost_equal(result.rear_left.total_g, np.full(n, 5.0))
        np.testing.assert_array_almost_equal(result.rear_right.total_g, np.full(n, 5.0))
        assert result.front_left.mean_g == pytest.approx(5.0)

    def test_missing_channel_raises(self):
        log = MockLogFile(channels={})

        with pytest.raises(KeyError):
            analyze_tire_grip(log, {}, metric_mode="pressure")

    def test_invalid_metric_mode(self):
        log = MockLogFile(channels={})

        with pytest.raises(ValueError, match="metric_mode must be"):
            analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="invalid")

    def test_empty_data(self):
        channels = {
            "LateralAcc": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "LateralAcc": pa.array([], type=pa.float64()),
                }
            ),
            "InlineAcc": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "InlineAcc": pa.array([], type=pa.float64()),
                }
            ),
            "TPMS_Press_LF": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "TPMS_Press_LF": pa.array([], type=pa.float64()),
                }
            ),
            "TPMS_Press_RF": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "TPMS_Press_RF": pa.array([], type=pa.float64()),
                }
            ),
            "TPMS_Press_LR": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "TPMS_Press_LR": pa.array([], type=pa.float64()),
                }
            ),
            "TPMS_Press_RR": pa.table(
                {
                    "timecodes": pa.array([], type=pa.int64()),
                    "TPMS_Press_RR": pa.array([], type=pa.float64()),
                }
            ),
        }
        log = MockLogFile(channels=channels)

        result = analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="pressure")

        assert result.front_left.mean_g == pytest.approx(0.0)
        assert result.front_left.std_g == pytest.approx(0.0)
        assert result.front_left.mean_metric == pytest.approx(0.0)
        assert result.front_left.std_metric == pytest.approx(0.0)
        assert len(result.front_left.total_g) == 0
        assert len(result.front_left.tire_metric) == 0
        assert len(result.front_left.bucket_centers) == 0
        assert len(result.front_left.bucket_values) == 0
        assert len(result.front_left.bucket_counts) == 0


class TestPlotTireGripScatter:

    def _make_result(self, metric_mode: str = "pressure") -> TireGripResult:
        n = 50
        total_g = np.random.uniform(0.5, 2.0, n)
        tire_metric = np.random.uniform(30.0, 35.0, n)
        metric_unit = "bar" if metric_mode == "pressure" else "C"
        bucket_centers = np.array([31.0, 32.0, 33.0, 34.0])
        bucket_values = np.array([1.5, 1.8, 1.6, 1.7])
        bucket_counts = np.array([10, 15, 12, 13], dtype=np.int64)

        corners = {}
        for name in ("FL", "FR", "RL", "RR"):
            corners[name] = CornerTireGripData(
                corner_name=name,
                total_g=total_g.copy(),
                tire_metric=tire_metric.copy(),
                mean_g=float(np.mean(total_g)),
                mean_metric=float(np.mean(tire_metric)),
                std_g=float(np.std(total_g)),
                std_metric=float(np.std(tire_metric)),
                bucket_centers=bucket_centers.copy(),
                bucket_values=bucket_values.copy(),
                bucket_counts=bucket_counts.copy(),
                percentile=99.9,
            )

        return TireGripResult(
            front_left=corners["FL"],
            front_right=corners["FR"],
            rear_left=corners["RL"],
            rear_right=corners["RR"],
            metric_mode=metric_mode,
            metric_unit=metric_unit,
            accel_unit="g",
        )

    def test_returns_figure(self):
        result = self._make_result()

        fig = plot_tire_grip_scatter(result)

        assert isinstance(fig, go.Figure)

    def test_four_subplots(self):
        result = self._make_result()

        fig = plot_tire_grip_scatter(result)

        assert len(fig.data) == 4

    def test_traces_are_lines(self):
        result = self._make_result()

        fig = plot_tire_grip_scatter(result)

        for trace in fig.data:
            assert trace.mode == "lines+markers"
            assert len(trace.x) == 4  # 4 bucket centers

    def test_axis_labels_pressure_mode(self):
        result = self._make_result(metric_mode="pressure")

        fig = plot_tire_grip_scatter(result)

        x_axis_titles = []
        for key, val in fig.layout.to_plotly_json().items():
            if key.startswith("xaxis") and isinstance(val, dict) and "title" in val:
                title = val["title"]
                if isinstance(title, dict):
                    x_axis_titles.append(title.get("text", ""))
                else:
                    x_axis_titles.append(str(title))

        assert any(
            "Pressure" in t for t in x_axis_titles
        ), f"Expected 'Pressure' in x-axis labels, got: {x_axis_titles}"

    def test_axis_labels_temperature_mode(self):
        result = self._make_result(metric_mode="temperature")

        fig = plot_tire_grip_scatter(result)

        x_axis_titles = []
        for key, val in fig.layout.to_plotly_json().items():
            if key.startswith("xaxis") and isinstance(val, dict) and "title" in val:
                title = val["title"]
                if isinstance(title, dict):
                    x_axis_titles.append(title.get("text", ""))
                else:
                    x_axis_titles.append(str(title))

        assert any(
            "Temperature" in t for t in x_axis_titles
        ), f"Expected 'Temperature' in x-axis labels, got: {x_axis_titles}"


class TestFormatTireGripStatsTable:

    def _make_result(self, metric_mode: str = "pressure") -> TireGripResult:
        metric_unit = "bar" if metric_mode == "pressure" else "C"

        corners = {}
        for name in ("FL", "FR", "RL", "RR"):
            corners[name] = CornerTireGripData(
                corner_name=name,
                total_g=np.array([1.0, 1.5, 2.0]),
                tire_metric=np.array([32.0, 32.5, 33.0]),
                mean_g=1.5,
                mean_metric=32.5,
                std_g=0.5,
                std_metric=0.5,
                bucket_centers=np.array([32.25, 32.75]),
                bucket_values=np.array([1.8, 1.9]),
                bucket_counts=np.array([1, 2], dtype=np.int64),
                percentile=99.9,
            )

        return TireGripResult(
            front_left=corners["FL"],
            front_right=corners["FR"],
            rear_left=corners["RL"],
            rear_right=corners["RR"],
            metric_mode=metric_mode,
            metric_unit=metric_unit,
            accel_unit="g",
        )

    def test_returns_dataframe(self):
        result = self._make_result()

        df = format_tire_grip_stats_table(result)

        assert isinstance(df, pd.DataFrame)
        assert len(df) == 4
        assert "Corner" in df.columns
        assert "Mean Accel (g)" in df.columns
        assert "Std Accel (g)" in df.columns

    def test_pressure_columns(self):
        result = self._make_result(metric_mode="pressure")

        df = format_tire_grip_stats_table(result)

        pressure_cols = [col for col in df.columns if "Pressure" in col]
        assert len(pressure_cols) == 2  # Mean Pressure and Std Pressure
        assert any("Mean Pressure" in col for col in df.columns)
        assert any("Std Pressure" in col for col in df.columns)

    def test_temperature_columns(self):
        result = self._make_result(metric_mode="temperature")

        df = format_tire_grip_stats_table(result)

        temp_cols = [col for col in df.columns if "Temperature" in col]
        assert len(temp_cols) == 2  # Mean Temperature and Std Temperature
        assert any("Mean Temperature" in col for col in df.columns)
        assert any("Std Temperature" in col for col in df.columns)

    def test_corner_names(self):
        result = self._make_result()

        df = format_tire_grip_stats_table(result)

        corner_values = df["Corner"].tolist()
        assert corner_values == ["FL", "FR", "RL", "RR"]

    def test_values_match_input(self):
        result = self._make_result()

        df = format_tire_grip_stats_table(result)

        # All corners have the same values in our test fixture
        for _, row in df.iterrows():
            assert row["Mean Accel (g)"] == pytest.approx(1.5)
            assert row["Std Accel (g)"] == pytest.approx(0.5)


class TestBucketComputation:

    def test_bucket_computation(self):
        n = 100
        tire_metric = np.linspace(0, 9, n)
        total_g = tire_metric + 1.0

        result = _compute_corner(
            total_g,
            tire_metric,
            "FL",
            num_buckets=10,
            percentile=100.0,
            min_count=1,
        )

        assert len(result.bucket_centers) == 10
        assert len(result.bucket_values) == 10
        assert len(result.bucket_counts) == 10
        assert result.percentile == 100.0

        assert result.bucket_values[-1] == pytest.approx(10.0, abs=0.2)
        assert result.bucket_values[0] == pytest.approx(1.9, abs=0.2)

    def test_min_count_filtering(self):
        tire_metric = np.array([1.0, 1.0, 1.0, 1.0, 1.0, 10.0])
        total_g = np.array([0.5, 0.6, 0.7, 0.8, 0.9, 2.0])

        result = _compute_corner(
            total_g,
            tire_metric,
            "FL",
            num_buckets=5,
            percentile=99.9,
            min_count=3,
        )

        # Only the bucket containing the 5 clustered points should survive
        assert len(result.bucket_centers) == 1
        assert result.bucket_counts[0] == 5

    def test_custom_percentile_p50(self):
        n = 100
        tire_metric = np.full(n, 5.0)  # All same metric -> 1 bucket
        total_g = np.arange(1, n + 1, dtype=float)

        result = _compute_corner(
            total_g,
            tire_metric,
            "FL",
            num_buckets=1,
            percentile=50.0,
            min_count=1,
        )

        assert len(result.bucket_values) == 1
        assert result.bucket_values[0] == pytest.approx(np.median(total_g), abs=0.1)
        assert result.percentile == 50.0

    def test_pressure_mode_has_buckets(self):
        n = 100
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        press = np.random.normal(32.0, 0.5, n)
        log = _make_pressure_log(lateral, inline, press, press, press, press)

        result = analyze_tire_grip(log, _DEFAULT_CHANNEL_NAMES, metric_mode="pressure")

        for corner in (result.front_left, result.front_right, result.rear_left, result.rear_right):
            assert len(corner.bucket_centers) > 0
            assert len(corner.bucket_values) == len(corner.bucket_centers)
            assert len(corner.bucket_counts) == len(corner.bucket_centers)
            assert corner.percentile == 99.9


class TestAnalyzeTireGripMultiLap:

    def test_multi_lap_aggregates_data(self):
        n = 50
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        press = np.random.normal(32.0, 0.5, n)
        log = _make_pressure_log(lateral, inline, press, press, press, press)

        result = analyze_tire_grip_multi_lap(
            log, [1, 2, 3], _DEFAULT_CHANNEL_NAMES, metric_mode="pressure"
        )

        assert isinstance(result, TireGripResult)
        assert len(result.front_left.total_g) == n * 3
        assert len(result.front_left.tire_metric) == n * 3
        assert result.metric_mode == "pressure"
        assert result.metric_unit == "bar"
        assert result.accel_unit == "g"

    def test_multi_lap_empty_raises(self):
        log = MockLogFile(channels={})

        with pytest.raises(ValueError, match="lap_numbers cannot be empty"):
            analyze_tire_grip_multi_lap(log, [], _DEFAULT_CHANNEL_NAMES)

    def test_multi_lap_invalid_metric_mode(self):
        log = MockLogFile(channels={})

        with pytest.raises(ValueError, match="metric_mode must be"):
            analyze_tire_grip_multi_lap(log, [1], _DEFAULT_CHANNEL_NAMES, metric_mode="invalid")

    def test_multi_lap_has_buckets(self):
        n = 100
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        press = np.random.normal(32.0, 0.5, n)
        log = _make_pressure_log(lateral, inline, press, press, press, press)

        result = analyze_tire_grip_multi_lap(
            log, [1, 2], _DEFAULT_CHANNEL_NAMES, metric_mode="pressure"
        )

        for corner in (result.front_left, result.front_right, result.rear_left, result.rear_right):
            assert len(corner.bucket_centers) > 0
            assert len(corner.bucket_values) == len(corner.bucket_centers)
            assert len(corner.bucket_counts) == len(corner.bucket_centers)

    def test_multi_lap_temperature_mode(self):
        n = 50
        np.random.seed(42)
        lateral = np.random.normal(0.5, 0.3, n)
        inline = np.random.normal(0.2, 0.1, n)
        temp = np.random.normal(180.0, 5.0, n)
        log = _make_temperature_log(lateral, inline, temp, temp, temp, temp)

        result = analyze_tire_grip_multi_lap(
            log, [1, 2], _DEFAULT_CHANNEL_NAMES, metric_mode="temperature"
        )

        assert result.metric_mode == "temperature"
        assert result.metric_unit == "C"
        assert result.accel_unit == "g"
        assert len(result.front_left.total_g) == n * 2


class TestGetChannelUnit:

    def test_reads_unit_from_metadata(self):
        schema = pa.schema([pa.field("ch", pa.float64(), metadata={"units": "kPa"})])
        table = pa.table({"ch": [1.0, 2.0]}, schema=schema)

        assert _get_channel_unit(table, "ch") == "kPa"

    def test_returns_empty_when_no_metadata(self):
        table = pa.table({"ch": [1.0, 2.0]})

        assert _get_channel_unit(table, "ch") == ""

    def test_returns_empty_for_missing_field(self):
        table = pa.table({"ch": [1.0, 2.0]})

        assert _get_channel_unit(table, "nonexistent") == ""

    def test_returns_empty_when_units_key_missing(self):
        schema = pa.schema([pa.field("ch", pa.float64(), metadata={"desc": "test"})])
        table = pa.table({"ch": [1.0, 2.0]}, schema=schema)

        assert _get_channel_unit(table, "ch") == ""
