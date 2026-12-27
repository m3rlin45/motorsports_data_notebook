"""m4-physics, round 5. Read-only: the furthest the gyro-timed oracle goes with a better held value and an exit blend.
Held value: mu x g / speed (mu from the other two check groups). Blend 0.2 s (fixed). Start: onset, and first opposite-lock fix."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

G = 9.80665
t = pd.read_pickle(C / "r4" / "m4-physics" / "samples.pkl").set_index("window_id")
on = pd.read_pickle(C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index)
rot = t.loc[on.index, "rot"]


def rows(v):
    return merit.merit(pd.DataFrame({"window_id": v.index, "v": v.to_numpy()}), "v").pct


def pieces(r, f, start):
    u = np.maximum(r.speed.astype(float), 8); y, p = r.yaw.astype(float), r.pred.astype(float)
    if start == "onset":
        a, b = int(f.on), int(max(f.pk, f.i1)) + 1
    else:
        a, b = int(f.i0), int(f.i1) + 1
    return u, y, p, a, b


for start in ("onset", "first opposite-lock fix"):
    v = sse0.copy(); mus = {}
    for k in (1, 2, 3):
        num = den = 0.0
        for wid, f in on[rot != k].iterrows():
            u, y, p, a, b = pieces(t.loc[wid], f, start); lim = f.s * np.degrees(G / u[a:b]); num += float(lim @ y[a:b]); den += float(lim @ lim)
        mu = num / den; mus[k] = round(mu, 3)
        for wid, f in on[rot == k].iterrows():
            u, y, p, a, b = pieces(t.loc[wid], f, start); n = len(y)
            hold = mu * f.s * np.degrees(G / u)
            q = p.copy(); q[a:b] = hold[a:b]
            j = np.arange(b, min(n, b + 5)); wgt = 1 - (j - b + 1) / 6; q[j] = wgt * hold[j] + (1 - wgt) * p[j]
            e = q - y; v[wid] = float(e @ e)
    r = rows(v)
    print(start, "| mu", mus, "|", {k: round(float(x), 2) for k, x in r.items()})
