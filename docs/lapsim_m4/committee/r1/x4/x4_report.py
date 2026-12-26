"""X4 tables from fits.jsonl, eval/*.pkl and draws.json. Writes starts.csv, summary.csv, paired.csv, steady.csv, cross.csv and
prints the arm-level numbers. Run from the m4-x4 worktree: uv run --no-sync python <this file>"""

import json
import pickle
import sys
from itertools import combinations
from pathlib import Path

import numpy as np
import pandas as pd

COMMITTEE = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
OUT = COMMITTEE / "r1" / "x4"
sys.path.insert(0, str(COMMITTEE / "data"))
import harness as h  # noqa: E402

pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
NAMES = ["ratio", "delay", "rear_grip", "rear_stiff", "fgrip_A", "fstiff_A", "fgrip_B", "fstiff_B", "fgrip_C", "fstiff_C"]
LOWER, UPPER = h.LOWER + [0.6, 3.0] * 3, h.UPPER + [2.0, 45.0] * 3
SEEDS = [814, 815, 816, 817, 818]

rows = [json.loads(line) for line in (OUT / "fits.jsonl").read_text().splitlines()]
starts = pd.DataFrame([{**{k: r[k] for k in ("fit", "start", "rmse", "cost", "nfev", "njev", "status", "optimality", "seconds")},
                        **dict(zip(NAMES, r["theta"]))} for r in rows])
starts[["arm", "seed"]] = starts.fit.str.split("/", expand=True)
starts.to_csv(OUT / "starts.csv", index=False)
draws = json.loads((OUT / "draws.json").read_text())
evals = {}
for path in sorted((OUT / "eval").glob("*.pkl")):
    with open(path, "rb") as f:
        e = pickle.load(f)
    evals[e["fit"]] = e
control = evals["control/814"]


