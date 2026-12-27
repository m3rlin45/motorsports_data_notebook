"""W3 step 5: the frozen rules on V1 re-simulated with ratio and front grip changed by 10% (check dates, Y3's saved simulations,
seed 814). Rows per arm, extremes split by gripping and sliding, and the move of the sliding row."""
import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L, S

SEED = 814
PERTURB = ["ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]
ARMS = ["V1", "A0", "A0x", "Bx", "N0", "N0u"]

if __name__ == "__main__":
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    on = S.onsets().iloc[:0]
    rows, ext = {}, {}
    for name in [None] + PERTURB:
        tables = []
        for k in (1, 2, 3):
            suffix = f"_{name}" if name else ""
            sim = L.load(W.Y3 / "sim" / f"{SEED}_r{k}_check{suffix}.pkl")
            rules = Q.load_rules(SEED, k, ["A0", "B", "N0"])
            y3rules = {n: L.load(W.Y3 / "rules" / f"{SEED}_r{k}_{n}.pkl") for n in ("A0", "B")}
            outs = Q.run_arms(sim, rules, y3rules, on, ARMS)
            t = sim["meta"][["window_id", "extreme", "nonfinite"]].copy()
            for arm in ARMS:
                p = L.per_window(sim, outs[arm][0], outs[arm][1])
                t["sse_" + arm] = p.sse.to_numpy(); t["fired_" + arm] = p.fired.to_numpy()
            if name:
                saved = L.v1_fit(k, SEED)["check"].set_index("window_id").loc[t.window_id]
                t["sse_saved"] = saved["sse_" + name].to_numpy(); t["extreme_saved"] = saved["extreme_" + name].to_numpy()
            tables.append(t)
        t = pd.concat(tables, ignore_index=True)
        w = L.merit.windows().set_index("window_id").loc[t.window_id]
        slide = (w.group == "sliding").to_numpy()
        label = name or "as fitted"
        for arm in ARMS:
            pct = L.merit.merit(t.rename(columns={"sse_" + arm: "sse"})).pct
            rows[(label, arm)] = dict(pct[L.ROWS], **{"applied in gripping, %": 100 * t.loc[~slide, "fired_" + arm].mean(), "applied in sliding, %": 100 * t.loc[slide, "fired_" + arm].mean()})
        ext[label] = {"extreme, gripping": int(t.extreme[~slide].sum()), "extreme, sliding": int(t.extreme[slide].sum()), "nonfinite": int(t.nonfinite.sum())}
        if "sse_saved" in t:
            ext[label]["V1 against the saved table, largest relative difference"] = float(np.max(np.abs(t.sse_V1 / t.sse_saved - 1)))
            ext[label]["extremes equal to the saved table"] = bool((t.extreme == t.extreme_saved).all())
    out = pd.DataFrame(rows).T
    print("== T8. Rows with V1's ratio or front grip changed by 10% (rules unchanged), percent of turn rate")
    print(out.round(2).to_string())
    print("\nsimulated |sideways speed| > forward speed (turns), V1's simulation (the hold does not change the simulated state):")
    print(pd.DataFrame(ext).T.to_string())
    print("\nmove of the sliding row against the run as fitted (a move above 3 is a fit on a cliff):")
    for arm in ARMS:
        base = out.loc[("as fitted", arm), "sliding"]
        moves = {name: round(float(out.loc[(name, arm), "sliding"] - base), 2) for name in PERTURB}
        print(arm, moves, "-> CLIFF" if max(abs(v) for v in moves.values()) > 3 else "-> no cliff")
    print("\nsliding row, arm minus V1 at the same perturbation:")
    print(pd.DataFrame({arm: {label: round(float(out.loc[(label, arm), "sliding"] - out.loc[(label, "V1"), "sliding"]), 2) for label in ["as fitted"] + PERTURB} for arm in ARMS[1:]}).to_string())
    out.to_csv(W.HERE / "out" / "sens_814.csv")
