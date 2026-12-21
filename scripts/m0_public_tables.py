"""Export public aggregate CSVs from saved M0 paired consumer scorecards."""

from __future__ import annotations

import argparse
from pathlib import Path
from typing import Any

import pandas as pd
import pyarrow.parquet as pq

from motorsports_data_notebook.telemetry_evaluate import MOTION_METRICS, PRESSURE_METRICS
from motorsports_data_notebook.telemetry_evaluation import _date_uncertainty, _stats

# Allow only public, controlled categories from the M0 consumer definitions and
# committed car/layout registry. Other labels are pooled as "other"; the raw
# labels (and all reasons, row identifiers and provenance) never enter a CSV.
LABELS = {
    "car": {"Inferno 86", "KK-SII", "KK-F", "KK-F-V2", "EK9", "RX8", "718 Cayman", "SFJ"},
    "layout": {
        "fuji_gp",
        "fuji_short",
        "sodegaura",
        "tsukuba_2000",
        "suzuka_full",
        "suzuka_west",
        "suzuka_east",
        "motegi_full",
        "motegi_east",
        "minami",
        "okayama_gp",
    },
    "condition": {"dry", "wet", "unknown"},
    "wheel": {"fl", "fr", "rl", "rr"},
    "pace_band": {"below_P75", "P75", "P90", "P95", "unknown"},
    "phase": {"pit_exit", "first_lap", "session inventory"},
    "configuration": {"first engine", "second engine", "engine", "KK-F", "KK-F-V2", "unknown"},
    "maneuver": {"complete lap"},
}
ARMS = {
    "pressure": {
        "calculator",
        "table",
        "direct",
        "direct_setup",
        "served",
        "pressure_inventory",
        "served:committee",
        "served:sim_outlap",
        "served:raw_rows",
        "served:shipping_unrounded",
        "served:shipping",
    },
    "motion": {"reference"},
}
METRICS = {"pressure": PRESSURE_METRICS, "motion": MOTION_METRICS}
GROUPS = {
    "summary": (),
    "wheel": ("wheel",),
    "car": ("car",),
    "circuit": ("layout",),
    "condition": ("condition",),
    "configuration": ("configuration",),
    "cell": ("car", "layout", "condition", "wheel"),
}
PRESSURE_GROUPS = GROUPS | {
    "pace": ("pace_band",),
    "warmup_lap": ("lap_from_start",),
    "phase": ("phase",),
}
MOTION_GROUPS = GROUPS | {"maneuver": ("maneuver",), "car_circuit": ("car", "layout")}

# Read only the fields needed for the aggregates and date-level uncertainty.
# Session and date values are used internally for support counts and pairing.
COLUMNS = [
    "metric",
    "arm",
    "session",
    "date",
    *LABELS,
    "lap_from_start",
    "status_before",
    "status_after",
    "target_changed",
    "pair_status",
    "residual_before",
    "residual_after",
    "mae_delta",
    "target_before",
    "prediction_after",
]
STAT_NAMES = ("mae", "bias", "rmse", "p95_abs")
STATUSES = ("scored", "excluded", "missing_target", "failed", "absent")


def _public_labels(pairs: pd.DataFrame, kind: str) -> pd.DataFrame:
    if not pairs["metric"].isin(METRICS[kind]).all() or not pairs["arm"].isin(ARMS[kind]).all():
        raise ValueError("unregistered M0 metric or arm in comparison")
    rows = pairs.copy()
    for dim, allowed in LABELS.items():
        labels = rows[dim].fillna("")
        rows[dim] = labels.where(labels.isin(allowed | {""}), "other")
    # A horizon is a small nonnegative lap count, not a recording identifier.
    laps = rows["lap_from_start"].fillna("")
    rows["lap_from_start"] = laps.where(laps.str.fullmatch(r"(?:0|[1-9][0-9]{0,2})?"), "other")
    return rows


