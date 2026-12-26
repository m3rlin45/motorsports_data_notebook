"""Fold 0 slices, part 2: grip coupling, transplanted fold-3 interior point, brake-split sensitivity of the rear-grip wall,
equal-arm point, effective number of turns. Slices only, nothing re-optimised."""
import time
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); np.set_printoptions(linewidth=220, suppress=True)
T0 = time.perf_counter()
FOLD = 0
df = train(FOLD).reset_index(drop=True); df["p"] = df.period.str[-1]
draws, x, best, fits = saved("sample", FOLD)
_, x_eq, best_eq, _ = saved("equal", FOLD)
sel = df.set_index("window_id").loc[draws]
c96 = [Case(t) for t in sel.turn]; k96 = np.repeat(sel.kind.to_numpy(), [len(c.turn.t) for c in c96])
rng = np.random.default_rng(1137)
idx = np.concatenate([rng.choice(g.index, min(40, len(g)), replace=False) for _, g in df.groupby(["p", "kind"])])
S = df.loc[idx].reset_index(drop=True)
cases = [Case(t) for t in S.turn]
n_t = np.array([len(c.turn.t) for c in cases]); rp = np.repeat(S.p.to_numpy(), n_t); rk = np.repeat(S.kind.to_numpy(), n_t); rb = np.repeat(S.braking.to_numpy(), n_t)
residual(cases[:2], x)
t0 = time.perf_counter(); e0 = residual(cases, x); dt_eval = time.perf_counter() - t0
print("warm evaluation of 480 turns: %.2f s (%.1f ms per turn)" % (dt_eval, 1000 * dt_eval / len(cases)))
def tab(e, by=None):
    by = rk if by is None else by
    return {k[:4]: round(rmse(e[by == k]), 3) for k in np.unique(by)}
def ext(cs, xx, **kw): return int(sum(c.err(xx, **kw)[1] for c in cs))

# effective number of turns in the squared error
for label, cs, xx in [("96 drawn turns, sample-arm fit", c96, x), ("480 stratified turns, sample-arm fit", cases, x)]:
    sse, n, _ = per_turn(cs, xx)
    print(f"{label}: effective number of turns (sum sse)^2/sum sse^2 = {sse.sum()**2/np.sum(sse**2):.1f} of {len(cs)}; top 5% of turns carry {np.sort(sse)[::-1][:max(1,len(cs)//20)].sum()/sse.sum():.3f}")
sse, n, _ = per_turn(cases, x)
print("480 sample SSE share by kind:", {k: round(float(sse[S.kind.to_numpy() == k].sum() / sse.sum()), 3) for k in np.unique(rk)}, "braking share", round(float(sse[S.braking.to_numpy()].sum() / sse.sum()), 3))

# equal-arm fold-0 point on the same samples
e = residual(cases, x_eq); print("equal-arm fold-0 fit", np.round(x_eq, 3), "on 480: pooled %.3f" % rmse(e), tab(e), "| sample-arm fit pooled %.3f" % rmse(e0), tab(e0))
e = residual(c96, x_eq); print("  on the 96: pooled %.4f (sample-arm fit 4.0182)" % rmse(e), tab(e, k96))

# The cross-draw transfer check that stood here evaluated each fit on turns from its own held-out dates.
# It is void and was removed. The corrected check, restricted to dates outside both folds, is in run5.py.

# grip coupling: with the rear wall removed (mu_r 4) does raising front grip and ratio lower the training loss?
def point(ratio, mur, fscale):
    xx = x.copy(); xx[0] = ratio; xx[2] = mur
    for p in range(3):
        K = x[0] / D2R * (1 / x[5 + 2 * p] - 1 / x[3]); xx[5 + 2 * p] = 1 / (K * D2R / ratio + 1 / x[3]); xx[4 + 2 * p] = x[4 + 2 * p] * fscale
    return xx
print("\nSLICE front-grip scale x ratio (K fixed) for rear grip 2.0 and 4.0; cells: pooled/gentle/near-limit/dir-change RMSE, extreme count (480 turns)")
for mur in [2.0, 4.0]:
    for fs in [0.9, 1.0, 1.1, 1.2]:
        cells = []
        for ratio in [14.06, 15.5, 17.0]:
            xx = point(ratio, mur, fs); e = residual(cases, xx)
            cells.append("%5.2f: %6.3f/%5.3f/%5.3f/%6.3f ex%3d" % (ratio, rmse(e), rmse(e[rk == "gentle"]), rmse(e[rk == "near limit"]), rmse(e[rk == "direction change"]), ext(cases, xx)))
        print(f"  mu_r {mur} front x{fs}: " + " | ".join(cells), flush=True)
print("elapsed %.0f s" % (time.perf_counter() - T0), flush=True)

# brake split: where is the rear-grip wall if the front brake share assumption is different?  (geometry tuple passed to the integrator; no file changed)
print("\nSLICE mu_r x assumed front brake share, braking turns of the 480 sample: RMSE and extreme count")
bidx = np.flatnonzero(S.braking.to_numpy()); bc = [cases[i] for i in bidx]
for bias in [0.65, 0.72, 0.80]:
    geo = (L, SHARE, HEIGHT, bias); cells = []
    for mu in [1.2, 1.4, 1.6, 1.8, 2.0, 2.5]:
        xx = x.copy(); xx[2] = mu; e = residual(bc, xx, geometry=geo); cells.append("%.1f: %7.3f ex%3d" % (mu, rmse(e), ext(bc, xx, geometry=geo)))
    print(f"  front share {bias}: " + " | ".join(cells), flush=True)
# +10% front grip at the saved fit, by brake share: the charter's perturbation, on training turns
for bias in [0.65, 0.72, 0.80]:
    geo = (L, SHARE, HEIGHT, bias); xx = x.copy(); xx[4::2] *= 1.1
    print(f"  front grip +10% at saved fit, front share {bias}: extreme {ext(cases, xx, geometry=geo)} of {len(cases)}; pooled {rmse(residual(cases, xx, geometry=geo)):.3f}")
print("elapsed %.0f s" % (time.perf_counter() - T0))
