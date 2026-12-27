"""Z3 tables from fits.jsonl, eval/*.pkl and draws.json: starts.csv, summary.csv, perdate.csv, margins.csv, seeds.csv, and a printout.
Run from the m4-x4 worktree: uv run --no-sync python <this file>"""

import json
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

COMMITTEE = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
OUT = COMMITTEE / "r2" / "z3"
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402

pd.set_option("display.width", 260, "display.max_columns", 80, "display.max_rows", 600)
PERIODS = ["Inferno 86 A", "Inferno 86 B", "Inferno 86 C"]
KW = {"V1": dict(rear_grip=2.0, rear_stiffness=35.0), "V2": dict(rear_grip=2.0, stiff_upper=150.0), "V3": dict(rear_stiffness=35.0)}
KINDS = h.KINDS

rows = [json.loads(line) for line in (OUT / "fits.jsonl").read_text().splitlines()]
draws = json.loads((OUT / "draws.json").read_text())
by_fit = {}
for r in rows:
    by_fit.setdefault(r["fit"], []).append(r)
evals = {}
for path in sorted((OUT / "eval").glob("*.pkl")):
    with open(path, "rb") as f:
        e = pickle.load(f)
    evals[e["fit"]] = e

starts = pd.DataFrame([{**{k: r[k] for k in ("fit", "start", "rmse", "nfev", "njev", "status", "optimality", "seconds")}, **r["values"]}
                       for r in rows])
starts.to_csv(OUT / "starts.csv", index=False)


def ranges(group, layout):
    thetas = np.array([g["theta"] for g in group])
    rel = np.ptp(thetas, axis=0) / np.abs(thetas.mean(axis=0))
    raw = np.ptp(thetas, axis=0)
    out = dict(objective=max(g["rmse"] for g in group) / min(g["rmse"] for g in group) - 1)
    out["ratio_rel"] = float(rel[0])
    out["delay_raw"] = float(raw[1])
    out["delay_rel"] = float(rel[1])
    others = [i for i in range(len(layout)) if i != 0]
    worst = max(others, key=lambda i: rel[i])
    out["other_rel_max"] = float(rel[worst])
    out["other_rel_which"] = layout[worst]
    grips = [i for i, n in enumerate(layout) if "grip" in n]
    stiffs = [i for i, n in enumerate(layout) if "stiffness" in n]
    out["grip_raw_max"] = float(max(raw[i] for i in grips))
    out["stiff_rel_max"] = float(max(rel[i] for i in stiffs)) if stiffs else 0.0
    return out


