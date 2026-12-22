"""Raw tire telemetry in Arrow and Parquet. Each row group is one native timebase, with nulls in other
families' columns. See data/tire_dataset/README.md for the schema.
"""

from __future__ import annotations

import json
import logging
import os
from dataclasses import dataclass
from functools import lru_cache
from datetime import datetime, timezone
from pathlib import Path
from typing import TYPE_CHECKING, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq
import yaml

from .paths import (
    default_dataset_root,
    laps_dir,
    manifest_path,
    sessions_dir,
    timeseries_dir,
)

if TYPE_CHECKING:
    from .extract import ExtractResult

logger = logging.getLogger(__name__)


@dataclass(frozen=True)
class ManifestEntry:
    session_id: str
    xrk_path: str
    xrk_mtime_ns: int
    file_size: int
    extractor_version: str
    status: str
    n_laps: int
    n_samples: int
    date: str  # ISO YYYY-MM-DD
    extracted_at: str  # ISO UTC


def load_manifest(dataset_root: Path) -> dict[str, dict]:
    """Load MANIFEST.jsonl keyed by ``xrk_path`` for fast lookup."""
    path = manifest_path(dataset_root)
    if not path.exists():
        return {}
    out: dict[str, dict] = {}
    for line in path.read_text().splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            entry = json.loads(line)
        except json.JSONDecodeError:
            continue
        if "xrk_path" in entry:
            out[entry["xrk_path"]] = entry
    return out


def _write_manifest(dataset_root: Path, entries: list[dict]) -> None:
    path = manifest_path(dataset_root)
    path.parent.mkdir(parents=True, exist_ok=True)

    entries_sorted = sorted(entries, key=lambda e: (e.get("date", ""), e.get("session_id", "")))
    lines = [json.dumps(e, sort_keys=True, ensure_ascii=False) for e in entries_sorted]
    content = "\n".join(lines) + ("\n" if lines else "")
    tmp = path.with_suffix(".jsonl.tmp")
    tmp.write_text(content)
    os.replace(tmp, path)


def _update_manifest(dataset_root: Path, new_entry: dict) -> None:
    existing = load_manifest(dataset_root)
    existing[new_entry["xrk_path"]] = new_entry
    _write_manifest(dataset_root, list(existing.values()))


def remove_manifest_entries(dataset_root: Path, xrk_paths: list[str]) -> int:
    """Drop the manifest rows of ``xrk_paths``; returns how many were removed."""
    existing = load_manifest(dataset_root)
    removed = 0
    for p in xrk_paths:
        if existing.pop(p, None) is not None:
            removed += 1
    if removed:
        _write_manifest(dataset_root, list(existing.values()))
    return removed


def _partition_for_date(date_str: str) -> str:
    return date_str[:7]  # YYYY-MM


def _read_partition(path: Path) -> pa.Table | None:
    if not path.exists():
        return None
    return pq.read_table(path)


def _atomic_write_parquet(table: pa.Table, target: Path) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_suffix(".parquet.tmp")
    pq.write_table(table, tmp, compression="zstd", compression_level=3)
    os.replace(tmp, target)


TIMESERIES_SCHEMA_VERSION = 9
# An interval at least this long inside a timebase is a dropout, not a
# sample period: it is excluded from the rate and counted as gap time.
RATE_GAP_S = 1.0
# Largest magnitude float16 represents; a channel with a finite value beyond
# it stays float32 whatever its source.
_FLOAT16_MAX = 65504.0
_TIMESERIES_KEY_TYPES = {
    "session_id": pa.string(),
    "timebase": pa.string(),
    "family": pa.string(),
    "lap_num": pa.int16(),
    "stint_id": pa.int16(),
    "sample_idx": pa.int32(),
    "t_session_s": pa.float64(),
    "t_lap_s": pa.float32(),
    "discard": pa.bool_(),
}
TIMESERIES_KEY_COLUMNS = list(_TIMESERIES_KEY_TYPES)
FAMILIES = ("gps", "accel", "gyro", "tpms", "surface", "controls", "drivetrain")
_META_TIMEBASES = b"tire_etl.timebases"
_META_KINEMATICS = b"tire_etl.kinematics"
_META_SCHEMA = b"tire_etl.schema"


