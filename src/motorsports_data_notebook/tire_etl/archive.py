"""Build telemetry's session indexes and the samples omitted by the lap extractor."""

from __future__ import annotations

import hashlib
import json
from collections import defaultdict
from concurrent.futures import ProcessPoolExecutor
from dataclasses import replace
from pathlib import Path
from typing import TYPE_CHECKING, Any

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq
import yaml

from .._util import MergedLogFile
from .dataset import (
    _atomic_write_parquet,
    build_timeseries_table,
    load_manifest,
    narrowest_float,
    timeseries_metadata,
    timeseries_path,
    timeseries_summary,
    write_timeseries,
)
from .extract import (
    FLOAT64_CHANNELS,
    _log_parts,
    _pressure_to_bar,
    _raw_timebases,
    _timebase_names,
    _wanted_channels,
    load_and_correct_session,
    session_channel_names,
    split_group_by_wallclock,
)
from .kinematics import IMU_SOURCES, KinematicsVerdict, score_windows
from .paths import default_dataset_root, timeseries_dir

if TYPE_CHECKING:
    from .extract import ExtractResult

TABLE_SCHEMAS = {
    "recordings": pa.schema(
        [(k, pa.string()) for k in ("recording_id", "session_id")]
        + [("offset_ms", pa.int64())]
        + [(k, pa.string()) for k in ("car", "vehicle", "layout_id")]
        + [("date", pa.date32())]
    ),
    "laps": pa.schema(
        [
            ("session_id", pa.string()),
            ("lap_num", pa.int16()),
            ("stint_id", pa.int16()),
            ("lap_type", pa.string()),
            ("start_ms", pa.int64()),
            ("end_ms", pa.int64()),
        ]
    ),
    "verdicts": pa.schema(
        [(k, pa.string()) for k in ("session_id", "partition", "verdict", "outside_windows")]
    ),
    "catalog": pa.schema(
        [(k, pa.string()) for k in ("recording_id", "session_id", "channel", "key", "units")]
        + [
            ("hz", pa.float64()),
            ("n", pa.int64()),
            ("min", pa.float64()),
            ("max", pa.float64()),
            ("interpolate", pa.bool_()),
        ]
    ),
}


class SampleMismatchError(ValueError):
    """The decoded sample values or timestamps disagree with the stored samples."""


def telemetry_root(dataset_root: Path) -> Path:
    return (
        dataset_root.parent / "telemetry"
        if dataset_root.name == "tire_dataset"
        else dataset_root / "telemetry"
    )


def load_registry(root: Path) -> dict[str, dict]:
    path = root / "channels.yaml"
    if not path.exists():
        path = telemetry_root(default_dataset_root()) / "channels.yaml"
    return dict(yaml.safe_load(path.read_text()))


def recording_id(path: Path) -> str:
    identity = f"{path.parent.name}/{path.stem.casefold()}"
    return hashlib.sha256(identity.encode()).hexdigest()[:24]


def log_catalog(
    log: Any, names: dict[str, str], registry: dict[str, dict], rid: str, sid: str
) -> list[dict]:
    """List every logged channel, including channels without a stored column."""
    from libxrk import ChannelMetadata

    wanted = {aim: canonical for aim, (_, canonical) in _wanted_channels(names).items()}
    # Keep the catalog independent of future additions to the registry.
    # Prefer the legacy profile key when several keys name the same signal.
    keys = {aim: key for key, aim in names.items() if aim}
    for aim, canonical in wanted.items():
        keys[aim] = registry[canonical]["key"]
    rows = []
    for aim, table in log.channels.items():
        if aim in ("speed_kmh", "distance_m") or not len(table):
            continue  # derived by load_session
        field = table.schema.field(aim)
        metadata = ChannelMetadata.from_field(field)
        interpolate = metadata.interpolate if b"interpolate" in (field.metadata or {}) else None
        t = table["timecodes"].to_numpy()
        values = np.asarray(table[aim].to_numpy(zero_copy_only=False), dtype=float)
        dt = np.diff(t)
        live = dt[(dt > 0) & (dt < 1000)]
        finite = values[np.isfinite(values)]
        rows.append(
            dict(
                recording_id=rid,
                session_id=sid,
                channel=aim,
                key=keys.get(aim, aim),
                units=metadata.units,
                hz=float(1000 * live.size / live.sum()) if live.size else None,
                n=len(t),
                min=float(finite.min()) if finite.size else None,
                max=float(finite.max()) if finite.size else None,
                interpolate=interpolate,
            )
        )
    return rows


