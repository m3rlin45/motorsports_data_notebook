
"""m4-validation, round 5. Arithmetic on V1's saved per-fix output (r4/y2/v1_pred.pkl) and the onsets of r4/y2/y2lib.py:
the figure when a flagged turn keeps V1's error up to a recognition fix and has no error after it. No fit, no simulation.
Measured yaw and lateral g are used as labels and as the oracle only."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data")); sys.path.insert(0, str(C / "r4" / "y2"))
import merit, y2lib as L
W = L.load(); PRED = pd.read_pickle(C / "r4" / "y2" / "v1_pred.pkl")
wm = merit.windows().set_index("window_id")
rows = []
for a in W:
    e = (np.asarray(PRED[a.wid]) - a.yaw) ** 2
    r = dict(window_id=a.wid, sse=float(e.sum()), flagged=a.best >= L.FLAG_FIX, long=a.best >= L.LONG_FIX)
    if r["flagged"]:
        o = L.onset(a)
        c = np.concatenate([[0.0], np.cumsum(e)])           # c[k] = error of fixes before k
        r.update(on=o.on, i0=o.i0, i1=o.i1, n=a.n, lead=(o.i0 - o.on) * L.DT)
        for d in (0, 3, 5, 8, 12, 20):                      # fixes after onset: 0, 0.12, 0.20, 0.32, 0.48, 0.80 s
            k = min(a.n, o.on + d)
            r[f"pre{d}"] = c[k]                              # V1 up to recognition, nothing after
            r[f"lock{d}"] = c[k] + (c[a.n] - c[min(a.n, o.i1 + 1)])   # nothing from recognition to the end of the opposite lock, V1 after
        k = min(a.n, o.i0); r["preL"] = c[k]; r["lockL"] = c[k] + (c[a.n] - c[min(a.n, o.i1 + 1)])
    rows.append(r)
t = pd.DataFrame(rows)
m = merit.merit(t)
print("V1 from the saved per-fix output:", " / ".join(f"{m.pct[k]:.2f}" for k in m.index))
w = merit.windows().merge(t, on="window_id")
def M(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()
f = w[w.flagged]
print(f"flagged {len(f)}, long {int(f.long.sum())}; onset to the opposite lock, quartiles: all {np.percentile(f.lead, [25, 50, 75]).round(2)}, long {np.percentile(f[f.long].lead, [25, 50, 75]).round(2)}")
tot = f.sse.sum()
print("share of V1's squared error in flagged turns, %%: before onset %.1f, onset to the lock %.1f, in the lock %.1f, after it %.1f" % (
    100 * f.pre0.sum() / tot, 100 * (f.preL - f.pre0).clip(lower=0).sum() / tot, 100 * (f.sse - f.lockL).sum() / tot, 100 * (f.lockL - f.preL).sum() / tot))
fl = f[f.long]; tl = fl.sse.sum()
print("the same, runs of 0.3 s or more: %.1f, %.1f, %.1f, %.1f" % (100 * fl.pre0.sum() / tl, 100 * (fl.preL - fl.pre0).clip(lower=0).sum() / tl, 100 * (fl.sse - fl.lockL).sum() / tl, 100 * (fl.lockL - fl.preL).sum() / tl))
G0 = M(w[~w.flagged], "sse")
names = [("pre0", "onset"), ("pre3", "+0.12 s"), ("pre5", "+0.20 s"), ("pre8", "+0.32 s"), ("pre12", "+0.48 s"), ("pre20", "+0.80 s"), ("preL", "opposite lock starts")]
for kind, title in (("pre", "A. No error from recognition to the end of the window; before it V1's error scaled like the gripping row"),
                    ("lock", "B. No error from recognition to the end of the opposite lock; V1's error elsewhere in the turn, scaled like the gripping row")):
    print(); print(title); print("   all turns (sliding row); recognition at:  " + "  ".join(f"{n:>13}" for _, n in names) + "   V1 on slides   slides at zero")
    for g in (12.37, 11.3, 11.0, 10.0, 9.0, 8.7, 8.2, 7.6, 6.0, 0.0):
        s = (g / G0) ** 2
        out = []
        for col, _ in names:
            col = col.replace("pre", kind)
            v = np.where(w.flagged, w[col].fillna(0) * s, w.sse * s)
            x = w.assign(v=v)
            out.append(f"{M(x, 'v'):5.1f} ({M(x[x.flagged], 'v'):4.1f})")
        v1 = w.assign(v=np.where(w.flagged, w.sse, w.sse * s)); z = w.assign(v=np.where(w.flagged, 0.0, w.sse * s))
        print(f"   gripping {g:5.2f}: " + "  ".join(f"{o:>13}" for o in out) + f"   {M(v1, 'v'):5.1f}   {M(z, 'v'):5.1f}")
print(); print("C. As A with V1's own gripping level, long runs only delayed (shorter runs at zero from onset):")
for col, n in names:
    v = np.where(w.flagged, np.where(w.long, w[col].fillna(0), w.pre0.fillna(0)), w.sse)
    x = w.assign(v=v); print(f"   {n:>22}: all {M(x, 'v'):.1f}, sliding {M(x[x.flagged], 'v'):.1f}, runs of 0.3 s or more {M(x[x.long == True], 'v'):.1f}")
