from datetime import date
from pathlib import Path

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.tire_etl import extract
from motorsports_data_notebook.tire_etl.archive import (
    _same_values,
    _supplement,
    recording_id,
    telemetry_root,
    update_import,
)
from motorsports_data_notebook.tire_etl.aggregates import channel_series
from motorsports_data_notebook.tire_etl.dataset import load_manifest, upsert_session
from motorsports_data_notebook.tire_etl.extract import ExtractResult, build_session_timeseries
from motorsports_data_notebook.tire_etl.layouts import detect_layout
from tests.tire_etl.test_extract import _FakeLogFile


def test_supplement_preserves_native_clock_and_nonfinite_samples() -> None:
    log = _FakeLogFile(
        {
            "GPS Speed": ([1, 2, 3, 3, 4, 5], [1, 2, float("nan"), 3, 4, float("inf")]),
            "TPMS_Press_LF": ([0, 2, 4, 6], [210, 220, 230, 240]),
        },
        [(1, 2, 5)],
    )
    names = {"gps_speed": "GPS Speed", "tpms_press_fl": "TPMS_Press_LF"}
    base, _ = build_session_timeseries(
        log,
        names,
        session_id="session",
        lap_nums=[1],
        lap_starts_ms=[2],
        lap_ends_ms=[5],
        stint_ids=[1],
    )
    supplement = _supplement(log, names, "session", base)
    for name, times, values in [
        ("speed_ms", [1, 2, 3, 3, 4, 5], [1, 2, np.nan, 3, 4, np.inf]),
        ("tpms_press_fl_bar", [0, 2, 4, 6], [2.1, 2.2, 2.3, 2.4]),
    ]:
        inside = channel_series(base, name, "t_session_s")
        outside = channel_series(supplement, name, "t_session_s")
        t = np.concatenate([inside[0], outside[0]]) * 1000
        v = np.concatenate([inside[1], outside[1]])
        order = np.argsort(t, kind="stable")
        np.testing.assert_array_equal(t[order], times)
        np.testing.assert_allclose(v[order], values, equal_nan=True)


def test_reimport_updates_lap_index_and_keeps_both_files(tmp_path: Path) -> None:
    path = tmp_path / "2026-01-01" / "driver_car_track_a_0001.xrk"
    path.parent.mkdir()
    path.touch()
    dataset = tmp_path / "dataset"
    root = telemetry_root(dataset)
    sid = "2026-01-01_session"
    log = _FakeLogFile({"GPS Speed": ([0, 1, 2, 3, 4, 5], [10, 11, 12, 13, 14, 15])}, [(1, 2, 5)])
    names = {"gps_speed": "GPS Speed"}

    def extract(start: int) -> ExtractResult:
        log.laps = log.laps.set_column(1, "start_time", pa.array([start], pa.int64()))
        base, summary = build_session_timeseries(
            log,
            names,
            session_id=sid,
            lap_nums=[1],
            lap_starts_ms=[start],
            lap_ends_ms=[5],
            stint_ids=[1],
        )
        return ExtractResult(
            session_row=pa.table(
                {
                    "session_id": [sid],
                    "date": [date(2026, 1, 1)],
                    "xrk_path": [str(path)],
                    "xrk_mtime_ns": [0],
                    "file_size": [0],
                    "extractor_version": ["test"],
                    "n_laps": [1],
                    "car": ["car"],
                    "profile_name": ["default"],
                    "layout_id": ["track"],
                }
            ),
            laps_rows=pa.table(
                {"session_id": [sid], "lap_num": [1], "stint_id": [1], "lap_type": ["full"]}
            ),
            timeseries=base,
            status="ok",
            error_msg=None,
            timebases=summary,
            kinematics={},
            log=log,
        )

    def insert(start: int) -> None:
        result = extract(start)
        preserve = update_import(dataset, [path], result)
        upsert_session(dataset, result, preserve_samples=preserve)

    insert(2)
    base_path = dataset / "timeseries" / "2026-01" / f"{sid}.parquet"
    supplement = root / "supplements" / f"{sid}.parquet"
    original = [p.read_bytes() for p in (base_path, supplement)]
    insert(1)
    assert [p.read_bytes() for p in (base_path, supplement)] == original
    assert pq.read_table(root / "laps.parquet")["start_ms"].to_pylist() == [1]
    assert pq.read_table(root / "recordings.parquet")["recording_id"].to_pylist() == [
        recording_id(path)
    ]
    # A later decode losing a previously stored reading should fail
    # before either file or the indexes can be modified.
    log.channels["GPS Speed"] = log.channels["GPS Speed"].slice(0, 3)
    with pytest.raises(ValueError, match="stored timestamps"):
        insert(1)
    assert [p.read_bytes() for p in (base_path, supplement)] == original


