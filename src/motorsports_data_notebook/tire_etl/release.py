"""Build and select immutable telemetry releases from a private reconciled inventory."""

from __future__ import annotations

import argparse
import json
import math
import os
import shutil
import tempfile
from collections import Counter, defaultdict
from dataclasses import dataclass
from datetime import date, timedelta
from importlib.metadata import version
from pathlib import Path
from typing import Any

import numpy as np
import pyarrow.parquet as pq

from . import EXTRACTOR_VERSION
from .dataset import TIMESERIES_SCHEMA_VERSION, timeseries_metadata
from .inventory import (
    INVENTORY_VERSION,
    canonical_json,
    file_digest,
    stable_key,
    compare_snapshots,
    channel_matrix,
    _profile_inputs,
)
from .paths import repo_root

RELEASE_VERSION = 1


def _dataset_files(root: Path) -> dict[str, str]:
    return {
        p.relative_to(root).as_posix(): file_digest(p)
        for p in sorted(root.rglob("*"))
        if p.is_file() and not any(part.startswith(".") for part in p.relative_to(root).parts)
    }


def _code_files() -> dict[str, str]:
    root = repo_root()
    package = root / "src/motorsports_data_notebook"
    paths = list((package / "tire_etl").glob("*.py"))
    paths += list(package.glob("telemetry*.py"))
    paths += [
        package / "profiles.py",
        package / "data/builtin_profiles.yaml",
        package / "tire_model/lapsim/car.py",
        package / "tire_model/compounds.py",
        package / "tire_model/weather_record.py",
        root / "uv.lock",
    ]
    return {p.relative_to(root).as_posix(): file_digest(p) for p in sorted(paths) if p.is_file()}


def verify_reader_sources(manifest: dict) -> None:
    """Require the pinned interpretation code when reading observations."""
    root = repo_root()
    package = Path("src/motorsports_data_notebook")
    for name in (
        "tire_etl/telemetry.py",
        "tire_etl/dataset.py",
        "tire_etl/kinematics.py",
        "tire_etl/aggregates.py",
        "tire_etl/layouts.py",
        "tire_model/compounds.py",
        "tire_model/lapsim/car.py",
    ):
        relative = (package / name).as_posix()
        expected = manifest.get("software", {}).get(relative)
        path = root / relative
        if not expected or not path.is_file() or file_digest(path) != expected:
            raise ValueError(
                f"Release reader source missing or incompatible: {relative}. "
                "Use the source revision that built this release or rebuild the release."
            )


def _json_write(path: Path, value: Any) -> None:
    path.write_bytes(canonical_json(value))


def _clean(value: Any) -> Any:
    if isinstance(value, float) and not math.isfinite(value):
        return None
    return value


def effective_record(rows: list[dict], at: str, relevant: dict) -> dict:
    """Select configuration effective at the session, retaining ties or conflicts.

    Records use ISO dates or timestamps at one common precision, inclusive
    from and exclusive until. An undated start is an explicitly timeless record.
    """
    candidates = [
        row
        for row in rows
        if all(row.get(k) == v for k, v in relevant.items())
        and (row.get("from") is None or row["from"] <= at)
        and (row.get("until") is None or at < row["until"])
    ]
    if not candidates:
        return {"value": None, "status": "unknown", "evidence": []}
    # The register can express adjacent periods and overlaps. An overlap with
    # conflicting values is not silently resolved by whichever row is newest.
    values = {canonical_json(row.get("value")) for row in candidates}
    return {
        "value": candidates[0].get("value") if len(values) == 1 else None,
        "status": "known" if len(values) == 1 else "conflict",
        "evidence": candidates,
    }


