"""W2 step 1: known answers. V1's row and Y3's A0 row re-made from Y3's saved simulations and saved A0 rules (no fit).
Usage: s01_known.py SEED [--debug]. Needs scikit-learn to unpickle Y3's rules. Writes out/a0_<seed>_r<k>.npz (A0's output and
held mask per fix) for the later steps."""
import sys

import numpy as np
import pandas as pd

import w2lib as W
import w2score as Q

L = W.L

if __name__ == "__main__":
    seed, debug = int(sys.argv[1]), "--debug" in sys.argv
    tables = []
    for k in ((1,) if debug else (1, 2, 3)):
        sim = L.load(W.Y3 / "sim" / ("debug.pkl" if debug else f"{seed}_r{k}_check.pkl"))
        rule = L.load(W.Y3 / "rules" / ("debug_A0.pkl" if debug else f"{seed}_r{k}_A0.pkl"))
        out, held, *_ = L.score_rule(sim, rule)
        np.savez_compressed(W.HERE / "out" / ("a0_debug.npz" if debug else f"a0_{seed}_r{k}.npz"), out=out, held=held)
        t = L.per_window(sim, sim["r"]).rename(columns={"sse": "sse_V1"})
        a = L.per_window(sim, out, held)
        t["sse_A0"], t["fired_A0"], t["rotation"] = a.sse.to_numpy(), a.fired.to_numpy(), k
        saved = L.v1_fit(k, seed)["train" if debug else "check"].set_index("window_id")
        t["sse_saved"] = saved.loc[t.window_id, "sse"].to_numpy()
        print(f"rotation {k}: turns {len(t)}, A0 operating point {rule['point']}, held fixes {int(held.sum())}")
        tables.append(t)
    table = pd.concat(tables, ignore_index=True)
    print("turns", len(table), "dates", table.date.nunique())
    print("V1 against V1's saved table: largest relative difference of a turn's squared error", float(np.max(np.abs(table.sse_V1 / table.sse_saved - 1))))
    if not debug:
        y3 = pd.read_pickle(W.Y3 / "out" / f"score_{seed}.pkl").set_index("window_id").loc[table.window_id]
        print("A0 against Y3's saved per-turn table: largest relative difference", float(np.max(np.abs(table.sse_A0.to_numpy() / y3.sse_A0.to_numpy() - 1))),
              "| turns with a hold equal in", int((table.fired_A0.to_numpy() == y3.fired_A0.to_numpy()).sum()), "of", len(table))
    rows = pd.DataFrame({arm: L.merit.merit(table, "sse_" + arm).pct[L.ROWS] for arm in ("V1", "A0")})
    print(rows.round(2).to_string())
    if not debug and seed == 814:
        for arm, exp in (("V1", Q.EXPECT_V1), ("A0", Q.EXPECT_A0)):
            got = rows[arm].round(1).tolist()
            print(f"known answer, {arm}:", got, "expected", exp, "->", "REPRODUCED" if got == exp else "NOT REPRODUCED")
