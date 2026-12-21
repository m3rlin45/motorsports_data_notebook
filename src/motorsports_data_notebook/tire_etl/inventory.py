"""Private archive inventory, independent of car, layout and tire eligibility.

Only aggregate reports may be published. The inventory contains private paths
and digests and is intended for a local release directory.
"""

from __future__ import annotations

import argparse
import csv
import hashlib
import json
import logging
import os
import re
import struct
import sys
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from dataclasses import replace
from datetime import datetime, timedelta, timezone
from importlib.metadata import version
from pathlib import Path
from types import SimpleNamespace
from typing import Any
from zoneinfo import ZoneInfo

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

from .. import profiles
from .dataset import load_manifest, timeseries_path
from .discovery import parse_filename, scan_aim_tree, group_split_sessions, stem_key
from .extract import (
    MERGE_MAX_GAP_S,
    _log_end_ms,
    _try_parse_log_start_utc,
    _wanted_channels,
    _pressure_to_bar,
    load_and_correct_session,
)
from .layouts import detect_layout
from .overrides import apply_override, load_overrides, override_for

NATIVE_EXTENSIONS = {".xrk", ".xrz"}
MEDIA_EXTENSIONS = {".mp4", ".mov", ".avi"}
INVENTORY_VERSION = 1
TARGET_LAYOUTS = {"fuji_gp", "tsukuba_2000", "sodegaura"}
SHOCK_KEYS = ("shock_fl", "shock_fr", "shock_rl", "shock_rr")
BRAKE_KEYS = ("brake", "brake_rear")


def canonical_json(value: Any) -> bytes:
    return json.dumps(
        value, sort_keys=True, ensure_ascii=False, allow_nan=False, separators=(",", ":")
    ).encode("utf-8")


def stable_key(kind: str, *parts: Any) -> str:
    return f"{kind}-{hashlib.sha256(canonical_json(parts)).hexdigest()[:32]}"


def file_digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def _file_state(path: Path) -> tuple[int, int, int]:
    stat = path.stat()
    return stat.st_size, stat.st_mtime_ns, stat.st_ino


def _mirror_state(root: Path) -> tuple[str, dict[str, tuple[int, int, int]]]:
    try:
        marker = (root / ".backup-status").read_text().strip()
        if not marker.startswith("last_success="):
            raise ValueError("missing successful marker")
        datetime.fromisoformat(marker.removeprefix("last_success="))
        files = {
            p.relative_to(root).as_posix(): _file_state(p)
            for day in root.iterdir()
            if day.is_dir() and re.fullmatch(r"\d{4}-\d{2}-\d{2}", day.name)
            for p in sorted(day.rglob("*"))
            if p.is_file()
            and not any(part.startswith(".tmp.") for part in p.relative_to(root).parts)
        }
    except (OSError, ValueError) as exc:
        raise RuntimeError("Mirror unavailable or missing a successful backup marker") from exc
    if not files or not any(Path(name).suffix.lower() in NATIVE_EXTENSIONS for name in files):
        raise RuntimeError("Mirror contains no native recordings")
    return marker, files


def _portable_path(path: str) -> tuple[str, str]:
    # Manifest paths can have a previous mount or Windows drive prefix.
    p = Path(path.replace("\\", "/"))
    return p.parent.name, p.name.casefold()


def _metadata(field: Any, key: str) -> str | None:
    raw = (field.metadata or {}).get(key.encode())
    return raw.decode(errors="replace") if raw is not None else None


def _bound(field: Any, key: str) -> float | None:
    try:
        value = float(_metadata(field, key) or "nan")
        return value if np.isfinite(value) and abs(value) < 1e20 else None
    except ValueError:
        return None


def signal_stats(t: np.ndarray, v: np.ndarray, field: Any) -> dict:
    finite = v[np.isfinite(v)]
    diffs = np.diff(t)
    steps = diffs[diffs > 0]
    unique = np.unique(finite)
    lo, hi = _bound(field, "display_range_min"), _bound(field, "display_range_max")
    return {
        "unit": _metadata(field, "units"),
        "sample_policy": "native",
        "sample_count": len(v),
        "finite_count": len(finite),
        "varying": len(unique) > 1,
        "first_s": float(t[0] / 1000) if len(t) else None,
        "last_s": float(t[-1] / 1000) if len(t) else None,
        "median_rate_hz": float(1000 / np.median(steps)) if len(steps) else None,
        "gaps_gt_1s": int(np.sum(diffs > 1000)),
        "max_gap_s": float(max(0, np.max(diffs)) / 1000) if len(diffs) else None,
        "nonincreasing_clock_samples": int(np.sum(diffs <= 0)),
        "minimum": float(unique[0]) if len(unique) else None,
        "maximum": float(unique[-1]) if len(unique) else None,
        "observed_min_step": float(np.min(np.diff(unique))) if len(unique) > 1 else None,
        "observed_plateaus": int(np.sum(np.diff(v) == 0)),
        "display_range_min": lo,
        "display_range_max": hi,
        "at_display_min_count": int(np.sum(finite == lo)) if lo is not None else None,
        "at_display_max_count": int(np.sum(finite == hi)) if hi is not None else None,
        "source_type": _metadata(field, "source_type"),
    }


