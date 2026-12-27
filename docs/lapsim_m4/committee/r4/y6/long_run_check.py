"""Y6, after the runs: how much of the squared error Y6 adds over the 136 long-run turns sits in single turns (report section 3.2).
Reads eval/ only. Run from the m4-y6 worktree inside r4/y6: uv run --no-sync python long_run_check.py"""
import sys
from pathlib import Path

import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

w = merit.windows().set_index("window_id")
for seed in (814, 815, 816):
    t = pd.concat([pd.read_pickle(HERE / "eval" / f"Y6_r{k}_{seed}.pkl")["trace"] for k in (1, 2, 3)]).join(w[["counter_s", "group"]], on="window_id")
    v = pd.concat([pd.read_pickle(HERE / "eval" / f"V1_r{k}_{seed}.pkl")["trace"] for k in (1, 2, 3)]).set_index("window_id").sse
    long = t[t.counter_s >= 0.3 - 1e-9].set_index("window_id")
    d = (long.sse - v).dropna().sort_values(ascending=False)
    print(seed, "long-run turns with simulated sideslip above 8 deg:", int((long.beta_max > 8).sum()), "| sliding turns above 8 deg:", int(((t.group == "sliding") & (t.beta_max > 8)).sum()),
          "| sum of (Y6 - V1) squared error over the", len(long), "turns:", round(d.sum()), "| largest three:", [round(x) for x in d.head(3)],
          "| shares:", [round(x / d.sum(), 2) for x in d.head(3)], "| their sideslip, deg:", [round(float(long.beta_max[i]), 1) for i in d.head(3).index])
