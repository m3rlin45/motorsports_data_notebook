"""Y4 peek: data layout only (no simulation, no score)."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import harness as h, merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
dev = h.dev()
print(dev.columns.tolist(), len(dev))
print(dev.iloc[0].drop("turn"))
t = dev.turn.iloc[0]
print(type(t), [a for a in dir(t) if not a.startswith("_")])
print("dt", np.diff(t.t)[:5], len(t.t))
ex = merit.extra()
print(ex.columns.tolist(), len(ex))
e = ex.iloc[0]
for c in ex.columns:
    v = e[c]
    print(c, type(v).__name__, getattr(v, "shape", None), (v[:5] if hasattr(v, "__len__") and not isinstance(v, str) else v))
print("missing rpm:", sum(x is None for x in ex.rpm), "missing gear:", sum(x is None for x in ex.gear))
print("nan rpm windows", sum((x is not None) and (not np.isfinite(x).all()) for x in ex.rpm), "nan gear windows", sum((x is not None) and (not np.isfinite(x).all()) for x in ex.gear))
print("all dev in extra:", dev.window_id.isin(ex.index).all())
w = merit.windows()
print(w.head()); print(w.group.value_counts())
print("sessions", dev.sid.nunique(), "dates", dev.date.nunique(), dev.groupby("fold").date.nunique().to_dict())
print(dev.groupby(["period"]).agg(dates=("date", "nunique"), sids=("sid", "nunique"), turns=("window_id", "size")))
dc = pd.read_pickle(C / "chair_target_dc.pkl")
print(type(dc), getattr(dc, "columns", None), len(dc)); print(dc.iloc[0] if hasattr(dc, "iloc") else dc.keys())
v = pd.read_pickle(C / "r2/z3/eval/V1_r1_814.pkl")
print(v.keys(), v["xs"], v["check"].columns.tolist(), len(v["check"]))
gears = np.concatenate([np.round(x) for x in ex.gear if x is not None])
print("gear values", np.unique(gears[np.isfinite(gears)], return_counts=True))
fr = [np.mean(np.abs(x - np.round(x)) > 0.01) for x in ex.gear if x is not None]
print("fraction non-integer gear samples", np.mean(fr))
print("session_start example", ex.session_start.iloc[:3].tolist(), "mu", ex.mu.iloc[:3].tolist())
print("len match", all(len(dev.turn.iloc[i].t) == len(ex.rpm[dev.window_id.iloc[i]]) for i in range(0, len(dev), 97)))
