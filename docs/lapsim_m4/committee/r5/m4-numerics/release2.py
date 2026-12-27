
"""m4-numerics, round 5. Read-only arithmetic on saved per-turn tables (r4/y3/out/score_814.pkl), nothing fitted.
Y3's oracle C and arms with the release clip of release.py added per turn. Exact for C (it outputs V1 after the lock);
approximate for A0, A1, B (their holds can end before or after the lock; the clip is applied only to fixes after the lock
where the arm's hold has ended is not known here, so their rows are an upper estimate of the gain)."""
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
sc = pd.read_pickle(C / "r4" / "y3" / "out" / "score_814.pkl").set_index("window_id")
rows = lambda s: merit.merit(pd.DataFrame(dict(window_id=s.index, sse=s.values))).pct
def gain(o, x_s):
    a = W[o.i]; p = pred[a.wid]; e = p - a.yaw; lo = o.i1 + 1; hi = min(a.n, lo + int(round(x_s / L.DT)))
    if lo >= hi:
        return 0.0
    sp = o.s * p[lo:hi]; e2 = o.s * np.where(sp < 0, 0.0, sp) - a.yaw[lo:hi]
    return float(e[lo:hi] @ e[lo:hi] - e2 @ e2)
mine = pd.Series({a.wid: float(((pred[a.wid] - a.yaw) ** 2).sum()) for a in W})
print("largest relative difference between my V1 squared errors and Y3's:", float((mine - sc.sse_V1[mine.index]).abs().max() / mine.max()))
print("i1 agrees with Y3's on", sum(int(sc.i1[W[o.i].wid]) == o.i1 for o in B.flag), "of", len(B.flag))
for x in (0.2, 0.4):
    G = pd.Series({W[o.i].wid: gain(o, x) for o in B.flag})
    print(f"\nclip up to {x} s after the lock")
    for arm in ("V1", "A0", "A1", "B", "C"):
        s = sc["sse_" + arm].copy(); m0 = rows(s); s[G.index] = np.maximum(s[G.index] - G, 0.0); m = rows(s)
        print(f"   {arm}: all {m0['all']:.2f} -> {m['all']:.2f}; direction change {m0['direction change']:.2f} -> {m['direction change']:.2f}; sliding {m0['sliding']:.2f} -> {m['sliding']:.2f}")
