"""Replay #437 with Rust output and a BigQuery interval fixture, offline samples.

    uv run --extra tire-etl python tests/tire_etl/replay_telemetry.py PARQUET_DIR --staging-project PROJECT

PARQUET_DIR contains RECORDING_ID/{samples,laps}.parquet from cloud-parser decode SAMPLES LAPS
on each original in the README selection. Use tire_etl.archive.recording_id on
the original path to name each directory. With an authenticated staging bq CLI
the script runs both the interval query and the exact #437 SELECT on inline data.
Alternatively supply --laps FILE, a JSON array of those SELECT * FROM laps rows
with M0 session IDs and numeric lap_num, stint_id, start_ms and end_ms fields.

This is a migration comparison. Use M0 IDs and recording offsets (even when a
new GPS origin disagrees), full recording visibility and the service's native aliases.
M0 computes its sensor decisions on demand from the requested motion channels.
Only the two fixture queries run remotely. The sample fixture emulates the server's
packed telemetry response. Elapsed time includes encoding the sample rows.
"""

import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import re
import resource
import subprocess
import time

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from motorsports_data_notebook.telemetry import SIM, Telemetry

ROOT = Path(__file__).resolve().parents[2]
QUERY = """SELECT session_id, lap_num FROM laps
WHERE car = 'KK-SII' AND layout_id = 'tsukuba_2000' AND lap_type = 'full'
ORDER BY session_id, lap_num"""
CHANNELS = [
    "speed_ms",
    "brake_bar",
    "rear_brake_bar",
    "throttle_pct",
    "steer_deg",
    "engine_rpm",
    "long_g",
]


def recording(root):
    source = pq.ParquetFile(root / "samples.parquet")
    facts = json.loads(source.read_row_group(0, columns=["facts"])["facts"][0].as_py())
    laps = pq.ParquetFile(root / "laps.parquet")
    tags = laps.metadata.metadata
    assert tags[b"inferno.version"] == b"1"
    assert tags[b"inferno.fingerprint"].decode() == facts["fingerprint"]
    native = json.loads((ROOT / "cloud/Worker/Native.json").read_text())
    layouts = {row["name"]: row["layout"] for row in native["layouts"]}
    name = re.sub("[^a-z0-9]", "", facts["declared"]["venue"].lower())
    facts["layout_id"] = layouts.get(name)
    facts["intervals"] = laps.read().to_pylist()
    names = {row["name"]: row["canonical"] for row in native["channels"]}
    aliases = {c["name"]: names[c["name"]] for c in facts["channels"] if c["name"] in names}
    counts = Counter(aliases.values())
    facts["bindings"] = {
        k: v
        for k, v in aliases.items()
        if counts[v] == 1 and facts["decoder"].startswith("libxrk ")
    }
    return facts


def scoped_query(project, recordings, facts, query):
    source = (ROOT / "cloud/Service/Telemetry.cs").read_text()
    scope = source.split('Scope = """')[1].split('"""')[0].strip().removeprefix("WITH ")
    scope = scope.replace("`{team}.structure`", "fixture")
    assert "{team}" not in scope
    windows, files = [], []
    for i, r in enumerate(recordings):
        f = facts[r["recording_id"]]
        windows.append(
            dict(
                session=r["session_id"],
                recording=str(i),
                stint=str(i),
                car=r["car"],
                vehicle="fixture",
                shift=r["offset_ms"],
                first=-1000000,
                stop=100000000,
            )
        )
        files.append(dict(id=str(i), layout=f["layout_id"], intervals=f["intervals"]))
    sql = """WITH fixture AS (
        SELECT STRING(r.id) AS recording_id, STRING(r.layout) AS layout_id,
        ARRAY(SELECT AS STRUCT INT64(l.ord) AS ord, INT64(l.session) AS session,
             INT64(l.num) AS num, STRING(l.kind) AS kind,
             INT64(l.start_ms) AS start_ms, INT64(l.end_ms) AS end_ms
             FROM UNNEST(JSON_QUERY_ARRAY(r.intervals)) l) AS intervals,
        [STRUCT('speed' AS name, 'speed_ms' AS canonical, true AS interpolate, 'm/s' AS units, 'float64' AS type)] AS channels
        FROM UNNEST(JSON_QUERY_ARRAY(PARSE_JSON(@fixture))) r
    ), """ + scope + "\n" + query
    cmd = [
        "bq",
        f"--project_id={project}",
        "--location=asia-northeast1",
        "query",
        "--nouse_legacy_sql",
        "--maximum_bytes_billed=10000000",
        "--max_rows=1000",
        "--format=json",
    ]
    for k, v in dict(windows=windows, fixture=files).items():
        cmd.append(f"--parameter={k}:STRING:" + json.dumps(v, separators=(",", ":")))
    return json.loads(subprocess.check_output([*cmd, sql]))


