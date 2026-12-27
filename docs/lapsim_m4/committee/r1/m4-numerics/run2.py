"""Fold 0, sample arm: Jacobian accuracy and conditioning, loss slices past the bounds, rear-demand statistics, smoothness."""
import time
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); np.set_printoptions(linewidth=220, suppress=True)
FOLD = 0
df = train(FOLD)
draws, x, best, fits = saved("sample", FOLD)
sel = df.set_index("window_id").loc[draws]
cases = [Case(t) for t in sel.turn]
kinds = sel.kind.to_numpy(); n_t = np.array([len(c.turn.t) for c in cases])
row_kind = np.repeat(kinds, n_t); row_p = np.repeat([c.p for c in cases], n_t)
t0 = time.perf_counter(); e0 = residual(cases, x); print("one residual evaluation of the 96 turns: %.3f s, rows %d" % (time.perf_counter() - t0, len(e0)))
NAMES = ["ratio", "delay", "mu_r", "c_r", "mu_fA", "c_fA", "mu_fB", "c_fB", "mu_fC", "c_fC"]

# law check with a proper bracket
for u0, steer in [(30.0, 25.0), (40.0, 12.0)]:
    t = np.arange(0, 20.0001, 0.04)
    c = Case(bicycle.Turn(t, np.full_like(t, u0), np.full_like(t, steer), np.zeros_like(t), PERIODS[0])); r_sim = c.run(x)[-1, 2]
    lo, hi = 0.0, 0.99 * x[4] * G / u0
    for _ in range(80):
        mid = (lo + hi) / 2
        lo, hi = (mid, hi) if steady_law(x, 0, mid, u0) < steer else (lo, mid)
    print(f"steady u={u0} steer={steer}: sim r={np.rad2deg(r_sim):.4f}, law r={np.rad2deg(mid):.4f} deg/s")

# --- A. Jacobian: the code's forward difference with absolute 1e-6 against other steps
def jac(x, h, central=False, rel=False):
    J = np.zeros((len(e0), len(x)))
    for k in range(len(x)):
        d = h * (abs(x[k]) if rel else 1.0)
        xp = x.copy(); xp[k] += d
        if central:
            xm = x.copy(); xm[k] -= d
            J[:, k] = (residual(cases, xp) - residual(cases, xm)) / (2 * d)
        else:
            J[:, k] = (residual(cases, xp) - e0) / d
    return J
# reference: central, relative 1e-4, evaluated just inside the bounds so the minus/plus sides both exist in the model (the model itself has no bounds)
Jref = jac(x, 1e-4, central=True, rel=True)
print("column norms of reference J (deg/s per unit):", np.round(np.linalg.norm(Jref, axis=0), 1))
print("gradient J^T e:", np.round(Jref.T @ e0, 1))
rows = []
for h in [1e-8, 1e-7, 1e-6, 1e-5, 1e-4, 1e-3]:
    Jf = jac(x, h)
    rel = np.linalg.norm(Jf - Jref, axis=0) / np.linalg.norm(Jref, axis=0)
    cos = np.sum(Jf * Jref, axis=0) / (np.linalg.norm(Jf, axis=0) * np.linalg.norm(Jref, axis=0))
    rows.append(dict(h=h, **{n: r for n, r in zip(NAMES, rel)}))
print("relative column error of forward difference with ABSOLUTE step h against central relative 1e-4:")
print(pd.DataFrame(rows).round(4).to_string(index=False))
Jc2 = jac(x, 1e-3, central=True, rel=True)
print("central rel 1e-3 vs 1e-4 relative column difference:", np.round(np.linalg.norm(Jc2 - Jref, axis=0) / np.linalg.norm(Jref, axis=0), 4))
# conditioning: scale columns by parameter value (relative sensitivities), then to unit norm
Js = Jref * x
s = np.linalg.svd(Js, compute_uv=False)
print("singular values of J*x (deg/s per unit relative change):", np.round(s, 2), "cond", round(s[0] / s[-1], 1))
Jn = Js / np.linalg.norm(Js, axis=0)
U, sv, Vt = np.linalg.svd(Jn, full_matrices=False)
print("unit-column J: singular values", np.round(sv, 4), "cond", round(sv[0] / sv[-1], 1))
for i in (-1, -2, -3):
    print("  weak direction", i, dict(zip(NAMES, np.round(Vt[i], 3))))