def _paired_errors(rows: pd.DataFrame, prefix: str) -> dict[str, Any]:
    first, last = (_stats(rows[f"residual_{side}"]) for side in ("before", "after"))
    result: dict[str, Any] = {
        f"{prefix}_scored": len(rows),
        f"{prefix}_sessions": rows["session"].nunique(),
    }
    for stat in STAT_NAMES:
        result[f"{prefix}_{stat}_before"] = first[stat]
        result[f"{prefix}_{stat}_after"] = last[stat]
        result[f"{prefix}_{stat}_delta"] = last[stat] - first[stat] if len(rows) else None
    result.update({f"{prefix}_{key}": value for key, value in _date_uncertainty(rows).items()})
    return result


def _summary(rows: pd.DataFrame, metric: str) -> dict[str, Any]:
    result: dict[str, Any] = {
        "rows": len(rows),
        "target_changed": int(rows["target_changed"].sum()),
    }
    counts = rows["pair_status"].value_counts()
    for status, name in (
        ("lost", "lost"),
        ("added", "gained"),
        ("changed_target", "target_changed_scored"),
    ):
        result[name] = int(counts.get(status, 0))
    for side in ("before", "after"):
        statuses = rows[f"status_{side}"]
        present = rows[statuses.ne("absent")]
        result[f"present_{side}"] = len(present)
        result[f"sessions_{side}"] = present["session"].nunique()
        result[f"dates_{side}"] = present.loc[present["date"].ne(""), "date"].nunique()
        for status in STATUSES:
            result[f"{status}_{side}"] = int(statuses.eq(status).sum())
        result[f"available_{side}"] = (
            result[f"scored_{side}"] / len(present) if len(present) else None
        )

    # Scorecard common pairs use equivalent targets. Joint pairs additionally
    # include changed targets, which matters for pressure-derived temperature.
    common = rows[rows["pair_status"].eq("common")]
    joint = rows[rows["pair_status"].isin(["common", "changed_target"])]
    result.update(_paired_errors(common, "common"))
    result.update(_paired_errors(joint, "joint"))
    if metric == "warmup_gas":
        fixed_residual = joint["prediction_after"] - joint["target_before"]
        fixed = _stats(fixed_residual)
        fixed_delta = fixed_residual.abs() - joint["residual_before"].abs()
        result.update(
            {
                f"fixed_target_{key}": value
                for key, value in _date_uncertainty(joint.assign(mae_delta=fixed_delta)).items()
            }
        )
        result.update({f"fixed_target_{name}_after": fixed[name] for name in STAT_NAMES})
        result["mae_delta_prediction"] = (
            fixed["mae"] - result["joint_mae_before"] if len(joint) else None
        )
        result["mae_delta_target"] = (
            result["joint_mae_after"] - fixed["mae"] if len(joint) else None
        )
    return result


def tables(pairs: pd.DataFrame, kind: str) -> dict[str, pd.DataFrame]:
    """Aggregate the union of paired rows, grouped by the scorecard's baseline labels."""
    rows = _public_labels(pairs, kind)
    groups = PRESSURE_GROUPS if kind == "pressure" else MOTION_GROUPS
    output = {}
    for name, dims in groups.items():
        keys = ["metric", "arm", *dims]
        records = []
        for group, own in rows.groupby(keys, sort=True):
            metric = str(group[0])
            records.append(
                dict(zip(keys, group))
                | {"unit": METRICS[kind][metric].unit}
                | _summary(own, metric)
            )
        output[f"{kind}_{name}.csv"] = pd.DataFrame(records)
    return output


def export(arm: Path, output: Path) -> None:
    frames = {}
    for kind in METRICS:
        pairs = pq.read_table(
            arm / f"{kind}_comparison" / "pairs.parquet", columns=COLUMNS
        ).to_pandas()
        frames.update(tables(pairs, kind))
    output.mkdir(parents=True, exist_ok=False)
    for name, frame in frames.items():
        frame.to_csv(output / name, index=False)


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--arm", type=Path, required=True, help="M0 arm with both saved comparisons"
    )
    parser.add_argument("--output", type=Path, required=True, help="new directory for public CSVs")
    args = parser.parse_args()
    export(args.arm, args.output)


if __name__ == "__main__":
    main()
