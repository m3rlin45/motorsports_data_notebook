"""Y3 step 5: the frozen rules on V1 re-simulated with ratio and front grip changed by 10% (check dates). Usage: s05_sens.py SEED [--debug]
Rows for V1, A0 and A1, extremes split by gripping and sliding, and the move of the sliding row against the nominal run."""
import sys

import numpy as np
import pandas as pd

import y3lib as L
import y3score as S
from s01_sim import PERTURB

if __name__ == "__main__":
    seed = int(sys.argv[1])
    debug = "--debug" in sys.argv
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    on = S.onsets().iloc[:0]
    arms = ["A0", "A1"]
    rows, ext = {}, {}
    for name in [None] + list(PERTURB):
        tables = []
        for k in ((1,) if debug else (1, 2, 3)):
            suffix = f"_{name}" if name else ""
            sim = L.load(L.HERE / "sim" / (f"debug{suffix}.pkl" if debug else f"{seed}_r{k}_check{suffix}.pkl"))
            rules = {arm: L.load(L.HERE / "rules" / (f"debug_{arm}.pkl" if debug else f"{seed}_r{k}_{arm}.pkl")) for arm in arms}
            outs = S.run_arms(sim, rules, on)
            t = sim["meta"][["window_id", "extreme", "nonfinite"]].copy()
            for arm in ["V1"] + arms:
                p = L.per_window(sim, *outs[arm])
                t["sse_" + arm] = p.sse.to_numpy(); t["fired_" + arm] = p.fired.to_numpy()
            if name and not debug:
                saved = L.v1_fit(k, seed)["check"].set_index("window_id").loc[t.window_id]
                t["sse_saved"] = saved["sse_" + name].to_numpy(); t["extreme_saved"] = saved["extreme_" + name].to_numpy()
            tables.append(t)
        t = pd.concat(tables, ignore_index=True)
        w = L.merit.windows().set_index("window_id").loc[t.window_id]
        slide = (w.group == "sliding").to_numpy()
        label = name or "as fitted"
        for arm in ["V1"] + arms:
            pct = L.merit.merit(t.rename(columns={"sse_" + arm: "sse"})).pct
            rows[(label, arm)] = dict(pct[L.ROWS], **{"fires in gripping, %": 100 * t.loc[~slide, "fired_" + arm].mean(), "fires in sliding, %": 100 * t.loc[slide, "fired_" + arm].mean()})
        ext[label] = {"extreme, gripping": int(t.extreme[~slide].sum()), "extreme, sliding": int(t.extreme[slide].sum()), "nonfinite": int(t.nonfinite.sum())}
        if "sse_saved" in t:
            ext[label]["V1 against the saved table, largest relative difference"] = float(np.max(np.abs(t.sse_V1 / t.sse_saved - 1)))
            ext[label]["extremes equal to the saved table"] = bool((t.extreme == t.extreme_saved).all())
    out = pd.DataFrame(rows).T
    print("== T7. Rows with V1's ratio or front grip changed by 10% (rule unchanged), percent of turn rate")
    print(out.round(2).to_string())
    print("\nsimulated |sideways speed| > forward speed (turns), V1's simulation (the rule does not change the simulated state):")
    print(pd.DataFrame(ext).T.to_string())
    print("\nmove of the sliding row against the run as fitted (a move above 3 is a fit on a cliff):")
    for arm in ["V1"] + arms:
        base = out.loc[("as fitted", arm), "sliding"]
        moves = {name: round(float(out.loc[(name, arm), "sliding"] - base), 2) for name in PERTURB}
        print(arm, moves, "-> CLIFF" if max(abs(v) for v in moves.values()) > 3 else "-> no cliff")
    out.to_csv(L.HERE / "out" / f"{'debug_' if debug else ''}sens_{seed}.csv")
