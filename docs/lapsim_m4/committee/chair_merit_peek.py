
import sys, pickle
from pathlib import Path
import pandas as pd
HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h
held = pd.read_pickle(HERE / "chair_only" / "held_fold0.pkl")
print("held cols", list(held.columns), len(held))
print(held.drop(columns=[c for c in ("sig","turn") if c in held]).head(2).to_string())
t = held.turn.iloc[0]
print(type(t), [a for a in dir(t) if not a.startswith("_")])
e = pd.read_pickle(HERE / "r2" / "z3" / "eval" / "V1_r1_814.pkl")
print(type(e))
if isinstance(e, dict):
    for k, v in e.items():
        print(k, type(v), getattr(v, "shape", None))
        if isinstance(v, pd.DataFrame): print(list(v.columns)); print(v.head(2).to_string())
elif isinstance(e, pd.DataFrame):
    print(list(e.columns), e.shape); print(e.head(2).to_string())
else:
    print(e if not hasattr(e, "__len__") else (len(e), [type(x) for x in list(e)[:3]]))
d = h.dev()
print("dev", type(d), getattr(d, "shape", None), list(d.columns) if hasattr(d, "columns") else d)
import inspect
print(inspect.getsource(h.dev)); print(inspect.getsource(h.rotation))