def date_bias(table):
    """Steady bias averaged within each date, then over dates, with its standard error, by type and setup."""
    sums = table.groupby(["kind", "period", "date"])[["steady_sum", "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per = (sums.steady_sum / sums.steady_n).groupby(["kind", "period"])
    return pd.DataFrame(dict(bias=per.mean(), se=per.sem(), dates=per.size()))


summary, paired_rows, steady_rows, cross_rows = [], [], [], []
for fid, group in starts.groupby("fit", sort=False):
    if len(group) != 8:
        print("INCOMPLETE", fid, len(group))
        continue
    group = group.sort_values("cost")
    best, top3 = group.iloc[0], group.iloc[:3]
    theta = best[NAMES].to_numpy(dtype=float)
    row = dict(fit=fid, arm=best.arm, seed=int(best.seed), objective=best.rmse, nfev=int(best.nfev), status=int(best.status),
               starts_at_budget=int((group.status == 0).sum()), max_nfev_used=int(group.nfev.max()),
               agree=bool(top3.rmse.iloc[2] <= 1.01 * top3.rmse.iloc[0]), worst_start=group.rmse.max(),
               starts_within_1pct=int((group.rmse <= 1.01 * best.rmse).sum()),
               top3_ratio_spread=float(np.ptp(top3.ratio)), top3_max_rel_spread=float(max(np.ptp(top3[n]) / abs(best[n]) for n in NAMES)),
               at_bounds=" ".join(NAMES[i] for i in h.at_bounds(theta, LOWER, UPPER)), **dict(zip(NAMES, theta)))
    e = evals.get(fid)
    if e is None:
        print("NOT EVALUATED", fid)
        summary.append(row)
        continue
    size = {"control": "240", "ship-200": "ship", "ship-36": "ship"}.get(best.arm, "96" if "96" in best.arm else "480")
    own = e["cross"][f"{size}/{int(best.seed)}"]
    row.update(own_pooled=own["pooled"], own_score=own["score"], finite=all(c["finite"] for c in e["cross"].values()))
    for key, c in e["cross"].items():
        cross_rows.append(dict(fit=fid, arm=best.arm, seed=int(best.seed), own_size=size, on=key, pooled=c["pooled"], score=c["score"],
                               turns=c["turns"]))
    for name, table in (("check", e["check"]), ("train", e["train"])):
        counts, by_drop = h.extremes(table)
        row[f"{name}_nonfinite"] = int(table.nonfinite.sum())
        row[f"{name}_extreme"] = int(counts["extreme"])
        row[f"{name}_ext_ratio-10"] = int(counts["extreme_ratio_0.9"])
        row[f"{name}_ext_ratio+10"] = int(counts["extreme_ratio_1.1"])
        row[f"{name}_ext_fgrip-10"] = int(counts["extreme_front_grip_0.9"])
        row[f"{name}_ext_fgrip+10"] = int(counts["extreme_front_grip_1.1"])
        row[f"{name}_ext_by_drop"] = "/".join(str(int(x)) for x in by_drop["sum"])
        fg = table.groupby(pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9]), observed=False)["extreme_front_grip_1.1"].sum()
        row[f"{name}_ext_fgrip+10_by_drop"] = "/".join(str(int(x)) for x in fg)
        daily = h.daily(table)
        for kind in daily.index:
            row[f"{name}_{kind}"] = daily.loc[kind, "sse"]
            row[f"{name}_{kind}_formula"] = daily.loc[kind, "sse_formula"]
        bias = date_bias(table)
        for (kind, period), b in bias.iterrows():
            steady_rows.append(dict(fit=fid, arm=best.arm, seed=int(best.seed), frame=name, kind=kind, period=period[-1], **b.to_dict()))
        pooled = h.steady_bias(table, by=("kind",)).iloc[:, 0] if False else None
        sums = table.groupby(["kind", "date"])[["steady_sum", "steady_n"]].sum()
        sums = sums[sums.steady_n > 0]
        per = (sums.steady_sum / sums.steady_n).groupby("kind")
        for kind in h.KINDS:
            row[f"{name}_bias_{kind}"] = per.mean()[kind]
            row[f"{name}_bias_{kind}_se"] = per.sem()[kind]
    row["check_samples_rmse"] = float(np.sqrt(e["check"].sse.sum() / e["check"].samples.sum()))
    row["train_samples_rmse"] = float(np.sqrt(e["train"].sse.sum() / e["train"].samples.sum()))
    for label, frame in (("model-formula", h.paired(e["check"])), ("fit-control", h.paired(e["check"], "sse", "sse", other=control["check"]))):
        for kind, p in frame.iterrows():
            paired_rows.append(dict(fit=fid, arm=best.arm, seed=int(best.seed), pair=label, kind=kind, **p.to_dict()))
    summary.append(row)

summary = pd.DataFrame(summary)
paired = pd.DataFrame(paired_rows)
steady = pd.DataFrame(steady_rows)
cross = pd.DataFrame(cross_rows)
for name, frame in (("summary", summary), ("paired", paired), ("steady", steady), ("cross", cross)):
    frame.to_csv(OUT / f"{name}.csv", index=False)

print("== per-date check RMSE of the control (deg/s)")
print(h.per_date(control["check"]).unstack(0).round(3))
print(h.per_date(control["check"], "sse_formula").unstack(0).round(3))

print("== selected fits")
cols = ["fit", "objective", "own_pooled", "nfev", "status", "starts_at_budget", "max_nfev_used", "agree", "starts_within_1pct", "worst_start",
        "top3_ratio_spread", "top3_max_rel_spread", "at_bounds"] + NAMES
print(summary[[c for c in cols if c in summary]].round(4).to_string())
cols = ["fit", "finite"] + [c for c in summary if "extreme" in c or "_ext_" in c or "nonfinite" in c]
print(summary[[c for c in cols if c in summary]].to_string())
cols = ["fit"] + [c for c in summary if c.startswith("check_") and "ext" not in c and "nonfinite" not in c]
print(summary[cols].round(3).to_string())
cols = ["fit", "train_samples_rmse"] + [c for c in summary if c.startswith("train_") and "ext" not in c and "nonfinite" not in c and "formula" not in c and "samples" not in c]
print(summary[cols].round(3).to_string())

