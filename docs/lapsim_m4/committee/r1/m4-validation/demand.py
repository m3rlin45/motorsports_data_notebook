
# Fold-0 training turns (long frame saved by steady.py). No ODE, no optimizer.
import pickle, numpy as np, pandas as pd
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 300)
G = 9.80665; L = 2.57; K57 = 180 / np.pi
H = "workspace/lapsim/m4/committee/r1/m4-validation/"
s = pd.read_pickle(H + "long_fold0.pkl"); laws = pickle.load(open(H + "laws_fold0.pkl", "rb")); fits, formula = laws["fits"], laws["formula"]
share, h, bias = 0.53, 0.18, 0.65
# friction each axle would need to carry the model's own demand: inferred effort split as bicycle._integrate does, lateral from measured yaw*speed (steady split)
eff = s.eff.values * G; loss = np.maximum(0, -eff); drive = np.maximum(0, eff)
front = -bias * loss; rear = drive - (1 - bias) * loss; gx = (front + rear) / G
lf = np.clip(share - h * gx, 1e-3, 1); lr = 1 - lf
glat = np.abs(s.g.values)
s["mu_req_r"] = np.sqrt((rear / G) ** 2 + ((1 - share) * glat) ** 2) / lr
s["mu_req_f"] = np.sqrt((front / G) ** 2 + (share * glat) ** 2) / lf
s["rear_long_only"] = np.abs(rear / G) / lr
s["brk"] = loss / G
for c in ["mu_req_r", "mu_req_f"]:
    s[c + "_s"] = s.groupby("i")[c].transform(lambda x: x.rolling(6, center=True, min_periods=3).mean())  # ~0.24 s mean: not single-sample noise
t = s.groupby("i").agg(circuit=("circuit", "first"), kind=("kind", "first"), period=("period", "first"), braking=("braking", "first"), dur=("t", "max"),
                       r=("mu_req_r_s", "max"), f=("mu_req_f_s", "max"), brk=("brk", "max"))
print("== per-turn maximum (0.24 s mean) of the friction the model's inputs demand from each axle; fold-0 training turns ==")
for name, d in [("near limit, braking", t[(t.kind == "near limit") & t.braking]), ("direction change, braking", t[(t.kind == "direction change") & t.braking]), ("all turns", t)]:
    a = d.groupby("circuit").agg(turns=("r", "size"), rear_p50=("r", "median"), rear_p90=("r", lambda x: x.quantile(.9)), rear_gt13=("r", lambda x: (x > 1.3).mean()), rear_gt16=("r", lambda x: (x > 1.6).mean()), rear_gt20=("r", lambda x: (x > 2.0).mean()),
                                 front_p50=("f", "median"), front_p90=("f", lambda x: x.quantile(.9)), front_gt13=("f", lambda x: (x > 1.3).mean()), front_gt16=("f", lambda x: (x > 1.6).mean()))
    print(name, "\n", a.round(3).to_string())