def _common_movement(
    channels: dict[str, tuple[np.ndarray, np.ndarray]], keys: tuple[str, ...]
) -> dict:
    """Candidate overlap using real native samples, with 200-ms age and no fill across gaps."""
    candidate = all(
        key in channels and len(np.unique(channels[key][1][np.isfinite(channels[key][1])])) >= 2
        for key in keys
    )
    empty = {
        "candidate": candidate,
        "overlap_moving_s": 0.0,
        "overlap_decelerating_s": 0.0,
        "intervals_20s": [],
    }
    if not candidate or "gps_speed" not in channels:
        return empty
    t, speed = channels["gps_speed"]
    if len(t) < 2:
        return empty
    dt = np.diff(t) / 1000
    dt_valid = (dt > 0) & (dt <= 0.2)
    moving = np.isfinite(speed[1:]) & (speed[1:] > 5 / 3.6) & dt_valid
    for key in keys:
        clock, values = channels[key]
        index = np.searchsorted(clock, t[1:], side="right") - 1
        idx = np.maximum(index, 0)
        moving &= (index >= 0) & (t[1:] - clock[idx] <= 200) & np.isfinite(values[idx])
    braking = moving & ((speed[1:] - speed[:-1]) < -1.0 * dt)
    # Record candidate coverage on a fixed 20-second recording-local grid. A
    # bin is support only to the extent of its observed overlapped seconds.
    bins = np.floor_divide(t[1:], 20000)
    intervals = []
    for window in np.unique(bins[moving]):
        in_window = bins == window
        intervals.append(
            {
                "start_s": int(window) * 20,
                "end_s": (int(window) + 1) * 20,
                "moving_s": float(dt[moving & in_window].sum()),
                "decelerating_s": float(dt[braking & in_window].sum()),
            }
        )
    return {
        "candidate": True,
        "overlap_moving_s": float(dt[moving].sum()),
        "overlap_decelerating_s": float(dt[braking].sum()),
        "intervals_20s": intervals,
    }


def _complete_recoverable_windows(path: Path, row: dict) -> dict:
    """Fill window evidence in a staged inventory produced before intervals were computed."""
    varying = {
        key
        for channel in row.get("channels", {}).values()
        if channel["varying"]
        for key in channel["canonical_keys"]
    }
    candidates = {}
    row = dict(row)
    for name, keys in (("shock", SHOCK_KEYS), ("paired_brake", BRAKE_KEYS)):
        info = row.get(name)
        if info is None or "intervals_20s" in info:
            continue
        candidate = all(key in varying for key in keys)
        if candidate and "gps_speed" in varying:
            candidates[name] = keys
        else:
            row[name] = {
                "candidate": candidate,
                "overlap_moving_s": 0.0,
                "overlap_decelerating_s": 0.0,
                "intervals_20s": [],
            }
    if not candidates:
        return row
    log, _ = load_and_correct_session(path)
    needed = {"gps_speed", *(key for group in candidates.values() for key in group)}
    channels = {}
    for name, stats in row["channels"].items():
        for key in set(stats["canonical_keys"]) & needed:
            table = log.channels[name]
            channels[key] = (
                table["timecodes"].to_numpy().astype("<i8"),
                table[name].to_numpy(zero_copy_only=False).astype("<f8"),
            )
    return {
        **row,
        **{name: _common_movement(channels, group) for name, group in candidates.items()},
    }


def _compare_parquet(path: Path | None, channels: dict, start_offset: int) -> dict[str, dict]:
    if path is None:
        return {}
    pf = pq.ParquetFile(path)
    keys = sorted(set(channels) & set(pf.schema_arrow.names))
    comparisons = {}
    tables = [
        pf.read_row_group(i, columns=["t_session_s", *keys]) for i in range(pf.num_row_groups)
    ]
    for key in keys:
        t, v = channels[key]
        order = np.argsort(t, kind="stable")
        t, v = t[order] + start_offset, v[order]
        blocks = [table for table in tables if table[key].null_count != len(table)]
        if not blocks:
            continue
        pt = np.concatenate(
            [np.rint(table["t_session_s"].to_numpy() * 1000).astype(np.int64) for table in blocks]
        )
        pv = np.concatenate(
            [table[key].to_numpy(zero_copy_only=False).astype(float) for table in blocks]
        )
        where = np.searchsorted(t, pt)
        right = np.searchsorted(t, pt, side="right")
        inside = where < len(t)
        indices = np.minimum(where, len(t) - 1)
        clock = inside & (t[indices] == pt)
        _, reverse, counts = np.unique(pt, return_inverse=True, return_counts=True)
        # The old sample rows do not contain a per-source file identifier.
        # Repeated times within either clock cannot be paired uniquely.
        ambiguous = clock & ((right - where != 1) | (counts[reverse] != 1))
        unique_clock = clock & ~ambiguous
        raw_finite = np.isfinite(v[indices])
        stored_finite = np.isfinite(pv)
        exact = unique_clock & stored_finite & raw_finite
        checked = int(exact.sum())
        diff = np.abs(pv[exact] - v[indices[exact]])
        comparisons[key] = {
            "exact_clock_pairs": int(clock.sum()),
            "ambiguous_exact_clock_pairs": int(ambiguous.sum()),
            "native_finite_only": int((unique_clock & raw_finite & ~stored_finite).sum()),
            "parquet_finite_only": int((unique_clock & ~raw_finite & stored_finite).sum()),
            "both_invalid": int((unique_clock & ~raw_finite & ~stored_finite).sum()),
            "exact_clock_finite_pairs": checked,
            "value_matches": int(
                np.sum(np.isclose(pv[exact], v[indices[exact]], rtol=5e-4, atol=1e-4))
            ),
            "max_abs_difference": float(diff.max()) if checked else None,
        }
    return comparisons


