"""Chair. What an all-turns figure of 10% needs from sliding and gripping turns (V1, development check dates, saved tables)."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).parent
t = pd.read_pickle(HERE / "chair_target_dc.pkl").merge(pd.read_pickle(HERE / "chair_sideslip.pkl")[["window_id", "counter_s", "swing"]], on="window_id")

def pct(table, column="sse"):
    sums = table.groupby("date")[["samples", "yaw2", column]].sum()
    return float(100 * np.sqrt(sums[column] / sums.samples).mean() / np.sqrt(sums.yaw2 / sums.samples).mean())

for name, slide in (("yaw opposing steering 0.12 s or more", t.counter_s >= 0.12), ("0.3 s or more", t.counter_s >= 0.3), ("sideslip swing above 5 deg", t.swing > 5), ("swing above 8 deg", t.swing > 8)):
    cur_s, cur_g = pct(t[slide]), pct(t[~slide])
    print(f"\n{name}: {int(slide.sum())} turns, {100 * t.samples[slide].sum() / t.samples.sum():.1f}% of fixes, {100 * t.sse[slide].sum() / t.sse.sum():.0f}% of squared error; now sliding {cur_s:.1f}%, gripping {cur_g:.1f}%, all {pct(t):.1f}%")
    grid = {}
    for g in (cur_g, 11, 10, 9, 8, 7):
        row = {}
        for s in (cur_s, 30, 20, 15, 12, 10):
            u = t.assign(v=t.sse * np.where(slide, (s / cur_s) ** 2, (g / cur_g) ** 2))
            row[f"sliding {s:.0f}%"] = round(pct(u, "v"), 1)
        grid[f"gripping {g:.1f}%"] = row
    print(pd.DataFrame(grid).T.to_string())
print("\nper-turn retime and rescale oracle, gripping turns only (no run of 0.12 s):", round(pct(t[t.counter_s < 0.12], "sse_shift_gain"), 1), "; per-turn gain only", round(pct(t[t.counter_s < 0.12], "sse_gain"), 1), "; mean error removed", round(pct(t[t.counter_s < 0.12], "sse_nobias"), 1))
