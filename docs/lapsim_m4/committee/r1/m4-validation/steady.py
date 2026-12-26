
# Training turns of outer fold 0 only (loader). Saved fold-0 fits are evaluated only on train(0). No optimizer; turns.fit is the closed-form formula regression.
import sys, numpy as np, pandas as pd
sys.path.insert(0, "workspace/lapsim/m4/committee/data")
from loader import train
from motorsports_data_notebook.tire_model.lapsim import turns as T
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 300)
G = 9.80665; L = 2.57; K57 = 180 / np.pi
FOLD = int(sys.argv[1]) if len(sys.argv) > 1 else 0
df = train(FOLD).reset_index(drop=True)
print("fold", FOLD, "turns", len(df), "dates", df.date.nunique(), "cols", list(df.columns))
print(df.groupby(["period", "kind"]).size().unstack().to_string())
print(df.groupby(["period", "circuit"]).agg(turns=("kind", "size"), dates=("date", "nunique"), sessions=("sid", "nunique")).to_string())
t0 = df.turn.iloc[0]
dts = np.concatenate([np.diff(w.t) for w in df.turn.iloc[::50]])
print("dt quantiles (s):", np.round(np.quantile(dts, [0, .01, .5, .99, 1]), 4), " speed dtype", t0.speed.dtype, " bank None share", np.mean([w.bank is None for w in df.turn]))
# long frame
parts = []
for i, w in enumerate(df.turn):
    n = len(w.t)
    eff = np.gradient(w.speed, w.t) + G * (w.grade if w.grade is not None else 0)
    parts.append(pd.DataFrame(dict(i=i, t=w.t - w.t[0], rem=w.t[-1] - w.t, u=w.speed, steer=w.steer, yaw=w.yaw, bank=w.bank if w.bank is not None else np.nan,
                                   grade=w.grade if w.grade is not None else np.nan, eff=eff / G, dsteer=np.gradient(w.steer, w.t), acc=np.gradient(w.speed, w.t) / G)))
s = pd.concat(parts, ignore_index=True)
for c in ["period", "kind", "circuit", "date", "sid", "braking"]:
    s[c] = df[c].values[s.i.values]
s["r"] = np.radians(s.yaw); s["kappa"] = s.r / s.u; s["g"] = s.u * s.r / G
print("\n== inputs by circuit ==")
q = lambda x: pd.Series(dict(p01=x.quantile(.01), p50=x.median(), p99=x.quantile(.99)))
for c in ["u", "bank", "grade", "eff", "g"]:
    print(c, "\n", s.groupby("circuit")[c].apply(q).unstack().round(4).to_string())
# speed-derivative noise: residual of acc after 0.5 s centred rolling mean, per circuit
s["acc_s"] = s.groupby("i").acc.transform(lambda x: x.rolling(13, center=True, min_periods=5).mean())
s["acc_hf"] = s.acc - s.acc_s
print("\nhigh-frequency part of d(speed)/dt (g), sd by circuit:\n", s.groupby("circuit").acc_hf.std().round(4).to_string())
print("sd by period:", s.groupby("period").acc_hf.std().round(4).to_dict())
nb = s[~s.braking]
print("turns with braking==False: share of samples with inferred effort < -0.1 g / < -0.2 g / < -0.3 g, by circuit:")
print(nb.groupby("circuit").eff.agg(n="size", lt01=lambda x: (x < -.1).mean(), lt02=lambda x: (x < -.2).mean(), lt03=lambda x: (x < -.3).mean()).round(4).to_string())
print("all turns: share of samples with effort < -1.2 g:", s.groupby("circuit").eff.agg(lambda x: (x < -1.2).mean()).round(5).to_dict(), " > +0.6 g:", s.groupby("circuit").eff.agg(lambda x: (x > .6).mean()).round(5).to_dict())
peak = s.groupby("i").eff.min(); df["peak_brake_g"] = -peak.values
print("per-turn peak inferred braking g (braking turns, near limit), quantiles by circuit:\n", df[df.braking & (df.kind == "near limit")].groupby("circuit").peak_brake_g.quantile([.5, .9, .99]).unstack().round(3).to_string())
# steady samples
s["steady"] = (s.t > .5) & (s.rem > .5) & (s.dsteer.abs() < 20)
st = s[s.steady & (s.g.abs() > 0.1)].copy()
st["sgn"] = np.sign(st.g)
print("\nsteady samples:", len(st), "of", len(s))
def lin(d, gmax=0.5, intercept=False):
    d = d[d.g.abs() < gmax]
    X = np.column_stack([d.kappa, d.g] + ([np.ones(len(d))] if intercept else []))
    return np.linalg.lstsq(X, d.steer.values, rcond=None)[0], len(d)
