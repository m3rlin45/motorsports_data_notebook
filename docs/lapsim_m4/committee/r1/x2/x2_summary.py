"""X2 summary: reads x2/eval/*.pkl and prints the report's tables (markdown) plus the full protocol tables.

Run from the experimenter's worktree:  uv run --no-sync python <this file> > summary_full.md
"""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

HERE = Path(__file__).parent
ARMS = ["control", "A", "B", "S0", "C", "D"]
NAMES = ["ratio", "delay", "rear grip", "rear stiff", "fg A", "fs A", "fg B", "fs B", "fg C", "fs C", "exponent"]
LOWER = h.LOWER + [0.6, 3.0] * 3 + [0.0]
UPPER = h.UPPER + [2.0, 45.0] * 3 + [1.0]
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
R = {(a, k): pickle.load(open(HERE / "eval" / f"{a}_r{k}.pkl", "rb")) for a in ARMS for k in (1, 2, 3) if (HERE / "eval" / f"{a}_r{k}.pkl").exists()}
arms = [a for a in ARMS if all((a, k) in R for k in (1, 2, 3))]


def md(frame, digits=3):
    return frame.round(digits).to_string()


def three(values, fmt="{:.3f}"):
    return " / ".join(fmt.format(v) for v in values)


print("## S1. Selected fits (fit draw, 240 turns): loss is pooled yaw RMSE in deg/s")
rows = []
for a in arms:
    for k in (1, 2, 3):
        r = R[a, k]
        fits = r["fits"]
        th = r["theta"]
        n = len(th)
        top = np.array([f["theta"] for f in fits[:3]])
        losses = np.array([f["rmse"] for f in fits])
        hit = h.at_bounds(th, LOWER[:10] + ([0.0] if n == 11 else []), UPPER[:10] + ([1.0] if n == 11 else []))
        spread = (top.max(0) - top.min(0)) / np.maximum(np.abs(top).mean(0), 1e-9)
        rows.append(dict(arm=a, rot=k, loss=fits[0]["rmse"], vs_control_pct=100 * (fits[0]["rmse"] / R["control", k]["fits"][0]["rmse"] - 1),
                         **{NAMES[i]: th[i] for i in range(n)}, at_bound=", ".join(NAMES[i] for i in hit) or "none",
                         starts=len(fits), rejected=len(r["rejected"]), within_1pct=int((losses <= 1.01 * losses[0]).sum()), agree3=h.agreement(fits),
                         worst_loss=losses.max(), max_spread_top3_pct=100 * spread.max(), spread_param=NAMES[int(spread.argmax())],
                         on_budget=sum(f["status"] == 0 for f in fits), nfev_max=max(f["nfev"] for f in fits),
                         eval_check=abs(r["draw_rmse"] - fits[0]["rmse"])))
S1 = pd.DataFrame(rows)
print(md(S1.set_index(["arm", "rot"]), 3))

print("\n## S1b. Every start (sorted by cost)")
for (a, k), r in R.items():
    print(f"\n{a} rotation {k}")
    for f in r["fits"]:
        print(f"  {f['rmse']:.4f} nfev {f['nfev']:3d} status {f['status']} start#{f['start_index']:2d} theta {np.round(f['theta'], 3).tolist()}")
    for f in r["rejected"]:
        print("  REJECTED", f)

print("\n## S2. Extremes (turns with |sideways speed| > forward speed). Columns: at the fit, ratio x0.9, x1.1, front grip x0.9, x1.1")
rows = []
for a in arms:
    for label in ("fit", "check"):
        for k in (1, 2, 3):
            e = R[a, k][label]["extremes"].loc["all"]
            rows.append(dict(arm=a, frame=label, rot=k, turns=e.turns, nominal=e.extreme, ratio09=e["extreme_ratio_0.9"], ratio11=e["extreme_ratio_1.1"],
                             fg09=e["extreme_front_grip_0.9"], fg11=e["extreme_front_grip_1.1"], nonfinite=R[a, k][label]["nonfinite"],
                             steady_mismatch=R[a, k][label]["steady_mismatch"]))
