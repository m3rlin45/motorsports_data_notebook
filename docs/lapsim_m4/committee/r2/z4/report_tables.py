"""Z4: markdown tables for the report, from stage2/*.pkl. Run: uv run --no-sync python <this file> > report_tables.md"""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402
import candidate as c  # noqa: E402

OUT = Path(__file__).parent
S2 = OUT / "stage2"
ARMS = {"1,0.5": h.options(1.0, 0.5), "0.5,0.5": h.options(0.5, 0.5), "0.6,0.6": h.options(0.6, 0.6), "0.5,1": h.options(0.5, 1.0)}
REF = "0.5,0.5"
NAMES = ["Inferno 86 A", "Inferno 86 B", "Inferno 86 C"]
EXT = ["extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1"]
KINDS = h.KINDS


def load(*key):
    path = S2 / ("_".join(str(p) for p in key) + ".pkl")
    return pickle.loads(path.read_bytes()) if path.exists() else None


def bias(table, column="steady_sum"):
    sums = table.groupby(["kind", "date"])[[column, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per_date = sums[column] / sums.steady_n
    g = per_date.groupby("kind")
    return pd.DataFrame(dict(mean=g.mean(), se=g.std() / np.sqrt(g.size())))


sel, posts = {}, {}
for k in (1, 2, 3):
    for arm in ARMS:
        fits = [load("fit", k, arm, i) for i in range(8)]
        post = load("post", k, arm)
        if all(f is not None for f in fits) and post is not None:
            sel[(k, arm)] = sorted(fits, key=lambda f: f["cost"])
            posts[(k, arm)] = post

print("FITS")
print("| Rotation, (p, q) | Objective | Starts within 1% | Parameters on a bound | Rear grip, stiffness | Ratio, delay (s) | Wall at the fit, grid / refined | Slope, fit frame (smoothed; check frame) | Extremes at front grip +10%, fit / check frame | Other extremes |")
print("|---|---:|---|---|---|---|---|---|---:|---|")
for (k, arm), fits in sel.items():
    best, post = fits[0], posts[(k, arm)]
    v, reach = best["values"], c.reaching(fits)
    spec = c.pinned(NAMES, ARMS[arm])
    w = post["wall"]["wall_all"]
    f, ch = post["fit"]["table"], post["check"]["table"]
    other = []
    for col, label in zip(EXT[:4], ["at the fit", "ratio -10%", "ratio +10%", "front grip -10%"]):
        n = (int(f[col].sum()), int(ch[col].sum()))
        if sum(n):
            other.append(f"{label} {n[0]} / {n[1]}")
    bounds = ", ".join(b.replace("_", " ") for b in c.bounds_hit(best["theta"], spec)) or "none"
    print(f"| {k}, ({arm.replace(',', ', ')}) | {best['rmse']:.4f} | {reach['within']} of 8 | {bounds} | {v['rear_grip']:.3f}, {v['rear_stiffness']:.1f} | "
          f"{v['ratio']:.2f}, {v['delay']:.3f} | {w[0]} / {w[1]} | {post['fit']['slope']['raw']:+.2f} ({post['fit']['slope']['smooth']:+.2f}; {post['check']['slope']['raw']:+.2f}) | "
          f"{int(f['extreme_front_grip_1.1'].sum())} / {int(ch['extreme_front_grip_1.1'].sum())} | {'; '.join(other) or 'none'} |")

print("\nSTARTS: at budget, statuses, nfev, nonfinite, spread within 1% (largest relative range and its parameter)")
for (k, arm), fits in sel.items():
    sp = c.spread(fits)["within_1pct"]
    worst = max((v, n) for n, v in sp.items() if n not in ("objective", "delay"))
    print(k, arm, "at budget", c.reaching(fits)["at_budget"], "statuses", "".join(str(f["status"]) for f in fits), "nfev", min(f["nfev"] for f in fits), max(f["nfev"] for f in fits),
          "objective range %.4f-%.4f" % (fits[0]["rmse"], fits[-1]["rmse"]), "nonfinite", posts[(k, arm)]["fit"]["nonfinite"] + posts[(k, arm)]["check"]["nonfinite"],
          "largest spread %.3f %s" % worst, "delay range %.4f" % sp["delay"], "ratio %.4f" % sp["ratio"])

done = [k for k in (1, 2, 3) if all((k, arm) in posts for arm in ARMS if arm != "0.5,1")]
arms = [arm for arm in ARMS if all((k, arm) in posts for k in done)]
print("\nrotations complete for the three predicted arms:", done, "; arms reported pooled:", arms)
pooled = {arm: pd.concat([posts[(k, arm)]["check"]["table"] for k in done]) for arm in arms}
print("check dates pooled:", pooled[REF].date.nunique())

print("\nCHECK RMSE")
print("| Turn type | Formula | (0.5, 0.5) | (1, 0.5) | (0.6, 0.6) | (1, 0.5) minus (0.5, 0.5): mean (se), by rotation | (0.6, 0.6) minus (0.5, 0.5): mean (se), by rotation | (0.5, 0.5) minus formula: mean (se), plus 2 se |")
print("|---|---:|---:|---:|---:|---|---|---|")
daily = {arm: h.daily(t) for arm, t in pooled.items()}
for kind in KINDS + ["all"]:
    cells = [f"{daily[REF].sse_formula[kind]:.3f}"] + [f"{daily[arm].sse[kind]:.3f}" for arm in (REF, "1,0.5", "0.6,0.6")]
    for arm in ("1,0.5", "0.6,0.6"):
        p = h.paired(pooled[arm], "sse", "sse", other=pooled[REF]).loc[kind]
        per = [h.paired(posts[(k, arm)]["check"]["table"], "sse", "sse", other=posts[(k, REF)]["check"]["table"])["mean"][kind] for k in done]
        cells.append(f"{p['mean']:+.3f} ({p['se']:.3f}), t = {p['mean'] / p['se']:+.1f}; " + " / ".join(f"{x:+.3f}" for x in per))
    m = h.paired(pooled[REF]).loc[kind]
    cells.append(f"{m['mean']:+.3f} ({m['se']:.3f}), {m['mean'] + 2 * m['se']:+.3f}")
    print(f"| {kind.capitalize()} | " + " | ".join(cells) + " |")

print("\nPAIRED DETAIL (arm minus (0.5,0.5), pooled): mean, sd, se, dates, share below zero")
for arm in arms:
    if arm != REF:
        print(arm)
        print(h.paired(pooled[arm], "sse", "sse", other=pooled[REF]).round(4).to_string())
print("\nMODEL MINUS FORMULA pooled, per arm: mean (se) plus 2 se")
for arm in arms:
    m = h.paired(pooled[arm])
    print(arm, " | ".join(f"{kind}: {m['mean'][kind]:+.3f} ({m['se'][kind]:.3f}) {m['mean'][kind] + 2 * m['se'][kind]:+.3f}" for kind in KINDS + ["all"]))
print("\nPER ROTATION daily check RMSE (deg/s) by arm: gentle / medium / near limit / direction change / all")
for (k, arm), post in posts.items():
    d = h.daily(post["check"]["table"])
    print(k, arm, " / ".join(f"{d.sse[kind]:.3f}" for kind in KINDS + ["all"]), "| formula", " / ".join(f"{d.sse_formula[kind]:.3f}" for kind in KINDS + ["all"]))
print("\nSTEADY BIAS on check dates pooled (deg/s): mean (se) by kind")
for arm in arms:
    b = bias(pooled[arm])
    print(arm, " | ".join(f"{kind}: {b['mean'][kind]:+.2f} ({b['se'][kind]:.2f})" for kind in KINDS))
b = bias(pooled[REF], "steady_sum_formula")
print("formula", " | ".join(f"{kind}: {b['mean'][kind]:+.2f} ({b['se'][kind]:.2f})" for kind in KINDS))
print("\nBIAS BY LONGITUDINAL G, fit frame, bin -0.8 to -0.5 and below -0.8, per rotation")
for (k, arm), post in posts.items():
    bt = post["fit"]["bias"]
    print(k, arm, "below -0.8: %+.2f" % bt.pooled.iloc[0], "-0.8 to -0.5: %+.2f" % bt.pooled.iloc[1], "slope raw %+.3f smooth %+.3f check raw %+.3f check smooth %+.3f" % (
        post["fit"]["slope"]["raw"], post["fit"]["slope"]["smooth"], post["check"]["slope"]["raw"], post["check"]["slope"]["smooth"]))
print("\nWALL AT THE FIT: all braking development turns (grid, refined); fit-frame braking turns (grid, refined); counts by rear grip")
for (k, arm), post in posts.items():
    w = post["wall"]
    print(k, arm, w["wall_all"], w["wall_fit"], " ".join(f"{r}:{int(v.sum())}" for r, v in sorted(w["flags"].items())))
print("\nTRAINING OBJECTIVE relative to (0.5,0.5), percent")
for (k, arm), fits in sel.items():
    if (k, REF) in sel:
        print(k, arm, "%.4f %+.2f%%" % (fits[0]["rmse"], 100 * (fits[0]["rmse"] / sel[(k, REF)][0]["rmse"] - 1)))
