
"""m4-validation, round 4. Is V1's turn-by-turn gain error predictable from the allowed inputs? A diagnostic learner on V1's saved
check-date output (chair_target_dc.pkl): target = the per-turn best gain, features = summaries of steering, speed, bank and grade only.
Folds are the three check groups. Not a candidate; nothing is fitted to the bicycle model."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
try:
    from sklearn.ensemble import HistGradientBoostingRegressor
except Exception as err:
    print("no sklearn:", err); raise SystemExit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows()
t = w.merge(pd.read_pickle(C / "chair_target_dc.pkl")[["window_id", "sse", "pp", "py", "gain", "sse_gain", "best_shift"]], on="window_id")
dev = h.dev().set_index("window_id"); ex = merit.extra()
rows = []
for wid in t.window_id:
    turn, e = dev.turn[wid], ex.loc[wid]
    s, v, tt = turn.steer, turn.speed, turn.t
    acc = np.gradient(v, tt)
    bank = np.zeros_like(tt) if turn.bank is None else turn.bank; grade = np.zeros_like(tt) if turn.grade is None else turn.grade
    rows.append(dict(window_id=wid, v_mean=v.mean(), v_min=v.min(), v_max=v.max(), s_abs=np.abs(s).mean(), s_peak=np.abs(s).max(), s_rate=np.abs(np.gradient(s, tt)).mean(), s_rate_peak=np.abs(np.gradient(s, tt)).max(),
                     acc_mean=acc.mean(), acc_min=acc.min(), acc_max=acc.max(), dur=tt[-1] - tt[0], bank=float(np.mean(bank * np.sign(s.mean() or 1))), grade=float(np.mean(grade)),
                     demand=float(np.mean(np.abs(s) * v * v)), thr=float(np.mean(e.throttle)), brk=float(np.mean(e.brake)), thr_max=float(np.max(e.throttle)), brk_max=float(np.max(e.brake))))
f = t.merge(pd.DataFrame(rows), on="window_id")
f["per"] = f.period.str[-1].map({"A": 0, "B": 1, "C": 2})
f["grp"] = f.fold.map({fo: k for k, fs in h.GROUPS.items() for fo in fs})
BASE = ["v_mean", "v_min", "v_max", "s_abs", "s_peak", "s_rate", "s_rate_peak", "acc_mean", "acc_min", "acc_max", "dur", "bank", "grade", "demand", "per"]
PED = BASE + ["thr", "brk", "thr_max", "brk_max"]

def M(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()

def learn(cols, label, by="grp"):
    f["g_hat"] = np.nan
    for k in sorted(f[by].unique()):
        tr, te = f[(f[by] != k) & (f.group == "gripping") & f.gain.between(0.3, 2.0)], f[f[by] == k]
        m = HistGradientBoostingRegressor(max_iter=300, learning_rate=0.05, max_leaf_nodes=15, min_samples_leaf=40, random_state=0)
        m.fit(tr[cols], tr.gain, sample_weight=tr.pp)
        f.loc[te.index, "g_hat"] = m.predict(te[cols])
    f["sse_hat"] = f.yaw2 - 2 * f.g_hat * f.py + f.g_hat**2 * f.pp
    g = f[(f.group == "gripping") & f.gain.between(0.3, 2.0)]
    r2 = {k: round(1 - ((d.gain - d.g_hat)**2 * d.pp).sum() / ((d.gain - np.average(d.gain, weights=d.pp))**2 * d.pp).sum(), 2) for k, d in g.groupby("kind")}
    print(f"{label}: weighted R2 of the per-turn gain on held-out groups, gripping turns, by type {r2}")
    return {r: M(d, "sse_hat") for r, d in (("all", f), *[(k, f[f.kind == k]) for k in merit.KINDS], ("gripping", f[f.group == "gripping"]), ("sliding", f[f.group == "sliding"]))}

out = {"V1": {r: M(d, "sse") for r, d in (("all", f), *[(k, f[f.kind == k]) for k in merit.KINDS], ("gripping", f[f.group == "gripping"]), ("sliding", f[f.group == "sliding"]))},
       "gain per turn (uses the answer)": {r: M(d, "sse_gain") for r, d in (("all", f), *[(k, f[f.kind == k]) for k in merit.KINDS], ("gripping", f[f.group == "gripping"]), ("sliding", f[f.group == "sliding"]))}}
out["gain learned from steering and speed summaries"] = learn(BASE, "steering, speed, bank, grade")
out["... plus throttle and brake summaries"] = learn(PED, "plus throttle and brake")
out["... held out by circuit instead"] = learn(BASE, "steering, speed; folds = circuits", by="circuit")
print(pd.DataFrame(out).round(1).to_string())
print("spread of the per-turn gain, gripping turns (sd, weighted by predicted energy):", {k: round(float(np.sqrt(np.average((d.gain - np.average(d.gain, weights=d.pp))**2, weights=d.pp))), 3) for k, d in f[(f.group == 'gripping') & f.gain.between(0.3, 2.0)].groupby('kind')})
