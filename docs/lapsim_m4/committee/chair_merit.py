"""Chair. A reading aid, not a gate: yaw-rate error as a share of the measured yaw rate in the same turns.

Reads saved tables only (no fit, no simulation): workspace/lapsim/m4/held.csv (the handoff's replay, 38 dates) and
r2/z3/eval/*_814.pkl (development check dates, 27). Measured yaw comes from the Turn arrays of the same windows.
"""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h

KINDS = ["gentle", "medium", "near limit", "direction change", "all"]


def energy(frame):
    return pd.DataFrame(dict(window_id=frame.window_id.values, n=[len(t.t) for t in frame.turn],
                             yaw2=[float(t.yaw @ t.yaw) for t in frame.turn],
                             absyaw=[float(np.abs(t.yaw).sum()) for t in frame.turn]))


def score(table, columns):
    both = pd.concat([table, table.assign(kind="all")])
    sums = both.groupby(["kind", "date"])[["samples", "yaw2", "absyaw", *columns]].sum()
    per = pd.DataFrame({c: np.sqrt(sums[c] / sums.samples) for c in ["yaw2", *columns]})
    per["meanabs"] = sums.absyaw / sums.samples
    out = per.groupby("kind").mean().rename(columns={"yaw2": "measured_rms"})
    for c in columns:
        out[c + "_pct"] = 100 * out[c] / out.measured_rms
        out[c + "_pct_bydate"] = 100 * (per[c] / per.yaw2).groupby("kind").mean()
    out["dates"] = both.groupby("kind").date.nunique()
    out["turns"] = both.groupby("kind").size()
    return out.reindex(KINDS)


pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
result = {}

held = pd.concat([pd.read_pickle(p).drop(columns="sig") for p in sorted((HERE / "chair_only").glob("held_fold*.pkl"))])
e = energy(held)
csv = pd.read_csv(HERE.parent / "held.csv")
for arm in ("equal", "sample"):
    t = csv[csv.arm == arm].merge(e, on="window_id", validate="one_to_one")
    assert len(t) == 11226 and (t.samples == t.n).all(), (len(t), int((t.samples != t.n).sum()))
    s = score(t.rename(columns={"yaw": "model", "simple": "formula"}), ["model", "formula"])
    print("HELD", arm, "fixes", int(t.samples.sum())); print(s.round(3).to_string())
    result["held_" + arm] = s.round(4).reset_index().to_dict("records")

dev = h.dev()
ed = energy(dev)
for variant in ("control", "V1"):
    parts = [pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")["check"] for k in (1, 2, 3)]
    t = pd.concat(parts)
    assert t.window_id.is_unique
    t = t.merge(ed, on="window_id", validate="one_to_one")
    assert (t.samples == t.n).all()
    s = score(t.rename(columns={"sse": "model", "sse_formula": "formula"}), ["model", "formula"])
    print("DEV", variant, "turns", len(t), "dates", t.date.nunique(), "extremes", int(t.extreme.sum())); print(s.round(3).to_string())
    result["dev_" + variant] = s.round(4).reset_index().to_dict("records")

(HERE / "chair_merit.json").write_text(json.dumps(result, indent=1))
