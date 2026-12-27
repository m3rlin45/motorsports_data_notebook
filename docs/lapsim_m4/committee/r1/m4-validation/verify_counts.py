
import pandas as pd
f = pd.read_pickle("workspace/lapsim/m4/committee/r1/m4-validation/sode_fold0.pkl")
so = f[f.circuit == "sodegaura"]
print("sodegaura drop<=10:", int(so[so["drop"] <= 10].ext.sum()), "of", int((so["drop"] <= 10).sum()))
print("sodegaura first-extreme median s:", round(so.t_ext.median(), 2), " all:", round(f.t_ext.median(), 2))
for c, g in f.groupby("circuit"):
    print(c, "drop>15:", int((g["drop"] > 15).sum()), "of", len(g), " ext among them:", int(g[g["drop"] > 15].ext.sum()), " ext total:", int(g.ext.sum()))