def _sample_mask(t: np.ndarray, base_t: np.ndarray) -> np.ndarray:
    """Match each stored timestamp to one logged timestamp, including repeats."""
    if len(base_t) == 0:
        return np.zeros(len(t), dtype=bool)
    if len(base_t) > len(t):
        raise SampleMismatchError("more stored readings than logged readings")
    # All input clocks are sorted. Include the occurrence index for duplicates.
    idx = np.searchsorted(t, base_t)
    repeated = np.flatnonzero(np.diff(base_t) == 0)
    for i in repeated:
        idx[i + 1] = idx[i] + 1
    if np.any(idx >= len(t)) or not np.array_equal(t[idx], base_t):
        raise SampleMismatchError("stored timestamps disagree with the log")
    mask = np.zeros(len(t), dtype=bool)
    mask[idx] = True
    if mask.sum() != len(base_t):
        raise SampleMismatchError("stored timestamps are ambiguous")
    return mask


def _same_values(channel: str, current: np.ndarray, stored: np.ndarray) -> np.ndarray:
    same = np.isclose(current, stored, rtol=0, atol=0, equal_nan=True)
    # Decoder versions can round GPS differently or return NaN for infinity.
    same |= ~np.isfinite(current) & ~np.isfinite(stored)
    if channel.startswith("gps_") or channel == "speed_ms":
        same |= np.isclose(current, stored, rtol=2e-7, atol=1e-5)
    if channel in ("gps_lat_g", "gps_long_g", "gps_yaw_rate_dps"):
        # libxrk 0.14.1 also decodes a GPS-derived g or yaw negative zero as NaN at an
        # otherwise identical timestamp. Preserve the stored signed zero.
        same |= np.isnan(current) & (stored == 0) & np.signbit(stored)
    return np.asarray(same)


def _supplement(log: Any, names: dict[str, str], sid: str, base: pa.Table) -> pa.Table:
    """Use the existing file's timecodes as ground truth for sample membership."""
    tbs = _raw_timebases(log, _wanted_channels(names))
    parts = []
    stored = set(base.column_names) - {
        "session_id",
        "timebase",
        "family",
        "lap_num",
        "stint_id",
        "sample_idx",
        "t_session_s",
        "t_lap_s",
        "discard",
    }
    stored_cells = sum(len(base) - base[c].null_count for c in stored)
    matched_cells = 0
    for name, tb in zip(_timebase_names(tbs), tbs):
        order = np.argsort(tb.t_ms, kind="stable")
        t = tb.t_ms[order]
        sub = (
            base.filter(pc.equal(base["timebase"], name))
            if "timebase" in base.column_names
            else base
        )
        groups: dict[bytes, tuple[np.ndarray, dict]] = {}
        for channel, v_raw in tb.channels.items():
            v = v_raw[order]
            if channel in sub.column_names:
                # Legacy columns use nulls outside their own timebase and
                # preserve non-finite values on it.
                rows = sub.select(["t_session_s", channel]).filter(pc.is_valid(sub[channel]))
                bt = np.rint(rows["t_session_s"].to_numpy() * 1000).astype(np.int64)
                mask = _sample_mask(t, bt)
                if len(bt):
                    matched_cells += len(bt)
                    bv = np.asarray(rows[channel].to_numpy(), dtype=float)
                    inside = v[mask]
                    if channel.startswith("tpms_press_"):
                        inside = _pressure_to_bar(inside)
                        if not np.array_equal(inside, v[mask], equal_nan=True):
                            v = v / 100
                    expected = inside.astype(sub[channel].type.to_pandas_dtype()).astype(float)
                    same = _same_values(channel, expected, bv)
                    if not same.all():
                        raise SampleMismatchError(
                            f"{sid}: {channel} differs at {int((~same).sum())} stored readings"
                        )
            else:
                mask = np.zeros(len(t), dtype=bool)
            outside = ~mask
            if channel.startswith("tpms_press_") and not mask.any():
                v = _pressure_to_bar(v)
            if outside.any():
                key = outside.tobytes()
                _, cols = groups.setdefault(key, (outside, {}))
                cols[channel] = narrowest_float(v[outside], float64=channel in FLOAT64_CHANNELS)
        for i, (outside, cols) in enumerate(groups.values()):
            cols["t_session_s"] = pa.array(t[outside].astype(float) / 1000)
            parts.append((name if i == 0 else f"{name}:outside{i}", tb.family, pa.table(cols)))
    if matched_cells != stored_cells:
        raise SampleMismatchError(
            f"{sid}: matched {matched_cells} of {stored_cells} stored readings"
        )
    if parts:
        # Different recordings can represent a channel at different widths.
        # Match the widest representation across their row groups.
        widths: dict[str, Any] = {}
        for _, _, table in parts:
            for f in table.schema:
                if f.name not in widths or f.type.bit_width > widths[f.name].bit_width:
                    widths[f.name] = f.type
        parts = [
            (name, family, table.cast(pa.schema([(c, widths[c]) for c in table.column_names])))
            for name, family, table in parts
        ]
        return build_timeseries_table(sid, parts)
    return pa.table(
        {
            "session_id": pa.array([], pa.string()),
            "timebase": pa.array([], pa.string()),
            "family": pa.array([], pa.string()),
            "t_session_s": pa.array([], pa.float64()),
        }
    )