@lru_cache(maxsize=1)
def legacy_registry() -> dict[str, dict]:
    """The fixed set of channels encoded in the original native family layout."""
    path = default_dataset_root().parent / "telemetry" / "channels.yaml"
    return {c: spec for c, spec in yaml.safe_load(path.read_text()).items() if spec.get("family")}


def channel_family(name: str) -> str | None:
    return legacy_registry().get(name, {}).get("family")  # type: ignore[no-any-return]


def family_columns(names: Iterable[str], family: str) -> list[str]:
    """The channel columns of ``family`` among ``names``, in their order."""
    return [n for n in names if channel_family(n) == family]


def narrowest_float(values: np.ndarray, *, float64: bool = False) -> pa.Array:
    """Use the narrowest float dtype that round-trips every finite sample exactly. GPS positions keep
    float64.
    """
    v = np.asarray(values)
    if float64:
        return pa.array(v.astype(np.float64), type=pa.float64())
    v32 = v.astype(np.float32)
    finite = v32[np.isfinite(v32)]
    if (
        finite.size
        and float(np.max(np.abs(finite))) <= _FLOAT16_MAX
        and np.array_equal(finite.astype(np.float16).astype(np.float32), finite)
    ):
        return pa.array(v32.astype(np.float16), type=pa.float16())
    return pa.array(v32, type=pa.float32())


def build_timeseries_table(session_id: str, parts: list[tuple[str, str, pa.Table]]) -> pa.Table:
    """Assemble the session table from per-timebase parts."""
    tables: list[pa.Table] = []
    for timebase, family, tbl in parts:
        if len(tbl) == 0:
            continue
        n = len(tbl)
        tbl = tbl.add_column(0, "family", pa.array([family] * n, type=pa.string()))
        tbl = tbl.add_column(0, "timebase", pa.array([timebase] * n, type=pa.string()))
        tbl = tbl.add_column(0, "session_id", pa.array([session_id] * n, type=pa.string()))
        tables.append(tbl)
    if not tables:
        return pa.table({})
    merged = pa.concat_tables(tables, promote_options="default")
    channels = [c for c in merged.schema.names if c not in TIMESERIES_KEY_COLUMNS]
    order = [c for c in TIMESERIES_KEY_COLUMNS if c in merged.schema.names]
    for fam in FAMILIES:
        order += sorted(family_columns(channels, fam))
    order += sorted(c for c in channels if channel_family(c) is None)
    return merged.select(order)


def timeseries_summary(table: pa.Table) -> list[dict]:
    """One entry per timebase: name, family, row count, rate (Hz) and the channels it carries."""
    if len(table) == 0 or "timebase" not in table.schema.names:
        return []
    out: list[dict] = []
    tb_col = table.column("timebase")
    for name in pc.unique(tb_col).to_pylist():
        sub = table.filter(pc.equal(tb_col, name))
        t = np.sort(
            np.asarray(sub.column("t_session_s").to_numpy(zero_copy_only=False), dtype=float)
        )
        dt = np.diff(t)
        live = dt[(dt > 0) & (dt < RATE_GAP_S)]
        rate = float(live.size / live.sum()) if live.size and live.sum() > 0 else float("nan")
        gaps = dt[dt >= RATE_GAP_S]
        channels = [
            c
            for c in sub.schema.names
            if c not in TIMESERIES_KEY_COLUMNS and sub.column(c).null_count < len(sub)
        ]
        out.append(
            {
                "timebase": name,
                "family": sub.column("family")[0].as_py(),
                "n": len(sub),
                "rate_hz": rate,
                "gap_s": float(gaps.sum()) if gaps.size else 0.0,
                "n_gaps": int(gaps.size),
                "channels": channels,
            }
        )
    out.sort(
        key=lambda e: (
            FAMILIES.index(e["family"]) if e["family"] in FAMILIES else 99,
            e["timebase"],
        )
    )
    return out


