"""Query-time relations for archive and offline telemetry selections."""

from __future__ import annotations

from contextlib import ExitStack
from dataclasses import asdict, dataclass
from math import isfinite
from threading import Lock
from typing import TYPE_CHECKING, Callable
from functools import partial

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc

from ..tire_etl.aggregates import CORNERS, compute_corner_aggregates, compute_lap_dynamics
from ..tire_etl.kinematics import KinematicsVerdict, session_kinematics
from . import service, surveys
from .corrections import RAW, assign_laps

if TYPE_CHECKING:
    from .reader import Telemetry


def _native(reader, sid, names, motion):
    laps = reader._rows(reader._laps, sid)
    if reader._pin is None:
        base, _, imu, _ = reader._local_parts(sid, names, motion, False)
        return base, imu, reader._verdict(sid)[0]
    blocks = reader._pin.blocks[sid]
    base, _, imu, outside = service.parts(sid, blocks, names, motion, laps, reader.registry)
    verdicts = (
        service.verdicts(reader._rows(reader._verdicts, sid), imu, outside, laps)
        if motion
        else ({}, {})
    )
    return base, imu, verdicts[0]


def _figures(reader, sid, corners):
    laps = reader._rows(reader._laps, sid)
    if not len(laps):
        return
    names = {k for k, v in reader.registry.items() if v.get("family")}
    if corners:
        names = {k for k in names if k.startswith(("tpms_", "surf_temp_"))}
    raw, imu, verdict = _native(reader, sid, names, not corners)
    # Keep duplicate ticks and null padding distinct. Aggregate kernels read each
    # channel on its own clock. All channels contribute to elapsed time.
    ticks = assign_laps(raw, laps, inside=True)
    cols = {"t_lap_s": ticks["t_lap_s"], "lap_num": ticks["lap_num"]}
    needed = (
        ticks["channel"].unique().to_pylist()
        if corners
        else ("speed_ms", "brake_bar", "throttle_pct", "distance_m")
    )
    for name in needed:
        cols[name] = pc.if_else(pc.equal(ticks["channel"], name), ticks["value"], None)
    ts = pa.table(cols)
    kin = None
    if imu is not None and not corners:
        native = assign_laps(
            imu.append_column("t_ms", pc.round(pc.multiply(imu["t_session_s"], 1000), 9)),
            laps,
            inside=True,
        )
        kin = session_kinematics(native, KinematicsVerdict.from_json(verdict))
    for lap in laps.to_pylist():
        num = lap["lap_num"]
        row = dict(session_id=sid, lap_num=num, stint_uuid=lap.get("stint_uuid"))
        data = ts.filter(pc.equal(ts["lap_num"], num))
        if corners:
            for corner in CORNERS:
                yield dict(row, corner=corner, **asdict(compute_corner_aggregates(data, corner)))
            continue
        aligned = kin.filter(pc.equal(kin["lap_num"], num)) if kin is not None else None
        stats = compute_lap_dynamics(data, aligned)
        speed = data["speed_ms"].to_numpy()
        valid = speed[np.isfinite(speed)]
        status = "valid" if np.isfinite(stats["heat_proxy"]) else "missing"
        if aligned is not None and pc.any(pc.equal(aligned["lat_source"], "discard")).as_py():
            status = "discard"
        if status != "valid":
            stats["lat_g_peak"] = stats["long_g_peak_brake"] = float("nan")
        yield dict(
            row,
            lap_ms=lap["end_ms"] - lap["start_ms"],
            speed_count=len(valid),
            speed_min_ms=float(valid.min()) if len(valid) else None,
            speed_max_ms=float(valid.max()) if len(valid) else None,
            speed_mean_ms=float(valid.mean()) if len(valid) else None,
            motion_status=status,
            **stats,
        )


def _samples(reader, sid):
    # Local wide files and pins retain canonical readings. Recording and
    # recording-relative clocks are recoverable only if the source is unambiguous.
    channels = [
        k
        for k, v in reader.registry.items()
        if v.get("family") or reader._pin or (reader.root / "channels" / k).is_dir()
    ]
    raw = reader.using(RAW)
    rows = reader._rows(reader._recordings, sid)
    source = rows.to_pylist()[0] if len(rows) == 1 else {}
    # M0 stacks transfers by channel. Merge each channel's base and
    # supplemental clocks before assigning ordinals, retaining duplicate order.
    groups: dict[str, list] = {}
    for batch in raw._samples(sid, channels, True).to_batches():
        name = batch.column("channel")[0].as_py()
        groups.setdefault(name, []).append(batch)
    for k, pieces in groups.items():
        series = pa.Table.from_batches(pieces).sort_by("t_ms")
        sub = assign_laps(series, reader._rows(reader._laps, sid))
        unit = reader.registry[k].get("units")
        t = sub["t_ms"]
        bad = pc.invert(pc.is_finite(sub["value"]))
        yield pa.table(
            dict(
                session_id=sub["session_id"],
                stint_uuid=pa.nulls(len(t), pa.string()),
                channel=sub["channel"],
                t_session_ms=t,
                lap_num=sub["lap_num"],
                recording_id=pa.repeat(pa.scalar(source.get("recording_id"), pa.string()), len(t)),
                tick_ms=(
                    pc.subtract(t, source["offset_ms"])
                    if source.get("offset_ms") is not None
                    else pa.nulls(len(t), pa.float64())
                ),
                ord=np.arange(len(t), dtype=np.int64),
                unit=pa.repeat(pa.scalar(unit, pa.string()), len(t)),
                invalid=bad,
                value=pc.if_else(bad, None, sub["value"]),
            )
        )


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


def _tables(reader, name, schema):
    for sid in sorted(reader._sessions):
        if name == "samples":
            yield from _samples(reader, sid)
        else:
            rows = [
                {k: None if isinstance(v, float) and not isfinite(v) else v for k, v in row.items()}
                for row in _figures(reader, sid, name == "corner_figures")
            ]
            yield pa.Table.from_pylist(rows, schema=schema)


def register(con, reader, scans):
    if isinstance(reader._service, service.Selection):
        _register_service(con, reader, scans)
        return
    # SQL binding needs relation schemas. Do not touch telemetry until DuckDB
    # scans the view. A LIMIT or a second reference gets its own cursor.
    uuid = (
        "stint_uuid" if "stint_uuid" in reader.laps.column_names else "NULL::VARCHAR AS stint_uuid"
    )
    con.execute(
        f"""CREATE VIEW crossings AS SELECT session_id,{uuid},lap_num,start_ms AS t_session_ms
                       FROM laps WHERE lap_type IN ('full','in')"""
    )
    samples = dict(
        LAP,
        channel=pa.string(),
        t_session_ms=pa.float64(),
        recording_id=pa.string(),
        tick_ms=pa.float64(),
        ord=pa.int64(),
        unit=pa.string(),
        invalid=pa.bool_(),
        value=pa.float64(),
    )
    for name, fields in {"samples": samples, **FIGURES}.items():
        con.register(name, _Relation(pa.schema(fields), scans, name, partial(_tables, reader)))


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
