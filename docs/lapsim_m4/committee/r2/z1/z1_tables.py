"""Z1 tables: reads z1/eval/*.pkl; prints the report's markdown tables (z1/tables.md) and the full protocol tables (z1/summary_full.md).

Run from the experimenter's worktree:  uv run --no-sync python <this file>
"""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

HERE = Path(__file__).parent
ARMS = ["shipped-pooled", "shipped-score", "A-pooled", "A-score"]
KS = (1, 2, 3)
KINDS = h.KINDS + ["all"]
NAMES = ["ratio", "delay", "rear grip", "rear stiffness", "front grip A", "front stiffness A", "front grip B", "front stiffness B", "front grip C", "front stiffness C"]
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
R = {(a, k): pickle.load(open(HERE / "eval" / f"{a}_r{k}.pkl", "rb")) for a in ARMS for k in KS}
out = open(HERE / "tables.md", "w")
full = open(HERE / "summary_full.md", "w")


def table(head, rows, file=out):
    print("| " + " | ".join(head) + " |", file=file)
    print("|" + "|".join(["---"] + ["---:"] * (len(head) - 1)) + "|", file=file)
    for row in rows:
        print("| " + " | ".join(str(x) for x in row) + " |", file=file)
    print(file=file)


def tri(values, fmt="{:.3f}"):
    return " / ".join(fmt.format(v) for v in values)


# per-date check RMSE of every arm and of the formula, each date once
per = []
for k in KS:
    frame = pd.DataFrame({a: h.per_date(R[a, k]["check"]["table"], "sse") for a in ARMS})
    frame["formula"] = h.per_date(R[ARMS[0], k]["check"]["table"], "sse_formula")
    per.append(frame.reset_index().assign(rot=k))
per = pd.concat(per, ignore_index=True)
per.to_csv(HERE / "eval" / "per_date_check.csv", index=False)


def contrast(a, b, kind):
    x = per[per.kind == kind]
    d = (x[a] - x[b]).dropna()
    se = d.std() / np.sqrt(len(d))
    by_rot = x.assign(d=x[a] - x[b]).groupby("rot").d.agg(["mean", "std", "count"])
    return dict(mean=d.mean(), sd=d.std(), se=se, dates=len(d), plus=d.mean() + 2 * se, rot=by_rot["mean"].tolist(),
                rot_se=(by_rot["std"] / np.sqrt(by_rot["count"])).tolist(), signs="".join("+" if v > 0 else "-" for v in by_rot["mean"]))


print("T1 selected fits, r1 / r2 / r3", file=out)
rows = []
for a in ARMS:
    r = [R[a, k] for k in KS]
    th = np.array([x["theta"] for x in r])
    worst = []
    for x in r:
        s = {n: v for n, v in x["spread"]["within_1pct"].items() if n not in ("objective", "delay")}
        n = max(s, key=s.get)
        worst.append(f"{100 * s[n]:.1f}% ({n})")
    rows.append([a, tri([x["fits"][0]["rmse"] for x in r]), tri([x["draw_pooled"] for x in r]), tri([x["draw_score"] for x in r]),
                 tri(th[:, 0], "{:.2f}"), tri(th[:, 1]), tri(th[:, 2]), tri(th[:, 3], "{:.2f}"),
                 " / ".join(", ".join(x["bounds"]) or "none" for x in r),
                 ", ".join(f"{x['reaching']['within']}/{x['reaching']['starts']}" for x in r), ", ".join(str(x["reaching"]["at_budget"]) for x in r),
                 " / ".join(worst), ", ".join(str(max(f["nfev"] for f in x["fits"])) for x in r)])
table(["arm", "own objective", "pooled RMSE on the draw", "score objective on the draw", "ratio", "delay (s)", "rear grip", "rear stiffness",
       "within 0.5% of a bound", "starts within 1% of best", "starts at the budget", "largest parameter range among starts within 1%", "most evaluations"], rows)
rows = []
for a in ARMS:
    th = np.array([R[a, k]["theta"] for k in KS])
    rows.append([a] + [tri(th[:, i], "{:.2f}" if i % 2 == 0 else "{:.1f}") for i in range(4, 10)])
