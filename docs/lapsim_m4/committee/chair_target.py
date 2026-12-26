"""Chair. Reading aid: what an all-turns figure of 12% would need. Saved tables only; development dates; no fit, no held-out read."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h

KINDS = ["gentle", "medium", "near limit", "direction change", "all"]
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)


def energy(frame):
    return pd.DataFrame(dict(window_id=frame.window_id.values, yaw2=[float(t.yaw @ t.yaw) for t in frame.turn]))


def pct(table, column):
    both = pd.concat([table, table.assign(kind="all")])
    sums = both.groupby(["kind", "date"])[["samples", "yaw2", column]].sum()
    rmse = np.sqrt(sums[column] / sums.samples).groupby("kind").mean()
    rms = np.sqrt(sums.yaw2 / sums.samples).groupby("kind").mean()
    return (100 * rmse / rms).reindex(KINDS), rmse.reindex(KINDS)


dev = h.dev()
ed = energy(dev)
draws = json.loads((HERE / "r2" / "z3" / "draws.json").read_text())
print("draws keys", list(draws)[:6], type(next(iter(draws.values()))))

for variant in ("control", "V1"):
    check = pd.concat([pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")["check"] for k in (1, 2, 3)]).merge(ed, on="window_id")
    p, r = pct(check, "sse")
    pf, rf = pct(check, "sse_formula")
    print("\n==", variant, "check (27 dates)")
    share = check.groupby("kind")[["samples", "sse", "sse_formula"]].sum()
    share = (100 * share / share.sum()).reindex(KINDS[:4]).round(1)
    share["turn_share"] = (100 * check.groupby("kind").size() / len(check)).round(1)
    print(pd.DataFrame(dict(pct=p, rmse=r, formula_pct=pf)).round(2).to_string())
    print("shares of fixes and squared error, %:"); print(share.to_string())
    # scenarios
    cur = p.to_dict()
    for name, target in (("DC at near-limit level", {"direction change": cur["near limit"]}),
                         ("DC at 12%", {"direction change": 12.0}),
                         ("DC and near limit at 12%", {"direction change": 12.0, "near limit": 12.0}),
                         ("near limit at 10%, DC at 15%", {"direction change": 15.0, "near limit": 10.0}),
                         ("every type at 12%", {k: 12.0 for k in KINDS[:4]}),
                         ("every type at 10%, DC at 15%", {"gentle": 10.0, "medium": 10.0, "near limit": 10.0, "direction change": 15.0})):
        t = check.copy()
        t["s"] = t.sse * t.kind.map(lambda k: (target[k] / cur[k]) ** 2 if k in target else 1.0)
        print(f"  scenario {name}: all turns {pct(t, 's')[0]['all']:.1f}%")
    # in-sample: the fit frame of each rotation (same dates as the fit), and the drawn turns themselves
    rows = []
    for k in (1, 2, 3):
        e = pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")
        train = e["train"].merge(ed, on="window_id")
        p_tr, _ = pct(train, "sse")
        c = e["check"].merge(ed, on="window_id")
        p_ck, _ = pct(c, "sse")
        rows.append(pd.DataFrame({f"r{k} fit-dates": p_tr, f"r{k} check-dates": p_ck}))
    print("in-sample dates against check dates, % of turn rate:"); print(pd.concat(rows, axis=1).round(1).to_string())
    # shared error with the formula
    check["rm"] = np.sqrt(check.sse / check.samples); check["rf"] = np.sqrt(check.sse_formula / check.samples)
    corr = check.groupby("kind").apply(lambda d: d.rm.corr(d.rf, method="spearman")).reindex(KINDS[:4])
    check["best"] = np.minimum(check.sse, check.sse_formula)
    print("per-turn rank correlation of model and formula error:", corr.round(2).to_dict())
    print("if each turn took the better of model and formula:", pct(check, "best")[0].round(1).to_dict())
    # concentration: share of squared error in the worst 10% of turns per type
    conc = check.groupby("kind").apply(lambda d: d.sse.nlargest(max(1, len(d) // 10)).sum() / d.sse.sum()).reindex(KINDS[:4])
    print("share of squared error in the worst tenth of turns:", (100 * conc).round(0).to_dict())

# model-free: the part of the gyro signal faster than a 0.3 s running mean (no model driven by steering can follow it closely)
rows = []
for r in dev.itertuples():
    t = r.turn
    lo = np.searchsorted(t.t, t.t - 0.15, "left"); hi = np.searchsorted(t.t, t.t + 0.15, "right")
    total = np.concatenate([[0.0], np.cumsum(t.yaw)])
    fast = t.yaw - (total[hi] - total[lo]) / (hi - lo)
    rows.append(dict(window_id=r.window_id, date=r.date, kind=r.kind, samples=len(t.t), fast=float(fast @ fast), dt=float(np.median(np.diff(t.t)))))
f = pd.DataFrame(rows).merge(ed, on="window_id")
print("\nmedian fix interval s:", f.dt.median())
print("gyro content faster than a 0.3 s running mean, % of turn rate:", pct(f, "fast")[0].round(1).to_dict())
