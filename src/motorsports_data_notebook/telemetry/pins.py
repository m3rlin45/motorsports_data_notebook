"""A job-scoped, immutable M0 input. No user-controlled identifiers are paths."""

from __future__ import annotations

from collections import defaultdict
import hashlib
import json
import os
from pathlib import Path

import pyarrow as pa
import pyarrow.compute as pc

from . import surveys
from .service import Selection

TABLES = ("recordings", "laps", "verdicts", "catalog", "circuits")


def _file(prefix, mode):
    # Require the allocated directory itself. Reject symlink substitution at either level.
    directory = os.open(prefix, os.O_DIRECTORY | os.O_NOFOLLOW)
    try:
        flags = os.O_NOFOLLOW | (
            os.O_CREAT | os.O_EXCL | os.O_RDWR if mode == "xb+" else os.O_RDONLY
        )
        return os.fdopen(os.open("telemetry.arrow", flags, 0o600, dir_fd=directory), mode)
    finally:
        os.close(directory)


def write(reader, prefix: Path, channels) -> str:
    if not isinstance(reader._service, Selection) or not reader._sessions or not channels:
        raise ValueError("Pin a nonempty service selection")
    wanted = reader._wanted(reader._sessions, channels)
    if any(
        len(reader._rows(reader._verdicts, sid)) != 1
        or reader._rows(reader._verdicts, sid)["verdict"][0].as_py() is None
        for sid in reader._sessions
    ):
        from ..tire_etl.kinematics import KINEMATICS_COLUMNS

        wanted.update(KINEMATICS_COLUMNS)
    wanted = sorted(wanted)
    tables = {name: getattr(reader, name) for name in TABLES}
    tables["catalog"] = tables["catalog"].filter(
        pc.is_in(tables["catalog"]["key"], value_set=pa.array(wanted))
    )
    metadata = {}
    for layout in set(tables["circuits"]["layout_id"].to_pylist()) - {None}:
        data = surveys.asset(layout, tables["circuits"], None)
        if data:
            metadata[hashlib.sha256(data).hexdigest()] = data
    for name, table in tables.items():
        stream = pa.BufferOutputStream()
        with pa.ipc.new_stream(stream, table.schema) as out:
            out.write_table(table)
        metadata[name] = stream.getvalue().to_pybytes()
    info = dict(
        channels=wanted,
        revision=reader._service.revision,
        registry={k: reader.registry[k] for k in wanted if k in reader.registry},
        vehicles={sid: reader._vehicle_settings(sid) for sid in sorted(reader._sessions)},
    )
    metadata["selection"] = json.dumps(info).encode()
    blocks = reader._batch(reader._sessions, wanted)
    schema = pa.schema(
        {
            "session_id": pa.string(),
            "channel": pa.string(),
            "t_ms": pa.large_list(pa.float64()),
            "value": pa.large_list(pa.float64()),
        },
        metadata=metadata,
    )
    with _file(prefix, "xb+") as stream:
        with pa.ipc.new_stream(
            stream, schema, options=pa.ipc.IpcWriteOptions(compression="zstd")
        ) as out:
            for sid in sorted(blocks):
                for name, block in blocks[sid]:
                    cols = [[sid], [name]]
                    for col in block.columns:
                        cols.append(
                            pa.LargeListArray.from_arrays([0, len(col)], col.combine_chunks())
                        )
                    out.write_batch(pa.record_batch(cols, schema=schema))
        stream.seek(0)
        return hashlib.file_digest(stream, "sha256").hexdigest()


class Snapshot:
    def __init__(self, prefix: Path, expected: str):
        self.directory = Path(prefix)
        self.digest = expected
        self.blocks: dict[str, list] = defaultdict(list)
        with _file(prefix, "rb") as stream:
            if hashlib.file_digest(stream, "sha256").hexdigest() != expected:
                raise ValueError("Telemetry pin does not match the job")
            stream.seek(0)
            ipc = pa.ipc.open_stream(stream)
            meta = ipc.schema.metadata
            self.info = json.loads(meta[b"selection"])
            self.geometry = {key.decode(): value for key, value in meta.items() if len(key) == 64}
            self.revision = self.info["revision"]
            self.tables = {
                name: pa.ipc.open_stream(meta[name.encode()]).read_all() for name in TABLES
            }
            for batch in ipc:
                sid, name, t, values = batch.columns
                block = pa.table({"t_ms": t[0].values, "value": values[0].values})
                self.blocks[sid[0].as_py()].append((name[0].as_py(), block))

    def query(self, sql, sessions=None, channels=None):
        if channels is None:
            return self.tables[sql.split()[-1]]
        if not set(channels) <= set(self.info["channels"]):
            raise ValueError("Channel outside telemetry pin")
        return {sid: [b for b in self.blocks[sid] if b[0] in channels] for sid in sessions}
