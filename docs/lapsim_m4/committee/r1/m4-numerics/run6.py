"""Fold 0, sample-arm saved fit, all training turns: sign-aligned steady yaw error by turn type and inferred longitudinal effort."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
df = train(0).reset_index(drop=True)
_, x0, _, _ = saved("sample", 0)
form = {}
for p in PERIODS:
    ex = [w for w in df.turn if w.period == p]
    f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in ex]
    tt, sp, yw, st = map(np.concatenate, zip(*f)); form[p] = (1.283, *formula.fit(tt, sp, yw, st, 1.283))
rows = []
for r in df.itertuples():
    w = r.turn; c = Case(w)
    grade = np.zeros_like(w.t) if w.grade is None else w.grade
    eff = (np.gradient(w.speed, w.t) + G * grade) / G; s = np.sign(w.yaw)
    steady = (w.t >= w.t[0] + 0.5) & (w.t <= w.t[-1] - 0.5) & (np.abs(np.gradient(w.steer, w.t)) < 20)
    guess = np.degrees(formula.predict(w.t, w.speed, w.steer, np.radians(w.yaw[0]), *form[w.period]))
    e = c.err(x0)[0]
    rows.append(pd.DataFrame(dict(kind=r.kind, steady=steady, eff=eff, model=e * s, simple=(guess - w.yaw) * s, e2=e**2, s2=(guess - w.yaw) ** 2)))
a = pd.concat(rows, ignore_index=True)
a["ebin"] = pd.cut(a.eff, [-2, -0.4, -0.1, 0.1, 2], labels=["brake>0.4", "brake 0.1-0.4", "coast", "drive>0.1"])
st = a[a.steady]
t = st.groupby(["kind", "ebin"], observed=True).agg(model=("model", "mean"), simple=("simple", "mean"), n=("model", "size")).round(3)
t["share"] = (t.n / t.groupby(level=0).n.transform("sum")).round(3)
print("steady samples: sign-aligned mean yaw error (deg/s)"); print(t.to_string())
u = a.groupby(["kind", "ebin"], observed=True).agg(model_rmse=("e2", lambda v: np.sqrt(v.mean())), simple_rmse=("s2", lambda v: np.sqrt(v.mean())), sse=("e2", "sum"), sse_s=("s2", "sum"), n=("e2", "size"))
u["excess_share"] = ((u.sse - u.sse_s) / (u.sse - u.sse_s).groupby(level=0).transform("sum")).round(3)
print("all samples: RMSE by type and effort, and each effort bin's share of the type's excess squared error over the formula"); print(u[["model_rmse", "simple_rmse", "n", "excess_share"]].round(3).to_string())
