"""W3 step 4: the truncation test of the header (section 5) on check turns, seed 814, with the frozen rules. No score is read.
300 draws (100 per rotation, numpy seed 814) of a check turn and a cut fix c; arms A0x, Bx, N0."""
import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L

SEED = 814

if __name__ == "__main__":
    pd.set_option("display.width", 250)
    rng = np.random.default_rng(814)
    extra = L.merit.extra()
    res, rows = {}, []
    for k in (1, 2, 3):
        _, check = L.h.rotation(L.h.dev(), k)
        turns = check.set_index("window_id")
        sim = L.load(W.Y3 / "sim" / f"{SEED}_r{k}_check.pkl")
        meta = sim["meta"]
        xs = L.v1_fit(k, SEED)["xs"]
        rules = Q.load_rules(SEED, k, ["A0", "B", "N0"])
        arms = {"A0x": (rules[("A0", "all")], False, False), "Bx": (rules[("B", "all")], False, True), "N0": (rules[("N0", "all")], True, False)}
        draws = 0
        while draws < 100:
            m = meta.iloc[int(rng.integers(len(meta)))]
            if m.samples < 10:
                continue
            c = int(rng.integers(5, m.samples - 2))
            draws += 1
            turn = turns.loc[m.window_id, "turn"]
            full = {name: sim[name][m.start:m.stop] for name in L.ARRAYS}
            for arm, (rule, hard, ahead) in arms.items():
                prm = rule["point"] if hard else rule["shape_point"]
                if not np.isfinite(prm[0]):
                    continue
                r = W.truncation(turn, xs[m.period], extra.at[m.window_id, "throttle"], full, m.mu_f, c, rule["model"], rule["columns"], prm, hard, ahead)
                out_full, held_full, _ = W.one_turn(full, m.mu_f, rule["model"], rule["columns"], prm, hard)
                rows.append(dict(rotation=k, window_id=m.window_id, c=c, samples=m.samples, arm=arm, d1=r[1][0], same1=r[1][1], d2=r[2][0], same2=r[2][1], d3=r[3][0], same3=r[3][1],
                                 state2=r["state2"], state3=r["state3"], hold_before_cut=bool(held_full[:c + 1].any()), changed_before_cut=bool((out_full[:c + 1] != full["r"][:c + 1]).any())))
        print("rotation", k, "done", flush=True)
    t = pd.DataFrame(rows)
    t.to_csv(W.HERE / "out" / "trunc_814.csv", index=False)
    out = {}
    for arm, g in t.groupby("arm"):
        out[arm] = {"cuts": len(g), "cuts with a hold applied before the cut": int(g.changed_before_cut.sum()),
                    "form 1 failures (not exactly equal, or latched state changed)": int(((g.d1 != 0) | ~g.same1).sum()), "form 1 largest difference": g.d1.max(),
                    "form 2 failures (above 1e-6 deg/s, or latched state changed)": int(((g.d2 > 1e-6) | ~g.same2).sum()), "form 2 largest difference": g.d2.max(),
                    "form 2: V1's state up to the cut, largest difference": g.state2.max(),
                    "form 3: cuts where the output moves by more than 1e-6": int((g.d3 > 1e-6).sum()), "form 3 largest difference, deg/s": g.d3.max(),
                    "form 3 median difference, deg/s": g.d3.median(), "form 3: latched state changed": int((~g.same3).sum()),
                    "form 3: V1's state up to the cut, largest difference": g.state3.max()}
    print(pd.DataFrame(out).to_string())
    print("verdict:", {arm: ("PASS" if v["form 1 failures (not exactly equal, or latched state changed)"] == 0 and v["form 2 failures (above 1e-6 deg/s, or latched state changed)"] == 0 else "FAIL") for arm, v in out.items()})
