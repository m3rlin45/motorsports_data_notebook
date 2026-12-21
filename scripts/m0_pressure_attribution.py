"""Diagnose warmup and pressure changes using an existing M0 paired scorecard."""

from __future__ import annotations

import argparse
import json
from pathlib import Path

import numpy as np
import pandas as pd
import pyarrow.parquet as pq

from motorsports_data_notebook.telemetry_evaluation import digest

ATOL = 1e-8
FACTOR_ATOL = 1e-12  # bar/K
KELVIN = 273.15
KEYS = ["arm", "observation_id"]
DIMS = [
    "session",
    "date",
    "wheel",
    "phase",
    "lap_from_start",
    "lap",
    "fold",
    "draw",
    "car",
    "layout",
    "condition",
    "pace_band",
]
INPUTS = [
    "anchor_s",
    "anchor_pressure_bar",
    "anchor_temperature_c",
    "heat_input",
    "heat_duration_s",
    "raw_tpms_temperature_c",
]
DELTAS = [
    "warmup_target_delta",
    "warmup_prediction_delta",
    "pressure_target_delta",
    "pressure_prediction_delta",
    *[f"{name}_delta" for name in INPUTS],
    "factor_delta",
    "anchor_factor_delta",
    "speed_factor_delta",
    "pressure_prediction_temperature_term",
    "pressure_prediction_factor_term",
    "pressure_target_temperature_term",
    "pressure_target_factor_term",
]
FLAGS = [
    "warmup_common",
    "pressure_common",
    "warmup_target_changed",
    "pressure_target_changed",
    "warmup_prediction_changed",
    "pressure_prediction_changed",
    "warmup_reason_changed",
    "pressure_reason_changed",
    "anchor_changed",
    "horizon_changed",
    "heat_input_changed",
    "heat_duration_s_changed",
    "joint_common",
    "factor_supported",
    "factor_inconsistent",
]


def _changed(a: pd.Series, b: pd.Series) -> pd.Series:
    return pd.Series(~np.isclose(a, b, atol=ATOL, rtol=0, equal_nan=True), index=a.index)


