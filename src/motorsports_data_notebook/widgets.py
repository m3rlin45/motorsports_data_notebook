"""Interactive widgets for motorsports data notebooks."""

from typing import TYPE_CHECKING, Any

import pandas as pd
import pyarrow as pa  # type: ignore[import-untyped]
from IPython.display import display

from ._util import load_session
from .channels import find_best_lap
from .visualization import format_lap_time

if TYPE_CHECKING:
    import ipywidgets as widgets

    from ._types import LogFile
    from .profiles import VehicleProfile


class FileUpload:

    def __init__(self, default_file: str) -> None:
        import ipywidgets as widgets

        self._default_file = default_file
        self._uploaded_data: bytes | None = None
        self._uploaded_filename: str | None = None
        self._widgets = widgets

        self._instruction = widgets.HTML(
            value="<b>📁 Upload your own .xrk/.xrz/.ibt file:</b> (or skip to use the sample data)"
        )

        self._upload_widget = widgets.FileUpload(
            accept=".xrk,.xrz,.ibt",
            multiple=False,
            description="Choose File",
            button_style="primary",
        )

        self._status_label = widgets.HTML(
            value=f"<span style='color: #666;'>Using: {default_file} (default)</span>"
        )

        self._upload_widget.observe(self._on_upload, names="value")

        self._container = widgets.VBox([self._instruction, self._upload_widget, self._status_label])

    def _on_upload(self, change: dict) -> None:  # type: ignore[type-arg]
        if self._upload_widget.value:
            uploaded = self._upload_widget.value[0]
            self._uploaded_filename = uploaded["name"]
            self._uploaded_data = uploaded["content"].tobytes()
            self._status_label.value = (
                f"<span style='color: green;'><b>✓ Using:</b> {self._uploaded_filename}</span>"
            )

    def display(self) -> None:
        """Display the upload widget and status label."""
        display(self._container)

    def get_file_data(self) -> str | bytes:
        if self._uploaded_data is not None:
            return self._uploaded_data
        return self._default_file


def _format_picker_lap_time(lap_time: pd.Timedelta) -> str:
    return (
        format_lap_time(lap_time)
        if pd.notna(lap_time) and lap_time > pd.Timedelta(0)
        else "untimed"
    )


def _build_lap_options(laps: pd.DataFrame) -> tuple[list[tuple[str, Any]], Any]:
    """Build ``(label, index)`` dropdown options and the fastest lap's index."""
    best = find_best_lap(laps)
    fastest_idx = best.name if best is not None else None
    options: list[tuple[str, Any]] = []
    for idx, row in laps.iterrows():
        label = f"Lap {int(row['num'])}: {_format_picker_lap_time(row['lap_time'])}"
        annotations = []
        lap_type = row.get("lap_type")
        if isinstance(lap_type, str) and lap_type in ("out", "in"):
            annotations.append(f"{lap_type} lap")
        if len(laps) > 1 and idx == fastest_idx:
            annotations.append("fastest")
        if annotations:
            label += f" ({', '.join(annotations)})"
        options.append((label, idx))
    return options, fastest_idx


class LapPicker:

    def __init__(self, laps: pd.DataFrame) -> None:
        import ipywidgets as widgets

        self._validate_laps(laps)
        self._laps = laps.copy()
        self._widgets = widgets

        options, fastest_idx = _build_lap_options(self._laps)

        self._dropdown = widgets.Dropdown(
            options=options,
            value=fastest_idx,
            description="Lap:",
            style={"description_width": "auto"},
        )

        self._status_label = widgets.HTML(value=self._get_status_html())

        self._dropdown.observe(self._on_selection_change, names="value")

        self._container = widgets.VBox([self._dropdown, self._status_label])

    def _validate_laps(self, laps: pd.DataFrame) -> None:
        required_columns = {"num", "start_time", "end_time", "lap_time"}
        missing = required_columns - set(laps.columns)
        if missing:
            raise ValueError(f"Missing required columns: {missing}")
        if len(laps) == 0:
            raise ValueError("Laps DataFrame is empty")

    def _get_status_html(self) -> str:
        idx = self._dropdown.value
        if idx is None:
            return "No eligible timed lap. Select a lap to analyze."
        row = self._laps.loc[idx]
        lap_num = int(row["num"])
        lap_time_str = _format_picker_lap_time(row["lap_time"])
        return f"<span style='color: #666;'>Selected: Lap {lap_num} ({lap_time_str})</span>"

    def _on_selection_change(self, change: dict) -> None:  # type: ignore[type-arg]
        self._status_label.value = self._get_status_html()

    def display(self) -> None:
        """Display the lap picker widget."""
        display(self._container)

    def get_selected_lap(self) -> "pd.Series[Any]":
        idx = self._dropdown.value
        if idx is None:
            raise ValueError("No lap selected")
        result: pd.Series[Any] = self._laps.loc[idx]
        return result

    def update_laps(self, laps: pd.DataFrame) -> None:
        self._validate_laps(laps)
        self._laps = laps.copy()

        options, fastest_idx = _build_lap_options(self._laps)

        self._dropdown.options = options
        self._dropdown.value = fastest_idx

        self._status_label.value = self._get_status_html()


