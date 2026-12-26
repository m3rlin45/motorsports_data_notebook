"""Parse one uploaded logger file into three Parquet files per recording and a result document.

    python -m motorsports_data_notebook.cloud_etl.parse INPUT OUTPUT_DIR

It reads one file and writes one directory, with no network or credentials. Exit status 0 means
``result.json`` holds the answer, a rejected file included. Anything else is a failed attempt.

A sample row is ``channel, ord, tick_ms, f, i``. ``ord`` is the logged order within the channel, whose
ticks can repeat or run backwards. A float of any width is in ``f`` and an integer or boolean in ``i``,
both exact, and the channel's ``type`` restores the original. Null in both is an invalid reading.
What else the file told is one row beside them: the clock, the channels and the logger's laps. The third
file holds the structure revision and the fingerprint it describes. The result document holds only
what the main database keeps.
"""

from __future__ import annotations

import hashlib
import json
import sys
import zlib
from importlib.metadata import version
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from .._util import detect_file_type
from .structure import structure

SCHEMA = pa.schema(
    [
        pa.field("channel", pa.string(), nullable=False),
        pa.field("ord", pa.int64(), nullable=False),
        pa.field("tick_ms", pa.int64(), nullable=False),
        pa.field("f", pa.float64()),
        pa.field("i", pa.int64()),
    ]
)
LAP_INTERVAL = pa.list_(
    pa.struct(
        {
            "num": pa.int64(),
            "kind": pa.string(),
            "start_ms": pa.int64(),
            "end_ms": pa.int64(),
        }
    )
)
RECORDING = pa.schema(
    {
        "fingerprint": pa.string(),
        "decoder": pa.string(),
        "device_serial": pa.string(),
        "t0_utc": pa.timestamp("ms", "UTC"),
        "clock_source": pa.string(),
        "clock": pa.string(),  # JSON
        "duration_ms": pa.int64(),
        "count": pa.int64(),
        "channels": pa.list_(
            pa.struct(
                {
                    "name": pa.string(),
                    "type": pa.string(),
                    "units": pa.string(),
                    "interpolate": pa.bool_(),
                    "count": pa.int64(),
                    "invalid": pa.int64(),
                    "not_a_number": pa.int64(),
                    "first_ms": pa.int64(),
                    "last_ms": pa.int64(),
                    "rate_hz": pa.float64(),
                    "gaps": pa.int64(),
                    "ties": pa.int64(),
                    "backward": pa.int64(),
                    "logged": pa.string(),  # JSON
                }
            )
        ),
        "laps": LAP_INTERVAL,
    }
)
STRUCTURE = pa.schema(
    {
        "fingerprint": pa.string(),
        "revision": pa.int64(),
        "layout_id": pa.string(),
        "verdict": pa.string(),
        "outside_windows": pa.string(),
        "bindings": pa.list_(
            pa.struct({"name": pa.string(), "canonical": pa.string(), "family": pa.string()})
        ),
        "intervals": LAP_INTERVAL,
    }
)
MAX_BYTES = 512 * 1024 * 1024  # inflated; the largest real XRK is 97 MB
GPS_EPOCH_MS = 315_964_800_000  # 1980-01-06 in Unix time
WEEK_MS = 604_800_000
LEAP_MS = 18_000  # GPS is ahead of UTC by 18 s since 2017

# What a person typed into the logger or RaceStudio. An XRK and its XRZ can differ here alone.
DECLARED = {
    "Driver": "driver",
    "Vehicle": "vehicle",
    "Venue": "venue",
    "Series": "series",
    "Session": "session",
    "Long Comment": "comment",
}


class Rejected(Exception):
    """The file is not a recording this parser reads. The message is a code for the team."""


def _inflate(data: bytes, limit: int = MAX_BYTES) -> bytes:
    """An XRZ is an XRK in one zlib stream, usually without its end marker."""
    if data[:1] == b"\x78":
        try:
            data = zlib.decompressobj().decompress(data, limit + 1)
        except zlib.error as exc:
            raise Rejected("unreadable") from exc
    if len(data) > limit:
        raise Rejected("too_large")
    return data


def _decode(data: bytes) -> tuple[str, str, Any]:
    log: Any
    kind = detect_file_type(data)
    library = "libibt" if kind == "ibt" else "libxrk"
    try:
        if kind == "ibt":
            from libibt import ibt

            log = ibt(data)
        else:
            from libxrk import aim_xrk

            log = aim_xrk(_inflate(data))
    except Rejected:
        raise
    except Exception as exc:  # the decoders raise whatever the bytes led them to
        raise Rejected("unreadable") from exc
    if not any(len(table) for table in log.channels.values()):
        raise Rejected("no_samples")
    return kind, f"{library} {version(library)}", log


def _samples(name: str, table: pa.Table) -> pa.Table:
    values = table[name]
    integer = pa.types.is_integer(values.type) or pa.types.is_boolean(values.type)
    if not integer and not pa.types.is_floating(values.type):
        raise ValueError(f"channel type {values.type} has no lossless column")
    n = len(table)
    f = pa.nulls(n, pa.float64()) if integer else values.cast(pa.float64())
    i = values.cast(pa.int64()) if integer else pa.nulls(n, pa.int64())
    return pa.table([pa.repeat(name, n), pa.array(np.arange(n)), table["timecodes"], f, i], SCHEMA)


