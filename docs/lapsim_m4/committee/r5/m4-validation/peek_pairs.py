
import pandas as pd, numpy as np, sys
p = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r4/y1/pairs.pkl")
print(type(p))
if isinstance(p, dict):
    for k, v in p.items():
        print(k, type(v), getattr(v, "shape", None))
        if hasattr(v, "columns"): print(list(v.columns)); print(v.head(3).to_string())
else:
    print(p.shape); print(list(p.columns)); print(p.head(5).to_string()); print(p.describe().T.to_string())