def _decode(
    path: Path, session: dict | None, dataset: Path, overrides: dict, compare: bool
) -> dict:
    try:
        log, layout = load_and_correct_session(path)
        # Profile is resolved from the recording's vehicle and logger together.
        profile = profiles.get_profile_for_log(log)
        candidate = apply_override(parse_filename(path), overrides)
        override = override_for(overrides, path)
        if override:
            profile = profiles.get_profile_for_logger(
                profiles.get_logger_id(log) or "", override.car
            )
        names = dict(profiles.DEFAULT_CHANNEL_NAMES)
        if profile:
            names.update(profile.channel_names)
        canonical = defaultdict(list)
        for key, name in names.items():
            if name:
                canonical[name].append(key)
        extraction = _wanted_channels(names)
        stats, mapped, recorded = {}, {}, {}
        decoded = hashlib.sha256()
        for name, table in sorted(log.channels.items()):
            if not len(table) or name not in table.column_names:
                continue
            t = table["timecodes"].to_numpy().astype("<i8")
            v = table[name].to_numpy(zero_copy_only=False).astype("<f8")
            if t.shape != v.shape:
                continue
            field = table.schema.field(name)
            decoded.update(canonical_json([name, _metadata(field, "units"), len(t)]))
            decoded.update(t.tobytes())
            decoded.update(v.tobytes())
            channel = signal_stats(t, v, field)
            channel["canonical_keys"] = canonical[name]
            output_name = extraction.get(name, (None, None))[1]
            channel["extracted_column"] = output_name
            channel["status"] = (
                "unusable" if not channel["varying"] else ("raw" if output_name else "omitted")
            )
            stats[name] = channel
            for key in canonical[name]:
                mapped[key] = (t, v)
            if output_name:
                recorded[output_name] = (
                    t,
                    _pressure_to_bar(v) if output_name.startswith("tpms_press_") else v,
                )
        start = _try_parse_log_start_utc(log, layout.track_canonical)
        offset = 0
        if start is not None and session and session.get("session_start_utc"):
            offset = round((start - session["session_start_utc"]).total_seconds() * 1000)
        comparison = {}
        comparison_status = "not_applicable"
        if session and compare:
            series = timeseries_path(dataset, session["session_id"])
            comparison_status = "missing_series" if series is None else "ok"
            if series is not None:
                try:
                    comparison = _compare_parquet(series, recorded, offset)
                except Exception as exc:
                    comparison_status = f"error:{type(exc).__name__}"
        return {
            "decode_status": "ok",
            "decoded_digest": decoded.hexdigest(),
            "date": candidate.date.isoformat(),
            "car": (
                session["car"]
                if session
                else (override.car if override else profiles.get_vehicle_name(log) or candidate.car)
            ),
            "layout_id": layout.layout_id,
            "declared_layout_id": layout.declared_layout_id,
            "track_resolution": layout.track_resolution,
            "profile_name": profile.name if profile else None,
            "installation": stable_key(
                "install",
                profiles.get_logger_id(log),
                profile.name if profile else None,
                session["car"] if session else candidate.car,
            ),
            "logger_id": profiles.get_logger_id(log),
            "start_utc": start.isoformat() if start else None,
            "duration_ms": _log_end_ms(log),
            "offset_ms": offset if session else None,
            "channels": stats,
            "shock": _common_movement(mapped, SHOCK_KEYS),
            "paired_brake": _common_movement(mapped, BRAKE_KEYS),
            "parquet_comparison": comparison,
            "comparison_status": comparison_status,
        }
    except Exception as exc:
        return {"decode_status": "error", "decode_error": type(exc).__name__}


def _read_csv_metadata(path: Path) -> dict:
    try:
        with path.open(encoding="utf-8-sig", errors="replace", newline="") as stream:
            rows = csv.reader(stream)
            metadata = {}
            for _ in range(25):
                row = next(rows, [])
                if not row:
                    continue
                if (row[0] == "Time" and len(row) > 2) or len(row) > 6:
                    break
                if len(row) > 1 and row[0] in {
                    "Format",
                    "Date",
                    "Time",
                    "Vehicle",
                    "Sample Rate",
                    "Duration",
                }:
                    metadata[row[0]] = row[1]
            return metadata
    except OSError:
        return {}


def _source_record(
    root: Path,
    relative: str,
    state: tuple[int, int, int],
    manifest: dict,
    sessions: dict,
    dataset: Path,
    overrides: dict,
    skip_media_digest: bool,
) -> dict:
    path = root / relative
    suffix = path.suffix.lower()
    entry = manifest.get(_portable_path(relative))
    role = (
        "native"
        if suffix in NATIVE_EXTENSIONS
        else ("csv" if suffix == ".csv" else ("media" if suffix in MEDIA_EXTENSIONS else "other"))
    )
    digest = None if role == "media" and skip_media_digest else file_digest(path)
    result = {
        "path": relative,
        "role": role,
        "size": state[0],
        "mtime_ns": state[1],
        "digest": digest,
        "source_id": stable_key("source", digest or (relative, *state[:2])),
        "session_id": entry["session_id"] if entry else None,
        "status": "unmatched",
        "reason": "no_manifest_record",
        "extension": suffix,
        "included_input": role == "native" and entry is not None,
        "digest_policy": "excluded_media_version_only" if digest is None else "sha256",
    }
    if entry:
        result.update(
            manifest_path=entry["xrk_path"],
            extraction_revision={k: v for k, v in entry.items() if k != "xrk_path"},
            manifest_version_match={
                "size_equal": state[0] == entry.get("file_size"),
                "mtime_equal": state[1] == entry.get("xrk_mtime_ns"),
                "original_content_digest_available": bool(entry.get("digest")),
            },
            extraction_status=entry["status"],
            extractor_version=entry["extractor_version"],
            status="matched" if state[0] == entry["file_size"] else "changed",
            reason=(
                "path_and_size_match" if state[0] == entry["file_size"] else "manifest_size_differs"
            ),
        )
    if role == "native":
        result.update(
            _decode(path, sessions.get(result["session_id"]), dataset, overrides, bool(entry))
        )
        if result["decode_status"] != "ok":
            result.update(status="failed", reason="decode_failed")
        elif entry and result.get("extraction_status") == "error":
            result.update(status="failed_extraction", reason="dataset_extraction_error")
    elif role == "csv":
        result["export_metadata"] = _read_csv_metadata(path)
    if state != _file_state(path):
        raise RuntimeError("Mirror file changed during read; discard this scan")
    return result


