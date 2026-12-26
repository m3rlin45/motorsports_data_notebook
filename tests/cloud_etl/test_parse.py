import json
from pathlib import Path
from types import SimpleNamespace
import zlib

from libxrk.base import ChannelMetadata, LogFile
import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.cloud_etl import parse as parser
from motorsports_data_notebook.cloud_etl.parse import main, parse
from motorsports_data_notebook.cloud_etl.structure import recording as restore_log, structure

SAMPLE = next((Path(__file__).parents[2] / "workspace_template" / "data").glob("*.xrz"))
START = 1_780_000_000_000 // parser.WEEK_MS * parser.WEEK_MS


def _facts(output: Path) -> dict:
    return pq.read_table(output / "0.recording.parquet").to_pylist()[0]


def _restore(output: Path) -> dict[str, pa.Table]:
    """The logged channels, from the two stored files alone."""
    rows = pq.read_table(output / "0.parquet")
    out = {}
    for channel in _facts(output)["channels"]:
        mine = rows.filter(pa.compute.equal(rows["channel"], channel["name"])).sort_by("ord")
        kind = pa.type_for_alias(channel["type"])
        value = mine["f"] if pa.types.is_floating(kind) else mine["i"]
        out[channel["name"]] = pa.table({"tick": mine["tick_ms"], "value": value.cast(kind)})
    return out


def _assert_same(restored: dict[str, pa.Table], log: LogFile) -> None:
    assert restored.keys() == log.channels.keys()
    for name, table in log.channels.items():
        stored = restored[name]
        assert stored["tick"].equals(table["timecodes"])
        assert stored["value"].type == table[name].type
        assert stored["value"].is_null().equals(table[name].is_null())
        a, b = (
            c.drop_null().to_numpy(zero_copy_only=False) for c in (stored["value"], table[name])
        )
        assert np.array_equal(a, b, equal_nan=a.dtype.kind == "f"), name
        assert a.dtype.kind != "f" or np.array_equal(np.signbit(a), np.signbit(b)), name


def _log(channels: dict[str, tuple[list, pa.Array]], **metadata) -> LogFile:
    tables = {}
    for name, (ticks, values) in channels.items():
        meta = ChannelMetadata(units="u", interpolate=True).to_field_metadata()
        fields = [pa.field("timecodes", pa.int64()), pa.field(name, values.type, metadata=meta)]
        tables[name] = pa.table([pa.array(ticks, pa.int64()), values], pa.schema(fields))
    laps = pa.table({"num": [0], "start_time": [0], "end_time": [50], "lap_type": ["full"]})
    return LogFile(channels=tables, laps=laps, metadata=metadata, file_name="")


def _parse_log(monkeypatch, tmp_path, log):
    monkeypatch.setattr(parser, "_decode", lambda data: ("aim", "test 1", log))
    return parse(b"", tmp_path)["recordings"][0]


def test_a_real_file_round_trips_and_its_typed_in_text_does_not_identify_it(tmp_path):
    from libxrk import aim_xrk

    assert main([str(SAMPLE), str(tmp_path / "a")]) == 0
    result = json.loads((tmp_path / "a" / "result.json").read_text())
    recording = result["recordings"][0]
    assert (result["status"], result["format"]) == ("parsed", "aim")
    assert recording["clock"]["source"] == "gps"
    _assert_same(_restore(tmp_path / "a"), aim_xrk(str(SAMPLE)))
    facts = _facts(tmp_path / "a")
    assert facts["t0_utc"].timestamp() * 1000 == recording["clock"]["t0_utc_ms"]
    assert [lap["num"] for lap in facts["laps"]] == aim_xrk(str(SAMPLE)).laps["num"].to_pylist()
    assert "intervals" not in facts
    facts = pq.read_table(tmp_path / "a" / "0.structure.parquet").to_pylist()[0]
    assert facts["fingerprint"] == recording["fingerprint"]
    assert facts["revision"] == 2
    assert facts["layout_id"] == "fuji_gp"
    assert facts["intervals"][:2] == [
        dict(num=0, kind="out", start_ms=0, end_ms=150454),
        dict(num=1, kind="full", start_ms=150454, end_ms=279602),
    ]
    assert json.loads(facts["verdict"])["ref_lap"] == 14
    assert json.loads(facts["outside_windows"])["window_s"] == 20
    assert dict(name="GPS Speed", canonical="speed_ms", family="gps") in facts["bindings"]
    # Neither file holds what a person typed in.
    assert recording["declared"]["vehicle"] not in str(facts)

    # The same outing as an XRK, with another vehicle typed in.
    inflated = zlib.decompressobj().decompress(SAMPLE.read_bytes())
    vehicle = recording["declared"]["vehicle"].encode()
    assert vehicle and vehicle in inflated
    other = parse(inflated.replace(vehicle, b"X" * len(vehicle)), tmp_path / "b")["recordings"][0]
    assert other["declared"]["vehicle"] != recording["declared"]["vehicle"]
    assert other["fingerprint"] == recording["fingerprint"]