print("== draw overlap (shared turns between two seeds' draws: mean, min, max over the 10 pairs; of turns)")
for size in ("96", "480"):
    shared = [len(set(draws[f"{size}/{a}"]["window_id"]) & set(draws[f"{size}/{b}"]["window_id"])) for a, b in combinations(SEEDS, 2)]
    n = len(draws[f"{size}/814"]["window_id"])
    cells = pd.DataFrame(draws[f"{size}/814"]).groupby(["period", "kind"]).size().to_dict()
    print(size, "turns", n, "shared", np.mean(shared), min(shared), max(shared), "cells", cells)
    kinds = pd.DataFrame(draws[f"{size}/814"]).groupby("kind").date.nunique().to_dict()
    print("   dates per kind in seed 814's draw", kinds)

print("== arm level")
arms = []
for arm, g in summary[summary.arm != "control"].groupby("arm", sort=False):
    if "check_gentle" not in g or g.check_gentle.isna().any():
        continue
    size = "ship" if arm.startswith("ship") else ("96" if "96" in arm else "480")
    c = cross[(cross.arm == arm) & (cross.on.str.split("/").str[0] == size)]
    own = c[c.on.str.split("/").str[1].astype(int) == c.seed].set_index("seed")
    other = c[c.on.str.split("/").str[1].astype(int) != c.seed]
    out = dict(arm=arm, fits=len(g), ratio_min=g.ratio.min(), ratio_max=g.ratio.max(), ratio_range=np.ptp(g.ratio), ratio_sd=g.ratio.std(),
               ratio_sd_pct=100 * g.ratio.std() / g.ratio.mean())
    if len(other):
        for column in ("pooled", "score"):
            infl = other[column].to_numpy() / own.loc[other.seed, column].to_numpy() - 1
            out.update({f"infl_{column}_median": 100 * np.median(infl), f"infl_{column}_mean": 100 * infl.mean(),
                        f"infl_{column}_min": 100 * infl.min(), f"infl_{column}_max": 100 * infl.max()})
            # relative to the other draw's own fit: seed i's fit on draw j against seed j's fit on draw j
            target = own.loc[other.on.str.split("/").str[1].astype(int), column].to_numpy()
            out[f"transfer_{column}_median"] = 100 * np.median(other[column].to_numpy() / target - 1)
        per_fit = other.assign(r=other.pooled.to_numpy() / own.loc[other.seed, "pooled"].to_numpy() - 1).groupby("seed").r.median()
        out["infl_pooled_per_fit_median"] = " ".join(f"{100 * x:.1f}" for x in per_fit)
    for kind in h.KINDS + ["all"]:
        out[f"check_{kind}_mean"] = g[f"check_{kind}"].mean()
        out[f"check_{kind}_sd"] = g[f"check_{kind}"].std()
    out["gentle_values"] = " ".join(f"{x:.3f}" for x in g.check_gentle)
    out["gentle_bias_mean"] = g["check_bias_gentle"].mean()
    out["gentle_bias_sd"] = g["check_bias_gentle"].std()
    out["own_pooled_mean"] = g.own_pooled.mean()
    out["own_pooled_min"] = g.own_pooled.min()
    out["own_pooled_max"] = g.own_pooled.max()
    for n in NAMES[1:]:
        out[f"{n}_range"] = np.ptp(g[n])
    out["budget_stops_selected"] = int((g.status == 0).sum())
    out["budget_stops_all_starts"] = int(g.starts_at_budget.sum())
    out["agree"] = int(g.agree.sum())
    arms.append(out)
arms = pd.DataFrame(arms).set_index("arm")
arms.to_csv(OUT / "arms.csv")
print(arms.T.to_string(float_format=lambda x: f"{x:.4f}"))

print("== paired per-date differences on check dates, mean over seeds of (mean, se), deg/s")
p = paired.groupby(["pair", "arm", "kind"], sort=False)[["mean", "sd", "se", "below"]].mean()
print(p.round(3).to_string())
print("== fit minus control, gentle, per seed")
print(paired[(paired.pair == "fit-control") & (paired.kind == "gentle")][["fit", "mean", "sd", "se", "dates", "below"]].round(3).to_string())
print("== gentle steady bias on check dates by setup (date-averaged), mean over seeds")
s = steady[(steady.frame == "check")].groupby(["arm", "kind", "period"], sort=False)[["bias", "se", "dates"]].mean()
print(s.round(3).to_string())