def _reconcile(files: list[dict], raw_sessions: dict[str, dict]) -> list[dict]:
    by_stem = defaultdict(list)
    by_digest = defaultdict(list)
    for row in files:
        p = Path(row["path"])
        by_stem[(p.parent.as_posix().casefold(), p.stem.casefold())].append(row)
        if row.get("decoded_digest"):
            by_digest[row["decoded_digest"]].append(row)
    # Case aliases are separate file occurrences, but cannot count as additional manifest entries.
    manifest_matches = defaultdict(list)
    for row in files:
        if row.get("manifest_path"):
            manifest_matches[row["manifest_path"]].append(row)
    for group in manifest_matches.values():
        if len(group) > 1:
            for row in group:
                row.update(
                    status="ambiguous",
                    reason="case_variant_manifest_collision",
                    included_input=False,
                )
    for group in by_digest.values():
        matched = {r["session_id"] for r in group if r["session_id"]}
        for row in group:
            row["duplicate_group"] = stable_key("recording", row["decoded_digest"])
            if not row["session_id"] and len(matched) == 1:
                row.update(
                    session_id=next(iter(matched)),
                    status="alternate",
                    reason="identical_decoded_samples",
                )
            elif len(matched) > 1:
                row.update(status="ambiguous", reason="identical_samples_across_session_ids")
    for group in by_stem.values():
        native = [r for r in group if r["role"] == "native"]
        sessions = {r["session_id"] for r in native if r["session_id"]}
        for row in group:
            if row["session_id"]:
                continue
            if len(sessions) == 1:
                if row["role"] == "native":
                    row.update(
                        status="ambiguous",
                        reason="same_stem_without_decoded_match",
                        candidate_session_ids=sorted(sessions),
                    )
                else:
                    row.update(
                        session_id=next(iter(sessions)),
                        status="companion_candidate",
                        reason="common_recording_stem",
                    )
            elif len(sessions) > 1:
                row.update(
                    status="ambiguous",
                    reason="multiple_session_candidates",
                    candidate_session_ids=sorted(sessions),
                )
    by_session = defaultdict(list)
    for row in files:
        if row["session_id"]:
            by_session[row["session_id"]].append(row)
    output = []
    for sid, session in sorted(raw_sessions.items()):
        rows = by_session[sid]
        natives = [r for r in rows if r["role"] == "native"]
        source_ids = sorted({r["source_id"] for r in natives})
        decoded_groups = sorted({r["duplicate_group"] for r in natives if r.get("duplicate_group")})
        # Legacy ID is deliberately not used for fold grouping if identical decoded sources span sessions.
        output.append(
            {
                "session_id": sid,
                "session_key": stable_key("session", sid),
                "source_ids": source_ids,
                "duplicate_groups": decoded_groups,
                "date": str(session["date"]),
                "car": session["car"],
                "layout_id": session["layout_id"],
                "track_canonical": session["track_canonical"],
                "status": session["status"],
                "has_tpms": session["has_tpms"],
                "n_laps": session["n_laps"],
                "gyro_source": session["gyro_source"],
                "accel_source": session["accel_source"],
                "recorded_path_count": len(session["xrk_paths"] or []),
                "manifest_path_count": len(
                    {r["manifest_path"] for r in natives if r.get("manifest_path")}
                ),
                "shock_candidate": any(r.get("shock", {}).get("candidate") for r in natives),
                "paired_brake_candidate": any(
                    r.get("paired_brake", {}).get("candidate") for r in natives
                ),
                "shock_moving_s": sum(
                    r.get("shock", {}).get("overlap_moving_s", 0)
                    for r in natives
                    if r.get("extraction_status")
                ),
                "brake_decelerating_s": sum(
                    r.get("paired_brake", {}).get("overlap_decelerating_s", 0)
                    for r in natives
                    if r.get("extraction_status")
                ),
                "installations": sorted(
                    {r["installation"] for r in natives if r.get("installation")}
                ),
            }
        )
    return output


def _camera_layout(path: Path) -> dict:
    """Check GPS route in a resampled export without treating it as a native source."""
    with path.open(encoding="utf-8-sig", errors="replace", newline="") as stream:
        rows = csv.reader(stream)
        header = next((row for row in rows if row and row[0] == "Time" and len(row) > 2), [])
        names = ["GPS Latitude", "GPS Longitude"]
        if not all(n in header for n in names):
            return {"layout_id": None, "candidate_intervals": 0, "reason": "no_gps_columns"}
        next(rows, None)  # units
        indices = [header.index(n) for n in names]
        times, lat, lon = [], [], []
        for row in rows:
            try:
                t, a, b = float(row[0]), float(row[indices[0]]), float(row[indices[1]])
            except (IndexError, ValueError):
                continue
            if np.isfinite(t):
                times.append(round(t * 1000))
                lat.append(a)
                lon.append(b)
    channels = {
        name: pa.table({"timecodes": times, name: values})
        for name, values in zip(names, (lat, lon))
    }
    if not times:
        return {"layout_id": None, "candidate_intervals": 0, "reason": "no_gps_samples"}
    log = SimpleNamespace(channels=channels, laps=pa.table({"num": pa.array([], type=pa.int64())}))
    detected = detect_layout(log, declared_track_raw=None)
    laps = detected.resplit_laps
    return {
        "layout_id": detected.layout_id,
        "candidate_intervals": (
            sum(t == "full" for t in laps["lap_type"].to_pylist()) if laps is not None else 0
        ),
        "reason": "unverified_resampled_gps_route",
        "sample_policy": "resampled",
    }


