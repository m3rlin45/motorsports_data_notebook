"""Z5 (r2/exp-z5.md): X3(a)'s yaw-space fit of the flat steady law with weights, rear grip and curve as arms. No simulation.
Run from the worktree: uv run --no-sync python <this file> [workers] [minutes]. Writes out/z5.pkl and prints every table."""
import math
import pickle
import sys
import time
from itertools import product
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit
from scipy.optimize import least_squares

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x3")
from x3lib import G, K57, L, bias_table, h, steady_arrays  # noqa: E402

OUT = Path(__file__).parent / "out"
OUT.mkdir(exist_ok=True)
CR = 45.0
pd.set_option("display.width", 250)
pd.set_option("display.max_rows", 500)
T0 = time.monotonic()
WORKERS = int(sys.argv[1]) if len(sys.argv) > 1 else 2
LIMIT = 60.0 * float(sys.argv[2]) if len(sys.argv) > 2 else 1e9


@njit(cache=True)
def law_yaw(steer, u, per, ratio, muf, cf, mur, cr, curve, capped):
    """Yaw rate (deg/s) of the flat steady law on its rising branch at the given steering (deg) and speed.
    muf, cf, mur per setup. capped[i] is set when the steering is beyond the law's maximum (prediction = lateral g at the maximum)."""
    out = np.empty(len(steer))
    scale = ratio * K57
    for i in range(len(steer)):
        j = per[i]
        a = L * G / u[i] ** 2
        mf, c, mr = muf[j], cf[j], mur[j]
        lim = min(mf, mr) * 0.999999
        target = abs(steer[i])
        lo, hi = 0.0, lim
        g = target / (scale * (a + 1.0 / c - 1.0 / cr)) if a + 1.0 / c - 1.0 / cr > 0 else 0.5 * lim
        if not (0.0 < g < lim):
            g = 0.5 * lim
        value = 0.0
        for _ in range(200):
            yf, yr = g / mf, g / mr
            if curve:
                df, dr = (1.0 - yf**4) ** -0.25, (1.0 - yr**4) ** -0.25
                slip = mf / c * yf * df - mr / cr * yr * dr
                slope = scale * (a + df**5 / c - dr**5 / cr)
            else:
                slip = mf / c * math.atanh(yf) - mr / cr * math.atanh(yr)
                slope = scale * (a + 1.0 / (c * (1.0 - yf * yf)) - 1.0 / (cr * (1.0 - yr * yr)))
            value = scale * (a * g + slip) - target
            if slope <= 0.0 or value > 0.0:
                hi = g
            else:
                lo = g
            new = g - value / slope if slope > 0.0 else 0.5 * (lo + hi)
            if not (lo < new < hi):
                new = 0.5 * (lo + hi)
            done = abs(new - g) < 1e-11 or hi - lo < 1e-12
            g = new
            if done:
                break
        capped[i] = value < -1e-6
        out[i] = math.copysign(math.degrees(g * G / u[i]), steer[i])
    return out


STARTS = [(r, mu, c) for r, (mu, c) in product([13.0, 16.0], [(1.283, 30.0), (1.6, 20.0)])]
ARMS = [("pooled", "2.0", "tanh"), ("balanced", "2.0", "tanh"), ("balanced", "2.0", "fourth"), ("pooled", "tied", "tanh"), ("pooled", "free", "tanh"),
        ("pooled", "2.0", "fourth"), ("pooled", "tied", "fourth"), ("pooled", "free", "fourth"), ("balanced", "tied", "tanh"), ("balanced", "free", "tanh"),
        ("balanced", "tied", "fourth"), ("balanced", "free", "fourth")]
LO, HI = [3.0] + [0.6, 3.0] * 3, [30.0] + [2.0, 45.0] * 3


def unpack(theta, rear):
    theta = np.asarray(theta, dtype=float)
    muf, cf = theta[1:7:2].copy(), theta[2:7:2].copy()
    mur = np.full(3, 2.0) if rear == "2.0" else muf.copy() if rear == "tied" else np.full(3, theta[7])
    return float(theta[0]), muf, cf, mur