def _configuration(root: Path, raw_sessions: list[dict], inventory_sessions: dict) -> dict:
    from ..tire_model.compounds import load_compound_labels
    from ..tire_model.lapsim.car import POWERTRAINS, family_of
    import yaml

    history_path = root / "configuration_history.yaml"
    history = (
        (yaml.safe_load(history_path.read_text()) or {}).get("periods", [])
        if history_path.exists()
        else []
    )
    engine_periods = []
    for car in {r["car"] for r in raw_sessions}:
        for period in POWERTRAINS.get(family_of(car), []):
            if period.get("raw_car", car) != car:
                continue
            until = (
                (date.fromisoformat(period["until"]) + timedelta(days=1)).isoformat()
                if period.get("until")
                else None
            )
            engine_periods.append(
                {
                    "car": car,
                    "field": "engine",
                    "from": period.get("from"),
                    "until": until,
                    "value": period["name"],
                    "source": "lapsim.car.POWERTRAINS",
                }
            )
    history = [*engine_periods, *history]
    for period in history:
        for key in ("from", "until"):
            if period.get(key) is not None:
                period[key] = str(period[key])

    notes: dict[str, list] = defaultdict(list)
    notes_path = root / "notes_matches.parquet"
    if notes_path.exists():
        for row in pq.read_table(notes_path).to_pylist():
            notes[row["session_id"]].append(row)
    compounds = {r["session_id"]: r for r in load_compound_labels(root).to_dict("records")}
    weather = {}
    for p in sorted((root / "weather_hourly").glob("*/*.parquet")):
        for row in pq.read_table(p).to_pylist():
            timestamp = str(row["ts_utc"]).replace("T", " ")[:13]
            weather[(p.parent.name, timestamp)] = row
    result = {}
    for row in raw_sessions:
        sid = row["session_id"]
        day = row["date"].isoformat()
        note_rows = notes[sid]
        compound = compounds.get(sid)
        observed_settings = [r for r in note_rows if r.get("setup_changes")]
        start = row["session_start_utc"]
        wx = weather.get((row["track_canonical"], str(start)[:13])) if start else None

        # Configuration is a dated observation. Gear ratio, individual tire
        # serial and undated setup status stay unknown without evidence.
        def configuration(field):
            return effective_record(history, day, {"car": row["car"], "field": field})

        result[sid] = {
            "car": row["car"],
            "car_declared": row["car_declared"],
            "date": day,
            "profile_name": row["profile_name"],
            "installations": inventory_sessions[sid].get("installations", []),
            "engine": configuration("engine"),
            "gear_set": configuration("gear_set"),
            "tire_set": configuration("tire_set"),
            "setup_history": configuration("setup"),
            "tire_compound": (
                {"value": _clean(compound["compound"]), "evidence": compound["source"]}
                if compound
                else None
            ),
            "tire_observations": [
                {
                    k: _clean(r.get(k))
                    for k in (
                        "tire_compound_fl",
                        "tire_compound_fr",
                        "tire_compound_rl",
                        "tire_compound_rr",
                        "new_tires",
                        "match_confidence",
                        "note_session_index",
                    )
                }
                for r in note_rows
            ],
            "setup": (
                {
                    "status": "note_observations",
                    "observations": [
                        {
                            "setup_changes": r["setup_changes"],
                            "note_session_index": r["note_session_index"],
                            "match_confidence": _clean(r["match_confidence"]),
                        }
                        for r in observed_settings
                    ],
                }
                if observed_settings
                else {"status": "unknown", "observations": []}
            ),
            "weather": (
                {
                    "policy": "UTC hour containing session start",
                    "record": {k: _clean(str(v) if k == "ts_utc" else v) for k, v in wx.items()},
                }
                if wx
                else None
            ),
            "layout_id": row["layout_id"],
            "track_resolution": row["track_resolution"],
            "has_tpms": row["has_tpms"],
            "has_surface_temp": row["has_surface_temp"],
        }
    return result


def _table_fields(schema) -> dict:
    return {field.name: str(field.type) for field in schema}


