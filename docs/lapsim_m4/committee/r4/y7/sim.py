"""Y7 step 1. Simulate V1's saved round-2 fits (r2/z3, seed 814) on every development turn, per rotation: on the rotation's fit
dates (the learner's training target) and on its check dates. Also the two control targets: V1 with rear stiffness 25, and V1
with rear grip 1.35. Simulation only; nothing is fitted. usage: sim.py [debug]"""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context

import numpy as np
import pandas as pd

import y7lib as L


def one(job):
    k, debug = job
    import candidate as c
    import harness as h

    e = pd.read_pickle(L.C / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    dev = L.frame(debug)
    rows = []
    for r, case in zip(dev.itertuples(), h.prepare(dev, c.A)):
        turn = case.turn
        x = np.asarray(e["xs"][case.period], dtype=float)
        out = h.run(case, x, c.A)

        def on_fix(col):
            return np.interp(turn.t, case.grid, col)

        row = dict(window_id=r.window_id, pred=on_fix(np.rad2deg(out[:, 2])), beta=on_fix(np.rad2deg(np.arctan2(out[:, 1], out[:, 0]))),
                   lat=on_fix(out[:, 6]), finite=bool(np.isfinite(out).all()), extreme=bool(h.is_extreme(out)))
        y = x.copy(); y[3] = L.ALT_STIFFNESS
        row["pred_k"] = on_fix(np.rad2deg(h.run(case, y, c.A)[:, 2]))
        y = x.copy(); y[2] = L.ALT_GRIP
        out = h.run(case, y, c.A)
        p = on_fix(np.rad2deg(out[:, 2]))
        beta = np.rad2deg(np.arctan2(out[:, 1], out[:, 0]))
        sim_s, sim_a = L.run_of(turn.steer, p)
        row.update(pred_g=p, g_finite=bool(np.isfinite(out).all()), g_extreme=bool(h.is_extreme(out)), g_beta_max=float(np.nanmax(np.abs(beta))),
                   g_run_s=sim_s, g_run_i=sim_a)
        rows.append(row)
    pd.DataFrame(rows).to_pickle(L.work(debug) / f"sim_r{k}.pkl")
    return k, len(rows)


if __name__ == "__main__":
    debug = "debug" in sys.argv
    jobs = [(k, debug) for k in ((1,) if debug else (1, 2, 3))]
    with ProcessPoolExecutor(min(3, len(jobs)), mp_context=get_context("spawn")) as pool:
        print(list(pool.map(one, jobs)))