class SessionPicker:

    def __init__(
        self,
        default_file: str,
        channel_mapping: dict[str, str] | None = None,
        show_lap_picker: bool = True,
        tire_channel_mapping: dict[str, list[str]] | None = None,
    ) -> None:
        import ipywidgets as widgets

        self._default_file = default_file
        self._widgets = widgets
        self._log: "LogFile | None" = None
        self._laps: pd.DataFrame | None = None
        self._channel_mapping = channel_mapping
        self._show_lap_picker = show_lap_picker
        self._tire_channel_mapping = tire_channel_mapping

        self._instruction = widgets.HTML(
            value="<b>Upload your own .xrk/.xrz/.ibt file:</b> (or use the sample data)"
        )

        self._upload_widget = widgets.FileUpload(
            accept=".xrk,.xrz,.ibt",
            multiple=False,
            description="Choose File",
            button_style="primary",
        )

        self._file_status = widgets.HTML(
            value=f"<span style='color: #666;'>Using: {default_file} (default)</span>"
        )

        self._loading_label = widgets.HTML(value="")

        # Lap picker section (initially hidden until file loads)
        self._lap_label = widgets.HTML(value="<b>Select lap to analyze:</b>")

        self._lap_dropdown = widgets.Dropdown(
            options=[("Loading...", 0)],
            description="Lap:",
            style={"description_width": "auto"},
            disabled=True,
        )

        self._lap_status = widgets.HTML(value="")

        # Channel picker section (only if channel_mapping provided)
        self._channel_picker: ChannelPicker | None = None
        self._channel_section: "widgets.VBox | None" = None

        if channel_mapping is not None:
            # Create channel picker with empty available channels initially
            # Will be updated when file loads
            self._channel_picker = ChannelPicker(channel_mapping, [])
            self._channel_section = widgets.VBox(
                [
                    widgets.HTML(value="<hr style='margin: 10px 0;'>"),
                    self._channel_picker._container,
                ]
            )

        # Tire channel picker section (only if tire_channel_mapping provided)
        self._tire_picker: TireChannelPicker | None = None
        self._tire_section: "widgets.VBox | None" = None

        if tire_channel_mapping is not None:
            self._tire_picker = TireChannelPicker(tire_channel_mapping, [])
            self._tire_section = widgets.VBox(
                [
                    widgets.HTML(value="<hr style='margin: 10px 0;'>"),
                    self._tire_picker._container,
                ]
            )

        self._upload_widget.observe(self._on_upload, names="value")
        self._lap_dropdown.observe(self._on_lap_change, names="value")

        layout_items = [
            self._instruction,
            self._upload_widget,
            self._file_status,
            self._loading_label,
        ]

        if self._show_lap_picker:
            layout_items += [
                widgets.HTML(value="<hr style='margin: 10px 0;'>"),
                self._lap_label,
                self._lap_dropdown,
                self._lap_status,
            ]

        if self._channel_section is not None:
            layout_items.append(self._channel_section)

        if self._tire_section is not None:
            layout_items.append(self._tire_section)

        self._container = widgets.VBox(layout_items)

        self._load_file(default_file)

    def _load_file(self, file_data: str | bytes) -> None:
        self._loading_label.value = "<span style='color: #888;'>Loading session data...</span>"
        self._lap_dropdown.disabled = True

        try:
            self._log = load_session(file_data)
            self._laps = self._log.laps.to_pandas()
            self._update_lap_dropdown()
            self._update_channel_picker()

            # Auto-populate channel names from profile if logger ID is known
            self._apply_profile_channels()

            self._loading_label.value = ""
        except Exception as e:
            self._loading_label.value = f"<span style='color: red;'>Error loading file: {e}</span>"
            self._lap_dropdown.disabled = True

    def _apply_profile_channels(self) -> None:
        """Auto-populate channel names from a vehicle profile."""
        if self._channel_picker is None and self._tire_picker is None:
            return
        if self._log is None:
            return

        from .profiles import get_logger_id, get_profile_for_log, get_vehicle_name

        logger_id = get_logger_id(self._log)
        if not logger_id:
            return

        profile = get_profile_for_log(self._log)
        if profile:
            if self._channel_picker is not None:
                self._channel_picker.set_channel_values(profile.channel_names)
            if self._tire_picker is not None:
                self._tire_picker.set_channel_values(profile.channel_names)
            vehicle = get_vehicle_name(self._log)
            source = f"logger {logger_id}" + (f", vehicle {vehicle}" if vehicle else "")
            self._file_status.value += (
                f"<br><span style='color: green;'><b>✓</b> Profile: {profile.name} "
                f"({source})</span>"
            )

    def get_profile(self) -> "VehicleProfile | None":
        if self._log is None:
            return None
        from .profiles import get_profile_for_log

        return get_profile_for_log(self._log)

    def _update_channel_picker(self) -> None:
        if self._log is not None:
            available_channels = list(self._log.channels.keys())
            if self._channel_picker is not None:
                self._channel_picker.update_available_channels(available_channels)
            if self._tire_picker is not None:
                self._tire_picker.update_available_channels(available_channels)

    def _update_lap_dropdown(self) -> None:
        if self._laps is None or len(self._laps) == 0:
            self._lap_dropdown.options = []
            self._lap_dropdown.disabled = True
            self._lap_status.value = "No laps found."
            return

        options, fastest_idx = _build_lap_options(self._laps)

        self._lap_dropdown.options = options
        self._lap_dropdown.value = fastest_idx
        self._lap_dropdown.disabled = False

        self._update_lap_status()

    def _update_lap_status(self) -> None:
        if self._laps is None or self._laps.empty:
            return
        idx = self._lap_dropdown.value
        if idx is None:
            self._lap_status.value = "No eligible timed lap. Select a lap to analyze."
            return
        row = self._laps.loc[idx]
        lap_num = int(row["num"])
        lap_time_str = _format_picker_lap_time(row["lap_time"])
        self._lap_status.value = (
            f"<span style='color: #666;'>Selected: Lap {lap_num} ({lap_time_str})</span>"
        )

    def _on_upload(self, change: dict) -> None:  # type: ignore[type-arg]
        if self._upload_widget.value:
            uploaded = self._upload_widget.value[0]
            filename = uploaded["name"]
            file_data = uploaded["content"].tobytes()

            self._file_status.value = (
                f"<span style='color: green;'><b>✓ Using:</b> {filename}</span>"
            )

            self._load_file(file_data)

    def _on_lap_change(self, change: dict) -> None:  # type: ignore[type-arg]
        self._update_lap_status()

    def display(self) -> None:
        """Display the combined session picker widget."""
        display(self._container)

    def get_log(self) -> "LogFile":
        if self._log is None:
            raise RuntimeError("No session loaded. Upload a file first.")
        return self._log

    def get_laps(self) -> pd.DataFrame:
        if self._laps is None:
            raise RuntimeError("No session loaded. Upload a file first.")
        return self._laps.copy()

    def get_selected_lap(self) -> "pd.Series[Any]":
        if self._laps is None:
            raise RuntimeError("No session loaded. Upload a file first.")
        idx = self._lap_dropdown.value
        if self._laps.empty or idx is None:
            raise ValueError("No lap selected")
        result: pd.Series[Any] = self._laps.loc[idx]
        return result

    def get_channel_names(self) -> dict[str, str]:
        if self._channel_picker is None and self._tire_picker is None:
            raise RuntimeError(
                "No channel_mapping provided. "
                "Pass channel_mapping parameter to SessionPicker to enable channel configuration."
            )
        result: dict[str, str] = {}
        if self._channel_picker is not None:
            result.update(self._channel_picker.get_channel_names())
        if self._tire_picker is not None:
            result.update(self._tire_picker.get_channel_names())
        return result

    def get_file_type(self) -> str:
        if self._log is None:
            raise RuntimeError("No session loaded. Upload a file first.")
        from .profiles import is_iracing_session

        return "ibt" if is_iracing_session(self._log) else "aim"


