
"""Follow-ups: ridge above the bound under the weaker load law (no refit), and the 24 gentle fit turns one by one."""
import numpy as np, pandas as pd
from common import *
import s08_loadlaw as m
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
xe, fit, df = m.xe, m.fit, m.df
rows = []
for p, q in ((1.0, 1.0), (0.5, 0.5), (0.7, 0.9)):
    for mur in (1.5, 2.0):
        for cr in (25.0, 35.0, 45.0, 60.0, 90.0, 200.0):
            y = m.ridge(xe, cr); y[2] = mur
            r = m.loss(y, p, q)
            rows.append(dict(p=p, q=q, rear_grip=mur, cr=cr, pooled=r["pooled"], group=r["group"], extremes=r["extremes"]))
R = pd.DataFrame(rows)
print(R.pivot_table(index=["p", "q", "rear_grip"], columns="cr", values="pooled").round(3).to_string())
print(R.pivot_table(index=["p", "q", "rear_grip"], columns="cr", values="group").round(3).to_string())
print(R.pivot_table(index=["p", "q", "rear_grip"], columns="cr", values="extremes").to_string())
form = formula_params(df)
T = tires(xe)
out = []
for r in fit[fit.kind == "gentle"].itertuples():
    w = r.turn
    yaw, ext, beta = sim(w, T[w.period])
    fy = formula_yaw(w, form[w.period])
    out.append(dict(period=w.period[-1], circuit=r.circuit, n=len(w.t), dur=w.t[-1] - w.t[0], u=w.speed.mean(), yaw_abs=np.abs(w.yaw).mean(), steer_max=np.abs(w.steer).max(),
                    sim=np.sqrt(np.mean((yaw - w.yaw) ** 2)), form=np.sqrt(np.mean((fy - w.yaw) ** 2)), bias_sim=np.mean((yaw - w.yaw) * np.sign(w.yaw)), dec_max=-effort_of(w).min() / G))
O = pd.DataFrame(out).sort_values("sim", ascending=False)
print(O.round(2).to_string())
print("gentle fit turns: pooled sim", round(float(np.sqrt((O.sim ** 2 * O.n).sum() / O.n.sum())), 3), "without the worst 3:",
      round(float(np.sqrt((O.sim.iloc[3:] ** 2 * O.n.iloc[3:]).sum() / O.n.iloc[3:].sum())), 3), "share of squared error in worst 3:", round(float((O.sim.iloc[:3] ** 2 * O.n.iloc[:3]).sum() / (O.sim ** 2 * O.n).sum()), 3))
