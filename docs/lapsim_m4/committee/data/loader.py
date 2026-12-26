"""Training turns for the M4 committee's experiments. Training data only: the held-out turns are not here on purpose.

    import sys; sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
    from loader import train
    df = train(0)          # outer fold 0's training turns (all dates except fold 0's), gyro calibrated on those dates only
    turns = list(df.turn)  # bicycle.Turn objects: t, speed, steer (deg, zeroed), yaw (deg/s, calibrated), period, bank, grade

Columns: window_id, car, date, sid, circuit, kind (gentle / medium / near limit / direction change), period (Inferno 86 A/B/C),
samples, fold (the date's own outer fold, 0-9, 7 is empty), installation, turn, braking.
Unpickling needs the repo's package importable (run with `uv run` inside a worktree of the M4 stack).
The 96 turns that `bicycle.fit` samples come from `np.random.default_rng(814)` inside `fit`; pass `list(df.turn)` in the
frame's own order to reproduce the published selection.
For an inner validation that never touches the outer held-out dates, split the training frame by date yourself
(for example by the `fold` column: fit on some of the remaining folds, check on the others).
"""
from pathlib import Path

import pandas as pd

HERE = Path(__file__).parent


def train(fold: int) -> pd.DataFrame:
    return pd.read_pickle(HERE / f"train_fold{fold}.pkl")
