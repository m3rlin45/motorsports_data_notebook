"""Release identity, inventory change detection and private source linkage."""

from pathlib import Path

import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.tire_etl import inventory, release


def _file(path, digest, session_id=None, **kwargs):
    return {
        "path": path,
        "digest": digest,
        "source_id": inventory.stable_key("source", digest),
        "session_id": session_id,
        "channels": {"brake": {}},
        **kwargs,
    }


def test_refresh_tracks_move_change_arrival_missing_and_ambiguous():
    old = {
        "files": [
            _file("old", "a", "moved"),
            _file("same", "b", "changed"),
            _file("gone", "c", "missing"),
            _file("duplicate1", "d", "split"),
            _file("duplicate2", "d", "split"),
        ]
    }
    new = {
        "files": [
            _file("new", "a", "moved"),
            _file("same", "e", "changed"),
            _file("arrival", "f", "arrived"),
            _file("duplicate2", "d", "split"),
            _file("duplicate3", "d", "split"),
        ]
    }
    change = inventory.compare_snapshots(old, new)
    assert change["moved"] == [
        {"from": "old", "to": "new", "source_id": old["files"][0]["source_id"]}
    ]
    assert change["changed"] == ["same"]
    assert change["added"] == ["arrival", "duplicate3"]
    assert change["missing"] == ["duplicate1", "gone"]
    assert change["ambiguous"][0]["reason"] == "nonunique_digest"
    assert change["affected_sessions"] == ["arrived", "changed", "missing", "split"]
    assert change["affected_channels"] == ["brake"]


def test_mirror_must_be_present_and_stable(tmp_path, monkeypatch):
    with pytest.raises(RuntimeError, match="Mirror unavailable"):
        inventory._mirror_state(tmp_path)
    (tmp_path / ".backup-status").write_text("last_success=2026-12-20T18:12:47+00:00")
    day = tmp_path / "2026-12-20"
    day.mkdir()
    path = day / "recording.xrk"
    path.write_bytes(b"original")
    before = inventory._mirror_state(tmp_path)
    path.write_bytes(b"replacement")
    assert inventory._mirror_state(tmp_path) != before


def test_exact_clocks_detect_native_and_parquet_nan_disagreement(tmp_path):
    path = tmp_path / "stream.parquet"
    pq.write_table(
        pa.table(
            {
                "t_session_s": [0.0, 0.1, 0.2, 0.3],
                "brake_bar": [float("nan"), 2.0, 3.0, float("nan")],
            }
        ),
        path,
    )
    native = {"brake_bar": (np.array([0, 100, 200, 300]), np.array([1.0, np.nan, 3.0, np.nan]))}
    stats = inventory._compare_parquet(path, native, 0)["brake_bar"]
    assert stats["exact_clock_pairs"] == 4
    assert stats["native_finite_only"] == stats["parquet_finite_only"] == 1
    assert stats["both_invalid"] == stats["value_matches"] == 1


def test_effective_configuration_retains_unknowns_and_conflicts():
    history = [
        {"car": "car", "until": "2026-06-01", "value": "old"},
        {"car": "car", "from": "2026-06-01", "value": "new"},
        {"car": "other", "from": "2026-01-01", "value": "other"},
    ]
    assert release.effective_record(history, "2026-05-31", {"car": "car"})["value"] == "old"
    assert release.effective_record(history, "2026-06-01", {"car": "car"})["value"] == "new"
    assert (
        release.effective_record(history[1:], "2026-05-31", {"car": "car"})["status"] == "unknown"
    )
    history.append({"car": "car", "from": "2026-05-01", "value": "unknown replacement"})
    assert release.effective_record(history, "2026-05-31", {"car": "car"})["status"] == "conflict"


