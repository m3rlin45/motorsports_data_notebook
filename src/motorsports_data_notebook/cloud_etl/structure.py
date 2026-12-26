"""Compute M0 intervals and sensor decisions on one approved timeline, in milliseconds."""

import json
from pathlib import Path
from types import SimpleNamespace
from typing import Any

import pyarrow as pa
import pyarrow.parquet as pq

from .._util import MergedLogFile, _post_process_session
from ..tire_etl.archive import _supplement, load_registry
from ..tire_etl.paths import default_dataset_root
from ..tire_etl.extract import build_session_timeseries, session_channel_names
from ..tire_etl.kinematics import IMU_SOURCES, reference_lap_order, score_windows, validate_session
from ..tire_etl.layouts import apply_layout_correction, detect_layout
from ..tire_etl.stints import assign_stint_ids


def recording(samples: Path, facts: dict) -> Any:
    """Restore a recording from the committed D3 files for a timeline replay."""
    channels = {}
    types = {c["name"]: pa.type_for_alias(c["type"]) for c in facts["channels"]}
    source = pq.ParquetFile(samples)
    for group in range(source.num_row_groups):
        table = source.read_row_group(group)
        if not len(table):
            continue
        name = table["channel"][0].as_py()
        values = table["f"] if pa.types.is_floating(types[name]) else table["i"]
        channels[name] = pa.table({"timecodes": table["tick_ms"], name: values.cast(types[name])})
    laps = pa.Table.from_pylist(
        facts["laps"],
        schema=pa.schema(
            {"num": pa.int64(), "kind": pa.string(), "start_ms": pa.int64(), "end_ms": pa.int64()}
        ),
    ).rename_columns(["num", "lap_type", "start_time", "end_time"])
    if laps["lap_type"].null_count:
        laps = laps.drop(["lap_type"])
    return SimpleNamespace(
        channels=channels, laps=laps, metadata={"Logger ID": facts["device_serial"]}, file_name=""
    )


def session_verdicts(base: pa.Table, supplement: pa.Table, laps: pa.Table) -> tuple[dict, dict]:
    times = (laps["end_ms"].to_numpy() - laps["start_ms"].to_numpy()) / 1000.0
    refs = reference_lap_order(
        laps["lap_num"].to_pylist(), times.tolist(), laps["lap_type"].to_pylist()
    )
    verdict = (
        validate_session(base, refs[0] if refs else None, refs)
        if len(base)
        else validate_session(supplement, None)
    )
    first, windows, n = score_windows(
        supplement,
        verdict.accel_source if verdict.accel_source in IMU_SOURCES else None,
        verdict.gps_fallback,
        imu_rot_deg=verdict.imu_rot_deg,
    )
    inside = verdict.to_json()
    # BigQuery requires finite JSON numbers. Missing regression evidence is null.
    for check in inside["checks"].values():
        for key, value in check.items():
            if value != value:
                check[key] = None
    return inside, dict(inside, window_first=first, windows=windows, n_mismatch=n)


def structure(logs: list[Any], offsets_ms: list[int], vehicle: str | None = None) -> dict:
    """Apply the same crossing correction per part and one verdict across all parts as M0."""
    if len(logs) != len(offsets_ms) or not logs or offsets_ms[0] != 0:
        raise ValueError("One offset per recording, starting at zero")
    for part in logs:
        _post_process_session(part, lap_types=("full", "out", "in"))
        det = detect_layout(part, declared_track_raw=None)
        apply_layout_correction(part, det)
    log = MergedLogFile(logs, offsets_ms=offsets_ms) if len(logs) > 1 else logs[0]
    names, _, _ = session_channel_names(log, vehicle=vehicle)
    registry = load_registry(default_dataset_root().parent / "telemetry")
    # Only the GPS and inertial families enter the sensor checks. Avoid copying high-rate
    # suspension, tire and controller readings into the native timebase tables.
    motion = {
        spec["key"]: names[spec["key"]]
        for spec in registry.values()
        if spec.get("family") in ("gps", "accel", "gyro") and spec["key"] in names
    }
    laps = log.laps
    nums = laps["num"].to_pylist()
    starts = laps["start_time"].to_pylist()
    ends = laps["end_time"].to_pylist()
    kinds = (
        laps["lap_type"].to_pylist() if "lap_type" in laps.column_names else ["full"] * len(laps)
    )
    base, _ = build_session_timeseries(
        log,
        motion,
        session_id="",
        lap_nums=nums,
        lap_starts_ms=starts,
        lap_ends_ms=ends,
        stint_ids=assign_stint_ids(laps).to_pylist(),
    )
    verdict, outside = session_verdicts(
        base,
        _supplement(log, motion, "", base),
        pa.table({"lap_num": nums, "lap_type": kinds, "start_ms": starts, "end_ms": ends}),
    )
    return {
        "layout_id": det.layout_id,
        "intervals": [
            dict(num=n, kind=k, start_ms=a, end_ms=min(b, limit))
            for n, k, a, b, limit in zip(nums, kinds, starts, ends, starts[1:] + ends[-1:])
            if a < min(b, limit)
        ],
        "verdict": json.dumps(verdict, allow_nan=False),
        "outside_windows": json.dumps(outside, allow_nan=False),
        "bindings": [
            dict(name=name, canonical=canonical, family=spec.get("family"))
            for canonical, spec in registry.items()
            if (name := names.get(spec["key"], spec["key"])) in log.channels
        ],
    }
