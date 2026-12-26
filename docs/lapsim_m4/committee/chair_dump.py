"""Chair's data preparation: training-only turn files per outer fold, and the held-out files the chair keeps.

Run from the m4-base worktree root. Experimenters read data/train_fold{k}.pkl through loader.py.
"""
import pickle
import sys
from pathlib import Path

import pandas as pd

sys.path.insert(0, "scripts")
import resume_m4  # noqa: E402
from motorsports_data_notebook.tire_etl.paths import default_dataset_root  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import turn_score  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim.cli import default_workspace  # noqa: E402

out = Path(sys.argv[1])
(out / "data").mkdir(parents=True, exist_ok=True)
(out / "chair_only").mkdir(parents=True, exist_ok=True)
data = resume_m4.windows(default_dataset_root(), default_workspace() / "cache")
keep = ["window_id", "car", "date", "sid", "circuit", "kind", "period", "samples", "fold", "installation", "turn", "braking"]
data["braking"] = data.sig.map(lambda s: bool(s.brake_on.any()))
index = []
for fold in sorted(data.fold.unique()):
    train, held = turn_score._split(data, fold)
    assert not set(train.date) & set(held.date)
    train[keep].to_pickle(out / "data" / f"train_fold{fold}.pkl")
    held[keep + ["sig"]].to_pickle(out / "chair_only" / f"held_fold{fold}.pkl")
    index.append(dict(fold=fold, train_turns=len(train), train_dates=train.date.nunique(), held_turns=len(held), held_dates=held.date.nunique()))
pd.DataFrame(index).to_csv(out / "data" / "folds.csv", index=False)
print(pd.DataFrame(index).to_string(index=False))
