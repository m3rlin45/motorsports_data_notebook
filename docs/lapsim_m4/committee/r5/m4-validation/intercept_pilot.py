
"""m4-validation, round 5 pilot on Y1's saved pair table (r4/y1/pairs.pkl; nothing simulated, nothing fitted to a model).
Does an extrapolation to zero input mismatch inside each reference window give a floor, and does it return zero when V1's
simulated yaw stands in for the measurement in both passes (true floor zero)?
Per pair: r = squared yaw difference / squared yaw of the reference on the scored fixes. Model: r = a_i + b1 dsteer^2 + b2 dspeed^2,
a_i per reference window, slopes per turn type; floor of a window = a_i / 2 of its squared yaw."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import harness as h, merit
dev = h.dev()
w = merit.windows().set_index("window_id").loc[list(dev.window_id)].reset_index()
w["i"] = np.arange(len(w))
v1 = pd.read_pickle(C / "chair_target_dc.pkl")[["window_id", "sse"]]
w = w.merge(v1, on="window_id")
P = pd.read_pickle(C / "r4" / "y1" / "pairs.pkl")
P = P[(~P.same_date) & (P.share_ov >= 0.6)].merge(w[["i", "kind", "group", "date"]], on="i")
P = P[P.group == "gripping"]
def M(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col].clip(lower=0) / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()
def run(P, top, minp, cols=("dsteer", "dspeed"), label=""):
    Q = P[(P.dsteer <= top) & (P.dspeed <= 0.5 * top)]
    Q = Q[Q.groupby("i").j.transform("size") >= minp].copy()
    out = {}
    for src, e in (("measured", "ep_L1"), ("V1 in both passes", "ev_L1"), ("formula in both passes", "ef_L1")):
        Q["r"] = Q[e] / Q.y2_L1; Q["wt"] = Q.y2_L1
        a = []
        for kind, g in Q.groupby("kind"):
            X = np.column_stack([g[c].to_numpy() ** 2 for c in cols]); y = g.r.to_numpy(); wt = g.wt.to_numpy()
            idx = g.i.to_numpy(); u, inv = np.unique(idx, return_inverse=True)
            sw = np.bincount(inv, wt); mx = np.column_stack([np.bincount(inv, wt * X[:, k]) / sw for k in range(X.shape[1])]); my = np.bincount(inv, wt * y) / sw
            Xd, yd = (X - mx[inv]) * np.sqrt(wt)[:, None], (y - my[inv]) * np.sqrt(wt)
            b = np.linalg.lstsq(Xd, yd, rcond=None)[0]
            a.append(pd.DataFrame(dict(i=u, a=my - mx @ b, raw=my, kind=kind, b1=b[0], b2=b[1] if len(b) > 1 else np.nan)))
        out[src] = pd.concat(a)
    t = w.merge(out["measured"][["i", "a", "raw"]], on="i").merge(out["V1 in both passes"][["i", "a", "raw"]].rename(columns=dict(a="av", raw="rawv")), on="i").merge(
        out["formula in both passes"][["i", "a"]].rename(columns=dict(a="af")), on="i")
    t["floor"] = t.a / 2 * t.yaw2; t["bias"] = t.av / 2 * t.yaw2; t["biasf"] = t.af / 2 * t.yaw2; t["unc"] = t.raw / 2 * t.yaw2; t["uncv"] = t.rawv / 2 * t.yaw2
    def sgn(d, col):
        s = d.groupby("date")[["samples", "yaw2", col]].sum()
        return 100 * (np.sign(s[col]) * np.sqrt(s[col].abs() / s.samples)).mean() / np.sqrt(s.yaw2 / s.samples).mean()
    rows = []
    for name, d in [("gripping", t)] + [(k, t[t.kind == k]) for k in merit.KINDS]:
        if len(d) < 50: continue
        v = M(d, "sse"); f = sgn(d, "floor")
        rows.append(f"   {name:17s} windows {len(d):5d} ({100 * len(d) / (w[w.group == 'gripping'].kind == name).sum() if name != 'gripping' else 100 * len(d) / (w.group == 'gripping').sum():4.1f}%) dates {d.date.nunique():2d} | mean of pairs, uncorrected {M(d, 'unc'):5.2f} | intercept: measured {f:5.2f}, V1 in both {sgn(d, 'bias'):5.2f}, formula in both {sgn(d, 'biasf'):5.2f} | V1 as a model on these windows {v:5.2f} | intercept in grid units {12.37 * f / M(t, 'sse') if name == 'gripping' else float('nan'):5.2f}")
    sl = out["measured"].groupby("kind")[["b1", "b2"]].first(); sv = out["V1 in both passes"].groupby("kind")[["b1", "b2"]].first()
    print(f"{label} pairs {len(Q)}, reference windows {Q.i.nunique()}"); print("\n".join(rows))
    print("   slopes on dsteer^2, dspeed^2 (measured | V1 in both): " + "; ".join(f"{k}: {sl.b1[k]:.2f}, {sl.b2[k]:.2f} | {sv.b1[k]:.2f}, {sv.b2[k]:.2f}" for k in sl.index))
for top in (0.20, 0.15, 0.10):
    for minp in (5, 10):
        run(P, top, minp, label=f"steering within {int(100 * top)}%, speed within {100 * top / 2:.1f}%, {minp} partners or more:")