print("by period (all turns): share of turns with rear demand > 1.6:", t.groupby("period").r.agg(lambda x: (x > 1.6).mean()).round(3).to_dict(), " > 2.0:", t.groupby("period").r.agg(lambda x: (x > 2.0).mean()).round(3).to_dict())
print("long turns (>9 s) share by circuit among near-limit braking:", t[(t.kind == "near limit") & t.braking].groupby("circuit").dur.agg(lambda x: (x > 9).mean()).round(3).to_dict())
d = t[(t.kind == "near limit") & t.braking]; d = d.assign(long=d.dur > 9)
print("near-limit braking: rear demand > 1.6 share by circuit x long:\n", d.groupby(["circuit", "long"]).r.agg(["size", lambda x: (x > 1.6).mean(), "median"]).round(3).to_string())
# where in the plane: samples with braking > 0.3 g: lateral g distribution by circuit (trail braking depth)
b = s[s.brk > 0.3]
print("samples braking > 0.3 g: median / p90 |lat g| by circuit:", b.groupby("circuit").g.agg(lambda x: x.abs().median()).round(3).to_dict(), b.groupby("circuit").g.agg(lambda x: x.abs().quantile(.9)).round(3).to_dict(), " share of all samples:", (s.brk > 0.3).groupby(s.circuit).mean().round(3).to_dict())
b = s[(s.brk > 0.5) & (s.g.abs() > 0.8)]
print("samples with braking > 0.5 g AND |lat g| > 0.8: share of samples by circuit:", (b.groupby("circuit").size() / s.groupby("circuit").size()).round(4).to_dict())
print("rear demand from braking alone ((1-bias)*decel / rear load) at 0.5/0.7/0.9/1.0 g:", [round((1 - bias) * d_ / (1 - share - h * d_), 2) for d_ in (0.5, 0.7, 0.9, 1.0)], " front:", [round(bias * d_ / (share + h * d_), 2) for d_ in (0.5, 0.7, 0.9, 1.0)])
print("measured |lat g| quantiles on steady samples p90/p99 by period:", s[(s.t > .5) & (s.rem > .5)].groupby("period").g.agg(lambda x: x.abs().quantile(.9)).round(3).to_dict(), s[(s.t > .5) & (s.rem > .5)].groupby("period").g.agg(lambda x: x.abs().quantile(.99)).round(3).to_dict())
# illustration only (hand-set values, not a fit): steady-law bias by type when the low-g understeer and the front limit are changed, rear left at the saved bound values
s["steady"] = (s.t > .5) & (s.rem > .5) & (s.dsteer.abs() < 20)
st = s[s.steady & (s.g.abs() > 0.1)]
def law_model(ratio, muf, cf, mur, cr, g, u):
    gf = np.clip(g / muf, -0.999999, 0.999999); gr = np.clip(g / mur, -0.999999, 0.999999)
    return ratio * K57 * (L * G * g / u**2 + muf / cf * np.arctanh(gf) - mur / cr * np.arctanh(gr))
def solve(law, steer, u, lim):
    lo, hi = -np.full(len(u), lim), np.full(len(u), lim)
    for _ in range(40):
        x = (lo + hi) / 2; low = law(x, u) < steer
        lo, hi = np.where(low, x, lo), np.where(low, hi, x)
    return x
x = fits["equal"]; pers = sorted(st.period.unique())
print("\n== illustration, hand-set (not fitted): steady-law aligned bias deg/s [gentle, medium, near limit] per period; ratio and rear as in the fold-0 equal fit ==")
print("saved equal fit: front (grip, stiffness) A/B/C =", np.round(x[4:], 2), " linear understeer deg/g:", [round(x[0] * K57 * (1 / x[5 + 2 * i] - 1 / x[3]), 1) for i in range(3)])
for klin_scale, muf in [(None, None), (1.5, None), (2.0, None), (None, 1.6), (1.5, 1.6), (2.0, 1.6), (2.0, 2.0)]:
    line = f"low-g understeer x{klin_scale or 1.0}, front grip {muf or 'as fitted'}: "
    for pi, per in enumerate(pers):
        d = st[st.period == per]; mf = muf or x[4 + 2 * pi]
        k0 = 1 / x[5 + 2 * pi] - 1 / x[3]; cf = 1 / (k0 * (klin_scale or 1.0) + 1 / x[3])
        gp = solve(lambda g, u: law_model(x[0], mf, cf, x[2], x[3], g, u), d.steer.values, d.u.values, min(mf, x[2]) * 0.999999)
        err = (gp * G / d.u.values - d.r.values) * K57 * np.sign(d.g.values)
        line += f" {per[-1]}: " + "/".join(f"{err[(d.kind == k).values].mean():+.2f}" for k in ["gentle", "medium", "near limit"])
    print(line)
td = pd.read_csv("docs/lapsim_m4/M4-turn-diagnostics.csv")
comp = td.groupby("fold").agg(dates=("date", "nunique"), turns=("kind", "size"), gentle=("kind", lambda k: (k == "gentle").sum()), A=("period", lambda p: (p == "Inferno 86 A").sum()), B=("period", lambda p: (p == "Inferno 86 B").sum()), C=("period", lambda p: (p == "Inferno 86 C").sum()),
                              fuji=("circuit", lambda c: (c == "fuji_gp").sum()), sode=("circuit", lambda c: (c == "sodegaura").sum()), tsu=("circuit", lambda c: (c == "tsukuba_2000").sum()))
dd = td.drop_duplicates("date").groupby("fold").apply(lambda g: " ".join(f"{p[-1]}{c[:2]}" for p, c in zip(g.period, g.circuit)), include_groups=False)
comp["dates_period_circuit"] = dd
print("\n== outer-fold composition (window table, no scores) ==\n", comp.to_string())