table(["arm"] + NAMES[4:], rows)
print("objective check (own objective recomputed from the per-turn table minus the fit's value):",
      {f"{a} r{k}": round((R[a, k]["draw_pooled"] if a.endswith("pooled") else R[a, k]["draw_score"]) - R[a, k]["fits"][0]["rmse"], 9) for a in ARMS for k in KS}, file=out)
print("nonfinite", sum(R[a, k][f]["nonfinite"] for a in ARMS for k in KS for f in ("fit", "check")), "rejected starts", sum(len(R[a, k]["rejected"]) for a in ARMS for k in KS),
      "status", sorted({f["status"] for a in ARMS for k in KS for f in R[a, k]["fits"]}), "draw turns", [int(R[ARMS[0], k]["fit"]["table"].in_draw.sum()) for k in KS], file=out)

print("\nT2 extremes: total (r1 / r2 / r3)", file=out)
cols = ["extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1"]
rows = []
for a in ARMS:
    row = [a]
    for label in ("fit", "check"):
        for col in cols:
            v = [int(R[a, k][label]["extremes"].loc["all", col]) for k in KS]
            row.append(f"{sum(v)} ({' / '.join(map(str, v))})")
    row.append(" / ".join(str(R[a, k]["draw_extremes"]["extreme"]) + "," + str(R[a, k]["draw_extremes"]["extreme_front_grip_1.1"]) for k in KS))
    rows.append(row)
table(["arm"] + [f"{f}: {n}" for f in ("fit frame", "check frame") for n in ("at the fit", "ratio x0.9", "ratio x1.1", "front grip x0.9", "front grip x1.1")]
      + ["draw: at the fit, front grip x1.1"], rows)
print("turns fit", [len(R[ARMS[0], k]["fit"]["table"]) for k in KS], "check", [len(R[ARMS[0], k]["check"]["table"]) for k in KS], file=out)
for label in ("fit", "check"):
    print(label, "frame by speed drop, summed over rotations: at the fit | front grip x1.1 | turns", file=out)
    for a in ARMS:
        e = sum(R[a, k][label]["extremes"] for k in KS)
        print("  ", a, {b: f"{e.loc[b, 'extreme']} | {e.loc[b, 'extreme_front_grip_1.1']} | {e.loc[b, 'turns']}" for b in e.index}, file=out)

print("\nT3 check RMSE, mean over dates, r1 / r2 / r3", file=out)
table(["arm"] + KINDS, [[a] + [tri([per[(per.kind == kind) & (per.rot == k)][a].mean() for k in KS]) for kind in KINDS] for a in ARMS + ["formula"]])

print("T4 pooled paired differences over check dates: mean (se) signs r1r2r3 [mean + 2 se]", file=out)
pairs = [(a, "formula") for a in ARMS] + [(a, "shipped-pooled") for a in ARMS[1:]] + [("A-score", "A-pooled"), ("shipped-score", "shipped-pooled")]
rows = []
seen = set()
for a, b in pairs:
    if (a, b) in seen:
        continue
    seen.add((a, b))
    row = [f"{a} minus {b}"]
    for kind in KINDS:
        x = contrast(a, b, kind)
        row.append(f"{x['mean']:+.3f} ({x['se']:.3f}) {x['signs']} [{x['plus']:+.3f}]")
    rows.append(row)
table(["pair"] + KINDS, rows)
print("dates per kind", {kind: contrast("A-score", "formula", kind)["dates"] for kind in KINDS}, file=out)

print("\nT5 per rotation, gentle and the other types: A-score minus A-pooled, shipped-score minus shipped-pooled, mean over check dates (se)", file=out)
rows = []
for kind in KINDS:
    xa, xs = contrast("A-score", "A-pooled", kind), contrast("shipped-score", "shipped-pooled", kind)
    rows.append([kind, " / ".join(f"{m:+.3f} ({s:.3f})" for m, s in zip(xa["rot"], xa["rot_se"])), f"{xa['mean']:+.3f} ({xa['se']:.3f})",
                 " / ".join(f"{m:+.3f} ({s:.3f})" for m, s in zip(xs["rot"], xs["rot_se"])), f"{xs['mean']:+.3f} ({xs['se']:.3f})",
                 " / ".join(f"{(a / s if s else float('nan')):.2f}" for a, s in zip(xa["rot"], xs["rot"]))])
