"""Paired coverage and planted regressions for tire, thermal and ride scores."""

from dataclasses import replace
import sys

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.telemetry_evaluation import (
    Metric,
    Run,
    compare,
    compare_bundles,
    observation_id,
    read_bundle,
    write_bundle,
)


def metric(*, quantity="pressure", unit="bar", target="lap-end pressure", **kwargs):
    return Metric(
        quantity,
        unit,
        "conditional",
        target,
        "observed",
        ("prior anchor",),
        "one lap",
        "previous",
        1e-8,
        "wall seconds",
        **kwargs,
    )


def run(**changes):
    base = Run(
        "release-a",
        "cal-a",
        "source-a",
        "selector-v1",
        "standing",
        {"folds": [["s1"], ["s2"]]},
        {"data": "digest"},
        "command",
        1.2,
        {
            "pressure": metric(),
            "temperature": metric(quantity="IR temperature", unit="degC", target="IR thermometry"),
            "travel": metric(quantity="suspension travel", unit="mm", target="potentiometer"),
        },
    )
    return replace(base, **changes)


def row(key, *, metric="pressure", target=1.0, prediction=1.0, **dimensions):
    dim = dict(
        session="s1",
        date="2026-01-01",
        car="car",
        layout="fuji_gp",
        wheel="fl",
        fold="0",
        phase="flying",
        stint="1",
        lap="1",
    )
    dim.update(dimensions)
    return (
        dict(
            metric=metric,
            arm="calculator",
            observation_id=observation_id(key),
            target=target,
            prediction=prediction,
        )
        | {"status": "scored", "reason": ""}
        | dim
    )


def overview(report, metric, dimensions):
    return next(
        g for g in report["groups"] if g["metric"] == metric and g["dimensions"] == dimensions
    )


def test_wheel_and_circuit_regression_hidden_by_pooled_mean(tmp_path):
    before = pd.DataFrame(
        [
            row("a", prediction=1.1),
            row("b", wheel="fr", layout="sodegaura", prediction=1.2),
        ]
    )
    after = before.copy()
    after["prediction"] = [1.2, 1.1]
    first, second = run(), run(release_id="release-b")
    write_bundle(tmp_path / "before", first, before)
    write_bundle(tmp_path / "after", second, after)
    report = compare_bundles(tmp_path / "before", tmp_path / "after", tmp_path / "report")
    assert overview(report, "pressure", {})["delta"]["mae"] == pytest.approx(0)
    assert overview(report, "pressure", {"wheel": "fl"})["decline"]
    assert overview(report, "pressure", {"layout": "fuji_gp"})["decline"]
    assert overview(report, "pressure", {"layout": "sodegaura"})["delta"]["mae"] < 0
    again, pair = compare(*read_bundle(tmp_path / "before"), *read_bundle(tmp_path / "after"))
    assert report["groups"] == again["groups"] and len(pair) == 2


@pytest.mark.parametrize("prediction, expected", [(1.0, 0), (1.1, 1)])
def test_numerical_equivalence_of_historical_bundles(tmp_path, monkeypatch, prediction, expected):
    from motorsports_data_notebook import telemetry_evaluate

    write_bundle(
        tmp_path / "before",
        run(provenance={"reader_mode": "legacy"}),
        pd.DataFrame([row("a")]),
    )
    write_bundle(
        tmp_path / "after",
        run(provenance={"reader_mode": "compatibility"}),
        pd.DataFrame([row("a", prediction=prediction)]),
    )
    monkeypatch.setattr(
        sys,
        "argv",
        [
            "telemetry_evaluate",
            "compare",
            "--before",
            str(tmp_path / "before"),
            "--after",
            str(tmp_path / "after"),
            "--output",
            str(tmp_path / "report"),
            "--compatibility",
        ],
    )
    assert telemetry_evaluate.main() == expected


def test_cooldown_and_missing_interval_are_visible():
    before = pd.DataFrame(
        [
            row("a", metric="temperature", phase="cooldown", prediction=10, target=10),
            row("b", metric="temperature", phase="cooldown", target=11, prediction=11),
            row("c", metric="temperature", phase="warmup", target=20, prediction=20),
        ]
    )
    after = before.copy()
    after.loc[0, "prediction"] = 12
    after.loc[1, ["prediction", "status", "reason"]] = [np.nan, "excluded", "sensor gap"]
    report, pair = compare(run(), before, run(), after)
    group = overview(report, "temperature", {"phase": "cooldown"})
    assert group["decline"] and group["pairs"] == {"common": 1, "lost": 1}
    assert group["available_after"] == 0.5
    assert group["exclusion_reasons_after"] == {"sensor gap": 1}
    assert pair.loc[pair["pair_status"] == "lost", "reason_after"].item() == "sensor gap"


