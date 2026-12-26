
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows()
print(w.head(3).to_string()); print(w.dtypes.to_string()); print(len(w), w.date.nunique())
t = pd.read_pickle(C / "chair_target_dc.pkl")
print(t.columns.tolist()); print(len(t))
s = pd.read_pickle(C / "chair_sideslip.pkl")
print(s.columns.tolist())
ctrl = pd.concat([pd.read_pickle(C / "r2" / "z3" / "eval" / f"control_r{k}_814.pkl")["check"] for k in (1, 2, 3)])
print(ctrl.columns.tolist(), len(ctrl))
ex = merit.extra()
print(ex.columns.tolist()); print(ex.iloc[0].apply(lambda v: getattr(v, "shape", v)).to_string())
print(w.groupby("date").agg(turns=("samples","size"), fixes=("samples","sum"), slide=("group", lambda g: (g=="sliding").sum()), circuit=("circuit","first"), period=("period","first")).to_string())
