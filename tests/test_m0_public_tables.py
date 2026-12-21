from pathlib import Path

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.telemetry_evaluate import MOTION_METRICS, PRESSURE_METRICS
from motorsports_data_notebook.telemetry_evaluation import Run, compare
from scripts.m0_public_tables import export


def _row(i, date, session, target, prediction, **changes):
    return {
        "metric": "warmup_gas",
        "arm": "calculator",
        "observation_id": f"private-observation-{i}",
        "date": date,
        "session": f"private-session-{session}",
        "car": "Inferno 86",
        "layout": "fuji_gp",
        "condition": "dry",
        "wheel": "fl",
        "pace_band": "P75",
        "lap_from_start": "2",
        "phase": "pit_exit",
        "target": target,
        "prediction": prediction,
        "status": "scored",
        "reason": "",
        "installation": "private-installation",
        "logger": "7312792",
        "raw_file": "/private/root/file",
    } | changes


def _save_pairs(root: Path, kind, before, after):
    run = Run(
        release_id="test",
        calibration_id="test",
        model_revision="test",
        selection_version="test",
        split="test",
        settings={},
        input_digests={"test": "digest"},
        command="test",
        runtime_s=0,
        metrics=PRESSURE_METRICS if kind == "pressure" else MOTION_METRICS,
    )
    _, pairs = compare(run, pd.DataFrame(before), run, pd.DataFrame(after))
    directory = root / f"{kind}_comparison"
    directory.mkdir(parents=True)
    pairs.to_parquet(directory / "pairs.parquet", index=False)


def _fixture(root):
    a, b, c = "2099-01-01", "2099-02-02", "2099-03-03"
    before = [
        _row(1, a, "a", 50, 51),
        _row(2, a, "a", 50, 49),
        _row(3, a, "b", 50, 52),
        _row(4, b, "c", 50, 48),
        _row(5, c, "d", 50, 53),
        _row(6, c, "d", 50, 52),
        _row(8, c, "d", np.nan, np.nan, status="excluded", reason="private-reason"),
    ]
    after = [
        _row(1, a, "a", 54, 53, car="KK-F", lap_from_start="3"),
        _row(2, a, "a", 50, 54),
        _row(3, a, "b", 50, 56),
        _row(4, b, "c", 50, 49),
        _row(5, c, "d", 50, 55),
        _row(6, c, "d", 50, np.nan, status="failed", reason="private-reason"),
        _row(7, c, "d", 50, 52),
        _row(8, c, "d", 50, np.nan, status="excluded", reason="private-reason"),
    ]
    # Pressure and warmup are scored on their own paired support.
    before += [r | {"metric": "hot_pressure"} for r in before]
    after += [r | {"metric": "hot_pressure"} for r in after]
    private_inventory = _row(
        12,
        c,
        "f",
        np.nan,
        np.nan,
        metric="hot_pressure",
        arm="pressure_inventory",
        status="missing_target",
        reason="private-reason",
        car="private-car",
        layout="private-layout",
        configuration="private-configuration",
        wheel="private-wheel",
        condition="private-condition",
        phase="private-phase",
        pace_band="private-pace",
        lap_from_start="7312792",
    )
    _save_pairs(root, "pressure", before + [private_inventory], after + [private_inventory])
    motion = [
        _row(9, a, "a", 30, 31, metric="speed", arm="reference", maneuver="complete lap"),
        _row(
            10,
            b,
            "e",
            30,
            np.nan,
            metric="speed",
            arm="reference",
            car="RX8",
            layout="sodegaura",
            status="failed",
            reason="private-reason",
        ),
        _row(
            11,
            c,
            "f",
            30,
            np.nan,
            metric="speed",
            arm="reference",
            status="excluded",
            reason="private-reason",
            car="private-car",
            layout="private-layout",
            configuration="private-configuration",
            maneuver="private-maneuver",
            wheel="private-wheel",
            condition="private-condition",
            phase="private-phase",
            pace_band="private-pace",
            lap_from_start="7312792",
        ),
    ]
    _save_pairs(root, "motion", motion, motion)


