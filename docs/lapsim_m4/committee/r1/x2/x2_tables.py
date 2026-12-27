"""X2 report tables in markdown, from x2/eval/*.pkl."""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

HERE = Path(__file__).parent
ARMS = ["control", "A", "B", "S0", "C", "D"]
NAMES = ["ratio", "delay", "rear grip", "rear stiffness", "front grip A", "front stiffness A", "front grip B", "front stiffness B", "front grip C", "front stiffness C", "exponent"]
R = {(a, k): pickle.load(open(HERE / "eval" / f"{a}_r{k}.pkl", "rb")) for a in ARMS for k in (1, 2, 3)}
KS = (1, 2, 3)


def table(head, rows, right=True):
    print("| " + " | ".join(head) + " |")
    print("|" + "|".join(["---"] + ["---:" if right else "---"] * (len(head) - 1)) + "|")
    for row in rows:
        print("| " + " | ".join(str(x) for x in row) + " |")
    print()


def tri(values, fmt="{:.2f}"):
    return " / ".join(fmt.format(v) for v in values)


print("T1")
rows = []
for a in ARMS:
    for k in KS:
        r = R[a, k]
        fits, th = r["fits"], r["theta"]
        n = len(th)
        lower = h.LOWER + [0.6, 3.0] * 3 + ([0.0] if n == 11 else [])
        upper = h.UPPER + [2.0, 45.0] * 3 + ([1.0] if n == 11 else [])
        hit = ", ".join(NAMES[i] for i in h.at_bounds(th, lower, upper)) or "none"
        losses = np.array([f["rmse"] for f in fits])
        top = np.array([f["theta"] for f in fits[:3]])
        spread = 100 * (top.max(0) - top.min(0)) / np.abs(top).mean(0)
        j = int(spread.argmax())
        rows.append([a, k, f"{losses[0]:.3f}", "" if a == "control" else f"{100 * (losses[0] / R['control', k]['fits'][0]['rmse'] - 1):+.2f}%",
                     f"{th[0]:.2f}", f"{th[1]:.3f}", f"{th[2]:.3f}", f"{th[3]:.2f}", tri(th[[4, 6, 8]]), tri(th[[5, 7, 9]], "{:.1f}"),
                     f"{th[10]:.3f}" if n == 11 else "", hit, f"{int((losses <= 1.01 * losses[0]).sum())} of {len(fits)}",
                     "yes" if h.agreement(fits) else "no", f"{spread[j]:.2f}% ({NAMES[j]})", f"{min(f['nfev'] for f in fits)}-{max(f['nfev'] for f in fits)}"])
table(["arm", "rot", "loss", "vs control", "ratio", "delay s", "rear grip", "rear stiffness", "front grip A / B / C", "front stiffness A / B / C", "exponent",
       "within 0.5% of a bound", "starts within 1% of best", "best three agree", "largest spread in best three", "evaluations"], rows)

print("T2")
rows = []
for a in ARMS:
    e = {(label, k): R[a, k][label]["extremes"].loc["all"] for label in ("fit", "check") for k in KS}
    def cell(label, column):
        v = [int(e[label, k][column]) for k in KS]
        return f"{sum(v)} ({' / '.join(map(str, v))})"
    rows.append([a] + [cell("fit", c) for c in ("extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1")]
                + [cell("check", c) for c in ("extreme", "extreme_front_grip_1.1")])
table(["arm", "fit frame: at the fit", "ratio x0.9", "ratio x1.1", "front grip x0.9", "front grip x1.1", "check frame: at the fit", "front grip x1.1"], rows)
print("turns", [int(R["control", k]["fit"]["extremes"].loc["all", "turns"]) for k in KS], [int(R["control", k]["check"]["extremes"].loc["all", "turns"]) for k in KS])
print("nonfinite total", sum(R[a, k][label]["nonfinite"] for a in ARMS for k in KS for label in ("fit", "check")), "rejected starts", sum(len(R[a, k]["rejected"]) for a in ARMS for k in KS),
      "status set", sorted({f["status"] for a in ARMS for k in KS for f in R[a, k]["fits"]}), "max nfev", max(f["nfev"] for a in ARMS for k in KS for f in R[a, k]["fits"]))

print("T3")
bins = list(R["control", 1]["fit"]["bias"].index)
rows = []
for a in ARMS + ["formula"]:
    src, key, skey = (a, "bias", "slope") if a != "formula" else ("control", "bias_formula", "slope_formula")
    b = [R[src, k]["fit"][key] for k in KS]
    rows.append([a] + [f"{np.mean([t.loc[x, 'pooled'] for t in b]):+.2f}" for x in bins]
                + [tri([t.loc["-0.8 to -0.5", "pooled"] for t in b], "{:+.2f}"),
                   " / ".join(f"{t.loc['-0.8 to -0.5', 'date_mean']:+.2f} ({t.loc['-0.8 to -0.5', 'date_se']:.2f})" for t in b),
                   tri([R[src, k]["fit"][skey]["raw"] for k in KS], "{:+.2f}"), tri([R[src, k]["fit"][skey]["smooth"] for k in KS], "{:+.2f}"),
                   tri([R[src, k]["check"][skey]["raw"] for k in KS], "{:+.2f}")])
