"""W1 shared pieces (round 5). Reads Y7's saved tables under r4/y7/work (never writes there); writes only under r5/w1."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
Y7 = C / "r4" / "y7"
sys.path.insert(0, str(C / "data"))
sys.path.insert(0, str(Y7))
SEED = 814
B = 2000
PLACE_INPUTS = ("T0.bank_", "T0.grade_", "T0.tau", "T0.period")  # dropped in the arm without place inputs
CELLS = 12       # places per circuit (k-means cells of fix positions)
BUFFER_M = 30.0  # fit fixes this close to a held-out place are dropped too
UNWIND_DEG = 10.0


def src(debug):
    return Y7 / ("work_debug" if debug else "work")


def work(debug):
    d = HERE / ("work_debug" if debug else "work")
    d.mkdir(exist_ok=True)
    return d


def load(k, debug):
    S = src(debug)
    names = json.loads((S / "names.json").read_text())
    X = np.load(S / f"X_r{k}.npy", mmap_mode="r")
    rows = np.load(S / f"rows_r{k}.npy")  # win, fix, tau, yaw, v1, s, v1 at stiffness 25, v1 at grip 1.35
    wins = pd.read_pickle(S / f"wins_r{k}.pkl")
    return names, X, rows, wins


def columns(names, arm):
    t0 = [i for i, n in enumerate(names) if n.startswith("T0.")]
    if arm in ("P0", "PU"):
        return np.array([i for i in t0 if not names[i].startswith(PLACE_INPUTS)])
    return np.array(t0)


def figure(n, y2, e2):
    """merit's formula on per-date sums."""
    return 100 * np.sqrt(e2 / n).mean(0) / np.sqrt(y2 / n).mean(0)


def boot(t, cols, seed=SEED):
    g = t.groupby("date")[["samples", "yaw2", *cols]].sum()
    n, y2, e2 = g.samples.to_numpy()[:, None], g.yaw2.to_numpy()[:, None], g[cols].to_numpy()
    rng = np.random.default_rng(seed)
    draws = rng.integers(0, len(g), size=(B, len(g)))
    return figure(n, y2, e2), np.array([figure(n[d], y2[d], e2[d]) for d in draws])


def ci(x, fmt="{:.1f}"):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return "[" + fmt.format(lo) + ", " + fmt.format(hi) + "]"


Y7_ARMS = {"T0": "T0", "placebo7": "placebo", "loco7": "loco"}  # Y7's saved corrections (read only)
W1_ARMS = ["U0", "K0", "P0", "PU", "PL", "R0"]


def assemble(debug):
    """Check fixes of every rotation with the measured yaw rate, V1 and each arm's correction (NaN where an arm has none).
    Returns (fix frame, window frame); fix.row is the row in Y7's tables."""
    ks = (1,) if debug else (1, 2, 3)
    fixes, windows, logs = [], [], {}
    for k in ks:
        rows = np.load(src(debug) / f"rows_r{k}.npy")
        w = pd.read_pickle(src(debug) / f"wins_r{k}.pkl")
        win = rows[:, 0].astype(int)
        keep = np.flatnonzero(w.grp.to_numpy()[win] == k)
        f = pd.DataFrame(dict(row=keep, win=win[keep], fix=rows[keep, 1].astype(int), yaw=rows[keep, 3], v1=rows[keep, 4]))
        for name, old in Y7_ARMS.items():
            p = src(debug) / f"pred_{old}_r{k}.npy"
            f[name] = np.load(p)[keep].astype(float) if p.exists() else np.nan
        for arm in W1_ARMS:
            full = np.full(len(rows), np.nan)
            for p in sorted(work(debug).glob(f"pred_{arm}_r{k}_*.npz")):
                z = np.load(p)
                full[z["rows"]] = z["corr"]
                logs[arm, k, p.stem.split("_", 3)[3]] = json.loads((p.parent / p.name.replace("pred_", "log_").replace(".npz", ".json")).read_text())
            f[arm] = full[keep]
        f["rotation"] = k
        fixes.append(f)
        windows.append(w[w.grp == k].assign(rotation=k, win=lambda d: d.index))
    return pd.concat(fixes, ignore_index=True), pd.concat(windows, ignore_index=True), logs