def diagnose(pairs: pd.DataFrame) -> pd.DataFrame:
    """Retain the union of pressure/gas identities, including unscored rows."""
    frames = []
    for metric, label in (("warmup_gas", "warmup"), ("hot_pressure", "pressure")):
        own = pairs.loc[pairs["metric"] == metric].drop(columns="metric")
        if own.empty:
            raise ValueError(f"missing {metric} pairs")
        frames.append(own.set_index(KEYS).add_prefix(f"{label}_"))
    rows = frames[0].join(frames[1], how="outer", validate="one_to_one")
    # The pressure and gas exports come from the same native validation row.
    # Keep their joined fields even for excluded/missing rows and inventory.
    for col in DIMS + [
        f"{d}_{side}" for d in ["phase", "lap_from_start", *INPUTS] for side in ("before", "after")
    ]:
        a, b = rows[f"warmup_{col}"], rows[f"pressure_{col}"]
        if (a.notna() & b.notna() & a.ne(b)).any():
            raise ValueError(f"pressure and warmup pairs disagree on {col}")
        rows[col] = a.combine_first(b)

    for label in ("warmup", "pressure"):
        first, last = (
            rows[f"{label}_status_{side}"].fillna("absent") for side in ("before", "after")
        )
        rows[f"{label}_status_before"] = first
        rows[f"{label}_status_after"] = last
        present = first.ne("absent") & last.ne("absent")
        common = first.eq("scored") & last.eq("scored")
        rows[f"{label}_common"] = common
        rows[f"{label}_target_changed"] = rows[f"{label}_target_changed"].eq(True)
        rows[f"{label}_reason_changed"] = present & (
            rows[f"{label}_reason_before"].fillna("").ne(rows[f"{label}_reason_after"].fillna(""))
        )
        for col in ("target", "prediction"):
            rows[f"{label}_{col}_delta"] = (
                rows[f"{label}_{col}_after"] - rows[f"{label}_{col}_before"]
            ).where(common)
        rows[f"{label}_prediction_changed"] = common & _changed(
            rows[f"{label}_prediction_before"], rows[f"{label}_prediction_after"]
        )
        for name, prediction, target in (
            ("before", "before", "before"),
            ("after_fixed_target", "after", "before"),
            ("after", "after", "after"),
        ):
            rows[f"{label}_error_{name}"] = (
                rows[f"{label}_prediction_{prediction}"] - rows[f"{label}_target_{target}"]
            ).where(common)

    present = (
        rows["warmup_status_before"].ne("absent") | rows["pressure_status_before"].ne("absent")
    ) & (rows["warmup_status_after"].ne("absent") | rows["pressure_status_after"].ne("absent"))
    common_inputs = rows["warmup_common"] | rows["pressure_common"]
    for name in INPUTS:
        a, b = rows[f"{name}_before"], rows[f"{name}_after"]
        rows[f"{name}_delta"] = (b - a).where(common_inputs)
        rows[f"{name}_changed"] = present & _changed(a, b)
    rows["anchor_changed"] = (
        rows["anchor_s_changed"]
        | rows["anchor_pressure_bar_changed"]
        | rows["anchor_temperature_c_changed"]
        | (present & rows["phase_before"].fillna("").ne(rows["phase_after"].fillna("")))
    )
    rows["horizon_changed"] = present & rows["lap_from_start_before"].fillna("").ne(
        rows["lap_from_start_after"].fillna("")
    )

    joint = rows["warmup_common"] & rows["pressure_common"]
    rows["joint_common"] = joint
    supported = joint.copy()
    for side in ("before", "after"):
        for quantity in ("prediction", "target"):
            temp = rows[f"warmup_{quantity}_{side}"] + KELVIN
            pressure = rows[f"pressure_{quantity}_{side}"] + 1.0
            physical = np.isfinite(temp) & np.isfinite(pressure) & (temp > 0) & (pressure > 0)
            factor = pressure.where(physical) / temp.where(physical)
            rows[f"{quantity}_factor_{side}"] = factor.where(joint)
            supported &= physical
    rows["factor_supported"] = supported
    difference = pd.concat(
        [
            (rows[f"prediction_factor_{s}"] - rows[f"target_factor_{s}"]).abs()
            for s in ("before", "after")
        ],
        axis=1,
    ).max(axis=1)
    rows["factor_disagreement"] = difference.where(supported)
    rows["factor_inconsistent"] = supported & (difference > FACTOR_ATOL)
    consistent = supported & ~rows["factor_inconsistent"]
    rows["factor_delta"] = (
        rows["prediction_factor_after"] - rows["prediction_factor_before"]
    ).where(consistent)

    # F = absolute pressure / absolute temperature. Decompose each pressure
    # change along the path from old temperature to new, then old F to new F.
    # Only interpret F as the common anchor/speed factor when the identity
    # holds for both the observed and predicted temperatures.
    for quantity in ("prediction", "target"):
        f_old = rows[f"{quantity}_factor_before"]
        f_new = rows[f"{quantity}_factor_after"]
        rows[f"pressure_{quantity}_temperature_term"] = (
            f_old * rows[f"warmup_{quantity}_delta"]
        ).where(consistent)
        rows[f"pressure_{quantity}_factor_term"] = (
            (rows[f"warmup_{quantity}_after"] + KELVIN) * (f_new - f_old)
        ).where(consistent)

    # Further distinguish the anchor ratio from the inferred speed correction.
    for side in ("before", "after"):
        temp = rows[f"anchor_temperature_c_{side}"] + KELVIN
        pressure = rows[f"anchor_pressure_bar_{side}"] + 1.0
        physical = np.isfinite(temp) & np.isfinite(pressure) & (temp > 0) & (pressure > 0)
        anchor = pressure.where(physical & consistent) / temp.where(physical & consistent)
        rows[f"anchor_factor_{side}"] = anchor
        rows[f"speed_factor_{side}"] = rows[f"prediction_factor_{side}"] / anchor
    for name in ("anchor_factor", "speed_factor"):
        rows[f"{name}_delta"] = rows[f"{name}_after"] - rows[f"{name}_before"]

    result = rows.reset_index()
    # Numeric lap order makes the first divergence easy to find within a session.
    return result.sort_values(
        ["session", "wheel", "arm", "lap", "draw", "fold"],
        key=lambda c: pd.to_numeric(c, errors="coerce") if c.name in {"lap", "draw", "fold"} else c,
        ignore_index=True,
    )


