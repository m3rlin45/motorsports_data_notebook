"""m4-physics, round 5. Read-only sizing, nothing fitted: the exit blend when the hold starts at the first opposite-lock
fix (flag from the gyro; value = V1's yaw 1 s earlier scaled by speed), and when it starts at the measured onset.
Blend lengths out of group: the best of the grid on the other two check groups."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

t = pd.read_pickle(C / "r4" / "m4-physics" / "samples.pkl").set_index("window_id")
on = pd.read_pickle(C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index)
GRID = (0.0, 0.12, 0.2, 0.32, 0.48)


def rows(v):
    return merit.merit(pd.DataFrame({"window_id": v.index, "v": v.to_numpy()}), "v").pct


def turn_sse(r, f, start, T):
    u = np.maximum(r.speed.astype(float), 8); y, p = r.yaw.astype(float), r.pred.astype(float); n = len(y)
    if start == "onset":
        a = int(f.on); hold = p[a] * u[a] / u; b = int(max(f.pk, f.i1)) + 1
    else:
        a = int(f.i0); src = max(0, a - 25); hold = p[src] * u[src] / u; b = int(f.i1) + 1
    q = p.copy(); q[a:b] = hold[a:b]
    k = int(round(T / 0.04))
    if k and b < n:
        j = np.arange(b, min(n, b + k)); wgt = 1 - (j - b + 1) / (k + 1); q[j] = wgt * hold[j] + (1 - wgt) * p[j]
    e = q - y
    return float(e @ e)


for start in ("onset", "first opposite-lock fix"):
    tab = {T: pd.Series({wid: turn_sse(t.loc[wid], f, start, T) for wid, f in on.iterrows()}) for T in GRID}
    rot = t.loc[on.index, "rot"]
    v = sse0.copy(); chosen = {}
    for k in (1, 2, 3):
        best = min(GRID, key=lambda T: tab[T][rot != k].sum()); chosen[k] = best
        v.loc[rot.index[rot == k]] = tab[best][rot == k]
    out = {}
    for T in GRID:
        x = sse0.copy(); x.loc[on.index] = tab[T]; r = rows(x); out[T] = (round(r["sliding"], 1), round(r["direction change"], 1), round(r["all"], 2))
    r = rows(v)
    print(start, "| blend length: (sliding, direction change, all):", out)
    print("   blend chosen on the other two groups", chosen, "->", {k: round(r[k], 2) for k in ("all", "direction change", "sliding")})
