"""Cycle 2 scoring aid, the same for everyone: yaw-rate error as a percentage of the measured turn rate.

    import sys; sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
    import merit
    merit.merit(table)            # table: one row per development window with window_id and a squared-error sum column "sse"
    merit.windows()               # window_id, date, kind, period, circuit, samples, yaw2, counter_s, swing, group
    merit.extra()                 # extra measured channels per development window (see cycle2.md), indexed by window_id

M = 100 * (mean over dates of RMSE on that date) / (mean over dates of the RMS of the measured yaw rate on that date), same fixes.
Rows: all turns, the four turn types, and "gripping" / "sliding", split by a flag made of measured signals only:
sliding = the longest run with |steering| > 20 deg, |yaw| > 8 deg/s and opposite signs lasts 0.12 s or more (SLIDE_S).
swing = largest change of sideslip angle within any 2 s (deg), from yaw minus lat_g * g / speed; a diagnostic, not the split.
Development dates only (27). Nothing here reads a held-out file.
"""
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
KINDS = ["gentle", "medium", "near limit", "direction change"]
SLIDE_S = 0.12


def counter_run(turn):
    counter = (np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8) & (np.sign(turn.steer) != np.sign(turn.yaw))
    best = run = 0
    for flag in counter:
        run = run + 1 if flag else 0
        best = max(best, run)
    return best * 0.04


def extra():
    return pd.read_pickle(HERE / "dev_extra.pkl").set_index("window_id")


def windows():
    path = HERE / "dev_windows.pkl"
    if path.exists():
        return pd.read_pickle(path)
    import harness as h

    dev, more = h.dev(), extra()
    rows = []
    for r in dev.itertuples():
        turn, e = r.turn, more.loc[r.window_id]
        rate = turn.yaw - np.degrees(e.lat_g * 9.80665 / np.maximum(turn.speed, 8))
        cum = np.concatenate([[0.0], np.cumsum(0.5 * (rate[1:] + rate[:-1]) * np.diff(turn.t))])
        hi = np.searchsorted(turn.t, turn.t + 2.0, "right") - 1
        rows.append(dict(window_id=r.window_id, date=r.date, kind=r.kind, period=r.period, circuit=r.circuit, fold=r.fold, samples=len(turn.t),
                         yaw2=float(turn.yaw @ turn.yaw), counter_s=counter_run(turn), swing=float(np.nanmax(np.abs(cum[hi] - cum)))))
    out = pd.DataFrame(rows)
    out["group"] = np.where(out.counter_s >= SLIDE_S, "sliding", "gripping")
    out.to_pickle(path)
    return out


def _one(t, column):
    sums = t.groupby("date")[["samples", "yaw2", column]].sum()
    rmse = float(np.sqrt(sums[column] / sums.samples).mean())
    return dict(pct=100 * rmse / float(np.sqrt(sums.yaw2 / sums.samples).mean()), rmse=rmse, turns=len(t), dates=t.date.nunique(),
                share_sse=float(t[column].sum()))


def merit(table, column="sse"):
    """Percent of turn rate by row. table needs window_id and the squared-error column; other columns are ignored."""
    w = windows()
    t = w.merge(table[["window_id", column]], on="window_id", validate="one_to_one")
    rows = {"all": _one(t, column)}
    for kind in KINDS:
        rows[kind] = _one(t[t.kind == kind], column)
    for group in ("gripping", "sliding"):
        rows[group] = _one(t[t.group == group], column)
    out = pd.DataFrame(rows).T
    out["share_sse"] = 100 * out.share_sse / out.share_sse["all"]
    out.attrs["turns_scored"] = len(t)
    return out


if __name__ == "__main__":
    import sys

    sys.path.insert(0, str(HERE))
    pd.set_option("display.width", 200)
    for variant in ("V1", "control"):
        check = pd.concat([pd.read_pickle(HERE.parent / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")["check"] for k in (1, 2, 3)])
        print(variant); print(merit(check).round(2).to_string())
        print("formula"); print(merit(check, "sse_formula").round(2).to_string())
