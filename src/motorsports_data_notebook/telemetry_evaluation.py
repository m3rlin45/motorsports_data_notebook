"""Versioned observation scorecards shared by telemetry consumers (#800)."""

from __future__ import annotations

import hashlib
import json
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Any

import numpy as np
import pandas as pd
import pyarrow.parquet as pq

SCHEMA_VERSION = 1
KEYS = ["metric", "arm", "observation_id"]
DIMENSIONS = [
    "session",
    "date",
    "car",
    "layout",
    "configuration",
    "condition",
    "wheel",
    "stint",
    "lap",
    "lap_from_start",
    "phase",
    "installation",
    "section",
    "maneuver",
    "pace_band",
    "fold",
    "draw",
]
STATUS = {"scored", "excluded", "missing_target", "failed"}
GROUPS = [
    (),
    ("wheel",),
    ("car",),
    ("layout",),
    ("condition",),
    ("pace_band",),
    ("lap_from_start",),
    ("phase",),
    ("maneuver",),
    ("configuration",),
    ("car", "layout", "condition", "wheel"),
    ("installation", "section", "wheel"),
    ("draw",),
    ("session",),
    ("date",),
]


@dataclass(frozen=True)
class Metric:
    quantity: str
    unit: str
    mode: str
    target: str
    target_kind: str
    inputs: tuple[str, ...]
    horizon: str
    baseline: str
    tolerance: float
    cost: str
    target_atol: float = 0.0
    input_sources: tuple[str, ...] = ()
    target_sources: tuple[str, ...] = ()

    def __post_init__(self) -> None:
        if self.mode not in {
            "analytic",
            "conditional",
            "forward",
            "tire_fit",
            "setup_change",
            "parity",
        }:
            raise ValueError(f"invalid evaluation mode {self.mode!r}")
        if self.target_kind not in {"independent", "inferred", "parity", "observed"}:
            raise ValueError(f"invalid target kind {self.target_kind!r}")
        if self.target in self.inputs:
            raise ValueError(f"target reused as model input: {self.target}")
        if self.target_kind == "independent":
            if not self.target_sources:
                raise ValueError("independent target requires source lineage")
            if set(self.input_sources) & set(self.target_sources):
                raise ValueError("independent target shares upstream input sources")
        if not all((self.quantity, self.unit, self.target, self.horizon, self.baseline, self.cost)):
            raise ValueError("metric description is incomplete")
        if not np.isfinite(self.tolerance) or self.tolerance < 0:
            raise ValueError("tolerance must be finite and nonnegative")
        if not np.isfinite(self.target_atol) or self.target_atol < 0:
            raise ValueError("target_atol must be finite and nonnegative")


@dataclass(frozen=True)
class Parameter:
    name: str
    units: str
    value: Any
    evidence: str
    support: str
    uncertainty: str
    configuration: str
    status: str

    def __post_init__(self) -> None:
        if self.status not in {"measured", "fitted", "assumed", "unresolved"}:
            raise ValueError(f"unknown parameter status {self.status!r}")
        if not all(
            (
                self.name,
                self.units,
                self.evidence,
                self.support,
                self.uncertainty,
                self.configuration,
            )
        ):
            raise ValueError("parameter evidence is incomplete")


@dataclass(frozen=True)
class Run:
    release_id: str
    calibration_id: str
    model_revision: str
    selection_version: str
    split: str
    settings: dict[str, Any]
    input_digests: dict[str, str]
    command: str
    runtime_s: float
    metrics: dict[str, Metric]
    parameters: tuple[Parameter, ...] = ()
    provenance: dict[str, Any] = field(default_factory=dict)

    def __post_init__(self) -> None:
        if not all(
            (
                self.release_id,
                self.calibration_id,
                self.model_revision,
                self.selection_version,
                self.split,
                self.command,
                self.input_digests,
                self.metrics,
            )
        ):
            raise ValueError("run provenance is incomplete")
        if not np.isfinite(self.runtime_s) or self.runtime_s < 0:
            raise ValueError("runtime_s must be finite and nonnegative")


