"""Store an additional native-rate channel without rewriting the archive."""

from __future__ import annotations

import argparse
import os
from concurrent.futures import ProcessPoolExecutor
from pathlib import Path
from tempfile import TemporaryDirectory
from typing import Any

from libxrk import aim_xrk
import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq

from .._util import get_channel_unit
from ..profiles import DEFAULT_CHANNEL_NAMES, load_builtin_profiles, load_user_profiles
from .archive import _same_values, load_registry, recording_id, telemetry_root
from .dataset import load_manifest
from .extract import session_channel_names
from .paths import DEFAULT_AIM_ROOT, default_dataset_root


class ChannelMismatchError(ValueError):
    """The added channel disagrees with its registry or stored readings."""


def store_channel(
    root: Path,
    name: str,
    config: dict,
    rid: str,
    log: Any,
    names: dict[str, str],
    *,
    verify_only: bool = False,
) -> bool:
    """Validate the channel and return whether a new file is needed, writing it unless verifying only."""
    native = names.get(config["key"], config["key"])
    table = log.channels.get(native)
    if table is None or not len(table):
        return False
    unit = get_channel_unit(table, native)
    expected = config["units"]
    if unit != expected:
        raise ChannelMismatchError(
            f"{name}: registry units {expected!r}, logged units {unit!r} ({native})"
        )
    samples = pa.table(
        {"t_ms": table["timecodes"].cast(pa.int64()), "value": table[native]}
    ).replace_schema_metadata({b"units": unit.encode()})
    path = root / "channels" / name / f"{rid}.parquet"
    if path.exists():
        old = pq.read_table(path)
        stored_unit = (old.schema.metadata or {}).get(b"units")
        if stored_unit is not None and stored_unit.decode() != expected:
            raise ChannelMismatchError(
                f"{name}: registry units {expected!r}, stored units {stored_unit.decode()!r} in {path}"
            )
        a, b = old["value"], samples["value"]
        same = a.equals(b)
        if pa.types.is_floating(a.type) and len(a) == len(b):
            same = np.array_equal(a.is_null().to_numpy(), b.is_null().to_numpy()) and bool(
                _same_values(name, b.to_numpy(), a.to_numpy()).all()
            )
        if not same or not old["t_ms"].equals(samples["t_ms"]):
            raise ChannelMismatchError(f"{name}: readings changed for {path}")
        return False
    if verify_only:
        return True
    path.parent.mkdir(parents=True, exist_ok=True)
    wide = ["value"] if samples["value"].type in (pa.float32(), pa.float64()) else []
    with TemporaryDirectory(dir=path.parent) as folder:
        tmp = Path(folder) / path.name
        pq.write_table(
            samples,
            tmp,
            compression="zstd",
            compression_level=15,
            use_dictionary=False,
            use_byte_stream_split=wide,
            column_encoding={"t_ms": "DELTA_BINARY_PACKED"},
        )
        try:
            os.link(tmp, path)
        except FileExistsError:
            # A concurrent import won the race. Verify the existing file.
            return store_channel(root, name, config, rid, log, names)
    return True


def _store_recording(args: tuple) -> bool:
    root, name, config, rid, path, car, vehicle = args
    log = aim_xrk(str(path))
    names, profile, _ = session_channel_names(log)
    if profile != vehicle:
        names, _, _ = session_channel_names(log, vehicle=car)
    return store_channel(root, name, config, rid, log, names)


def add_channel(name: str, aim_root: Path, dataset_root: Path, workers: int = 1) -> int:
    """Find candidate recordings from the catalog and extract the requested channel."""
    root = telemetry_root(dataset_root)
    config = load_registry(root).get(name)
    if config is None or config.get("family"):
        raise ValueError(f"{name}: add a new channel entry to channels.yaml")
    key = config["key"]
    aliases = {key, DEFAULT_CHANNEL_NAMES.get(key, key)}
    for profiles in (load_builtin_profiles(), load_user_profiles()):
        aliases.update(p.channel_names.get(key, key) for p in profiles.values())
    catalog = pq.read_table(root / "catalog.parquet")
    wanted = {
        r["recording_id"] for r in catalog.to_pylist() if r["key"] == key or r["channel"] in aliases
    }
    manifest = {recording_id(Path(path)): row for path, row in load_manifest(dataset_root).items()}
    jobs = []
    for rec in pq.read_table(root / "recordings.parquet").to_pylist():
        rid = rec["recording_id"]
        if rid not in wanted:
            continue
        entry = manifest[rid]
        source = Path(entry["xrk_path"])
        path = aim_root / source.parent.name / source.name
        if path.stat().st_size != entry["file_size"]:
            raise ValueError(f"recording {rid}: log size differs from the manifest")
        jobs.append((root, name, config, rid, path, rec["car"], rec["vehicle"]))
    if workers == 1:
        return sum(map(_store_recording, jobs))
    with ProcessPoolExecutor(max_workers=workers) as executor:
        return sum(executor.map(_store_recording, jobs))


def _default_aim_root() -> Path:
    return Path(os.environ.get("AIM_ROOT", str(DEFAULT_AIM_ROOT)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("channel")
    parser.add_argument("--aim-root", type=Path, default=_default_aim_root())
    parser.add_argument("--dataset-root", type=Path, default=default_dataset_root())
    parser.add_argument("--workers", type=int, default=8)
    args = parser.parse_args()
    n = add_channel(args.channel, args.aim_root, args.dataset_root, args.workers)
    print(f"{args.channel}: wrote {n} recording files")