def _video_metadata(path: Path) -> dict:
    """Read QuickTime movie creation clock and duration from the movie header."""
    with path.open("rb") as stream:

        def atoms(begin, end):
            pos = begin
            while pos + 8 <= end:
                stream.seek(pos)
                header = stream.read(8)
                if len(header) != 8:
                    break
                size, kind = struct.unpack(">I4s", header)
                offset = 8
                if size == 1:
                    data = stream.read(8)
                    if len(data) < 8:
                        break
                    size, offset = struct.unpack(">Q", data)[0], 16
                if size == 0:
                    size = end - pos
                if size < offset or pos + size > end:
                    break
                yield kind, pos + offset, pos + size
                pos += size

        for kind, begin, end in atoms(0, path.stat().st_size):
            if kind != b"moov":
                continue
            for child, offset, finish in atoms(begin, end):
                if child != b"mvhd":
                    continue
                stream.seek(offset)
                data = stream.read(min(32, finish - offset))
                if len(data) < 20:
                    return {}
                if data[0] == 0:
                    created, _, scale, duration = struct.unpack_from(">IIII", data, 4)
                elif data[0] == 1 and len(data) >= 32:
                    created, _, scale, duration = struct.unpack_from(">QQIQ", data, 4)
                else:
                    return {}
                try:
                    stamp = datetime(1904, 1, 1, tzinfo=timezone.utc) + timedelta(seconds=created)
                except OverflowError:
                    return {}
                return {
                    "movie_creation_utc": stamp.isoformat() if created else None,
                    "duration_s": duration / scale if scale else None,
                }
    return {}


def _archive_relationships(aim_root: Path, dataset_root: Path, files: list[dict]) -> dict:
    """Cross-check filename grouping, wall-clock splits and unverified companion metadata."""
    by_path = {r["path"]: r for r in files}
    overrides = load_overrides(dataset_root)
    candidates = scan_aim_tree(aim_root, overrides=overrides)
    picked_stems = {stem_key(c.path) for c in candidates}
    # The legacy walk is case-sensitive; include a sole upper-case recording
    # without treating case variants or compressed twins as additional runs.
    for row in sorted(files, key=lambda r: (r["extension"] != ".xrk", r["path"])):
        path = aim_root / row["path"]
        if row["role"] != "native" or stem_key(path) in picked_stems:
            continue
        candidate = parse_filename(path.with_suffix(path.suffix.lower()))
        candidates.append(apply_override(replace(candidate, path=path), overrides))
        picked_stems.add(stem_key(path))
    groups = []
    for group in group_split_sessions(candidates):
        rows = [by_path[c.path.relative_to(aim_root).as_posix()] for c in group]
        parts: list[list[dict]] = []
        for row in rows:
            current = row.get("start_utc")
            previous = parts[-1][-1] if parts else None
            if previous is not None and current and previous.get("start_utc"):
                gap = (
                    datetime.fromisoformat(current) - datetime.fromisoformat(previous["start_utc"])
                ).total_seconds() - previous.get("duration_ms", 0) / 1000
                row["wallclock_gap_s"] = gap
                row["recording_overlap_s"] = max(0.0, -gap)
                row["clock_relationship"] = (
                    "overlap_or_restart"
                    if gap < 0
                    else "adjacent" if gap <= MERGE_MAX_GAP_S else "separate"
                )
            else:
                gap = 0
            if (
                previous is None
                or gap > MERGE_MAX_GAP_S
                or previous.get("layout_id") != row.get("layout_id")
                or previous.get("decode_status") != "ok"
                or row.get("decode_status") != "ok"
            ):
                parts.append([row])
            else:
                parts[-1].append(row)
        for part in parts:
            group_key = stable_key(
                "archive-group", sorted({r.get("duplicate_group", r["source_id"]) for r in part})
            )
            matches = sorted({r["session_id"] for r in part if r.get("session_id")})
            groups.append(
                {
                    "group_key": group_key,
                    "source_ids": [r["source_id"] for r in part],
                    "manifest_session_ids": matches,
                }
            )
            for row in part:
                row["archive_group_key"] = group_key
    native = [
        r
        for r in files
        if r["role"] == "native"
        and r.get("start_utc")
        and r.get("session_id")
        and r.get("extraction_status")
    ]
    native_dates = {r["date"] for r in native}
    known_vehicles = {str(r.get("car", "")).casefold() for r in native}
    csv_by_stem = {}
    for row in files:
        if row["role"] != "csv":
            continue
        path = Path(row["path"])
        csv_by_stem[path.with_suffix("").as_posix().casefold()] = row
        meta = row.get("export_metadata", {})
        if row.get("session_id"):
            continue
        date, time = meta.get("Date", ""), meta.get("Time", "")
        try:
            stamp = datetime.strptime(f"{date} {time}", "%A, %B %d, %Y %I:%M %p").replace(
                tzinfo=ZoneInfo("Asia/Tokyo")
            )
        except ValueError:
            stamp = None
        possible = set()
        if stamp:
            row["export_start_utc"] = stamp.astimezone(timezone.utc).isoformat()
            for recording in native:
                vehicle = meta.get("Vehicle", "").strip().casefold()
                if (
                    vehicle in known_vehicles
                    and vehicle != str(recording.get("car", "")).casefold()
                ):
                    continue
                native_start = datetime.fromisoformat(recording["start_utc"])
                native_end = native_start + timedelta(milliseconds=recording["duration_ms"])
                # Time-only evidence has minute precision and camera capture may begin mid-stint.
                if (
                    native_start - timedelta(seconds=60)
                    <= stamp
                    <= native_end + timedelta(seconds=60)
                ):
                    possible.add(recording["session_id"])
        if len(possible) == 1:
            row.update(
                session_id=next(iter(possible)),
                status="companion_candidate",
                reason="minute_clock_overlap_unverified",
            )
        elif len(possible) > 1:
            row.update(
                status="ambiguous",
                reason="camera_clock_matches_multiple_sessions",
                candidate_session_ids=sorted(possible),
            )
        if path.parent.name not in native_dates:
            row["camera_route"] = _camera_layout(aim_root / path)
            row["reason"] = "camera_only_date_unverified"
    for row in files:
        if row["role"] != "media":
            continue
        row["movie_metadata"] = _video_metadata(aim_root / row["path"])
        key = Path(row["path"]).with_suffix("").as_posix().casefold()
        csv_row = csv_by_stem.get(key)
        if csv_row is not None:
            row["companion_csv_source_id"] = csv_row["source_id"]
            movie_start = row["movie_metadata"].get("movie_creation_utc")
            export_start = csv_row.get("export_start_utc")
            if movie_start and export_start:
                delta = (
                    datetime.fromisoformat(movie_start) - datetime.fromisoformat(export_start)
                ).total_seconds()
                row["movie_csv_clock_delta_s"] = delta
                row["movie_csv_local_clock_delta_s"] = delta - 9 * 3600
            if csv_row.get("session_id"):
                row.update(
                    session_id=csv_row["session_id"],
                    status="companion_candidate",
                    reason="camera_export_stem_and_clock",
                )
    return {"selected_source_count": len(candidates), "groups": groups}