def date_bias(table, kind):
    t = table[table.kind == kind]
    sums = t.groupby("date")[["steady_sum", "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per = sums.steady_sum / sums.steady_n
    return float(per.mean()), float(per.sem()), int(len(per))


def own_objective(train, draw):
    t = train[train.window_id.astype(str).isin(set(draw["window_id"]))]
    assert len(t) == len(draw["window_id"])
    sums = t.assign(date=t.date.astype(str)).groupby(["kind", "date"])[["sse", "samples"]].sum()
    return float(np.sqrt(sums.sse / sums.samples).groupby("kind").mean().mean()), float(np.sqrt(t.sse.sum() / t.samples.sum()))


summary, perdate = [], []
for fid, group in by_fit.items():
    variant, rot, seed = fid.split("/")
    k, seed = int(rot[1:]), int(seed)
    if len(group) != 8:
        print("INCOMPLETE", fid, len(group))
        continue
    group = sorted(group, key=lambda r: r["cost"])
    best = group[0]
    layout = list(best["values"])
    if variant == "control":
        lower, upper = h.LOWER + [0.6, 3.0] * 3, h.UPPER + [2.0, 45.0] * 3
    else:
        spec = c.pinned(PERIODS, c.A, **KW[variant])
        assert spec["layout"] == layout
        lower, upper = spec["lower"], spec["upper"]
    near = [g for g in group if g["rmse"] <= best["rmse"] * 1.01]
    x = best["xs"]
    fronts = [x[p][5] for p in PERIODS]
    row = dict(fit=fid, variant=variant, rotation=k, seed=seed, objective=best["rmse"], nfev=best["nfev"], status=best["status"],
               within_1pct=len(near), at_budget=sum(g["status"] == 0 for g in group), max_nfev=max(g["nfev"] for g in group),
               worst_objective=group[-1]["rmse"], bounds=" ".join(layout[i] for i in h.at_bounds(best["theta"], lower, upper)),
               ratio=x[PERIODS[0]][0], delay=x[PERIODS[0]][1], rear_grip=x[PERIODS[0]][2], rear_stiffness=x[PERIODS[0]][3],
               **{f"front_grip_{p[-1]}": x[p][4] for p in PERIODS}, **{f"front_stiffness_{p[-1]}": x[p][5] for p in PERIODS},
               rear_under_100=x[PERIODS[0]][3] < 100, rear_under_twice_front=x[PERIODS[0]][3] < 2 * min(fronts),
               rear_at_most_45=x[PERIODS[0]][3] <= 45, seconds=sum(g["seconds"] for g in group))
    for label, members in (("b3", group[:3]), ("w1", near), ("all8", group)):
        for key, value in ranges(members, layout).items():
            row[f"{label}_{key}"] = value
    b3, w1 = {k2[3:]: v for k2, v in row.items() if k2.startswith("b3_")}, {k2[3:]: v for k2, v in row.items() if k2.startswith("w1_")}
    e = evals.get(fid)
    if e is None:
        print("NOT EVALUATED", fid)
        summary.append(row)
        continue
    for name, table in (("check", e["check"]), ("train", e["train"])):
        for col, short in (("extreme", "fit"), ("extreme_ratio_0.9", "r-"), ("extreme_ratio_1.1", "r+"),
                           ("extreme_front_grip_0.9", "g-"), ("extreme_front_grip_1.1", "g+")):
            row[f"{name}_ext_{short}"] = int(table[col].sum())
        row[f"{name}_nonfinite"] = int(table.nonfinite.sum())
        row[f"{name}_ext_any"] = sum(row[f"{name}_ext_{s}"] for s in ("fit", "r-", "r+", "g-", "g+"))
        bins = pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9])
        row[f"{name}_ext_g+_by_drop"] = "/".join(str(int(v)) for v in table.groupby(bins, observed=False)["extreme_front_grip_1.1"].sum())
    row["extremes_total"] = row["check_ext_any"] + row["train_ext_any"]
    row["screen_ok"] = bool(best["status"] != 0 and row["train_ext_any"] == 0)
    row["rule_numerics_starts"] = bool(row["at_budget"] == 0 and b3["objective"] <= 0.01 and b3["ratio_rel"] <= 0.01 and b3["other_rel_max"] <= 0.05
                                       and w1["ratio_rel"] <= 0.01 and w1["other_rel_max"] <= 0.05 and row["screen_ok"])
    row["rule_physics_starts"] = bool(b3["objective"] <= 0.01 and max(b3["ratio_rel"], b3["other_rel_max"]) <= 0.03
                                      and max(w1["ratio_rel"], w1["other_rel_max"]) <= 0.03)
    row["rule_validation_starts"] = bool(b3["objective"] <= 0.01 and b3["ratio_rel"] <= 0.01 and b3["grip_raw_max"] <= 0.05
                                         and b3["stiff_rel_max"] <= 0.10 and b3["delay_raw"] <= 0.010 and len(near) >= 4 and best["status"] != 0)
    row["agree_8_of_8"] = bool(len(near) == 8 and max(row["all8_ratio_rel"], row["all8_other_rel_max"]) <= 0.03)
    key = ("control" if variant == "control" else "A") + f"/r{k}/{seed}"
    row["own_score"], row["own_pooled"] = own_objective(e["train"], draws[key])
    daily = h.daily(e["check"])
    paired = h.paired(e["check"])
    for kind in KINDS + ["all"]:
        row[f"check_{kind}"] = daily.loc[kind, "sse"]
        row[f"formula_{kind}"] = daily.loc[kind, "sse_formula"]
        row[f"margin_{kind}"] = paired.loc[kind, "mean"]
        row[f"margin_se_{kind}"] = paired.loc[kind, "se"]
        row[f"dates_{kind}"] = paired.loc[kind, "dates"]
    for kind in KINDS:
        row[f"bias_{kind}"], row[f"bias_se_{kind}"], _ = date_bias(e["check"], kind)
    ctrl = evals.get(f"control/r{k}/814")
    if ctrl is not None:
        versus = h.paired(e["check"], "sse", "sse", other=ctrl["check"])
        for kind in KINDS + ["all"]:
            row[f"vs_control_{kind}"] = versus.loc[kind, "mean"]
            row[f"vs_control_se_{kind}"] = versus.loc[kind, "se"]
    model, formula = h.per_date(e["check"]), h.per_date(e["check"], "sse_formula")
    for (kind, date), value in model.items():
        perdate.append(dict(fit=fid, variant=variant, rotation=k, seed=seed, kind=kind, date=str(date), model=value,
                            formula=formula[(kind, date)], diff=value - formula[(kind, date)]))
    summary.append(row)

summary = pd.DataFrame(summary)
perdate = pd.DataFrame(perdate)
summary.to_csv(OUT / "summary.csv", index=False)
perdate.to_csv(OUT / "perdate.csv", index=False)

