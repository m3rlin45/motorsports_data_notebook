"""Query-time relations for archive and offline telemetry selections."""

from __future__ import annotations

from contextlib import ExitStack
from dataclasses import asdict, dataclass
from threading import Lock
from typing import Callable
from functools import partial

import pyarrow as pa

from ..tire_etl.aggregates import CORNERS, compute_corner_aggregates, compute_lap_dynamics
from . import service, surveys


@dataclass
class _Relation:
    """DuckDB binds the schema and opens an independent stream for each scan."""

    schema: pa.Schema
    scans: ExitStack
    name: str
    tables: Callable

    def _batches(self):
        for table in self.tables(self.name, self.schema):
            yield from table.select(self.schema.names).cast(self.schema).to_batches()

    def __arrow_c_stream__(self, requested_schema=None):
        batches = self._batches()
        lock = Lock()

        # A LIMIT can return while DuckDB still reads ahead on an Arrow worker.
        # Finish the active pull and close its iterator before Python tears down.
        @self.scans.callback
        def stop():
            with lock:
                batches.close()

        def read():
            while True:
                with lock:
                    batch = next(batches, None)
                if batch is None:
                    return
                yield batch

        stream = pa.RecordBatchReader.from_batches(self.schema, read())
        return stream.__arrow_c_stream__(requested_schema)


STINT = dict(session_id=pa.string(), stint_uuid=pa.string())
LAP = dict(STINT, lap_num=pa.int32())


def _figures_schema():
    empty = pa.table({})
    dynamics = compute_lap_dynamics(empty)
    dynamics.update(speed_min_ms=0.0, speed_max_ms=0.0, speed_mean_ms=0.0)
    lap = dict(
        LAP,
        lap_ms=pa.int64(),
        speed_count=pa.int64(),
        motion_status=pa.string(),
        **dict.fromkeys(dynamics, pa.float64()),
    )
    tire = asdict(compute_corner_aggregates(empty, CORNERS[0]))
    corner = dict(LAP, corner=pa.string(), **dict.fromkeys(tire, pa.float64()))
    return {"lap_figures": lap, "corner_figures": corner}


FIGURES = _figures_schema()


# Bind fixed reports without executing any of them during SQL planning.
def _fields(columns, typ=None):
    return dict.fromkeys(columns.split(), typ or pa.string())


def _register_service(con, reader, scans):
    engineering = {
        **STINT,
        **_fields("field_key field_position reading units source group_id phase"),
        "measured_at": pa.timestamp("us", tz="UTC"),
    }
    reports = {
        "circuits": surveys.FIELDS,
        "stints": {
            **STINT,
            **_fields("pit_out_utc pit_in_utc"),
            **_fields("pit_out_ms pit_in_ms", pa.int64()),
        },
        "pit_events": {**STINT, **_fields("event_type utc"), "t_session_ms": pa.int64()},
        "crossings": {**LAP, "t_session_ms": pa.int64()},
        "setups": {**STINT, **_fields("setup_version_id field_key field_position target units")},
        "measurements": {
            **engineering,
            "reading": pa.decimal128(38, 18),
            "reading_id": pa.string(),
        },
        "conditions": engineering,
        **FIGURES,
        "native_rows": {
            **STINT,
            **_fields("recording_id channel"),
            **_fields("ord tick_ms i", pa.int64()),
            "f": pa.float64(),
        },
    }

    for name, fields in reports.items():
        con.register(
            name, _Relation(pa.schema(fields), scans, name, partial(service.tables, reader))
        )
    con.execute("""
        CREATE VIEW samples_raw AS
        WITH ticks AS (
            SELECT n.*, n.tick_ms+r.offset_ms AS t_session_ms,
                r.zero_utc + n.tick_ms * INTERVAL '1 millisecond' AS utc,
                (f IS NULL AND i IS NULL) OR coalesce(NOT isfinite(f),false) AS invalid
            FROM native_rows n JOIN recordings r USING(session_id,recording_id,stint_uuid)
            WHERE n.tick_ms>=r.low AND n.tick_ms<r.high
        )
        SELECT t.*,l.lap_num,c.units FROM ticks t
        LEFT JOIN laps l ON t.session_id=l.session_id AND t.recording_id=l.recording_id
            AND t.stint_uuid=l.stint_uuid AND t.t_session_ms>=l.start_ms AND t.t_session_ms<l.end_ms
        LEFT JOIN (SELECT DISTINCT session_id,recording_id,channel,units FROM catalog) c
            ON t.session_id=c.session_id AND t.recording_id=c.recording_id AND t.channel=c.channel;
        CREATE VIEW samples AS
        SELECT t.* EXCLUDE(channel,f,i,units),t.channel AS raw_name,c.key AS channel,c.unit,
            IF(t.invalid,NULL,coalesce(t.f,t.i)*c.factor+c.bias) AS value
        FROM samples_raw t JOIN catalog c USING(session_id,recording_id,channel)
        WHERE c.key IS NOT NULL
    """)
