import json
from datetime import date
from pathlib import Path

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq
import pytest
import yaml
from libxrk import ChannelMetadata

from motorsports_data_notebook.profiles import VehicleProfile
from motorsports_data_notebook.telemetry import RAW, Telemetry
from motorsports_data_notebook.tire_etl import added_channels, archive
from tests.tire_etl.test_extract import _FakeLogFile


def test_default_aim_root(monkeypatch) -> None:
    monkeypatch.delenv("AIM_ROOT", raising=False)
    monkeypatch.setattr(Path, "is_dir", lambda _: True)
    assert added_channels._default_aim_root() == added_channels.DEFAULT_AIM_ROOT
    monkeypatch.setenv("AIM_ROOT", "/another/aim/root")
    assert added_channels._default_aim_root() == Path("/another/aim/root")


def test_add_channels_from_the_existing_catalog(tmp_path: Path, monkeypatch) -> None:
    dataset = tmp_path / "dataset"
    root = archive.telemetry_root(dataset)
    root.mkdir(parents=True)
    path = tmp_path / "2026-01-01" / "driver_car_track_a_001.xrk"
    path.parent.mkdir()
    path.touch()
    rid = archive.recording_id(path)
    registry = archive.load_registry(root)
    registry_path = root / "channels.yaml"
    registry_path.write_text(yaml.safe_dump(registry))
    log = _FakeLogFile(
        {
            "GPS Speed": ([0, 1, 2, 3], [10, 11, 12, 13]),
            "Lambda": ([0, 1, 1, 3], [1.0, 0.95, np.nan, 0.98]),
            "Shock sensor": ([2, 4, 6], [1.5, 2.5, 3.5]),
            "Temperature": ([0, 10], [20.0, 25.0]),
        },
        [],
    )
    for name, units in [
        ("GPS Speed", "m/s"),
        ("Lambda", "lambda"),
        ("Shock sensor", "mm"),
        ("Temperature", "C"),
    ]:
        tbl = log.channels[name]
        field = tbl.schema.field(name).with_metadata(
            ChannelMetadata(units=units, interpolate=True).to_field_metadata()
        )
        log.channels[name] = tbl.set_column(1, field, tbl[name])

    session = {
        "session_id": "2026-01-01_session",
        "date": date(2026, 1, 1),
        "car": "car",
        "profile_name": "default",
        "layout_id": "test",
    }
    # Index the logs before introducing the new registry and profile entries.
    rows = archive.build_session(root, [path], log, session, pa.table({}), pa.table({}), {})
    archive.write_indexes(root, [rows])
    manifest = {
        "xrk_path": str(path),
        "file_size": 0,
        "session_id": session["session_id"],
        "date": "2026-01-01",
        "status": "ok",
    }
    (dataset / "MANIFEST.jsonl").write_text(json.dumps(manifest) + "\n")
    registry.update(
        {
            "lambda": {"key": "Lambda", "units": "lambda"},
            "shock_mm": {"key": "shock_fl", "units": "mm"},
            "temp_c": {"key": "Temperature", "units": "C"},
        }
    )
    registry_path.write_text(yaml.safe_dump(registry))
    names = {"gps_speed": "GPS Speed", "shock_fl": "Shock sensor"}
    monkeypatch.setattr(added_channels, "aim_xrk", lambda _: log)
    monkeypatch.setattr(added_channels, "session_channel_names", lambda *_: (names, "default", ""))
    monkeypatch.setattr(
        added_channels,
        "load_builtin_profiles",
        lambda: {"car": VehicleProfile("default", channel_names=names)},
    )
    monkeypatch.setattr(added_channels, "load_user_profiles", lambda: {})
    monkeypatch.setattr(archive, "session_channel_names", lambda *_, **kw: (names, "default", ""))

    original = {p: p.read_bytes() for p in root.rglob("*.parquet")}
    with pytest.raises(FileNotFoundError, match="just telemetry-add lambda"):
        Telemetry(dataset).using(RAW).samples(["lambda"])
    for name, native in [
        ("lambda", "Lambda"),
        ("shock_mm", "Shock sensor"),
        ("temp_c", "Temperature"),
    ]:
        assert added_channels.add_channel(name, tmp_path, dataset) == 1
        output = root / "channels" / name / f"{rid}.parquet"
        actual = pq.read_table(output)
        np.testing.assert_array_equal(
            actual["t_ms"].to_numpy(), log.channels[native]["timecodes"].to_numpy()
        )
        np.testing.assert_array_equal(
            actual["value"].to_numpy(), log.channels[native][native].to_numpy()
        )
        read = Telemetry(dataset).using(RAW).samples([name])
        np.testing.assert_array_equal(read["t_ms"].to_numpy(), actual["t_ms"].to_numpy())
        np.testing.assert_array_equal(read["value"].to_numpy(), actual["value"].to_numpy())
        mtime = output.stat().st_mtime_ns
        assert added_channels.add_channel(name, tmp_path, dataset) == 0
        assert output.stat().st_mtime_ns == mtime
    assert {p: p.read_bytes() for p in original} == original

    # A mismatch in the stored supplement or in a previously added channel
    # prevents an import from publishing any new channel files.
    registry["lambda_ratio"] = {"key": "Lambda", "units": "lambda"}
    registry_path.write_text(yaml.safe_dump(registry))
    before = {p: p.read_bytes() for p in root.rglob("*.parquet")}
    for signal, match in [
        ("GPS Speed", "supplement values changed"),
        ("Temperature", "readings changed"),
    ]:
        table = log.channels[signal]
        field = table.schema.field(signal)
        log.channels[signal] = table.set_column(
            1, field, pa.array(np.full(len(table), 100), type=field.type)
        )
        mismatch = (
            archive.SampleMismatchError
            if signal == "GPS Speed"
            else added_channels.ChannelMismatchError
        )
        with pytest.raises(mismatch, match=match):
            archive.build_session(root, [path], log, session, pa.table({}), pa.table({}), {})
        assert {p: p.read_bytes() for p in root.rglob("*.parquet")} == before
        log.channels[signal] = table
    del registry["lambda_ratio"]
    registry_path.write_text(yaml.safe_dump(registry))

    # The same registered channels are written on subsequent imports.
    new_path = path.with_stem("driver_car_track_a_002")
    new_session = dict(session, session_id="2026-01-01_new")
    archive.build_session(root, [new_path], log, new_session, pa.table({}), pa.table({}), {})
    for name in ("lambda", "shock_mm", "temp_c"):
        assert (root / "channels" / name / f"{archive.recording_id(new_path)}.parquet").exists()

    registry["temp_c"]["units"] = "bar"
    registry_path.write_text(yaml.safe_dump(registry))
    with pytest.raises(ValueError, match="temp_c.*bar.*C"):
        added_channels.add_channel("temp_c", tmp_path, dataset)
    with pytest.raises(ValueError, match="temp_c.*bar.*C"):
        Telemetry(dataset).using(RAW).samples(["temp_c"])
