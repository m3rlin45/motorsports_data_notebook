
"""Ratio sensitivity of the gentle fit turns with and without the one turn nothing fits (fold 0, 96 shared turns)."""
import numpy as np, pandas as pd
from common import *
df = train(0).reset_index(drop=True)
fit = df.set_index("window_id").loc[shared_ids(0)].reset_index()
xe = selected("equal", 0)
gen = fit[fit.kind == "gentle"]
def rm(x, frame):
    e = []
    for r in frame.itertuples():
        yaw, _, _ = sim(r.turn, tires(x)[r.turn.period]); e.append(yaw - r.turn.yaw)
    return float(np.sqrt(np.mean(np.concatenate(e) ** 2)))
base = [(r.window_id, rm(xe, gen[gen.window_id == r.window_id])) for r in gen.itertuples()]
worst = max(base, key=lambda p: p[1])[0]
print("worst gentle fit turn:", worst, [b for b in base if b[0] == worst])
w = gen[gen.window_id == worst].turn.iloc[0]
print("its steering range", w.steer.min().round(1), w.steer.max().round(1), "yaw range", w.yaw.min().round(1), w.yaw.max().round(1), "speed", w.speed.min().round(1), w.speed.max().round(1))
rest = gen[gen.window_id != worst]
for ratio in (14.0, 14.7045, 15.5, 16.5, 17.5):
    y = xe.copy(); y[0] = ratio
    print(ratio, "gentle all 24:", round(rm(y, gen), 3), "| without that turn:", round(rm(y, rest), 3), "| by period without it:", {p[-1]: round(rm(y, rest[rest.period == p]), 3) for p in PERIODS})