def test_ride_corner_scale_error_and_missing_contact():
    before = pd.DataFrame(
        [
            row(
                "a",
                metric="travel",
                installation="dampers",
                section="kerb",
                wheel="fl",
                target=10,
                prediction=10,
            ),
            row(
                "b",
                metric="travel",
                installation="dampers",
                section="kerb",
                wheel="rr",
                target=10,
                prediction=10,
            ),
        ]
    )
    after = before.copy()
    after.loc[0, "prediction"] = 12
    after.loc[1, ["prediction", "status", "reason"]] = [np.nan, "failed", "lost contact"]
    report, _ = compare(run(), before, run(), after)
    assert overview(
        report, "travel", {"installation": "dampers", "section": "kerb", "wheel": "fl"}
    )["decline"]
    assert overview(report, "travel", {"wheel": "rr"})["failure_count_after"] == 1


def test_coverage_changes_with_same_common_error_and_changed_target():
    before = pd.DataFrame([row("a"), row("b"), row("c"), row("d")])
    after = pd.DataFrame([row("a"), row("b", target=3, prediction=3), row("e")])
    after.loc[0, "prediction"] = 1.0
    after = pd.concat(
        [
            after,
            pd.DataFrame(
                [
                    row("d", status="failed", reason="timeout", prediction=np.nan),
                ]
            ),
        ],
        ignore_index=True,
    )
    # row() supplies scored status by default, use an explicit failed row below.
    report, pair = compare(run(), before, run(), after)
    g = overview(report, "pressure", {})
    assert g["pairs"] == {"lost": 2, "common": 1, "added": 1, "changed_target": 1}
    assert g["delta"]["mae"] == 0
    assert g["changed_targets"] == 1
    assert g["row_membership"] == {"both": 3, "before_only": 1, "after_only": 1}
    assert pair.loc[pair["pair_status"] == "changed_target", "target_delta"].item() == 2


def test_self_comparison_and_incompatible_definitions(tmp_path):
    rows = pd.DataFrame([row("a"), row("b", date="2026-01-02", session="s2")])
    report, _ = compare(run(), rows, run(), rows)
    overall = overview(report, "pressure", {})
    assert set(overall["delta"].values()) == {0.0}
    assert overall["date_se"] == 0
    assert overall["support"] == "sparse"
    with pytest.raises(ValueError, match="incompatible"):
        compare(run(), rows, run(selection_version="v2"), rows)
    with pytest.raises(ValueError, match="target reused"):
        replace(metric(), inputs=("lap-end pressure",))
    with pytest.raises(ValueError, match="shares upstream"):
        replace(
            metric(), target_kind="independent", input_sources=("gps",), target_sources=("gps",)
        )
    write_bundle(tmp_path, run(), rows)
    with (tmp_path / "observations.parquet").open("ab") as stream:
        stream.write(b"changed")
    with pytest.raises(ValueError, match="digest"):
        read_bundle(tmp_path)


def test_motion_capture_uses_real_samples_and_reference_solver(tmp_path, monkeypatch):
    from motorsports_data_notebook.telemetry_evaluate import motion_rows
    from motorsports_data_notebook.tire_model.lapsim import geometry, samples, solver
    from tests.tire_model.lapsim._synthetic import LAYOUT_ID, write_dataset, write_model_json
    from tests.tire_model.lapsim.test_car_gate import _model

    root = tmp_path / "dataset"
    sid = "2026-01-10_s0"
    write_dataset(
        root,
        {
            sid: {
                "date": "2026-01-10",
                "car": "Inferno 86",
                "has_tpms": False,
                "kwargs": {"n_laps": 4, "controls": True},
            }
        },
    )
    write_model_json(root, ("Inferno 86",))
    (root / "condition_overrides.yaml").write_text(
        "days: [{track: tsukuba_2000, date: 2026-01-10, condition: dry, evidence: synthetic}]\n"
    )
    cache = tmp_path / "cache"
    tracks = tmp_path / "tracks"
    cars = tmp_path / "cars"
    model = _model()
    model.car = model.raw_car = "Inferno 86"
    model.save(cars / "Inferno_86.json")
    geometry._INDEX_CACHE.clear()
    samples.load_track(root, LAYOUT_ID, tracks_dir=tracks, cache_dir=cache)
    monkeypatch.setattr(solver, "USE_COMPILED", False)
    rows = motion_rows(root, cache, tracks, cars)
    speed = rows[rows["metric"] == "speed"]
    assert len(speed) and speed["target"].notna().any()
    assert not speed["has_tpms"].any()
    assert (speed["reason"] == "not_full").any()
    assert (speed["status"] == "scored").any()
    assert rows.loc[rows["metric"] == "heat", "target"].notna().any()


