"""Shared reads from the schema-9 observation store.

Native observations retain their Arrow types. Corrections and quality decisions are
read-time operations; none modify the recording or its extraction.
"""

from __future__ import annotations

import hashlib
import json
import os
from dataclasses import dataclass
from fnmatch import fnmatchcase
from functools import lru_cache
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq
import yaml

from . import dataset, kinematics as kin
from .aggregates import channel_series

READER_VERSION = 1
CALIBRATIONS_FILE = "calibrations.yaml"
MODE_ENV = "M0_TELEMETRY_MODE"
HEARTBEAT_S = 2.0
# Three 25 Hz GPS periods, as in the GPS lag/segmentation check.
GPS_GAP_S = 0.1201
CORNERS = ("fl", "fr", "rl", "rr")
TPMS_PRESSURE_STEP_BAR = 0.0313
STALE_RESTART_MIN_STEPS = 3
STALE_RESTART_WINDOW_S = 60.0


def _values(table: pa.Table, name: str) -> np.ndarray:
    return np.asarray(table.column(name).to_numpy(zero_copy_only=False), float)


def units(name: str) -> str:
    for suffix, unit in (
        ("_ms", "m/s"),
        ("_kmh", "km/h"),
        ("_dps", "deg/s"),
        ("_deg", "deg"),
        ("_bar", "bar"),
        ("_c", "degC"),
        ("_g", "g"),
        ("_pct", "%"),
        ("_rpm", "rpm"),
        ("_m", "m"),
    ):
        if name.endswith(suffix):
            return unit
    return {"gps_lat": "deg", "gps_lon": "deg", "gear": "1"}.get(name, "unknown")


@dataclass(frozen=True)
class Calibration:
    """An affine correction to a native channel and its acquisition clock.

    Positive delay means the logger timestamps the acquisition late.
    Drift is in ppm of native elapsed time. Accuracy remains unknown
    wherever a reference measurement does not exist.
    """

    revision: str = "unverified-native"
    installation: str = "unknown"
    scale: float = 1.0
    zero: float = 0.0
    delay_s: float = 0.0
    drift_ppm: float = 0.0
    uncertainty: float = float("nan")
    timing_uncertainty_s: float = float("nan")
    minimum: float = -float("inf")
    maximum: float = float("inf")
    evidence: str = "No installation calibration"
    basis: str = "unknown"
    apply: bool = False
    output_unit: str | None = None
    mounting_axes: str = "unknown"
    lever_arm_m: tuple[float, float, float] | None = None

    def time(self, t: np.ndarray) -> np.ndarray:
        return (t - self.delay_s) / (1.0 + self.drift_ppm * 1e-6)

    def values(self, values: np.ndarray) -> np.ndarray:
        return self.scale * values + self.zero

    @classmethod
    def from_events(
        cls, recorded_s: np.ndarray, reference_s: np.ndarray, *, tolerance_s: float, evidence: str
    ) -> "Calibration":
        """Fit paired shared events, withholding a correction for insufficient agreement."""
        if len(recorded_s) != len(reference_s) or len(recorded_s) < 3:
            raise ValueError("at least three paired clock events are needed")
        r, t = np.asarray(recorded_s, float), np.asarray(reference_s, float)
        if not np.isfinite(r).all() or not np.isfinite(t).all() or np.ptp(t) == 0:
            raise ValueError("invalid clock events")
        slope, delay = np.polyfit(t, r, 1)
        error = (r - delay) / slope - t
        if slope <= 0 or np.max(np.abs(error)) > tolerance_s:
            raise ValueError("event residual exceeds the sampling tolerance")
        return cls(
            revision="paired-events",
            delay_s=float(delay),
            drift_ppm=float((slope - 1) * 1e6),
            timing_uncertainty_s=float(np.max(np.abs(error))),
            basis="learned",
            evidence=evidence,
            apply=True,
        )


@dataclass
class Measurement:
    channel: str
    unit: str
    raw_unit: str
    release_id: str
    calibration_revision: str
    time_s: np.ndarray
    raw_time_s: np.ndarray
    sample_time_s: np.ndarray
    source: np.ndarray
    raw: np.ndarray
    value: np.ndarray
    age_s: np.ndarray
    uncertainty: np.ndarray
    timing_uncertainty_s: float
    valid: np.ndarray
    reason: np.ndarray
    sample_idx: np.ndarray
    # Second bracket's identity, when offline interpolation is used.
    right_sample_idx: np.ndarray
    right_raw_time_s: np.ndarray


def hold_last(
    t_query: np.ndarray, t: np.ndarray, x: np.ndarray, max_age_s: float = HEARTBEAT_S
) -> np.ndarray:
    """Compatibility primitive on a sorted clock. Refined reads use align_samples."""
    out = np.full(np.shape(t_query), np.nan)
    if len(t) == 0:
        return out
    i = np.searchsorted(t, t_query, side="right") - 1
    j = np.clip(i, 0, len(t) - 1)
    ok = (i >= 0) & (t_query - t[j] <= max_age_s)
    out[ok] = x[j][ok]
    return out