def _verify_supplement(stored: pa.Table, current: pa.Table, sid: str) -> None:
    """Allow decoder rounding differences without rewriting an existing supplement."""
    current = current.sort_by([("timebase", "ascending"), ("t_session_s", "ascending")])
    if stored.num_rows != current.num_rows or set(stored.column_names) != set(current.column_names):
        raise SampleMismatchError(f"{sid}: supplement sample membership changed")
    for name in current.column_names:
        a, b = stored[name], current[name]
        if not pc.is_null(a).equals(pc.is_null(b)):
            raise SampleMismatchError(f"{sid}: supplement sample membership changed for {name}")
        if pa.types.is_floating(a.type):
            same = _same_values(name, b.to_numpy(), a.to_numpy())
            if not same.all():
                raise SampleMismatchError(f"{sid}: supplement values changed for {name}")
        elif not a.equals(b):
            raise SampleMismatchError(f"{sid}: supplement values changed for {name}")


def build_session(
    root: Path,
    paths: list[Path],
    log: Any,
    session: dict,
    laps: pa.Table,
    base: pa.Table,
    verdict: dict,
    *,
    verify_only: bool = False,
) -> dict[str, list[dict]]:
    """Write one supplement and return its index rows."""
    from .added_channels import store_channel

    sid = session["session_id"]
    registry = load_registry(root)
    vehicle = session["car"] if session["car"] != session.get("car_declared") else None
    names, profile, _ = session_channel_names(log, vehicle=vehicle)
    recordings, catalog = [], []
    added = []
    for path, (part, offset) in zip(paths, _log_parts(log), strict=True):
        rid = recording_id(path)
        recordings.append(
            dict(
                recording_id=rid,
                session_id=sid,
                offset_ms=offset,
                car=session["car"],
                vehicle=session["profile_name"] or profile,
                layout_id=session["layout_id"],
                date=session["date"],
            )
        )
        catalog.extend(log_catalog(part, names, registry, rid, sid))
        for name, config in registry.items():
            if not config.get("family"):
                added.append((root, name, config, rid, part, names))
    supplement = _supplement(log, names, sid, base)
    path = root / "supplements" / f"{sid}.parquet"
    has_supplement = path.exists()
    if has_supplement:
        stored_supplement = pq.read_table(path)
        _verify_supplement(stored_supplement, supplement, sid)
        supplement = stored_supplement
    # Check all existing sample files before writing any missing channels.
    pending = [args for args in added if store_channel(*args, verify_only=True)]
    if verify_only and (not has_supplement or pending):
        raise SampleMismatchError(f"{sid}: missing archived readings")
    if not has_supplement:
        write_timeseries(
            supplement, path, summary=timeseries_summary(supplement), compression_level=15
        )
    for args in pending:
        store_channel(*args)
    old_verdict = KinematicsVerdict.from_json(verdict)
    if not len(base) and not verdict:
        from .kinematics import validate_session

        old_verdict = validate_session(supplement, None)
        verdict = old_verdict.to_json()
    first, windows, n = score_windows(
        supplement,
        old_verdict.accel_source if old_verdict.accel_source in IMU_SOURCES else None,
        old_verdict.gps_fallback,
        imu_rot_deg=old_verdict.imu_rot_deg,
    )
    outside = replace(old_verdict, window_first=first, windows=windows, n_mismatch=n)
    rows = []
    by_num = {r["lap_num"]: r for r in laps.to_pylist()} if len(laps) else {}
    for r in log.laps.to_pylist():
        if r["num"] not in by_num:
            continue
        lap = by_num[r["num"]]
        rows.append(
            dict(
                session_id=sid,
                lap_num=r["num"],
                stint_id=lap["stint_id"],
                lap_type=lap["lap_type"],
                start_ms=r["start_time"],
                end_ms=r["end_time"],
            )
        )
    rows.sort(key=lambda r: r["start_ms"])
    # The legacy extractor assigns overlaps to the later-starting lap.
    # Record that effective boundary explicitly, leaving samples alone.
    for a, b in zip(rows, rows[1:]):
        a["end_ms"] = min(a["end_ms"], b["start_ms"])
    return {
        "recordings": recordings,
        "catalog": catalog,
        "laps": rows,
        "verdicts": [
            dict(
                session_id=sid,
                partition=sid[:7] if len(base) else None,
                verdict=json.dumps(verdict),
                outside_windows=json.dumps(outside.to_json()),
            )
        ],
    }