def test_case_variants_and_decoded_twins_do_not_create_sessions():
    a = _file(
        "d/REC.xrk",
        "one",
        "s",
        role="native",
        decoded_digest="same",
        manifest_path="d/REC.xrk",
        extraction_status="ok",
    )
    b = _file(
        "d/rec.xrk",
        "two",
        "s",
        role="native",
        decoded_digest="same",
        manifest_path="d/REC.xrk",
        extraction_status="ok",
    )
    twin = _file("d/rec.xrz", "three", role="native", decoded_digest="same")
    split = _file(
        "d/split.xrk",
        "four",
        "s",
        role="native",
        decoded_digest="next",
        manifest_path="d/split.xrk",
        extraction_status="ok",
    )
    raw_session = {
        "date": "2026-12-20",
        "car": "car",
        "layout_id": "fuji_gp",
        "track_canonical": "fuji",
        "status": "ok",
        "has_tpms": False,
        "n_laps": 2,
        "gyro_source": "imu",
        "accel_source": "imu",
        "xrk_paths": ["d/REC.xrk", "d/split.xrk"],
    }
    sessions = inventory._reconcile([a, b, twin, split], {"s": raw_session})
    assert len(sessions) == 1
    assert sessions[0]["manifest_path_count"] == 2
    assert len(sessions[0]["duplicate_groups"]) == 2
    assert twin["session_id"] == "s"
    assert twin["status"] == "alternate"
    assert a["status"] == b["status"] == "ambiguous"