def _describe(name: str, table: pa.Table, samples: pa.Table) -> dict:
    field = table.schema.field(name)
    meta = {k.decode(): v.decode() for k, v in (field.metadata or {}).items()}
    tick = samples["tick_ms"].to_numpy()
    step = np.diff(tick)
    live = step[(step > 0) & (step < 1000)]
    return {
        "name": name,
        "type": str(field.type),
        "units": meta.pop("units", ""),
        "interpolate": {"True": True, "False": False}.get(meta.pop("interpolate", "")),
        "count": len(tick),
        "invalid": table[name].null_count,
        "not_a_number": pc.sum(pc.is_nan(samples["f"])).as_py() or 0,
        "first_ms": int(tick.min()) if len(tick) else None,
        "last_ms": int(tick.max()) if len(tick) else None,
        "rate_hz": float(1000 * live.size / live.sum()) if live.size else None,
        "gaps": int((step >= 1000).sum()),
        "ties": int((step == 0).sum()),
        "backward": int((step < 0).sum()),
        "logged": json.dumps(meta, ensure_ascii=False),
    }


def _clock(log: Any) -> dict:
    """UTC at tick 0 from the receiver, or the logger's own local time for a person to place."""
    names = ("GPS_Week", "GPS_ITOW", "GPS_Fix")
    logged = {k: str(log.metadata.get(k) or "") for k in ("Log Date", "Log Time")}
    none = {"source": "logger_local", "t0_utc_ms": None, **logged}
    if not all(name in log.channels for name in names):
        return none
    week, itow, fix = (log.channels[n][n].to_numpy().astype(float) for n in names)
    good = (fix >= 2) & (week > 0) & np.isfinite(itow)
    tick = log.channels["GPS_ITOW"]["timecodes"].to_numpy()
    t0 = (GPS_EPOCH_MS + week * WEEK_MS + itow - LEAP_MS - tick)[good]
    # The receiver's week is one out for the 18 s around its change, and can be stale at power-on.
    agree = t0[np.abs(t0 - np.median(t0)) < 2000] if len(t0) else t0
    if 2 * len(agree) <= len(t0):
        return none
    return {
        **none,
        "source": "gps",
        "t0_utc_ms": round(float(np.median(agree))),
        "spread_ms": round(float(np.ptp(agree))),
        "fixes": len(agree),
        "fixes_rejected": len(t0) - len(agree),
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


def parse(data: bytes, output: Path) -> dict:
    """Write the recordings of one file under ``output`` and return the result document."""
    try:
        kind, decoder, log = _decode(data)
    except Rejected as exc:
        return {"status": "rejected", "reason": str(exc), "recordings": []}
    output.mkdir(parents=True, exist_ok=True)
    path = output / "0.parquet"
    # The same readings give the same fingerprint from an XRK, its XRZ or a renamed copy.
    digest = hashlib.sha256()
    channels = []
    with pq.ParquetWriter(path, SCHEMA, compression="zstd", use_dictionary=["channel"]) as writer:
        for name in sorted(log.channels):
            table = log.channels[name].combine_chunks()
            samples = _samples(name, table)
            channels.append(_describe(name, table, samples))
            digest.update(json.dumps([name, str(table.schema.field(name).type)]).encode())
            for column in ("tick_ms", "f", "i"):
                values = samples[column]
                digest.update(pc.is_valid(values).to_numpy(zero_copy_only=False).tobytes())
                if column == "f":
                    # A NaN's payload depends on the decoder's build, not on the reading.
                    values = pc.if_else(pc.is_nan(values), float("nan"), values)
                digest.update(pc.fill_null(values, 0).to_numpy().tobytes())
            writer.write_table(samples, row_group_size=max(len(samples), 1))
    clock = _clock(log)
    told = {
        "fingerprint": digest.hexdigest(),
        "device_serial": None if (serial := log.metadata.get("Logger ID")) is None else str(serial),
        "duration_ms": max((c["last_ms"] for c in channels if c["count"]), default=0),
        "count": sum(c["count"] for c in channels),
    }
    row = {
        **told,
        "decoder": decoder,
        "t0_utc": clock["t0_utc_ms"],
        "clock_source": clock["source"],
        "clock": json.dumps(clock),
        "channels": channels,
        "laps": [
            {
                "num": lap["num"],
                "kind": lap.get("lap_type"),
                "start_ms": lap["start_time"],
                "end_ms": lap["end_time"],
            }
            for lap in log.laps.to_pylist()
        ],
    }
    derived = {"revision": 2, "fingerprint": told["fingerprint"]}
    if kind == "aim":
        # The raw import stays usable when a logger cannot supply a usable motion trace.
        try:
            derived.update(structure([log], [0]))
        except (ArithmeticError, ValueError, TypeError, IndexError, KeyError, pa.ArrowInvalid):
            pass
    facts = output / "0.recording.parquet"
    pq.write_table(pa.Table.from_pylist([row], RECORDING), facts, compression="zstd")
    analysis = output / "0.structure.parquet"
    pq.write_table(pa.Table.from_pylist([derived], STRUCTURE), analysis, compression="zstd")
    declared = {ours: str(log.metadata.get(theirs) or "") for theirs, ours in DECLARED.items()}
    recording = {
        "ord": 0,
        "periods": _periods(log, derived, clock, told["duration_ms"]),
        "channel_catalogue": [{"name": c["name"], "units": c["units"]} for c in channels],
        **told,
        "clock": clock,
        "declared": declared,
        "files": [
            {
                "name": file.name,
                "bytes": file.stat().st_size,
                "sha256": hashlib.sha256(file.read_bytes()).hexdigest(),
            }
            for file in (facts, path, analysis)
        ],
    }
    return {"status": "parsed", "format": kind, "decoder": decoder, "recordings": [recording]}


def main(argv: list[str]) -> int:
    source, output = map(Path, argv)
    output.mkdir(parents=True, exist_ok=True)
    result = parse(source.read_bytes(), output)
    (output / "result.json").write_text(json.dumps(result, ensure_ascii=False, allow_nan=False))
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
