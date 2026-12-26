
import pickle, sys, numpy as np
from pathlib import Path
E = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x2/eval")
for a in ["control","A","B","S0","C","D"]:
    for k in (1,2,3):
        r = pickle.load(open(E/f"{a}_r{k}.pkl","rb"))
        t = r["fit"]["table"]; d = t[t.in_draw]
        fits = r["fits"]
        rs = [f["theta"][3] for f in fits]; rg = [f["theta"][2] for f in fits]
        w = [f for f in fits if f["rmse"] <= 1.01*fits[0]["rmse"]]
        print(a, k, "slope raw %.4f smooth %.4f | check raw %.3f" % (r["fit"]["slope"]["raw"], r["fit"]["slope"]["smooth"], r["check"]["slope"]["raw"]),
              "| draw extremes nominal", int(d.extreme.sum()), "fg1.1", int(d["extreme_front_grip_1.1"].sum()),
              "| rear stiff %.4f rear grip %.4f" % (r["theta"][3], r["theta"][2]),
              "| within-1%% starts: rear stiff %.1f-%.1f rear grip %.3f-%.3f ratio %.2f-%.2f" % (min(f["theta"][3] for f in w), max(f["theta"][3] for f in w), min(f["theta"][2] for f in w), max(f["theta"][2] for f in w), min(f["theta"][0] for f in w), max(f["theta"][0] for f in w)),
              "| nfev", min(f["nfev"] for f in fits), max(f["nfev"] for f in fits), "| bias bin2 pooled %.3f" % r["fit"]["bias"].loc["-0.8 to -0.5","pooled"], "braking turns fit", int(t.braking.sum()) if t.braking.dtype==bool else t.braking.iloc[0])
