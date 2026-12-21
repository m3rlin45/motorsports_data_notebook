from unittest.mock import MagicMock, patch

import numpy as np
import pandas as pd
import pyarrow as pa
import pytest

from motorsports_data_notebook.widgets import (
    load_session,
    LapPicker,
    SessionPicker,
    ChannelPicker,
    TireChannelPicker,
)

AIM_XRK_PATCH_PATH = "libxrk.aim_xrk"
IBT_PATCH_PATH = "libibt.ibt"
PROFILE_PATCH_PATH = "motorsports_data_notebook.profiles.get_profile_for_logger"


def _mock_iracing_profile():
    profile = MagicMock()
    profile.channel_names = {"gps_speed": "Speed"}
    return profile


@pytest.fixture
def mock_log_file():
    n_samples = 300
    timecodes = np.linspace(0, 180000, n_samples).astype(np.int64)  # 3 minutes of data
    gps_speed_values = np.random.uniform(20, 50, n_samples)  # m/s

    gps_speed_table = pa.table(
        {
            "timecodes": timecodes,
            "GPS Speed": gps_speed_values,
        }
    )

    laps_table = pa.table(
        {
            "num": [1, 2, 3],
            "start_time": [0, 60000, 120000],
            "end_time": [60000, 120000, 180000],
        }
    )

    mock_log = MagicMock()
    mock_log.channels = {"GPS Speed": gps_speed_table}
    mock_log.laps = laps_table
    mock_log.metadata = {}
    mock_log.file_name = "test.xrz"

    return mock_log