S2 = pd.DataFrame(rows)
print(md(S2.set_index(["arm", "frame", "rot"]), 4))
print("\nTotals over rotations")
print(md(S2.groupby(["arm", "frame"], sort=False)[["turns", "nominal", "ratio09", "ratio11", "fg09", "fg11", "nonfinite"]].sum()))
print("\nBy speed drop (m/s), summed over rotations: nominal | front grip x1.1 | turns")
for label in ("fit", "check"):
    rows = {}
    for a in arms:
        e = sum(R[a, k][label]["extremes"] for k in (1, 2, 3))
        rows[a] = {b: f"{e.loc[b, 'extreme']} | {e.loc[b, 'extreme_front_grip_1.1']} | {e.loc[b, 'turns']}" for b in e.index}
    print(label, "frame")
    print(pd.DataFrame(rows).T.to_string())

print("\n## S3. Bias against longitudinal g (deg/s), steady samples above 0.3 lateral g")
for label in ("fit", "check"):
    print(f"\n{label} frame, mean over samples, rotations 1 / 2 / 3")
    rows = {}
    for a in arms:
        rows[a] = {b: three([R[a, k][label]["bias"].loc[b, "pooled"] for k in (1, 2, 3)], "{:+.2f}") for b in R[a, 1][label]["bias"].index}
    rows["formula"] = {b: three([R["control", k][label]["bias_formula"].loc[b, "pooled"] for k in (1, 2, 3)], "{:+.2f}") for b in R["control", 1][label]["bias"].index}
    rows["samples"] = {b: three([R["control", k][label]["bias"].loc[b, "samples"] for k in (1, 2, 3)], "{:.0f}") for b in R["control", 1][label]["bias"].index}
    print(pd.DataFrame(rows).T.to_string())
    print(f"\n{label} frame, mean over dates of per-date means (se; dates), rotations 1 / 2 / 3")
    rows = {}
    for a in arms:
        rows[a] = {b: " / ".join(f"{t.loc[b, 'date_mean']:+.2f} ({t.loc[b, 'date_se']:.2f}; {t.loc[b, 'dates']:.0f})" for t in (R[a, k][label]["bias"] for k in (1, 2, 3)))
                   for b in R[a, 1][label]["bias"].index}
    print(pd.DataFrame(rows).T.to_string())
    print(f"\n{label} frame, slope in deg/s per g, rotations 1 / 2 / 3")
    rows = {a: {s: three([R[a, k][label]["slope"][s] for k in (1, 2, 3)], "{:+.2f}") for s in ("raw", "smooth")} for a in arms}
    rows["formula"] = {s: three([R["control", k][label]["slope_formula"][s] for k in (1, 2, 3)], "{:+.2f}") for s in ("raw", "smooth")}
    print(pd.DataFrame(rows).T.to_string())

print("\n## S4. Rear-grip slice at the selected fit (no refit): pooled RMSE on the fit draw (extremes on the draw) | on the fit frame (extremes)")
rows = {}
for a in ("control", "A"):
    for k in (1, 2, 3):
        if (a, k) in R and "slice" in R[a, k]:
            s = R[a, k]["slice"].set_index("rear_grip")
            rows[f"{a} r{k}"] = {g: f"{s.loc[g, 'draw_rmse']:.3f} ({s.loc[g, 'draw_extreme']}) | {s.loc[g, 'frame_rmse']:.3f} ({s.loc[g, 'frame_extreme']})" for g in s.index}
            best = s.draw_rmse.min()
            bestf = s.frame_rmse.min()
            print(f"{a} r{k}: draw best {best:.4f} at {s.draw_rmse.idxmin()}; at 1.5: {s.loc[1.5, 'draw_rmse']:.4f} ({100 * (s.loc[1.5, 'draw_rmse'] / best - 1):+.2f}%); "
                  f"2.0 to 3.0: {100 * (s.loc[3.0, 'draw_rmse'] / s.loc[2.0, 'draw_rmse'] - 1):+.2f}%; frame best {bestf:.4f} at {s.frame_rmse.idxmin()}; "
                  f"frame at 1.5: {100 * (s.loc[1.5, 'frame_rmse'] / bestf - 1):+.2f}%; lowest grip with no extreme on the frame: "
                  f"{min((g for g in s.index if (s.loc[g:, 'frame_extreme'] == 0).all()), default=None)}; nonfinite {s.nonfinite.sum()}")
print(pd.DataFrame(rows).to_string())