def test_every_reading_survives_in_logged_order(monkeypatch, tmp_path):
    ticks = [0, 10, 10, 5, 2000]
    half = pa.array(np.array([-0.0, 1.5, np.nan, np.inf, 65504], np.float16))
    log = _log(
        {
            "half": (ticks, half),
            "single": (ticks, pa.array([0.1, None, 1e-40, -np.inf, 3.0], pa.float32())),
            "flags": (ticks, pa.array([2**32 - 1, 0, 1, 2, 3], pa.uint32())),
            "switch": (ticks, pa.array([True, False, None, True, True])),
            "silent": ([], pa.array([], pa.float64())),
        }
    )
    recording = _parse_log(monkeypatch, tmp_path, log)
    _assert_same(_restore(tmp_path), log)
    found = {c["name"]: c for c in _facts(tmp_path)["channels"]}
    assert [found["half"][k] for k in ("ties", "backward", "gaps")] == [1, 1, 1]
    assert (found["half"]["not_a_number"], found["single"]["invalid"]) == (1, 1)
    assert (found["half"]["units"], found["half"]["interpolate"]) == ("u", True)
    assert (found["silent"]["count"], recording["count"]) == (0, 20)

    log.channels["flags"] = log.channels["flags"].take(pa.array([1, 0, 2, 3, 4]))
    assert _parse_log(monkeypatch, tmp_path, log)["fingerprint"] != recording["fingerprint"]


def test_utc_comes_from_the_fixes_that_agree(monkeypatch, tmp_path):
    ticks = np.arange(0, 1000, 100)
    since = START + ticks + parser.LEAP_MS - parser.GPS_EPOCH_MS
    week, itow = np.divmod(since, parser.WEEK_MS)
    week[:3] -= 1

    def clock(fix):
        channels = {
            "GPS_Week": (ticks, pa.array(week.astype(np.float32))),
            "GPS_ITOW": (ticks, pa.array(itow.astype(np.float64))),
            "GPS_Fix": (ticks, pa.array(np.full(10, fix, np.float32))),
        }
        log = _log(channels, **{"Log Date": "05/28/2026", "Log Time": "09:00:00"})
        return _parse_log(monkeypatch, tmp_path, log)["clock"]

    assert clock(3)["t0_utc_ms"] == START
    assert (clock(3)["fixes"], clock(3)["fixes_rejected"]) == (7, 3)
    assert clock(0) == {
        "source": "logger_local",
        "t0_utc_ms": None,
        "Log Date": "05/28/2026",
        "Log Time": "09:00:00",
    }


@pytest.mark.parametrize(
    "data, reason",
    [
        (b"", "no_samples"),
        (b"hello", "no_samples"),
        (b"\x78\x9c" + b"a" * 99, "unreadable"),
        (b"\x02\0\0\0" + b"\0" * 500, "unreadable"),
    ],
)
def test_a_file_that_is_not_a_log_is_rejected(tmp_path, data, reason):
    assert parse(data, tmp_path) == {"status": "rejected", "reason": reason, "recordings": []}
    assert not list(tmp_path.iterdir())


def test_inflation_stops_at_the_limit():
    bomb = zlib.compress(b"\0" * 10_000_000)
    with pytest.raises(parser.Rejected, match="too_large"):
        parser._inflate(bomb, 1_000_000)


def test_two_parts_share_one_lap_sequence_and_preserve_the_gap(monkeypatch, tmp_path):
    log = _log(
        {"R_BRK": ([0, 5, 9], pa.array([0, 2, 1], pa.float32()))}, **{"Logger ID": "8401203"}
    )
    _parse_log(monkeypatch, tmp_path, log)
    facts = _facts(tmp_path)
    parts = [restore_log(tmp_path / "0.parquet", facts) for _ in range(2)]
    result = structure(parts, [0, 33257], vehicle="KK-SII")
    assert result["intervals"] == [
        dict(num=1, kind="full", start_ms=0, end_ms=50),
        dict(num=2, kind="full", start_ms=33257, end_ms=33307),
    ]
    assert dict(name="R_BRK", canonical="rear_brake_bar", family=None) in result["bindings"]


def test_no_motion_solution_still_preserves_the_samples(monkeypatch, tmp_path):
    def fail(*_):
        raise ValueError("broken trace")

    monkeypatch.setattr(parser, "structure", fail)
    _parse_log(monkeypatch, tmp_path, _log({"custom": ([0], pa.array([3]))}))
    assert pq.read_table(tmp_path / "0.structure.parquet")["verdict"].null_count == 1
    assert _restore(tmp_path)["custom"]["value"].to_pylist() == [3]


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
