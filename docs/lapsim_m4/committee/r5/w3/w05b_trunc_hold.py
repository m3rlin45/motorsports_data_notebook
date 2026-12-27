"""W3, added after the header (the header's 300 random cuts met a hold before the cut in only 5 to 11 cuts per arm): the same
truncation test with the cut placed inside or after a hold. Seed 814, frozen rules; per arm and rotation, up to 100 check turns
in which the arm applies a hold (numpy seed 815), cut fix c uniform from the first applied fix to the last but two. No score is read."""
import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L

SEED = 814

if __name__ == "__main__":
    pd.set_option("display.width", 250)
    rng = np.random.default_rng(815)
    extra = L.merit.extra()
    score = pd.read_pickle(W.HERE / "out" / "score_814.pkl").set_index("window_id")
    rows = []
    for k in (1, 2, 3):
        _, check = L.h.rotation(L.h.dev(), k)
        turns = check.set_index("window_id")
        sim = L.load(W.Y3 / "sim" / f"{SEED}_r{k}_check.pkl")
        meta = sim["meta"].set_index("window_id")
        xs = L.v1_fit(k, SEED)["xs"]
        rules = Q.load_rules(SEED, k, ["A0", "B", "N0"])
        arms = {"A0x": (rules[("A0", "all")], False, False), "Bx": (rules[("B", "all")], False, True), "N0": (rules[("N0", "all")], True, False)}
        for arm, (rule, hard, ahead) in arms.items():
            prm = rule["point"] if hard else rule["shape_point"]
            ids = score.index[(score.rotation == k) & score["fired_" + arm]].to_numpy()
            for wid in rng.choice(ids, min(100, len(ids)), replace=False):
                m = meta.loc[wid]
                full = {name: sim[name][m.start:m.stop] for name in L.ARRAYS}
                out_full, held_full, _ = W.one_turn(full, m.mu_f, rule["model"], rule["columns"], prm, hard)
                first = int(np.flatnonzero(out_full != full["r"])[0])
                if first > m.samples - 3:
                    continue
                c = int(rng.integers(first, m.samples - 2))
                r = W.truncation(turns.loc[wid, "turn"], xs[m.period], extra.at[wid, "throttle"], full, m.mu_f, c, rule["model"], rule["columns"], prm, hard, ahead)
                rows.append(dict(rotation=k, window_id=wid, c=c, samples=m.samples, arm=arm, d1=r[1][0], same1=r[1][1], d2=r[2][0], same2=r[2][1], d3=r[3][0], same3=r[3][1],
                                 applied_fixes_before_cut=int((out_full[:c + 1] != full["r"][:c + 1]).sum())))
        print("rotation", k, "done", flush=True)
    t = pd.DataFrame(rows)
    t.to_csv(W.HERE / "out" / "trunc_hold_814.csv", index=False)
    out = {}
    for arm, g in t.groupby("arm"):
        out[arm] = {"cuts (all with a hold applied before the cut)": len(g), "applied fixes before the cut, median": float(g.applied_fixes_before_cut.median()),
                    "form 1 failures": int(((g.d1 != 0) | ~g.same1).sum()), "form 1 largest difference": g.d1.max(),
                    "form 2 failures": int(((g.d2 > 1e-6) | ~g.same2).sum()), "form 2 largest difference": g.d2.max(),
                    "form 3: cuts where the output moves by more than 1e-6": int((g.d3 > 1e-6).sum()), "form 3: more than 1 deg/s": int((g.d3 > 1).sum()),
                    "form 3 largest difference, deg/s": g.d3.max(), "form 3: latched state changed": int((~g.same3).sum())}
    print(pd.DataFrame(out).to_string())
