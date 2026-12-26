"""m4-physics, round 4. Sensitivity, not a candidate and not a fit: V1's saved values re-simulated on the development
check dates with only the rear grip changed. Question: is it the rear grip of 2.0 that stops the model following a slide,
and what happens to the other turns when it is lowered? Writes reargrip.pkl (derived)."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
COMMITTEE = HERE.parent.parent
sys.path.insert(0, str(COMMITTEE / "data"))
GRIPS = (2.0, 1.6, 1.4, 1.25, 1.15, 1.05)


def one(k):
    import candidate as c
    import harness as h

    e = pd.read_pickle(COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    _, check = h.rotation(h.dev(), k)
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        turn = case.turn
        for grip in GRIPS:
            x6 = np.asarray(e["xs"][case.period], dtype=float).copy(); x6[2] = grip
            out = h.run(case, x6, c.A)
            ok = bool(np.isfinite(out[:, :3]).all())
            if ok:
                pred = np.rad2deg(np.interp(turn.t, case.grid, out[:, 2])); err = pred - turn.yaw
                beta = np.degrees(np.arctan2(np.abs(out[:, 1]), np.maximum(np.abs(out[:, 0]), 1e-6)))
                rows.append(dict(window_id=r.window_id, grip=grip, ok=True, sse=float(err @ err), extreme=bool((np.abs(out[:, 1]) > np.abs(out[:, 0])).any()), beta=float(beta.max()),
                                 pred=pred.astype(np.float32) if grip in (2.0, 1.25, 1.15, 1.05) else None))
            else:
                rows.append(dict(window_id=r.window_id, grip=grip, ok=False, sse=np.nan, extreme=True, beta=np.nan, pred=None))
    return pd.DataFrame(rows)


if __name__ == "__main__":
    import merit
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        t = pd.concat(list(pool.map(one, (1, 2, 3))), ignore_index=True)
    t.to_pickle(HERE / "reargrip.pkl")
    w = merit.windows().set_index("window_id")
    t = t.join(w[["group", "kind", "samples", "yaw2"]], on="window_id")
    on = pd.read_pickle(HERE / "onsets.pkl").set_index("window_id")
    base = t[t.grip == 2.0].set_index("window_id").sse
    rows, more = {}, {}
    for grip, x in t.groupby("grip", sort=False):
        bad = ~x.ok
        x = x.assign(v=np.where(bad, 4 * x.yaw2, x.sse))      # a nonfinite turn is charged four times its measured yaw energy
        rows[grip] = merit.merit(x, "v").pct
        g, s = x[x.group == "gripping"], x[x.group == "sliding"]
        rel = x.set_index("window_id").v / base
        more[grip] = {"nonfinite": int(bad.sum()), "extreme gripping": int(g.extreme.sum()), "extreme sliding": int(s.extreme.sum()),
                      "sideslip > 5 deg: gripping %": round(100 * (g.beta > 5).mean(), 1), "sliding %": round(100 * (s.beta > 5).mean(), 1), "sliding, swing > 8 deg %": round(100 * (x.set_index("window_id").beta[on.index[on.swing > 8]] > 5).mean(), 1),
                      "sliding turns better by 20%": int((rel[s.window_id] < 0.8).sum()), "sliding worse by 20%": int((rel[s.window_id] > 1.25).sum()),
                      "gripping better by 20%": int((rel[g.window_id] < 0.8).sum()), "gripping worse by 20%": int((rel[g.window_id] > 1.25).sum()),
                      "gripping worse by x4": int((rel[g.window_id] > 4).sum())}
    print(pd.DataFrame(rows).T.round(1).to_string()); print(pd.DataFrame(more).T.to_string())
    # the best a per-turn choice between 2.0 and a low grip could do (oracle: picks by the measured error)
    for grip in (1.25, 1.15, 1.05):
        lowv = t[t.grip == grip].set_index("window_id"); hi = t[t.grip == 2.0].set_index("window_id")
        v = np.minimum(hi.sse, lowv.sse.fillna(np.inf))
        print(f"oracle choice per turn between 2.0 and {grip}:", merit.merit(hi.assign(v=v).reset_index(), "v").pct.round(1).to_dict())
        v2 = np.where(hi.group == "sliding", lowv.sse.fillna(4 * hi.yaw2), hi.sse)
        print(f"   {grip} on flagged turns only (oracle on the flag):", merit.merit(hi.assign(v=v2).reset_index(), "v").pct.round(1).to_dict())