def _pinned_pressure_root(tmp_path, monkeypatch):
    """Isolate the pressure metadata checks from release file verification."""
    from motorsports_data_notebook.tire_etl import telemetry
    from motorsports_data_notebook.tire_etl.release import Release

    release = Release("release", tmp_path / "release", {}, {}, [])
    release.dataset_root.mkdir(parents=True)
    (release.root / "manifest.json").write_text("{}")
    monkeypatch.setattr(telemetry, "_checked_release", lambda *args: (release, None, {}))
    monkeypatch.setenv("M0_TELEMETRY_MODE", "refined")
    return release.dataset_root


@pytest.mark.parametrize("pinned", [False, True])
@pytest.mark.parametrize("historical", [False, True])
def test_pressure_capture_scores_real_validate_rows(tmp_path, monkeypatch, pinned, historical):
    from motorsports_data_notebook.telemetry_evaluate import PRESSURE_METRICS, pressure_rows
    from motorsports_data_notebook.tire_model import validate
    from motorsports_data_notebook.tire_model.lapsim import pressure_gate
    from tests.tire_model.test_validate import (
        _harness_laps,
        _harness_model,
        _logged_and_simulated_model,
    )

    prep, model = _harness_laps(("s1", "s2")), _harness_model() | _logged_and_simulated_model()
    options, _ = pressure_gate.holdout_options(n_folds=1)
    note = {"session_id": "s1", "fold": 0, "served": True, "why": ""}
    missing = "no prediction: no wet fed use"
    notes = pd.DataFrame([note, note | {"session_id": "s2", "served": False, "why": missing}])
    scored = validate._score_fold_laps(
        prep, model, session_ids=["s1"], lap_inputs_fn=validate.shipped_lap_inputs
    ).assign(arm="served", fold=0)
    if historical:
        # Earlier runs keep their complete arm selection and old rules metadata.
        options.update(
            arms=["calculator", "table", "direct", "direct_setup", "served"],
            served_rules="shipping",
            served_steps=["shipping_unrounded"],
        )
        scored = pd.concat(
            [scored.assign(arm=arm) for arm in [*options["arms"], "served:shipping_unrounded"]],
            ignore_index=True,
        )
    raw = prep.flying.assign(tire_usable=True, lap_time_s=60.0, lap_type="full")
    sessions = pd.DataFrame(
        [
            {
                "session_id": "s1",
                "car": "c",
                "layout_id": "tsukuba_2000",
                "date": "2026-01-01",
                "has_tpms": True,
            },
            {
                "session_id": "s2",
                "car": "c",
                "layout_id": "tsukuba_2000",
                "date": "2026-01-02",
                "has_tpms": True,
            },
            {
                "session_id": "s3",
                "car": "c",
                "layout_id": "tsukuba_2000",
                "date": "2026-01-03",
                "has_tpms": False,
            },
        ]
    )
    root = tmp_path
    if pinned:
        root = _pinned_pressure_root(tmp_path, monkeypatch)
    prod = pressure_gate.Production(root, sessions, raw, set(), {"s1": "dry", "s2": "wet"}, {})
    monkeypatch.setattr(pressure_gate, "load_production", lambda root: prod)
    monkeypatch.setattr(validate, "_pick_holdout_sessions", lambda *args, **kwargs: ["s1", "s2"])
    rows_path, notes_path = tmp_path / "rows.parquet", tmp_path / "notes.parquet"
    metadata = pressure_gate.holdout_reader_metadata(root) if pinned else None
    pressure_gate._save_with_options(scored, rows_path, options, metadata)
    pressure_gate._save_with_options(notes, notes_path, options, metadata)
    rows, settings = pressure_rows(root, rows_path, notes_path)
    pressure = rows[(rows["metric"] == "hot_pressure") & (rows["status"] == "scored")]
    warmup = rows[(rows["metric"] == "warmup_gas") & (rows["status"] == "scored")]
    pressure = pressure.sort_values(["arm", "session", "lap", "wheel"])
    warmup = warmup.sort_values(["arm", "session", "lap", "wheel"])
    scored = scored.sort_values(["arm", "session_id", "lap_num", "corner"])
    assert len(pressure) == len(scored)
    assert pressure["prediction"].to_list() == scored["P_hot_pred_bar"].to_list()
    assert warmup["prediction"].to_list() == scored["T_hot_pred_c"].to_list()
    assert warmup["target"].to_list() == scored["T_hot_obs_c"].to_list()
    assert set(pressure["arm"]) == set(scored["arm"])
    assert settings["frozen_folds"] == [{"draw": 0, "fold": 0, "sessions": ["s1", "s2"]}]
    unserved = rows.query("session == 's2' and wheel == 'fl' and arm == 'served'")
    assert len(unserved) == 4 and unserved["status"].eq("failed").all()
    assert unserved["reason"].eq(missing).all() and unserved["prediction"].isna().all()
    assert unserved.loc[unserved["metric"] == "warmup_gas", "target"].isna().all()
    assert (rows["status"] == "missing_target").any()
    inventory = rows[rows["arm"] == "pressure_inventory"]
    assert len(inventory) == 4 and inventory["status"].eq("missing_target").all()
    assert settings["holdout"] == options

    if not historical:
        older_options = options | {"served_rules": "shipping", "served_steps": []}
        before = run(settings=settings | {"holdout": older_options}, metrics=PRESSURE_METRICS)
        after = replace(before, settings=settings)
        with pytest.raises(ValueError, match="incompatible evaluation definitions"):
            compare(before, rows, after, rows)
        notes.loc[0, ["served", "why"]] = [False, missing]
        pressure_gate._save_with_options(notes, notes_path, options, metadata)
        with pytest.raises(ValueError, match="lack an answered session note"):
            pressure_rows(root, rows_path, notes_path)


