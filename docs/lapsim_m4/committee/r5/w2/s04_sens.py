"""W2 step 4: V1's ratio and front grip changed by 10%, rules unchanged (seed 814; Y3's saved simulations of the changes).
Usage: s04_sens.py 814"""
import sys

import numpy as np
import pandas as pd

import w2lib as W
import w2score as Q

L = W.L
NAMES = [None, "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]

if __name__ == "__main__":
    seed = int(sys.argv[1])
    pd.set_option("display.width", 250)
    rows = []
    for name in NAMES:
        parts, ext = [], []
        for k in (1, 2, 3):
            fr = W.load_frame(seed, k, "check", name)
            t = W.per_window(fr, fr.r, np.zeros(len(fr.r), np.int8))[["window_id", "sse"]].rename(columns={"sse": "sse_V1"})
            for arm in Q.RULES:
                out, state = fr.apply(arm, Q.load_rule(seed, k, arm)["point"])
                p = W.per_window(fr, out, state)
                t["sse_" + arm], t["fired_" + arm] = p.sse.to_numpy(), p.fired.to_numpy()
            t["grip"] = fr.grip
            t["extreme"] = fr.meta.extreme.to_numpy()
            parts.append(t)
        t = pd.concat(parts, ignore_index=True)
        for arm in ["V1"] + Q.RULES:
            m = L.merit.merit(t, "sse_" + arm).pct
            rows.append(dict(change=name or "as fitted", arm=arm, all=m["all"], gripping=m["gripping"], sliding=m["sliding"],
                             active_gripping_pct=np.nan if arm == "V1" else 100 * t.loc[t.grip, "fired_" + arm].mean(),
                             active_flagged_pct=np.nan if arm == "V1" else 100 * t.loc[~t.grip, "fired_" + arm].mean(),
                             extreme_gripping=int(t.loc[t.grip, "extreme"].sum()), extreme_sliding=int(t.loc[~t.grip, "extreme"].sum())))
    out = pd.DataFrame(rows)
    print("== T7. V1's ratio and front grip changed by 10%, rules unchanged (simulated |sideways speed| > forward speed: turns, V1's state)")
    print(out.round(2).to_string(index=False))
    base = out[out.change == "as fitted"].set_index("arm")
    for arm in Q.RULES:
        sub = out[(out.arm == arm) & (out.change != "as fitted")]
        move = (sub.sliding - base.loc[arm, "sliding"]).abs().max()
        print(f"{arm}: largest move of the sliding row {move:.2f} ->", "more than 3: a fit on a cliff by the brief's rule" if move > 3 else "under 3")
    out.to_csv(W.HERE / "out" / f"sens_{seed}.csv", index=False)