def _schema(root: Path) -> dict:
    fields: dict[str, dict[str, list[str]]] = defaultdict(dict)
    for name in ("sessions", "laps", "timeseries"):
        for p in sorted((root / name).rglob("*.parquet")):
            for key, kind in _table_fields(pq.read_schema(p)).items():
                types = fields[name].setdefault(key, [])
                if kind not in types:
                    types.append(kind)
    return {
        "release_schema_version": RELEASE_VERSION,
        "legacy_storage_version": TIMESERIES_SCHEMA_VERSION,
        "tables": dict(fields),
        "keys": {
            "source": "source_id (content identity); path gives its private file occurrence",
            "session": "session_key; session_id is the existing physical table join key",
            "stint": ["session_key", "stint_id"],
            "lap": ["session_key", "lap_num"],
            "stream": ["session_key", "timebase"],
            "sample": ["session_id", "timebase", "lap_num", "sample_idx"],
        },
        "units": {
            "t_session_s": "s",
            "t_lap_s": "s",
            "gps_lat": "degrees north (WGS84)",
            "gps_lon": "degrees east (WGS84)",
            "gps_alt_m": "m",
            "speed_ms": "m/s",
            "gps_lat_g": "g",
            "gps_long_g": "g",
            "lat_g": "g",
            "long_g": "g",
            "vert_g": "g",
            "*_dps": "deg/s",
            "*_bar": "bar",
            "*_c": "deg C",
            "*_kmh": "km/h",
            "*_deg": "deg",
            "*_pct": "percent",
            "engine_rpm": "rev/min",
            "gear": "index",
        },
        "frames": {
            "gps": "geodetic position and GPS-derived vehicle motion",
            "IMU": "logger axes; consult kinematics and calibration revisions for vehicle frame",
        },
        "time_origins": {
            "native": "recording-local timecodes in ms",
            "session": "session start UTC plus split-file wall-clock offsets; seconds",
            "lap": "lap start; seconds",
        },
        "missing_values": "null outside a native timebase or for absent fields; NaN can be recorded invalid numeric sample; preserve both",
        "quality": {
            "discard": "kinematic window rejected by extractor; may be null outside discarded intervals",
            "status": ["ok", "partial", "error"],
            "source": "see inventory channels and calibrations",
        },
        "derivation": "GPS kinematic channels can be derived on logger; native sample policy for Parquet is unresampled; tire and dynamics features are consumer outputs",
        "calibration": "Pin dataset calibration register (when present), profile source and reader digests; unknown calibration never implies a measured scale",
        "compatibility": "Readers require matching release and storage major versions. Choose the old named release to preserve caches, or rebuild from a newly reconciled inventory.",
    }


def _validate_tables(root: Path, sessions: dict) -> tuple[dict, list[dict], list[dict]]:
    lap_table = pq.read_table(
        root / "laps", columns=["session_id", "lap_num", "stint_id", "lap_type"]
    )
    seen_laps, seen_stints = set(), set()
    lap_keys, streams = [], []
    for row in lap_table.to_pylist():
        sid = row["session_id"]
        if sid not in sessions:
            raise ValueError("Orphan lap: rebuild session partition before publishing release")
        key = (sid, row["lap_num"])
        if key in seen_laps:
            raise ValueError("Duplicate lap key: rebuild lap partition before publishing release")
        seen_laps.add(key)
        sess_key = sessions[sid]["session_key"]
        stint = row["stint_id"]
        seen_stints.add((sid, stint))
        lap_keys.append(
            {
                **row,
                "lap_key": stable_key("lap", sess_key, row["lap_num"]),
                "stint_key": stable_key("stint", sess_key, stint),
            }
        )
    n_samples, n_series = 0, 0
    seen_files = set()
    for path in sorted((root / "timeseries").rglob("*.parquet")):
        sid = path.stem
        if sid not in sessions or sid in seen_files:
            raise ValueError("Orphan or duplicate timeseries: rebuild timeseries partitions")
        seen_files.add(sid)
        pf = pq.ParquetFile(path)
        meta = timeseries_metadata(path)
        if meta["schema"] != TIMESERIES_SCHEMA_VERSION:
            raise ValueError(
                f"Incompatible timeseries storage; re-extract with schema {TIMESERIES_SCHEMA_VERSION}"
            )
        n_series += 1
        n_samples += pf.metadata.num_rows
        # Row groups form native streams. Validate lap/stint joins and sample
        # index uniqueness, including changes of sample index at lap boundaries.
        stream_counts: Counter[str] = Counter()
        last_samples: dict[tuple[str, int], int] = {}
        for i in range(pf.num_row_groups):
            table = pf.read_row_group(
                i, columns=["session_id", "timebase", "lap_num", "stint_id", "sample_idx"]
            )
            if not len(table):
                continue
            if set(table["session_id"].unique().to_pylist()) != {sid}:
                raise ValueError("Timeseries contains foreign session keys")
            tb = table["timebase"][0].as_py()
            if len(table["timebase"].unique()) != 1:
                raise ValueError("Timeseries row group has multiple native streams")
            stream_counts[tb] += len(table)
            laps = table["lap_num"].to_numpy()
            stints = table["stint_id"].to_numpy()
            sample_idx = table["sample_idx"].to_numpy()
            boundaries = np.flatnonzero(np.r_[True, laps[1:] != laps[:-1], True])
            for first, last in zip(boundaries[:-1], boundaries[1:]):
                lap = int(laps[first])
                stint = int(stints[first])
                start_sample = int(sample_idx[first])
                key = (tb, lap)
                if (sid, lap) not in seen_laps or (sid, stint) not in seen_stints:
                    raise ValueError("Orphan native sample lap/stint key")
                if (
                    start_sample <= last_samples.get(key, -1)
                    or np.any(np.diff(sample_idx[first:last]) <= 0)
                    or np.any(stints[first:last] != stint)
                ):
                    raise ValueError("Duplicated or inconsistent native sample key")
                last_samples[key] = int(sample_idx[last - 1])
        for tb in sorted(stream_counts):
            streams.append(
                {
                    "session_id": sid,
                    "timebase": tb,
                    "stream_key": stable_key("stream", sessions[sid]["session_key"], tb),
                    "samples": stream_counts[tb],
                    "source_ids": sessions[sid]["source_ids"],
                    "metadata": {
                        k: _clean(v)
                        for k, v in next(
                            (r for r in meta["timebases"] if r["timebase"] == tb), {}
                        ).items()
                    },
                }
            )
    return (
        {
            "sessions": len(sessions),
            "laps": len(seen_laps),
            "stints": len(seen_stints),
            "series": n_series,
            "streams": len(streams),
            "samples": n_samples,
        },
        lap_keys,
        streams,
    )


