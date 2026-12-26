"""X1 stage 2 tables from stage2/*.pkl. Run: uv run --no-sync python <this file> > stage2_tables.txt (also writes CSVs beside it)."""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

OUT = Path(__file__).parent
S2 = OUT / "stage2"
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 300)
REARS = [1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4.0, 8.0]
PARAMS = ["ratio", "delay", "rear_grip", "rear_stiff", "fgA", "fsA", "fgB", "fsB", "fgC", "fsC"]
LOWER, UPPER = h.LOWER + [0.6, 3.0] * 3, h.UPPER + [2.0, 45.0] * 3
WALL = {"a": 2.0, "b": 1.9}  # stage 1 grid walls
BINS = ["0-10", "10-15", "15-20", "over 20"]
EXT = ["extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1"]


def load(*key):
    path = S2 / ("_".join(str(p) for p in key) + ".pkl")
    return pickle.loads(path.read_bytes()) if path.exists() else None


def pooled(table, column="sse"):
    return float(np.sqrt(table[column].sum() / table.samples.sum()))


def bias(table, column="steady_sum"):
    """Steady bias: per date, then mean and standard error over dates, by kind and period."""
    sums = table.groupby(["kind", "period", "date"])[[column, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per_date = sums[column] / sums.steady_n
    g = per_date.groupby(["kind", "period"])
    return pd.DataFrame(dict(mean=g.mean(), se=g.std() / np.sqrt(g.size()), dates=g.size()))


def by_drop(table):
    bins = pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9], labels=BINS)
    g = table.groupby(bins, observed=False).extreme.agg(["sum", "size"])
    return " ".join(f"{int(r['sum'])}/{int(r['size'])}" for _, r in g.iterrows())


df = h.dev()
checks, starts_rows, summary_rows, profile_rows = {}, [], [], []
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    sample_ids = set(h.draw(fit_df, 20, 814).window_id)
    for arm in ("a", "b"):
        fits = [load("std", k, arm, i) for i in range(8)]
        if any(f is None for f in fits):
            print(f"rotation {k} arm {arm}: standard fit not complete")
            continue
        for i, f in enumerate(fits):
            starts_rows.append(dict(rotation=k, arm=arm, start=i, start_ratio=f["start"][0], start_rear_grip=f["start"][2],
                                    start_rear_stiff=f["start"][3], loss=f["rmse"], nfev=f["nfev"], njev=f["njev"], status=f["status"],
                                    optimality=f["optimality"], seconds=f["seconds"], **dict(zip(PARAMS, f["theta"]))))
        ordered = sorted(fits, key=lambda f: f["cost"])
        best = ordered[0]
        top3 = np.array([f["theta"] for f in ordered[:3]])
        losses = np.array([f["rmse"] for f in ordered])
        row = dict(rotation=k, arm=arm, loss=best["rmse"], third=losses[2], worst=losses[-1], agree=h.agreement(fits),
                   within1pct=int((losses <= 1.01 * losses[0]).sum()), budget_stops=sum(f["status"] == 0 for f in fits),
                   nfev=f"{min(f['nfev'] for f in fits)}-{max(f['nfev'] for f in fits)}",
                   at_bounds=",".join(PARAMS[i] for i in h.at_bounds(best["theta"], LOWER, UPPER)),
                   finite=bool(np.isfinite(losses).all()), **dict(zip(PARAMS, best["theta"])))
        row["top3_spread"] = " ".join(f"{name}:{spread:.3g}" for name, spread in zip(PARAMS, top3.max(0) - top3.min(0)))
        ev = load("evalstd", k, arm)
        if ev is not None:
            checks[(k, arm)] = ev["check"]
            for where in ("fit", "check"):
                t = ev[where]
                row[f"{where}_turns"] = len(t)
                row[f"{where}_loss"] = pooled(t)
                row[f"{where}_nonfinite"] = int(t.nonfinite.sum())
                row[f"{where}_extremes"] = " ".join(str(int(t[c].sum())) for c in EXT)
                row[f"{where}_by_drop"] = by_drop(t)
            row["sample_loss_check"] = pooled(ev["fit"][ev["fit"].window_id.isin(sample_ids)])
        summary_rows.append(row)
        for rear in REARS:
            pair = [load("prof", k, arm, rear, s) for s in (0, 1)]
            if any(p is None for p in pair):
                continue
            keep = min(pair, key=lambda p: p["cost"])
            prow = dict(rotation=k, arm=arm, rear_grip=rear, loss=keep["rmse"], loss_grid_start=pair[0]["rmse"], loss_continued=pair[1]["rmse"],
                        nfev=f"{pair[0]['nfev']}/{pair[1]['nfev']}", status=f"{pair[0]['status']}/{pair[1]['status']}",
                        at_bounds=",".join(PARAMS[i] for i in h.at_bounds(keep["theta10"], LOWER, UPPER) if i != 2),
                        **{n: v for n, v in zip(PARAMS, keep["theta10"]) if n != "rear_grip"})
            ev = load("evalprof", k, arm, rear)
            if ev is not None:
                sample = ev["fit"][ev["fit"].window_id.isin(sample_ids)]
                prow.update(sample_extremes=int(sample.extreme.sum()), fit_loss=pooled(ev["fit"]), check_loss=pooled(ev["check"]),
                            fit_extremes=" ".join(str(int(ev["fit"][c].sum())) for c in EXT),
                            check_extremes=" ".join(str(int(ev["check"][c].sum())) for c in EXT),
                            nonfinite=int(ev["fit"].nonfinite.sum() + ev["check"].nonfinite.sum()))
            profile_rows.append(prow)

