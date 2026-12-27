
"""m4-validation. Arithmetic on the saved V1 table for the wording check: the all-turns figure when the flagged turns carry no
error at all, by level of the gripping row. No fit, no simulation."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit
w = merit.windows()
t = w.merge(pd.read_pickle(C / "chair_target_dc.pkl")[["window_id", "sse"]], on="window_id")
def M(d, col="v"):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()
cur = M(t[t.group == "gripping"], "sse")
slide = t.group == "sliding"; long_ = t.counter_s >= 0.3 - 1e-9
for label, zero in (("all flagged turns at zero error", slide), ("runs of 0.3 s or more at zero error, shorter runs as V1", long_)):
    print(label)
    for g in (9, 9.5, 10, 10.5, 10.6, 10.7, 10.8, 10.9, 11, 11.5, 12, 12.4, 12.5, 12.8, 13, 13.5):
        f = np.where(zero, 0.0, np.where(slide, 1.0, (g / cur) ** 2))
        print(f"  gripping {g:5.1f}: all {M(t.assign(v=t.sse * f)):.2f}")
