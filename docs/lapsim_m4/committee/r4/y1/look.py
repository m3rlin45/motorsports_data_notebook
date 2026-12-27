
"""Y1 pre-header look at data structure only (no yaw comparisons, no scored number)."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
dev = h.dev()
print(dev.columns.tolist(), len(dev))
print(dev.iloc[0].drop("turn"))
t = dev.turn[0]
print(type(t), [a for a in dir(t) if not a.startswith("_")])
print("t", t.t[:5], t.t[-3:], len(t.t))
w = merit.windows()
print(w.head().to_string()); print(w.columns.tolist())
ex = merit.extra()
print(ex.columns.tolist())
e = ex.iloc[0]
for c in ex.columns:
    v = e[c]
    print(c, type(v).__name__, getattr(v, "shape", None), v[:4] if isinstance(v, np.ndarray) else v)
print(dev.groupby("circuit").size(), dev.groupby(["circuit","period"]).date.nunique())
print(dev.window_id.head(10).tolist())
# time structure: windows in a session: gaps/overlaps
dev["t0"] = [x.t[0] for x in dev.turn]; dev["t1"] = [x.t[-1] for x in dev.turn]; dev["dur"] = dev.t1 - dev.t0
print(dev.dur.describe())
d = dev.sort_values(["sid", "t0"])
gap = d.t0.values[1:] - d.t1.values[:-1]; same = d.sid.values[1:] == d.sid.values[:-1]
print("gap between consecutive windows of a session: quantiles", np.quantile(gap[same], [0, .05, .1, .25, .5, .75, .9]).round(2), "share overlapping", (gap[same] < 0).mean(), "share gap<1s", (gap[same] < 1).mean())
print("dt", np.unique(np.round(np.diff(t.t), 4))[:5])
for k in (1, 2, 3):
    f, c = h.rotation(h.dev(), k)
    print(k, len(f), f.date.nunique(), len(c), c.date.nunique(), sorted(c.date.unique())[:3])
tc = pd.read_pickle(C / "chair_target_dc.pkl"); print(tc.columns.tolist(), len(tc))
e1 = pd.read_pickle(C / "r2/z3/eval/V1_r1_814.pkl"); print(type(e1), list(e1.keys()) if isinstance(e1, dict) else None); print(e1["xs"]); print(e1["check"].columns.tolist())
print(dev.sid.nunique(), dev.groupby("date").sid.nunique().describe())
print(ex.session_start.head()); print(ex[["throttle_channel","brake_channel","has_rpm","has_gear"]].astype(str).value_counts())
nan = {c: int(sum(np.isnan(np.asarray(v, dtype=float)).any() for v in ex[c])) for c in ("x","y","throttle","brake","rpm","gear","lap")}
print("windows with NaN", nan)