def test_release_build_select_and_refresh(tmp_path, monkeypatch):
    import json
    from datetime import date, datetime, timezone
    from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader
    from motorsports_data_notebook.tire_model.compounds import load_compound_labels
    from motorsports_data_notebook.tire_model.lapsim.geometry import load_sessions, load_laps
    from motorsports_data_notebook.tire_model.warmup_table import _read_laps

    source = tmp_path / "dataset"
    for subdir in ("sessions", "laps", "timeseries"):
        (source / subdir).mkdir(parents=True)
    (source / "schema_version.txt").write_text("9\n")
    (source / "MANIFEST.jsonl").write_text("")
    (source / "tire_compounds.yaml").write_text(
        "sessions:\n  - session_id: s\n    compound: A052\n"
    )
    rows = [
        {
            "session_id": "s",
            "date": date(2026, 6, 2),
            "car": "Inferno 86",
            "car_declared": "Inferno 86",
            "session_start_utc": datetime(2026, 6, 2, tzinfo=timezone.utc),
            "profile_name": "profile",
            "track_canonical": "fuji",
            "layout_id": "fuji_gp",
            "track_resolution": "gps_override",
            "has_tpms": False,
            "has_surface_temp": False,
        }
    ]
    pq.write_table(pa.Table.from_pylist(rows), source / "sessions" / "month.parquet")
    pq.write_table(
        pa.table({"session_id": ["s"], "lap_num": [1], "stint_id": [1], "lap_type": ["full"]}),
        source / "laps" / "month.parquet",
    )
    series = pa.table(
        {
            "session_id": ["s", "s"],
            "timebase": ["gps", "gps"],
            "lap_num": [1, 1],
            "stint_id": [1, 1],
            "sample_idx": [0, 1],
            "t_session_s": [0.0, 0.1],
        }
    )
    pq.write_table(
        series.replace_schema_metadata({b"tire_etl.schema": b"9"}),
        source / "timeseries" / "s.parquet",
    )
    digest = inventory.file_digest(source / "sessions" / "month.parquet")
    snap = {
        "inventory_version": inventory.INVENTORY_VERSION,
        "media_full_digests": True,
        "decoder": {"libxrk": "fixture"},
        "dataset_reconciliation_pin": {"sessions/month.parquet": digest},
        "files": [_file("f.xrk", "a", "s")],
        "sessions": [{"session_id": "s", "session_key": "stable", "source_ids": ["source"]}],
    }
    snap["snapshot_id"] = inventory.stable_key("snapshot", snap)
    pin = tmp_path / "snapshot.json"
    pin.write_bytes(inventory.canonical_json(snap))
    releases = tmp_path / "releases"
    first = release.build_release(source, pin, releases)
    second = release.build_release(source, pin, releases)
    assert first.id == second.id
    assert first.manifest == second.manifest
    assert first.session_records["s"]["config"]["engine"]["value"] == "second engine"
    assert first.session_records["s"]["config"]["gear_set"]["status"] == "unknown"
    assert first.manifest["row_counts"]["samples"] == 2
    reader = TelemetryReader(first)
    assert reader.sessions().to_pylist() == rows
    laps, sessions = _read_laps(first.dataset_root)
    assert sessions.equals(load_sessions(first.dataset_root))
    assert laps.equals(load_laps(first.dataset_root))
    assert load_compound_labels(first.dataset_root).to_dict("records") == [
        {"session_id": "s", "compound": "A052", "source": "sidecar"}
    ]
    with pytest.raises(ValueError, match="layout.*disagrees"):
        reader.verify_layout("s", "fuji_short")
    # A dated history change creates a new release and an independent cache root.
    (source / "configuration_history.yaml").write_text(
        'periods:\n  - car: Inferno 86\n    field: tire_set\n    from: "2026-06-01"\n    value: new-set\n'
    )
    refreshed = release.build_release(source, pin, releases)
    assert refreshed.id != first.id
    assert refreshed.session_records["s"]["config"]["tire_set"]["value"] == "new-set"
    assert (
        release.open_release(releases, first.id).session_records["s"]["config"]["tire_set"][
            "status"
        ]
        == "unknown"
    )
    # A conflicting dated engine history may be inspected, but cannot be silently fitted.
    (source / "configuration_history.yaml").write_text(
        'periods:\n  - car: Inferno 86\n    field: engine\n    from: "2026-06-01"\n'
        "    value: unverified engine\n"
    )
    conflict = release.build_release(source, pin, releases)
    assert conflict.session_records["s"]["config"]["engine"]["status"] == "conflict"
    with pytest.raises(ValueError, match="engine history missing or conflicting"):
        TelemetryReader(conflict.dataset_root)
    (source / "configuration_history.yaml").unlink()
    configuration = release._configuration

    def incomplete_configuration(*args):
        records = configuration(*args)
        del records["s"]["tire_compound"]
        return records

    monkeypatch.setattr(release, "_configuration", incomplete_configuration)
    incomplete = release.build_release(source, pin, releases)
    with pytest.raises(ValueError, match="missing tire compound history"):
        TelemetryReader(incomplete.dataset_root)
    monkeypatch.setattr(release, "_configuration", configuration)
    original = release._code_files()
    monkeypatch.setattr(
        release,
        "_code_files",
        lambda: {k: v for k, v in original.items() if not k.endswith("/telemetry.py")},
    )
    old_code = release.build_release(source, pin, releases)
    assert release.open_release(releases, old_code.id).id == old_code.id
    with pytest.raises(ValueError, match="reader source missing or incompatible"):
        TelemetryReader(old_code.dataset_root)
    (first.dataset_root / "schema_version.txt").write_text("changed")
    with pytest.raises(ValueError, match="Pinned dataset changed"):
        release.open_release(releases, first.id)
    manifest_file = refreshed.root / "manifest.json"
    manifest = json.loads(manifest_file.read_text())
    manifest["release_version"] += 1
    manifest_file.write_text(json.dumps(manifest))
    with pytest.raises(ValueError, match="Incompatible release version"):
        release.open_release(releases, refreshed.id)


def test_archive_groups_split_on_gps_layout_and_wallclock(tmp_path):
    day = tmp_path / "2026-12-20"
    day.mkdir()
    files = []
    for number, layout, start in [
        (1, "fuji_gp", "01:00:00"),
        (2, "fuji_gp", "01:01:30"),
        (3, "fuji_short", "01:03:00"),
        (4, "fuji_short", "02:00:00"),
    ]:
        path = day / f"Driver_Car_Fuji_a_{number:04d}.xrk"
        path.touch()
        files.append(
            _file(
                path.relative_to(tmp_path).as_posix(),
                str(number),
                role="native",
                extension=".xrk",
                layout_id=layout,
                decode_status="ok",
                start_utc=f"2026-12-20T{start}+00:00",
                duration_ms=100_000,
            )
        )
    result = inventory._archive_relationships(tmp_path, tmp_path, files)
    assert [len(g["source_ids"]) for g in result["groups"]] == [2, 1, 1]
    assert files[1]["recording_overlap_s"] == 10.0
    assert files[3]["clock_relationship"] == "separate"


