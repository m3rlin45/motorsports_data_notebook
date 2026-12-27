
"""Timing by period and speed (training fold 0, equal-arm fit), and why Sodegaura: published-fit replays on training turns
against the inverse-dynamics rear demand; fold x circuit table of the already-published flags (exploratory, from docs)."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
P = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/"
S = pd.read_pickle(P + "samples_fold0.pkl").sort_values(["turn", "k"]).reset_index(drop=True)

# --- best common time shift of prediction against gyro, by period and speed
lags = np.round(np.arange(-0.12, 0.1201, 0.02), 2)
acc = {}
for turn, g in S.groupby("turn", sort=False):
    t = g.t.values; inner = (t > 0.3) & (g.te.values > 0.3)
    if inner.sum() < 5: continue
    key = (g.period.iloc[0], "slow" if g.u.mean() < 22 else "mid" if g.u.mean() < 30 else "fast")
    for c in ("sim", "form"):
        for lag in lags:
            e = np.interp(t[inner] + lag, t, g[c].values) - g.yaw.values[inner]
            a = acc.setdefault((c, *key, lag), [0.0, 0])
            a[0] += e @ e; a[1] += len(e)
rows = [dict(model=k[0], period=k[1], speed=k[2], lag=k[3], rmse=np.sqrt(v[0] / v[1]), n=v[1]) for k, v in acc.items()]
T = pd.DataFrame(rows)
best = T.loc[T.groupby(["model", "period", "speed"]).rmse.idxmin()].merge(T[T.lag == 0][["model", "period", "speed", "rmse"]], on=["model", "period", "speed"], suffixes=("", "_at0"))
print("shift (s) of the prediction that minimises RMSE (+ = prediction should come later... sign: prediction evaluated at t+lag)")
print(best.round(3).to_string())
allp = T.groupby(["model", "period", "lag"]).apply(lambda x: np.sqrt((x.rmse ** 2 * x.n).sum() / x.n.sum())).unstack().round(3)
print(allp.to_string())

# --- Sodegaura
df = train(0).reset_index(drop=True)
f = pd.read_csv(DOCS + "M4-fits.csv"); f = f[f.car == CAR]
g = S.groupby("turn", sort=False)
S["r"] = np.radians(S.yaw)
S["rdot"] = np.concatenate([np.gradient(x.r.values, x.t.values) for _, x in g])
gx = S.eff / G
lf = G * np.clip(SHARE - H * gx, 0.02, 0.98); lr = G - lf
rx = np.maximum(0, S.eff) - (1 - BIAS) * np.maximum(0, -S.eff)
ay = S.u * S.r * np.cos(S.bank) - G * np.sin(S.bank)
S["mr"] = np.hypot(rx, (1 - SHARE) * ay - A * B / L * S.rdot) / lr
S["mr_p98"] = S.groupby("turn").mr.transform(lambda x: np.percentile(x, 98))
turnmax = S.groupby("turn").agg(mr98=("mr", lambda x: np.percentile(x, 98)), dec_max=("eff", lambda x: -x.min() / G), umax=("u", "max"), dur=("t", "max"))
for fold in (0,):  # fold 0 only: train(0) holds the other folds' held-out dates, so their published fits must not be replayed on it
    rowsf = f[f.fold == fold].set_index("period")
    tire = {p: bicycle.Tire(r.ratio, r.delay, r.rear_grip, r.rear_stiffness, r.front_grip, r.front_stiffness) for p, r in rowsf.iterrows()}
    ext = np.array([sim(w, tire[w.period])[1] for w in df.turn])
    d = df[["circuit", "kind", "period", "braking"]].copy(); d["ext"] = ext
    d = d.join(turnmax)
    mur = rowsf.rear_grip.iloc[0]
    d["over"] = d.mr98 > mur
    print(f"published fold-{fold} fit (rear grip {mur:.3f}, cr {rowsf.rear_stiffness.iloc[0]:.1f}, ratio {rowsf.ratio.iloc[0]:.2f}) replayed on fold-0 TRAINING turns: extremes", int(ext.sum()), "of", len(ext))
    print(d.groupby("circuit").agg(turns=("ext", "size"), extremes=("ext", "sum"), rate=("ext", "mean"), demand_over=("over", "mean"), dur=("dur", "median"), dec_max=("dec_max", "median"), umax=("umax", "median")).round(4).to_string())
    print(d.groupby(["circuit", "period"]).agg(turns=("ext", "size"), extremes=("ext", "sum"), rate=("ext", "mean")).round(4).to_string())
    print(d.groupby("kind").agg(turns=("ext", "size"), extremes=("ext", "sum"), rate=("ext", "mean")).round(4).to_string())
    print(d.groupby("braking").agg(turns=("ext", "size"), extremes=("ext", "sum"), rate=("ext", "mean")).round(4).to_string())
    print("extreme rate when the 98th-percentile required rear mu exceeds the fit's rear grip:", round(d[d.over].ext.mean(), 4), "otherwise:", round(d[~d.over].ext.mean(), 5), "| share of extremes with demand over:", round(d[d.ext].over.mean(), 3))
    d["durbin"] = pd.cut(d.dur, [0, 3, 6, 10, 15, 60])
    print(d.groupby(["circuit", "durbin"]).agg(turns=("ext", "size"), rate=("ext", "mean")).round(4).unstack(0).to_string())
print("turn duration (s) by circuit, training fold 0:"); print(turnmax.join(df.circuit).groupby("circuit").dur.describe().round(2))

# --- published flags by fold and circuit (docs CSV: held-out dates, exploratory only)
t = pd.read_csv(DOCS + "M4-turn-diagnostics.csv")
tab = t.groupby(["fold", "circuit"]).agg(turns=("kind", "size"), flagged=("published_extreme_5ms", "sum")).unstack().fillna(0).astype(int)
print(tab.to_string())
print(f[["fold", "ratio", "rear_grip", "rear_stiffness"]].drop_duplicates().round(3).to_string())
print(t.groupby(["fold", "period"]).agg(turns=("kind", "size"), flagged=("published_extreme_5ms", "sum")).unstack().fillna(0).astype(int).to_string())