def write_timeseries(
    table: pa.Table,
    target: Path,
    *,
    summary: list[dict] | None = None,
    kinematics: dict | None = None,
    compression_level: int = 9,
) -> None:
    """Write one Parquet row group per native timebase. Store schema, timebase, and kinematics
    metadata alongside the samples.
    """
    if "timebase" in table.schema.names and len(table) > 1:
        idx = pc.sort_indices(
            table, sort_keys=[("timebase", "ascending"), ("t_session_s", "ascending")]
        )
        table = table.take(idx)
    meta = dict(table.schema.metadata or {})
    meta[_META_SCHEMA] = str(TIMESERIES_SCHEMA_VERSION).encode()
    if summary is not None:
        meta[_META_TIMEBASES] = json.dumps(summary).encode()
    if kinematics is not None:
        meta[_META_KINEMATICS] = json.dumps(kinematics).encode()
    table = table.replace_schema_metadata(meta)
    target.parent.mkdir(parents=True, exist_ok=True)
    tmp = target.with_suffix(".parquet.tmp")
    wide_floats = [f.name for f in table.schema if f.type in (pa.float32(), pa.float64())]
    strings = [f.name for f in table.schema if pa.types.is_string(f.type)]
    encoding = {"sample_idx": "DELTA_BINARY_PACKED"} if "sample_idx" in table.schema.names else {}
    writer_opts: dict = dict(
        compression="zstd",
        compression_level=compression_level,
        use_dictionary=strings,
        use_byte_stream_split=wide_floats,
        column_encoding=encoding,
    )
    if "timebase" in table.schema.names and len(table):
        tb = table.column("timebase").to_numpy(zero_copy_only=False)
        bounds = np.flatnonzero(np.concatenate([[True], tb[1:] != tb[:-1], [True]]))
        with pq.ParquetWriter(tmp, table.schema, **writer_opts) as w:
            for a, b in zip(bounds[:-1], bounds[1:]):
                piece = table.slice(int(a), int(b - a))
                w.write_table(piece, row_group_size=max(len(piece), 1))
    else:
        pq.write_table(table, tmp, **writer_opts)
    os.replace(tmp, target)


def timeseries_path(dataset_root: Path, session_id: str) -> Path | None:
    """The session's timeseries file, or None."""
    files = sorted(timeseries_dir(dataset_root).glob(f"*/{session_id}.parquet"))
    return files[0] if files else None


def timeseries_metadata(path: Path) -> dict:
    """``{"schema": int | None, "timebases": [...], "kinematics": {...} | None}``
    from the file's schema metadata."""
    meta = pq.read_schema(path).metadata or {}
    schema = meta.get(_META_SCHEMA)
    tbs = meta.get(_META_TIMEBASES)
    kin = meta.get(_META_KINEMATICS)
    return {
        "schema": int(schema) if schema else None,
        "timebases": json.loads(tbs) if tbs else [],
        "kinematics": json.loads(kin) if kin else None,
    }


def validate_timeseries_schema(path: Path, schema: pa.Schema, *, supplement: bool = False) -> None:
    raw = (schema.metadata or {}).get(_META_SCHEMA)
    expected = f"this code reads schema {TIMESERIES_SCHEMA_VERSION} only — re-extract the dataset"
    try:
        found = int(raw) if raw is not None else None
    except ValueError as exc:
        raise ValueError(f"{path.name}: malformed timeseries schema {raw!r}, {expected}") from exc
    if found != TIMESERIES_SCHEMA_VERSION:
        raise ValueError(
            f"{path.name}: timeseries schema {found if found is not None else 'missing'}, "
            f"{expected}"
        )
    for name, expected_type in _TIMESERIES_KEY_TYPES.items():
        indices = schema.get_all_field_indices(name)
        if not indices and (
            name == "discard"
            or (supplement and name in ("lap_num", "stint_id", "sample_idx", "t_lap_s"))
        ):
            continue
        if len(indices) != 1 or schema.field(indices[0]).type != expected_type:
            raise ValueError(
                f"{path.name}: invalid timeseries layout, expected one {name!r} column "
                f"of type {expected_type} — re-extract the dataset"
            )