def samples(root, recordings, facts, request):
    for sid in request["sessions"]:
        channels = defaultdict(list)
        for rec in sorted(
            (r for r in recordings if r["session_id"] == sid), key=lambda r: r["offset_ms"]
        ):
            rid = rec["recording_id"]
            mapping = facts[rid]["bindings"]
            source = pq.ParquetFile(root / rid / "samples.parquet")
            for i in range(source.num_row_groups):
                name = mapping.get(source.metadata.row_group(i).column(0).statistics.min)
                if name in request["channels"]:
                    table = source.read_row_group(i)
                    values = pc.coalesce(table["f"], pc.cast(table["i"], pa.float64()))
                    channels[name].append(
                        (table["tick_ms"].to_numpy() + rec["offset_ms"], values.to_numpy())
                    )
        for name, parts in channels.items():
            ticks, values = map(np.concatenate, zip(*parts))
            yield [sid, name, ticks.tolist(), values.tolist()]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("parquet", type=Path)
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--laps", type=Path)
    mode.add_argument("--staging-project")
    parser.add_argument(
        "--pin", type=Path, help="Write and verify an offline pin in this allocated job directory"
    )
    args = parser.parse_args()
    local = Telemetry.open()
    keys = local.sql(QUERY)
    local = local.only(keys["session_id"].to_pylist())
    records = local.recordings.to_pylist()
    facts = {r["recording_id"]: recording(args.parquet / r["recording_id"]) for r in records}
    if args.laps:
        laps = json.loads(args.laps.read_text())
        # A saved SQL response cannot stand in for laps absent from these logger files.
        native = {
            (
                r["session_id"],
                lap["kind"],
                r["offset_ms"] + lap["start_ms"],
                r["offset_ms"] + lap["end_ms"],
            )
            for r in records
            for lap in facts[r["recording_id"]]["intervals"]
        }
        assert all(
            (r["session_id"], r["lap_type"], r["start_ms"], r["end_ms"]) in native for r in laps
        )
    else:
        laps = scoped_query(
            args.staging_project, records, facts, "SELECT * FROM laps ORDER BY session_id, lap_num"
        )
        for row in laps:
            row["recording_id"] = records[int(row["recording_id"])]["recording_id"]
            row["stint_uuid"] = row["recording_id"]
            for key in ("lap_num", "stint_id", "start_ms", "end_ms"):
                row[key] = int(row[key])
    laps.sort(key=lambda r: (r["session_id"], r["lap_num"]))
    catalog: list[dict] = []
    verdicts = []
    for r in records:
        r.update(stint_uuid=r["recording_id"], low=-1000000, high=100000000, zero_utc="0")
        f = facts[r["recording_id"]]
        ids = {k: r[k] for k in ("session_id", "recording_id")}
        verdicts.append(dict(**ids, verdict=None, outside_windows=None))
        catalog.extend(
            dict(
                **ids,
                channel=c["name"],
                key=f["bindings"].get(c["name"]),
                interpolate=c["interpolate"],
                factor=1,
                bias=0,
                unit=c["units"],
                units=c["units"],
            )
            for c in f["channels"]
        )
    relations = {"recordings": records, "laps": laps, "verdicts": verdicts, "catalog": catalog}
    relations["circuits"] = local.circuits.to_pylist()
    requests = wire = 0

    def post(request):
        nonlocal requests, wire
        requests += 1
        name = request["relation"]
        header: dict[str, object] = {"revision": "fixture"}
        if name == "samples":
            header["columns"] = ["session_id", "channel", "t_session_ms", "readings"]
            data = samples(args.parquet, records, facts, request)
        elif name == "sql":
            assert request["sql"] == QUERY
            assert request["sessions"] == sorted({r["session_id"] for r in records})
            header.update(columns=["session_id", "lap_num"], types=["STRING", "INT64"])
            if args.laps:
                rows = [r for r in laps if r["lap_type"] == "full"]
            else:
                rows = scoped_query(args.staging_project, records, facts, request["sql"])
            data = ([r["session_id"], str(r["lap_num"])] for r in rows)
        else:
            rows = relations[name]
            header["columns"] = list(rows[0])
            data = ([None if x is None else str(x) for x in r.values()] for r in rows)
        yield json.dumps(header)
        for row in data:
            line = json.dumps(row, separators=(",", ":"))
            wire += len(line) + 1
            yield line
        yield '{"complete":true}'

    start = time.perf_counter()
    cloud = Telemetry(post=post)
    selected = cloud.sql(QUERY)
    assert len(keys) == 467 and selected.to_pylist() == keys.to_pylist()
    actual = cloud.using(SIM).frame(CHANNELS, selected, hz=20)
    print(
        f"{len(selected)} laps, {len(actual)} rows, {requests} requests, {wire} bytes, {time.perf_counter()-start:.2f}s, peak RSS {resource.getrusage(resource.RUSAGE_SELF).ru_maxrss} KiB (Linux)"
    )
    expected = local.using(SIM).frame(CHANNELS, keys, hz=20)
    assert len(actual) == 623427
    for name in ["session_id", "lap_num", "t_ms", *CHANNELS]:
        assert actual[name].is_null().equals(expected[name].is_null()), name
        np.testing.assert_array_equal(
            actual[name].to_numpy(), expected[name].to_numpy(), err_msg=name
        )
    print("Identical keys, times, validity masks and seven channels")
    if args.pin:
        train = cloud.only(selected["session_id"].to_pylist()).using(SIM)
        digest = train.pin(args.pin, CHANNELS)
        before = requests
        offline = Telemetry.pinned(args.pin, digest, corrections=SIM)
        assert offline.sql(QUERY).to_pylist() == keys.to_pylist()
        replay = offline.frame(CHANNELS, selected, hz=20)
        assert requests == before
        for name in ["session_id", "lap_num", "t_ms", *CHANNELS]:
            assert replay[name].is_null().equals(expected[name].is_null()), name
            np.testing.assert_array_equal(
                replay[name].to_numpy(), expected[name].to_numpy(), err_msg=name
            )
        print("Verified pinned replay with zero requests")


if __name__ == "__main__":
    main()
