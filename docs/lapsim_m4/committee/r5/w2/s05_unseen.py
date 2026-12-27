"""W2 step 5: the circuit-unseen run (slate ruling 9), seed 814. For each rotation and each circuit of its check dates, the
fitted numbers come from the rotation's fit dates at the other circuits (step 2), and are applied to the check turns at that
circuit. V1's own fits are unchanged. Usage: s05_unseen.py 814"""
import sys

import numpy as np
import pandas as pd

import w2lib as W
import w2score as Q

L = W.L

if __name__ == "__main__":
    seed = int(sys.argv[1])
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    parts, used = [], []
    for k in (1, 2, 3):
        fr = W.load_frame(seed, k, "check")
        t = W.per_window(fr, fr.r, np.zeros(len(fr.r), np.int8))[["window_id", "date", "sse"]].rename(columns={"sse": "sse_V1"})
        t["circuit"], t["grip"], t["rotation"] = fr.circuit, fr.grip, k
        for arm in Q.RULES:
            rule = Q.load_rule(seed, k, arm)
            out, state = fr.apply(arm, rule["point"])
            p = W.per_window(fr, out, state)
            t["sse_" + arm], t["fired_" + arm] = p.sse.to_numpy(), p.fired.to_numpy()
            sse_u, fired_u = t.sse_V1.to_numpy().copy(), np.zeros(len(t), bool)
            for c in sorted(set(fr.circuit)):
                u = rule["unseen"][c]
                out, state = fr.apply(arm, u["point"])
                p = W.per_window(fr, out, state)
                here = fr.circuit == c
                sse_u[here], fired_u[here] = p.sse.to_numpy()[here], p.fired.to_numpy()[here]
                used.append(dict(rotation=k, arm=arm, circuit=c, check_turns=int(here.sum()), fit_dates_left=u["fit_dates"], main=rule["point"], unseen=u["point"]))
            t["sse_" + arm + "u"], t["fired_" + arm + "u"] = sse_u, fired_u
        parts.append(t)
    t = pd.concat(parts, ignore_index=True)
    t.to_pickle(W.HERE / "out" / f"unseen_{seed}.pkl")
    print("== T9. Circuit unseen: fitted numbers"); print(pd.DataFrame(used).to_string(index=False))
    arms = ["V1"] + [a + s for a in Q.RULES for s in ("", "u")]
    cols = ["sse_" + a for a in arms]
    bs = L.bootstrap(t, cols)
    bs["level"] = [f"{r.level:.2f}" for r in bs.itertuples()]
    bs["minus V1 (95%)"] = [f"{r['diff']:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" for _, r in bs.iterrows()]
    print("\nrows (u: numbers fitted without the circuit)"); print(bs.pivot(index="row", columns="arm", values="level").loc[L.ROWS + L.EXTRA_ROWS, arms].to_string())
    print(bs.pivot(index="row", columns="arm", values="minus V1 (95%)").loc[L.ROWS + L.EXTRA_ROWS, arms[1:]].to_string())
    for arm in Q.RULES:
        g = L.bootstrap(t, ["sse_" + arm, "sse_" + arm + "u"], base="sse_" + arm)
        g = g[g.arm == arm + "u"].set_index("row").loc[["all", "gripping", "sliding", "runs 0.3 s or more", "direction change, unflagged"]]
        print(f"{arm} unseen minus {arm}:", "; ".join(f"{r.Index} {r.diff:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" for r in g.itertuples()))
    rows = []
    for arm in arms[1:]:
        for c in ["all"] + sorted(t.circuit.unique()):
            sel = np.ones(len(t), bool) if c == "all" else (t.circuit == c).to_numpy()
            sub = t[sel]
            m = lambda col: float(L.merit.merit(sub, col).pct["sliding"])  # noqa: E731
            rows.append(dict(arm=arm, circuit=c, turns=int(sel.sum()), dates=sub.date.nunique(), sliding_V1=m("sse_V1"), sliding=m("sse_" + arm),
                             all_V1=float(L.merit.merit(sub, "sse_V1").pct["all"]), all=float(L.merit.merit(sub, "sse_" + arm).pct["all"]),
                             active_gripping_pct=100 * sub.loc[sub.grip, "fired_" + arm].mean(), active_flagged_pct=100 * sub.loc[~sub.grip, "fired_" + arm].mean()))
    print("\nby circuit of the check dates"); print(pd.DataFrame(rows).round(2).to_string(index=False))