def _anti_join_and_concat(
    existing: pa.Table | None,
    new_rows: pa.Table,
    *,
    key: str = "session_id",
    drop_ids: set[str] | None = None,
) -> pa.Table:
    """Return ``existing`` rows with matching session_id removed, then concat ``new_rows``."""
    if existing is None or len(existing) == 0:
        return new_rows
    incoming_ids = set(new_rows.column(key).to_pylist()) if len(new_rows) > 0 else set()
    incoming_ids |= set(drop_ids or ())
    if not incoming_ids:
        if len(new_rows) == 0:
            return existing
        return pa.concat_tables([existing, new_rows], promote_options="default")
    mask = pc.invert(pc.is_in(existing.column(key), pa.array(list(incoming_ids))))
    keep = existing.filter(mask)
    if len(new_rows) == 0:
        return keep
    # Align schemas before concat (missing columns become null), then put the
    # columns in the incoming rows' order so every partition shares one
    # column order — pa.concat_tables without promotion (used by readers)
    # rejects partitions whose schemas differ only in order.
    merged = pa.concat_tables([keep, new_rows], promote_options="default")
    order = [c for c in new_rows.schema.names] + [
        c
        for c in merged.schema.names
        # A column the incoming rows no longer write (dropped by a schema
        # bump) is kept only while an older row still carries a value.
        if c not in new_rows.schema.names and merged.column(c).null_count < len(merged)
    ]
    return merged.select(order)


def _sort_sessions(table: pa.Table) -> pa.Table:
    if len(table) == 0:
        return table
    sort_keys = [("date", "ascending"), ("session_id", "ascending")]
    indices = pc.sort_indices(table, sort_keys=sort_keys)
    return table.take(indices)


def _sort_laps(table: pa.Table) -> pa.Table:
    if len(table) == 0:
        return table
    indices = pc.sort_indices(
        table, sort_keys=[("session_id", "ascending"), ("lap_num", "ascending")]
    )
    return table.take(indices)


def upsert_session(
    dataset_root: Path,
    result: "ExtractResult",
    *,
    all_xrk_paths: list[Path] | None = None,
    car_overrides: dict[str, str] | None = None,
    preserve_samples: bool = False,
) -> None:
    """Write one session's tables into the dataset, replacing prior rows."""
    if len(result.session_row) != 1:
        raise ValueError("ExtractResult.session_row must have exactly one row")

    session_id = result.session_row.column("session_id")[0].as_py()
    date_str = str(result.session_row.column("date")[0].as_py())
    partition = _partition_for_date(date_str)
    extracted_at = datetime.now(tz=timezone.utc).isoformat(timespec="seconds")

    n_samples = len(result.timeseries)
    if preserve_samples:
        ts_path = timeseries_dir(dataset_root) / partition / f"{session_id}.parquet"
        n_samples = pq.ParquetFile(ts_path).metadata.num_rows if ts_path.exists() else 0
    elif n_samples > 0:
        ts_path = timeseries_dir(dataset_root) / partition / f"{session_id}.parquet"
        write_timeseries(
            result.timeseries,
            ts_path,
            summary=getattr(result, "timebases", None),
            kinematics=getattr(result, "kinematics", None),
        )
    else:
        stale = timeseries_path(dataset_root, str(session_id))
        if stale is not None:
            stale.unlink()

    sess_path = sessions_dir(dataset_root) / f"{partition}.parquet"
    existing_sessions = _read_partition(sess_path)
    merged_sessions = _anti_join_and_concat(existing_sessions, result.session_row)
    merged_sessions = _sort_sessions(merged_sessions)
    _atomic_write_parquet(merged_sessions, sess_path)

    laps_path = laps_dir(dataset_root) / f"{partition}.parquet"
    existing_laps = _read_partition(laps_path)
    if len(result.laps_rows) > 0 or existing_laps is not None:
        merged_laps = _anti_join_and_concat(
            existing_laps, result.laps_rows, drop_ids={str(session_id)}
        )
        if len(merged_laps) > 0:
            merged_laps = _sort_laps(merged_laps)
        _atomic_write_parquet(merged_laps, laps_path)

    extractor_version = result.session_row.column("extractor_version")[0].as_py()
    n_laps = result.session_row.column("n_laps")[0].as_py()
    if all_xrk_paths is None:
        all_xrk_paths = [Path(result.session_row.column("xrk_path")[0].as_py())]
    for p in all_xrk_paths:
        try:
            stat = p.stat()
            mtime_ns = stat.st_mtime_ns
            size = stat.st_size
        except OSError:
            mtime_ns = result.session_row.column("xrk_mtime_ns")[0].as_py()
            size = result.session_row.column("file_size")[0].as_py()
        entry = {
            "session_id": session_id,
            "xrk_path": str(p),
            "xrk_mtime_ns": mtime_ns,
            "file_size": size,
            "extractor_version": extractor_version,
            "status": result.status,
            "n_laps": n_laps,
            "n_samples": n_samples,
            "date": date_str,
            "extracted_at": extracted_at,
        }
        # Present only on a recording session_overrides.yaml corrects: the
        # extractor re-extracts a file whose correction no longer matches.
        if car_overrides and str(p) in car_overrides:
            entry["car_override"] = car_overrides[str(p)]
        _update_manifest(dataset_root, entry)