class TestLoadSession:

    def test_load_session_returns_log_file(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        assert result is mock_log_file

    def test_load_session_adds_speed_kmh_channel(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        assert "speed_kmh" in result.channels

    def test_load_session_speed_kmh_is_correct(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        speed_kmh_table = result.channels["speed_kmh"]
        speed_kmh_arr = speed_kmh_table.column("speed_kmh").to_numpy()

        gps_speed_arr = mock_log_file.channels["GPS Speed"].column("GPS Speed").to_numpy()

        expected = gps_speed_arr * 3.6
        np.testing.assert_array_almost_equal(speed_kmh_arr, expected, decimal=5)

    def test_load_session_adds_distance_m_channel(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        assert "distance_m" in result.channels

    def test_load_session_distance_resets_per_lap(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        distance_table = result.channels["distance_m"]
        distance_df = distance_table.to_pandas()

        timecodes = distance_df["timecodes"].values
        distance_m = distance_df["distance_m"].values

        laps_df = result.laps.to_pandas()
        for _, lap in laps_df.iterrows():
            lap_mask = (timecodes >= lap["start_time"]) & (timecodes <= lap["end_time"])
            lap_distances = distance_m[lap_mask]

            if len(lap_distances) > 0:
                assert lap_distances[0] == pytest.approx(0, abs=1)

    def test_load_session_adds_lap_time_column(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        laps_df = result.laps.to_pandas()
        assert "lap_time" in laps_df.columns

    def test_load_session_lap_time_is_timedelta(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        laps_df = result.laps.to_pandas()
        assert pd.api.types.is_timedelta64_dtype(laps_df["lap_time"])

    def test_load_session_lap_time_is_correct(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            result = load_session(b"fake_data")

        laps_df = result.laps.to_pandas()

        # Each lap should be 60 seconds
        for _, lap in laps_df.iterrows():
            expected_duration = lap["end_time"] - lap["start_time"]
            actual_duration = lap["lap_time"].total_seconds() * 1000
            assert actual_duration == pytest.approx(expected_duration, abs=1)

    def test_load_session_accepts_string_path(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file) as mock_aim_xrk:
            load_session("path/to/file.xrz")

        mock_aim_xrk.assert_called_once_with("path/to/file.xrz")

    def test_load_session_accepts_bytes(self, mock_log_file):
        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file) as mock_aim_xrk:
            load_session(b"file_content")

        mock_aim_xrk.assert_called_once_with(b"file_content")


class TestLoadSessionEdgeCases:

    def test_load_session_handles_missing_gps_speed(self):
        mock_log = MagicMock()
        mock_log.channels = {}
        mock_log.laps = pa.table(
            {
                "num": [1],
                "start_time": [0],
                "end_time": [60000],
            }
        )

        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log):
            result = load_session(b"fake_data")

        assert "speed_kmh" not in result.channels
        assert "distance_m" not in result.channels

    def test_load_session_handles_empty_laps(self):
        mock_log = MagicMock()
        gps_speed_table = pa.table(
            {
                "timecodes": np.array([0, 1000, 2000], dtype=np.int64),
                "GPS Speed": np.array([30.0, 35.0, 40.0]),
            }
        )
        mock_log.channels = {"GPS Speed": gps_speed_table}
        mock_log.laps = pa.table(
            {
                "num": pa.array([], type=pa.int64()),
                "start_time": pa.array([], type=pa.int64()),
                "end_time": pa.array([], type=pa.int64()),
            }
        )

        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log):
            result = load_session(b"fake_data")

        assert result is mock_log


@pytest.fixture
def sample_laps_df():
    return pd.DataFrame(
        {
            "num": [1, 2, 3, 4, 5],
            "start_time": [0, 60000, 120000, 180000, 240000],
            "end_time": [60000, 120000, 180000, 240000, 300000],
            "lap_time": pd.to_timedelta([65, 62, 58, 61, 70], unit="s"),
        }
    )


@pytest.fixture
def few_laps_df():
    """Create a laps DataFrame with only 2 laps."""
    return pd.DataFrame(
        {
            "num": [1, 2],
            "start_time": [0, 60000],
            "end_time": [60000, 120000],
            "lap_time": pd.to_timedelta([65, 62], unit="s"),
        }
    )


@pytest.fixture
def mock_ipywidgets():
    mock_widgets = MagicMock()

    def create_dropdown(**kwargs):
        mock_dropdown = MagicMock()
        mock_dropdown.value = kwargs.get("value")
        mock_dropdown.observe = MagicMock()
        return mock_dropdown

    mock_widgets.Dropdown.side_effect = create_dropdown
    mock_widgets.HTML.return_value = MagicMock()
    mock_widgets.VBox.return_value = MagicMock()
    return mock_widgets


class TestLapPicker:

    def test_preselects_fastest_lap(self, sample_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(sample_laps_df)

            # Lap 3 (index 2) has the fastest time (58s)
            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]
            assert call_kwargs["value"] == 2

    def test_selects_fastest_lap_even_if_first(self, sample_laps_df, mock_ipywidgets):
        modified_df = sample_laps_df.copy()
        modified_df.loc[0, "lap_time"] = pd.Timedelta(seconds=50)

        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(modified_df)

            # Lap 1 (index 0) is fastest — should be selected since
            # incomplete laps are already removed by clean_laps_table
            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]
            assert call_kwargs["value"] == 0

    def test_marks_fastest_lap_in_labels(self, sample_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(sample_laps_df)

            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]
            options = call_kwargs["options"]

            # Lap 3 (index 2) should have "fastest" in label
            assert "fastest" in options[2][0]
            assert "fastest" not in options[0][0]
            assert "fastest" not in options[1][0]
            assert "fastest" not in options[3][0]

    def test_validates_required_columns(self, mock_ipywidgets):
        invalid_df = pd.DataFrame({"num": [1, 2, 3]})

        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            with pytest.raises(ValueError, match="Missing required columns"):
                LapPicker(invalid_df)

    def test_validates_empty_dataframe(self, mock_ipywidgets):
        empty_df = pd.DataFrame(columns=["num", "start_time", "end_time", "lap_time"])

        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            with pytest.raises(ValueError, match="empty"):
                LapPicker(empty_df)

    def test_handles_few_laps(self, few_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(few_laps_df)

            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]
            assert call_kwargs["value"] == 1

            options = call_kwargs["options"]
            assert "fastest" in options[1][0]
            assert "fastest" not in options[0][0]

    def test_get_selected_lap_returns_correct_row(self, sample_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(sample_laps_df)
            # The picker defaults to lap 3 (index 2) which is the fastest middle lap
            selected = picker.get_selected_lap()

            assert selected["num"] == 3
            assert selected["start_time"] == 120000
            assert selected["end_time"] == 180000

    def test_lap_time_format_in_options(self, sample_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(sample_laps_df)

            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]
            options = call_kwargs["options"]

            # Lap 3 has 58 seconds = 0:58.000
            assert "0:58.000" in options[2][0]

    def test_update_laps_changes_options(self, sample_laps_df, mock_ipywidgets):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            picker = LapPicker(sample_laps_df)

            new_laps = pd.DataFrame(
                {
                    "num": [1, 2, 3],
                    "start_time": [0, 60000, 120000],
                    "end_time": [60000, 120000, 180000],
                    "lap_time": pd.to_timedelta([70, 55, 80], unit="s"),
                }
            )

            picker.update_laps(new_laps)

            assert len(picker._dropdown.options) == 3
            assert picker._dropdown.value == 1


@pytest.fixture
def mock_ipywidgets_session():
    mock_widgets = MagicMock()

    def create_dropdown(**kwargs):
        mock_dropdown = MagicMock()
        mock_dropdown.value = kwargs.get("value", 0)
        mock_dropdown.options = kwargs.get("options", [])
        mock_dropdown.disabled = kwargs.get("disabled", False)
        mock_dropdown.observe = MagicMock()
        return mock_dropdown

    def create_combobox(**kwargs):
        mock_combo = MagicMock()
        mock_combo.value = kwargs.get("value", "")
        mock_combo.options = kwargs.get("options", [])
        mock_combo.observe = MagicMock()
        return mock_combo

    mock_widgets.Dropdown.side_effect = create_dropdown
    mock_widgets.Combobox.side_effect = create_combobox
    mock_widgets.HTML.return_value = MagicMock()
    mock_widgets.HBox.return_value = MagicMock()
    mock_widgets.VBox.return_value = MagicMock()
    mock_widgets.Layout.return_value = MagicMock()
    mock_widgets.FileUpload.return_value = MagicMock()
    mock_widgets.FileUpload.return_value.observe = MagicMock()
    mock_widgets.FileUpload.return_value.value = None
    return mock_widgets


class TestSessionPicker:

    def test_loads_default_file_on_init(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")

            assert picker._log is not None
            assert picker._laps is not None

    def test_get_log_returns_loaded_log(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")
            log = picker.get_log()

            assert log is mock_log_file

    def test_get_laps_returns_dataframe(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")
            laps = picker.get_laps()

            assert isinstance(laps, pd.DataFrame)
            assert "num" in laps.columns
            assert "lap_time" in laps.columns

    def test_get_selected_lap_returns_series(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")
            selected = picker.get_selected_lap()

            assert isinstance(selected, pd.Series)
            assert "num" in selected.index
            assert "start_time" in selected.index
            assert "end_time" in selected.index

    def test_raises_error_when_no_session_loaded(self, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, side_effect=Exception("File not found")),
        ):
            picker = SessionPicker("nonexistent.xrz")

            with pytest.raises(RuntimeError, match="No session loaded"):
                picker.get_log()

            with pytest.raises(RuntimeError, match="No session loaded"):
                picker.get_laps()

            with pytest.raises(RuntimeError, match="No session loaded"):
                picker.get_selected_lap()

    def test_with_channel_mapping_creates_channel_picker(
        self, mock_log_file, mock_ipywidgets_session
    ):
        channel_mapping = {"throttle": "PPS", "brake": "BrakePress"}

        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz", channel_mapping=channel_mapping)

            assert picker._channel_picker is not None
            assert picker._channel_section is not None

    def test_without_channel_mapping_no_channel_picker(
        self, mock_log_file, mock_ipywidgets_session
    ):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")

            assert picker._channel_picker is None
            assert picker._channel_section is None

    def test_get_channel_names_returns_mapping(self, mock_log_file, mock_ipywidgets_session):
        channel_mapping = {"throttle": "PPS", "brake": "BrakePress"}

        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz", channel_mapping=channel_mapping)
            result = picker.get_channel_names()

            assert result == channel_mapping

    def test_get_channel_names_raises_without_mapping(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")

            with pytest.raises(RuntimeError, match="No channel_mapping provided"):
                picker.get_channel_names()

    def test_channel_picker_updates_on_file_load(self, mock_log_file, mock_ipywidgets_session):
        channel_mapping = {"throttle": "PPS"}

        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz", channel_mapping=channel_mapping)

            assert picker._channel_picker is not None
            assert "GPS Speed" in picker._channel_picker._available_channels


@pytest.fixture
def sample_available_channels():
    return [
        "GPS Latitude",
        "GPS Longitude",
        "GPS Speed",
        "PPS",
        "BrakePress",
        "LateralAcc",
        "SteerAngle",
        "speed_kmh",
        "distance_m",
    ]


@pytest.fixture
def sample_channel_mapping():
    return {
        "gps_latitude": "GPS Latitude",
        "gps_longitude": "GPS Longitude",
        "throttle": "PPS",
        "brake": "BrakePress",
    }


@pytest.fixture
def mock_ipywidgets_channel():
    mock_widgets = MagicMock()

    def create_combobox(**kwargs):
        mock_combo = MagicMock()
        mock_combo.value = kwargs.get("value", "")
        mock_combo.options = kwargs.get("options", [])
        mock_combo.observe = MagicMock()
        return mock_combo

    mock_widgets.Combobox.side_effect = create_combobox
    mock_widgets.HTML.return_value = MagicMock()
    mock_widgets.HBox.return_value = MagicMock()
    mock_widgets.VBox.return_value = MagicMock()
    mock_widgets.Layout.return_value = MagicMock()
    return mock_widgets


class TestChannelPicker:

    def test_initializes_with_default_mapping(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            assert len(picker._comboboxes) == len(sample_channel_mapping)
            assert "gps_latitude" in picker._comboboxes
            assert "throttle" in picker._comboboxes

    def test_get_channel_names_returns_current_values(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            result = picker.get_channel_names()

            assert result == sample_channel_mapping

    def test_get_unmatched_channels_returns_empty_when_all_valid(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            unmatched = picker.get_unmatched_channels()

            assert unmatched == []

    def test_get_unmatched_channels_returns_invalid_channels(
        self, sample_available_channels, mock_ipywidgets_channel
    ):
        mapping_with_invalid = {
            "gps_latitude": "GPS Latitude",
            "throttle": "InvalidChannel",  # Not in available_channels
        }

        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(mapping_with_invalid, sample_available_channels)

            unmatched = picker.get_unmatched_channels()

            assert "throttle" in unmatched
            assert "gps_latitude" not in unmatched

    def test_is_valid_returns_true_when_all_matched(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            assert picker.is_valid() is True

    def test_is_valid_returns_false_when_unmatched(
        self, sample_available_channels, mock_ipywidgets_channel
    ):
        mapping_with_invalid = {
            "gps_latitude": "GPS Latitude",
            "throttle": "InvalidChannel",
        }

        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(mapping_with_invalid, sample_available_channels)

            assert picker.is_valid() is False

    def test_update_available_channels_updates_options(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            new_channels = ["NewChannel1", "NewChannel2"]
            picker.update_available_channels(new_channels)

            assert picker._available_channels == sorted(new_channels)
            for combobox in picker._comboboxes.values():
                assert combobox.options == sorted(new_channels)

    def test_update_available_channels_updates_validation(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            assert picker.is_valid() is True

            new_channels = ["NewChannel1", "NewChannel2"]
            picker.update_available_channels(new_channels)

            assert picker.is_valid() is False
            assert len(picker.get_unmatched_channels()) == len(sample_channel_mapping)

    def test_combobox_values_sorted_alphabetically(
        self, sample_channel_mapping, sample_available_channels, mock_ipywidgets_channel
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, sample_available_channels)

            assert picker._available_channels == sorted(sample_available_channels)

    def test_empty_available_channels(self, sample_channel_mapping, mock_ipywidgets_channel):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_channel}):
            picker = ChannelPicker(sample_channel_mapping, [])

            assert picker._available_channels == []
            assert picker.is_valid() is False
            assert len(picker.get_unmatched_channels()) == len(sample_channel_mapping)


@pytest.fixture
def mock_ibt_log_file():
    n_samples = 300
    timecodes = np.linspace(0, 180000, n_samples).astype(np.int64)
    speed_values = np.random.uniform(20, 50, n_samples)  # m/s
    lapdist_values = np.linspace(0, 4000, n_samples)  # meters

    speed_table = pa.table({"timecodes": timecodes, "Speed": speed_values})
    lapdist_table = pa.table({"timecodes": timecodes, "LapDist": lapdist_values})

    laps_table = pa.table(
        {
            "num": [1, 2, 3],
            "start_time": [0, 60000, 120000],
            "end_time": [60000, 120000, 180000],
            "lap_type": ["full", "full", "full"],
        }
    )

    mock_log = MagicMock()
    mock_log.channels = {"Speed": speed_table, "LapDist": lapdist_table}
    mock_log.laps = laps_table
    mock_log.metadata = {"session_info_yaml": "some_yaml_content"}
    mock_log.file_name = "test.ibt"

    return mock_log


class TestLoadIbtSession:

    def test_dispatches_to_libibt_for_ibt_bytes(self, mock_ibt_log_file):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file) as mock_ibt,
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            load_session(ibt_bytes)

        mock_ibt.assert_called_once_with(ibt_bytes)

    def test_dispatches_to_libibt_for_ibt_path(self, mock_ibt_log_file):
        with (
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file) as mock_ibt,
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            load_session("path/to/file.ibt")

        mock_ibt.assert_called_once_with("path/to/file.ibt")

    def test_dispatches_to_libxrk_for_aim_bytes(self, mock_log_file):
        aim_bytes = b"\xff\x00\x00\x00" + b"\x00" * 100

        with patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file):
            load_session(aim_bytes)

    def test_adds_speed_kmh_channel(self, mock_ibt_log_file):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file),
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            result = load_session(ibt_bytes)

        assert "speed_kmh" in result.channels
        speed_kmh = result.channels["speed_kmh"].column("speed_kmh").to_numpy()
        speed_ms = mock_ibt_log_file.channels["Speed"].column("Speed").to_numpy()
        np.testing.assert_array_almost_equal(speed_kmh, speed_ms * 3.6, decimal=5)

    def test_adds_distance_m_from_speed(self, mock_ibt_log_file):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file),
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            result = load_session(ibt_bytes)

        assert "distance_m" in result.channels
        distance_m = result.channels["distance_m"].column("distance_m").to_numpy()
        # Should start at 0 and have positive values (speed-integrated distance)
        assert distance_m[0] == 0.0
        assert np.max(distance_m) > 0.0

    def test_adds_lap_time_column(self, mock_ibt_log_file):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file),
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            result = load_session(ibt_bytes)

        laps_df = result.laps.to_pandas()
        assert "lap_time" in laps_df.columns
        assert pd.api.types.is_timedelta64_dtype(laps_df["lap_time"])

    def test_handles_missing_speed_channel(self):
        mock_log = MagicMock()
        mock_log.channels = {}
        mock_log.laps = pa.table(
            {"num": [1], "start_time": [0], "end_time": [60000], "lap_type": ["full"]}
        )
        mock_log.metadata = {"session_info_yaml": "yaml"}

        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch(IBT_PATCH_PATH, return_value=mock_log),
            patch(PROFILE_PATCH_PATH, return_value=_mock_iracing_profile()),
        ):
            result = load_session(ibt_bytes)

        assert "speed_kmh" not in result.channels
        assert "distance_m" not in result.channels


class TestSessionPickerLapLabels:

    @staticmethod
    def _picker_with_laps(laps, mock_ipywidgets_session):
        picker = SessionPicker.__new__(SessionPicker)
        picker._log = None
        picker._laps = laps
        picker._lap_dropdown = mock_ipywidgets_session.Dropdown()
        picker._lap_status = mock_ipywidgets_session.HTML()
        picker._update_lap_dropdown()
        return picker

    def test_full_laps_only_get_no_positional_annotations(self, mock_ipywidgets_session):
        laps = pd.DataFrame(
            {
                "num": [1, 2, 3, 4],
                "start_time": [0, 60000, 120000, 180000],
                "end_time": [60000, 120000, 180000, 240000],
                "lap_type": ["full"] * 4,
                "lap_time": pd.to_timedelta([78.4, 78.0, 77.6, 77.2], unit="s"),
            }
        )
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}):
            picker = self._picker_with_laps(laps, mock_ipywidgets_session)

        labels = [label for label, _ in picker._lap_dropdown.options]
        assert not any("out lap" in label for label in labels)
        assert not any("in lap" in label for label in labels)
        assert "fastest" in labels[3]
        assert picker._lap_dropdown.value == 3

    def test_typed_out_in_laps_are_annotated_and_never_fastest(self, mock_ipywidgets_session):
        laps = pd.DataFrame(
            {
                "num": [0, 1, 2, 3],
                "start_time": [0, 60000, 120000, 180000],
                "end_time": [60000, 120000, 180000, 240000],
                "lap_type": ["out", "full", "full", "in"],
                "lap_time": pd.to_timedelta([90.0, 78.0, 77.5, 40.0], unit="s"),
            }
        )
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}):
            picker = self._picker_with_laps(laps, mock_ipywidgets_session)

        labels = [label for label, _ in picker._lap_dropdown.options]
        assert "out lap" in labels[0]
        assert "in lap" in labels[3]
        assert "fastest" in labels[2]
        assert "fastest" not in labels[3]
        assert picker._lap_dropdown.value == 2

    def test_no_fastest_selection_still_allows_manual_out_and_in_laps(
        self, mock_ipywidgets_session
    ):
        laps = pd.DataFrame(
            {
                "num": [0, 1, 2],
                "start_time": [0, 50_000, 50_000],
                "end_time": [50_000, 50_000, 90_000],
                "lap_type": ["out", "full", "in"],
                "lap_time": pd.to_timedelta([50, None, 40], unit="s"),
            }
        )
        session = self._picker_with_laps(laps, mock_ipywidgets_session)
        standalone = LapPicker(laps)
        for picker, dropdown in (
            (session, session._lap_dropdown),
            (standalone, standalone._dropdown),
        ):
            assert dropdown.value is None
            assert all("fastest" not in label for label, _ in dropdown.options)
            with pytest.raises(ValueError, match="No lap selected"):
                picker.get_selected_lap()
            for index in (0, 2):
                dropdown.value = index
                assert picker.get_selected_lap()["num"] == index

    def test_untyped_table_has_no_out_in_annotations(self, mock_ipywidgets_session):
        laps = pd.DataFrame(
            {
                "num": [1, 2, 3],
                "start_time": [0, 60000, 120000],
                "end_time": [60000, 120000, 180000],
                "lap_time": pd.to_timedelta([80.0, 79.0, 78.0], unit="s"),
            }
        )
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}):
            picker = self._picker_with_laps(laps, mock_ipywidgets_session)

        labels = [label for label, _ in picker._lap_dropdown.options]
        assert not any(
            "lap)" in label and ("out" in label or "in lap" in label) for label in labels
        )
        assert "fastest" in labels[2]


class TestLapPickerLapType:

    def test_in_lap_annotated_and_excluded_from_fastest(self, mock_ipywidgets):
        laps = pd.DataFrame(
            {
                "num": [1, 2, 3],
                "start_time": [0, 60000, 120000],
                "end_time": [60000, 120000, 180000],
                "lap_type": ["full", "full", "in"],
                "lap_time": pd.to_timedelta([78.0, 77.5, 40.0], unit="s"),
            }
        )
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets}):
            LapPicker(laps)
            call_kwargs = mock_ipywidgets.Dropdown.call_args[1]

        options = call_kwargs["options"]
        assert "in lap" in options[2][0]
        assert "fastest" in options[1][0]
        assert call_kwargs["value"] == 1