class ChannelPicker:

    def __init__(self, default_mapping: dict[str, str], available_channels: list[str]) -> None:
        import ipywidgets as widgets

        self._widgets = widgets
        self._default_mapping = default_mapping.copy()
        self._available_channels = sorted(available_channels)

        self._header = widgets.HTML(value="<b>Channel Configuration</b>")

        self._comboboxes: dict[str, "widgets.Combobox"] = {}
        self._status_labels: dict[str, "widgets.HTML"] = {}
        self._rows: list["widgets.HBox"] = []

        for logical_name, default_value in default_mapping.items():
            label = widgets.HTML(
                value=f"<span style='font-family: monospace; width: 150px; display: inline-block;'>{logical_name}:</span>"
            )

            combobox = widgets.Combobox(
                value=default_value,
                options=self._available_channels,
                ensure_option=False,  # Allow custom values
                placeholder="Type to search...",
                layout=widgets.Layout(width="200px"),
            )
            self._comboboxes[logical_name] = combobox

            status = widgets.HTML(value="")
            self._status_labels[logical_name] = status

            combobox.observe(self._on_change, names="value")

            row = widgets.HBox([label, combobox, status])
            self._rows.append(row)

        self._summary = widgets.HTML(value="")

        self._container = widgets.VBox([self._header] + self._rows + [self._summary])

        self._update_validation()

    def _on_change(self, change: dict) -> None:  # type: ignore[type-arg]
        """Handle combobox value changes."""
        self._update_validation()

    def _update_validation(self) -> None:
        unmatched = self.get_unmatched_channels()

        for logical_name, combobox in self._comboboxes.items():
            value = combobox.value
            status_label = self._status_labels[logical_name]

            if value in self._available_channels:
                status_label.value = (
                    "<span style='color: green; margin-left: 10px;'>&#10003; Found</span>"
                )
            else:
                status_label.value = (
                    "<span style='color: red; margin-left: 10px;'>&#10007; Not found</span>"
                )

        if len(unmatched) == 0:
            self._summary.value = (
                "<span style='color: green; margin-top: 10px; display: block;'>"
                "&#10003; All channels configured correctly</span>"
            )
        else:
            self._summary.value = (
                f"<span style='color: red; margin-top: 10px; display: block;'>"
                f"&#10007; {len(unmatched)} channel(s) not found</span>"
            )

    def display(self) -> None:
        """Display the channel picker widget."""
        display(self._container)

    def get_channel_names(self) -> dict[str, str]:
        return {logical_name: combobox.value for logical_name, combobox in self._comboboxes.items()}

    def get_unmatched_channels(self) -> list[str]:
        unmatched = []
        for logical_name, combobox in self._comboboxes.items():
            if combobox.value not in self._available_channels:
                unmatched.append(logical_name)
        return unmatched

    def set_channel_values(self, channel_names: dict[str, str]) -> None:
        for logical_name, value in channel_names.items():
            if logical_name in self._comboboxes:
                self._comboboxes[logical_name].value = value
        self._update_validation()

    def update_available_channels(self, available_channels: list[str]) -> None:
        self._available_channels = sorted(available_channels)
        for combobox in self._comboboxes.values():
            combobox.options = self._available_channels
        self._update_validation()

    def is_valid(self) -> bool:
        return len(self.get_unmatched_channels()) == 0


