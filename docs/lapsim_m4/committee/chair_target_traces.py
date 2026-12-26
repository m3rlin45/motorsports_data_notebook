"""Chair. Look at direction-change traces on development check dates (V1 fits, simulation only)."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h
import candidate as c

t = pd.read_pickle(HERE / "chair_target_dc.pkl")
dev = h.dev().set_index("window_id")
dc = t[t.kind == "direction change"].copy()
dc["rmse"] = np.sqrt(dc.sse / dc.samples)
rows = []
for r in dc.itertuples():
    turn = dev.loc[r.window_id].turn
    big = (np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8)
    counter = big & (np.sign(turn.steer) != np.sign(turn.yaw))
    # longest run of counter-steer in seconds
    run = best = 0
    for flag in counter:
        run = run + 1 if flag else 0
        best = max(best, run)
    rows.append(dict(window_id=r.window_id, counter_s=best * 0.04, counter_share=float(counter.mean()),
                     reversals=int((np.sign(turn.steer[1:]) * np.sign(turn.steer[:-1]) < 0).sum()), seconds=float(turn.t[-1] - turn.t[0]),
                     brake=float(np.min(np.gradient(turn.speed, turn.t))), lat=float(np.percentile(np.abs(turn.speed * np.radians(turn.yaw)), 95) / 9.81)))
dc = dc.merge(pd.DataFrame(rows), on="window_id")
worst = dc.nlargest(len(dc) // 10, "sse")
rest = dc.drop(worst.index)
cols = ["counter_s", "counter_share", "reversals", "seconds", "brake", "lat"]
print(pd.DataFrame({"worst median": worst[cols].median(), "rest median": rest[cols].median(), "worst mean": worst[cols].mean(), "rest mean": rest[cols].mean()}).round(2).to_string())
for lo, hi in ((0, 0.12), (0.12, 0.3), (0.3, 0.6), (0.6, 99)):
    d = dc[(dc.counter_s >= lo) & (dc.counter_s < hi)]
    print(f"opposite-lock run {lo}-{hi} s: turns {len(d)} ({100 * len(d) / len(dc):.0f}%), error {100 * np.sqrt(d.sse.sum() / d.yaw2.sum()):.1f}% of turn rate, formula {100 * np.sqrt(d.sse_formula.sum() / d.yaw2.sum()):.1f}%, share of DC squared error {100 * d.sse.sum() / dc.sse.sum():.0f}%")
pos = dc.window_id.str.extract(r"_(sodegaura|fuji_gp|tsukuba_2000)")[0]
# where on the lap: cluster by start position rounded to 100 m if the id carries a position
dc["where"] = dc.circuit + ":" + (dc.window_id.str.split(":").str[-1].astype(int) // 1).astype(str)
print("ids look like:", dc.window_id.iloc[:3].tolist())

sel = list(worst.sort_values("sse", ascending=False).window_id.iloc[[0, 10, 30, 60]]) + list(dc.sort_values("rmse").window_id.iloc[[len(dc) // 2, len(dc) // 2 + 1]])
fig, axes = plt.subplots(3, 2, figsize=(14, 11))
for ax, wid in zip(axes.T.flat, sel):
    row = dev.loc[wid]; turn = row.turn
    k = next(k for k in (1, 2, 3) if row.fold in h.GROUPS[k])
    e = pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    frame = pd.DataFrame([dict(row, window_id=wid)])
    case = h.prepare(frame, c.A)[0]
    out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
    p = np.interp(turn.t, case.grid, np.rad2deg(out[:, 2]))
    x = turn.t - turn.t[0]
    ax.plot(x, turn.yaw, "k", lw=2, label="gyro")
    ax.plot(x, p, "C0", label="simulator (V1)")
    ax.plot(x, turn.steer / 4, "C1", lw=1, alpha=0.8, label="steering / 4 (deg)")
    ax.plot(x, (turn.speed - turn.speed.mean()), "C2", lw=1, alpha=0.6, label="speed - mean (m/s)")
    ax.axhline(0, color="gray", lw=0.5)
    info = dc.set_index("window_id").loc[wid]
    ax.set_title(f"{row.circuit} {row.date} rmse {info.rmse:.1f} deg/s, mean speed {turn.speed.mean() * 3.6:.0f} km/h", fontsize=9)
    ax.legend(fontsize=7)
fig.tight_layout(); fig.savefig(HERE / "chair_target_traces.png", dpi=80)