class TestSessionPickerGetFileType:

    def test_returns_aim_for_aim_files(self, mock_log_file, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, return_value=mock_log_file),
        ):
            picker = SessionPicker("test.xrz")
            assert picker.get_file_type() == "aim"

    def test_returns_ibt_for_ibt_files(self, mock_ibt_log_file, mock_ipywidgets_session):
        ibt_bytes = b"\x02\x00\x00\x00" + b"\x00" * 100

        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(IBT_PATCH_PATH, return_value=mock_ibt_log_file),
        ):
            picker = SessionPicker.__new__(SessionPicker)
            picker._log = mock_ibt_log_file
            picker._laps = None
            picker._channel_picker = None

            assert picker.get_file_type() == "ibt"

    def test_raises_when_no_session(self, mock_ipywidgets_session):
        with (
            patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_session}),
            patch(AIM_XRK_PATCH_PATH, side_effect=Exception("File not found")),
        ):
            picker = SessionPicker("nonexistent.xrz")

            with pytest.raises(RuntimeError, match="No session loaded"):
                picker.get_file_type()


@pytest.fixture
def tire_available_channels():
    channels = []
    for pos in ["FL", "FR", "RL", "RR"]:
        for ch in range(1, 9):
            channels.append(f"{pos}_Ch{ch}")
    return channels


