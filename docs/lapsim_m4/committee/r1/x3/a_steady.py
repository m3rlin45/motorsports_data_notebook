"""X3 part (a): yaw-space least squares of the steady law on steady fit-frame samples. No simulation.
Writes out/a.pkl and prints the tables. Run from the worktree: uv run --no-sync python <this file>."""
import pickle
import sys
import time
from itertools import product
from multiprocessing import get_context

import numpy as np
import pandas as pd
from scipy.optimize import least_squares

from x3lib import CR, G, K57, L, MUR, OUT, bias_table, flat_yaw, full_yaw, h, steady_arrays, understeer

pd.set_option("display.width", 250)
pd.set_option("display.max_rows", 400)
started = time.monotonic()
df = h.dev()
NAMES = h.periods(df)
ROT = {}
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    ROT[k] = dict(fit=steady_arrays(fit_df, NAMES), check=steady_arrays(check_df, NAMES))
    print("rotation", k, "fit turns", len(fit_df), "steady samples", len(ROT[k]["fit"]["yaw"]), "check turns", len(check_df),
          "steady samples", len(ROT[k]["check"]["yaw"]), flush=True)
STARTS = [(r, mu, c) for r, (mu, c) in product([13.0, 16.0], [(1.283, 30.0), (1.6, 20.0)])]
LO3, HI3 = [3.0, 0.6, 3.0], [30.0, 2.0, 45.0]


def unpack(theta, shared):
    theta = np.asarray(theta, dtype=float)
    if shared:
        return np.full(3, theta[0]), theta[1::2].copy(), theta[2::2].copy()
    return theta[0::3].copy(), theta[1::3].copy(), theta[2::3].copy()


def predict(s, theta, shared):
    ratio, muf, cf = unpack(theta, shared)
    return flat_yaw(s["steer"], s["u"], s["per"], ratio, muf, cf, MUR, CR)


def solve(job):
    k, shared, form, start = job
    s = ROT[k]["fit"]
    began = time.monotonic()
    if form == "flat" and shared:
        x0 = [start[0]] + [start[1], start[2]] * 3
        lo, hi = [LO3[0]] + LO3[1:] * 3, [HI3[0]] + HI3[1:] * 3
        f = least_squares(lambda x: predict(s, x, True) - s["yaw"], x0, bounds=(lo, hi), x_scale="jac", xtol=1e-10, ftol=1e-10)
        theta = f.x
    elif form == "flat":  # one ratio per setup: three separate fits
        theta, f = [], None
        cost, nfev, status = 0.0, 0, []
        for j in range(3):
            m = s["per"] == j
            sub = {key: np.ascontiguousarray(v[m]) for key, v in s.items() if key in ("steer", "u", "yaw")}
            sub["per"] = np.zeros(int(m.sum()), dtype=np.int64)
            one = lambda x: flat_yaw(sub["steer"], sub["u"], sub["per"], x[:1], x[1:2], x[2:3], MUR, CR) - sub["yaw"]  # noqa: E731
            f = least_squares(one, list(start), bounds=(LO3, HI3), x_scale="jac", xtol=1e-10, ftol=1e-10)
            theta += list(f.x)
            cost, nfev = cost + f.cost, nfev + f.nfev
            status.append(f.status)
        return dict(rot=k, shared=False, form=form, start=start, theta=np.array(theta), cost=cost, nfev=nfev, status=status,
                    seconds=time.monotonic() - began)
    else:  # second form: physics' quasi-steady helper, shipped load law, started from the primary solution
        lo, hi = [LO3[0]] + LO3[1:] * 3, [HI3[0]] + HI3[1:] * 3
        x0 = np.clip(start, np.array(lo) + 1e-6, np.array(hi) - 1e-6)
        f = least_squares(lambda x: full_yaw(s, x[0], x[1::2], x[2::2]) - s["yaw"], x0, bounds=(lo, hi), x_scale="jac", max_nfev=40)
        theta = f.x
    return dict(rot=k, shared=True, form=form, start=start, theta=theta, cost=float(f.cost), nfev=f.nfev, status=f.status,
                seconds=time.monotonic() - began)


def steer_space(s, shared=True):
    m = (np.abs(s["eff"] / G) < 0.1) & (np.abs(s["latg"]) < 0.6)
    kin = K57 * L * np.radians(s["yaw"][m]) / s["u"][m]
    per = s["per"][m]
    onehot = np.stack([per == j for j in range(3)], axis=1).astype(float)
    cols = [kin[:, None] if shared else kin[:, None] * onehot, s["latg"][m][:, None] * onehot]
    coef = np.linalg.lstsq(np.hstack(cols), s["steer"][m], rcond=None)[0]
    return coef, int(m.sum())