def _interval_crossed(
    lo: np.ndarray, hi: np.ndarray, intervals: tuple[np.ndarray, np.ndarray]
) -> np.ndarray:
    starts, ends = intervals
    n = np.searchsorted(starts, hi, side="right") - np.searchsorted(ends, lo, side="right")
    return n > 0


def align_samples(
    query: np.ndarray,
    t: np.ndarray,
    values: np.ndarray,
    *,
    mode: str,
    max_age_s: float,
    stint: np.ndarray,
    source: np.ndarray,
    rejected: np.ndarray,
    intervals: tuple[np.ndarray, np.ndarray],
) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    """Return left/right indices, validity and reasons on one native channel.

    Nonfinite/rejected samples remain in the timeline and stop a hold or
    bracket. Interpolation never crosses a stint, source switch or gap.
    """
    if mode not in ("causal", "offline"):
        raise ValueError(f"unsupported alignment mode {mode!r}")
    if max_age_s < 0:
        raise ValueError("max_age_s must be nonnegative")
    if not len(t):
        n = len(query)
        return np.full(n, -1), np.full(n, -1), np.zeros(n, bool), np.full(n, "missing", object)
    i = np.searchsorted(t, query, side="right") - 1
    left = np.clip(i, 0, len(t) - 1)
    exact = (i >= 0) & (t[left] == query)
    right = left if mode == "causal" else np.where(exact, left, np.minimum(left + 1, len(t) - 1))
    exists = (i >= 0) & np.isfinite(query)
    if mode == "offline":
        exists &= query <= t[-1]
    reason = np.full(len(query), "", dtype=object)
    reason[~exists] = "missing"
    stale = query - t[left] > max_age_s + 1e-9
    if mode == "offline":
        stale |= t[right] - t[left] > max_age_s + 1e-9
    reason[exists & stale] = "stale"
    missing = ~np.isfinite(values[left]) | ~np.isfinite(values[right])
    reason[exists & missing] = "missing"
    blocked = (
        rejected[left]
        | rejected[right]
        | _interval_crossed(np.minimum(t[left], query), np.maximum(t[right], query), intervals)
    )
    reason[exists & blocked] = "rejected"
    boundary = (stint[left] != stint[right]) | (source[left] != source[right])
    reason[exists & boundary] = "boundary"
    left = np.where(exists, left, -1)
    return left, right, reason == "", reason


def continuous_segments(t: np.ndarray, source: np.ndarray, stint: np.ndarray) -> np.ndarray:
    """Split native continuous measurements on time gaps, resets and source/stint switches."""
    if len(t) == 0:
        return np.zeros(0, dtype=int)
    dt = np.diff(t)
    cut = (dt <= 0) | (dt > GPS_GAP_S) | (source[1:] != source[:-1]) | (stint[1:] != stint[:-1])
    return np.asarray(np.r_[0, np.cumsum(cut)])


@dataclass
class ContinuousClockPlan:
    """Reusable interpolation indices on a clock of derived continuous values.

    The indices into the compressed usable stream and the corresponding weights
    can be cached independently of the values being interpolated.
    """

    idx: np.ndarray
    inside: np.ndarray
    a_in: np.ndarray
    w_in: np.ndarray
    at_rows: np.ndarray
    hi_at: np.ndarray
    head: np.ndarray
    tail: np.ndarray


def continuous_clock_plan(
    query: np.ndarray,
    t: np.ndarray,
    usable: np.ndarray,
    *,
    segment: np.ndarray,
    hard: np.ndarray,
    refined: bool,
    legacy_fill_s: float,
) -> ContinuousClockPlan:
    """Align derived continuous values, permitting only bounded soft holes.

    Both modes exclude hard-rejected fixes and refuse brackets spanning such
    fixes. Refined mode also requires continuous segments, the GPS gap bound,
    and no holding beyond the usable measurements.
    """
    if len(hard) != len(t):
        hard = np.zeros(len(t), dtype=bool)
    idx = np.flatnonzero(usable & ~hard)
    n, m = len(query), len(idx)
    if not m or not n:
        none = np.zeros(n, dtype=bool)
        empty = np.zeros(0, dtype=np.int64)
        return ContinuousClockPlan(idx, none, empty, np.zeros(0), empty, empty, none, none)

    ts = t[idx]
    n_hard = np.r_[0, np.cumsum(hard)]
    hi = np.searchsorted(ts, query, side="left")
    exact = (hi < m) & (ts[np.minimum(hi, m - 1)] == query)
    a = np.clip(hi - 1, 0, m - 1)
    b = np.clip(hi, 0, m - 1)
    span = ts[b] - ts[a]
    clean = n_hard[idx[b]] - n_hard[idx[a] + 1] == 0
    inside = (hi > 0) & (hi < m) & (span <= legacy_fill_s) & clean
    if refined:
        inside &= (segment[idx[a]] == segment[idx[b]]) & (span <= GPS_GAP_S)
    w = np.where(span > 0, (query - ts[a]) / np.where(span > 0, span, 1.0), 0.0)
    w = np.clip(w, 0.0, 1.0)
    at_rows = np.flatnonzero(exact)
    return ContinuousClockPlan(
        idx=idx,
        inside=inside,
        a_in=a[inside],
        w_in=w[inside],
        at_rows=at_rows,
        hi_at=hi[at_rows],
        head=(not refined) & (hi == 0) & ~exact & (ts[0] - query <= legacy_fill_s),
        tail=(not refined) & (hi >= m) & (query - ts[-1] <= legacy_fill_s),
    )