class TireChannelPicker:

    _CORNERS = ["FL", "FR", "RL", "RR"]
    _CORNER_LABELS = {
        "FL": "Front Left",
        "FR": "Front Right",
        "RL": "Rear Left",
        "RR": "Rear Right",
    }
    _CORNER_KEYS = {"FL": "fl", "FR": "fr", "RL": "rl", "RR": "rr"}

    def __init__(
        self, default_mapping: dict[str, list[str]], available_channels: list[str]
    ) -> None:
        import ipywidgets as widgets

        self._widgets = widgets
        self._available_channels = sorted(available_channels)

        # Per-corner comboboxes: {"FL": [combo1, combo2, ...], ...}
        self._corner_combos: dict[str, list["widgets.Combobox"]] = {}
        self._corner_statuses: dict[str, list["widgets.HTML"]] = {}

        corner_boxes: dict[str, "widgets.VBox"] = {}
        for corner in self._CORNERS:
            channel_list = default_mapping.get(corner, [])
            combos: list["widgets.Combobox"] = []
            statuses: list["widgets.HTML"] = []
            rows: list["widgets.HBox"] = []

            header = widgets.HTML(value=f"<b>{self._CORNER_LABELS[corner]}</b>")
            rows.append(header)

            for i, ch_name in enumerate(channel_list):
                label = widgets.HTML(
                    value=f"<span style='font-family: monospace; width: 30px; display: inline-block;'>{i + 1}:</span>"
                )
                combo = widgets.Combobox(
                    value=ch_name,
                    options=self._available_channels,
                    ensure_option=False,
                    placeholder="Type to search...",
                    layout=widgets.Layout(width="160px"),
                )
                combo.observe(self._on_change, names="value")
                combos.append(combo)

                status = widgets.HTML(value="")
                statuses.append(status)

                rows.append(widgets.HBox([label, combo, status]))

            self._corner_combos[corner] = combos
            self._corner_statuses[corner] = statuses
            corner_boxes[corner] = widgets.VBox(rows)

        # Store corner VBox references for later replacement
        self._corner_boxes = corner_boxes

        self._top_row = widgets.HBox(
            [corner_boxes["FL"], corner_boxes["FR"]],
            layout=widgets.Layout(gap="20px"),
        )
        self._bottom_row = widgets.HBox(
            [corner_boxes["RL"], corner_boxes["RR"]],
            layout=widgets.Layout(gap="20px"),
        )

        self._header = widgets.HTML(value="<b>Tire Temperature Channels</b>")
        self._summary = widgets.HTML(value="")
        self._container = widgets.VBox(
            [self._header, self._top_row, self._bottom_row, self._summary]
        )

        self._update_validation()

    def _on_change(self, change: dict) -> None:  # type: ignore[type-arg]
        self._update_validation()

    def _update_validation(self) -> None:
        unmatched_count = 0
        total_count = 0
        for corner in self._CORNERS:
            for combo, status in zip(self._corner_combos[corner], self._corner_statuses[corner]):
                total_count += 1
                if combo.value in self._available_channels:
                    status.value = "<span style='color: green; margin-left: 5px;'>&#10003;</span>"
                else:
                    status.value = "<span style='color: red; margin-left: 5px;'>&#10007;</span>"
                    unmatched_count += 1

        if unmatched_count == 0:
            self._summary.value = (
                "<span style='color: green; margin-top: 5px; display: block;'>"
                "&#10003; All tire channels configured</span>"
            )
        else:
            self._summary.value = (
                f"<span style='color: red; margin-top: 5px; display: block;'>"
                f"&#10007; {unmatched_count} tire channel(s) not found</span>"
            )

    def display(self) -> None:
        """Display the tire channel picker widget."""
        display(self._container)

    def get_channel_names(self) -> dict[str, str]:
        result: dict[str, str] = {}
        for corner in self._CORNERS:
            key_prefix = f"tire_temp_{self._CORNER_KEYS[corner]}"
            for i, combo in enumerate(self._corner_combos[corner]):
                result[f"{key_prefix}_{i + 1}"] = combo.value
        return result

    def set_channel_values(self, channel_names: dict[str, str]) -> None:
        import ipywidgets as widgets

        for corner in self._CORNERS:
            key_prefix = f"tire_temp_{self._CORNER_KEYS[corner]}"
            profile_channels: list[str] = []
            n = 1
            while f"{key_prefix}_{n}" in channel_names:
                profile_channels.append(channel_names[f"{key_prefix}_{n}"])
                n += 1

            if not profile_channels:
                continue

            current_count = len(self._corner_combos[corner])
            target_count = len(profile_channels)

            if target_count != current_count:
                # Rebuild this corner's widgets
                combos: list["widgets.Combobox"] = []
                statuses: list["widgets.HTML"] = []
                rows: list["widgets.HBox | widgets.HTML"] = []

                header = widgets.HTML(value=f"<b>{self._CORNER_LABELS[corner]}</b>")
                rows.append(header)

                for i, ch_name in enumerate(profile_channels):
                    label = widgets.HTML(
                        value=f"<span style='font-family: monospace; width: 30px; display: inline-block;'>{i + 1}:</span>"
                    )
                    combo = widgets.Combobox(
                        value=ch_name,
                        options=self._available_channels,
                        ensure_option=False,
                        placeholder="Type to search...",
                        layout=widgets.Layout(width="160px"),
                    )
                    combo.observe(self._on_change, names="value")
                    combos.append(combo)

                    status = widgets.HTML(value="")
                    statuses.append(status)

                    rows.append(widgets.HBox([label, combo, status]))

                self._corner_combos[corner] = combos
                self._corner_statuses[corner] = statuses

                # Replace the corner VBox in the grid row
                new_box = widgets.VBox(rows)
                self._corner_boxes[corner] = new_box
                corner_idx = self._CORNERS.index(corner)
                grid_row = self._top_row if corner_idx < 2 else self._bottom_row
                col_idx = corner_idx % 2
                children = list(grid_row.children)
                children[col_idx] = new_box
                grid_row.children = tuple(children)
            else:
                # Same count — just update values
                for i, ch_name in enumerate(profile_channels):
                    self._corner_combos[corner][i].value = ch_name

        self._update_validation()

    def update_available_channels(self, available_channels: list[str]) -> None:
        self._available_channels = sorted(available_channels)
        for corner in self._CORNERS:
            for combo in self._corner_combos[corner]:
                combo.options = self._available_channels
        self._update_validation()
