"""W2 debugging before the header: traces of flagged and unflagged debug turns (200 turns of rotation 1's fit frame only)."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y3lib as L
Y3 = L.COMMITTEE / "r4" / "y3"
sim = L.load(Y3 / "sim" / "debug.pkl")
meta = sim["meta"]
w = L.merit.windows().set_index("window_id").loc[meta.window_id]
X, cand, hv, o = L.features(sim)
rng = np.random.default_rng(1)
flag = np.flatnonzero((w.group == "sliding").to_numpy())
which = sys.argv[1] if len(sys.argv) > 1 else "sliding"
n = int(sys.argv[2]) if len(sys.argv) > 2 else 6
if which == "sliding":
    pick = rng.choice(flag, n, replace=False)
else:
    pick = rng.choice(np.flatnonzero(((w.group == "gripping") & (w.kind == "direction change")).to_numpy()), n, replace=False)
for q in pick:
    m = meta.iloc[q]
    sl = slice(m.start, m.stop)
    st, y, r, sp, t, gy, h = sim["steer"][sl], sim["yaw"][sl], sim["r"][sl], sim["speed"][sl], sim["t"][sl], sim["gy"][sl], hv[sl]
    i0, i1, dur = L.flag_run(st, y)
    print(f"\n== {m.window_id[-30:]} {m.kind} counter_s {w.counter_s.iloc[q]:.2f} samples {m.samples} run fixes {i0}-{i1} mu_f {m.mu_f:.2f}")
    if i0 < 0:
        # show around the fix of the largest steering reversal instead
        d = np.abs(st[12:] - st[:-12]); i0 = i1 = int(np.argmax(d)) + 12 if len(d) else 0
    s = np.sign(y[i0]) if y[i0] != 0 else 1.0
    a, b = max(0, i0 - 40), min(m.samples, i1 + 30)
    print("  t     s*steer  s*yaw   s*V1    s*held  speed  gy    cand")
    for i in range(a, b, 2):
        mark = "*" if i0 <= i <= i1 else " "
        print(f"{mark} {t[i]:5.2f} {s*st[i]:7.1f} {s*y[i]:7.1f} {s*r[i]:7.1f} {s*h[i]:7.1f} {sp[i]:6.1f} {s*gy[i]:5.2f} {int(cand[m.start+i])}")