def reconciliation_pin(dataset_root: Path) -> dict[str, str]:
    paths = [
        dataset_root / "MANIFEST.jsonl",
        dataset_root / "schema_version.txt",
        dataset_root / "session_overrides.yaml",
    ]
    for partition in ("sessions", "laps", "timeseries"):
        paths.extend(sorted((dataset_root / partition).rglob("*.parquet")))
    return {p.relative_to(dataset_root).as_posix(): file_digest(p) for p in paths if p.is_file()}


def _profile_inputs() -> dict[str, str | None]:
    builtin = next((p for p in profiles._builtin_profiles_candidates() if p.is_file()), None)
    user = profiles._get_user_profiles_path()
    return {
        "builtin": file_digest(builtin) if builtin is not None else None,
        "user": file_digest(user) if user.is_file() else None,
    }


def scan_archive(
    aim_root: Path, dataset_root: Path, *, workers: int = 4, skip_media_digest: bool = False
) -> dict:
    marker, initial = _mirror_state(aim_root)
    entries = load_manifest(dataset_root)
    manifest = {_portable_path(k): v for k, v in entries.items()}
    if len(manifest) != len(entries):
        raise RuntimeError(
            "Manifest has nonunique portable recording paths; reconcile before scanning"
        )
    dataset_pin = reconciliation_pin(dataset_root)
    profile_inputs = _profile_inputs()
    raw_sessions = {
        r["session_id"]: r for r in pq.read_table(dataset_root / "sessions").to_pylist()
    }
    overrides = load_overrides(dataset_root)
    with ThreadPoolExecutor(max_workers=workers) as pool:

        def read(item):
            relative, state = item
            return _source_record(
                aim_root,
                relative,
                state,
                manifest,
                raw_sessions,
                dataset_root,
                overrides,
                skip_media_digest,
            )

        files = list(pool.map(read, sorted(initial.items())))
    if (marker, initial) != _mirror_state(aim_root):
        raise RuntimeError("Mirror changed during scan; discard this inventory")
    sessions = _reconcile(files, raw_sessions)
    relationships = _archive_relationships(aim_root, dataset_root, files)
    if (marker, initial) != _mirror_state(aim_root):
        raise RuntimeError(
            "Mirror changed during relationship reconciliation; discard this inventory"
        )
    seen = {_portable_path(r["path"]) for r in files}
    missing = [
        dict(path=v["xrk_path"], session_id=v["session_id"], reason="missing_input")
        for k, v in sorted(manifest.items())
        if k not in seen
    ]
    if reconciliation_pin(dataset_root) != dataset_pin or _profile_inputs() != profile_inputs:
        raise RuntimeError("Dataset or profile inputs changed during reconciliation; rescan")
    snapshot = {
        "inventory_version": INVENTORY_VERSION,
        "backup_marker": marker,
        "decoder": {"libxrk": version("libxrk")},
        "files": files,
        "sessions": sessions,
        "missing_manifest_records": missing,
        "media_full_digests": not skip_media_digest,
        "dataset_reconciliation_pin": dataset_pin,
        "archive_relationships": relationships,
        "profile_inputs": profile_inputs,
    }
    snapshot["snapshot_id"] = stable_key("snapshot", snapshot)
    return snapshot


def _upgrade_comparison(path: Path, row: dict, dataset: Path, overlapping: bool) -> dict:
    comparison = row.get("parquet_comparison", {})
    if not comparison or all("ambiguous_exact_clock_pairs" in v for v in comparison.values()):
        return row
    affected = {
        stats["extracted_column"]
        for stats in row["channels"].values()
        if stats.get("extracted_column") in comparison
        and (overlapping or stats["nonincreasing_clock_samples"])
    }
    if affected:
        log, _ = load_and_correct_session(path)
        channels = {}
        for name, stats in row["channels"].items():
            column = stats.get("extracted_column")
            if column in affected:
                table = log.channels[name]
                t = table["timecodes"].to_numpy().astype("<i8")
                v = table[name].to_numpy(zero_copy_only=False).astype("<f8")
                channels[column] = (
                    t,
                    _pressure_to_bar(v) if column.startswith("tpms_press_") else v,
                )
        revised = _compare_parquet(
            timeseries_path(dataset, row["session_id"]), channels, row["offset_ms"]
        )
    else:
        revised = {}
    return {
        **row,
        "parquet_comparison": {
            k: revised.get(k, {**v, "ambiguous_exact_clock_pairs": 0})
            for k, v in comparison.items()
        },
    }