def continuous_on_clock(
    query: np.ndarray,
    t: np.ndarray,
    values: np.ndarray,
    *,
    source: np.ndarray,
    stint: np.ndarray,
    rejected: np.ndarray,
    query_stint: np.ndarray | None = None,
) -> np.ndarray:
    """Offline measurements on another clock, preserving source/stint and validity."""
    out = np.full(len(query), np.nan)
    if not len(t):
        return out
    left, right, valid, _ = align_samples(
        query,
        t,
        values,
        mode="offline",
        max_age_s=GPS_GAP_S,
        stint=stint,
        source=source,
        rejected=rejected,
        intervals=(np.zeros(0), np.zeros(0)),
    )
    if query_stint is not None:
        valid &= stint[left] == query_stint
    a, b = left[valid], right[valid]
    span = t[b] - t[a]
    w = np.divide(query[valid] - t[a], span, out=np.zeros(len(a)), where=span != 0)
    out[valid] = values[a] + w * (values[b] - values[a])
    return out


def offline_values(
    query: np.ndarray, t: np.ndarray, value: np.ndarray, *, intervals: tuple[np.ndarray, np.ndarray]
) -> np.ndarray:
    """Bounded interpolation for continuous GPS and inertial streams."""
    finite_t = np.isfinite(t)
    t, value = t[finite_t], value[finite_t]
    order = np.argsort(t, kind="stable")
    t, value = t[order], value[order]
    n = len(t)
    out = np.full(len(query), np.nan)
    if not n:
        return out
    left, right, valid, _ = align_samples(
        query,
        t,
        value,
        mode="offline",
        max_age_s=GPS_GAP_S,
        stint=np.zeros(n),
        source=np.zeros(n),
        rejected=np.zeros(n, bool),
        intervals=intervals,
    )
    a, b = left[valid], right[valid]
    span = t[b] - t[a]
    w = np.divide(query[valid] - t[a], span, out=np.zeros(len(a)), where=span != 0)
    out[valid] = value[a] + w * (value[b] - value[a])
    return out


@lru_cache(maxsize=16)
def _read_registry(path: Path, mtime_ns: int, size: int) -> list[dict]:
    data = yaml.safe_load(path.read_text())
    if not isinstance(data, dict) or data.get("schema") != 1:
        raise ValueError(f"invalid calibration registry {path}")
    return list(data["records"])


def _registry(path: Path) -> list[dict]:
    if not path.exists():
        return []
    st = path.stat()
    return _read_registry(path, st.st_mtime_ns, st.st_size)


@lru_cache(maxsize=16)
def _checked_release(path: Path, mtime_ns: int, size: int) -> tuple[Any, pa.Table, dict]:
    from importlib import import_module

    release_module = import_module(".release", __package__)
    from ..tire_model.lapsim.car import powertrain_of, DEFAULT_ENGINE

    manifest = json.loads(path.read_text())
    release_id = str(manifest["release_id"])
    if path.parent.name != release_id:
        raise ValueError(f"release path does not identify {release_id}")
    if manifest["storage_version"] != dataset.TIMESERIES_SCHEMA_VERSION:
        raise ValueError("release storage schema is incompatible with the reader")
    release = release_module.open_release(path.parent.parent, release_id, verify=True)
    release_module.verify_reader_sources(release.manifest)
    table = _partition_table(release.dataset_root, "sessions")
    rows = {row["session_id"]: row for row in table.to_pylist()}
    if len(rows) != len(table) or rows.keys() != release.session_records.keys():
        raise ValueError(
            f"Release {release_id}: missing or duplicate session join; rebuild release"
        )
    for sid, row in rows.items():
        record = release.session_records[sid]
        config = record.get("config", {})
        for name in (
            "car",
            "date",
            "layout_id",
            "car_declared",
            "track_resolution",
            "profile_name",
            "has_tpms",
            "has_surface_temp",
        ):
            value = str(row.get(name)) if name == "date" else row.get(name)
            if (
                name not in row
                or name not in config
                or config[name] != value
                or (name in record and record[name] != value)
            ):
                raise ValueError(
                    f"Release {release_id}: session {sid} configuration disagrees on {name}; "
                    "reconcile session metadata and rebuild release"
                )
        for name in ("track_canonical", "status", "gyro_source", "accel_source"):
            if name in record and record[name] != row.get(name):
                raise ValueError(
                    f"Release {release_id}: session {sid} disagrees on {name}; reconcile and rebuild release"
                )
        engine = config.get("engine", {})
        if engine.get("status") not in ("known", "unknown"):
            raise ValueError(
                f"Release {release_id}: session {sid} engine history missing or conflicting; "
                "reconcile configuration and rebuild release"
            )
        model_engine = powertrain_of(row["car"], str(row["date"]))
        if (engine.get("status"), engine.get("value")) != (
            ("unknown", None) if model_engine == DEFAULT_ENGINE else ("known", model_engine)
        ):
            raise ValueError(
                f"Release {release_id}: session {sid} engine history disagrees with the car model; "
                "reconcile configuration or update the model's powertrain mapping"
            )
        if "tire_compound" not in config:
            raise ValueError(
                f"Release {release_id}: session {sid} missing tire compound history; rebuild release"
            )
    return release, table, rows


