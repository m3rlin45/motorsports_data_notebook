"""Fold 0, sample-arm saved fit: rear-demand statistics from the inputs alone, per-period delay and ratio slices,
a formula-equivalent point, and the rear-grip slice on turns without braking. Slices only, nothing re-optimised."""
import time
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); np.set_printoptions(linewidth=220, suppress=True)
FOLD = 0
df = train(FOLD).reset_index(drop=True)
df["p"] = df.period.str[-1]
draws, x, best, fits = saved("sample", FOLD)

# --- A. what the inputs alone demand of each axle (no simulation, no fitted parameter)
def smooth(y, t, w):
    out = np.empty_like(y)
    for i in range(len(y)):
        m = np.abs(t - t[i]) <= w / 2; out[i] = y[m].mean()
    return out
rows = []
for r in df.itertuples():
    w = r.turn
    grade = np.zeros_like(w.t) if w.grade is None else w.grade; bank = np.zeros_like(w.t) if w.bank is None else w.bank
    lat = (np.radians(w.yaw) * w.speed * np.cos(bank) - G * np.sin(bank)) / G
    res = {}
    for tag, eff in [("raw", np.gradient(w.speed, w.t) + G * grade), ("sm", smooth(np.gradient(w.speed, w.t) + G * grade, w.t, 0.5))]:
        loss = np.maximum(0, -eff); drive = np.maximum(0, eff)
        front, rear = -BIAS * loss, drive - (1 - BIAS) * loss
        gx = (front + rear) / G
        lf = np.clip(SHARE - HEIGHT * gx, 0, 1); lr = 1 - lf
        need_r = np.hypot(rear / G, (1 - SHARE) * lat) / np.maximum(lr, 1e-6)
        need_f = np.hypot(front / G, SHARE * lat) / np.maximum(lf, 1e-6)
        res[f"r95_{tag}"] = np.percentile(need_r, 95); res[f"rmax_{tag}"] = need_r.max(); res[f"f95_{tag}"] = np.percentile(need_f, 95)
        res[f"lock_{tag}"] = np.mean(np.abs(rear / G) >= 1.471 * lr)  # share of samples where rear braking alone exceeds a rear grip of 1.471 (published fold-0 value)
        res[f"dec_{tag}"] = (loss / G).max()
        # share of samples where rear needs more grip than the front does
        res[f"rear_gt_front_{tag}"] = np.mean(need_r > need_f)
    rows.append(dict(kind=r.kind, p=r.p, circuit=r.circuit, braking=r.braking, **res))
d = pd.DataFrame(rows)
print("Required grip (friction used / load) implied by the INPUTS alone: 95th percentile within a turn, then quantiles over turns")
q = [0.5, 0.75, 0.9, 0.95, 0.99]
print(d[["r95_raw", "f95_raw", "r95_sm", "f95_sm", "rmax_raw", "dec_raw", "dec_sm"]].quantile(q).round(3).to_string())
for thr in [1.3, 1.471, 1.6, 1.8, 2.0]:
    print(f"  turns whose rear requirement (p95 within turn, raw effort) exceeds {thr}: {int((d.r95_raw > thr).sum())} of {len(d)}; smoothed 0.5 s: {int((d.r95_sm > thr).sum())}; max within turn raw: {int((d.rmax_raw > thr).sum())}; front p95 raw > {thr}: {int((d.f95_raw > thr).sum())}")
print(d.assign(r16=d.r95_raw > 1.6, rm20=d.rmax_raw > 2.0, r16s=d.r95_sm > 1.6).groupby("circuit")[["r16", "r16s", "rm20", "braking"]].agg(["sum", "count"]).to_string())
print(d.assign(r16=d.r95_raw > 1.6, rm20=d.rmax_raw > 2.0).groupby("kind")[["r16", "rm20"]].agg(["sum", "count"]).to_string())
print(d.groupby("circuit")[["r95_raw", "f95_raw", "dec_raw", "dec_sm", "rear_gt_front_raw"]].median().round(3).to_string())
print("turns flagged braking: median r95 %.3f f95 %.3f; not braking: r95 %.3f f95 %.3f" % (d[d.braking].r95_raw.median(), d[d.braking].f95_raw.median(), d[~d.braking].r95_raw.median(), d[~d.braking].f95_raw.median()))

# --- B. a stratified training sample for slices (seeded; 40 per period x kind where available)
rng = np.random.default_rng(1137)
idx = np.concatenate([rng.choice(g.index, min(40, len(g)), replace=False) for _, g in df.groupby(["p", "kind"])])
S = df.loc[idx].reset_index(drop=True)
cases = [Case(t) for t in S.turn]
n_t = np.array([len(c.turn.t) for c in cases]); rp = np.repeat(S.p.to_numpy(), n_t); rk = np.repeat(S.kind.to_numpy(), n_t); rb = np.repeat(S.braking.to_numpy(), n_t)
t0 = time.perf_counter(); e0 = residual(cases, x); print("\nslice sample: %d turns, %d rows, one evaluation %.2f s; pooled %.3f" % (len(S), len(e0), time.perf_counter() - t0, rmse(e0)))
def tab(e, by):
    return {k: round(rmse(e[by == k]), 3) for k in np.unique(by)}