@pytest.fixture
def tire_mapping_8():
    return {
        "FL": [f"FL_Ch{i}" for i in range(1, 9)],
        "FR": [f"FR_Ch{i}" for i in range(1, 9)],
        "RL": [f"RL_Ch{i}" for i in range(1, 9)],
        "RR": [f"RR_Ch{i}" for i in range(1, 9)],
    }


@pytest.fixture
def tire_mapping_3():
    return {
        "FL": ["LFtempL", "LFtempM", "LFtempR"],
        "FR": ["RFtempL", "RFtempM", "RFtempR"],
        "RL": ["LRtempL", "LRtempM", "LRtempR"],
        "RR": ["RRtempL", "RRtempM", "RRtempR"],
    }


@pytest.fixture
def mock_ipywidgets_tire():
    mock_widgets = MagicMock()

    def create_combobox(**kwargs):
        mock_combo = MagicMock()
        mock_combo.value = kwargs.get("value", "")
        mock_combo.options = kwargs.get("options", [])
        mock_combo.observe = MagicMock()
        return mock_combo

    class MockBox:
        """Mock HBox/VBox that supports .children attribute."""

        def __init__(self, children=None, **kwargs):
            self.children = tuple(children) if children else ()

    mock_widgets.Combobox.side_effect = create_combobox
    mock_widgets.HTML.return_value = MagicMock()
    mock_widgets.HBox.side_effect = MockBox
    mock_widgets.VBox.side_effect = MockBox
    mock_widgets.Layout.return_value = MagicMock()
    return mock_widgets