def predict(s, theta, rear, curve):
    ratio, muf, cf, mur = unpack(theta, rear)
    capped = np.zeros(len(s["yaw"]), dtype=np.bool_)
    return law_yaw(s["steer"], s["u"], s["per"], ratio, muf, cf, mur, CR, curve == "fourth", capped), capped


def type_weights(s):
    kinds, counts = np.unique(s["kind"], return_counts=True)
    w = dict(zip(kinds, np.sqrt(len(s["kind"]) / (len(kinds) * counts))))
    return np.array([w[k] for k in s["kind"]])


def solve(job):
    k, (weights, rear, curve), start, rear_start = job
    s = ROT[k]["fit"]
    w = ROT[k]["w"] if weights == "balanced" else 1.0
    x0 = [start[0]] + [start[1], start[2]] * 3 + ([rear_start] if rear == "free" else [])
    lo, hi = (LO + [0.6], HI + [2.0]) if rear == "free" else (LO, HI)
    began = time.monotonic()
    f = least_squares(lambda x: (predict(s, x, rear, curve)[0] - s["yaw"]) * w, x0, bounds=(lo, hi), x_scale="jac", xtol=1e-10, ftol=1e-10)
    return dict(rot=k, arm=(weights, rear, curve), start=start, rear_start=rear_start, theta=f.x, cost=float(f.cost), nfev=f.nfev, status=f.status,
                seconds=time.monotonic() - began, lo=lo, hi=hi)


def rmse(s, pred, balanced=False):
    e2 = (pred - s["yaw"]) ** 2
    if not balanced:
        return float(np.sqrt(e2.mean()))
    return float(np.sqrt(np.mean([e2[s["kind"] == kind].mean() for kind in h.KINDS])))


