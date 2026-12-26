"""Fold 0, sample arm (pooled residual, the one in bicycle.fit). Steady law, formula per period, training bias."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
FOLD = 0
df = train(FOLD)
draws, x, best, fits = saved("sample", FOLD)
sel = df.set_index("window_id").loc[draws]
cases = [Case(t) for t in sel.turn]
e = residual(cases, x)
print("reproduced pooled training RMSE", rmse(e), "saved", best.training_loss, "x", np.round(x, 4))

# 1. steady law against a constant-steer simulation
for u0, steer in [(20.0, 30.0), (30.0, 25.0), (40.0, 12.0), (25.0, 60.0)]:
    t = np.arange(0, 20.0001, 0.04)
    turn = bicycle.Turn(t, np.full_like(t, u0), np.full_like(t, steer), np.zeros_like(t), PERIODS[0])
    c = Case(turn); out = c.run(x); r_sim = out[-1, 2]
    lo, hi = 0.0, 1.5
    for _ in range(80):
        mid = (lo + hi) / 2
        if steady_law(x, 0, mid, u0) < steer: lo = mid
        else: hi = mid
    # exact (no small angle) check of the same law is not attempted: report the small-angle gap
    print(f"steady u={u0} steer={steer}: sim r={np.rad2deg(r_sim):.4f} deg/s, law r={np.rad2deg(mid):.4f}, g={r_sim*u0/G:.3f}, v/u={out[-1,1]/u0:.4f}")

# 2. simple formula per period on the whole training set (turns.fit as turn_score._score does)
form = {}
for p in PERIODS:
    ex = [w for w in df.turn if w.period == p]
    f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in ex]
    tt, sp, yw, st = map(np.concatenate, zip(*f))
    mu = formula.MU[CAR]
    form[p] = (mu, *formula.fit(tt, sp, yw, st, mu))
    i = PERIODS.index(p)
    print(p, "formula scale %.1f extra %.3f tau %.3f -> implied ratio %.2f | bicycle ratio %.2f scale %.1f K_lin %.2f deg/g front %.2f rear %.2f deg/g mu_f %.3f" % (
        *form[p][1:], form[p][1] * D2R / L, x[0], x[0] * L / D2R, x[0] / D2R * (1 / x[5 + 2 * i] - 1 / x[3]), x[0] / D2R / x[5 + 2 * i], x[0] / D2R / x[3], x[4 + 2 * i]))

# 3. sign-aligned bias on ALL training turns of this fold at the saved fit, steady samples, by kind/period and by g-bin
rows = []
for r in df.itertuples():
    w = r.turn; c = Case(w); err, ext = c.err(x)
    guess = np.degrees(formula.predict(w.t, w.speed, w.steer, np.radians(w.yaw[0]), *form[w.period]))
    s = np.sign(w.yaw)
    steady = (w.t >= w.t[0] + 0.5) & (w.t <= w.t[-1] - 0.5) & (np.abs(np.gradient(w.steer, w.t)) < 20)
    g = np.abs(np.radians(w.yaw) * w.speed / G)
    need = steady_law(x, c.p, np.radians(w.yaw), w.speed, w.bank)
    need0 = steady_law(x, c.p, np.radians(w.yaw), w.speed, 0.0)
    fneed = form[w.period][1] * np.radians(w.yaw) / w.speed + form[w.period][2] * form[w.period][0] * np.arctanh(np.clip(np.radians(w.yaw) * w.speed / G / form[w.period][0], -0.999, 0.999))
    eff = np.gradient(w.speed, w.t) / G
    rows.append(pd.DataFrame(dict(kind=r.kind, period=w.period[-1], circuit=r.circuit, braking=r.braking, ext=ext, steady=steady, g=g, speed=w.speed,
                                  model=err * s, simple=(guess - w.yaw) * s, e2=err**2, s2=(guess - w.yaw) ** 2,
                                  steer_res=(w.steer - need) * s, steer_res0=(w.steer - need0) * s, steer_res_formula=(w.steer - fneed) * s, eff=eff, wid=r.window_id)))
a = pd.concat(rows, ignore_index=True)
a.to_pickle("workspace/lapsim/m4/committee/r1/m4-numerics/fold0_samples.pkl")
print("all training turns fold 0:", len(df), "samples", len(a), "extreme turns at saved fit", int(a.groupby("wid").ext.first().sum()))
print("pooled training RMSE by kind (all training turns, not just the 96):")
print(a.groupby("kind")[["e2", "s2"]].mean().pow(0.5).round(3).to_string())
print(a.groupby(["kind", "period"])[["e2", "s2"]].mean().pow(0.5).round(3).to_string())
st = a[a.steady]
print("sign-aligned mean yaw error on steady samples (deg/s): model, formula")
print(st.groupby("kind")[["model", "simple"]].mean().round(3).to_string())
print(st[st.kind == "gentle"].groupby("period")[["model", "simple"]].agg(["mean", "count"]).round(3).to_string())
st = st.assign(gbin=pd.cut(st.g, [0, 0.2, 0.4, 0.6, 0.8, 1.0, 1.2, 2]), calm=st.eff.abs() < 0.1)
print("steady + |effort|<0.1 g: aligned yaw error and steering shortfall (measured steer minus steady-law steer, deg; + means model law asks for LESS steer than driver used => model over-responds)")
print(st[st.calm].groupby("gbin", observed=True)[["model", "simple", "steer_res", "steer_res0", "steer_res_formula", "speed"]].agg("mean").round(3).assign(n=st[st.calm].groupby("gbin", observed=True).size()).to_string())
print(st[st.calm].groupby(["period", "gbin"], observed=True)[["model", "simple", "steer_res", "steer_res_formula"]].mean().round(3).to_string())
st = st.assign(vbin=pd.cut(st.speed, [8, 20, 28, 36, 45, 70]))
print(st[st.calm].groupby("vbin", observed=True)[["model", "simple", "steer_res", "steer_res_formula", "g"]].mean().round(3).to_string())
