"""W2 debugging before the header: the truncation test's mechanics and the scikit-learn environment, on the 200 debug turns
of rotation 1's fit frame only (V1's saved fit of rotation 1, seed 814; Y3's debug simulation and debug rule)."""
import time
import numpy as np
import pandas as pd
import w2lib as W
L = W.L
sim = L.load(W.Y3 / "sim" / "debug.pkl")
fr = W.Frame(sim)
fit, _ = L.h.rotation(L.h.dev(), 1)
ids = set(fr.meta.window_id)
turns = {r.window_id: r.turn for r in fit[fit.window_id.isin(ids)].itertuples()}
xs = L.v1_fit(1, 814)["xs"]
m = fr.meta.iloc[3]
one = W.resim(turns[m.window_id], xs[m.period])
print("re-simulated V1 equals Y3's saved arrays on one turn:", float(np.max(np.abs(one["r"] - sim["r"][m.start:m.stop]))), float(np.max(np.abs(one["gy"] - sim["gy"][m.start:m.stop]))))
t = turns[m.window_id].t
print("fix spacing: min, max", float(np.diff(t).min()), float(np.diff(t).max()))
rules = {"RN": [0.8, 40.0, 0.5, 1.3, 5.0, 5.0], "RP": [12.0, 200.0, 8.0, 1.0, 1.0], "R0": [8.0]}
rng = np.random.default_rng(814)
t0 = time.monotonic()
res = W.truncation(fr, turns, xs, rules, rng.choice(len(fr.meta), 40, replace=False), 3, rng)
print(f"{time.monotonic() - t0:.1f} s", res)
try:
    import sklearn
    rule = L.load(W.Y3 / "rules" / "debug_A0.pkl")
    out, held, *_ = L.score_rule(sim, dict(rule, point=(0.5, 0.3, 1)))
    print("scikit-learn", sklearn.__version__, "| Y3's debug A0 rule applied: held fixes", int(held.sum()))
except Exception as e:
    print("scikit-learn check failed:", repr(e))