margins = []
for (variant, seed), g in perdate.groupby(["variant", "seed"], sort=False):
    if g.rotation.nunique() < 3:
        print("margins: incomplete rotations for", variant, seed, sorted(g.rotation.unique()))
        continue
    for kind in KINDS + ["all"]:
        d = g[g.kind == kind]
        row = dict(variant=variant, seed=seed, kind=kind, dates=len(d), mean=d["diff"].mean(), sd=d["diff"].std(), se=d["diff"].sem(),
                   model=d.model.mean(), formula=d.formula.mean())
        row["plus2se"] = row["mean"] + 2 * row["se"]
        for k in (1, 2, 3):
            dk = d[d.rotation == k]["diff"]
            row[f"r{k}_mean"], row[f"r{k}_se"], row[f"r{k}_dates"] = dk.mean(), dk.sem(), len(dk)
        row["rotations_at_most_0.25"] = sum(row[f"r{k}_mean"] <= 0.25 for k in (1, 2, 3))
        row["rotation_minus2se_above_0.25"] = sum(row[f"r{k}_mean"] - 2 * row[f"r{k}_se"] > 0.25 for k in (1, 2, 3))
        row["rotations_negative"] = sum(row[f"r{k}_mean"] < 0 for k in (1, 2, 3))
        margins.append(row)
margins = pd.DataFrame(margins)
margins.to_csv(OUT / "margins.csv", index=False)

seeds = []
done = summary.dropna(subset=["check_gentle"]) if "check_gentle" in summary else summary.iloc[:0]
for variant in ("V1", "V2", "V3"):
    for label, chosen in (("all", None), ("814-816", [814, 815, 816])):
        if label == "814-816" and variant != "V1":
            continue
        for k in (1, 2, 3):
            g = done[(done.variant == variant) & (done.rotation == k)]
            if chosen:
                g = g[g.seed.isin(chosen)]
            if len(g) < 2:
                continue
            row = dict(variant=variant, seeds=label, scope=f"r{k}", n=len(g), ratio_range=np.ptp(g.ratio), ratio_min=g.ratio.min(),
                       ratio_max=g.ratio.max(), gentle_check_sd=g.check_gentle.std(), gentle_bias_max=g.bias_gentle.max())
            for kind in KINDS:
                row[f"margin_sd_{kind}"] = g[f"margin_{kind}"].std()
                row[f"check_sd_{kind}"] = g[f"check_{kind}"].std()
            seeds.append(row)
        m = margins[margins.variant == variant] if len(margins) else margins
        if chosen and len(m):
            m = m[m.seed.isin(chosen)]
        if len(m) and m.seed.nunique() >= 2:
            row = dict(variant=variant, seeds=label, scope="27 dates", n=m.seed.nunique())
            for kind in KINDS:
                row[f"margin_sd_{kind}"] = m[m.kind == kind]["mean"].std()
            seeds.append(row)
seeds = pd.DataFrame(seeds)
seeds.to_csv(OUT / "seeds.csv", index=False)

show = lambda frame, cols: print(frame[[x for x in cols if x in frame]].round(4).to_string())  # noqa: E731
print("== selected fits")
show(summary, ["fit", "objective", "own_score", "own_pooled", "nfev", "status", "within_1pct", "at_budget", "max_nfev", "worst_objective", "bounds",
               "ratio", "delay", "rear_grip", "rear_stiffness", "front_grip_A", "front_grip_B", "front_grip_C", "front_stiffness_A",
               "front_stiffness_B", "front_stiffness_C", "seconds"])
print("== starts: ranges over best three (b3), over starts within 1% (w1), over all 8")
show(summary, ["fit"] + [x for x in summary if x[:3] in ("b3_", "w1_") or x.startswith("all8_")])
show(summary, ["fit", "within_1pct", "at_budget", "screen_ok", "rule_numerics_starts", "rule_physics_starts", "rule_validation_starts",
               "agree_8_of_8", "rear_under_100", "rear_under_twice_front", "rear_at_most_45"])
print("== extremes (fit, ratio -/+10%, front grip -/+10%) on check and fit frame")
show(summary, ["fit"] + [x for x in summary if "_ext_" in x or "nonfinite" in x] + ["extremes_total"])
print("== check RMSE, margins per rotation, bias")
show(summary, ["fit"] + [x for x in summary if x.startswith(("check_", "formula_")) and "ext" not in x and "nonfinite" not in x])
show(summary, ["fit"] + [x for x in summary if x.startswith(("margin_", "bias_"))])
show(summary, ["fit"] + [x for x in summary if x.startswith("vs_control_")])
print("== margins pooled over the 27 check dates")
print(margins.round(3).to_string())
print("== over seeds")
print(seeds.round(4).to_string())
print("== starts not within 1% or at budget")
starts["best"] = starts.groupby("fit").rmse.transform("min")
print(starts[(starts.rmse > 1.01 * starts.best) | (starts.status == 0)].round(4).to_string())
print("== seconds", starts.seconds.sum(), "by variant", starts.groupby(starts.fit.str.split("/").str[0]).seconds.agg(["sum", "mean", "max"]).round(0).to_dict())