def complete_media_digests(
    aim_root: Path, previous: dict, *, workers: int = 4, dataset_root: Path | None = None
) -> dict:
    """Finish a staged inventory from the same immutable mirror."""
    if (
        stable_key("snapshot", {k: v for k, v in previous.items() if k != "snapshot_id"})
        != previous["snapshot_id"]
    ):
        raise RuntimeError("Staged inventory content mismatch")
    marker, initial = _mirror_state(aim_root)
    before = {r["path"]: (r["size"], r["mtime_ns"]) for r in previous["files"]}
    if marker != previous["backup_marker"] or before != {p: s[:2] for p, s in initial.items()}:
        raise RuntimeError("Staged inventory belongs to a different mirror version; rescan")

    if dataset_root is not None:
        current_pin = reconciliation_pin(dataset_root)
        if any(
            current_pin.get(path) != digest
            for path, digest in previous["dataset_reconciliation_pin"].items()
        ):
            raise RuntimeError("Dataset changed since staged reconciliation; rescan")
    else:
        current_pin = previous["dataset_reconciliation_pin"]
    profile_inputs = _profile_inputs()
    if previous.get("profile_inputs", profile_inputs) != profile_inputs or (
        "profile_digest" in previous and previous["profile_digest"] != profile_inputs["user"]
    ):
        raise RuntimeError("Profiles changed since staged reconciliation; rescan")
    representative: dict[tuple[str | None, str | None], str] = {}
    for row in previous["files"]:
        if row.get("decoded_digest"):
            key = (row["decoded_digest"], row.get("installation"))
            representative.setdefault(key, row["path"])

    by_session = defaultdict(list)
    for row in previous["files"]:
        if row.get("manifest_path") and row.get("offset_ms") is not None:
            by_session[row["session_id"]].append(row)
    overlapping_paths: set[str] = set()
    for rows in by_session.values():
        for i, left in enumerate(rows):
            for right in rows[i + 1 :]:
                if max(left["offset_ms"], right["offset_ms"]) <= min(
                    left["offset_ms"] + left["duration_ms"],
                    right["offset_ms"] + right["duration_ms"],
                ):
                    overlapping_paths.update((left["path"], right["path"]))

    def complete(row):
        if row.get("digest"):
            if dataset_root is not None:
                row = _upgrade_comparison(
                    aim_root / row["path"], row, dataset_root, row["path"] in overlapping_paths
                )
            key = (row.get("decoded_digest"), row.get("installation"))
            if key in representative and representative[key] != row["path"]:
                return row
            return _complete_recoverable_windows(aim_root / row["path"], row)
        if row["role"] != "media":
            raise RuntimeError("Missing native digest; rescan")
        digest = file_digest(aim_root / row["path"])
        return {
            **row,
            "digest": digest,
            "source_id": stable_key("source", digest),
            "digest_policy": "sha256",
        }

    with ThreadPoolExecutor(max_workers=workers) as pool:
        files = []
        done_bytes = 0
        last_report = 0
        for prior, finished in zip(previous["files"], pool.map(complete, previous["files"])):
            files.append(finished)
            if not prior.get("digest"):
                done_bytes += prior["size"]
                if done_bytes - last_report >= 10_000_000_000:
                    print(
                        f"Video content digests completed: {done_bytes/1e9:.1f} GB",
                        file=sys.stderr,
                        flush=True,
                    )
                    last_report = done_bytes
    by_path = {r["path"]: r for r in files}
    for row in files:
        key = (row.get("decoded_digest"), row.get("installation"))
        if key in representative and representative[key] != row["path"]:
            source = by_path[representative[key]]
            for channel in ("shock", "paired_brake"):
                row[channel] = source[channel]
    if (marker, initial) != _mirror_state(aim_root):
        raise RuntimeError("Mirror changed while completing media digests; rescan")
    snapshot = {
        **previous,
        "files": files,
        "media_full_digests": True,
        "dataset_reconciliation_pin": current_pin,
        "profile_inputs": profile_inputs,
    }
    snapshot.pop("profile_digest", None)
    if dataset_root is not None:
        entries = load_manifest(dataset_root)
        for row in files:
            if row.get("manifest_path") in entries:
                entry = entries[row["manifest_path"]]
                row["extraction_revision"] = {k: v for k, v in entry.items() if k != "xrk_path"}
                row["manifest_version_match"] = {
                    "size_equal": row["size"] == entry.get("file_size"),
                    "mtime_equal": row["mtime_ns"] == entry.get("xrk_mtime_ns"),
                    "original_content_digest_available": bool(entry.get("digest")),
                }
        raw_sessions = {
            r["session_id"]: r for r in pq.read_table(dataset_root / "sessions").to_pylist()
        }
        snapshot["sessions"] = _reconcile(files, raw_sessions)
        if "archive_relationships" not in snapshot:
            snapshot["archive_relationships"] = _archive_relationships(
                aim_root, dataset_root, files
            )
    if (marker, initial) != _mirror_state(aim_root):
        raise RuntimeError(
            "Mirror changed during relationship reconciliation; discard this inventory"
        )
    if (
        dataset_root is not None and reconciliation_pin(dataset_root) != current_pin
    ) or _profile_inputs() != profile_inputs:
        raise RuntimeError("Dataset or profiles changed while completing staged inventory; rescan")
    del snapshot["snapshot_id"]
    snapshot["snapshot_id"] = stable_key("snapshot", snapshot)
    return snapshot


