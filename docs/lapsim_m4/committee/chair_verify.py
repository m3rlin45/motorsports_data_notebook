
import numpy as np, pandas as pd
from pathlib import Path
b = Path("workspace/lapsim/m4")
held = pd.read_csv(b/"held.csv"); daily = pd.read_csv(b/"daily.csv")
num = held.select_dtypes("number")
print("rows", len(held), "nonfinite", int((~np.isfinite(num)).sum().sum()))
for arm, g in held.groupby("arm"):
    print(arm, "windows", g.window_id.nunique(), "dates", g.date.nunique(), "fixes", int(g.samples.sum()),
          "extreme", {c: int(g[c].sum()) for c in g.columns if c.endswith("_extreme")})
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 30)
print(daily.round(3).to_string(index=False))
rev = pd.read_csv("docs/lapsim_m4/review.csv")
print(rev[rev.method=="Stable starts"][["kind","turns","days","simple","control"]].round(4).to_string(index=False))
m = daily[daily.arm=="sample"].merge(rev[rev.method=="Stable starts"], on="kind")
print("max |formula diff| vs review.csv:", float((m.simple_x-m.simple_y).abs().max()))
# gate table per arm
for arm, g in daily.groupby("arm"):
    g = g[g.kind!="all"]
    print(arm, {k: (round(y-s,3), "pass" if y<=s+0.25 else "MISS") for k,y,s in zip(g.kind,g.yaw,g.simple)})
# paired days sample vs equal
from motorsports_data_notebook.tire_model.lapsim import turn_score
piv = {}
for arm, g in held.groupby("arm"):
    sums = g.groupby("date")[["samples","yaw","simple"]].sum()
    piv[arm] = np.sqrt(sums.yaw/sums.samples)
d = pd.DataFrame(piv); d["simple"] = np.sqrt(sums.simple/sums.samples)
print("dates equal<sample:", int((d.equal<d["sample"]).sum()), "of", len(d), " worst dates (sample):")
print(d.assign(gap=d["sample"]-d.simple).sort_values("gap").tail(5).round(3).to_string())
fits = pd.read_csv("docs/lapsim_m4/M4-balanced.csv"); fits = fits[fits.arm!="shared"]
best = fits.loc[fits.groupby(["arm","fold"]).training_loss.idxmin()]
print(best[["arm","fold","start","training_loss","fcalls","status","x0","x1","x2","x3","x4","x5","x6","x7","x8","x9"]].round(3).to_string(index=False))
def agree(g):
    l = np.sort(g.training_loss.values); return pd.Series(dict(best=l[0], third=l[2], agree=l[2] <= 1.01*l[0]))
print(fits.groupby(["arm","fold"]).apply(agree).round(4).to_string())