@pytest.mark.parametrize("key", [None, "release_id", "calibration_id", "signature", "mode"])
@pytest.mark.parametrize("file_index", [0, 1])
def test_pinned_pressure_capture_rejects_stale_holdout_metadata(
    tmp_path, monkeypatch, key, file_index
):
    from motorsports_data_notebook.telemetry_evaluate import pressure_rows
    from motorsports_data_notebook.tire_model.lapsim import pressure_gate

    root = _pinned_pressure_root(tmp_path, monkeypatch)
    expected = pressure_gate.holdout_reader_metadata(root)
    paths = (tmp_path / "rows.parquet", tmp_path / "notes.parquet")
    for i, path in enumerate(paths):
        metadata = expected if i != file_index else (expected | {key: "stale"} if key else None)
        pressure_gate._save_with_options(pd.DataFrame({"session_id": ["s1"]}), path, {}, metadata)
    with pytest.raises(ValueError, match="stale or mismatched holdout telemetry"):
        pressure_rows(root, *paths)


def test_reference_timing_and_vehicle_controls_are_detected(monkeypatch):
    from motorsports_data_notebook.tire_model.lapsim import solver
    from tests.tire_model.lapsim.test_car_gate import CAR, _oval_track

    monkeypatch.setattr(solver, "USE_COMPILED", False)
    track = _oval_track()
    lap = solver.simulate_lap(track, CAR, 0.9)
    controls = {
        "wrong timing": solver.solve_laps(track, CAR, [lap.lap_time_s * 1.01]).v_node_ms[0],
        "wrong vehicle": solver.solve_laps(
            track, replace(CAR, p_specific=CAR.p_specific * 0.85), [lap.lap_time_s]
        ).v_node_ms[0],
        "wrong scale": lap.v_node_ms * 1.05,
    }
    speed_metric = metric(quantity="conditional speed", unit="m/s", target="known speed")
    meta = run(metrics={"speed": speed_metric})
    before = pd.DataFrame(
        [row(str(i), metric="speed", target=v, prediction=v) for i, v in enumerate(lap.v_node_ms)]
    )
    for label, values in controls.items():
        after = before.copy()
        after["prediction"] = values
        valid = np.isfinite(values)
        after.loc[~valid, ["status", "reason"]] = ["failed", label]
        report, _ = compare(meta, before, meta, after)
        assert overview(report, "speed", {})["decline"], label