def compare_snapshots(old: dict, new: dict) -> dict:
    previous, current = ({row["path"]: row for row in snap["files"]} for snap in (old, new))
    removed = set(previous) - set(current)
    added = set(current) - set(previous)
    moved, ambiguous = [], []
    for name in sorted(removed):
        before = previous[name]
        digest = before.get("digest")
        if not digest:
            continue
        matches = sorted(p for p in added if current[p].get("digest") == digest)
        origins = [p for p in previous if previous[p].get("digest") == digest]
        destinations = [p for p in current if current[p].get("digest") == digest]
        if len(matches) == len(origins) == len(destinations) == 1:
            moved.append({"from": name, "to": matches[0], "source_id": before["source_id"]})
        elif matches:
            ambiguous.append({"from": name, "candidates": matches, "reason": "nonunique_digest"})
    moved_before = {r["from"] for r in moved}
    moved_after = {r["to"] for r in moved}
    changed = sorted(
        p
        for p in set(previous) & set(current)
        if previous[p].get("digest") != current[p].get("digest")
        or (
            not current[p].get("digest")
            and previous[p].get("mtime_ns") != current[p].get("mtime_ns")
        )
    )
    removed = removed - moved_before
    added = added - moved_after
    affected_rows = [previous[p] for p in sorted(removed | set(changed))] + [
        current[p] for p in sorted(added | set(changed))
    ]
    for move in moved:
        before, after = previous[move["from"]], current[move["to"]]
        if before.get("session_id") != after.get("session_id"):
            affected_rows.extend([before, after])
    return {
        "added": sorted(added),
        "replacements": [
            {
                "path": p,
                "prior_source_id": previous[p]["source_id"],
                "new_source_id": current[p]["source_id"],
            }
            for p in changed
        ],
        "changed": changed,
        "missing": sorted(removed),
        "moved": moved,
        "ambiguous": ambiguous,
        "affected_sessions": sorted(
            {r["session_id"] for r in affected_rows if r.get("session_id")}
        ),
        "affected_channels": sorted({key for r in affected_rows for key in r.get("channels", {})}),
    }


def channel_matrix(snapshot: dict) -> list[dict]:
    """Private per-recording channel evidence, keyed for rollup by installation/day."""
    matrix = []
    for row in snapshot["files"]:
        if not row.get("included_input") or row.get("decode_status") != "ok":
            continue
        for name, stats in row["channels"].items():
            canonical = stats.get("canonical_keys", [])
            if not canonical:
                continue
            availability = stats["status"]
            if availability == "raw" and any(
                key in {"gps_lateral_g", "gps_inline_g", "gps_yaw_rate"} for key in canonical
            ):
                availability = "derived"
            matrix.append(
                {
                    "session_id": row["session_id"],
                    "source_id": row["source_id"],
                    "date": row["date"],
                    "layout_id": row["layout_id"],
                    "car": row["car"],
                    "installation": row["installation"],
                    "native_name": name,
                    "availability": availability,
                    **stats,
                    "parquet_comparison": row.get("parquet_comparison", {}).get(
                        stats.get("extracted_column")
                    ),
                }
            )
    return matrix


def aggregate_report(snapshot: dict) -> dict:
    files, sessions = snapshot["files"], snapshot["sessions"]
    layouts = {}
    for layout in sorted({r["layout_id"] for r in sessions}, key=str):
        rows = [r for r in sessions if r["layout_id"] == layout]
        layouts[str(layout)] = {
            "sessions": len(rows),
            "source_records": sum(r["manifest_path_count"] for r in rows),
            "session_row_paths": sum(r["recorded_path_count"] for r in rows),
            "no_tpms": sum(not r["has_tpms"] for r in rows),
            "partial": sum(r["status"] == "partial" for r in rows),
            "errors": sum(r["status"] == "error" for r in rows),
            "shock_candidates": sum(r["shock_candidate"] for r in rows),
            "paired_brake_candidates": sum(r["paired_brake_candidate"] for r in rows),
            "shock_moving_s": round(sum(r["shock_moving_s"] for r in rows)),
            "brake_decelerating_s": round(sum(r["brake_decelerating_s"] for r in rows)),
            "by_car": dict(Counter(r["car"] for r in rows)),
        }
    matrix = channel_matrix(snapshot)
    camera_routes: Counter[str] = Counter()
    for row in files:
        route = row.get("camera_route", {})
        if route.get("candidate_intervals"):
            camera_routes[route["layout_id"]] += route["candidate_intervals"]
    return {
        "snapshot_id": snapshot["snapshot_id"],
        "comparison_statuses": dict(
            Counter(r.get("comparison_status") for r in files if r.get("included_input"))
        ),
        "channel_availability": dict(Counter(r["availability"] for r in matrix)),
        "camera_candidate_intervals": dict(camera_routes),
        "archive_group_count": len(snapshot.get("archive_relationships", {}).get("groups", [])),
        "backup_marker": snapshot["backup_marker"],
        "extensions": dict(Counter(r["extension"] for r in files)),
        "statuses": dict(Counter(r["status"] for r in files)),
        "native_decode_status": dict(
            Counter(r.get("decode_status") for r in files if r["role"] == "native")
        ),
        "missing_manifest_records": len(snapshot["missing_manifest_records"]),
        "layouts": layouts,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("aim_root", type=Path)
    parser.add_argument("dataset_root", type=Path)
    parser.add_argument("snapshot", type=Path)
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument(
        "--complete-media-from",
        type=Path,
        help="Finish video content digests from a staged inventory on the same mirror",
    )
    parser.add_argument(
        "--skip-media-digest",
        action="store_true",
        help="Exclude video payloads from input pin; retain companion file versions",
    )
    args = parser.parse_args()
    logging.disable(logging.CRITICAL)  # decoder and layout diagnostics may mention private paths
    if args.complete_media_from:
        snapshot = complete_media_digests(
            args.aim_root,
            json.loads(args.complete_media_from.read_text()),
            workers=args.workers,
            dataset_root=args.dataset_root,
        )
    else:
        snapshot = scan_archive(
            args.aim_root,
            args.dataset_root,
            workers=args.workers,
            skip_media_digest=args.skip_media_digest,
        )
    args.snapshot.parent.mkdir(parents=True, exist_ok=True)
    with os.fdopen(
        os.open(args.snapshot, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb"
    ) as out:
        out.write(canonical_json(snapshot))
    print(json.dumps(aggregate_report(snapshot), indent=2, sort_keys=True))


if __name__ == "__main__":
    main()