def _partition_table(root: Path, name: str, columns: list[str] | None = None) -> pa.Table:
    files = sorted((root / name).glob("*.parquet"))
    if not files:
        raise FileNotFoundError(
            f"No {name} partitions under {root}. Run `just tire-refresh` first."
        )
    return pa.concat_tables(
        [pq.read_table(path, columns=columns) for path in files], promote_options="default"
    )


@lru_cache(maxsize=1)
def _reader_code_id() -> str:
    h = hashlib.sha256()
    for p in (Path(__file__), Path(dataset.__file__), Path(kin.__file__)):
        h.update(p.read_bytes())
    return h.hexdigest()


class TelemetryReader:
    """Read one release or a legacy dataset directory.

    Pinned releases opt into refined quality by default. A mutable
    legacy path retains compatibility unless M0_TELEMETRY_MODE requests
    refined. The mode participates in every consumer cache signature.
    """

    def __init__(self, root_or_release: Any, *, mode: str | None = None) -> None:
        self.root = Path(getattr(root_or_release, "dataset_root", root_or_release))
        manifest = self.root.parent / "manifest.json"
        pinned = getattr(root_or_release, "id", None)
        self._release = None
        self._session_table = None
        self._sessions: dict[str, dict] = {}
        release_path = self.root.name == "dataset" and (
            manifest.exists() or self.root.parent.name.startswith("release-")
        )
        if pinned is not None or release_path:
            if not manifest.is_file():
                raise ValueError("Pinned release manifest missing; restore the release before use")
            st = manifest.stat()
            self._release, self._session_table, self._sessions = _checked_release(
                manifest.resolve(), st.st_mtime_ns, st.st_size
            )
            if pinned is not None and self._release.id != pinned:
                raise ValueError("Release object does not identify this dataset path")
            pinned = self._release.id
        self.release_id = str(pinned or f"legacy:{self.root.resolve()}")
        self.mode = mode or os.environ.get(MODE_ENV) or ("refined" if pinned else "compatibility")
        if self.mode not in ("refined", "compatibility"):
            raise ValueError(f"unknown telemetry mode {self.mode!r}")
        self.records = _registry(self.root / CALIBRATIONS_FILE)
        self._meta: dict[str, dict] = {}

    def sessions(self) -> pa.Table:
        """Session rows in partition order, verified against pinned configuration."""
        if self._session_table is not None:
            return self._session_table
        return _partition_table(self.root, "sessions")

    def laps(self, columns: list[str] | None = None) -> pa.Table:
        """Lap summaries in partition order, preserving native Arrow types."""
        return _partition_table(self.root, "laps", columns)

    def compound_labels(self) -> pd.DataFrame | None:
        """Pinned observed labels, or None for legacy sidecar resolution."""
        if self._release is None:
            return None
        rows = []
        for sid, record in self._release.session_records.items():
            compound = record["config"]["tire_compound"]
            if compound is not None:
                rows.append(
                    {
                        "session_id": sid,
                        "compound": compound["value"],
                        "source": compound["evidence"],
                    }
                )
        return pd.DataFrame(rows, columns=["session_id", "compound", "source"])

    def verify_layout(self, session_id: str, layout_id: str) -> None:
        if self._release is not None and self._session(session_id).get("layout_id") != layout_id:
            raise ValueError(
                f"Release {self.release_id}: layout {layout_id} disagrees with session {session_id}"
            )

    @property
    def refined(self) -> bool:
        return self.mode == "refined"

    @property
    def calibration_id(self) -> str:
        registry = self.root / CALIBRATIONS_FILE
        return (
            hashlib.sha256(registry.read_bytes()).hexdigest()
            if registry.exists()
            else "native-unverified"
        )

    @property
    def signature(self) -> str:
        return hashlib.sha256(
            f"{READER_VERSION}|{_reader_code_id()}|{self.release_id}|{self.mode}|{self.calibration_id}".encode()
        ).hexdigest()

    def _session(self, session_id: str) -> dict:
        if session_id not in self._sessions:
            if self._release is not None:
                raise ValueError(f"Release {self.release_id}: unknown session {session_id}")
            path = self.root / "sessions" / f"{session_id[:7]}.parquet"
            if path.exists():
                table = pq.read_table(path, filters=[("session_id", "=", session_id)])
                self._sessions[session_id] = table.to_pylist()[0] if len(table) else {}
            else:
                self._sessions[session_id] = {}
        return self._sessions[session_id]

    def _metadata(self, session_id: str) -> dict:
        if session_id not in self._meta:
            path = dataset.timeseries_path(self.root, session_id)
            self._meta[session_id] = dataset.timeseries_metadata(path) if path else {}
        return self._meta[session_id]

    def calibration(self, session_id: str, channel: str) -> Calibration:
        if not self.refined or not self.records:
            return Calibration()
        session = self._session(session_id)
        date = str(session.get("date") or session_id[:10])
        for record in self.records:
            if not fnmatchcase(channel, record["channel"]):
                continue
            if any(
                str(session.get(k)) != str(record[k]) for k in ("car", "logger_id") if k in record
            ):
                continue
            if ("from" in record and date < record["from"]) or (
                "until" in record and date >= record["until"]
            ):
                continue
            fields = Calibration.__dataclass_fields__
            return Calibration(**{k: v for k, v in record.items() if k in fields})
        return Calibration()

    def native(
        self,
        session_id: str,
        channels: list[str] | None = None,
        *,
        family: str | None = None,
        start_s: float | None = None,
        end_s: float | None = None,
    ) -> pa.Table | None:
        """Native Arrow rows, with half-open interval on the original clock."""
        if family is not None:
            table = dataset.load_group(self.root, session_id, family, channels)
        else:
            path = dataset.timeseries_path(self.root, session_id)
            table = None if path is None else dataset.read_timeseries(path, columns=channels)
        if table is None:
            return None
        t = table.column("t_session_s")
        if start_s is not None:
            table = table.filter(pc.greater_equal(t, start_s))
        if end_s is not None:
            table = table.filter(pc.less(table.column("t_session_s"), end_s))
        return table

    def intervals(self, session_id: str) -> tuple[np.ndarray, np.ndarray]:
        verdict = kin.verdict_from_metadata(self._metadata(session_id).get("kinematics"))
        if verdict is None:
            return np.zeros(0), np.zeros(0)
        starts = np.flatnonzero(np.fromiter(verdict.windows, dtype="U1") == "D").astype(float)
        starts = (starts + verdict.window_first) * verdict.window_s
        return starts, starts + verdict.window_s

    def hard_mask(self, session_id: str, times: np.ndarray) -> np.ndarray:
        return _interval_crossed(times, times, self.intervals(session_id))

    def group(
        self, session_id: str, family: str, columns: list[str] | None = None
    ) -> pa.Table | None:
        """Corrected native samples in the schema-9 format used by both consumers.

        TPMS stale masking shares one rule. GPS structural fields retain
        the coordinates and discard marks so lap/stint identities survive.
        """
        timing = self.refined and any(r.get("delay_s") or r.get("drift_ppm") for r in self.records)
        native = self.native(
            session_id, None if family == "tpms" or timing else columns, family=family
        )
        if native is None:
            return None
        table = mask_stale_tpms(native) if family == "tpms" else native
        if self.refined:
            table = self._correct_group(session_id, family, table)
        if columns is not None:
            keep = set(dataset.TIMESERIES_KEY_COLUMNS) | set(columns)
            table = table.select([c for c in table.column_names if c in keep])
        return table

    def _correct_group(self, session_id: str, family: str, table: pa.Table) -> pa.Table:
        t = _values(table, "t_session_s")
        corrected_t = t.copy()
        clocks: dict[str, tuple[float, float]] = {}
        timing = any(r.get("delay_s") or r.get("drift_ppm") for r in self.records)
        # A timebase may carry several channels. They must agree on its
        # clock correction; otherwise an Arrow group is ambiguous.
        for channel in dataset.family_columns(table.column_names, family):
            cal = self.calibration(session_id, channel)
            col = table.column(channel)
            present = np.asarray(pc.is_valid(col).to_numpy(zero_copy_only=False), bool)
            if not present.any():
                continue
            values = _values(table, channel)
            if cal.apply:
                values = cal.values(values)
                keep = (values >= cal.minimum) & (values <= cal.maximum)
                out = pa.array(np.where(keep, values, np.nan), mask=~present)
                table = table.set_column(table.column_names.index(channel), channel, out)
            if timing:
                timebase = np.asarray(table.column("timebase").to_numpy(zero_copy_only=False))
                for base in np.unique(timebase[present]):
                    pair = (cal.delay_s, cal.drift_ppm) if cal.apply else (0.0, 0.0)
                    if base in clocks and clocks[base] != pair:
                        raise ValueError(f"conflicting clock calibrations on {session_id}/{base}")
                    clocks[str(base)] = pair
                if cal.apply:
                    corrected_t[present] = cal.time(t[present])
        if not np.array_equal(t, corrected_t):
            table = table.set_column(
                table.column_names.index("t_session_s"), "t_session_s", pa.array(corrected_t)
            )
            # Session-relative time changes but the recorded lap index is retained.
            if "t_lap_s" in table.column_names:
                table = table.set_column(
                    table.column_names.index("t_lap_s"),
                    "t_lap_s",
                    pa.array(_values(table, "t_lap_s") + corrected_t - t),
                )
        return table

    def kinematics(self, session_id: str) -> pa.Table | None:
        """Selected sensor-frame kinematics via the existing verdict and source policy."""
        active = (
            self.refined
            and any(
                self.calibration(session_id, channel).apply for channel in kin.KINEMATICS_COLUMNS
            )
            if any(r.get("apply") for r in self.records)
            else False
        )
        if not self.refined:
            table = kin.load_kinematics(self.root, session_id)
        else:
            verdict = kin.verdict_from_metadata(self._metadata(session_id).get("kinematics"))
            if verdict is None:
                return None
            native = self.native(session_id, kin.KINEMATICS_COLUMNS)
            if native is None:
                return None
            parts = []
            for family in ("gps", "accel", "gyro"):
                sub = native.filter(pc.equal(native.column("family"), family))
                if len(sub):
                    parts.append(self._correct_group(session_id, family, sub) if active else sub)
            table = (
                kin.session_kinematics(
                    pa.concat_tables(parts, promote_options="permissive"), verdict, strict=True
                )
                if parts
                else None
            )
        if table is None or not self.refined:
            return table
        hard = self.hard_mask(session_id, _values(table, "t_session_s"))
        hard |= np.asarray(table.column("lat_source").to_numpy(zero_copy_only=False)) == kin.DISCARD
        for channel in ("lat_g", "long_g", "yaw_rate_dps"):
            i = table.column_names.index(channel)
            table = table.set_column(
                i,
                channel,
                pa.array(
                    np.where(hard, np.nan, _values(table, channel)), type=table.schema.field(i).type
                ),
            )
        return table.append_column("hard_discard", pa.array(hard))

    def aligned(
        self,
        session_id: str,
        channel: str,
        t_s: np.ndarray,
        *,
        mode: str = "causal",
        max_age_s: float | None = None,
        stint: np.ndarray | None = None,
        selected: bool = True,
    ) -> Measurement:
        """Read a channel on query times, including source sample identity.

        For lateral, longitudinal and yaw readings use the validated dynamics
        by default. Pass selected=False to inspect an individual native channel.
        """
        query = np.asarray(t_s, float)
        family = dataset.channel_family(channel)
        cal = self.calibration(session_id, channel)
        use_selected = selected and channel in ("lat_g", "long_g", "yaw_rate_dps")
        table = (
            self.kinematics(session_id)
            if use_selected
            else self.group(session_id, family or "", [channel])
        )
        raw_table = self.native(session_id, [channel], family=family)
        # Native channel values and timestamps are retained for the chosen
        # observation. A position-derived target has no native yaw sample.
        source = np.zeros(0, dtype=object)
        t = raw_t = raw = value = np.zeros(0)
        ids = stints = np.zeros(0, dtype=int)
        rejected = np.zeros(0, bool)
        if table is not None and channel in table.column_names:
            present = np.asarray(
                pc.is_valid(table.column(channel)).to_numpy(zero_copy_only=False), bool
            )
            table = table.filter(pa.array(present))
            t = _values(table, "t_session_s")
            value = _values(table, channel)
            raw_t = t.copy()
            raw = value.copy()
            ids = (
                _values(table, "sample_idx")
                if "sample_idx" in table.column_names
                else np.full(len(t), -1)
            ).astype(int)
            stints = (
                _values(table, "stint_id").astype(int)
                if "stint_id" in table.column_names
                else np.zeros(len(t), int)
            )
            source_col = (
                {"lat_g": "lat_source", "long_g": "long_source", "yaw_rate_dps": "yaw_source"}.get(
                    channel
                )
                if use_selected
                else "timebase"
            )
            if source_col and source_col in table.column_names:
                source = np.asarray(
                    table.column(source_col).to_numpy(zero_copy_only=False), dtype=object
                )
            else:
                source = np.full(len(t), family or "unknown", object)
            rejected = (
                self.hard_mask(session_id, t)
                if family in ("gps", "accel", "gyro", "controls", "drivetrain")
                else np.zeros(len(t), bool)
            )
            if not use_selected and raw_table is not None and channel in raw_table.column_names:
                rr = raw_table.filter(pc.is_valid(raw_table.column(channel)))
                if len(rr) == len(table):
                    raw_t = _values(rr, "t_session_s")
                    raw = _values(rr, channel)
                rejected |= np.isfinite(raw) & ~np.isfinite(value)
            if (
                not use_selected
                and "discard" in table.column_names
                and family in ("gps", "accel", "gyro", "controls", "drivetrain")
            ):
                rejected |= np.asarray(
                    table.column("discard").fill_null(False).to_numpy(zero_copy_only=False), bool
                )
            if use_selected:
                raw[:] = np.nan
                raw_t[:] = np.nan
                ids[:] = -1
                sources = {
                    "imu": channel,
                    "imu_swapped": {"lat_g": "long_g", "long_g": "lat_g"}.get(channel, channel),
                    "imu_rotated": channel,
                    "gps_channel": f"gps_{channel}",
                }
                for label, raw_channel in sources.items():
                    wanted = source == label
                    if not wanted.any():
                        continue
                    native = self.native(
                        session_id, [raw_channel], family=dataset.channel_family(raw_channel)
                    )
                    if native is None or raw_channel not in native.column_names:
                        continue
                    rr = native.filter(pc.is_valid(native.column(raw_channel)))
                    rt = _values(rr, "t_session_s")
                    rv = _values(rr, raw_channel)
                    if len(rt) == 0:
                        continue
                    rc = self.calibration(session_id, raw_channel)
                    ct = rc.time(rt) if rc.apply else rt
                    order_raw = np.argsort(ct, kind="stable")
                    ct, rt, rv = ct[order_raw], rt[order_raw], rv[order_raw]
                    ci = np.clip(np.searchsorted(ct, t), 0, len(ct) - 1)
                    exact = np.isclose(ct[ci], t, atol=1e-8, rtol=0) & wanted
                    raw[exact], raw_t[exact] = rv[ci[exact]], rt[ci[exact]]
                    ids[exact] = _values(rr, "sample_idx")[order_raw][ci[exact]].astype(int)
            order = np.argsort(t, kind="stable")
            t, raw_t, raw, value, ids, stints, source, rejected = (
                x[order] for x in (t, raw_t, raw, value, ids, stints, source, rejected)
            )
        gap = HEARTBEAT_S if family in ("controls", "drivetrain", "tpms") else GPS_GAP_S
        if max_age_s is not None:
            gap = min(gap, max_age_s)
        blocks = (
            self.intervals(session_id)
            if family in ("gps", "accel", "gyro", "controls", "drivetrain")
            else (np.zeros(0), np.zeros(0))
        )
        left, right, valid, reason = align_samples(
            query,
            t,
            value,
            mode=mode,
            max_age_s=gap,
            stint=stints,
            source=source,
            rejected=rejected,
            intervals=blocks,
        )
        n = len(query)
        age = np.full(n, np.nan)
        chosen = np.full(n, np.nan)
        raw_value = np.full(n, np.nan)
        raw_time = np.full(n, np.nan)
        sample_time = np.full(n, np.nan)
        src = np.full(n, "", object)
        sample_idx = np.full(n, -1)
        right_idx = np.full(n, -1)
        right_raw_time = np.full(n, np.nan)
        if len(t):
            exists = left >= 0
            left = np.maximum(left, 0)
            age = query - t[left]
            sample_time, raw_time, raw_value, src = t[left], raw_t[left], raw[left], source[left]
            sample_idx, right_idx, right_raw_time = ids[left], ids[right], raw_t[right]
            if stint is None:
                gps = self.native(session_id, ["speed_ms"], family="gps")
                if gps is not None:
                    gt = _values(gps, "t_session_s")
                    order_gps = np.argsort(gt, kind="stable")
                    gt = gt[order_gps]
                    gi = np.searchsorted(gt, query, side="right") - 1
                    stint = np.where(
                        gi >= 0, _values(gps, "stint_id")[order_gps][np.maximum(gi, 0)], np.nan
                    )
            if stint is not None:
                mismatch = exists & (stints[left] != stint)
                valid &= ~mismatch
                reason[mismatch] = "boundary"
            if mode == "offline":
                span = t[right] - t[left]
                weight = np.divide(query - t[left], span, out=np.zeros(n), where=span != 0)
                chosen = (1 - weight) * value[left] + weight * value[right]
            else:
                chosen = value[left].copy()
            for a in (age, sample_time, raw_time, raw_value, right_raw_time):
                a[~exists] = np.nan
            src[~exists] = ""
            sample_idx[~exists] = -1
            right_idx[~exists] = -1
            if mode == "causal" and use_selected:
                offline = valid & (
                    ~np.isfinite(raw_time) | np.isin(src, ["imu_rotated", "gps_position"])
                )
                reason[offline] = "offline_only"
                valid[offline] = False
            chosen[~valid] = np.nan
            substitute = valid & np.isin(src, ["gps_position", "gps_channel"])
            reason[substitute] = "substituted"
        return Measurement(
            channel,
            cal.output_unit or units(channel),
            units(channel),
            self.release_id,
            cal.revision,
            query,
            raw_time,
            sample_time,
            src,
            raw_value,
            chosen,
            age,
            np.full(n, cal.uncertainty),
            cal.timing_uncertainty_s,
            valid,
            reason,
            sample_idx,
            right_idx,
            right_raw_time,
        )

    def controls(
        self,
        session_id: str,
        family: str,
        names: list[str],
        query: np.ndarray,
        *,
        stint: np.ndarray | None = None,
    ) -> dict[str, np.ndarray]:
        """Control values on the replay clock; maneuver eligibility is downstream."""
        if self.refined:
            return {
                name: self.aligned(session_id, name, query, stint=stint).value for name in names
            }
        table = self.group(session_id, family, names)
        if table is None:
            return {}
        out = {}
        for name in names:
            t, x = channel_series(table, name, "t_session_s")
            ok = np.isfinite(t) & np.isfinite(x)
            if ok.sum() >= 10:
                order = np.argsort(t[ok], kind="stable")
                out[name] = hold_last(query, t[ok][order], x[ok][order], 2.5)
        return out


