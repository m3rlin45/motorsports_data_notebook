"""Read-only M0 rehearsal. Retain the crosswalk privately with the source export."""

from __future__ import annotations

import argparse
from concurrent.futures import ProcessPoolExecutor
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile

import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from ..telemetry import Telemetry
from .archive import TABLE_SCHEMAS, _backfill_one, recording_id, telemetry_root
from .dataset import load_manifest, timeseries_path
from .paths import default_dataset_root

M0 = "997c35789dfd68852cd897f8bac5f9945df12271"


def digest(path: Path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def recording(path: Path):
    with tempfile.TemporaryDirectory() as tmp, path.open("rb") as source:
        result = json.loads(
            subprocess.check_output(
                [
                    "cloud-parser",
                    "decode",
                    str(Path(tmp) / "samples.parquet"),
                    str(Path(tmp) / "laps.parquet"),
                ],
                stdin=source,
            )
        )
    if result["status"] != "parsed" or len(result["recordings"]) != 1:
        raise ValueError(
            f"{recording_id(path)}: {result.get('reason','unexpected recording count')}"
        )
    return result["recordings"][0]["fingerprint"]


def check(job):
    return _backfill_one(job, verify_only=True)


def jobs(root: Path, raw: Path):
    laps = pq.read_table(root / "laps")
    for session in pq.read_table(root / "sessions").to_pylist():
        sid = session["session_id"]
        paths = [raw / p.parent.name / p.name for p in map(Path, session["xrk_paths"])]
        yield telemetry_root(root), paths, session, laps.filter(
            pc.equal(laps["session_id"], sid)
        ), timeseries_path(root, sid)


def verify(root, raw, pool):
    checked = list(pool.map(check, jobs(root, raw)))
    for name, schema in TABLE_SCHEMAS.items():
        current = pa.Table.from_pylist(
            [row for output in checked for row in output[name]], schema=schema
        )
        old = pq.read_table(telemetry_root(root) / f"{name}.parquet")
        order = [
            (key, "ascending")
            for key in ("session_id", "recording_id", "channel", "lap_num")
            if key in schema.names
        ]
        if not current.sort_by(order).equals(old.sort_by(order)):
            raise ValueError(f"Original logs differ from the {name} index")


def originals(raw):
    pairs: dict[str, dict[str, Path]] = {}
    for p in raw.rglob("*"):
        kind = p.suffix.lower()
        if kind not in (".xrk", ".xrz"):
            continue
        files = pairs.setdefault(recording_id(p), {})
        if kind in files:
            raise ValueError("Two originals share a legacy key")
        files[kind] = p
    return pairs


def source(item):
    rid, files = item
    return rid, {k: digest(v) for k, v in sorted(files.items())}


def match(manifest, records, pairs):
    mapped = {r["recording_id"]: r for r in records}
    if (
        len(mapped) != len(records)
        or not mapped.keys() <= manifest.keys()
        or manifest.keys() != pairs.keys()
    ):
        raise ValueError("Missing or additional logger input")
    originals_by_key = mapped.copy()
    for rid, row in manifest.items():
        path = pairs[rid].get(".xrk")
        if not path or path.stat().st_size != row["file_size"]:
            raise ValueError(f"{rid}: missing XRK or changed size")
        if rid not in mapped:
            # A replaced manifest entry can still share a timeline. Accept it only if
            # the ordinary parser identifies the exact same clock and values.
            fp = recording(path)
            hits = [
                r
                for k, r in originals_by_key.items()
                if r["session_id"] == row["session_id"] and recording(pairs[k][".xrk"]) == fp
            ]
            if len(hits) != 1:
                raise ValueError(f"{rid}: ambiguous or different replacement")
            mapped[rid] = hits[0]
        if row["session_id"] != mapped[rid]["session_id"]:
            raise ValueError(f"{rid}: timeline changed")
    return mapped


def inventory(dataset: Path, raw: Path, workers: int, *, replay=False):
    reader = Telemetry(dataset)
    original = load_manifest(dataset)
    manifest = {recording_id(Path(r["xrk_path"])): r for r in original.values()}
    if len(original) != len(manifest):
        raise ValueError("Ambiguous manifest key")
    pairs = originals(raw)
    rows = reader.recordings.to_pylist()
    assigned = match(manifest, rows, pairs)
    intervals = reader.laps.sort_by([("session_id", "ascending"), ("start_ms", "ascending")])
    catalog = reader.catalog
    summary = dict(
        recordings=len(rows),
        sessions=len(reader.recordings["session_id"].unique()),
        sessions_with_laps=len(intervals["session_id"].unique()),
        laps=len(intervals),
        catalog=len(catalog),
        samples=pc.sum(catalog["n"]).as_py(),
        sources=sum(map(len, pairs.values())),
    )
    if (
        summary["recordings"],
        summary["sessions"],
        summary["sessions_with_laps"],
        summary["laps"],
    ) != (434, 335, 333, 3756):
        raise ValueError("Reconcile the M0 counts before accepting a new inventory")
    archives = [telemetry_root(dataset), dataset]
    # Exclude the two reproducible model outputs changed since M0.
    files = [
        p
        for folder in archives
        for p in folder.rglob("*")
        if p.is_file()
        and p.name != "README.md"
        and p.name not in {"tire_model.json", "warmup_table.parquet"}
    ]
    with ProcessPoolExecutor(max_workers=workers) as pool:
        hashes = dict(pool.map(source, sorted(pairs.items())))
        inputs = dict(
            zip(
                (p.relative_to(dataset.parent).as_posix() for p in sorted(files)),
                pool.map(digest, sorted(files)),
                strict=True,
            )
        )
        if replay:
            verify(dataset, raw, pool)
    crosswalk = [
        dict(source_id=rid, files=hashes[rid], status=manifest[rid]["status"], **assigned[rid])
        for rid in sorted(assigned)
    ]
    return dict(
        baseline=M0,
        summary=summary,
        uploads=crosswalk,
        intervals=intervals.to_pylist(),
        inputs=inputs,
    )


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("raw", type=Path)
    parser.add_argument("--workers", type=int, default=4)
    parser.add_argument(
        "--replay", action="store_true", help="Also check logged clocks and values via M0 backfill"
    )
    parser.add_argument(
        "--expect", required=True, help="Fail unless the private inventory matches this SHA-256"
    )
    parser.add_argument("--out", type=Path, help="Create a new private crosswalk")
    args = parser.parse_args()
    report = inventory(default_dataset_root(), args.raw, args.workers, replay=args.replay)
    payload = (
        json.dumps(report, sort_keys=True, separators=(",", ":"), default=str).encode() + b"\n"
    )
    digest = hashlib.sha256(payload).hexdigest()
    print(report["summary"], digest)
    if args.expect != digest:
        raise SystemExit("Migration inventory changed")
    if args.out:
        with os.fdopen(os.open(args.out, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600), "wb") as f:
            f.write(payload)


if __name__ == "__main__":
    main()
