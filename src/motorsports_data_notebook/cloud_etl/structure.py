"""Compute M0 intervals and sensor decisions on one approved timeline, in milliseconds."""

import json
import sys
from types import SimpleNamespace
from typing import Any, BinaryIO

import numpy as np
import pyarrow as pa

from .._util import MergedLogFile, _post_process_session
from ..tire_etl.archive import _supplement, load_registry
from ..tire_etl.paths import default_dataset_root
from ..tire_etl.extract import build_session_timeseries, session_channel_names
from ..tire_etl.kinematics import session_verdicts
from ..tire_etl.layouts import apply_layout_correction, detect_layout
from ..tire_etl.stints import assign_stint_ids


def recording(stream: BinaryIO, facts: dict) -> Any:
    """Reconstruct the M0 inputs from the decoder's channel batches."""
    channels = {}
    fields = {c["name"]: c for c in facts["channels"]}
    for batch in pa.ipc.open_stream(stream):
        name = batch["channel"][0].as_py()
        field = fields[name]
        dtype = pa.type_for_alias(field["type"])
        values = batch["f"] if pa.types.is_floating(dtype) else batch["i"]
        schema = pa.schema(
            [
                ("timecodes", pa.int64()),
                pa.field(name, dtype, metadata={"units": field["units"]}),
            ]
        )
        channels[name] = pa.Table.from_arrays([batch["tick_ms"], values.cast(dtype)], schema=schema)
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


def _periods(log: Any, derived: dict, clock: dict, duration: int) -> list[dict]:
    """Prefer clipped logger laps after gate correction. Never infer a missing edge."""
    laps = derived.get("intervals", [])
    if not laps:
        return []
    speed = log.channels.get("GPS Speed")
    if speed is None:
        tick = velocity = np.array([])
    else:
        tick = speed["timecodes"].to_numpy()
        velocity = speed["GPS Speed"].to_numpy()
    verified = bool(
        derived.get("layout_id")
        and clock["source"] == "gps"
        and clock["fixes"] >= 3
        and not clock["fixes_rejected"]
        and clock["spread_ms"] <= 100
        and speed is not None
        and (speed.schema.field("GPS Speed").metadata or {}).get(b"units") == b"m/s"
        and np.all(np.diff(tick) > 0)
    )
    groups: list[list[dict]] = []
    for lap in laps:
        if (
            not groups
            or lap["kind"] == "out"
            or groups[-1][-1]["kind"] == "in"
            or lap["start_ms"] != groups[-1][-1]["end_ms"]
        ):
            groups.append([])
        groups[-1].append(lap)
    periods: list[dict] = []
    for rows in groups:
        left = max(0, int(rows[0]["start_ms"]))
        right = min(duration + 1, int(rows[-1]["end_ms"]))
        if not 0 <= left < right or (periods and left < periods[-1]["limit_ms"]):
            return []
        proof = 0
        if verified:
            lo, hi = np.searchsorted(tick, [left, right])
            fragment = velocity[lo:hi]
            if (
                len(fragment) >= 3
                and np.isfinite(fragment).all()
                and np.max(np.diff(tick[lo:hi])) <= 1000
                and tick[lo] - left <= 1000
                and right - tick[hi - 1] <= 1000
            ):
                proof |= 8
                # M0's 30 km/h pit-exit gate. A logger started at speed
                # cannot supply that edge, even if the decoder says "out".
                if (
                    rows[0]["kind"] == "out"
                    and left == rows[0]["start_ms"]
                    and 0 <= fragment[0] * 3.6 < 30
                ):
                    proof |= 1
                if (
                    rows[-1]["kind"] == "in"
                    and right == rows[-1]["end_ms"]
                    and 0 <= fragment[-1] * 3.6 < 30
                ):
                    proof |= 2
                if any(row["kind"] == "full" for row in rows) and max(fragment) * 3.6 >= 30:
                    proof |= 4
        periods.append(dict(start_ms=left, limit_ms=right, proof=proof))
    return periods if len(periods) <= 256 else []


def analyze(stream: BinaryIO) -> dict:
    facts = json.loads(stream.readline())
    log = recording(stream, facts)
    try:
        result = structure([log], [0])
    except (ArithmeticError, ValueError, TypeError, IndexError, KeyError, pa.ArrowInvalid):
        # Some recordings lack enough GPS or motion data for a solution.
        return {}
    result["periods"] = _periods(log, result, json.loads(facts["clock"]), facts["duration_ms"])
    return result


if __name__ == "__main__":
    print(json.dumps(analyze(sys.stdin.buffer), allow_nan=False))
