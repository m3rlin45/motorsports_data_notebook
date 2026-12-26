
"""Checks 2 and 4 on outer fold 0 training turns: braking while turning, inverse-dynamics grip demand per axle,
dependence of balance on longitudinal g in the data against the model's load-proportional law, bank/grade/crest sizes."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
S = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/samples_fold0.pkl")
S = S.sort_values(["turn", "k"]).reset_index(drop=True)
g = S.groupby("turn", sort=False)
S["r"] = np.radians(S.yaw)
S["rdot"] = np.concatenate([np.gradient(x.r.values, x.t.values) for _, x in g])
S["eff_s"] = g.eff.transform(lambda x: x.rolling(13, center=True, min_periods=1).mean())  # ~0.5 s at 25 Hz
S["gdot"] = np.concatenate([np.gradient(x.grade.values, x.t.values) for _, x in g])
print("sample period (s) median:", np.median(np.diff(S.t.values[:200])))
steer_on = S.steer.abs() > 10

# --- 4: bank, grade, crest
S["crest_g"] = S.u * S.gdot / G  # v^2 * vertical curvature / g: change of normal load, positive in a sag
def pct(x, qs=(1, 5, 50, 95, 99)):
    return pd.Series(np.percentile(x, qs), index=[f"p{q}" for q in qs])
print("|bank| deg by circuit"); print(S.groupby("circuit").apply(lambda x: pct(np.degrees(x.bank.abs()))).round(2))
print("grade (slope) by circuit"); print(S.groupby("circuit").apply(lambda x: pct(x.grade)).round(3))
print("u*dgrade/dt/g (normal-load change the model omits) by circuit"); print(S.groupby("circuit").apply(lambda x: pct(x.crest_g)).round(3))
print("G sin(bank) share of lateral: median |g sin b| / |u r| at |lat|>0.3g:", (np.abs(G*np.sin(S.bank))/np.abs(S.u*S.r))[np.abs(S.u*S.r)>0.3*G].median())
print("speed by circuit"); print(S.groupby("circuit").apply(lambda x: pct(x.u)).round(1))

# --- 2: inferred decel while steering
S["dec"] = -S.eff / G
print("inferred tire effort (g, raw, + = braking) while |steer|>10 deg, by circuit")
print(S[steer_on].groupby("circuit").apply(lambda x: pct(x.dec, (50, 90, 99, 99.9))).round(3))
bins = [-9, -0.3, -0.1, 0.1, 0.3, 0.5, 0.67, 0.85, 1.0, 9]
S["dbin"] = pd.cut(S.dec, bins)
S["lat"] = S.u * S.r / G
tab = S[steer_on].groupby(["circuit", "dbin"]).agg(n=("u", "size"), lat95=("lat", lambda x: np.percentile(np.abs(x), 95)), steer95=("steer", lambda x: np.percentile(np.abs(x), 95)))
tab["share"] = tab.n / tab.groupby(level=0).n.transform("sum")
print(tab.round(4).to_string())
print("turns with any sample decel>0.67 g while |lat|>0.5 g, share by circuit:")
hot = S[(S.dec > 0.67) & (S.lat.abs() > 0.5)].groupby("turn").size()
tt = S.groupby("turn").circuit.first()
print((tt[hot.index].value_counts() / tt.value_counts()).round(4), tt.value_counts())

# --- inverse dynamics: grip each axle must have for the measured yaw trace, under the model's own force bookkeeping
def demand(eff, drag=0.0, ideal=False, smooth_r=False):
    e = eff + drag * S.u ** 2
    gx = e / G
    drive, loss = np.maximum(0, e), np.maximum(0, -e)
    lf = G * np.clip(SHARE - H * gx, 0.02, 0.98); lr = G - lf
    bias = lf / G if ideal else BIAS
    fx, rx = -bias * loss, drive - (1 - bias) * loss
    ay = S.u * S.r * np.cos(S.bank) - G * np.sin(S.bank)
    rd = S.rdot
    yf = SHARE * ay + A * B / L * rd
    yr = (1 - SHARE) * ay - A * B / L * rd
    return np.hypot(fx, yf) / lf, np.hypot(rx, yr) / lr, np.abs(rx) / lr
def show(label, mf, mr, lock):
    d = pd.DataFrame(dict(circuit=S.circuit, mf=mf, mr=mr, lock=lock))
    out = d.groupby("circuit").apply(lambda x: pd.Series(dict(
        f50=x.mf.median(), f99=np.percentile(x.mf, 99), f999=np.percentile(x.mf, 99.9),
        r50=x.mr.median(), r99=np.percentile(x.mr, 99), r999=np.percentile(x.mr, 99.9),
        f_gt1p3=(x.mf > 1.3).mean(), r_gt1p3=(x.mr > 1.3).mean(), f_gt1p6=(x.mf > 1.6).mean(), r_gt1p6=(x.mr > 1.6).mean(), r_gt2=(x.mr > 2).mean(),
        rlock_gt1p3=(x.lock > 1.3).mean(), rlock_gt1p6=(x.lock > 1.6).mean())))
    print(label); print(out.round(4).to_string())
    return d
d0 = show("required mu, model bookkeeping (bias 0.65, no drag), raw effort", *demand(S.eff))
d1 = show("same, effort smoothed 0.5 s", *demand(S.eff_s))
d2 = show("drag 2.4e-4 u^2 taken off the tires, raw effort", *demand(S.eff, drag=2.4e-4))
d3 = show("brake split in proportion to axle load + drag off, raw effort", *demand(S.eff, drag=2.4e-4, ideal=True))
d4 = show("brake split in proportion to axle load + drag off, smoothed", *demand(S.eff_s, drag=2.4e-4, ideal=True))
S["mr0"], S["mf0"], S["mr3"] = d0.mr, d0.mf, d3.mr
per_turn = S.groupby("turn").agg(circuit=("circuit", "first"), kind=("kind", "first"), mr=("mr0", "max"), mf=("mf0", "max"), mr3=("mr3", "max"), mr_s=("mr0", lambda x: np.percentile(x, 98)))
for thr in (1.3, 1.6, 2.0):
    print(f"share of turns whose rear needs mu>{thr} at some sample (model bookkeeping / load-split+drag) and front likewise, by circuit")
    print(per_turn.groupby("circuit").apply(lambda x: pd.Series(dict(turns=len(x), rear=(x.mr > thr).mean(), rear_alt=(x.mr3 > thr).mean(), front=(x.mf > thr).mean(), rear_p98=(x.mr_s > thr).mean()))).round(4).to_string())
print("by kind, rear mu>1.6 at some sample:"); print(per_turn.groupby("kind").apply(lambda x: (x.mr > 1.6).mean()).round(4))
print("required rear mu by decel bin (median, p99), model bookkeeping, and after load split+drag:")
print(S.groupby("dbin").agg(n=("u", "size"), r50=("mr0", "median"), r99=("mr0", lambda x: np.percentile(x, 99)), alt50=("mr3", "median"), alt99=("mr3", lambda x: np.percentile(x, 99)), f50=("mf0", "median"), f99=("mf0", lambda x: np.percentile(x, 99))).round(3).to_string())

# --- minimum cr/cf and mu_r/mu_f for understeer under braking
print("R(d) = (share+h d)(1-share)/((1-share-h d) share):", {d: round((SHARE + H * d) * (1 - SHARE) / ((1 - SHARE - H * d) * SHARE), 3) for d in (0, 0.3, 0.5, 0.67, 0.85, 1.0, 1.1)})

# --- balance against longitudinal g: data vs the model's law
mu = turns.MU[CAR]
ok = (S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20) & (S.lat.abs() < 0.95 * mu) & (S.lat.abs() > 0.3)
print("steady samples for the regression:", int(ok.sum()))
for p in PERIODS:
    q = S[ok & (S.period == p)]
    X = np.column_stack([q.r / q.u, mu * np.arctanh(np.clip(q.lat / mu, -0.999, 0.999)), q.lat * (q.eff_s / G), q.lat * np.maximum(0, -q.eff_s / G), ])
    c3, *_ = np.linalg.lstsq(X[:, :3], q.steer, rcond=None)
    c2, *_ = np.linalg.lstsq(X[:, :2], q.steer, rcond=None)
    # braking and driving sides separately
    Xs = np.column_stack([X[:, 0], X[:, 1], q.lat * np.minimum(0, q.eff_s / G), q.lat * np.maximum(0, q.eff_s / G)])
    c4, *_ = np.linalg.lstsq(Xs, q.steer, rcond=None)
    res2 = np.sqrt(np.mean((X[:, :2] @ c2 - q.steer) ** 2)); res4 = np.sqrt(np.mean((Xs @ c4 - q.steer) ** 2))
    print(p, "n", len(q), "scale, extra:", np.round(c2, 2), "| with gx term: scale, extra, dK/dgx (deg/g per g):", np.round(c3, 2),
          "| split brake/drive slopes:", np.round(c4[2:], 2), "steer RMSE deg", round(res2, 3), "->", round(res4, 3))
x = selected("equal", 0)
for i, p in enumerate(PERIODS):
    cf, cr, ratio = x[5 + 2 * i], x[3], x[0]
    k = lambda gx, cf=cf, cr=cr: (SHARE / (SHARE - H * gx)) / cf - ((1 - SHARE) / (1 - SHARE + H * gx)) / cr
    print(p, "model: K(0) deg/g at the wheel", round(57.2958 * ratio * k(0), 2), "K(-0.5)", round(57.2958 * ratio * k(-0.5), 2), "K(+0.3)", round(57.2958 * ratio * k(0.3), 2),
          "dK/dgx at 0:", round(57.2958 * ratio * (k(0.01) - k(-0.01)) / 0.02, 2),
          "| same gradient with cr=25:", round(57.2958 * ratio * H * (1 / SHARE * (1 / cf - 1 / cr + 1 / 25) + 1 / (1 - SHARE) / 25), 2))
# residual bias of the fitted simulation against inferred longitudinal g (all samples with |dsteer|<20, away from ends)
q = S[(S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20) & (S.lat.abs() > 0.3)].copy()
sg = np.sign(q.yaw)
q["b_sim"], q["b_form"] = (q.sim - q.yaw) * sg, (q.form - q.yaw) * sg
q["ebin"] = pd.cut(q.eff_s / G, [-9, -0.8, -0.5, -0.3, -0.1, 0.1, 0.3, 9])
print("signed yaw bias (deg/s, + = over-response) by smoothed inferred longitudinal g:")
print(q.groupby("ebin").agg(n=("u", "size"), yaw=("yaw", lambda v: np.abs(v).mean()), u=("u", "mean"), b_sim=("b_sim", "mean"), b_form=("b_form", "mean")).round(3).to_string())
print(q.groupby(["period", "ebin"]).agg(b_sim=("b_sim", "mean"), b_form=("b_form", "mean")).round(3).unstack(0).to_string())
