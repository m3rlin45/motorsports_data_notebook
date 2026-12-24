"""Paired before-and-after errors, in each metric's own units."""

from __future__ import annotations

import os
import subprocess
from pathlib import Path

import numpy as np
import pandas as pd

from .gates import GateItem, GateReport, md_table


def with_revision(frame: pd.DataFrame) -> pd.DataFrame:
    revision = os.getenv("GITHUB_SHA", "unknown")
    try:
        revision = subprocess.check_output(
            ["sl", "id", "--debug", "-i"], cwd=Path(__file__).resolve().parents[4], text=True
        ).strip()
    except (OSError, subprocess.CalledProcessError):
        pass
    return frame.assign(revision=revision)


def save_rows(frame: pd.DataFrame, path: Path) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with_revision(frame).to_parquet(path)


def clustered_se(values: pd.Series, clusters: pd.Series) -> float:
    n, groups = len(values), clusters.nunique()
    if groups < 2:
        return float("nan")
    sums = (values - values.mean()).groupby(clusters).sum()
    return float(np.sqrt(groups / (groups - 1) * float((sums**2).sum())) / n)


def compare(
    a: pd.DataFrame, b: pd.DataFrame, names: tuple[str, str], limits: dict[str, float] | None = None
) -> GateReport:
    """Residual rows keyed by fold, session, lap, corner and metric; targets and inputs
    name the quantities predicted and supplied, respectively (comma-separated inputs).
    """
    keys = ["fold", "session_id", "lap_num", "corner", "metric"]
    for col in ("draw", "seed", "n_per_bucket", "kind"):
        if (col in a) != (col in b):
            raise ValueError(f"both runs must supply {col}")
        if col in a:
            keys.append(col)
    dims = ["raw_car", "track", "condition", "date", "target"]
    for run in (a, b):
        if run[keys + dims + ["inputs"]].isna().any().any() or run.duplicated(keys).any():
            raise ValueError("missing row identity, metadata or duplicate score row")
        if any(t in {s.strip() for s in i.split(",")} for t, i in zip(run.target, run.inputs)):
            raise ValueError("a score uses its own target as an input")
    both = a[keys + dims + ["residual"]].merge(
        b[keys + dims + ["residual"]], on=keys, how="outer", indicator=True, suffixes=("_a", "_b")
    )
    paired = both[both["_merge"] == "both"]
    if any((paired[f"{c}_a"] != paired[f"{c}_b"]).any() for c in dims):
        raise ValueError("paired rows disagree on score metadata")
    rep = GateReport("FHC", f"{names[1]} against {names[0]}")
    rep.notes.append("MAE, bias and change in MAE on finite paired rows, in the metric's units.")
    for name, run in zip(names, (a, b)):
        rep.notes.append(
            f"{name}: revisions " + ", ".join(run.get("revision", pd.Series(["unknown"])).unique())
        )
    newly_failed = paired[np.isfinite(paired.residual_a) & ~np.isfinite(paired.residual_b)]
    for title, rows, passed in (
        ("Added", both[both["_merge"] == "right_only"], None),
        ("Lost", both[both["_merge"] == "left_only"], False),
        ("Failed in a", a[~np.isfinite(a["residual"])], None),
        ("Failed in b", b[~np.isfinite(b["residual"])], None),
        ("Newly failed", newly_failed, False),
    ):
        detail = md_table(rows[keys]) if len(rows) else ""
        rep.items.append(
            GateItem(title, passed if len(rows) else True, str(len(rows)), detail=detail)
        )
    good = paired[np.isfinite(paired.residual_a) & np.isfinite(paired.residual_b)].copy()
    rep.items.append(GateItem("Finite paired rows", bool(len(good)), str(len(good))))
    good = good.rename(columns={f"{c}_a": c for c in dims})
    good = good.assign(delta=good.residual_b.abs() - good.residual_a.abs())
    by_metric = ["metric"] + (["kind"] if "kind" in keys else [])
    for by in [
        [],
        ["raw_car"],
        ["track"],
        ["condition"],
        ["corner"],
        ["raw_car", "track"],
        ["raw_car", "condition"],
        ["raw_car", "track", "condition", "corner"],
    ]:
        for group, rows in good.groupby(by_metric + by, sort=True):
            metric = group[0]
            delta = float(rows.delta.mean())
            limit = None if limits is None else limits[metric]
            date_se = clustered_se(rows.delta, rows.date)
            per = rows.groupby(["session_id", "date"]).delta.mean()
            detail = (
                f"{len(rows)} rows, {rows.date.nunique()} dates; "
                f"MAE {rows.residual_a.abs().mean():.6g} → {rows.residual_b.abs().mean():.6g}; "
                f"bias {rows.residual_a.mean():+.6g} → {rows.residual_b.mean():+.6g}; "
                f"Δ {delta:+.6g} ± {date_se:.3g} (date SE); "
                f"per session {per.mean():+.6g} ± {per.sem():.3g} (session SE) / "
                f"{clustered_se(per, pd.Series(per.index.get_level_values('date'), index=per.index)):.3g} "
                f"(date SE), nearer on {int((per < 0).sum())} of {len(per)} sessions"
            )
            rep.items.append(
                GateItem(
                    " / ".join(f"{col}={value}" for col, value in zip(by_metric + by, group)),
                    None if limit is None else delta <= limit,
                    detail,
                    "" if limit is None else f"Δ ≤ {limit:g}",
                )
            )
    return rep


LAP_LIMITS = {"speed_rmse_ms": 0.4, "heat_log_ratio": 0.02}


def lap_rows(laps: pd.DataFrame, heat: pd.DataFrame | None = None) -> pd.DataFrame:
    ids = ["car", "kind", "layout_id", "session_id", "lap_num", "date"]

    def long(frame: pd.DataFrame, columns: list[str], metric: str, target: str) -> pd.DataFrame:
        out = frame.melt(id_vars=ids, value_vars=columns, var_name="corner", value_name="residual")
        return out.assign(metric=metric, target=target)

    parts = [long(laps, ["S1"], "speed_rmse_ms", "speed")]
    if heat is not None:
        cols = ["g_fl", "g_fr", "g_rl", "g_rr"]
        parts.append(long(heat[heat.model == "fit"], cols, "heat_log_ratio", "heat"))
    rows = pd.concat(parts, ignore_index=True).merge(
        laps[["session_id", "lap_num", "raw_car", "condition"]].drop_duplicates(),
        on=["session_id", "lap_num"],
        validate="many_to_one",
    )
    rows["corner"] = rows["corner"].str.removeprefix("g_").replace({"S1": "lap"})
    return rows.rename(columns={"layout_id": "track"}).assign(
        fold=rows.layout_id + ":" + rows.date.where(rows.kind == "day", "all"),
        inputs="lap_time,car,setup,gears,weather,track",
    )