def digest(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def observation_id(*parts: object) -> str:
    """Stable structured identity; delimiters within names cannot collide."""
    return json.dumps(parts, ensure_ascii=False, separators=(",", ":"), allow_nan=False)


def validate_rows(rows: pd.DataFrame, run: Run) -> pd.DataFrame:
    required = set(KEYS + ["status", "reason", "target", "prediction", "session", "date"])
    if missing := required - set(rows.columns):
        raise ValueError(f"missing observation columns: {sorted(missing)}")
    rows = rows.copy()
    if rows[KEYS].isna().any().any() or rows.duplicated(KEYS).any():
        raise ValueError("null or duplicated observation key")
    if set(rows["metric"]) - set(run.metrics):
        raise ValueError("unregistered metric")
    if set(rows["status"]) - STATUS:
        raise ValueError("unregistered status")
    for column in ("target", "prediction"):
        rows[column] = pd.to_numeric(rows[column], errors="raise").astype(float)
    scored = rows["status"] == "scored"
    if not np.isfinite(rows.loc[scored, ["target", "prediction"]]).all().all():
        raise ValueError("scored observations require finite targets and predictions")
    if rows.loc[~scored, "reason"].fillna("").eq("").any():
        raise ValueError("unscored observations require an exclusion or failure reason")
    for dim in DIMENSIONS:
        if dim not in rows:
            rows[dim] = ""
        rows[dim] = rows[dim].fillna("").astype(str)
    return rows.sort_values(KEYS).reset_index(drop=True)


def write_bundle(directory: Path, run: Run, rows: pd.DataFrame) -> None:
    directory.mkdir(parents=True, exist_ok=True)
    rows = validate_rows(rows, run)
    rows.to_parquet(directory / "observations.parquet", index=False)
    manifest = {
        "schema_version": SCHEMA_VERSION,
        "run": asdict(run),
        "observations_sha256": digest(directory / "observations.parquet"),
    }
    (directory / "run.json").write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n")


def read_bundle(directory: Path) -> tuple[Run, pd.DataFrame]:
    manifest = json.loads((directory / "run.json").read_text())
    if manifest["schema_version"] != SCHEMA_VERSION:
        raise ValueError("incompatible evaluation schema version")
    path = directory / "observations.parquet"
    if digest(path) != manifest["observations_sha256"]:
        raise ValueError("observation digest does not match manifest")
    raw = manifest["run"]
    raw["metrics"] = {
        key: Metric(
            **(
                value
                | {
                    "inputs": tuple(value["inputs"]),
                    "input_sources": tuple(value["input_sources"]),
                    "target_sources": tuple(value["target_sources"]),
                }
            )
        )
        for key, value in raw["metrics"].items()
    }
    raw["parameters"] = tuple(Parameter(**value) for value in raw["parameters"])
    run = Run(**raw)
    return run, validate_rows(pq.read_table(path).to_pandas(), run)


def _stats(residual: pd.Series) -> dict[str, Any]:
    if residual.empty:
        return {"n": 0, "bias": None, "mae": None, "rmse": None, "p95_abs": None}
    return {
        "n": len(residual),
        "bias": float(residual.mean()),
        "mae": float(residual.abs().mean()),
        "rmse": float(np.sqrt((residual**2).mean())),
        "p95_abs": float(residual.abs().quantile(0.95)),
    }


def _date_uncertainty(common: pd.DataFrame) -> dict:
    # Each session contributes one mean across its observations and repeated draws.
    # Each independent date contributes one mean across its sessions.
    sessions = common[common["date"] != ""].groupby(["date", "session"])["mae_delta"].mean()
    dates = sessions.groupby(level="date").mean()
    return {
        "dates": len(dates),
        "mean_session_mae_delta_by_date": float(dates.mean()) if len(dates) else None,
        "date_se": float(dates.std(ddof=1) / np.sqrt(len(dates))) if len(dates) > 1 else None,
        "support": "sparse" if len(dates) < 3 else "date-clustered",
    }


def _paired_groups(pairs: pd.DataFrame, run: Run) -> list[dict]:
    results = []
    for dimensions in GROUPS:
        for group, own in pairs.groupby([*KEYS[:2], *dimensions], sort=True):
            metric, arm, *values = (str(value) for value in group)
            common = own[own["pair_status"] == "common"]
            a = own[own["status_before"] == "scored"]
            b = own[own["status_after"] == "scored"]
            before, after = _stats(common["residual_before"]), _stats(common["residual_after"])
            count = own["pair_status"].value_counts()
            present_a = own["status_before"] != "absent"
            present_b = own["status_after"] != "absent"
            delta: dict[str, Any] = {
                key: after[key] - before[key] if len(common) else None
                for key in ("mae", "bias", "rmse", "p95_abs")
            }
            tolerance = run.metrics[metric].tolerance
            failures_a = int((own["status_before"] == "failed").sum())
            failures_b = int((own["status_after"] == "failed").sum())
            results.append(
                {
                    "metric": metric,
                    "arm": arm,
                    "dimensions": dict(zip(dimensions, values)),
                    "unit": run.metrics[metric].unit,
                    "pairs": {str(k): int(v) for k, v in count.items()},
                    "row_membership": {
                        str(k): int(v) for k, v in own["row_membership"].value_counts().items()
                    },
                    "changed_targets": int(own["target_changed"].sum()),
                    "before": before,
                    "after": after,
                    "delta": delta,
                    "all_before": _stats(a["residual_before"]),
                    "all_after": _stats(b["residual_after"]),
                    "available_before": len(a) / int(present_a.sum()) if present_a.any() else None,
                    "available_after": len(b) / int(present_b.sum()) if present_b.any() else None,
                    "failure_rate_before": (
                        failures_a / int(present_a.sum()) if present_a.any() else None
                    ),
                    "failure_rate_after": (
                        failures_b / int(present_b.sum()) if present_b.any() else None
                    ),
                    "failure_count_before": failures_a,
                    "failure_count_after": failures_b,
                    "exclusion_reasons_before": {
                        str(k): int(v)
                        for k, v in own.loc[
                            present_a & (own["status_before"] != "scored"), "reason_before"
                        ]
                        .value_counts()
                        .items()
                    },
                    "exclusion_reasons_after": {
                        str(k): int(v)
                        for k, v in own.loc[
                            present_b & (own["status_after"] != "scored"), "reason_after"
                        ]
                        .value_counts()
                        .items()
                    },
                    "decline": bool(
                        count.get("lost", 0)
                        or failures_b > failures_a
                        or (
                            len(common)
                            and (
                                delta["mae"] > tolerance
                                or delta["rmse"] > tolerance
                                or delta["p95_abs"] > tolerance
                                or abs(after["bias"]) - abs(before["bias"]) > tolerance
                            )
                        )
                    ),
                    "any_error_increase": bool(
                        len(common)
                        and (
                            delta["mae"] > 0
                            or delta["rmse"] > 0
                            or delta["p95_abs"] > 0
                            or abs(after["bias"]) > abs(before["bias"])
                        )
                    ),
                    **_date_uncertainty(common),
                }
            )
    return results


def compare(
    before: Run, before_rows: pd.DataFrame, after: Run, after_rows: pd.DataFrame
) -> tuple[dict, pd.DataFrame]:
    """Compare only identical definitions and frozen settings; retain all supplied outcomes."""
    if (before.selection_version, before.split, before.metrics, before.settings) != (
        after.selection_version,
        after.split,
        after.metrics,
        after.settings,
    ):
        raise ValueError("incompatible evaluation definitions, split, or settings")
    before_rows = validate_rows(before_rows, before)
    after_rows = validate_rows(after_rows, after)
    pair = before_rows.merge(after_rows, on=KEYS, how="outer", suffixes=("_before", "_after"))
    for dimension in DIMENSIONS:
        a, b = pair[f"{dimension}_before"], pair[f"{dimension}_after"]
        pair[dimension] = a.combine_first(b)
        # Group by the baseline strata, and keep changed labels visible in the row export.
        if dimension in {"fold", "draw"} and (a.notna() & b.notna() & (a != b)).any():
            raise ValueError(f"incompatible frozen {dimension} assignment")
    for suffix in ("before", "after"):
        pair[f"status_{suffix}"] = pair[f"status_{suffix}"].fillna("absent")
        pair[f"residual_{suffix}"] = pair[f"prediction_{suffix}"] - pair[f"target_{suffix}"]
    a_ok = pair["status_before"] == "scored"
    b_ok = pair["status_after"] == "scored"
    both = a_ok & b_ok
    atol = pair["metric"].map({key: value.target_atol for key, value in before.metrics.items()})
    # A changed target is an observation change even if the residual happens to agree.
    before_present = pair["status_before"] != "absent"
    after_present = pair["status_after"] != "absent"
    pair["row_membership"] = np.select(
        [before_present & after_present, before_present, after_present],
        ["both", "before_only", "after_only"],
        default="absent",
    )
    difference = (pair["target_after"] - pair["target_before"]).abs() > atol
    validity_changed = pair["target_before"].notna() != pair["target_after"].notna()
    pair["target_changed"] = before_present & after_present & (difference | validity_changed)
    changed = both & pair["target_changed"]
    pair["pair_status"] = np.select(
        [changed, both, a_ok, b_ok],
        ["changed_target", "common", "lost", "added"],
        default="unscored",
    )
    pair["target_delta"] = pair["target_after"] - pair["target_before"]
    pair["prediction_delta"] = pair["prediction_after"] - pair["prediction_before"]
    pair["mae_delta"] = pair["residual_after"].abs() - pair["residual_before"].abs()
    summary = {
        "schema_version": SCHEMA_VERSION,
        "before": asdict(before),
        "after": asdict(after),
        "rows_before": len(before_rows),
        "rows_after": len(after_rows),
        "runtime_delta_s": after.runtime_s - before.runtime_s,
        "groups": _paired_groups(pair, before),
    }
    return summary, pair


def compare_bundles(before: Path, after: Path, output: Path) -> dict:
    first, a = read_bundle(before)
    second, b = read_bundle(after)
    report, pairs = compare(first, a, second, b)
    output.mkdir(parents=True, exist_ok=True)
    pairs.to_parquet(output / "pairs.parquet", index=False)
    report["pairs_sha256"] = digest(output / "pairs.parquet")
    (output / "report.json").write_text(json.dumps(report, indent=2, sort_keys=True) + "\n")
    return report