def prune_orphan_sessions(dataset_root: Path) -> dict[str, int]:
    """Drop session/lap rows and timeseries files whose session_id the manifest no longer lists."""
    live = {e["session_id"] for e in load_manifest(dataset_root).values() if "session_id" in e}
    counts = {"session_rows": 0, "lap_rows": 0, "timeseries_files": 0}
    if not live:
        return counts
    live_arr = pa.array(sorted(live))
    for sub, counter in (
        (sessions_dir(dataset_root), "session_rows"),
        (laps_dir(dataset_root), "lap_rows"),
    ):
        if not sub.exists():
            continue
        for part in sorted(sub.glob("*.parquet")):
            table = pq.read_table(part)
            if len(table) == 0 or "session_id" not in table.schema.names:
                continue
            mask = pc.is_in(table.column("session_id"), live_arr)
            kept = table.filter(mask)
            dropped = len(table) - len(kept)
            if dropped:
                counts[counter] += dropped
                if len(kept) == 0:
                    part.unlink()
                else:
                    _atomic_write_parquet(kept, part)
    ts_root = timeseries_dir(dataset_root)
    if ts_root.exists():
        for f in sorted(ts_root.glob("*/*.parquet")):
            if f.stem not in live:
                f.unlink()
                counts["timeseries_files"] += 1
                if not any(f.parent.iterdir()):
                    f.parent.rmdir()
    if any(counts.values()):
        logger.info("pruned orphans: %s", counts)
    return counts


def manifest_groups(entries: list[dict]) -> dict[tuple[str, ...], dict]:
    """Group manifest entries by session, keyed by the sorted tuple of file paths."""
    by_sid: dict[str, dict] = {}
    for e in entries:
        g = by_sid.setdefault(
            e["session_id"], {"paths": [], "status": e.get("status"), "n_laps": e.get("n_laps")}
        )
        g["paths"].append(e["xrk_path"])
    return {tuple(sorted(g["paths"])): g for g in by_sid.values()}


def compare_manifests(base: list[dict], current: list[dict]) -> dict[str, list]:
    """Describe how ``current`` differs from ``base`` at the file-group level."""
    gb = manifest_groups(base)
    gc = manifest_groups(current)
    base_files = {p for key in gb for p in key}
    cur_files = {p for key in gc for p in key}
    out: dict[str, list] = {"regrouped": [], "added": [], "removed": [], "changed": []}
    for key, g in gc.items():
        if key in gb:
            b = gb[key]
            if b["status"] != g["status"] or b["n_laps"] != g["n_laps"]:
                out["changed"].append(
                    {
                        "paths": list(key),
                        "status": (b["status"], g["status"]),
                        "n_laps": (b["n_laps"], g["n_laps"]),
                    }
                )
        elif any(p in base_files for p in key):
            out["regrouped"].append(
                {"paths": list(key), "status": g["status"], "n_laps": g["n_laps"]}
            )
        else:
            out["added"].append({"paths": list(key), "status": g["status"], "n_laps": g["n_laps"]})
    for key, g in gb.items():
        if key in gc:
            continue
        if not any(p in cur_files for p in key):
            out["removed"].append(
                {"paths": list(key), "status": g["status"], "n_laps": g["n_laps"]}
            )
    return out
