"""Chair only: build the chronological blocks of docs/lapsim_m4/README.md (no scores are computed here).

Run from the m4-base worktree root:  uv run --no-sync python <this file> <committee dir>
Writes chair_only/chrono_{A,B,C}_train.pkl and chrono_{A,B,C}_held.pkl and checks the turn table's hash.
"""
import hashlib
import sys
from pathlib import Path

import pandas as pd

sys.path.insert(0, "scripts")
import resume_m4  # noqa: E402
from motorsports_data_notebook.tire_etl.paths import default_dataset_root  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import turn_score  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim.cli import default_workspace  # noqa: E402

BLOCKS = {
    "A": ["2025-05-05", "2025-05-17", "2025-05-19", "2025-05-24"],
    "B": ["2025-11-01", "2025-12-14", "2026-01-05", "2026-01-11", "2026-01-12", "2026-02-07"],
    "C": ["2026-10-23", "2026-11-14"],
}
EXPECT = {"A": (9, 1325), "B": (25, 1381), "C": (36, 277)}
SHA = "c1f4f7204dc8ffa134d7370ece8bac5ddbe4f219abc49092152483b563608b8a"

out = Path(sys.argv[1]) / "chair_only"
data = resume_m4.windows(default_dataset_root(), default_workspace() / "cache")
data["braking"] = data.sig.map(lambda s: bool(s.brake_on.any()))
data["order"] = range(len(data))
day = data.date.astype(str).str[:10]
keep = ["window_id", "car", "date", "sid", "circuit", "kind", "period", "samples", "fold", "installation", "turn", "braking", "order"]
held_all = []
for letter, dates in BLOCKS.items():
    block = data[day <= dates[-1]].copy()
    block["fold"] = (day[block.index] >= dates[0]).astype(int)
    train, held = turn_score._split(block, 1)
    held_days = sorted(set(held.date.astype(str).str[:10]))
    print(letter, "train dates", train.date.nunique(), "turns", len(train), "held dates", held_days, "turns", len(held),
          "held periods", sorted(set(held.period)), "train periods", train.period.value_counts().to_dict())
    assert held_days == dates, held_days
    assert not set(train.sid) & set(held.sid) and not set(train.date) & set(held.date)
    assert (train.date.nunique(), len(held)) == EXPECT[letter], (train.date.nunique(), len(held))
    train[keep].to_pickle(out / f"chrono_{letter}_train.pkl")
    held[keep + ["sig"]].to_pickle(out / f"chrono_{letter}_held.pkl")
    held_all.append(held)
held = pd.concat(held_all)
table = pd.DataFrame(dict(window_id=held.window_id, day=held.date.astype(str).str[:10], kind=held.kind, period=held.period, samples=held.samples))
for label, t in (("blocks in order A, B, C", table), ("original window order", table.loc[held.sort_values("order").index] if held.index.is_unique else table)):
    digest = hashlib.sha256(t.to_csv(index=False, lineterminator="\n").encode()).hexdigest()
    print(label, "turns", len(t), "fixes", int(t.samples.sum()), "sha256", digest, "MATCH" if digest == SHA else "differs")