def write_indexes(
    root: Path, sessions: list[dict[str, list[dict]]], *, replace_all: bool = False
) -> None:
    ids = pa.array(
        sorted({r["session_id"] for s in sessions for r in s["recordings"]}), pa.string()
    )
    for name, schema in TABLE_SCHEMAS.items():
        rows = [r for session in sessions for r in session[name]]
        table = pa.Table.from_pylist(rows, schema=schema)
        path = root / f"{name}.parquet"
        if path.exists() and not replace_all:
            old = pq.read_table(path)
            old = old.filter(pc.invert(pc.is_in(old["session_id"], value_set=ids)))
            table = pa.concat_tables([old, table])
        order = ["session_id"] + [
            k for k in ("recording_id", "lap_num", "channel") if k in schema.names
        ]
        _atomic_write_parquet(table.sort_by([(k, "ascending") for k in order]), path)


def update_import(dataset_root: Path, paths: list[Path], result: ExtractResult) -> bool:
    """Index a successful decode, retaining the original raw files on re-extraction."""
    if result.log is None:
        return False
    session = result.session_row.to_pylist()[0]
    sid = session["session_id"]
    path = timeseries_path(dataset_root, sid)
    root = telemetry_root(dataset_root)
    # A session originally decoded without laps stores all samples in its
    # supplement. A later successful lap detection leaves that file intact.
    prior = root / "verdicts.parquet"
    supplement = root / "supplements" / f"{sid}.parquet"
    supplement_only = False
    if path is None and supplement.exists() and prior.exists():
        rows = pq.read_table(prior, filters=[("session_id", "=", sid)])
        supplement_only = len(rows) == 1 and rows["partition"][0].as_py() is None
    if path is not None:
        base = pq.read_table(path)
    else:
        base = pa.table({}) if supplement_only else result.timeseries
    try:
        rows = build_session(
            root, paths, result.log, session, result.laps_rows, base, result.kinematics or {}
        )
    except SampleMismatchError as error:
        if path is None and not supplement.exists():
            # A mismatch in a newly extracted base is an extraction bug.
            raise ValueError(str(error)) from error
        sample_path = (
            path or timeseries_dir(dataset_root) / str(session["date"])[:7] / f"{sid}.parquet"
        )
        raise SampleMismatchError(
            f"{error}. To accept the new decode, remove both {sample_path} and {supplement} "
            "(if present), then re-extract with --force."
        ) from error
    write_indexes(root, [rows])
    return path is not None or supplement_only


