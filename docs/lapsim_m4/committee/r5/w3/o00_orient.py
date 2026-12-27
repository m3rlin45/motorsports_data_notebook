"""W3 orientation: metadata only (circuits by rotation, the Turn type, saved Y3 files). No simulation, no score."""
import sys
sys.dont_write_bytecode = True
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data")); sys.path.insert(0, str(C / "r4" / "y3"))
import harness as h, merit
w = merit.windows()
print(w.groupby(["circuit", "group"]).size().unstack().to_string())
for k in (1, 2, 3):
    chk = w.fold.isin(h.GROUPS[k])
    print("rotation", k, "check turns by circuit", w[chk].circuit.value_counts().to_dict(), "| check dates by circuit", w[chk].groupby("circuit").date.nunique().to_dict(),
          "| fit dates by circuit", w[~chk].groupby("circuit").date.nunique().to_dict(), "| fit flagged by circuit", w[~chk & (w.group == "sliding")].circuit.value_counts().to_dict())
df = h.dev()
t = df.turn.iloc[0]
print(type(t), type(t).__mro__, getattr(t, "_fields", None), getattr(t, "__dataclass_fields__", {}).keys())
import y3lib as L
r = L.load(L.HERE / "rules" / "814_r1_A0.pkl")
print({k: (type(v).__name__) for k, v in r.items()}, r["point"], r["columns"][-3:])
s = L.load(L.HERE / "sim" / "814_r1_check.pkl")
print(list(s.keys()), list(s["meta"].columns), len(s["meta"]))