@dataclass(frozen=True)
class Release:
    id: str
    root: Path
    manifest: dict
    session_records: dict[str, dict]
    sources: list[dict]

    @property
    def dataset_root(self) -> Path:
        return self.root / "dataset"


def open_release(releases_dir: Path, release_id: str, *, verify: bool = True) -> Release:
    """Select a particular release. The ID is part of cache keys, never 'latest'."""
    root = releases_dir / release_id
    manifest = json.loads((root / "manifest.json").read_text())
    if (
        manifest.get("release_version") != RELEASE_VERSION
        or manifest.get("storage_version") != TIMESERIES_SCHEMA_VERSION
    ):
        raise ValueError(
            f"Incompatible release version; select a release with contract {RELEASE_VERSION} and storage {TIMESERIES_SCHEMA_VERSION}, or migrate/rebuild"
        )
    identity = {k: v for k, v in manifest.items() if k != "release_id"}
    if manifest.get("release_id") != release_id or stable_key("release", identity) != release_id:
        raise ValueError("Release manifest identity mismatch; rebuild from pinned inventory")
    if verify:
        if _dataset_files(root / "dataset") != manifest["dataset_files"]:
            raise ValueError("Pinned dataset changed; restore this release before use")
        for filename, digest in manifest["release_files"].items():
            if not (root / filename).is_file() or file_digest(root / filename) != digest:
                raise ValueError("Pinned release metadata changed; restore this release before use")
    return Release(
        release_id,
        root,
        manifest,
        json.loads((root / "sessions.json").read_text()),
        json.loads((root / "sources.json").read_text()),
    )


