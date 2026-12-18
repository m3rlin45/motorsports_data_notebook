#!/usr/bin/env python3
"""Regenerate tire_pressure_calculator/Tests/Fixtures/python_predictions.json
against the current tire model (data/tire_dataset/tire_model.json).

Run after retraining the tire model to keep the C# parity test in sync:

    uv run scripts/regen_tire_predict_fixture.py

The case list mirrors the scenarios the C# `Predict_MatchesPythonOutputOnVendoredFixture`
test cares about: dry/wet at multiple lap counts, a different track+car pair,
and an explicit cold-tire-temp override. Each case also pins the simulated
pace curve's status, which both ports must reproduce, and a cell the
simulation does not answer is a case of its own (``no_prediction``): the ports
must refuse it as the predictor does (#547).
"""

from __future__ import annotations

import json
from pathlib import Path

from typing import Callable

from motorsports_data_notebook.tire_model.predict import (
    CAR_K_X_MULTIPLIER,
    CORNERS,
    NoPrediction,
    cell_row,
    predict_cold_pressure,
)

REPO_ROOT = Path(__file__).resolve().parent.parent
FIXTURE_PATH = (
    REPO_ROOT / "tire_pressure_calculator" / "Tests" / "Fixtures" / "python_predictions.json"
)

# Each case is the input dict that lands in the fixture's "inputs" block
# (target_hot_pressure_bar appears here as a scalar; predict_cold_pressure
# expects a per-corner dict, so we broadcast below).
CASES: list[tuple[str, dict]] = [
    (
        "tsukuba_KKSII_dry_lap5",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "tsukuba_KKSII_dry_lap10_cold15",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 10,
            "track_condition": "dry",
            "ambient_temp_c": 15.0,
            "cloud_cover_pct": 100.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    # No prediction (#547): the pooled FJ has no simulated row of its own
    # (a saved FJ is refused, not answered from the pooled logged rows).
    (
        "tsukuba_FJ_pooled_wet_lap10_no_prediction",
        {
            "track": "tsukuba_2000",
            "car": "FJ",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "tsukuba_KKSII_wet_sim_lap10",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "sodegaura_Inferno_dry_lap5",
        {
            "track": "sodegaura",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 22.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "tsukuba_KKSII_warmtire",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 10,
            "track_condition": "dry",
            "ambient_temp_c": 15.0,
            "cold_tire_temp_c": 22.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    # Target-lap-time feature: fast target on a curve-covered bucket, slow
    # target on the same bucket, a third curve-covered bucket (the
    # simulated-lap curves are per corner, so each corner's g2_scale is
    # pinned), and an unknown track: no prediction.
    (
        "tsukuba_KKSII_dry_lap5_target60",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": 60.0,
        },
    ),
    (
        "tsukuba_KKSII_dry_lap5_target68",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": 68.0,
        },
    ),
    (
        "motegi_Inferno_dry_target_per_corner_curve",
        {
            "track": "motegi",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 20.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": 120.0,
        },
    ),
    (
        "unknown_track_KKSII_dry_target_no_prediction",
        {
            "track": "no_such_circuit",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 20.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": 80.0,
        },
    ),
    # Compound-aware K: the fitted compound replaces the pooled K on every
    # corner (one tire per run), an unknown compound falls back to pooled,
    # and the KK-SII's WET compound rides the wet condition chain.
    (
        "sodegaura_Inferno_dry_A050",
        {
            "track": "sodegaura",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 22.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "A050",
        },
    ),
    (
        "sodegaura_Inferno_dry_A052",
        {
            "track": "sodegaura",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 22.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "A052",
        },
    ),
    (
        "sodegaura_Inferno_unknown_compound_pooled",
        {
            "track": "sodegaura",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 22.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "SLICKS9000",
        },
    ),
    (
        "tsukuba_KKSII_wet_compound_WET",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "WET",
        },
    ),
    # A compound with no wet K in the wet takes the car's wet K times the
    # compound's multiplier, not the compound's dry K: the Inferno 86 on the
    # A050, and a raw FJ car on the DRY compound (constants of the pooled FJ).
    (
        "tsukuba_Inferno_wet_A050_car_k_x_multiplier",
        {
            "track": "tsukuba_2000",
            "car": "Inferno 86",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "A050",
        },
    ),
    (
        "tsukuba_KKSII_wet_compound_DRY_car_k_x_multiplier",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
            "compound": "DRY",
        },
    ),
    # Car aliasing: KK-F and KK-SII are pooled as "FJ" at fit time: a raw
    # name reads its own simulated rows and the FJ's constants; the pooled
    # label itself has no rows (no prediction).
    (
        "tsukuba_KKF_alias_dry_lap5",
        {
            "track": "tsukuba_2000",
            "car": "KK-F",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "tsukuba_FJ_pooled_dry_lap5_no_prediction",
        {
            "track": "tsukuba_2000",
            "car": "FJ",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    # Simulated entries: a raw car's simulated dry cell with its simulated
    # out-lap (#377), read at a target and with none; the pace flags under
    # the fastest knot and outside the logged pace; cells that had no logged
    # entry (the Inferno 86 at Suzuka, a formula car at Motegi); a raw car's
    # wet, simulated at its wet fed use; and the pooled FJ's wet: no
    # prediction (no fallback to the dry).
    (
        "tsukuba_KKSII_dry_sim_lap5",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "tsukuba_KKSII_dry_sim_target_in_support",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": None,  # set from the artifact (TARGETS)
        },
    ),
    (
        "tsukuba_KKSII_dry_sim_target_under_fastest_knot",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": None,  # set from the artifact (TARGETS)
        },
    ),
    (
        "tsukuba_KKSII_dry_sim_target_slower_than_support",
        {
            "track": "tsukuba_2000",
            "car": "KK-SII",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 18.0,
            "target_hot_pressure_bar": 1.7,
            "target_lap_time_s": None,  # set from the artifact (TARGETS)
        },
    ),
    (
        "suzuka_Inferno_dry_sim_only",
        {
            "track": "suzuka",
            "car": "Inferno 86",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 20.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "motegi_KKF_dry_sim_only",
        {
            "track": "motegi",
            "car": "KK-F",
            "lap_within_stint": 5,
            "track_condition": "dry",
            "ambient_temp_c": 20.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "suzuka_KKF_wet_sim_only",
        {
            "track": "suzuka",
            "car": "KK-F",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "suzuka_FJ_pooled_wet_no_prediction",
        {
            "track": "suzuka",
            "car": "FJ",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
    (
        "fuji_KKFV2_wet_lap10",
        {
            "track": "fuji",
            "car": "KK-F-V2",
            "lap_within_stint": 10,
            "track_condition": "wet",
            "ambient_temp_c": 15.0,
            "target_hot_pressure_bar": 1.7,
        },
    ),
]

#: Target lap times read off the artifact at regeneration, so that the
#: pace-flag cases stay where they belong whatever the export's knots and
#: support (narrow: a few seconds): from the simulated curve of the case's
#: cell, under its fastest knot, the middle of its support, past its slow end.
TARGETS: dict[str, Callable[[dict], float]] = {
    "tsukuba_KKSII_dry_sim_target_in_support": lambda c: (
        c["support"]["lap_time_min_s"] + c["support"]["lap_time_max_s"]
    )
    / 2,
    "tsukuba_KKSII_dry_sim_target_under_fastest_knot": lambda c: c["lap_time_s"][0] - 10.0,
    "tsukuba_KKSII_dry_sim_target_slower_than_support": lambda c: (
        c["support"]["lap_time_max_s"] + 10.0
    ),
}

#: What a case is there to pin, checked at regeneration so that a case
#: whose label no longer says what the artifact gives fails loudly
#: (``pace_status``, whether it is a prediction at all, the step of the
#: compound K lookup: the last element of every corner's K source). Every
#: case is also held to the artifact's ``entry_coverage`` (``_check``).
EXPECT: dict[str, dict] = {
    "tsukuba_KKSII_dry_sim_target_in_support": {"pace_status": "ok"},
    "tsukuba_KKSII_dry_sim_target_under_fastest_knot": {"pace_status": "no_solution"},
    "tsukuba_KKSII_dry_sim_target_slower_than_support": {"pace_status": "outside_support"},
    # the cells with no simulated row: refused
    "tsukuba_FJ_pooled_dry_lap5_no_prediction": {"no_prediction": True},
    "tsukuba_FJ_pooled_wet_lap10_no_prediction": {"no_prediction": True},
    "suzuka_FJ_pooled_wet_no_prediction": {"no_prediction": True},
    "unknown_track_KKSII_dry_target_no_prediction": {"no_prediction": True},
    # the wet cells answer from their own simulated rows
    "tsukuba_KKSII_wet_sim_lap10": {"no_prediction": False},
    "fuji_KKFV2_wet_lap10": {"no_prediction": False},
    "suzuka_KKF_wet_sim_only": {"no_prediction": False},
    # the compound K: the car's wet K times the multiplier on every corner
    "tsukuba_Inferno_wet_A050_car_k_x_multiplier": {"k_step": CAR_K_X_MULTIPLIER},
    "tsukuba_KKSII_wet_compound_DRY_car_k_x_multiplier": {"k_step": CAR_K_X_MULTIPLIER},
    # the compound's own wet K
    "tsukuba_KKSII_wet_compound_WET": {"k_step": "wet"},
}


def _run_case(label: str, inputs: dict) -> dict:
    scalar_target = inputs["target_hot_pressure_bar"]
    kwargs = {k: v for k, v in inputs.items() if k != "target_hot_pressure_bar"}
    kwargs["target_hot_pressure_bar"] = {c: scalar_target for c in CORNERS}
    try:
        predictions = predict_cold_pressure(**kwargs)
    except NoPrediction:
        # the ports refuse the cell too (no corners, no number)
        return {"label": label, "inputs": inputs, "no_prediction": True}
    any_p = next(iter(predictions.values()))
    return {
        "label": label,
        "inputs": inputs,
        "no_prediction": False,
        "g2_pace_source": any_p.g2_pace_source,
        "pace_status": any_p.pace_status,
        "corners": {
            c: {
                "cold_pressure_bar": predictions[c].cold_pressure_bar,
                "predicted_hot_temp_c": predictions[c].predicted_hot_temp_c,
                "K_source_bucket": list(predictions[c].K_source_bucket),
                # Per corner: the simulated-lap pace curve loads the corners differently.
                "g2_scale": predictions[c].g2_scale,
            }
            for c in CORNERS
        },
    }


def _check(case: dict, coverage: dict[tuple[str, str, str], dict]) -> None:
    """Fail where a case no longer pins what it is there for (:data:`EXPECT`),
    or where it is a prediction and the artifact's ``entry_coverage`` does
    not say the cell is simulated (or the other way round)."""
    label = case["label"]
    inputs = case["inputs"]
    got = {
        "no_prediction": case["no_prediction"],
        "pace_status": case.get("pace_status"),
        # the corners' steps, comma-joined where they differ
        "k_step": ",".join(
            sorted(
                {
                    (cc["K_source_bucket"] or ["prior"])[-1]
                    for cc in case.get("corners", {}).values()
                }
            )
        ),
    }
    for key, want in EXPECT.get(label, {}).items():
        if got[key] != want:
            raise SystemExit(f"{label}: {key} is {got[key]!r}, the case is there for {want!r}")
    cell = coverage.get((inputs["track"], inputs["car"], inputs["track_condition"]))
    simulated = cell is not None and all(cell[k] == "sim" for k in ("heat", "lap_time", "outlap"))
    if simulated == case["no_prediction"]:
        raise SystemExit(
            f"{label}: no_prediction is {case['no_prediction']}, entry_coverage says {cell!r}"
        )


def _with_target(model: dict, label: str, inputs: dict) -> dict:
    """``inputs`` with the target lap time :data:`TARGETS` reads off the
    simulated curve of the case's cell (rounded to 0.1 s, as the
    calculators type it)."""
    if label not in TARGETS:
        return inputs
    row = cell_row(
        model,
        "g2_typ_by_track_car_cond",
        inputs["track"],
        inputs["car"],
        inputs["track_condition"],
    )
    curve = row.get("g2_vs_lap_time") if row else None
    if not curve or "support" not in curve:
        raise SystemExit(f"{label}: the cell has no simulated curve with a support to read")
    return inputs | {"target_lap_time_s": round(TARGETS[label](curve), 1)}


def main() -> None:
    model = json.loads((REPO_ROOT / "data" / "tire_dataset" / "tire_model.json").read_text())
    coverage = {
        (c["track_canonical"], c["car"], c["condition"]): c
        for c in model.get("entry_coverage") or []
    }
    cases_out = [_run_case(label, _with_target(model, label, inputs)) for label, inputs in CASES]
    for case in cases_out:
        _check(case, coverage)
    FIXTURE_PATH.write_text(json.dumps(cases_out, indent=2) + "\n")
    print(f"Wrote {len(cases_out)} cases to {FIXTURE_PATH.relative_to(REPO_ROOT)}")


if __name__ == "__main__":
    main()
