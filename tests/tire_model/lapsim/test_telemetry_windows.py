import json
import os
from pathlib import Path
from types import SimpleNamespace

import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.tire_model.lapsim.telemetry_windows import (
    _identity_tokens,
    _session_windows,
    assert_independent,
    blocked_splits,
    fold_scores,
    session_index,
    standing_splits,
    validate_windows,
)


def _record(sid, date, layout, engine="first engine", condition="dry"):
    return {
        "session_id": sid,
        "session_key": sid,
        "source_tokens": [sid],
        "car": "Inferno 86",
        "layout_id": layout,
        "powertrain": engine,
        "condition": condition,
        "date": date,
        "status": "ok",
    }


def test_whole_date_powertrain_and_prospective_folds():
    sessions = {
        row["session_id"]: row
        for row in (
            _record("fuji-a", "2025-01-01", "fuji_gp"),
            _record("fuji-b", "2025-01-02", "fuji_gp"),
            _record("fuji-c", "2025-01-03", "fuji_gp"),
            _record("fuji-wet", "2025-01-01", "fuji_gp", condition="wet"),
            _record("tsukuba-a", "2025-02-01", "tsukuba_2000"),
            _record("tsukuba-b", "2025-02-02", "tsukuba_2000"),
            _record("tsukuba-later", "2025-02-03", "tsukuba_2000"),
            _record("changed-engine", "2026-07-01", "tsukuba_2000", "second engine"),
            _record("changed-engine-later", "2026-07-02", "tsukuba_2000", "second engine"),
        )
    }
    manifest = blocked_splits(sessions, "release")
    assert manifest == blocked_splits(dict(reversed(list(sessions.items()))), "release")
    assert set(manifest["prospective_dates"]) == {"2025-01-03", "2025-02-03", "2026-07-02"}
    fold = next(
        f
        for f in manifest["folds"]
        if f["kind"] == "layout"
        and f["test_layout"] == "fuji_gp"
        and f["powertrain"] == "first engine"
    )
    assert fold["score_sessions"] == ["fuji-a", "fuji-b"]
    assert fold["fit_sessions"] == ["tsukuba-a", "tsukuba-b"]
    assert "fuji-wet" in fold["roles"]["development"]
    assert "changed-engine" in fold["roles"]["train"]
    assert "fuji-c" in fold["roles"]["blind"]
    obs = {
        sid: [{"kind": "braking", "longitudinal_mean_g": v}]
        for sid, v in (
            ("fuji-a", -9),
            ("fuji-b", -9),
            ("tsukuba-a", -1),
            ("tsukuba-b", -3),
            ("changed-engine", -0.1),
        )
    }
    scores = fold_scores([fold], obs, sessions)
    braking = next(s for s in scores if s["maneuver"] == "braking")
    assert braking["training_median_g"] == -2
    assert braking["descriptive_mae_g"] == 7
    assert not braking["independent_target"]
    assert braking["support"] == "conditional_descriptive"
    fold["fit_sessions"].append("changed-engine")
    with pytest.raises(ValueError, match="powertrain"):
        assert_independent(fold, sessions)


def test_camera_duplicate_quarantines_complete_dates():
    rows = {
        "a": _record("a", "2025-01-01", "fuji_gp"),
        "b": _record("b", "2025-02-01", "tsukuba_2000"),
        "c": _record("c", "2025-02-01", "tsukuba_2000", condition="wet"),
        "d": _record("d", "2025-03-01", "sodegaura"),
    }
    sources = [
        {"source_id": "camera-1", "digest": "same-video", "session_id": "a", "role": "media"},
        {"source_id": "camera-2", "digest": "same-video", "session_id": "b", "role": "media"},
    ]
    tokens = _identity_tokens(rows, sources)
    for sid in rows:
        rows[sid]["source_tokens"] = sorted(tokens[sid])
    manifest = blocked_splits(rows, "release")
    assert manifest["quarantined_dates"] == ["2025-01-01", "2025-02-01"]
    assert all({"a", "b", "c"} <= set(f["roles"]["excluded"]) for f in manifest["folds"])


def test_standing_splits_use_refined_production_selector(monkeypatch, tmp_path):
    from motorsports_data_notebook.tire_model import validate
    from motorsports_data_notebook.tire_model.lapsim import pressure_gate

    release = SimpleNamespace(
        id="release",
        dataset_root=tmp_path,
        session_records={sid: _record(sid, "2025-01-01", "fuji_gp") for sid in ("train", "test")},
        sources=[],
    )
    prod = SimpleNamespace(sessions={}, raw_laps={}, trained={"train", "test"}, conditions={})
    monkeypatch.setenv("M0_TELEMETRY_MODE", "refined")

    def load(root):
        assert root == tmp_path
        assert os.environ["M0_TELEMETRY_MODE"] == "refined"
        return prod

    def pick(sessions, raw_laps, *, fold, **settings):
        assert settings == {
            "n_per_bucket": 2,
            "min_bucket_size": 10,
            "rain_min_bucket_size": 3,
            "seed": 0,
            "session_condition": prod.conditions,
        }
        return ["test"] if fold == 0 else []

    monkeypatch.setattr(pressure_gate, "load_production", load)
    monkeypatch.setattr(validate, "_pick_holdout_sessions", pick)
    manifest = standing_splits(release)
    assert manifest["mode"] == "refined"
    assert len(manifest["folds"]) == 1
    assert manifest["folds"][0]["train"] == ["train"]
    assert manifest["folds"][0]["test"] == ["test"]
    assert manifest["folds"][0]["shared_dates"] == ["2025-01-01"]
    assert os.environ["M0_TELEMETRY_MODE"] == "refined"


def test_native_stint_keeps_pressure_and_motion_gaps():
    root = Path(__file__).resolve().parents[3] / "data" / "tire_dataset"
    sid = "2026-02-18_125927_KK-SII_tsukuba-2000_a0004-0005"
    record = {
        "session_key": sid,
        "date": "2026-02-18",
        "car": "KK-SII",
        "layout_id": "tsukuba_2000",
        "status": "ok",
    }
    release = SimpleNamespace(session_records={sid: record}, sources=[])
    row = session_index(release, {sid: "dry"})[sid]
    laps = pq.read_table(
        root / "laps",
        filters=[("session_id", "=", sid)],
        columns=[
            "session_id",
            "lap_num",
            "stint_id",
            "lap_type",
            "lap_time_s",
            "outlap_from_pit",
            "is_inlap",
        ],
    ).to_pylist()
    windows, unresolved = _session_windows(root, row, laps, [])
    assert not unresolved
    validate_windows(windows)
    assert json.loads(json.dumps(windows, allow_nan=False)) == windows
    intervals = [w for w in windows if w["level"] == "interval"]
    assert any(w["tire_eligible"] and w["lap_type"] == "out" for w in intervals)
    assert any(w["dynamics_eligible"] and not w["tire_eligible"] for w in intervals)
    assert any(w["kind"] == "recording_gap" and w["elapsed_s"] > 0 for w in intervals)
    assert any(w["kind"] == "motion_gap" and w["dynamics_exclusions"] for w in intervals)
    stint = next(w for w in windows if w["level"] == "stint")
    assert stint["elapsed_s"] > 60 and stint["tire_exclusions"]
    overlap = {**intervals[0], "window_id": "planted-overlap"}
    with pytest.raises(ValueError, match="Overlapping"):
        validate_windows(windows + [overlap])