def _delta(values: pd.Series) -> dict:
    v = values.dropna()
    return {
        "n": len(v),
        "mean": float(v.mean()) if len(v) else None,
        "mean_abs": float(v.abs().mean()) if len(v) else None,
        "max_abs": float(v.abs().max()) if len(v) else None,
    }


def _errors(residual: pd.Series) -> dict:
    v = residual.dropna()
    return {
        "n": len(v),
        "bias": float(v.mean()) if len(v) else None,
        "mae": float(v.abs().mean()) if len(v) else None,
        "rmse": float(np.sqrt((v**2).mean())) if len(v) else None,
        "p95_abs": float(v.abs().quantile(0.95)) if len(v) else None,
    }


def _summary(rows: pd.DataFrame) -> dict:
    common = rows[rows["warmup_common"] | rows["pressure_common"]]
    dates = int(common.loc[common["date"].ne(""), "date"].nunique())
    result: dict = {
        "rows": len(rows),
        "sessions_with_common_scores": int(common["session"].nunique()),
        "dates_with_common_scores": dates,
        "sparse_dates": dates < 3,
        "counts": {name: int(rows[name].sum()) for name in FLAGS},
        "changes": {name: _delta(rows[name]) for name in DELTAS + ["factor_disagreement"]},
        "coverage": {},
        "errors": {},
    }
    for label in ("warmup", "pressure"):
        # Status transitions retain gains, losses, failures and absent rows.
        statuses = rows[f"{label}_status_before"] + " -> " + rows[f"{label}_status_after"]
        result["coverage"][label] = {str(k): int(v) for k, v in statuses.value_counts().items()}
        stats: dict = {
            name: _errors(rows[f"{label}_error_{name}"])
            for name in ("before", "after_fixed_target", "after")
        }
        first, fixed, last = (
            stats[name]["mae"] for name in ("before", "after_fixed_target", "after")
        )
        stats["mae_delta_prediction"] = (
            fixed - first if fixed is not None and first is not None else None
        )
        stats["mae_delta_target"] = last - fixed if last is not None and fixed is not None else None
        result["errors"][label] = stats
    return result


def summarize(rows: pd.DataFrame) -> dict:
    """Public aggregates; no session identifiers, dates, or raw exclusion text."""
    result = {}
    for name, dims in (
        ("overall", ["arm"]),
        ("by_lap", ["arm", "lap_from_start"]),
        ("by_wheel_phase_lap", ["arm", "wheel", "phase", "lap_from_start"]),
        ("by_cell", ["arm", "car", "layout", "condition", "wheel"]),
        ("by_pace_band", ["arm", "pace_band"]),
    ):
        groups = []
        for key, own in rows.groupby(dims, sort=False, dropna=False):
            dimensions = dict(zip(dims, key))
            groups.append({"dimensions": dimensions, **_summary(own)})
        groups.sort(
            key=lambda group: tuple(
                int(value or 0) if dim == "lap_from_start" else value
                for dim, value in group["dimensions"].items()
            )
        )
        result[name] = groups
    return result


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--pairs", type=Path, required=True, help="pressure comparison pairs.parquet"
    )
    parser.add_argument("--output", type=Path, required=True, help="new directory for diagnostics")
    args = parser.parse_args()
    pairs = pq.read_table(args.pairs).to_pandas()
    rows = diagnose(pairs)
    summary = {"pairs_sha256": digest(args.pairs), **summarize(rows)}
    args.output.mkdir(mode=0o700, parents=True, exist_ok=False)
    rows.to_parquet(args.output / "row_diagnostics.parquet", index=False)
    (args.output / "summary.json").write_text(json.dumps(summary, allow_nan=False) + "\n")


if __name__ == "__main__":
    main()
