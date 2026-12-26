import io
import json
from types import SimpleNamespace

import numpy as np
import pyarrow as pa

from motorsports_data_notebook.cloud_etl import structure as parser


def test_two_parts_share_one_lap_sequence_and_preserve_the_gap():
    facts = dict(
        channels=[dict(name="R_BRK", type="float", units="bar")],
        laps=[dict(num=0, kind="full", start_ms=0, end_ms=50)],
        device_serial="8401203",
        clock='{"source":"logger_local"}',
        duration_ms=50,
    )
    block = pa.record_batch(
        dict(
            channel=["R_BRK"] * 3,
            ord=[0, 1, 2],
            tick_ms=[0, 5, 9],
            f=[0.0, 2.0, 1.0],
            i=pa.nulls(3, pa.int64()),
        )
    )
    data = io.BytesIO()
    with pa.ipc.new_stream(data, block.schema) as writer:
        writer.write_batch(block)
    parts = [parser.recording(io.BytesIO(data.getvalue()), facts) for _ in range(2)]
    assert parts[0].channels["R_BRK"]["R_BRK"].to_pylist() == [0, 2, 1]
    assert (
        parser.analyze(io.BytesIO((json.dumps(facts) + "\n").encode() + data.getvalue()))[
            "periods"
        ][0]["proof"]
        == 0
    )
    result = parser.structure(parts, [0, 33257], vehicle="KK-SII")
    assert result["intervals"] == [
        dict(num=1, kind="full", start_ms=0, end_ms=50),
        dict(num=2, kind="full", start_ms=33257, end_ms=33307),
    ]
    assert dict(name="R_BRK", canonical="rear_brake_bar", family=None) in result["bindings"]


def test_periods_require_both_slow_edges_and_reliable_clock():
    schema = pa.schema(
        [
            ("timecodes", pa.int64()),
            pa.field("GPS Speed", pa.float64(), metadata={b"units": b"m/s"}),
        ]
    )
    speed = pa.Table.from_arrays(
        [pa.array(np.arange(12) * 1000), pa.array([1.0, 20.0, 30.0, 21.0, 7.0, 1.0] * 2)],
        schema=schema,
    )
    log = SimpleNamespace(channels={"GPS Speed": speed})
    derived = {
        "layout_id": "verified",
        "intervals": [
            dict(kind=kind, start_ms=i * 2000, end_ms=(i + 1) * 2000)
            for i, kind in enumerate(["out", "full", "in"] * 2)
        ],
    }
    clock = dict(source="gps", fixes=5, fixes_rejected=0, spread_ms=42)
    assert parser._periods(log, derived, clock, 11999) == [
        dict(start_ms=0, limit_ms=6000, proof=15),
        dict(start_ms=6000, limit_ms=12000, proof=15),
    ]
    assert parser._periods(log, derived, dict(clock, fixes_rejected=1), 11999)[0]["proof"] == 0
    assert parser._periods(log, derived, clock, 11200)[1]["proof"] == 13
    assert (
        parser._periods(log, dict(derived, intervals=derived["intervals"][1:]), clock, 11999)[0][
            "proof"
        ]
        == 14
    )