print(" saved fit by kind", tab(e0, rk), "by period", tab(e0, rp))

print("SLICE delay, per period (RMSE of that period's turns; all kinds / direction change only):")
delays = np.arange(0.0, 0.2401, 0.02); res = {p: [] for p in "ABC"}; resd = {p: [] for p in "ABC"}
for dl in delays:
    xx = x.copy(); xx[1] = dl; e = residual(cases, xx)
    for p in "ABC":
        res[p].append(rmse(e[rp == p])); resd[p].append(rmse(e[(rp == p) & (rk == "direction change")]))
for p in "ABC":
    print(f"  {p} all: " + " ".join("%.2f:%.3f" % z for z in zip(delays, res[p])) + f"  argmin {delays[int(np.argmin(res[p]))]:.2f}")
    print(f"  {p} dc : " + " ".join("%.2f:%.3f" % z for z in zip(delays, resd[p])) + f"  argmin {delays[int(np.argmin(resd[p]))]:.2f}")

def with_K(ratio):
    xx = x.copy(); xx[0] = ratio
    for p in range(3):
        K = x[0] / D2R * (1 / x[5 + 2 * p] - 1 / x[3]); xx[5 + 2 * p] = 1 / (K * D2R / ratio + 1 / x[3])
    return xx
print("SLICE ratio at fixed linear understeer K, per period and per kind:")
ratios = np.arange(12.0, 19.01, 0.5); R = {}
for ra in ratios:
    e = residual(cases, with_K(ra))
    for p in "ABC":
        R.setdefault(p + " all", []).append(rmse(e[rp == p])); R.setdefault(p + " gentle", []).append(rmse(e[(rp == p) & (rk == "gentle")]))
    for k in np.unique(rk): R.setdefault(k, []).append(rmse(e[rk == k]))
    R.setdefault("pooled", []).append(rmse(e))
for k, v in R.items():
    print(f"  {k:18s} argmin ratio {ratios[int(np.argmin(v))]:.1f}  rmse at 14.06-ish {v[4]:.3f} at argmin {min(v):.3f} | " + " ".join("%.3f" % z for z in v))

# --- C. a point that mimics the simple formula's steady state: ratio from the formula's scale, near-rigid rear, front mu 1.283,
#        front stiffness from the formula's 'extra' per period. Compared on the same sample with a 2.5 ms step.
form = {}
for i, p in enumerate(PERIODS):
    ex = [w for w in df.turn if w.period == p]
    f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in ex]
    tt, sp, yw, st = map(np.concatenate, zip(*f)); form[p] = (1.283, *formula.fit(tt, sp, yw, st, 1.283))
simple = np.concatenate([np.degrees(formula.predict(w.t, w.speed, w.steer, np.radians(w.yaw[0]), *form[w.period])) - w.yaw for w in S.turn])
print("\nformula on the slice sample: pooled %.3f" % rmse(simple), tab(simple, rk), tab(simple, rp))
ch = [Case(t, step=0.0025) for t in S.turn]
ratio_f = np.mean([form[p][1] for p in PERIODS]) * D2R / L
for cr, mur, dl in [(400.0, 2.0, 0.05), (400.0, 2.0, 0.08), (400.0, 2.0, 0.122), (400.0, 4.0, 0.08), (90.0, 2.0, 0.08)]:
    xx = x.copy(); xx[0] = ratio_f; xx[1] = dl; xx[2] = mur; xx[3] = cr
    for i, p in enumerate(PERIODS):
        xx[4 + 2 * i] = 1.283; xx[5 + 2 * i] = 1 / (form[p][2] * D2R / ratio_f + 1 / cr)
    e = residual(ch, xx); ex = sum(c.err(xx)[1] for c in ch)
    print(f"formula-like point ratio {ratio_f:.2f} c_r {cr:.0f} mu_r {mur} delay {dl}: pooled {rmse(e):.3f} extreme {ex}", tab(e, rk), tab(e, rp))
# the same move in two stages, to see which part matters: only ratio+K to the formula's values, rear and front grips left as saved
for label, mu_front in [("ratio and K from formula, grips and rear as saved", None), ("same with front mu 1.283", 1.283)]:
    xx = x.copy(); xx[0] = ratio_f
    for i, p in enumerate(PERIODS):
        xx[5 + 2 * i] = 1 / (form[p][2] * D2R / ratio_f + 1 / x[3])
        if mu_front: xx[4 + 2 * i] = mu_front
    e = residual(cases, xx); print(f"{label}: pooled {rmse(e):.3f}", tab(e, rk))

# --- D. rear-grip slice on turns without braking vs with braking
print("\nSLICE mu_r on the slice sample, split by the braking flag (RMSE; extreme count):")
for mu in [1.1, 1.2, 1.3, 1.4, 1.6, 1.8, 2.0, 2.5]:
    xx = x.copy(); xx[2] = mu; e = residual(cases, xx); ext = np.array([c.err(xx)[1] for c in cases])
    print(f"  mu_r={mu:4.2f} no-brake turns {rmse(e[~rb]):8.3f} (extreme {int(ext[~S.braking.to_numpy()].sum())} of {int((~S.braking).sum())}) | braking turns {rmse(e[rb]):8.3f} (extreme {int(ext[S.braking.to_numpy()].sum())} of {int(S.braking.sum())})")
