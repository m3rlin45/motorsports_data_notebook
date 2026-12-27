
import pandas as pd, numpy as np
E = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x2/eval/"
a = pd.read_csv(E + "table_A_r3_fit.csv"); b = pd.read_csv(E + "ridge_A_r3.csv")
assert (a.window_id == b.window_id).all()
d = (b.sse - a.sse)[a.in_draw].sort_values(ascending=False)
tot = d.sum()
print("draw sse fitted", a.sse[a.in_draw].sum(), "ridge", b.sse[b.in_draw].sum(), "increase", tot)
print("top 1,3,5,10 turns share of the increase", [round(d.iloc[:n].sum() / tot, 3) for n in (1, 3, 5, 10)])
print(a.loc[d.index[:5], ["kind", "period", "speed_drop"]].assign(inc=d.iloc[:5].values).to_string())
