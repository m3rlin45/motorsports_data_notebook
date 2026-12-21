import numpy as np
import pyarrow as pa
import pytest

from motorsports_data_notebook._util import (
    clean_laps,
    detect_file_type,
    infer_channel_scale,
)


class TestInferChannelScale:

    def test_zero_to_one_scale(self):
        data = np.array([0.0, 0.25, 0.5, 0.75, 1.0])
        assert infer_channel_scale(data) == 1.0

    def test_zero_to_hundred_scale(self):
        data = np.array([0.0, 25.0, 50.0, 75.0, 100.0])
        assert infer_channel_scale(data) == 100.0

    def test_partial_zero_to_one(self):
        data = np.array([0.0, 0.1, 0.3, 0.5])
        assert infer_channel_scale(data) == 1.0

    def test_partial_zero_to_hundred(self):
        data = np.array([0.0, 10.0, 30.0, 60.0])
        assert infer_channel_scale(data) == 100.0

    def test_boundary_at_1_5(self):
        data = np.array([0.0, 1.5])
        assert infer_channel_scale(data) == 1.0

    def test_just_above_boundary(self):
        data = np.array([0.0, 1.6])
        assert infer_channel_scale(data) == 100.0

    def test_negative_values_use_abs(self):
        data = np.array([-0.5, 0.0, 0.5])
        assert infer_channel_scale(data) == 1.0

    def test_all_zeros(self):
        data = np.zeros(10)
        assert infer_channel_scale(data) == 1.0


class TestDetectFileType:

    def test_detect_aim_from_xrk_extension(self):
        assert detect_file_type("path/to/file.xrk") == "aim"

    def test_detect_aim_from_xrz_extension(self):
        assert detect_file_type("path/to/file.xrz") == "aim"

    def test_detect_ibt_from_extension(self):
        assert detect_file_type("path/to/file.ibt") == "ibt"

    def test_detect_ibt_from_extension_case_insensitive(self):
        assert detect_file_type("path/to/file.IBT") == "ibt"

    def test_detect_aim_from_xrk_extension_case_insensitive(self):
        assert detect_file_type("path/to/file.XRK") == "aim"

    def test_detect_ibt_from_magic_bytes(self):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100
        assert detect_file_type(ibt_bytes) == "ibt"

    def test_detect_aim_from_other_bytes(self):
        aim_bytes = b"\xff\x00\x00\x00" + b"\x00" * 100
        assert detect_file_type(aim_bytes) == "aim"

    def test_detect_aim_from_empty_bytes(self):
        assert detect_file_type(b"") == "aim"

    def test_detect_aim_from_short_bytes(self):
        assert detect_file_type(b"\x02\x00") == "aim"

    def test_detect_aim_from_unknown_extension(self):
        assert detect_file_type("path/to/file.txt") == "aim"

    def test_detect_bytearray_ibt(self):
        ibt_data = bytearray(b"\x02\x00\x00\x00" + b"\x00" * 100)
        assert detect_file_type(ibt_data) == "ibt"


class TestCleanLaps:

    def _make_laps(self, nums, start_times, end_times):
        return pa.table(
            {
                "num": pa.array(nums, type=pa.int64()),
                "start_time": pa.array(start_times, type=pa.int64()),
                "end_time": pa.array(end_times, type=pa.int64()),
            }
        )

    def test_removes_lap_zero(self):
        laps = self._make_laps(
            nums=[0, 1, 2, 3],
            start_times=[0, 60000, 120000, 180000],
            end_times=[60000, 120000, 180000, 240000],
        )
        result = clean_laps(laps)
        assert result.column("num").to_pylist() == [1, 2, 3]

    def test_deduplicates_lap_numbers(self):
        laps = self._make_laps(
            nums=[1, 1, 2],
            start_times=[0, 30000, 90000],
            end_times=[30000, 90000, 150000],
        )
        result = clean_laps(laps)
        nums = result.column("num").to_pylist()
        assert nums == [1, 2]
        assert result.column("start_time").to_pylist() == [30000, 90000]

    def test_empty_table_returns_unchanged(self):
        laps = self._make_laps([], [], [])
        result = clean_laps(laps)
        assert len(result) == 0

    def test_no_valid_laps_returns_original(self):
        laps = self._make_laps(
            nums=[0],
            start_times=[0],
            end_times=[60000],
        )
        result = clean_laps(laps)
        # Only lap 0 exists, would be removed — fallback returns original
        assert len(result) == 1


def test_clean_laps_keeps_lap_zero_when_asked() -> None:
    laps = pa.table(
        {
            "num": [0, 1, 2],
            "start_time": [0, 85000, 150000],
            "end_time": [85000, 150000, 215000],
            "lap_type": ["out", "full", "full"],
        }
    )
    assert clean_laps(laps).column("num").to_pylist() == [1, 2]
    assert clean_laps(laps, drop_lap_zero=False).column("num").to_pylist() == [0, 1, 2]


class TestPostProcessSessionProfile:

    @staticmethod
    def _log(speed_channel: str):
        import pyarrow as pa

        from libxrk.base import LogFile

        timecodes = pa.array([0, 1000, 2000], type=pa.int64())
        channels = {
            speed_channel: pa.table(
                {"timecodes": timecodes, speed_channel: pa.array([10.0, 10.0, 10.0])}
            ),
        }
        laps = pa.table(
            {
                "num": pa.array([1], type=pa.int32()),
                "start_time": pa.array([0], type=pa.int64()),
                "end_time": pa.array([3000], type=pa.int64()),
                "lap_type": pa.array(["full"]),
            }
        )
        return LogFile(
            channels=channels,
            laps=laps,
            metadata={"Logger ID": 8401203, "Vehicle": "KK-F"},
            file_name="CMD_KK-F_Tsukuba_Car_Race_a_0344.xrz",
        )

    def test_speed_channel_resolves_with_the_vehicle_name(self, monkeypatch):
        from motorsports_data_notebook import profiles
        from motorsports_data_notebook._util import _post_process_session

        seen = {}

        def fake_lookup(logger_id, vehicle=None):
            seen["args"] = (logger_id, vehicle)
            return profiles.VehicleProfile(name="Car", channel_names={"gps_speed": "Vehicle Speed"})

        monkeypatch.setattr(profiles, "get_profile_for_logger", fake_lookup)

        result = _post_process_session(self._log("Vehicle Speed"))

        assert seen["args"] == ("8401203", "KK-F")
        assert "speed_kmh" in result.channels
        assert "distance_m" in result.channels
        assert result.channels["speed_kmh"].column("speed_kmh").to_pylist() == [36.0, 36.0, 36.0]
