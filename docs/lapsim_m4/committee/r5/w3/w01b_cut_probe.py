"""W3 debugging before the header: why V1 re-simulated on a cut turn differs before the cut (debug turns only)."""
import numpy as np
import pandas as pd

import w3lib as W
from w3lib import L

sim = L.load(W.Y3 / "sim" / "debug.pkl")
meta = sim["meta"]
fit, _ = L.h.rotation(L.h.dev(), 1)
turns = fit.set_index("window_id").loc[meta.window_id]
xs = L.v1_fit(1, 814)["xs"]
extra = L.merit.extra()
rng = np.random.default_rng(2)
rows = []
for m in meta.sample(40, random_state=3).itertuples():
    turn = turns.loc[m.window_id, "turn"]
    t = turn.t
    d = np.diff(t)
    full = {k: sim[k][m.start:m.stop] for k in L.ARRAYS}
    for c in rng.integers(5, m.samples - 1, 3):
        c = int(c)
        cut, _ = W.simulate_turn(turn, xs[m.period], extra.at[m.window_id, "throttle"], last=c + 1)
        steps_full = max(1, round((t[-1] - t[0]) / 0.005)); steps_cut = max(1, round((t[c + 1] - t[0]) / 0.005))
        diffs = {k: float(np.abs(cut[k][:c + 1] - full[k][:c + 1]).max()) for k in ("r", "v", "fyf", "fxr", "fyr")}
        first = int(np.argmax(np.abs(cut["r"][:c + 1] - full["r"][:c + 1]) > 1e-9)) if diffs["r"] > 1e-9 else -1
        rows.append(dict(n=m.samples, c=c, dt_min=d.min(), dt_max=d.max(), step_full=(t[-1] - t[0]) / steps_full, step_cut=(t[c + 1] - t[0]) / steps_cut,
                         first_fix_moved=first, **diffs))
x = pd.DataFrame(rows)
pd.set_option("display.width", 250)
print(x.round(9).to_string())
print("fix spacing over the debug turns: min", x.dt_min.min(), "max", x.dt_max.max())
print("share of cuts with any difference above 1e-9 in r:", float((x.r > 1e-9).mean()), "| where the grid step is equal to 1e-15:", float((np.abs(x.step_full - x.step_cut) < 1e-15).mean()))
print(x[np.abs(x.step_full - x.step_cut) < 1e-15][["r", "v", "fyf", "fxr", "fyr"]].max().to_string())
