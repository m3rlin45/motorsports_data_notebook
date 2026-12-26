"""Read the telemetry service's streamed result through an authenticated caller."""

from __future__ import annotations

from collections import defaultdict
from dataclasses import dataclass
import json
from typing import Callable, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc

from ..tire_etl.kinematics import KINEMATICS_COLUMNS
from .corrections import assign_laps, concat, samples_for

Post = Callable[[dict], Iterable[str]]
TYPES = {
    "lap_num": pa.int32(),
    "stint_id": pa.int32(),
    "start_ms": pa.int64(),
    "end_ms": pa.int64(),
    "offset_ms": pa.int64(),
    "interpolate": pa.bool_(),
}


@dataclass
class Selection:
    post: Post
    revision: str | None = None

    def query(self, sql, sessions=None, channels=None):
        lines = iter(self.post(dict(sql=sql, sessions=sessions, channels=channels)))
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
                return pa.table(
                    {
                        name: pa.array([r[i] for r in rows], pa.string()).cast(
                            TYPES.get(name, pa.string())
                        )
                        for i, name in enumerate(columns)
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
    from ..cloud_etl.structure import session_verdicts

    base = assign_laps(
        base.append_column("t_ms", pc.round(pc.multiply(base["t_session_s"], 1000))), laps
    )
    return session_verdicts(base, outside if outside is not None else base.slice(0, 0), laps)
