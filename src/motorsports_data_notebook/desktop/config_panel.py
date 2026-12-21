"""Base configuration panel widget with shared channel entry and status widgets."""

from __future__ import annotations

import tkinter as tk
from typing import Callable

import customtkinter as ctk

from motorsports_data_notebook.desktop.autocomplete_entry import AutocompleteEntry


class BaseConfigPanel(ctk.CTkFrame):
    """Base panel for configuration with channel entries and status display."""

    def __init__(
        self,
        parent: ctk.CTkFrame,
        channel_defaults: dict[str, str],
        channel_display_names: dict[str, str],
        on_config_changed: Callable[[], None] | None = None,
    ) -> None:
        super().__init__(parent)
        self._default_channels = channel_defaults
        self._channel_display_names = channel_display_names
        self._on_config_changed = on_config_changed

        self._active_session: str = "A"
        self._sync_with_a: bool = True
        self._sync_var = tk.BooleanVar(value=True)

        self._suggestions_a: list[str] = []
        self._suggestions_b: list[str] = []

        # B entries (lazily created)
        self._channel_entries_b: dict[str, AutocompleteEntry] | None = None
        self._channel_labels_b: dict[str, ctk.CTkLabel] | None = None

        self._create_base_widgets(channel_display_names)

    def _create_base_widgets(self, channel_display_names: dict[str, str]) -> None:
        # Title (merged with channel names header)
        self.title_label = ctk.CTkLabel(
            self,
            text="CONFIGURATION",
            font=ctk.CTkFont(size=14, weight="bold"),
        )

        self.channels_frame = ctk.CTkFrame(self)
        self.channels_label = ctk.CTkLabel(
            self.channels_frame,
            text="Channels:",
            font=ctk.CTkFont(size=11, weight="bold"),
        )

        self._channel_entries_a: dict[str, AutocompleteEntry] = {}
        self._channel_labels_a: dict[str, ctk.CTkLabel] = {}

        for key, display_name in channel_display_names.items():
            self._channel_labels_a[key] = ctk.CTkLabel(
                self.channels_frame,
                text=display_name,
                font=ctk.CTkFont(size=11),
            )
            self._channel_entries_a[key] = AutocompleteEntry(
                self.channels_frame,
                width=120,
                font=ctk.CTkFont(size=11),
                on_change=self._on_entry_changed,
            )
            self._channel_entries_a[key].insert(0, self._default_channels[key])

        self.reset_channels_btn = ctk.CTkButton(
            self.channels_frame,
            text="Reset to Default",
            width=120,
            height=24,
            font=ctk.CTkFont(size=10),
            command=self._reset_channels,
        )

        # Session selector (hidden initially)
        self._session_selector = ctk.CTkSegmentedButton(
            self.channels_frame,
            values=["Session A", "Session B"],
            command=self._on_session_selector_changed,
            font=ctk.CTkFont(size=10),
            height=24,
        )
        self._session_selector.set("Session A")

        # Sync checkbox (hidden initially)
        self._sync_checkbox = ctk.CTkCheckBox(
            self.channels_frame,
            text="Sync with A",
            variable=self._sync_var,
            command=self._on_sync_toggled,
            font=ctk.CTkFont(size=10),
            height=20,
            checkbox_width=16,
            checkbox_height=16,
        )

        self.status_frame = ctk.CTkFrame(self, fg_color="transparent")
        self.status_label = ctk.CTkLabel(
            self.status_frame,
            text="",
            font=ctk.CTkFont(size=11),
            anchor="w",
        )

    @property
    def channel_entries(self) -> dict[str, AutocompleteEntry]:
        """Return the active session's channel entries."""
        if self._active_session == "B" and self._channel_entries_b is not None:
            return self._channel_entries_b
        return self._channel_entries_a

    @property
    def channel_labels(self) -> dict[str, ctk.CTkLabel]:
        """Return the active session's channel labels."""
        if self._active_session == "B" and self._channel_labels_b is not None:
            return self._channel_labels_b
        return self._channel_labels_a

    def _pack_channels(self) -> None:
        self.channels_frame.pack(fill="x", padx=5, pady=2)
        self._repack_channel_grid()

    def _repack_channel_grid(self) -> None:
        for widget in self.channels_frame.winfo_children():
            widget.grid_forget()

        row = 0
        # Row 0: session selector + sync (only when B entries exist)
        if self._channel_entries_b is not None:
            self._session_selector.grid(row=row, column=0, columnspan=3, padx=2, pady=2, sticky="w")
            if self._active_session == "B":
                self._sync_checkbox.grid(row=row, column=3, padx=2, pady=2, sticky="e")
            row += 1

        entries = self.channel_entries
        labels = self.channel_labels

        keys = list(entries.keys())
        for i, key in enumerate(keys):
            grid_row = (i // 2) + row
            col_offset = (i % 2) * 2
            padx_label = (2, 1) if col_offset == 0 else (5, 1)
            labels[key].grid(row=grid_row, column=col_offset, padx=padx_label, pady=1, sticky="e")
            entries[key].grid(row=grid_row, column=col_offset + 1, padx=1, pady=1, sticky="w")

        num_entry_rows = (len(keys) + 1) // 2
        button_row = row + num_entry_rows
        self.reset_channels_btn.grid(row=button_row, column=0, columnspan=4, pady=2)

        self._channel_button_row = button_row

    def _ensure_b_entries(self) -> None:
        if self._channel_entries_b is not None:
            return

        self._channel_entries_b = {}
        self._channel_labels_b = {}

        for key, display_name in self._channel_display_names.items():
            self._channel_labels_b[key] = ctk.CTkLabel(
                self.channels_frame,
                text=display_name,
                font=ctk.CTkFont(size=11),
            )
            self._channel_entries_b[key] = AutocompleteEntry(
                self.channels_frame,
                width=120,
                font=ctk.CTkFont(size=11),
                on_change=self._on_entry_changed,
            )
            self._channel_entries_b[key].insert(0, self._channel_entries_a[key].get())

        if self._suggestions_b:
            for entry in self._channel_entries_b.values():
                entry.set_suggestions(self._suggestions_b)

        # Let subclasses create their B widgets
        self._create_b_extra()

        # Apply sync state (disable B entries if synced)
        self._apply_sync_state()

    def show_session_b_controls(self) -> None:
        """Show the session A/B selector and create B entries if needed."""
        self._ensure_b_entries()
        self._repack_channel_grid()

    def _on_session_selector_changed(self, value: str) -> None:
        new_session = "A" if value == "Session A" else "B"
        if new_session == self._active_session:
            return
        self._active_session = new_session
        self._repack_channel_grid()
        self._repack_extra_widgets()

    def _on_sync_toggled(self) -> None:
        """Handle sync checkbox toggle."""
        self._sync_with_a = self._sync_var.get()
        if self._sync_with_a:
            self._copy_a_to_b()
        self._apply_sync_state()

    def _copy_a_to_b(self) -> None:
        if self._channel_entries_b is None:
            return
        for key in self._channel_entries_a:
            val = self._channel_entries_a[key].get()
            self._channel_entries_b[key].delete(0, "end")
            self._channel_entries_b[key].insert(0, val)
        self._copy_extra_a_to_b()

    def _apply_sync_state(self) -> None:
        if self._channel_entries_b is None:
            return
        state = "disabled" if self._sync_with_a else "normal"
        for entry in self._channel_entries_b.values():
            entry.configure(state=state)
        self._apply_extra_sync_state(state)

    def set_sync(self, synced: bool) -> None:
        """Programmatically set the sync state."""
        self._sync_with_a = synced
        self._sync_var.set(synced)
        if synced:
            self._copy_a_to_b()
        self._apply_sync_state()

    def _on_entry_changed(self, event=None) -> None:
        """Handle any config entry value change."""
        # If editing A while synced, propagate to B
        if self._active_session == "A" and self._sync_with_a:
            self._copy_a_to_b()
        if self._on_config_changed:
            self._on_config_changed()

    def _reset_channels(self) -> None:
        entries = self.channel_entries
        for key, val in self._default_channels.items():
            entries[key].delete(0, "end")
            entries[key].insert(0, val)
        # If we reset A and sync is on, copy to B
        if self._active_session == "A" and self._sync_with_a:
            self._copy_a_to_b()
        self._on_entry_changed()

    def get_channel_names(self) -> dict[str, str]:
        """Get channel names for Session A (backward compat)."""
        return self.get_channel_names_a()

    def get_channel_names_a(self) -> dict[str, str]:
        """Get current channel name mappings for Session A."""
        return {
            key: self._channel_entries_a[key].get() or self._default_channels[key]
            for key in self._default_channels
        }

    def get_channel_names_b(self) -> dict[str, str]:
        """Get current channel name mappings for Session B."""
        if self._sync_with_a or self._channel_entries_b is None:
            return self.get_channel_names_a()
        return {
            key: self._channel_entries_b[key].get() or self._default_channels[key]
            for key in self._default_channels
        }

    def update_available_channels(self, channel_names: list[str]) -> None:
        """Update autocomplete suggestions for Session A (backward compat)."""
        self.update_available_channels_a(channel_names)

    def update_available_channels_a(self, channels: list[str]) -> None:
        """Update autocomplete suggestions for Session A entries."""
        self._suggestions_a = channels
        for entry in self._channel_entries_a.values():
            entry.set_suggestions(channels)

    def update_available_channels_b(self, channels: list[str]) -> None:
        """Update autocomplete suggestions for Session B entries."""
        self._suggestions_b = channels
        if self._channel_entries_b is not None:
            for entry in self._channel_entries_b.values():
                entry.set_suggestions(channels)

    @property
    def active_session(self) -> str:
        """Return the currently selected session ('A' or 'B')."""
        return self._active_session

    @property
    def is_synced(self) -> bool:
        """Return whether B entries are synced with A."""
        return self._sync_with_a

    def _create_b_extra(self) -> None:
        """Create Session B versions of subclass-specific widgets.

        Called once from ``_ensure_b_entries()``. Override in subclasses
        that have additional per-session parameters.
        """

    def _repack_extra_widgets(self) -> None:
        """Re-grid subclass-specific widgets for the active session.

        Called after session selector changes. Override in subclasses.
        """

    def _copy_extra_a_to_b(self) -> None:
        """Copy subclass-specific A values to B entries.

        Called when sync copies A→B. Override in subclasses.
        """

    def _apply_extra_sync_state(self, state: str) -> None:
        """Enable or disable subclass-specific B entries.

        Parameters
        ----------
        state : str
            "disabled" when synced, "normal" when independent.
        """

    def _pack_status(self) -> None:
        self.status_frame.pack(fill="x", padx=5, pady=(5, 2))
        self.status_label.pack(side="left", fill="x", expand=True, padx=2)

    def set_status(self, message: str) -> None:
        """Update the status label text."""
        self.status_label.configure(text=message)
