import json

import numpy as np
import pandas as pd
import pytest

from scripts.m0_pressure_attribution import diagnose, summarize, KELVIN
from motorsports_data_notebook.telemetry_evaluate import PRESSURE_METRICS
from motorsports_data_notebook.telemetry_evaluation import Run, compare, observation_id


def _lap(lap, temp, pred, factor, *, after=False, status="scored", mismatch=False):
    common = {
        "arm": "calculator",
        "observation_id": observation_id(0, 0, "private-session", lap, "fl"),
        "session": "private-session",
        "date": "2001-01-01",
        "car": "car",
        "layout": "circuit",
        "condition": "dry",
        "wheel": "fl",
        "phase": "first_lap" if after else "pit_exit",
        "lap": str(lap),
        "lap_from_start": str(lap - int(after)),
        "draw": "0",
        "fold": "0",
        "anchor_s": 12.0 if after else 8.0,
        "anchor_pressure_bar": 1.4 if after else 1.3,
        "anchor_temperature_c": 30.0,
        "heat_input": 22.0 if after else 20.0,
        "heat_duration_s": 104.0 if after else 100.0,
        "raw_tpms_temperature_c": 40.0,
        "status": status,
        "reason": "private-exclusion" if status != "scored" else "",
    }
    if status != "scored":
        pred = np.nan
    return [
        common | {"metric": "warmup_gas", "target": temp, "prediction": pred},
        common
        | {
            "metric": "hot_pressure",
            "target": (temp + KELVIN) * factor - 1 + (0.1 if mismatch else 0.0),
            "prediction": (pred + KELVIN) * factor - 1,
        },
    ]


def _compare(before, after):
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
        metrics=PRESSURE_METRICS,
    )
    _, pairs = compare(run, pd.DataFrame(before), run, pd.DataFrame(after))
    return diagnose(pairs)


def test_target_and_prediction_changes_are_separable_on_matched_rows():
    rows = _compare(_lap(2, 50, 52, 0.008), _lap(2, 54, 53, 0.009, after=True))
    row = rows.iloc[0]
    assert row.warmup_target_delta == 4
    assert row.warmup_prediction_delta == 1
    assert row.warmup_error_before == 2
    assert row.warmup_error_after_fixed_target == 3
    assert row.warmup_error_after == -1
    assert row.heat_input_delta == 2
    assert row.heat_duration_s_delta == 4
    assert row.anchor_changed and row.horizon_changed
    assert row.factor_supported and not row.factor_inconsistent
    assert row.factor_delta == pytest.approx(0.001)
    assert row.pressure_prediction_temperature_term == pytest.approx(0.008)
    assert row.pressure_prediction_factor_term == pytest.approx((53 + KELVIN) * 0.001)
    assert row.pressure_target_temperature_term == pytest.approx(4 * 0.008)
    assert row.pressure_target_factor_term == pytest.approx((54 + KELVIN) * 0.001)
    for name in ("prediction", "target"):
        assert row[f"pressure_{name}_delta"] == pytest.approx(
            row[f"pressure_{name}_temperature_term"] + row[f"pressure_{name}_factor_term"]
        )
    assert row.anchor_factor_before * row.speed_factor_before == pytest.approx(0.008)
    assert row.anchor_factor_after * row.speed_factor_after == pytest.approx(0.009)
    summary = summarize(rows)
    group = summary["by_lap"][0]
    assert group["dimensions"] == {"arm": "calculator", "lap_from_start": "2"}
    errors = group["errors"]["warmup"]
    assert errors["mae_delta_prediction"] == 1
    assert errors["mae_delta_target"] == -2
    assert errors["before"]["mae"] == 2
    assert errors["after"]["mae"] == 1


def test_coverage_and_factor_disagreement_are_visible_without_private_ids():
    rows = _compare(
        _lap(2, 50, 52, 0.008)
        + _lap(3, 51, 52, 0.008)
        + _lap(10, 60, 62, 0.008)
        + _lap(11, 60, 62, 0.008, status="excluded"),
        _lap(2, 50, 52, 0.008, mismatch=True)
        + _lap(3, 51, 52, 0.008, status="excluded")
        + _lap(12, 61, 62, 0.008),
    )
    assert list(rows["lap"]) == ["2", "3", "10", "11", "12"]
    assert rows.iloc[0].factor_inconsistent
    assert np.isnan(rows.iloc[0].pressure_prediction_factor_term)
    assert rows.iloc[1].warmup_reason_changed
    assert np.isnan(rows.iloc[2].warmup_error_after_fixed_target)
    summary = summarize(rows)
    overall = summary["overall"][0]
    assert overall["counts"]["factor_inconsistent"] == 1
    assert overall["counts"]["joint_common"] == 1
    assert overall["changes"]["pressure_prediction_factor_term"]["n"] == 0
    assert overall["coverage"]["warmup"] == {
        "scored -> scored": 1,
        "scored -> excluded": 1,
        "scored -> absent": 1,
        "excluded -> absent": 1,
        "absent -> scored": 1,
    }
    encoded = json.dumps(summary, allow_nan=False)
    assert "private-session" not in encoded and "private-exclusion" not in encoded


def test_pressure_only_inventory_remains_outside_joint_support():
    pressure_only = _lap(2, 50, 52, 0.008)[1] | {
        "arm": "pressure_inventory",
        "observation_id": observation_id("another-private-session", "fl", "session"),
        "session": "another-private-session",
        "phase": "session inventory",
        "lap": "",
        "lap_from_start": "",
        "status": "missing_target",
        "reason": "session has no TPMS",
        "target": np.nan,
        "prediction": np.nan,
    }
    source = _lap(2, 50, 52, 0.008) + [pressure_only]
    rows = _compare(source, source)
    inventory = rows[rows.arm == "pressure_inventory"].iloc[0]
    assert inventory.warmup_status_before == "absent"
    assert inventory.pressure_status_before == "missing_target"
    assert not inventory.joint_common
    summary = summarize(rows)
    group = next(
        item for item in summary["overall"] if item["dimensions"]["arm"] == "pressure_inventory"
    )
    assert group["coverage"]["pressure"] == {"missing_target -> missing_target": 1}
    assert group["counts"]["joint_common"] == 0
    assert group["dates_with_common_scores"] == 0
    assert group["errors"]["warmup"]["before"]["mae"] is None