def build_release(
    dataset_root: Path, snapshot_path: Path, releases_dir: Path, *, allow_staged: bool = False
) -> Release:
    snapshot = json.loads(snapshot_path.read_text())
    if not snapshot.get("media_full_digests") and not allow_staged:
        raise ValueError(
            "Archive video content digests incomplete; run inventory --complete-media-from before freezing release"
        )
    if snapshot.get("inventory_version") != INVENTORY_VERSION:
        raise ValueError(
            "Incompatible archive inventory; reconcile using the current inventory command"
        )
    if stable_key(
        "snapshot", {k: v for k, v in snapshot.items() if k != "snapshot_id"}
    ) != snapshot.get("snapshot_id"):
        raise ValueError("Archive inventory content mismatch; rescan before publishing")
    if snapshot.get("missing_manifest_records") or any(
        r.get("manifest_path") and r.get("status") in {"changed", "failed", "ambiguous"}
        for r in snapshot["files"]
    ):
        raise ValueError(
            "An extracted recording is missing, changed, ambiguous or undecodable; reconcile/re-extract affected sessions before freezing"
        )
    if (dataset_root / "schema_version.txt").read_text().strip() != str(TIMESERIES_SCHEMA_VERSION):
        raise ValueError(
            f"Incompatible dataset version; re-extract schema {TIMESERIES_SCHEMA_VERSION}"
        )
    raw_sessions = pq.read_table(dataset_root / "sessions").to_pylist()
    sessions = {r["session_id"]: dict(r) for r in snapshot["sessions"]}
    if len(sessions) != len(raw_sessions) or set(sessions) != {
        r["session_id"] for r in raw_sessions
    }:
        raise ValueError("Inventory and session table disagree; reconcile this dataset revision")
    dataset_files = _dataset_files(dataset_root)
    if snapshot.get("profile_inputs", _profile_inputs()) != _profile_inputs():
        raise ValueError("Profile inputs have changed since reconciliation; rescan the archive")
    for path, digest in snapshot["dataset_reconciliation_pin"].items():
        if dataset_files.get(path) != digest:
            raise ValueError("Dataset has changed since reconciliation; rescan the archive")
    if any(
        not r.get("digest") and (r.get("role") != "media" or not allow_staged)
        for r in snapshot["files"]
    ):
        raise ValueError("An archive input lacks its content digest; reconcile before release")
    releases_dir.mkdir(parents=True, exist_ok=True, mode=0o700)
    with tempfile.TemporaryDirectory(dir=releases_dir, prefix=".build-") as tmp:
        staging = Path(tmp)
        shutil.copytree(dataset_root, staging / "dataset", ignore=shutil.ignore_patterns(".*"))
        if _dataset_files(staging / "dataset") != dataset_files:
            raise RuntimeError(
                "Dataset changed while building release; retry from a frozen dataset"
            )
        counts, laps, streams = _validate_tables(staging / "dataset", sessions)
        configuration = _configuration(staging / "dataset", raw_sessions, sessions)
        for sid, record in sessions.items():
            record["config"] = configuration[sid]
        tables = {
            "sessions.json": sessions,
            "sources.json": snapshot["files"],
            "schema.json": _schema(staging / "dataset"),
            "laps.json": laps,
            "streams.json": streams,
            "archive.json": snapshot,
            "channel_matrix.json": channel_matrix(snapshot),
        }
        for name, value in tables.items():
            _json_write(staging / name, value)
        manifest = {
            "release_version": RELEASE_VERSION,
            "storage_version": TIMESERIES_SCHEMA_VERSION,
            "snapshot_id": snapshot["snapshot_id"],
            "excluded_media_payloads": sum(
                r.get("digest_policy") == "excluded_media_version_only" for r in snapshot["files"]
            ),
            "decoder": snapshot["decoder"],
            "extractor_version": EXTRACTOR_VERSION,
            "software": _code_files(),
            "runtime": {name: version(name) for name in ("libxrk", "pyarrow", "numpy")},
            "dataset_files": dataset_files,
            "row_counts": counts,
            "release_files": {name: file_digest(staging / name) for name in sorted(tables)},
        }
        release_id = stable_key("release", manifest)
        manifest["release_id"] = release_id
        _json_write(staging / "manifest.json", manifest)
        target = releases_dir / release_id
        if not target.exists():
            os.rename(staging, target)
    return open_release(releases_dir, release_id)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest="command", required=True)
    build = sub.add_parser("build")
    build.add_argument("dataset_root", type=Path)
    build.add_argument("snapshot", type=Path)
    build.add_argument("releases_dir", type=Path)
    build.add_argument(
        "--allow-staged",
        action="store_true",
        help="Build explicitly provisional release before media digests complete",
    )
    inspect = sub.add_parser("inspect")
    inspect.add_argument("releases_dir", type=Path)
    inspect.add_argument("release_id")
    compare = sub.add_parser("compare")
    compare.add_argument("old", type=Path)
    compare.add_argument("new", type=Path)
    args = parser.parse_args()
    if args.command == "compare":
        result = compare_snapshots(
            json.loads(args.old.read_text()), json.loads(args.new.read_text())
        )
        print(json.dumps({key: len(value) for key, value in result.items()}, indent=2))
        return
    release = (
        build_release(
            args.dataset_root, args.snapshot, args.releases_dir, allow_staged=args.allow_staged
        )
        if args.command == "build"
        else open_release(args.releases_dir, args.release_id)
    )
    print(
        json.dumps(
            {
                "release_id": release.id,
                "row_counts": release.manifest["row_counts"],
                "snapshot_id": release.manifest["snapshot_id"],
            },
            indent=2,
        )
    )


if __name__ == "__main__":
    main()
