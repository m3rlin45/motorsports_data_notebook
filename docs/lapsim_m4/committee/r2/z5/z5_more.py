"""Z5: run named arms with every start saved as it finishes and a cap on optimizer evaluations.
Added after the first run of z5.py stalled on one start of the pooled / free / tanh arm (see the report, section 7).
Run: uv run --no-sync python z5_more.py <workers> <max_nfev> <weights,rear,curve> [...]. Appends to out/z5_starts_more.pkl."""
import pickle
import sys
import time
from multiprocessing import get_context

import numpy as np
from scipy.optimize import least_squares

import z5
from z5 import HI, LO, OUT, STARTS, h, predict, steady_arrays, type_weights

T0 = time.monotonic()
WORKERS, MAX_NFEV = int(sys.argv[1]), int(sys.argv[2])
ARMS = [tuple(a.split(",")) for a in sys.argv[3:]]
df = h.dev()
NAMES = h.periods(df)
ROT = {}
for k in (1, 2, 3):
    fit_df, _ = h.rotation(df, k)
    fit_s = steady_arrays(fit_df, NAMES)
    ROT[k] = dict(fit=fit_s, w=type_weights(fit_s))


def solve(job):
    k, (weights, rear, curve), start, rear_start = job
    s = ROT[k]["fit"]
    w = ROT[k]["w"] if weights == "balanced" else 1.0
    x0 = [start[0]] + [start[1], start[2]] * 3 + ([rear_start] if rear == "free" else [])
    lo, hi = (LO + [0.6], HI + [2.0]) if rear == "free" else (LO, HI)
    began = time.monotonic()
    f = least_squares(lambda x: (predict(s, x, rear, curve)[0] - s["yaw"]) * w, x0, bounds=(lo, hi), x_scale="jac", xtol=1e-10, ftol=1e-10, max_nfev=MAX_NFEV)
    return dict(rot=k, arm=(weights, rear, curve), start=start, rear_start=rear_start, theta=f.x, cost=float(f.cost), nfev=f.nfev, status=f.status,
                seconds=time.monotonic() - began, lo=lo, hi=hi, max_nfev=MAX_NFEV)


if __name__ == "__main__":
    path = OUT / "z5_starts_more.pkl"
    results = pickle.load(open(path, "rb"))["results"] if path.exists() else []
    jobs = [(k, arm, start, rs) for arm in ARMS for k in (1, 2, 3) for rs in ((1.9, 1.2) if arm[1] == "free" else (None,)) for start in STARTS]
    with get_context("fork").Pool(WORKERS) as pool:
        for r in pool.imap_unordered(solve, jobs, chunksize=1):
            results.append(r)
            pickle.dump(dict(results=results), open(path, "wb"))
            print(f"[{time.monotonic() - T0:5.0f}s] {r['arm']} rot {r['rot']} start {r['start']} {r['rear_start']}: objective/n {2 * r['cost'] / len(ROT[r['rot']]['fit']['yaw']):.6f} "
                  f"nfev {r['nfev']} status {r['status']} {r['seconds']:.0f}s {np.round(r['theta'], 4)}", flush=True)
    print(f"wall {time.monotonic() - T0:.0f} s", flush=True)
