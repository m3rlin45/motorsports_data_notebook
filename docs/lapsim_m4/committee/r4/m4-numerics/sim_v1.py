
"""m4-numerics, round 4. Re-simulate V1's saved round-2 fits (r2/z3, seed 814) on the development check dates and keep the
predicted yaw per fix. Simulation only: no fit, no held-out read. Output: r4/m4-numerics/v1_pred.pkl (scratch)."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
ROOT = HERE.parent.parent


def one(k):
    import harness as h
    import candidate as c

    e = pd.read_pickle(ROOT / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    fit_df, check = h.rotation(h.dev(), k)
    formula = h.formula_fit(fit_df)
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        turn = case.turn
        out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
        p = np.interp(turn.t, case.grid, np.rad2deg(out[:, 2]))
        beta = np.interp(turn.t, case.grid, np.rad2deg(np.arctan2(out[:, 1], out[:, 0])))
        rows.append(dict(window_id=r.window_id, rotation=k, pred=p, beta=beta, formula=h.formula_yaw(turn, formula[case.period])))
    return pd.DataFrame(rows)


if __name__ == "__main__":
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        t = pd.concat(list(pool.map(one, (1, 2, 3))), ignore_index=True)
    t.to_pickle(HERE / "v1_pred.pkl")
    import harness as h, merit
    dev = h.dev().set_index("window_id")
    sse = pd.DataFrame(dict(window_id=t.window_id, sse=[float(((p - dev.turn[w].yaw) ** 2).sum()) for w, p in zip(t.window_id, t.pred)],
                            sse_formula=[float(((p - dev.turn[w].yaw) ** 2).sum()) for w, p in zip(t.window_id, t.formula)]))
    print(len(t)); print(merit.merit(sse).round(2).to_string()); print(merit.merit(sse, "sse_formula").round(2).to_string())