def boot(d, gmax=0.5, n=300, intercept=False):
    dates = d.date.unique(); groups = {k: v for k, v in d.groupby("date")}
    rng = np.random.default_rng(1); out = []
    for _ in range(n):
        pick = rng.choice(dates, len(dates))
        out.append(lin(pd.concat([groups[k] for k in pick]), gmax, intercept)[0])
    return np.array(out)
print("\n== model-free low-g steady law: steer_deg = A*curvature + B*g  (|g|<gmax), date-cluster bootstrap ==")
for gmax in (0.4, 0.6):
    for per, d in st.groupby("period"):
        (c, n) = lin(d, gmax); b = boot(d, gmax)
        ra = b[:, 0] / (L * K57)
        print(f"gmax {gmax} {per}: n={n:6d} ratio_kin=A/(L*57.3)={c[0]/(L*K57):6.2f} [{np.percentile(ra,2.5):.2f},{np.percentile(ra,97.5):.2f}]  B={c[1]:6.2f} deg/g [{np.percentile(b[:,1],2.5):.2f},{np.percentile(b[:,1],97.5):.2f}]")
    for (per, cir), d in st.groupby(["period", "circuit"]):
        if d.date.nunique() >= 2 and (d.g.abs() < gmax).sum() > 2000:
            (c, n) = lin(d, gmax)
            print(f"   gmax {gmax} {per} {cir:13s}: n={n:6d} dates={d.date.nunique():2d} ratio_kin={c[0]/(L*K57):6.2f}  B={c[1]:6.2f} deg/g")
# with a free offset: steering zero left over, per period
for per, d in st.groupby("period"):
    (c, n) = lin(d, 0.5, True); print(f"with offset {per}: ratio_kin={c[0]/(L*K57):.2f} B={c[1]:.2f} offset={c[2]:+.3f} deg")
# binned map: median steer/curvature/(L*57.3) = effective ratio by speed and g bin
st["ub"] = pd.cut(st.u, [12, 20, 25, 30, 35, 40, 50, 70]); st["gb"] = pd.cut(st.g.abs(), [0.1, 0.3, 0.5, 0.7, 0.9, 1.1, 1.4])
st["eff_ratio"] = st.steer / st.kappa / (L * K57)
for per, d in st.groupby("period"):
    print(f"\nmedian steer/(curvature*L*57.3) [effective overall ratio], {per}; rows speed m/s, cols |g|\n", d.pivot_table(index="ub", columns="gb", values="eff_ratio", aggfunc="median", observed=True).round(2).to_string())
    print("counts\n", d.pivot_table(index="ub", columns="gb", values="eff_ratio", aggfunc="size", observed=True).to_string())
# saved fits for this fold
fits = {}
bal = pd.read_csv("docs/lapsim_m4/M4-balanced.csv"); bal = bal[(bal.fold == FOLD) & (bal.arm != "shared")]
for arm, gdf in bal.groupby("arm"):
    r = gdf.loc[gdf.training_loss.idxmin()]; fits[arm] = [r[f"x{k}"] for k in range(10)]
rf = pd.read_csv("docs/lapsim_m4/M4-refit.csv"); r = rf[(rf.fold == FOLD) & rf.selected].iloc[0]
fits["stable"] = [r.fitted_ratio, r.fitted_delay_s, r.fitted_rear_grip, r.fitted_rear_stiffness] + [r[f"fitted_{p}_front_{k}"] for p in "ABC" for k in ("grip", "stiffness")]
pub = pd.read_csv("docs/lapsim_m4/M4-fits.csv"); pub = pub[(pub.car == "Inferno 86") & (pub.fold == FOLD)].sort_values("period")
fits["published"] = [pub.ratio.iloc[0], pub.delay.iloc[0], pub.rear_grip.iloc[0], pub.rear_stiffness.iloc[0]] + [v for _, q_ in pub.iterrows() for v in (q_.front_grip, q_.front_stiffness)]
for k, v in fits.items(): print(k, np.round(v, 3))
# formula per period as turn_score._score fits it
formula = {}
for per, gdf in df.groupby("period"):
    f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in gdf.turn]
    tt, sp, yw, sr = map(np.concatenate, zip(*f))
    formula[per] = T.fit(tt, sp, yw, sr, 1.283)
    sc, ex, tau = formula[per]
    print(f"formula {per}: scale={sc:.1f} (ratio-equivalent {sc/(L*K57):.2f}) extra={ex:.2f} deg/g tau={tau*1000:.0f} ms")
def law_model(x, pi, g, u):
    ratio, _, mur, cr = x[:4]; muf, cf = x[4 + 2 * pi], x[5 + 2 * pi]
    gf = np.clip(g / muf, -0.999999, 0.999999); gr = np.clip(g / mur, -0.999999, 0.999999)
    return ratio * K57 * (L * G * g / u**2 + muf / cf * np.arctanh(gf) - mur / cr * np.arctanh(gr))
