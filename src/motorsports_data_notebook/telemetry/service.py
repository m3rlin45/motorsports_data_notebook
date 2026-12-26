"""Read the telemetry service's streamed result through an authenticated caller."""

from __future__ import annotations

from collections import defaultdict
from contextlib import closing
from dataclasses import dataclass
from functools import partial
from http.client import HTTPSConnection, HTTPException
from decimal import Decimal
import json
from typing import Callable, Iterable
from urllib.parse import urlsplit

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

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
    return pa.array(cells, pa.string()).cast(TYPES.get(name, BQ_TYPES.get(typ, pa.string())))


@dataclass
class Selection:
    post: Post
    revision: str | None = None

    def query(self, relation, sessions=None):
        lines = iter(self.post(dict(relation=relation, sessions=sessions)))
        header = json.loads(next(lines, "{}"))
        revision = header.get("revision")
        if not revision or (self.revision is not None and self.revision != revision):
            raise ValueError("Telemetry selection has changed, reopen the reader")
        self.revision = revision
        columns = header["columns"]
        rows: list[list] = []
        for line in lines:
            row = json.loads(line)
            if row == {"complete": True}:
                types = header.get("types", [None] * len(columns))
                return pa.table(
                    {
                        name: _column(name, typ, [r[i] for r in rows])
                        for i, (name, typ) in enumerate(zip(columns, types, strict=True))
                    }
                )
            rows.append(row)
        raise ValueError("Incomplete telemetry response")

    def files(self, sessions):
        for batch in _batches(sessions):
            manifest = self.query("files", batch)
            for row in manifest.to_pylist():
                yield row["recording_id"], download(row["url"])


def _batches(sessions):
    ids = sorted(sessions)
    for start in range(0, len(ids), 64):
        yield ids[start : start + 64]


def download(url):
    # Use a fresh connection with no cookies, proxy, auth, redirects or URL logs.
    target = urlsplit(url)
    if target.scheme != "https" or target.netloc != "storage.googleapis.com" or target.fragment:
        raise ValueError("Unexpected telemetry storage endpoint")
    try:
        with closing(HTTPSConnection("storage.googleapis.com", timeout=120)) as conn:
            conn.request("GET", target.path + "?" + target.query)
            response = conn.getresponse()
            if response.status == 200:
                limit = 512 * 1024 * 1024
                data = response.read(limit + 1)
                if len(data) <= limit and response.length in (None, 0):
                    return pa.BufferReader(data)
    except (OSError, HTTPException, ValueError):
        # The object signature is a bearer credential.
        pass
    raise ValueError("Telemetry file unavailable, reopen the reader")


# Bind fixed reports without executing any of them during SQL planning.
def _fields(columns, typ=None):
    return dict.fromkeys(columns.split(), typ or pa.string())


STINT = _fields("session_id stint_uuid")
LAP = {**STINT, "lap_num": pa.int32()}
ENGINEERING = {
    **STINT,
    **_fields("field_key field_position reading units source group_id phase"),
    "measured_at": pa.timestamp("us", tz="UTC"),
}
REPORTS = {
    "stints": {
        **STINT,
        **_fields("pit_out_utc pit_in_utc"),
        **_fields("pit_out_ms pit_in_ms", pa.int64()),
    },
    "pit_events": {**STINT, **_fields("event_type utc"), "t_session_ms": pa.int64()},
    "crossings": {**LAP, "t_session_ms": pa.int64()},
    "setups": {**STINT, **_fields("setup_version_id field_key field_position target units")},
    "measurements": {**ENGINEERING, "reading": pa.decimal128(38, 18), "reading_id": pa.string()},
    "conditions": ENGINEERING,
    "lap_figures": {
        **LAP,
        "lap_ms": pa.int64(),
        "speed_count": pa.int64(),
        "motion_status": pa.string(),
        **_fields(
            "speed_min_ms speed_max_ms speed_mean_ms speed_kmh_mean speed_kmh_max speed_kmh_first "
            "brake_mean brake_max throttle_mean on_track_s moving_s distance_m lat_g_peak long_g_peak_brake "
            "heat_proxy heat_proxy_fl heat_proxy_fr heat_proxy_rl heat_proxy_rr",
            pa.float64(),
        ),
    },
    "corner_figures": {
        **LAP,
        "corner": pa.string(),
        **_fields(
            "press_start press_end press_min press_max press_mean press_rise_bar_per_min press_first_valid_s "
            "temp_start temp_end temp_min temp_max temp_mean temp_first_valid_s surf_min surf_max surf_mean",
            pa.float64(),
        ),
    },
}
NATIVE = pa.schema(
    {
        **STINT,
        **_fields("recording_id channel"),
        **_fields("ord tick_ms i", pa.int64()),
        "f": pa.float64(),
    }
)