def test_native_candidate_windows_reject_stale_overlap():
    time = np.arange(0, 1000, 100)
    gps = (time, np.linspace(20.0, 10.0, len(time)))
    front = (time, np.arange(len(time), dtype=float))
    rear = (np.array([0, 100, 900]), np.array([1.0, 2.0, 3.0]))
    result = inventory._common_movement(
        {"gps_speed": gps, "brake": front, "brake_rear": rear}, inventory.BRAKE_KEYS
    )
    assert result["candidate"]
    assert result["overlap_moving_s"] == pytest.approx(0.4)
    assert result["overlap_decelerating_s"] == pytest.approx(0.4)
    assert result["intervals_20s"][0]["moving_s"] == pytest.approx(0.4)


def test_staged_scan_and_full_scan_pin_same_contents(tmp_path, monkeypatch):
    from datetime import date
    import json

    archive = tmp_path / "archive"
    day = archive / "2026-12-20"
    day.mkdir(parents=True)
    (archive / ".backup-status").write_text("last_success=2026-12-20T18:12:47+00:00")
    raw = day / "Driver_Car_Fuji_a_0001.xrk"
    raw.write_bytes(b"raw")
    raw.with_suffix(".xrz").write_bytes(b"compressed")
    raw.with_suffix(".MP4").write_bytes(b"video")
    dataset = tmp_path / "dataset"
    (dataset / "sessions").mkdir(parents=True)
    row = {
        "session_id": "s",
        "date": date(2026, 12, 20),
        "car": "Car",
        "layout_id": "fuji_gp",
        "track_canonical": "fuji",
        "status": "ok",
        "has_tpms": False,
        "n_laps": 2,
        "gyro_source": "imu",
        "accel_source": "imu",
        "xrk_paths": [str(raw)],
    }
    pq.write_table(pa.Table.from_pylist([row]), dataset / "sessions" / "month.parquet")
    (dataset / "MANIFEST.jsonl").write_text(
        json.dumps(
            {
                "session_id": "s",
                "xrk_path": str(raw),
                "file_size": 3,
                "status": "ok",
                "extractor_version": "test",
            }
        )
    )

    def decode(*args):
        missing = {
            "candidate": False,
            "overlap_moving_s": 0.0,
            "overlap_decelerating_s": 0.0,
            "intervals_20s": [],
        }
        return {
            "decode_status": "ok",
            "decoded_digest": "same",
            "date": "2026-12-20",
            "layout_id": "fuji_gp",
            "start_utc": "2026-12-20T01:00:00+00:00",
            "duration_ms": 60_000,
            "installation": "install",
            "shock": missing,
            "paired_brake": missing,
            "channels": {},
        }

    monkeypatch.setattr(inventory, "_decode", decode)
    staged = inventory.scan_archive(archive, dataset, skip_media_digest=True)
    direct = inventory.scan_archive(archive, dataset)
    finished = inventory.complete_media_digests(archive, staged, dataset_root=dataset)
    assert direct["snapshot_id"] == finished["snapshot_id"]
    assert direct == finished


def test_repeated_native_and_parquet_clocks_are_ambiguous(tmp_path):
    path = tmp_path / "stream.parquet"
    pq.write_table(
        pa.table(
            {"t_session_s": [0.0, 0.1, 0.2, 0.2, 0.3], "brake_bar": [9.0, 2.0, 3.0, 4.0, 5.0]}
        ),
        path,
    )
    native = {"brake_bar": (np.array([0, 0, 100, 200, 300]), np.array([1.0, 9.0, 2.0, 3.0, 5.0]))}
    stats = inventory._compare_parquet(path, native, 0)["brake_bar"]
    assert stats["exact_clock_pairs"] == 5
    assert stats["ambiguous_exact_clock_pairs"] == 3
    assert stats["exact_clock_finite_pairs"] == stats["value_matches"] == 2