def law_formula(p, g, u):
    sc, ex, _ = p
    return sc * G * g / u**2 + ex * 1.283 * np.arctanh(np.clip(g / 1.283, -0.999999, 0.999999))
def solve(law, steer, u, lim):
    lo, hi = -np.full(len(u), lim), np.full(len(u), lim)
    for _ in range(40):
        x = (lo + hi) / 2; low = law(x, u) < steer
        lo, hi = np.where(low, x, lo), np.where(low, hi, x)
    return x
print("\n== steady-state law only (no ODE, flat road, no braking): mean of (predicted - measured yaw) aligned to turn direction, deg/s, steady samples ==")
rows = []
pers = sorted(df.period.unique())
for pi, per in enumerate(pers):
    d = st[st.period == per]
    for name, law, lim in [("formula", lambda g, u: law_formula(formula[per], g, u), 1.283)] + [(k, (lambda g, u, x=x: law_model(x, pi, g, u)), min(x[2], x[4 + 2 * pi])) for k, x in fits.items()]:
        gp = solve(law, d.steer.values, d.u.values, lim * 0.999999)
        err = (gp * G / d.u.values - d.r.values) * K57 * d.sgn.values
        for kind in ["gentle", "medium", "near limit"]:
            m = (d.kind == kind).values
            byd = pd.Series(err[m]).groupby(d.date.values[m]).mean()
            rows.append(dict(period=per[-1], law=name, kind=kind, n=m.sum(), bias=err[m].mean(), rms=np.sqrt(np.mean(err[m] ** 2)), bias_date_mean=byd.mean(), bias_date_se=byd.std(ddof=1) / np.sqrt(len(byd)), pos_dates=f"{(byd>0).sum()}/{len(byd)}", yaw_abs=np.abs(d.yaw.values[m]).mean()))
out = pd.DataFrame(rows)
print(out.pivot_table(index=["kind", "period"], columns="law", values="bias").round(3).to_string())
print(out[out.kind == "gentle"].round(3).to_string(index=False))
# local gain: steer per unit curvature at g=0.3, u=25 for each law = what low-g gain each one carries
print("\n== local steady gain d(steer)/d(curvature) / (L*57.3) at fixed speed, low g (effective overall ratio) ==")
for u in (20., 30., 40.):
    for pi, per in enumerate(pers):
        g = np.array([0.3]); k = G * g / u**2
        line = f"u={u:.0f} {per[-1]} formula {law_formula(formula[per], g, np.array([u]))[0]/k[0]/(L*K57):6.2f}"
        for name, x in fits.items(): line += f" | {name} {law_model(x, pi, g, np.array([u]))[0]/k[0]/(L*K57):6.2f}"
        d = st[(st.period == per) & (st.u.between(u - 3, u + 3)) & (st.g.abs().between(0.2, 0.4))]
        line += f" | data median {d.eff_ratio.median():6.2f} (n={len(d)})"
        print(line)
# steering-zero leftover per session: signed offset of steady low-g samples against the per-period formula law
st["law_steer"] = np.nan
for per in pers:
    m = (st.period == per).values
    st.loc[m, "law_steer"] = law_formula(formula[per], st.g.values[m], st.u.values[m])
lo = st[st.g.abs() < 0.8]
sess = lo.groupby(["period", "date", "sid"]).apply(lambda d: pd.Series(dict(n=len(d), off=np.median(d.steer - d.law_steer), right=(d.g > 0).mean(), u=d.u.median())), include_groups=False).reset_index()
sess = sess[sess.n >= 400]
sess["dps_at_u"] = sess.off / (2600 / sess.u)  # deg/s of yaw per deg of steering offset, kinematic part only
print("\n== per-session signed steering offset left after the session's own zero (median steer - formula law, steady |g|<0.8), deg ==")
print(sess.groupby("period").off.agg(["size", "median", "std", lambda x: x.abs().median()]).round(3).to_string())
within = sess.groupby(["period", "date"]).off.agg(["size", "std", "mean"]); within = within[within["size"] >= 2]
print("within-date sd of session offsets (median over dates):", round(within["std"].median(), 3), " between-date sd of date means:", round(sess.groupby("date").off.mean().std(), 3))
print("equivalent yaw-rate error for the session offsets, deg/s: median |.| =", round((sess.dps_at_u.abs() * K57).median(), 3), " sd =", round((sess.dps_at_u * K57).std(), 3))
s.to_pickle(f"workspace/lapsim/m4/committee/r1/m4-validation/long_fold{FOLD}.pkl")
import pickle; pickle.dump(dict(fits=fits, formula=formula), open(f"workspace/lapsim/m4/committee/r1/m4-validation/laws_fold{FOLD}.pkl", "wb"))