print("\n## S5. Check frame: yaw RMSE per date averaged over dates (deg/s)")
rows = []
diffs = {}
for a in arms:
    for k in (1, 2, 3):
        c = R[a, k]["check"]
        d, p = c["daily"], c["paired"]
        pc = h.paired(c["table"], "sse", "sse", other=R["control", k]["check"]["table"])
        for kind in d.index:
            rows.append(dict(arm=a, rot=k, kind=kind, model=d.loc[kind, "sse"], formula=d.loc[kind, "sse_formula"], dates=d.loc[kind, "dates"],
                             vs_formula=p.loc[kind, "mean"], vs_formula_sd=p.loc[kind, "sd"], vs_formula_se=p.loc[kind, "se"],
                             vs_control=pc.loc[kind, "mean"], vs_control_sd=pc.loc[kind, "sd"], vs_control_se=pc.loc[kind, "se"]))
        m = h.per_date(c["table"], "sse")
        diffs[a, k] = pd.DataFrame(dict(model=m, formula=h.per_date(c["table"], "sse_formula"), control=h.per_date(R["control", k]["check"]["table"], "sse")))
S5 = pd.DataFrame(rows)
print(md(S5.set_index(["arm", "rot", "kind"])))
print("\nPooled over the three rotations' check dates (each date once): paired difference mean, sd, se, dates, 2se test, sign per rotation")
rows = []
for a in arms:
    alld = pd.concat([diffs[a, k].assign(rot=k) for k in (1, 2, 3)]).reset_index()
    alld.to_csv(HERE / "eval" / f"per_date_check_{a}.csv", index=False)
    for kind in h.KINDS + ["all"]:
        x = alld[alld.kind == kind]
        for name, other in (("vs formula", "formula"), ("vs control", "control")):
            if a == "control" and other == "control":
                continue
            dd = (x.model - x[other]).dropna()
            signs = "".join("+" if v > 0 else "-" if v < 0 else "0" for v in (x.assign(d=x.model - x[other]).groupby("rot").d.mean()))
            se = dd.std() / np.sqrt(len(dd))
            rows.append(dict(arm=a, kind=kind, pair=name, model=x.model.mean(), other=x[other].mean(), mean=dd.mean(), sd=dd.std(), se=se, dates=len(dd),
                             beyond_2se=abs(dd.mean()) > 2 * se, signs_r123=signs, plus_2se=dd.mean() + 2 * se))
S5p = pd.DataFrame(rows)
print(md(S5p.set_index(["arm", "kind", "pair"])))

print("\n## S6. Steady bias by type and setup (deg/s): mean over dates (se; dates)")
for label in ("fit", "check"):
    for k in (1, 2, 3):
        rows = {}
        for a in arms:
            t = R[a, k][label]["steady"]
            rows[a] = {f"{kind} {p[-1]}": f"{t.loc[(kind, p), 'mean']:+.2f} ({t.loc[(kind, p), 'se']:.2f}; {t.loc[(kind, p), 'dates']:.0f})" for kind, p in t.index}
        t = R["control", k][label]["steady_formula"]
        rows["formula"] = {f"{kind} {p[-1]}": f"{t.loc[(kind, p), 'mean']:+.2f} ({t.loc[(kind, p), 'se']:.2f}; {t.loc[(kind, p), 'dates']:.0f})" for kind, p in t.index}
        print(f"\n{label} frame, rotation {k}")
        print(pd.DataFrame(rows).T.to_string())
print("\nCheck frames pooled over rotations (27 dates, each once): mean over dates (se)")
rows = {}
for a in arms + ["formula"]:
    src, col = (a, "steady_sum") if a != "formula" else ("control", "steady_sum_formula")
    t = pd.concat([R[src, k]["check"]["table"] for k in (1, 2, 3)])
    sums = t.groupby(["kind", "period", "date"])[[col, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per = (sums[col] / sums.steady_n).groupby(["kind", "period"])
    rows[a] = {f"{kind} {p[-1]}": f"{per.mean().loc[(kind, p)]:+.2f} ({(per.std() / np.sqrt(per.size())).loc[(kind, p)]:.2f})" for kind, p in per.mean().index}
print(pd.DataFrame(rows).T.to_string())

print("\n## S7. Fit-draw RMSE by turn type (deg/s), rotations 1 / 2 / 3")
print(pd.DataFrame({a: {kind: three([R[a, k]["draw_rmse_by_kind"][kind] for k in (1, 2, 3)]) for kind in h.KINDS} for a in arms}).T.to_string())