def _files(reader, wanted=None):
    # Only a whole recording lacks identity columns. Scoped exports carry
    # these themselves and can include several recordings and sessions.
    windows = defaultdict(list)
    for row in reader.recordings.to_pylist():
        windows[row["recording_id"]].append(row)
    filters = None
    if wanted is not None:
        catalog = reader.catalog
        raw = catalog.filter(
            pc.is_in(catalog["key"], value_set=pa.array(sorted(wanted), pa.string()))
        )
        names = raw["channel"].unique().to_pylist()
        if not names:
            return
        filters = [("channel", "in", names)]
    for rid, source in reader._service.files(reader._sessions):
        table = pq.read_table(source, filters=filters)
        if rid is not None and len(windows[rid]) != 1:
            raise ValueError("Unexpected whole telemetry recording")
        rows = (
            windows[rid]
            if rid is not None
            else (row for key in table["recording_id"].unique().to_pylist() for row in windows[key])
        )
        for row in rows:
            part = table
            if rid is None:
                for col in ("session_id", "stint_uuid", "recording_id"):
                    part = part.filter(pc.equal(part[col], row[col]))
            visible = pc.and_(
                pc.greater_equal(part["tick_ms"], row["low"]), pc.less(part["tick_ms"], row["high"])
            )
            if len(part):
                yield row, part.filter(visible)


def samples(reader, wanted):
    # Frame and pin callers need just the requested native channels. Prune
    # row groups before decoding, then merge ties across recording transfers.
    blocks: dict[str, list] = {sid: [] for sid in reader._sessions}
    groups: dict[tuple[str, str], list] = defaultdict(list)
    bindings = defaultdict(list)
    for row in reader.catalog.to_pylist():
        if row["key"] in wanted:
            bindings[row["session_id"], row["recording_id"]].append(row)
    for window, part in _files(reader, wanted):
        sid = window["session_id"]
        rid = window["recording_id"]
        offset = window["offset_ms"]
        for binding in bindings[sid, rid]:
            channel = part.filter(pc.equal(part["channel"], binding["channel"]))
            if not len(channel):
                continue
            v = pc.coalesce(channel["f"], channel["i"].cast(pa.float64(), safe=False))
            value = pc.add(pc.multiply(v, binding["factor"]), binding["bias"])
            groups[sid, binding["key"]].append(
                pa.table(
                    dict(
                        t_ms=pc.add(channel["tick_ms"], offset).cast(pa.float64()),
                        value=pc.if_else(pc.is_finite(value), value, None),
                        offset=pa.repeat(offset, len(channel)),
                        ord=channel["ord"],
                        recording=pa.repeat(rid, len(channel)),
                    )
                )
            )
    for (sid, name), pieces in groups.items():
        series = pa.concat_tables(pieces)
        keys = [(key, "ascending") for key in ("offset", "recording", "ord")]
        blocks[sid].append((name, series.sort_by(keys).select(["t_ms", "value"])))
    return blocks


def _report(reader, name, schema):
    if not reader._sessions:
        return
    batches = (
        _batches(reader._sessions)
        if name in ("lap_figures", "corner_figures")
        else [sorted(reader._sessions)]
    )
    for batch in batches:
        table = reader._service.query(name, batch)
        yield from table.select(schema.names).cast(schema).to_batches()


def _native(reader):
    for window, part in _files(reader):
        for col in ("session_id", "stint_uuid", "recording_id"):
            if col not in part.column_names:
                part = part.append_column(
                    col, pa.repeat(pa.scalar(window[col], pa.string()), len(part))
                )
        yield from part.select(NATIVE.names).cast(NATIVE).to_batches()


def register(con, reader, scans):
    from .relations import _Relation
    from .surveys import FIELDS

    for name, fields in {"circuits": FIELDS, **REPORTS}.items():
        schema = pa.schema(fields)
        con.register(name, _Relation(schema, scans, name, partial(_report, reader, name, schema)))
    con.register("native_rows", _Relation(NATIVE, scans, "native_rows", partial(_native, reader)))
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
