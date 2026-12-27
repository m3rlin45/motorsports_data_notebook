
"""m4-validation, round 5. As delay_grid.py, table B, with the error-free segment of a flagged turn widened: it starts a seconds
before the onset (or at the first fix of the opposite lock) and ends b seconds after the opposite lock. V1's gripping level
throughout. Arithmetic on r4/y2/v1_pred.pkl; no fit, no simulation."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data")); sys.path.insert(0, str(C / "r4" / "y2"))
import merit, y2lib as L
W = L.load(); PRED = pd.read_pickle(C / "r4" / "y2" / "v1_pred.pkl")
A_ = (("onset - 0.48 s", -12), ("onset - 0.24 s", -6), ("onset", 0), ("onset + 0.32 s", 8), ("lock starts", None))
B_ = (0, 12, 25, 50, 10 ** 6)
rows = []
for a in W:
    e = (np.asarray(PRED[a.wid]) - a.yaw) ** 2
    r = dict(window_id=a.wid, sse=float(e.sum()), flagged=a.best >= L.FLAG_FIX, long=a.best >= L.LONG_FIX)
    if r["flagged"]:
        o = L.onset(a); c = np.concatenate([[0.0], np.cumsum(e)])
        r["after_len"] = (a.n - 1 - o.i1) * L.DT; r["before_len"] = o.on * L.DT
        for na, da in A_:
            k0 = min(a.n, max(0, o.i0 if da is None else o.on + da))
            for db in B_:
                k1 = min(a.n, o.i1 + 1 + db)
                r[f"{na}|{db}"] = c[k0] + (c[a.n] - c[max(k0, k1)])
    rows.append(r)
t = pd.DataFrame(rows); w = merit.windows().merge(t, on="window_id")
def M(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()
f = w[w.flagged]
print("fixes of a flagged window before the onset / after the opposite lock, median s: %.2f / %.2f" % (f.before_len.median(), f.after_len.median()))
print("all turns (sliding; runs of 0.3 s or more). Rows: where the error-free segment starts. Columns: where it ends after the opposite lock.")
print(" " * 18 + "".join(f"{n:>24}" for n in ("lock ends", "+0.48 s", "+1.0 s", "+2.0 s", "end of window")))
for na, _ in A_:
    out = []
    for db in B_:
        x = w.assign(v=np.where(w.flagged, w[f"{na}|{db}"].fillna(0), w.sse))
        out.append(f"{M(x, 'v'):5.1f} ({M(x[x.flagged], 'v'):4.1f}; {M(x[x.long == True], 'v'):4.1f})")
    print(f"{na:>18}" + "".join(f"{o:>24}" for o in out))