# Physical dependencies for independent target scoring. A shared source token
# means the comparison cannot supply independent validation credit.
TARGET_INPUTS = {
    "gps_position": frozenset({"gps"}),
    "gps_channel": frozenset({"gps"}),
    "gps_course": frozenset({"gps"}),
    "imu": frozenset({"imu"}),
    "imu_swapped": frozenset({"imu", "gps"}),  # selection/fit used GPS
    "imu_rotated": frozenset({"imu", "gps"}),
    "independent_heading": frozenset({"heading_reference"}),
    "discard": frozenset(),
    "none": frozenset(),
}


def independent_target(target: str, inputs: set[str]) -> bool:
    sources = TARGET_INPUTS.get(target, frozenset())
    return bool(sources and not sources.intersection(inputs))


def _stale_prefix_len(arr: np.ndarray) -> int:
    """Return the count of leading stale-sensor samples in ``arr``."""
    if arr.size <= 1:
        return 0
    finite_mask = ~np.isnan(arr)
    if not finite_mask.any():
        return 0
    first_idx = int(np.argmax(finite_mask))
    baseline = arr[first_idx]
    for i in range(first_idx + 1, arr.size):
        if np.isnan(arr[i]):
            continue
        if arr[i] != baseline:
            return i if i - first_idx >= 2 else 0
    return arr.size  # flat from first_idx to end → all-stale