def prune_archive(dataset_root: Path) -> None:
    """Remove indexes and supplements of sessions superseded in the manifest."""
    root = telemetry_root(dataset_root)
    live = {e["session_id"] for e in load_manifest(dataset_root).values()}
    if not live:
        return
    ids = pa.array(sorted(live))
    for name in TABLE_SCHEMAS:
        path = root / f"{name}.parquet"
        if path.exists():
            table = pq.read_table(path)
            kept = table.filter(pc.is_in(table["session_id"], value_set=ids))
            if len(kept) != len(table):
                _atomic_write_parquet(kept, path)
    for path in (root / "supplements").glob("*.parquet"):
        if path.stem not in live:
            path.unlink()


def _backfill_one(args: tuple, *, verify_only: bool = False) -> dict[str, list[dict]]:
    root, paths, session, laps, sample_path = args
    sid = session["session_id"]
    logs = [load_and_correct_session(path)[0] for path in paths]
    if len(logs) == 1:
        log = logs[0]
    else:
        _, _, offsets = split_group_by_wallclock(
            paths, logs, track_canonical=session["track_canonical"], max_gap_s=float("inf")
        )[0]
        log = MergedLogFile(logs, offsets_ms=offsets)
    base = pq.read_table(sample_path) if sample_path is not None else pa.table({})
    verdict = timeseries_metadata(sample_path)["kinematics"] if sample_path is not None else {}
    return build_session(root, paths, log, session, laps, base, verdict, verify_only=verify_only)


def _backfill_checked(args: tuple) -> tuple[dict[str, list[dict]] | None, str | None]:
    try:
        return _backfill_one(args), None
    except Exception as error:
        return None, f"{args[2]['session_id']}: {error}"


def backfill(aim_root: Path, dataset_root: Path, workers: int = 1) -> None:
    """Reconcile the committed archive against the original recordings."""
    sessions = pq.read_table(dataset_root / "sessions")
    laps = pq.read_table(dataset_root / "laps")
    by_session: dict[str, list] = defaultdict(list)
    for row in load_manifest(dataset_root).values():
        by_session[row["session_id"]].append(row)
    jobs = []
    root = telemetry_root(dataset_root)
    for session in sessions.to_pylist():
        sid = session["session_id"]
        sample = timeseries_path(dataset_root, sid)
        source = [Path(p) for p in session["xrk_paths"]]
        paths = [aim_root / p.parent.name / p.name for p in source]
        manifest = {Path(r["xrk_path"]).name: r for r in by_session[sid]}
        for p in paths:
            if p.stat().st_size != manifest[p.name]["file_size"]:
                raise ValueError(f"{sid}: log size differs from the manifest")
        jobs.append((root, paths, session, laps.filter(pc.equal(laps["session_id"], sid)), sample))
    outputs = []
    errors = []
    with ProcessPoolExecutor(max_workers=workers) as executor:
        for i, (result, error) in enumerate(executor.map(_backfill_checked, jobs)):
            if result is not None:
                outputs.append(result)
            else:
                errors.append(error)
                print(error, flush=True)
            if (i + 1) % 20 == 0:
                print(f"telemetry: {i+1}/{len(jobs)} sessions", flush=True)
    if errors:
        raise ValueError(f"{len(errors)} sessions failed reconciliation")
    write_indexes(root, outputs, replace_all=True)


if __name__ == "__main__":
    import argparse

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--aim-root", type=Path, required=True)
    parser.add_argument("--dataset-root", type=Path, default=default_dataset_root())
    parser.add_argument("--workers", type=int, default=1)
    args = parser.parse_args()
    backfill(args.aim_root, args.dataset_root, args.workers)