table(["type", "A-score minus A-pooled, r1 / r2 / r3", "pooled", "shipped-score minus shipped-pooled, r1 / r2 / r3", "pooled", "ratio of the two, r1 / r2 / r3"], rows)
print("margins per rotation (arm minus formula), mean (se):", file=out)
for a in ARMS:
    print("  ", a, {kind: " / ".join(f"{m:+.3f} ({s:.3f})" for m, s in zip(contrast(a, "formula", kind)["rot"], contrast(a, "formula", kind)["rot_se"])) for kind in KINDS}, file=out)

print("\nT6 steady bias on check dates (deg/s), mean over dates (se): gentle and near limit by setup, pooled over rotations; then gentle per rotation", file=out)
rows = []
for a in ARMS + ["formula"]:
    src, col = (a, "steady_sum") if a != "formula" else (ARMS[0], "steady_sum_formula")
    t = pd.concat([R[src, k]["check"]["table"] for k in KS])
    sums = t.groupby(["kind", "period", "date"])[[col, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    g = (sums[col] / sums.steady_n).groupby(["kind", "period"])
    m, se = g.mean(), g.std() / np.sqrt(g.size())
    allp = sums.groupby(["kind", "date"]).sum()
    ga = (allp[col] / allp.steady_n).groupby("kind")
    per_rot = []
    for k in KS:
        tk = R[src, k]["check"]["table"]
        s = tk[tk.kind == "gentle"].groupby("date")[[col, "steady_n"]].sum()
        v = s[col] / s.steady_n
        per_rot.append(f"{v.mean():+.2f} ({v.std() / np.sqrt(len(v)):.2f})")
    rows.append([a] + [f"{m.loc[(kind, p)]:+.2f} ({se.loc[(kind, p)]:.2f})" for kind in ("gentle", "near limit") for p in sorted(t.period.unique())]
                + [f"{ga.mean().loc['gentle']:+.2f} ({(ga.std() / np.sqrt(ga.size())).loc['gentle']:.2f})", " / ".join(per_rot)])
table(["arm"] + [f"{kind} {p}" for kind in ("gentle", "near limit") for p in "ABC"] + ["gentle, all setups", "gentle, all setups, r1 / r2 / r3"], rows)
out.close()

# full protocol tables
for (a, k), r in R.items():
    print(f"\n## {a} rotation {k}: bounds {r['bounds']} reaching {r['reaching']}", file=full)
    print("spread", r["spread"], file=full)
    for f in r["fits"]:
        print(f"  {f['rmse']:.4f} nfev {f['nfev']:3d} status {f['status']} start#{f['start_index']} {np.round(f['start'][:4], 3).tolist()} theta {np.round(f['theta'], 3).tolist()}", file=full)
    for f in r["rejected"]:
        print("  REJECTED", f, file=full)
    print("draw: pooled", round(r["draw_pooled"], 4), "score", round(r["draw_score"], 4), "by kind", r["draw_by_kind"].round(3).to_dict(), "extremes", r["draw_extremes"], file=full)
    for label in ("fit", "check"):
        print(label, "frame extremes by speed drop\n", r[label]["extremes"].to_string(), file=full)
        print(label, "frame steady bias by type and setup: mean over dates, se, dates\n", r[label]["steady"].round(3).to_string(), file=full)
    print("check frame: RMSE per date averaged over dates\n", r["check"]["daily"].round(3).to_string(), file=full)
    print("check frame: model minus formula per date\n", r["check"]["paired"].round(3).to_string(), file=full)
    print("check frame: minus shipped-pooled per date\n", h.paired(r["check"]["table"], "sse", "sse", other=R["shipped-pooled", k]["check"]["table"]).round(3).to_string(), file=full)
for k in KS:
    print(f"\n## formula rotation {k} steady bias, check frame\n", R[ARMS[0], k]["check"]["steady_formula"].round(3).to_string(), file=full)
full.close()
print(open(HERE / "tables.md").read())
