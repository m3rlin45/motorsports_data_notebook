"""Y1 (round 4), step 1. V1's saved fits (r2/z3, seed 814) and the simple formula, simulated on every development window under the
parameters of each of the three rotations: a partner pass needs the reference pass's parameters. Simulation only, nothing fitted
except the formula as the chair fits it (h.formula_fit on the rotation's fit frame). Output: pred.pkl. With the full data it also
prints V1 on its check dates through merit.merit, which must reproduce 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4."""
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context

import numpy as np
import pandas as pd

import y1lib as L


def one(k):
    import candidate as c
    h = L.h
    dev = L.frame()
    e = pd.read_pickle(L.ROOT / "r2" / "z3" / "eval" / f"V1_r{1 if L.DEBUG else k}_814.pkl")
    formula = h.formula_fit(dev if L.DEBUG else h.rotation(dev, k)[0])
    pred, form = [], []
    for case in h.prepare(dev, c.A):
        turn = case.turn
        if case.period not in formula:
            form.append(np.full(len(turn.t), np.nan))
        else:
            form.append(h.formula_yaw(turn, formula[case.period]))
        out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
        pred.append(np.interp(turn.t, case.grid, np.rad2deg(out[:, 2])))
    return pred, form


if __name__ == "__main__":
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        res = list(pool.map(one, (1, 2, 3)))
    dev = L.frame()
    t = pd.DataFrame(dict(window_id=dev.window_id, rot=dev.fold.map(L.ROT),
                          pred=[np.array([res[k][0][i] for k in range(3)]) for i in range(len(dev))],
                          form=[np.array([res[k][1][i] for k in range(3)]) for i in range(len(dev))]))
    t.to_pickle(L.OUT / "pred.pkl")
    print("windows", len(t), "| nonfinite V1", int(sum(not np.isfinite(p).all() for p in t.pred)), "| formula missing (setup absent from a fit frame)",
          int(sum(np.isnan(p).any() for p in t.form)))
    if not L.DEBUG:
        pd.set_option("display.width", 200)
        sse = pd.DataFrame(dict(window_id=t.window_id, sse=[float(((p[k - 1] - turn.yaw) ** 2).sum()) for p, k, turn in zip(t.pred, t.rot, dev.turn)],
                                sse_formula=[float(((p[k - 1] - turn.yaw) ** 2).sum()) for p, k, turn in zip(t.form, t.rot, dev.turn)]))
        sse.to_pickle(L.OUT / "v1_check.pkl")
        print("V1 re-simulated on check dates (merit.merit)"); print(L.merit.merit(sse).round(2).to_string())
        print("formula (merit.merit)"); print(L.merit.merit(sse, "sse_formula").round(2).to_string())
        saved = pd.read_pickle(L.ROOT / "chair_target_dc.pkl").set_index("window_id").sse
        print("largest |sse - chair_target_dc.sse| per window:", float(np.max(np.abs(sse.set_index("window_id").sse - saved))))