def test_public_errors_include_changed_targets_and_date_clusters(tmp_path):
    arm, output = tmp_path / "arm", tmp_path / "public"
    _fixture(arm)
    export(arm, output)
    summary = (
        pd.read_csv(output / "pressure_summary.csv")
        .query("arm == 'calculator'")
        .set_index("metric")
    )
    warmup = summary.loc["warmup_gas"]
    pressure = summary.loc["hot_pressure"]
    for row in (warmup, pressure):
        assert row["rows"] == 8
        assert row["joint_scored"] == 5 and row["common_scored"] == 4
        assert row["target_changed"] == 2 and row["target_changed_scored"] == 1
        assert row["lost"] == row["gained"] == 1
        assert row["failed_after"] == row["absent_before"] == 1
        assert row["joint_mae_before"] == pytest.approx(1.8)
        assert row["joint_mae_after"] == pytest.approx(3.4)
        assert row["common_mae_before"] == pytest.approx(2)
        assert row["common_mae_after"] == pytest.approx(4)
        assert row["joint_bias_before"] == pytest.approx(0.6)
        assert row["joint_bias_after"] == pytest.approx(2.6)
        assert row["joint_rmse_before"] == pytest.approx(np.sqrt(3.8))
        assert row["joint_rmse_after"] == pytest.approx(np.sqrt(15.8))
        assert row["joint_p95_abs_before"] == pytest.approx(2.8)
        assert row["joint_p95_abs_after"] == pytest.approx(5.8)
        # The first date has two sessions, one with two observations. It has
        # the same weight as each of the other two days in the uncertainty.
        dates = [2.75, -1, 2]
        assert row["joint_dates"] == 3 and row["joint_support"] == "date-clustered"
        assert row["joint_mean_session_mae_delta_by_date"] == pytest.approx(np.mean(dates))
        assert row["joint_date_se"] == pytest.approx(np.std(dates, ddof=1) / np.sqrt(3))
    assert warmup["fixed_target_mae_after"] == pytest.approx(3.8)
    assert warmup["mae_delta_prediction"] == pytest.approx(2)
    assert warmup["mae_delta_target"] == pytest.approx(-0.4)
    fixed_dates = [3.25, -1, 2]
    assert warmup["fixed_target_date_se"] == pytest.approx(np.std(fixed_dates, ddof=1) / np.sqrt(3))
    assert pd.isna(pressure["fixed_target_mae_after"])
    cars = pd.read_csv(output / "pressure_car.csv").query("arm == 'calculator'")
    assert set(cars["car"]) == {"Inferno 86"}
    laps = pd.read_csv(output / "pressure_warmup_lap.csv").query("arm == 'calculator'")
    assert set(laps["lap_from_start"]) == {"2"}


def test_public_export_retains_unscored_motion_and_excludes_private_fields(tmp_path):
    arm, output = tmp_path / "arm", tmp_path / "public"
    _fixture(arm)
    export(arm, output)
    motion = pd.read_csv(output / "motion_car_circuit.csv").set_index("car")
    assert set(motion.index) == {"Inferno 86", "RX8", "other"}
    fail = motion.loc["RX8"]
    assert fail["layout"] == "sodegaura" and fail["present_before"] == fail["present_after"] == 1
    assert fail["failed_before"] == fail["failed_after"] == 1
    assert fail["joint_scored"] == fail["joint_dates"] == 0
    assert pd.isna(fail["joint_mae_before"])
    assert motion.loc["Inferno 86", "joint_support"] == "sparse"
    assert pd.isna(motion.loc["Inferno 86", "joint_date_se"])
    assert motion.loc["other", "layout"] == "other"
    with pytest.raises(FileExistsError):
        export(arm, output)
    for table in output.iterdir():
        cols = pd.read_csv(table).columns
        assert not {"session", "date", "observation_id", "logger", "reason", "raw_file"} & set(cols)
        csv = table.read_text()
        for private in ("private-", "/private/", "2099-", "7312792"):
            assert private not in csv
