"""W2 debugging before the header: where a V1 re-simulated on cut inputs differs from the full one (debug turns only)."""
import numpy as np
import pandas as pd
import w2lib as W
L = W.L
sim = L.load(W.Y3 / "sim" / "debug.pkl")
fr = W.Frame(sim)
fit, _ = L.h.rotation(L.h.dev(), 1)
turns = {r.window_id: r.turn for r in fit[fit.window_id.isin(set(fr.meta.window_id))].itertuples()}
xs = L.v1_fit(1, 814)["xs"]
rng = np.random.default_rng(814)
rows = []
for q in rng.choice(len(fr.meta), 30, replace=False):
    m = fr.meta.iloc[q]; turn = turns[m.window_id]
    dts = np.diff(turn.t)
    for c in rng.integers(5, m.samples, 3):
        b = W.resim(W.cut_turn(turn, c), xs[turn.period])
        d = np.abs(b["r"][: c + 1] - fr.r[m.start:m.start + c + 1])
        first = int(np.argmax(d > 1e-9)) if (d > 1e-9).any() else -1
        rows.append(dict(n=m.samples, c=int(c), max_to_c=d.max(), max_to_c1=d[:c].max(), max_to_c2=d[:c - 1].max(), max_to_c3=d[:c - 2].max(), first_diff=first, dt_min=dts.min(), dt_max=dts.max(),
                         dur_mod=round(((turn.t[c] - turn.t[0]) / 0.005) % 1, 6)))
t = pd.DataFrame(rows)
pd.set_option("display.width", 250)
print(t.round(6).to_string())
