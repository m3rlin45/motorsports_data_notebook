
# Fold-0 training turns; fold-0 saved fits. Steady bias with dates as the unit; speed drop of the turns that spin at rear grip 1.5. No optimizer.
import sys, pickle, numpy as np, pandas as pd
sys.path.insert(0, "workspace/lapsim/m4/committee/data")
from loader import train
from motorsports_data_notebook.tire_model.lapsim import bicycle as B
G = 9.80665; L = 2.57; K57 = 180 / np.pi
H = "workspace/lapsim/m4/committee/r1/m4-validation/"
df = train(0).reset_index(drop=True)
laws = pickle.load(open(H + "laws_fold0.pkl", "rb")); fits, formula = laws["fits"], laws["formula"]
parts = []
for i, w in enumerate(df.turn):
    parts.append(pd.DataFrame(dict(i=i, t=w.t - w.t[0], rem=w.t[-1] - w.t, u=w.speed, steer=w.steer, yaw=w.yaw, dsteer=np.gradient(w.steer, w.t))))
s = pd.concat(parts, ignore_index=True)
for c in ["period", "kind", "date"]:
    s[c] = df[c].values[s.i.values]
s["r"] = np.radians(s.yaw); s["g"] = s.u * s.r / G
st = s[(s.t > .5) & (s.rem > .5) & (s.dsteer.abs() < 20) & (s.g.abs() > 0.1)]
def law_model(ratio, muf, cf, mur, cr, g, u):
    return ratio * K57 * (L * G * g / u**2 + muf / cf * np.arctanh(np.clip(g / muf, -0.999999, 0.999999)) - mur / cr * np.arctanh(np.clip(g / mur, -0.999999, 0.999999)))
def law_formula(p, g, u):
    return p[0] * G * g / u**2 + p[1] * 1.283 * np.arctanh(np.clip(g / 1.283, -0.999999, 0.999999))
def solve(law, steer, u, lim):
    lo, hi = -np.full(len(u), lim), np.full(len(u), lim)
    for _ in range(40):
        x = (lo + hi) / 2; low = law(x, u) < steer
        lo, hi = np.where(low, x, lo), np.where(low, hi, x)
    return x
pers = sorted(df.period.unique()); rows = []
xe = fits["equal"]
variants = {"formula": None, "equal": fits["equal"], "sample": fits["sample"], "stable": fits["stable"]}
for pi, per in enumerate(pers):
    d = st[st.period == per]
    k0 = 1 / xe[5 + 2 * pi] - 1 / xe[3]
    laws_ = [(n, (lambda g, u, x=x: law_model(x[0], x[4 + 2 * pi], x[5 + 2 * pi], x[2], x[3], g, u)) if x is not None else (lambda g, u: law_formula(formula[per], g, u)), min(x[2], x[4 + 2 * pi]) if x is not None else 1.283) for n, x in variants.items()]
    laws_.append(("hand: understeer x2, front grip 1.6", lambda g, u: law_model(xe[0], 1.6, 1 / (2 * k0 + 1 / xe[3]), xe[2], xe[3], g, u), 1.6))
    laws_.append(("hand: understeer x1.5, front grip 1.6", lambda g, u: law_model(xe[0], 1.6, 1 / (1.5 * k0 + 1 / xe[3]), xe[2], xe[3], g, u), 1.6))
    for name, law, lim in laws_:
        gp = solve(law, d.steer.values, d.u.values, lim * 0.999999)
        err = pd.Series((gp * G / d.u.values - d.r.values) * K57 * np.sign(d.g.values), index=d.index)
        for kind in ["gentle", "medium", "near limit"]:
            m = d.kind == kind; byd = err[m].groupby(d.date[m]).mean()
            rows.append(dict(law=name, period=per[-1], kind=kind, date_mean=byd.mean(), se=byd.std(ddof=1) / np.sqrt(len(byd)), dates=len(byd), pooled=err[m].mean()))
o = pd.DataFrame(rows)
pd.set_option("display.width", 250)
print("steady bias, mean over dates of each date's mean (deg/s):\n", o.pivot_table(index=["law"], columns=["kind", "period"], values="date_mean").round(2).to_string())
print("standard errors:\n", o.pivot_table(index=["law"], columns=["kind", "period"], values="se").round(2).to_string())
# the turns among the 96 that spin at rear grip 1.5
turns = list(df.turn); rng = np.random.default_rng(814); cases = []
for i, p in enumerate(pers):
    group = [j for j, t in enumerate(turns) if t.period == p]
    for j in rng.choice(len(group), min(len(group), 32), replace=False):
        cases.append((i, group[j]))
x0 = np.array(fits["stable"])
def run(x):
    out = []
    for i, j in cases:
        w = turns[j]; m = B.simulate(w, B.Tire(x[0], x[1], x[2], x[3], x[4 + 2 * i], x[5 + 2 * i]), "Inferno 86")
        e = np.interp(w.t, m.t, np.degrees(m.state[:, 2])) - w.yaw
        out.append((e @ e, bool((np.abs(m.state[:, 1]) > m.state[:, 0]).any())))
    return np.array([a for a, _ in out]), np.array([b for _, b in out])
e0, _ = run(x0)
drops = np.array([turns[j].speed[0] - turns[j].speed.min() for _, j in cases]); circ = df.circuit.values[[j for _, j in cases]]
print("\n96 fitted turns: speed drop > 15 m/s in", int((drops > 15).sum()), "turns; > 10 in", int((drops > 10).sum()), "; by circuit of the >15:", pd.Series(circ[drops > 15]).value_counts().to_dict())
for mur in (1.5, 1.3):
    x = x0.copy(); x[2] = mur; e, ext = run(x); d = e - e0; order = np.argsort(d)[::-1][:6]
    print(f"rear grip {mur}: extremes {int(ext.sum())}; drops of extreme turns: {np.round(np.sort(drops[ext]), 1).tolist()}; extremes with drop>15: {int((ext & (drops > 15)).sum())}; top-6 loss-change turns (drop m/s, circuit, share): {[(round(float(drops[k]),1), circ[k], round(float(d[k]/d.sum()),2)) for k in order]}")
