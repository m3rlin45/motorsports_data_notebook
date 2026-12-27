
"""m4-numerics, round 5. Read-only. V1's error on flagged turns by phase: before onset, onset to the end of the opposite lock
(Y3's oracle segment), after it. Signed error in the direction of the turn before the slide. Also the follower grid when the
follower is kept to the end of the window, and the phases split by a second opposing run after the longest one."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "r4" / "y2")); sys.path.insert(0, str(C / "data"))
import y2lib as L
import merit
W = L.load(); B = L.build(W)
pred = pd.read_pickle(C / "r4" / "m4-numerics" / "v1_pred.pkl").set_index("window_id").pred
v1sse = pd.Series({a.wid: float(((pred[a.wid] - a.yaw) ** 2).sum()) for a in W})
grip = [a.wid for a in W if a.group == "gripping"]; slide = [a.wid for a in W if a.group == "sliding"]
rows = lambda s: merit.merit(pd.DataFrame(dict(window_id=s.index, sse=s.values))).pct
parts = []
for o in B.flag:
    a = W[o.i]; e = pred[a.wid] - a.yaw; rel = (np.arange(a.n) - o.i1) * L.DT
    later = any(j > o.i1 and n >= 3 for j, n in a.runs)
    ph = np.where(np.arange(a.n) < o.on, "1 before onset", np.where(np.arange(a.n) <= o.i1, "2 onset to end of lock", "3 after the lock"))
    parts.append(pd.DataFrame(dict(wid=a.wid, long=o.long, later=later, ph=ph, rel=rel, e=e, y=a.yaw, se=o.s * e, sy=o.s * a.yaw, sp=o.s * pred[a.wid], st=o.s * a.steer)))
F = pd.concat(parts, ignore_index=True); tot = float((F.e ** 2).sum())
def tab(g):
    return g.apply(lambda d: pd.Series(dict(fixes=100 * len(d) / len(F), sse_share=100 * (d.e ** 2).sum() / tot, pct=100 * np.sqrt((d.e ** 2).sum() / (d.y ** 2).sum()), rmse=np.sqrt((d.e ** 2).mean()),
                                            signed=d.se.mean(), gyro=d.sy.mean(), model=d.sp.mean(), steer=d.st.mean()))).round(2)
print("A1. flagged turns (388), V1's error by phase (signed: model minus gyro in the turn's direction; gyro, model, steer: means in that direction)")
print(tab(F.groupby("ph")).to_string())
print("\nA2. the same, runs of 0.3 s or more / shorter"); print(tab(F.groupby(["long", "ph"])).to_string())
print("\nA3. after the lock, by time since its last fix"); A = F[F.ph == "3 after the lock"].copy()
A["bin"] = pd.cut(A.rel, [0, 0.2, 0.4, 0.8, 1.2, 2, 4, 99]); print(tab(A.groupby("bin", observed=True)).to_string())
print("\nA4. after the lock, with and without another opposing run of 0.12 s or more later in the window"); print(tab(A.groupby("later")).to_string())
print("   turns with a later run:", F[F.later].wid.nunique(), "of", F.wid.nunique())
print("\nA5. before onset, by time to onset"); Bf = F[F.ph == "1 before onset"].copy()
on = {W[o.i].wid: o.on - o.i1 for o in B.flag}; Bf["to_on"] = Bf.rel - Bf.wid.map(on) * L.DT
Bf["bin"] = pd.cut(Bf.to_on, [-99, -2, -1, -0.5, -0.24, 0]); print(tab(Bf.groupby("bin", observed=True)).to_string())

flag = {W[o.i].wid: o for o in B.flag}
def follower(d_s, extra_s):
    s = v1sse.copy(); k = int(round(d_s / L.DT))
    for wid, o in flag.items():
        a = W[o.i]; e = (pred[wid] - a.yaw).copy(); lo = o.on + k; hi = min(a.n, o.i1 + 1 + int(round(extra_s / L.DT)))
        if lo < hi:
            e[lo:hi] = 0.0
        s[wid] = float(e @ e)
    return s
print("\nA6. perfect follower from onset + d to the end of the lock + x; all (sliding), gripping as V1 / 10 / 9 / 8")
for x in (0.0, 0.4, 0.8, 1.2, 99.0):
    line = []
    for d in (0.0, 0.32, 0.64):
        s = follower(d, x); cells = []
        for g in (12.37, 10.0, 9.0, 8.0):
            t = s.copy(); t[grip] *= (g / 12.37) ** 2; m = rows(t); cells.append(f"{m['all']:.1f}")
        line.append(f"d {d:.2f}: sliding {rows(s)['sliding']:.1f}, all " + " / ".join(cells))
    print(f"   x = {x}: " + " | ".join(line))