def mask_stale_session_prefix(ts: pa.Table) -> pa.Table:
    """Mask the leading stale-sensor samples in each TPMS channel as NaN."""
    new_table = ts
    for c in CORNERS:
        names = [
            n for n in (f"tpms_press_{c}_bar", f"tpms_temp_{c}_c") if n in new_table.schema.names
        ]
        if not names:
            continue
        arrays = {
            n: new_table.column(new_table.schema.get_field_index(n))
            .to_numpy(zero_copy_only=False)
            .astype(np.float64)
            for n in names
        }
        stale = {n: _stale_prefix_len(a) for n, a in arrays.items()}
        proven = [v for n, v in stale.items() if v < arrays[n].size]
        corner_stale = min(proven) if proven else max(stale.values())
        if corner_stale == 0:
            continue
        for n in names:
            arr = arrays[n]
            idx = new_table.schema.get_field_index(n)
            field = new_table.schema.field(idx)
            arr[:corner_stale] = np.nan
            new_col = pa.array(
                arr.astype(field.type.to_pandas_dtype()),
                type=field.type,
                mask=np.asarray(pc.is_null(new_table.column(idx)).to_numpy(zero_copy_only=False)),
            )
            new_table = new_table.set_column(idx, n, new_col)
    return new_table


def mask_stale_stint_starts(
    ts: pa.Table,
    *,
    min_steps: int = STALE_RESTART_MIN_STEPS,
    window_s: float = STALE_RESTART_WINDOW_S,
) -> pa.Table:
    """Mask the held packet a stint starts with after a stop (#371, rule A)."""
    missing = [c for c in ("stint_id", "lap_num", "t_session_s") if c not in ts.schema.names]
    if missing:
        raise ValueError(f"the TPMS table lacks {missing}")
    stint = ts.column("stint_id").to_numpy(zero_copy_only=False)
    lap = ts.column("lap_num").to_numpy(zero_copy_only=False)
    t = ts.column("t_session_s").to_numpy(zero_copy_only=False).astype(np.float64)
    keyed = pd.DataFrame({"stint": stint, "lap": lap}).dropna()
    first_laps = keyed.groupby("stint")["lap"].min().to_numpy()
    in_lap = {ln: lap == ln for ln in first_laps}
    threshold = (min_steps - 0.5) * TPMS_PRESSURE_STEP_BAR
    new_table = ts
    for c in CORNERS:
        p_name, t_name = f"tpms_press_{c}_bar", f"tpms_temp_{c}_c"
        if p_name not in new_table.schema.names:
            continue
        p = new_table.column(p_name).to_numpy(zero_copy_only=False).astype(np.float64)
        stale = np.zeros(p.size, dtype=bool)
        for ln, rows in in_lap.items():
            idx = np.flatnonzero(rows & np.isfinite(p))
            if idx.size < 2:
                continue
            idx = idx[np.argsort(t[idx], kind="stable")]
            changed = np.flatnonzero(p[idx] != p[idx[0]])
            if not changed.size:
                continue
            first, fresh = idx[0], idx[changed[0]]
            if abs(p[fresh] - p[first]) >= threshold and t[fresh] - t[first] <= window_s:
                stale |= rows & (t < t[fresh])
        if not stale.any():
            continue
        for n in (p_name, t_name):
            if n not in new_table.schema.names:
                continue
            idx_col = new_table.schema.get_field_index(n)
            field = new_table.schema.field(idx_col)
            arr = new_table.column(idx_col).to_numpy(zero_copy_only=False).astype(np.float64)
            arr[stale] = np.nan
            new_col = pa.array(
                arr.astype(field.type.to_pandas_dtype()),
                type=field.type,
                mask=np.asarray(
                    pc.is_null(new_table.column(idx_col)).to_numpy(zero_copy_only=False)
                ),
            )
            new_table = new_table.set_column(idx_col, n, new_col)
    return new_table


def mask_stale_tpms(ts: pa.Table) -> pa.Table:
    """Every stale-TPMS rule, in order: the recording's wake-up prefix
    (:func:`mask_stale_session_prefix`), then the held packet at the start
    of each stint (:func:`mask_stale_stint_starts`). The one entry point for
    every consumer of the masked streams; ``ts`` as the latter needs it."""
    return mask_stale_stint_starts(mask_stale_session_prefix(ts))


def load_kinematics(root: Path, session_id: str) -> pa.Table | None:
    """Format adapter for existing frame and track consumers."""
    return TelemetryReader(root).kinematics(session_id)