class TestTireChannelPicker:

    def test_creates_with_8_sensors(
        self, tire_mapping_8, tire_available_channels, mock_ipywidgets_tire
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_8, tire_available_channels)

            for corner in ["FL", "FR", "RL", "RR"]:
                assert len(picker._corner_combos[corner]) == 8

    def test_creates_with_3_sensors(self, tire_mapping_3, mock_ipywidgets_tire):
        iracing_channels = [
            f"{pos}temp{z}" for pos in ["LF", "RF", "LR", "RR"] for z in ["L", "M", "R"]
        ]
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_3, iracing_channels)

            for corner in ["FL", "FR", "RL", "RR"]:
                assert len(picker._corner_combos[corner]) == 3

    def test_get_channel_names_returns_tire_temp_keys(
        self, tire_mapping_8, tire_available_channels, mock_ipywidgets_tire
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_8, tire_available_channels)

            names = picker.get_channel_names()

            assert names["tire_temp_fl_1"] == "FL_Ch1"
            assert names["tire_temp_fl_8"] == "FL_Ch8"
            assert names["tire_temp_fr_1"] == "FR_Ch1"
            assert names["tire_temp_rr_8"] == "RR_Ch8"
            assert len(names) == 32  # 4 corners x 8 sensors

    def test_get_channel_names_3_zone(self, tire_mapping_3, mock_ipywidgets_tire):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_3, [])

            names = picker.get_channel_names()

            assert names["tire_temp_fl_1"] == "LFtempL"
            assert names["tire_temp_fl_2"] == "LFtempM"
            assert names["tire_temp_fl_3"] == "LFtempR"
            assert len(names) == 12  # 4 corners x 3 zones

    def test_set_channel_values_adjusts_sensor_count(
        self, tire_mapping_8, tire_available_channels, mock_ipywidgets_tire
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_8, tire_available_channels)

            assert len(picker._corner_combos["FL"]) == 8

            profile_names = {
                "tire_temp_fl_1": "LFtempL",
                "tire_temp_fl_2": "LFtempM",
                "tire_temp_fl_3": "LFtempR",
                "tire_temp_fr_1": "RFtempL",
                "tire_temp_fr_2": "RFtempM",
                "tire_temp_fr_3": "RFtempR",
                "tire_temp_rl_1": "LRtempL",
                "tire_temp_rl_2": "LRtempM",
                "tire_temp_rl_3": "LRtempR",
                "tire_temp_rr_1": "RRtempL",
                "tire_temp_rr_2": "RRtempM",
                "tire_temp_rr_3": "RRtempR",
            }
            picker.set_channel_values(profile_names)

            for corner in ["FL", "FR", "RL", "RR"]:
                assert len(picker._corner_combos[corner]) == 3

            names = picker.get_channel_names()
            assert names["tire_temp_fl_1"] == "LFtempL"
            assert len(names) == 12

    def test_update_available_channels(
        self, tire_mapping_8, tire_available_channels, mock_ipywidgets_tire
    ):
        with patch.dict("sys.modules", {"ipywidgets": mock_ipywidgets_tire}):
            picker = TireChannelPicker(tire_mapping_8, tire_available_channels)

            new_channels = ["NewCh1", "NewCh2"]
            picker.update_available_channels(new_channels)

            assert picker._available_channels == sorted(new_channels)
            for corner in ["FL", "FR", "RL", "RR"]:
                for combo in picker._corner_combos[corner]:
                    assert combo.options == sorted(new_channels)
