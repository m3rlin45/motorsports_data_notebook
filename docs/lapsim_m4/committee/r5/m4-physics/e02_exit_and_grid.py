"""m4-physics, round 5. Read-only sizing, nothing fitted.
(1) The grid again with the flagged turns' error outside the slide segment scaled like the gripping row.
(2) What happens after the opposite lock ends: V1's error there by class, and simple exits from the oracle hold.
(3) Gripping needed for each milestone with each Y3 arm's sliding row."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
t = pd.read_pickle(C / "r4" / "m4-physics" / "samples.pkl").set_index("window_id")
on = pd.read_pickle(C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
cl = pd.read_pickle(C / "r4" / "m4-physics" / "classes.pkl")
w = merit.windows().set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index)
grp = w.loc[t.index, "group"]
g0 = merit.merit(pd.DataFrame({"window_id": sse0.index, "v": sse0.to_numpy()}), "v").pct


def rows(v):
    return merit.merit(pd.DataFrame({"window_id": v.index, "v": v.to_numpy()}), "v").pct


seg = {}
for wid, f in on.iterrows():
    r = t.loc[wid]
    seg[wid] = dict(tt=r.t.astype(float), u=np.maximum(r.speed.astype(float), 8), y=r.yaw.astype(float), p=r.pred.astype(float), o=int(f.on), end=int(max(f.pk, f.i1)), s=f.s, steer=r.steer.astype(float), other=bool(cl.loc[wid, "other"]), dur=f.dur)

print("(1) gripping needed, perfect inside the slide from d seconds after onset; outside the segment the flagged turns scale with gripping")
for target in (14.0, 12.0, 10.0):
    need = {}
    for d in (0.0, 0.32, 0.48):
        k = int(round(d / 0.04)); inside, outside = sse0 * 0, sse0.copy()
        for wid, s in seg.items():
            e = s["p"] - s["y"]; a = min(s["o"] + k, s["end"] + 1); b = s["end"] + 1
            inside[wid] = float(e[s["o"]:a] @ e[s["o"]:a]); outside[wid] = float(e[:s["o"]] @ e[:s["o"]] + e[b:] @ e[b:])
        lo, hi = 0.0, 14.0
        for _ in range(40):
            mid = (lo + hi) / 2
            lo, hi = (mid, hi) if rows(inside + outside * (mid / g0["gripping"]) ** 2)["all"] < target else (lo, mid)
        need[d] = round(lo, 1)
    print(f"  all turns {target}: gripping at or below", need)

print("\n(2) after the opposite lock: V1's rmse (deg/s) and share of the flagged turns' squared error")
rowsx = []
for wid, s in seg.items():
    e = s["p"] - s["y"]; b = s["end"] + 1
    rowsx.append(dict(other=s["other"], long=s["dur"] >= 0.3, n=len(e) - b, sse=float(e[b:] @ e[b:]), n1=min(len(e) - b, 25), sse1=float(e[b:b + 25] @ e[b:b + 25]), tot=float(e @ e)))
x = pd.DataFrame(rowsx)
g = x.groupby(["other", "long"]).sum()
g["rmse after"] = np.sqrt(g.sse / g.n); g["rmse first second after"] = np.sqrt(g.sse1 / g.n1); g["share after %"] = 100 * g.sse / x.tot.sum(); g["share first second %"] = 100 * g.sse1 / x.tot.sum()
print(g[["n", "rmse after", "rmse first second after", "share after %", "share first second %"]].round(2).to_string())
out = {"oracle hold, then V1 at once": None}
def run(mode, T=0.0):
    v = sse0.copy()
    for wid, s in seg.items():
        y, p, u = s["y"], s["p"], s["u"]; o, b = s["o"], s["end"] + 1
        hold = p[o] * u[o] / u
        q = p.copy(); q[o:b] = hold[o:b]
        n = len(y)
        if mode == "blend" and b < n:
            k = int(round(T / 0.04)); j = np.arange(b, min(n, b + k)); wgt = 1 - (j - b + 1) / (k + 1)
            q[j] = wgt * hold[j] + (1 - wgt) * p[j]
        if mode == "until V1 returns" and b < n:
            j = b
            while j < n and abs(p[j] - hold[j]) > 5 and (j - b) * 0.04 < T:
                q[j] = hold[j]; j += 1
        if mode == "perfect after" and b < n:
            k = int(round(T / 0.04)); q[b:b + k] = y[b:b + k]
        e = q - y; v[wid] = float(e @ e)
    r = rows(v); return {"sliding": r["sliding"], "direction change": r["direction change"], "all": r["all"]}
out = {"oracle hold, then V1 at once": run("none")}
for T in (0.2, 0.4, 0.8):
    out[f"blend to V1 over {T} s"] = run("blend", T)
for T in (0.5, 1.0, 2.0):
    out[f"hold on until V1 is within 5 deg/s, at most {T} s"] = run("until V1 returns", T)
for T in (0.5, 1.0, 9.0):
    out[f"(bound) perfect for {T} s after"] = run("perfect after", T)
print(pd.DataFrame(out).T.round(2).to_string())

print("\n(3) gripping needed for each milestone at a given sliding row (V1's errors scaled by group)")
tab = {}
for name, sl in (("V1 40.4", 40.4), ("A0 35.9", 35.9), ("A1 34.6", 34.6), ("B 30.3", 30.3), ("C 26.8", 26.8), ("perfect from 0.32 s: 24.0", 24.0), ("perfect from onset: 22.2", 22.2)):
    tab[name] = {}
    for target in (14.0, 12.0, 10.0):
        lo, hi = 0.0, 14.0
        for _ in range(40):
            mid = (lo + hi) / 2
            val = rows(sse0 * np.where(grp == "sliding", (sl / g0["sliding"]) ** 2, (mid / g0["gripping"]) ** 2))["all"]
            lo, hi = (mid, hi) if val < target else (lo, mid)
        tab[name][target] = round(lo, 1)
print(pd.DataFrame(tab).T.to_string())
