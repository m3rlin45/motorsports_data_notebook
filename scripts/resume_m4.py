"""Replay the two balanced M4 arms from saved fits and the frozen formula errors."""

import argparse
from dataclasses import replace
from pathlib import Path

import numpy as np
import pandas as pd

from motorsports_data_notebook.telemetry.folds import hash_fold
from motorsports_data_notebook.tire_etl.paths import default_dataset_root, repo_root
from motorsports_data_notebook.tire_model.lapsim import bicycle, track, turn_score
from motorsports_data_notebook.tire_model.lapsim.cli import default_workspace

CAR = "Inferno 86"
DOCS = repo_root() / "docs/lapsim_m4"
PERIODS = [f"{CAR} {letter}" for letter in "ABC"]


def checkpoints():
    table = pd.read_csv(DOCS / "M4-balanced.csv", float_precision="round_trip")
    draws = table[table.arm == "shared"]
    fits = table[table.arm != "shared"]
    for arm, metric in [("sample", "pooled"), ("equal", "group")]:
        rows = fits[fits.arm == arm]
        if not rows.training_loss.equals(rows[metric]):
            raise ValueError(f"Invalid {arm} objective")
    if (
        len(fits) != 144
        or len(draws) != 864
        or not np.isfinite(fits.drop(columns=["arm", "window_id"])).all().all()
    ):
        raise ValueError("Incomplete balanced checkpoint")
    return draws, fits


def windows(root, cache):
    with track.keeping_traces(store=cache / "traces"):
        data = pd.DataFrame(turn_score._windows(root, cache, []))
    data = data[data.car == CAR].copy()
    data["fold"] = hash_fold(data.date, k=10, seed=0)
    data["window_id"] = data.sid + ":turn:" + data.turn.map(lambda w: str(round(w.t[0] * 1000)))
    data["period"] = data.turn.map(lambda w: w.period)
    data["samples"] = data.turn.map(lambda w: len(w.t))
    frozen = pd.read_csv(DOCS / "M4-turn-diagnostics.csv")
    keys = ["window_id", "fold", "period", "kind", "samples"]
    paired = data.merge(frozen[keys + ["formula_rmse_dps"]], on=keys, validate="1:1")
    if (
        len(paired) != len(data)
        or len(paired) != len(frozen)
        or paired.formula_rmse_dps.isna().any()
    ):
        raise ValueError("Turn identities differ from the frozen comparison")
    return paired


def selected(data, draws, fits):
    for fold in sorted(data.fold.unique()):
        train, held = turn_score._split(data, fold)
        ids = draws.loc[draws.fold == fold, "window_id"]
        sample = train.set_index("window_id").loc[ids]
        counts = sample.groupby(["period", "kind"]).size()
        if (
            ids.nunique() != 96
            or len(counts) != 12
            or not counts.eq(8).all()
            or set(train.date) & set(held.date)
        ):
            raise ValueError(f"Invalid training selection for fold {fold}")
        for arm in ["sample", "equal"]:
            rows = fits[(fits.arm == arm) & (fits.fold == fold)]
            if sorted(rows.start) != list(range(8)):
                raise ValueError(f"Missing starts for {arm} fold {fold}")
            best = rows.loc[rows.training_loss.idxmin()]
            x = best.loc["x0":"x9"].to_numpy(dtype=float)
            tires = {p: bicycle.Tire(*x[:4], *x[i : i + 2]) for i, p in zip((4, 6, 8), PERIODS)}
            for r in held.itertuples():
                yield arm, r, tires[r.period]


def replay(arm, row, tire):
    w = row.turn
    result = dict(
        arm=arm,
        window_id=row.window_id,
        fold=row.fold,
        date=row.date,
        kind=row.kind,
        period=row.period,
        samples=row.samples,
        simple=row.formula_rmse_dps**2 * row.samples,
    )
    cases = {"yaw": tire}
    for field in ["ratio", "front_grip"]:
        for factor in [0.9, 1.1]:
            cases[f"{field}_{factor}"] = replace(tire, **{field: factor * getattr(tire, field)})
    for label, params in cases.items():
        t, state, _ = bicycle.simulate(w, params, CAR)
        error = np.interp(w.t, t, np.rad2deg(state[:, 2])) - w.yaw
        result[label] = error @ error
        result[label + "_extreme"] = (abs(state[:, 1]) > state[:, 0]).any()
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dataset-root", type=Path, default=default_dataset_root())
    parser.add_argument("--workspace", type=Path, default=default_workspace())
    args = parser.parse_args()
    draws, fits = checkpoints()
    data = windows(args.dataset_root, args.workspace / "cache")
    held = pd.DataFrame(replay(*case) for case in selected(data, draws, fits))
    metrics = ["simple", "yaw", "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]
    summary = []
    for arm, group in held.groupby("arm"):
        for label, rows in [("all", group), *group.groupby("kind")]:
            summary.append(
                dict(
                    arm=arm,
                    kind=label,
                    turns=len(rows),
                    dates=rows.date.nunique(),
                    **turn_score._daily(rows, metrics),
                )
            )
    output = args.workspace / "m4"
    output.mkdir(parents=True, exist_ok=True)
    held.to_csv(output / "held.csv", index=False)
    pd.DataFrame(summary).to_csv(output / "daily.csv", index=False)


if __name__ == "__main__":
    main()