starts = pd.DataFrame(starts_rows)
summary = pd.DataFrame(summary_rows)
profile = pd.DataFrame(profile_rows)
starts.to_csv(OUT / "stage2_starts.csv", index=False)
summary.to_csv(OUT / "stage2_standard_fits.csv", index=False)
profile.to_csv(OUT / "stage2_profile.csv", index=False)

print("== Standard fits: every start ==")
print(starts.round(4).to_string(index=False))
print("\n== Standard fits: selected fit per rotation and arm ==")
print(summary.round(4).T.to_string())
print("\nextreme columns order:", EXT, "; by_drop order:", BINS)

print("\n== Profile over fixed rear grip ==")
print(profile.round(4).to_string(index=False))
print("\n== Flatness of the training loss from the stage 1 grid wall to 8 ((max - min) / min, percent) ==")
for (k, arm), g in profile.groupby(["rotation", "arm"]):
    part = g[g.rear_grip >= WALL[arm] - 1e-9]
    low = g.loc[g.loss.idxmin()]
    clean = g[g.sample_extremes == 0].rear_grip.min() if "sample_extremes" in g else np.nan
    part2 = g[g.rear_grip >= 2.0 - 1e-9]
    print(f"rotation {k} arm {arm}: points {list(part.rear_grip)} flat {100 * (part.loss.max() / part.loss.min() - 1):.2f}%;"
          f" from 2.0: {100 * (part2.loss.max() / part2.loss.min() - 1):.2f}%; from 1.8: "
          f"{100 * (g[g.rear_grip >= 1.79].loss.max() / g[g.rear_grip >= 1.79].loss.min() - 1):.2f}%;"
          f" lowest loss {low.loss:.4f} at {low.rear_grip}; lowest grid point with no extreme among the 240: {clean}")

print("\n== Check turns: steady bias (deg/s, predicted minus measured, per date then over dates) ==")
for (k, arm), t in checks.items():
    out = bias(t).join(bias(t, "steady_sum_formula"), rsuffix="_formula")
    print(f"rotation {k} arm {arm}")
    print(out.round(3).to_string())

print("\n== Check turns: RMSE per date averaged over dates (deg/s), and paired differences per date ==")
for (k, arm), t in checks.items():
    print(f"rotation {k} arm {arm}: daily")
    print(h.daily(t).round(3).to_string())
    print("model minus formula")
    print(h.paired(t).round(3).to_string())
    if arm == "b" and (k, "a") in checks:
        print("variant (b) minus control (a)")
        print(h.paired(t, "sse", "sse", other=checks[(k, "a")]).round(3).to_string())
        h.per_date(t).rename("b").to_frame().join(h.per_date(checks[(k, "a")]).rename("a")).join(
            h.per_date(t, "sse_formula").rename("formula")).to_csv(OUT / f"stage2_check_per_date_rotation{k}.csv")

done = [k for k in (1, 2, 3) if (k, "a") in checks and (k, "b") in checks]
if done:
    all_a = pd.concat([checks[(k, "a")] for k in done])
    all_b = pd.concat([checks[(k, "b")] for k in done])
    print(f"\n== Pooled over rotations {done}: {all_a.date.nunique()} check dates ==")
    print("control: model minus formula")
    print(h.paired(all_a).round(3).to_string())
    print("variant (b): model minus formula")
    print(h.paired(all_b).round(3).to_string())
    print("variant (b) minus control (a)")
    print(h.paired(all_b, "sse", "sse", other=all_a).round(3).to_string())
    print("daily, control then (b)")
    print(h.daily(all_a).round(3).to_string())
    print(h.daily(all_b).round(3).to_string())
    print("steady bias pooled check dates, control then (b), by kind and period")
    print(bias(all_a).round(3).join(bias(all_b).round(3), rsuffix="_b").join(bias(all_a, "steady_sum_formula").round(3), rsuffix="_formula").to_string())
    for name, t in (("control", all_a), ("b", all_b)):
        both = t.assign(period="all")
        print("steady bias by kind, all periods,", name)
        print(bias(both).round(3).to_string())