if __name__ == "__main__":
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 6
    flat_yaw(np.array([10.0]), np.array([20.0]), np.array([0]), np.array([15.0]), np.array([1.3]), np.array([30.0]), MUR, CR)
    # self-check of the inversion: the law at the returned yaw gives the steering back
    g = np.linspace(-1.2, 1.2, 25)
    u = np.full_like(g, 27.0)
    steer = 15.0 * K57 * (L * G * g / u**2 + 1.3 / 30 * np.arctanh(g / 1.3) - MUR / CR * np.arctanh(g / MUR))
    back = flat_yaw(steer, u, np.zeros(25, dtype=np.int64), np.array([15.0]), np.array([1.3]), np.array([30.0]), MUR, CR)
    print("inversion self-check, max |yaw error| deg/s:", float(np.max(np.abs(back - np.degrees(g * G / u)))), flush=True)
    jobs = [(k, shared, "flat", start) for k in (1, 2, 3) for shared in (True, False) for start in STARTS]
    with get_context("fork").Pool(workers) as pool:
        results = pool.map(solve, jobs, chunksize=1)
        best = {}
        for k in (1, 2, 3):
            for shared in (True, False):
                group = sorted([r for r in results if r["rot"] == k and r["shared"] == shared], key=lambda r: r["cost"])
                best[k, shared] = group[0]
        second = pool.map(solve, [(k, True, "full", best[k, True]["theta"]) for k in (1, 2, 3)], chunksize=1)
    out = dict(names=NAMES, starts=results, second=second, rotations={})
    for k in (1, 2, 3):
        fit_s, check_s = ROT[k]["fit"], ROT[k]["check"]
        n = len(fit_s["yaw"])
        print(f"\n===== rotation {k} =====")
        entry = {}
        for shared in (True, False):
            group = sorted([r for r in results if r["rot"] == k and r["shared"] == shared], key=lambda r: r["cost"])
            label = "primary (one ratio)" if shared else "variant (ratio per setup)"
            print(f"-- {label}: all starts (start, fit RMSE deg/s, nfev, status, theta)")
            for r in group:
                print("  ", r["start"], round(float(np.sqrt(2 * r["cost"] / n)), 5), r["nfev"], r["status"], np.round(r["theta"], 4), f"{r['seconds']:.0f}s")
            ratio, muf, cf = unpack(group[0]["theta"], shared)
            K = understeer(ratio, cf)
            print("   ratio", np.round(ratio, 3), "front grip", np.round(muf, 3), "front stiffness", np.round(cf, 3), "understeer deg/g", np.round(K, 2))
            table = bias_table(check_s, predict(check_s, group[0]["theta"], shared), NAMES)
            fit_table = bias_table(fit_s, predict(fit_s, group[0]["theta"], shared), NAMES)
            print("   steady bias of the law on CHECK dates (deg/s):\n", table.round(3).to_string(index=False))
            entry["primary" if shared else "variant"] = dict(theta=group[0]["theta"], ratio=ratio, muf=muf, cf=cf, K=K, rmse=float(np.sqrt(2 * group[0]["cost"] / n)),
                                                             check_rmse=float(np.sqrt(np.mean((predict(check_s, group[0]["theta"], shared) - check_s["yaw"]) ** 2))),
                                                             bias_check=table, bias_fit=fit_table, starts=group)
        r = [x for x in second if x["rot"] == k][0]
        ratio, muf, cf = r["theta"][0], r["theta"][1::2], r["theta"][2::2]
        table = bias_table(check_s, full_yaw(check_s, ratio, muf, cf), NAMES)
        print("-- second form (exploratory; quasi-steady law with braking, load transfer, bank): RMSE", round(float(np.sqrt(2 * r["cost"] / n)), 5), "nfev", r["nfev"],
              "status", r["status"], "theta", np.round(r["theta"], 4), "understeer", np.round(understeer(ratio, cf), 2), f"{r['seconds']:.0f}s")
        print(table.round(3).to_string(index=False))
        # the primary solution scored by the second form, for scale
        p = entry["primary"]
        cross = bias_table(check_s, full_yaw(check_s, p["ratio"][0], p["muf"], p["cf"]), NAMES)
        entry["second"] = dict(theta=r["theta"], ratio=ratio, muf=muf, cf=cf, K=understeer(ratio, cf), rmse=float(np.sqrt(2 * r["cost"] / n)), bias_check=table,
                               status=r["status"], nfev=r["nfev"], primary_scored_by_second=cross)
        coef, m = steer_space(fit_s, True)
        coef3, _ = steer_space(fit_s, False)
        print(f"-- steer-space regression (comparison only), {m} samples: ratio {coef[0]:.3f}, K per setup {np.round(coef[1:], 2)}; "
              f"ratio per setup {np.round(coef3[:3], 3)}, K {np.round(coef3[3:], 2)}")
        entry["steer_space"] = dict(ratio=float(coef[0]), K=coef[1:], samples=m, ratio_per_setup=coef3[:3], K_per_setup=coef3[3:])
        entry["steady_samples"] = dict(fit=n, check=len(check_s["yaw"]))
        out["rotations"][k] = entry
    pickle.dump(out, open(OUT / "a.pkl", "wb"))
    print(f"\nwall {time.monotonic() - started:.0f} s")
