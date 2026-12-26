
"""m4-numerics, round 5. Read-only arithmetic on saved outputs, nothing fitted. What the release of a hold is worth with measured
timing: after the last fix of the opposite lock the output may not turn against the turn's direction (V1's yaw clipped at zero in
that direction) until V1's own yaw is back on the turn's side, at most x seconds. Added to Y3's oracle C per turn (C outputs V1
after the lock)."""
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
rows = lambda s: merit.merit(pd.DataFrame(dict(window_id=s.index, sse=s.values))).pct
orc = pd.read_pickle(C / "r4" / "y3" / "out" / "oracle_814.pkl")
print("oracle_814.pkl:", type(orc), getattr(orc, "shape", None)); print(list(orc.columns) if hasattr(orc, "columns") else (list(orc.keys()) if isinstance(orc, dict) else ""))
sc = pd.read_pickle(C / "r4" / "y3" / "out" / "score_814.pkl")
print("score_814.pkl:", type(sc), getattr(sc, "shape", None)); print(list(sc.columns) if hasattr(sc, "columns") else (list(sc.keys()) if isinstance(sc, dict) else ""))
def gain(o, x_s, mode):
    a = W[o.i]; p = pred[a.wid]; e = p - a.yaw; lo = o.i1 + 1; hi = min(a.n, lo + int(round(x_s / L.DT)))
    if lo >= hi:
        return 0.0
    sp = o.s * p[lo:hi]
    if mode == "clip":                         # until V1 is back on the turn's side for good within the span: clip at zero
        out = np.where(sp < 0, 0.0, sp)
    elif mode == "zero":
        out = np.zeros(hi - lo)
    e2 = o.s * out - a.yaw[lo:hi]
    return float(e[lo:hi] @ e[lo:hi] - e2 @ e2)
print("\nR1. V1 with the release rule only (measured end of the lock); sliding / runs 0.3 s or more are not shown separately; all (sliding)")
for mode in ("clip", "zero"):
    for x in (0.2, 0.4, 0.8, 1.2):
        s = v1sse.copy()
        for o in B.flag:
            s[W[o.i].wid] -= gain(o, x, mode)
        m = rows(s); print(f"   {mode}, up to {x} s after the lock: all {m['all']:.2f}, direction change {m['direction change']:.2f}, sliding {m['sliding']:.2f}")
G = pd.Series({W[o.i].wid: gain(o, 0.4, "clip") for o in B.flag})
print("   turns where the clip (0.4 s) lowers / raises the squared error:", int((G > 0).sum()), "/", int((G < 0).sum()), "| share of the gain in runs of 0.3 s or more:", round(float(G[[W[o.i].wid for o in B.flag if o.long]].sum() / G.sum()), 2))
