
"""Check 1: steady-state law of the two-wheel model, verified against bicycle.simulate, then compared with the
formula and the measured yaw on steady training samples (outer fold 0 training turns only)."""
import numpy as np, pandas as pd, time
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)

# --- 1a synthetic constant-speed constant-steer turns: simulate vs closed form
x = selected("equal", 0)
T = tires(x)
print("equal arm fold 0 x:", np.round(x, 4))
rows = []
for u in (15.0, 25.0, 35.0):
    for steer in (10.0, 25.0, 45.0, 70.0):
        t = np.arange(0, 12.0001, 0.04)
        w = bicycle.Turn(t, np.full_like(t, u), np.full_like(t, steer), np.zeros_like(t), PERIODS[0])
        yaw, ext, beta = sim(w, T[PERIODS[0]])
        law = steady_law_yaw(w, T[PERIODS[0]])
        rows.append(dict(u=u, steer=steer, sim_end=yaw[-1], law=law[-1], lat_g=u * np.radians(yaw[-1]) / G, beta=beta))
print(pd.DataFrame(rows).round(4).to_string())

# --- 1b training turns
df = train(0)
print(len(df), "training turns", df.date.nunique(), "dates")
form = formula_params(df)
print("formula per period (mu, scale, extra, tau):", {k: np.round(v, 4) for k, v in form.items()})
print("formula-implied ratio scale/(57.2958 L):", {k: round(v[1] / (57.2958 * L), 3) for k, v in form.items()})
tic = time.time()
recs = []
for i, r in enumerate(df.itertuples()):
    w = r.turn
    tire = T[w.period]
    yaw, ext, beta = sim(w, tire)
    law = steady_law_yaw(w, tire)
    fy = formula_yaw(w, form[w.period])
    eff = effort_of(w)
    n = len(w.t)
    recs.append(pd.DataFrame(dict(
        turn=i, k=np.arange(n), t=w.t - w.t[0], te=w.t[-1] - w.t, u=w.speed, steer=w.steer, yaw=w.yaw, sim=yaw, law=law, form=fy,
        eff=eff, bank=w.bank, grade=w.grade, dsteer=np.gradient(w.steer, w.t), ext=ext)))
print("sim all turns", round(time.time() - tic, 1), "s")
S = pd.concat(recs, ignore_index=True)
meta = df.reset_index(drop=True)[["window_id", "date", "circuit", "kind", "period", "braking", "fold"]]
meta["turn"] = np.arange(len(meta))
S = S.merge(meta, on="turn")
S.to_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/samples_fold0.pkl")
sg = np.sign(S.yaw)
for c in ("sim", "law", "form"):
    S["b_" + c] = (S[c] - S.yaw) * sg
S["lat_g"] = S.u * np.radians(S.yaw) / G
print("extreme turns at equal-arm fold-0 fit on its training turns:", S.groupby("turn").ext.first().sum())
steady = (S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20)
print("ALL samples: signed bias and RMSE by kind")
def summ(g):
    return pd.Series(dict(n=len(g), yaw_abs=g.yaw.abs().mean(), u=g.u.mean(), b_sim=g.b_sim.mean(), b_law=g.b_law.mean(), b_form=g.b_form.mean(),
        rm_sim=np.sqrt(((g.sim - g.yaw) ** 2).mean()), rm_law=np.sqrt(((g.law - g.yaw) ** 2).mean()), rm_form=np.sqrt(((g.form - g.yaw) ** 2).mean())))
print(S.groupby("kind").apply(summ).round(3).to_string())
print("STEADY samples (>0.5 s from both ends, |dsteer/dt|<20 deg/s)")
print(S[steady].groupby("kind").apply(summ).round(3).to_string())
print(S[steady].groupby(["kind", "period"]).apply(summ).round(3).to_string())
print("STEADY and |effort|<0.1 g")
print(S[steady & (S.eff.abs() < 0.1 * G)].groupby("kind").apply(summ).round(3).to_string())
g = S[steady & (S.kind == "gentle")]
print("gentle steady: share of steer that is kinematic (formula scale*r/u / steer), median:",
      np.median([form[p][1] * np.radians(y) / u / s for p, y, u, s in zip(g.period, g.yaw, g.u, g.steer) if abs(s) > 10]))
# gain bins: steady samples, |effort|<0.1g
q = S[steady & (S.eff.abs() < 0.1 * G) & (S.steer.abs() > 10)].copy()
q["gbin"] = pd.cut(q.lat_g.abs(), [0, 0.2, 0.4, 0.6, 0.8, 1.0, 1.2, 1.6])
q["ubin"] = pd.cut(q.u, [8, 15, 20, 25, 30, 40, 70])
print("steady, coasting: mean signed bias (deg/s) by lateral g bin: sim / law / formula, and relative to |yaw|")
print(q.groupby("gbin").apply(lambda g: pd.Series(dict(n=len(g), yaw=g.yaw.abs().mean(), b_sim=g.b_sim.mean(), b_law=g.b_law.mean(), b_form=g.b_form.mean(), rel_sim=g.b_sim.mean() / g.yaw.abs().mean()))).round(3).to_string())
print(q.groupby(["period", "gbin"]).apply(lambda g: pd.Series(dict(n=len(g), b_sim=g.b_sim.mean(), b_form=g.b_form.mean()))).round(3).unstack(0).to_string())
print(q.groupby("ubin").apply(lambda g: pd.Series(dict(n=len(g), yaw=g.yaw.abs().mean(), b_sim=g.b_sim.mean(), b_law=g.b_law.mean(), b_form=g.b_form.mean()))).round(3).to_string())
# counterfactual steady laws on gentle steady samples: (i) fitted but ratio from formula scale, (ii) mu_r = mu_f, same linear gradient
import dataclasses
def law_bias(mod, label):
    out = []
    for i, r in enumerate(df.itertuples()):
        if r.kind != "gentle":
            continue
        w = r.turn
        lw = steady_law_yaw(w, mod(T[w.period], w.period))
        t = w.t - w.t[0]; te = w.t[-1] - w.t
        ok = (t > 0.5) & (te > 0.5) & (np.abs(np.gradient(w.steer, w.t)) < 20)
        out.append(((lw - w.yaw) * np.sign(w.yaw))[ok])
    print(label, "gentle steady bias deg/s:", round(float(np.concatenate(out).mean()), 3))
law_bias(lambda tr, p: tr, "fitted (equal arm)")
law_bias(lambda tr, p: dataclasses.replace(tr, ratio=form[p][1] / (57.2958 * L)), "fitted, ratio := formula scale/(57.3 L) per period")
law_bias(lambda tr, p: dataclasses.replace(tr, ratio=tr.ratio * 1.1), "fitted, ratio +10%")
def ridge(tr, p):
    k = 1 / tr.front_stiffness - 1 / tr.rear_stiffness
    return dataclasses.replace(tr, rear_grip=tr.front_grip, rear_stiffness=25.0, front_stiffness=1 / (k + 1 / 25.0))
law_bias(ridge, "same ratio and 1/cf-1/cr, rear grip := front grip, cr=25")