if __name__ == "__main__":
    df = h.dev()
    NAMES = h.periods(df)
    ROT = {}
    for k in (1, 2, 3):
        fit_df, check_df = h.rotation(df, k)
        fit_s, check_s = steady_arrays(fit_df, NAMES), steady_arrays(check_df, NAMES)
        ROT[k] = dict(fit=fit_s, check=check_s, w=type_weights(fit_s))
        print("rotation", k, "steady samples fit", len(fit_s["yaw"]), {kind: int((fit_s["kind"] == kind).sum()) for kind in h.KINDS}, "check", len(check_s["yaw"]),
              {kind: int((check_s["kind"] == kind).sum()) for kind in h.KINDS}, flush=True)
    # self-checks of the inversion: monotone case returns the steering's own yaw; rear-first case stays on the rising branch
    g = np.linspace(-1.15, 1.15, 47)
    u = np.full_like(g, 27.0)
    one, zero = np.ones(1), np.zeros(47, dtype=np.int64)
    for curve in (False, True):
        for mr in (2.0, 1.3, 1.25):
            F = (lambda y: y / (1 - y**4) ** 0.25) if curve else np.arctanh
            steer = 15.0 * K57 * (L * G * g / u**2 + 1.3 / 30 * F(g / 1.3) - mr / CR * F(g / mr))
            cap = np.zeros(47, dtype=np.bool_)
            back = law_yaw(steer, u, zero, 15.0, one * 1.3, one * 30.0, one * mr, CR, curve, cap)
            rising = np.gradient(steer, g) > 0
            print(f"inversion self-check curve={curve} rear grip {mr}: max |yaw error| on the rising branch {np.max(np.abs(back - np.degrees(g * G / u))[rising & ~cap]):.2e} deg/s, "
                  f"points past the peak {int((~rising).sum())}, capped {int(cap.sum())}", flush=True)
    results, done = [], []
    with get_context("fork").Pool(WORKERS) as pool:
        for arm in ARMS:
            if time.monotonic() - T0 > LIMIT:
                print("TIME LIMIT: not run:", arm, flush=True)
                continue
            rear_starts = (1.9, 1.2) if arm[1] == "free" else (None,)
            jobs = [(k, arm, start, rs) for k in (1, 2, 3) for rs in rear_starts for start in STARTS]
            got = pool.map(solve, jobs, chunksize=1)
            results += got
            done.append(arm)
            print(f"[{time.monotonic() - T0:5.0f}s] arm {arm}: {len(jobs)} starts, {sum(r['seconds'] for r in got):.0f} cpu-s", flush=True)
            pickle.dump(dict(results=results), open(OUT / "z5_starts.pkl", "wb"))
    summary = {}
    for arm in done:
        weights, rear, curve = arm
        print(f"\n================ arm: weights {weights}, rear grip {rear}, curve {curve} ================")
        for k in (1, 2, 3):
            fit_s, check_s = ROT[k]["fit"], ROT[k]["check"]
            group = sorted([r for r in results if r["rot"] == k and r["arm"] == arm], key=lambda r: r["cost"])
            best = group[0]
            ratio, muf, cf, mur = unpack(best["theta"], rear)
            pf, capf = predict(fit_s, best["theta"], rear, curve)
            pc, capc = predict(check_s, best["theta"], rear, curve)
            same = [r for r in group if r["cost"] <= best["cost"] * (1 + 1e-4)]
            spread = np.max([r["theta"] for r in same], axis=0) - np.min([r["theta"] for r in same], axis=0)
            hits = h.at_bounds(best["theta"], best["lo"], best["hi"])
            entry = dict(theta=best["theta"], ratio=ratio, muf=muf, cf=cf, mur=mur, K=K57 * ratio * (1 / cf - 1 / CR), rmse_fit=rmse(fit_s, pf), rmse_check=rmse(check_s, pc),
                         bal_fit=rmse(fit_s, pf, True), bal_check=rmse(check_s, pc, True), bias_check=bias_table(check_s, pc, NAMES), bias_fit=bias_table(fit_s, pf, NAMES),
                         capped_fit=float(capf.mean()), capped_check=float(capc.mean()),
                         capped_check_kind={kind: float(capc[check_s["kind"] == kind].mean()) for kind in h.KINDS},
                         hits=hits, n_same=len(same), n_starts=len(group), spread=spread, nonfinite=int((~np.isfinite(pf)).sum() + (~np.isfinite(pc)).sum()), starts=group)
            summary[arm, k] = entry
            print(f"-- rotation {k}: {len(same)} of {len(group)} starts within 0.01% of the best objective; spread of their parameters {np.round(spread, 4)}; at bounds (index) {hits}; nonfinite {entry['nonfinite']}")
            for r in group:
                print("    start", r["start"], r["rear_start"], "objective/n", round(2 * r["cost"] / len(fit_s["yaw"]), 6), "nfev", r["nfev"], "status", r["status"], np.round(r["theta"], 4), f"{r['seconds']:.0f}s")
            print(f"   ratio {ratio:.3f} front grip {np.round(muf, 3)} front stiffness {np.round(cf, 2)} rear grip {np.round(mur, 3)} K {np.round(entry['K'], 2)}")
            print(f"   law RMSE fit {entry['rmse_fit']:.4f} check {entry['rmse_check']:.4f}; type-balanced RMSE fit {entry['bal_fit']:.4f} check {entry['bal_check']:.4f}; "
                  f"capped fit {100 * entry['capped_fit']:.2f}% check {100 * entry['capped_check']:.2f}% by type {({a: round(100 * b, 2) for a, b in entry['capped_check_kind'].items()})}")
            b = entry["bias_check"]
            print("   steady bias on check dates:\n", b.pivot(index="kind", columns="setup", values="bias").round(3).to_string())
            print("   standard errors:\n", b.pivot(index="kind", columns="setup", values="se").round(3).to_string())
            print("   fit-frame bias:\n", entry["bias_fit"].pivot(index="kind", columns="setup", values="bias").round(3).to_string())
    pickle.dump(dict(summary=summary, done=done, names=NAMES), open(OUT / "z5.pkl", "wb"))
    print(f"\nwall {time.monotonic() - T0:.0f} s", flush=True)
