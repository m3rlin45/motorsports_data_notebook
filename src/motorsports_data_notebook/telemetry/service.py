"""Read the telemetry service's streamed result through an authenticated caller."""

from __future__ import annotations

from collections import defaultdict
from dataclasses import dataclass
from decimal import Decimal
import json
from typing import Callable, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc

from ..tire_etl.kinematics import KINEMATICS_COLUMNS, KinematicsVerdict
from .corrections import assign_laps, concat, samples_for

Post = Callable[[dict], Iterable[str]]
BQ_TYPES = {
    "INTEGER": pa.int64(),
    "INT64": pa.int64(),
    "BOOLEAN": pa.bool_(),
    "BOOL": pa.bool_(),
    "FLOAT": pa.float64(),
    "FLOAT64": pa.float64(),
    "DATE": pa.date32(),
    "NUMERIC": pa.decimal128(38, 9),
    "BIGNUMERIC": pa.decimal256(76, 38),
}
TYPES = {
    "factor": pa.float64(),
    "bias": pa.float64(),
    "low": pa.int64(),
    "high": pa.int64(),
    "stations": pa.int64(),
    "surveyed": pa.bool_(),
    "length_m": pa.float64(),
    "ds_m": pa.float64(),
    "scale": pa.float64(),
    "lap_num": pa.int32(),
    "stint_id": pa.int32(),
    "start_ms": pa.int64(),
    "end_ms": pa.int64(),
    "offset_ms": pa.int64(),
    "interpolate": pa.bool_(),
}


def _column(name, typ, cells):
    if typ == "TIMESTAMP":
        micros = [None if x is None else int(Decimal(x) * 1000000) for x in cells]
        return pa.array(micros, pa.timestamp("us", tz="UTC"))
    dtype = BQ_TYPES.get(typ, pa.string())
    return pa.array(cells, pa.string()).cast(TYPES.get(name, dtype))


@dataclass
class Selection:
    post: Post
    revision: str | None = None

    def query(self, relation, sessions=None, channels=None, *, sql=None):
        request = dict(relation=relation, sessions=sessions)
        if channels is not None:
            request["channels"] = channels
        if sql is not None:
            request["sql"] = sql
        lines = iter(self.post(request))
        header = json.loads(next(lines, "{}"))
        revision = header.get("revision")
        if not revision or (self.revision is not None and self.revision != revision):
            raise ValueError("Telemetry selection has changed, reopen the reader")
        self.revision = revision
        columns = header["columns"]
        rows: list[list] = []
        blocks: dict[str, list] = defaultdict(list)
        for line in lines:
            row = json.loads(line)
            if row == {"complete": True}:
                if channels is not None:
                    return blocks
                # SQL aliases are arbitrary. Metadata names only override the wire
                # types for the service's fixed relations.
                types = (
                    header["types"]
                    if sql is not None
                    else header.get("types", [None] * len(columns))
                )
                return pa.table(
                    {
                        name: _column(None if sql is not None else name, typ, [r[i] for r in rows])
                        for i, (name, typ) in enumerate(zip(columns, types, strict=True))
                    }
                )
            if channels is None:
                rows.append(row)
                continue
            sid, name, ticks, values = row
            if sid not in sessions or name not in channels:
                raise ValueError("Unexpected sample outside the request")
            # Preserve tied readings in service order, and keep invalid samples on
            # the native clock as gaps even when BigQuery represents them as null.
            blocks[sid].append(
                (
                    name,
                    pa.table(
                        {
                            "t_ms": pa.array(ticks, pa.float64()),
                            "value": pa.array(np.asarray(values, dtype=np.float64)),
                        }
                    ),
                )
            )
        raise ValueError("Incomplete telemetry response")

    def samples(self, sessions, channels):
        blocks: dict[str, list] = {sid: [] for sid in sessions}
        names = sorted(channels)
        ids = sorted(sessions)
        for start in range(0, len(ids), 64):
            for first in range(0, len(names), 32):
                page = self.query("samples", ids[start : start + 64], names[first : first + 32])
                for sid, rows in page.items():
                    blocks[sid].extend(rows)
        return blocks


def parts(sid, blocks, wanted, motion, laps, registry):
    samples: tuple[list, list] = ([], [])
    kin: tuple[list, list] = ([], [])
    for name, block in blocks:
        # Added M0 channels always use the entire recording.
        if name not in KINEMATICS_COLUMNS and not registry[name].get("family"):
            if name in wanted:
                samples[0].append(samples_for(sid, name, block["t_ms"], block["value"]))
            continue
        inside = pc.is_valid(assign_laps(block, laps)["lap_num"])
        for i, mask in enumerate((inside, pc.invert(inside))):
            table = block.filter(mask)
            if not len(table):
                continue
            if name in wanted:
                samples[i].append(samples_for(sid, name, table["t_ms"], table["value"]))
            if motion and name in KINEMATICS_COLUMNS:
                # Preserve M0's legacy storage precision before applying sensor corrections.
                values = table["value"]
                if name not in ("gps_lat", "gps_lon"):
                    values = values.cast(pa.float32())
                kin[i].append(
                    pa.table({"t_session_s": table["t_ms"].to_numpy() / 1000, name: values})
                )
    return (
        *map(concat, samples),
        *(pa.concat_tables(k, promote_options="default") if k else None for k in kin),
    )


def verdicts(rows, base, outside, laps):
    if len(rows) == 1 and rows["verdict"][0].as_py() is not None:
        return tuple(
            json.loads(rows[key][0].as_py() or "{}") for key in ("verdict", "outside_windows")
        )
    if base is None:
        return {}, {}
    from ..tire_etl.kinematics import session_verdicts

    base = assign_laps(
        base.append_column("t_ms", pc.round(pc.multiply(base["t_session_s"], 1000))), laps
    )
    return session_verdicts(base, outside if outside is not None else base.slice(0, 0), laps)


def native(sid, blocks, names, family, laps, decisions, include_supplements):
    """Keep simultaneous readings together without joining on a possibly repeated tick."""
    clocks: list[dict] = []
    for name, block in blocks:
        if name not in names or not len(block):
            continue
        values = (
            block["value"] if name in ("gps_lat", "gps_lon") else block["value"].cast(pa.float32())
        )
        for clock in clocks:
            if clock["t_ms"].equals(block["t_ms"]):
                clock[name] = values
                break
        else:
            clocks.append({"t_ms": block["t_ms"], name: values})
    tables = []
    for cols in clocks:
        timebase = (
            family if len(clocks) == 1 else family + "/" + "+".join(sorted(set(cols) - {"t_ms"}))
        )
        n = len(cols["t_ms"])
        t = cols["t_ms"].to_numpy() / 1000
        table = assign_laps(
            pa.table(
                dict(
                    session_id=pa.repeat(sid, n),
                    timebase=pa.repeat(timebase, n),
                    family=pa.repeat(family, n),
                    sample_idx=pa.array(np.arange(n, dtype=np.int32)),
                    t_session_s=t,
                    **cols,
                )
            ),
            laps,
        )
        inside = pc.is_valid(table["lap_num"])
        for mask, verdict in zip((inside, pc.invert(inside)), decisions):
            section = table.filter(mask)
            if len(section):
                discard = (
                    KinematicsVerdict.from_json(verdict).window_codes(
                        section["t_session_s"].to_numpy()
                    )
                    == b"D"
                )
                tables.append(section.append_column("discard", pa.array(discard)))
            if not include_supplements:
                break
    return pa.concat_tables(tables, promote_options="permissive") if tables else None