table(["arm"] + bins + ["-0.8 to -0.5 by rotation", "same, date means (se)", "slope, raw effort", "slope, smoothed", "slope, check frame, raw"], rows)
print("samples per bin, fit frame r1/r2/r3:", {x: tri([R["control", k]["fit"]["bias"].loc[x, "samples"] for k in KS], "{:.0f}") for x in bins})
print("check -0.8 to -0.5 pooled:", {a: tri([R[a, k]["check"]["bias"].loc["-0.8 to -0.5", "pooled"] for k in KS], "{:+.2f}") for a in ARMS})

print("T4")
grid = [1.3, 1.4, 1.5, 1.6, 1.7, 1.8, 1.9, 2.0, 2.5, 3.0]
s = {(a, k): R[a, k]["slice"].set_index("rear_grip") for a in ("control", "A") for k in KS}
table(["rear grip"] + [f"{a} r{k}" for a in ("control", "A") for k in KS],
      [[g] + [f"{s[a, k].loc[g, 'draw_rmse']:.3f} ({s[a, k].loc[g, 'draw_extreme']}; {s[a, k].loc[g, 'frame_extreme']})" for a in ("control", "A") for k in KS] for g in grid])
for a in ("control", "A"):
    for k in KS:
        t = s[a, k]
        clean = min(g for g in t.index if (t.loc[g:, "frame_extreme"] == 0).all())
        print(a, k, f"draw best {t.draw_rmse.min():.3f} at {t.draw_rmse.idxmin()}, at 1.5 {100 * (t.loc[1.5, 'draw_rmse'] / t.draw_rmse.min() - 1):+.2f}%, frame at 1.5 "
              f"{100 * (t.loc[1.5, 'frame_rmse'] / t.frame_rmse.min() - 1):+.2f}% (frame best at {t.frame_rmse.idxmin()}), 2.0 to 3.0 {100 * (t.loc[3.0, 'draw_rmse'] / t.loc[2.0, 'draw_rmse'] - 1):+.2f}%, "
              f"lowest grip with no extreme on the fit frame from there up: {clean}, share of frame extreme at 1.5: {100 * t.loc[1.5, 'frame_extreme'] / len(R[a, k]['fit']['table']):.2f}%")

print("T5")
per = {a: pd.read_csv(HERE / "eval" / f"per_date_check_{a}.csv") for a in ARMS}
rows = []
for a in ARMS:
    for other in ("formula", "control"):
        if a == other:
            continue
        row = [a, "minus " + other]
        for kind in h.KINDS + ["all"]:
            x = per[a][per[a].kind == kind]
            d = (x.model - x[other]).dropna()
            se = d.std() / np.sqrt(len(d))
            signs = "".join("+" if v > 0 else "-" for v in x.assign(d=x.model - x[other]).groupby("rot").d.mean())
            row.append(f"{d.mean():+.3f} ({se:.3f}) {signs}" + (f" [{d.mean() + 2 * se:+.2f}]" if other == "formula" else ""))
        rows.append(row)
table(["arm", "pair"] + h.KINDS + ["all"], rows)
rows = []
for a in ARMS + ["formula"]:
    x = per[a if a != "formula" else "control"]
    col = "model" if a != "formula" else "formula"
    rows.append([a] + [tri([x[(x.kind == kind) & (x.rot == k)][col].mean() for k in KS], "{:.2f}") for kind in h.KINDS + ["all"]])
table(["arm"] + h.KINDS + ["all"], rows)

print("T6")
rows = []
for a in ARMS + ["formula"]:
    src, col = (a, "steady_sum") if a != "formula" else ("control", "steady_sum_formula")
    t = pd.concat([R[src, k]["check"]["table"] for k in KS])
    sums = t.groupby(["kind", "period", "date"])[[col, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    g = (sums[col] / sums.steady_n).groupby(["kind", "period"])
    m, se = g.mean(), g.std() / np.sqrt(g.size())
    rows.append([a] + [f"{m.loc[(kind, p)]:+.2f} ({se.loc[(kind, p)]:.2f})" for kind in ("gentle", "near limit") for p in sorted(t.period.unique())])
table(["arm"] + [f"{kind} {p}" for kind in ("gentle", "near limit") for p in "ABC"], rows)
print("dates per setup:", pd.concat([R["control", k]["check"]["table"] for k in KS]).groupby("period").date.nunique().to_dict())