@pytest.mark.parametrize("replacement, decoded", [(False, False), (True, False), (False, True)])
def test_failed_reimport_keeps_active_recording(tmp_path, monkeypatch, replacement, decoded):
    aim_root = tmp_path / "aim"
    path = aim_root / "2026-01-01" / "driver_car_tsukuba_a_0001.xrz"
    path.parent.mkdir(parents=True)
    path.touch()
    dataset = tmp_path / "dataset"
    log = _FakeLogFile(
        {"GPS Speed": ([0, 1000, 2000, 3000, 4000], [10, 11, 12, 13, 14])},
        [(1, 1000, 4000)],
    )
    log.metadata.update({"Log Date": "01/01/2026", "Log Time": "12:00:00"})
    det = detect_layout(log, declared_track_raw="tsukuba")

    def load(_):
        return log, det

    def fail(_):
        if decoded:
            incomplete = _FakeLogFile({}, [])
            incomplete.metadata = log.metadata.copy()
            return incomplete, det
        raise ValueError("incomplete recording")

    monkeypatch.setattr(extract, "load_and_correct_session", load)
    assert extract.run_extract(aim_root=aim_root, dataset_root=dataset)["extracted"] == 1
    original = {p: p.read_bytes() for p in dataset.rglob("*") if p.is_file()}
    imported_path = path.with_suffix(".xrk") if replacement else path
    imported_path.write_bytes(b"changed input")
    monkeypatch.setattr(extract, "load_and_correct_session", fail)
    counts = extract.run_extract(aim_root=aim_root, dataset_root=dataset)
    assert counts["errors"] == 1 and counts["superseded"] == 0
    assert {p: p.read_bytes() for p in dataset.rglob("*") if p.is_file()} == original

    # Retry the changed file automatically after the decoder can load it.
    monkeypatch.setattr(extract, "load_and_correct_session", load)
    counts = extract.run_extract(aim_root=aim_root, dataset_root=dataset)
    assert counts["extracted"] == 1 and counts["superseded"] == int(replacement)
    assert set(load_manifest(dataset)) == {str(imported_path)}
    assert all(
        p.read_bytes() == data
        for p, data in original.items()
        if p.parent.name in ("2026-01", "supplements")
    )


def test_reimport_of_supplement_only_session_allows_next_wallclock_group(tmp_path, monkeypatch):
    aim_root = tmp_path / "aim"
    paths = [aim_root / "2026-01-01" / f"driver_car_tsukuba_a_{i:04d}.xrk" for i in (1, 2)]
    paths[0].parent.mkdir(parents=True)
    logs = {}
    for path, clock, laps in zip(paths, ("12:00:00", "12:10:00"), ([], [(1, 1000, 4000)])):
        path.touch()
        log = _FakeLogFile({"GPS Speed": ([0, 1000, 2000, 3000, 4000], [10, 11, 12, 13, 14])}, laps)
        log.metadata.update({"Log Date": "01/01/2026", "Log Time": clock})
        logs[path] = log, detect_layout(log, declared_track_raw="tsukuba")
    monkeypatch.setattr(extract, "load_and_correct_session", logs.__getitem__)
    dataset = tmp_path / "dataset"
    counts = extract.run_extract(aim_root=aim_root, dataset_root=dataset)
    assert counts["errors"] == 1 and counts["extracted"] == 1
    original_manifest = load_manifest(dataset)
    original = {
        p: p.read_bytes()
        for p in dataset.rglob("*.parquet")
        if p.parent.name in ("2026-01", "supplements")
    }
    assert original_manifest[str(paths[0])]["n_samples"] == 0
    assert original_manifest[str(paths[0])]["status"] == "error"
    assert original_manifest[str(paths[1])]["status"] == "partial"

    for path in paths:
        path.write_bytes(b"rewritten input")
    counts = extract.run_extract(aim_root=aim_root, dataset_root=dataset, force=True)
    assert counts["errors"] == 1 and counts["extracted"] == 1
    manifest = load_manifest(dataset)
    for path in paths:
        assert manifest[str(path)]["session_id"] == original_manifest[str(path)]["session_id"]
        assert manifest[str(path)]["file_size"] == path.stat().st_size
    assert all(p.read_bytes() == data for p, data in original.items())


def test_decoder_gps_negative_zero_can_become_nan() -> None:
    current = np.array([np.nan, np.nan, np.nan, np.nan])
    stored = np.array([-0.0, 0.0, -0.1, np.inf])
    np.testing.assert_array_equal(
        _same_values("gps_lat_g", current, stored), [True, False, False, True]
    )
    np.testing.assert_array_equal(
        _same_values("gps_yaw_rate_dps", current, stored), [True, False, False, True]
    )
    np.testing.assert_array_equal(
        _same_values("long_g", current, stored), [False, False, False, True]
    )
