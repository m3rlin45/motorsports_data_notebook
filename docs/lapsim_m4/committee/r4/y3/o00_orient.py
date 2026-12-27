"""Y3 orientation: structure of saved files only (no simulation, no score)."""
import sys, pickle
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
COMMITTEE = HERE.parent.parent
sys.path.insert(0, str(COMMITTEE / "data"))
import harness as h, merit
e = pd.read_pickle(COMMITTEE / "r2" / "z3" / "eval" / "V1_r1_814.pkl")
print(type(e), list(e.keys()) if isinstance(e, dict) else None)
for k, v in e.items():
    if k == "check":
        print("check columns", list(v.columns), len(v))
    elif k == "xs":
        print("xs", {p: np.round(x, 4).tolist() for p, x in v.items()})
    else:
        s = repr(v)
        print(k, type(v), s[:600])
w = merit.windows()
print(w.dtypes.to_string()); print(len(w), w.group.value_counts().to_dict(), w.fold.value_counts().sort_index().to_dict())
x = pd.read_pickle(COMMITTEE / "data" / "dev_extra.pkl")
print("extra columns", list(x.columns), len(x))
df = h.dev()
print("dev columns", list(df.columns), len(df))
t = df.turn.iloc[0]
print("turn fields", [a for a in dir(t) if not a.startswith("_")])
print("dt", np.round(np.diff(t.t)[:5], 4), "len", len(t.t), "bank", None if t.bank is None else t.bank[:3], "grade", None if t.grade is None else t.grade[:3])
print("samples quantiles", df.samples.quantile([0, .1, .5, .9, 1]).tolist())
for k in (1, 2, 3):
    f, c = h.rotation(df, k)
    print(k, len(f), len(c))