C = Jn.T @ Jn
print("column correlation (cosines) matrix:"); print(pd.DataFrame(C, index=NAMES, columns=NAMES).round(2).to_string())
# free-parameter conditioning with the two bound-active rear parameters removed
free = [0, 1, 4, 5, 6, 7, 8, 9]
sv2 = np.linalg.svd(Jn[:, free], compute_uv=False); print("unit-column J without mu_r, c_r: cond", round(sv2[0] / sv2[-1], 1))
# Gauss-Newton sloppiness: sigma^2 (J^T J)^-1 relative standard errors, residual rows treated as independent (they are not: optimistic)
H = Js.T @ Js; cov = np.linalg.inv(H) * np.mean(e0**2)
print("naive relative std errors (%):", dict(zip(NAMES, np.round(100 * np.sqrt(np.diag(cov)), 2))))
# share of each column's squared norm coming from the top turns
start = np.cumsum(np.r_[0, n_t])
for k in (2, 3, 0):
    share = np.array([np.sum(Jref[start[i]:start[i + 1], k] ** 2) for i in range(len(cases))]); share /= share.sum()
    top = np.argsort(share)[::-1][:5]
    print(f"column {NAMES[k]}: top-5 turns carry {share[top].sum():.3f} of the squared norm; kinds {list(kinds[top])}, braking {list(sel.braking.to_numpy()[top])}, circuit {list(sel.circuit.to_numpy()[top])}")

# --- B. per-turn concentration of the squared error at the saved fit
sse, n, ext = per_turn(cases, x)
o = np.argsort(sse)[::-1]
print("saved fit: extreme turns among the 96:", int(ext.sum()), "| top 5 turns carry %.3f of SSE, top 10 %.3f" % (sse[o[:5]].sum() / sse.sum(), sse[o[:10]].sum() / sse.sum()))
print("  SSE share by kind:", {k: round(float(sse[kinds == k].sum() / sse.sum()), 3) for k in np.unique(kinds)}, "sample share:", {k: round(float(n[kinds == k].sum() / n.sum()), 3) for k in np.unique(kinds)})

def group_metric(e):
    out = []
    for k in np.unique(kinds):
        for p in range(3):
            m = (row_kind == k) & (row_p == p); out.append(np.sqrt(np.mean(e[m] ** 2)))
    return float(np.mean(out))
def kind_rmse(e): return {k[:4]: round(rmse(e[row_kind == k]), 3) for k in np.unique(kinds)}
print("saved fit pooled %.4f group %.4f" % (rmse(e0), group_metric(e0)), kind_rmse(e0))

# --- C. slices past the bounds. Nothing is re-optimised: these are slices, not profiles.
print("\nSLICE mu_r (others at saved fit):")
for mu in [1.1, 1.2, 1.3, 1.4, 1.5, 1.6, 1.7, 1.8, 1.9, 2.0, 2.25, 2.5, 3.0, 4.0, 8.0]:
    xx = x.copy(); xx[2] = mu; s_, n_, ex = per_turn(cases, xx); e = residual(cases, xx)
    print(f"  mu_r={mu:5.2f} pooled {np.sqrt(s_.sum()/n_.sum()):8.4f} group {group_metric(e):7.4f} extreme {int(ex.sum()):2d} median-turn rmse {np.median(np.sqrt(s_/n_)):.4f}", kind_rmse(e))
