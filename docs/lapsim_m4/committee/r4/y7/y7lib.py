"""Y7 shared pieces: paths, lags, the frozen flag's run, frames. Imports the committee's harness; edits nothing in data/."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
SEED = 814
LAGS = (0.0, 0.04, 0.08, 0.12, 0.16, 0.20, 0.28, 0.36, 0.48, 0.60, 0.80, 1.00, 1.24, 1.48, 1.76, 2.00)
ROLL = ((0.48, 12), (1.0, 25), (2.0, 50))  # trailing spans: seconds, samples before the current fix
ALT_STIFFNESS = 25.0
ALT_GRIP = 1.35


def work(debug):
    d = HERE / ("work_debug" if debug else "work")
    d.mkdir(exist_ok=True)
    return d


def debug_ids():
    import harness as h

    fit_df, _ = h.rotation(h.dev(), 1)
    sub = fit_df.iloc[:: max(1, len(fit_df) // 200)].iloc[:200]
    return list(sub.window_id)


def frame(debug):
    """Development windows in h.dev() order with the role of each date. Debug: 200 turns of rotation 1's fit frame only."""
    import harness as h

    dev = h.dev()
    dev["grp"] = dev.fold.map({fo: k for k, fs in h.GROUPS.items() for fo in fs}).astype(int)
    if debug:
        dev = dev[dev.window_id.isin(set(debug_ids()))].reset_index(drop=True)
        order = {d: i % 3 + 1 for i, d in enumerate(sorted(dev.date.unique()))}
        dev["grp"] = dev.date.map(order).astype(int)  # pseudo groups inside the debug turns, for plumbing only
    return dev


def run_of(steer, yaw):
    """The frozen flag's longest run (merit.counter_run) and the index where it starts."""
    counter = (np.abs(steer) > 20) & (np.abs(yaw) > 8) & (np.sign(steer) != np.sign(yaw))
    best = run = 0
    end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return best * 0.04, end - best + 1
