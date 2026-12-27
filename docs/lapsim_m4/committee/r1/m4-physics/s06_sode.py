
"""Why Sodegaura at fixed parameters: exposure to combined braking and cornering, and input-noise levels, by circuit
(training fold 0; published fold-0 fit replayed on training turns)."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
P = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/"
S = pd.read_pickle(P + "samples_fold0.pkl").sort_values(["turn", "k"]).reset_index(drop=True)
df = train(0).reset_index(drop=True)
S["eff_s"] = S.groupby("turn", sort=False).eff.transform(lambda x: x.rolling(13, center=True, min_periods=1).mean())
S["lat"] = (S.u * np.radians(S.yaw) / G).abs()
S["dec"] = -S.eff_s / G
S["noise"] = (S.eff - S.eff_s) / G
print("by circuit: rms of raw-minus-smoothed effort (g), share |noise|>0.3 g, share raw decel>1.2 g")
print(S.groupby("circuit").apply(lambda x: pd.Series(dict(rms=np.sqrt(np.mean(x.noise ** 2)), big=(x.noise.abs() > 0.3).mean(), over=((-x.eff / G) > 1.2).mean()))).round(4))
S["combo"] = (S.dec > 0.3) & (S.lat > 0.9)
S["combo2"] = (S.dec > 0.2) & (S.lat > 1.0)
print("share of samples with smoothed decel>0.3 g and |lat|>0.9 g / decel>0.2 and |lat|>1.0, by circuit")
print(S.groupby("circuit")[["combo", "combo2"]].mean().round(4))
print(S.groupby(["circuit", "period"])[["combo", "combo2"]].mean().round(4))
f = pd.read_csv(DOCS + "M4-fits.csv"); f = f[(f.car == CAR) & (f.fold == 0)].set_index("period")
tire = {p: bicycle.Tire(r.ratio, r.delay, r.rear_grip, r.rear_stiffness, r.front_grip, r.front_stiffness) for p, r in f.iterrows()}
ext = np.array([sim(w, tire[w.period])[1] for w in df.turn])
d = df[["circuit", "kind", "period"]].copy(); d["ext"] = ext
d["combo_s"] = S.groupby("turn").combo.sum().values * 0.04
d["cbin"] = pd.cut(d.combo_s, [-1, 0, 0.2, 0.5, 1.0, 60])
print("published fold-0 fit on training turns: extreme rate by seconds of combined braking and cornering, per circuit")
print(d.groupby(["cbin", "circuit"]).agg(turns=("ext", "size"), rate=("ext", "mean")).round(4).unstack().to_string())
# expected extremes per circuit if every circuit had the pooled rate within each exposure bin
pooled = d.groupby("cbin").ext.mean()
d["expect"] = d.cbin.map(pooled).astype(float)
print(d.groupby("circuit").agg(turns=("ext", "size"), observed=("ext", "sum"), expected_from_exposure=("expect", "sum")).round(1))
# front grip over rear grip of the fit by period, against the load-transfer ratio
print({p: round(r.rear_grip / r.front_grip, 3) for p, r in f.iterrows()})
# measured speed at the samples with combined demand, by circuit; and median steering angle
c = S[S.combo]
print(c.groupby("circuit").agg(u=("u", "median"), steer=("steer", lambda x: np.median(np.abs(x))), n=("u", "size")).round(2))