print("SLICE c_r alone (others at saved fit), and c_r with each period's c_f moved so that 1/c_f - 1/c_r stays fixed (same linear steady state):")
for cr in [25, 35, 45, 60, 90, 150, 250, 400]:
    xx = x.copy(); xx[3] = cr; e1 = residual(cases, xx)
    xy = x.copy(); xy[3] = cr
    for p in range(3): xy[5 + 2 * p] = 1 / (1 / x[5 + 2 * p] - 1 / x[3] + 1 / cr)
    s_, n_, ex = per_turn(cases, xy); e2 = residual(cases, xy)
    # step-halving control for the compensated point
    ch = [Case(t, step=0.0025) for t in sel.turn]; e2h = residual(ch, xy)
    print(f"  c_r={cr:4d} alone pooled {rmse(e1):7.4f} | compensated c_f={np.round(xy[5::2],1)} pooled {rmse(e2):7.4f} group {group_metric(e2):.4f} extreme {int(ex.sum())} | 2.5 ms pooled {rmse(e2h):7.4f} max|d yaw| {np.abs(e2h-e2).max():.3f}", kind_rmse(e2))

def with_K(ratio, cr, mu_r=None, mu_eq=False):
    """Keep each period's linear understeer K (deg/g) and everything else at the saved fit; move ratio and c_r."""
    xx = x.copy(); xx[0] = ratio; xx[3] = cr
    for p in range(3):
        K = x[0] / D2R * (1 / x[5 + 2 * p] - 1 / x[3])
        xx[5 + 2 * p] = 1 / (K * D2R / ratio + 1 / cr)
    if mu_r is not None: xx[2] = mu_r
    return xx
print("SLICE ratio x c_r at fixed K per period (pooled / gentle / near-limit RMSE on the 96):")
for cr in [45, 90, 250]:
    line = []
    for ratio in [13, 14.06, 15, 16, 17, 18]:
        e = residual(cases, with_K(ratio, cr)); line.append("%5.2f:%6.3f/%5.3f/%5.3f" % (ratio, rmse(e), rmse(e[row_kind == "gentle"]), rmse(e[row_kind == "near limit"])))
    print(f"  c_r={cr:3d} " + "  ".join(line))
print("SLICE ratio alone (c_f, c_r as saved; K moves with ratio):")
print("  " + "  ".join("%5.2f:%6.3f/%5.3f/%5.3f" % (r_, *(lambda e: (rmse(e), rmse(e[row_kind == "gentle"]), rmse(e[row_kind == "near limit"])))(residual(cases, np.r_[r_, x[1:]]))) for r_ in [12, 13, 14.06, 15, 16, 17, 18]))

# --- D. smoothness of the loss in mu_r near a published-style start, and at the saved fit
x_start = np.array([12.0, 0.075, 1.6, 25.0] + [1.283, 18.75] * 3)
for label, xb, centre in [("stable-grid start (12, 1.6, 25)", x_start, 1.6), ("saved fit", x, 1.9995)]:
    vals = []
    grid = centre + np.arange(-20, 21) * 1e-5
    for mu in grid:
        xx = xb.copy(); xx[2] = mu; vals.append(np.sum(residual(cases, xx) ** 2) / 2)
    vals = np.array(vals); d = np.diff(vals) / 1e-5
    print(f"{label}: cost over mu_r +-2e-4 in 1e-5 steps: min {vals.min():.1f} max {vals.max():.1f}; finite-difference slope min {d.min():.3g} median {np.median(d):.3g} max {d.max():.3g}; sign changes {int((np.diff(np.sign(d)) != 0).sum())}")
    s_, n_, ex = per_turn(cases, xb); print("   pooled rmse", round(float(np.sqrt(s_.sum() / n_.sum())), 3), "extreme", int(ex.sum()), "top-3 turn share of SSE", round(float(np.sort(s_)[::-1][:3].sum() / s_.sum()), 3))
    # forward 1e-6 slope vs central 1e-3 slope of the cost in each parameter
    out = {}
    for k in range(10):
        f = lambda xx: np.sum(residual(cases, xx) ** 2) / 2
        xp = xb.copy(); xp[k] += 1e-6; a_ = (f(xp) - f(xb)) / 1e-6
        xp = xb.copy(); xm = xb.copy(); h = 1e-3 * abs(xb[k]); xp[k] += h; xm[k] -= h; b_ = (f(xp) - f(xm)) / (2 * h)
        out[NAMES[k]] = (float("%.3g" % a_), float("%.3g" % b_))
    print("   d cost/d param (forward abs 1e-6, central rel 1e-3):", out)
