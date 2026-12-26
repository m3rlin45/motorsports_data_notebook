"""W2 step 6: the truncation test on check dates (slate ruling 9), seed 814, with the fitted numbers of each rotation.
102 check turns (per rotation 14 flagged, 10 unflagged direction changes, 10 others, drawn with seed 814), 3 cut fixes each.
Usage: s06_trunc.py 814"""
import sys

import numpy as np

import w2lib as W
import w2score as Q

L = W.L

if __name__ == "__main__":
    seed = int(sys.argv[1])
    rng = np.random.default_rng(814)
    total = None
    for k in (1, 2, 3):
        fr = W.load_frame(seed, k, "check")
        _, check = L.h.rotation(L.h.dev(), k)
        turns = {r.window_id: r.turn for r in check.itertuples()}
        w = L.merit.windows().set_index("window_id").loc[fr.meta.window_id]
        dc = (w.kind == "direction change").to_numpy()
        picks = np.concatenate([rng.choice(np.flatnonzero(~fr.grip), 14, replace=False), rng.choice(np.flatnonzero(fr.grip & dc), 10, replace=False),
                                rng.choice(np.flatnonzero(fr.grip & ~dc), 10, replace=False)])
        rules = {arm: Q.load_rule(seed, k, arm)["point"] for arm in Q.RULES}
        res = W.truncation(fr, turns, L.v1_fit(k, seed)["xs"], rules, picks, 3, rng, tol=0.02)
        print(f"rotation {k}: numbers {rules}"); print("  ", res)
        if total is None:
            total = res
        else:
            for key, v in res.items():
                if isinstance(v, dict):
                    for a in v:
                        total[key][a] = max(total[key][a], v[a]) if key == "out_max" else total[key][a] + v[a]
                else:
                    total[key] = max(total[key], v) if key == "v1_max" else total[key] + v
    print("\n== T10. Truncation test, all rotations")
    print("cuts:", total["cuts"])
    print("(a) Y3's saved V1 arrays cut after the fix, rules recomputed; cuts where output or state differs at any fix up to the cut:", total["a_fail"])
    print("(b) inputs cut after the fix and V1 re-simulated; compared up to the fix before the cut:")
    print("    largest difference of V1's yaw, deg/s:", round(total["v1_max"], 5), "| cuts above 0.02:", total["b_v1"])
    print("    cuts where a rule's state differs:", total["b_state"], "| cuts where a rule's output differs by more than 0.02 deg/s:", total["b_out"], "| largest:", {a: round(v, 5) for a, v in total["out_max"].items()})
    print("    cuts with the rule active before the cut:", total["active_before_cut"])
