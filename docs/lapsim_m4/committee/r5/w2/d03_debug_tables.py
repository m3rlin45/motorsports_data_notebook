"""W2 debugging before the header: the sweep tables on the 200 debug turns (rotation 1's fit frame), to see that each
family is not degenerate. 80 of the 200 turns are flagged and 60 are unflagged direction changes, so rates do not transfer."""
import numpy as np
import pandas as pd
import w2lib as W
L = W.L
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
fr = W.Frame(L.load(W.Y3 / "sim" / "debug.pkl"))
w = L.merit.windows().set_index("window_id").loc[fr.meta.window_id]
dc = (w.kind == "direction change").to_numpy()
print("gripping turns", int(fr.grip.sum()), "of which direction change", int((fr.grip & dc).sum()), "| flagged", int((~fr.grip).sum()))
for arm in ("R0", "RP", "RN"):
    pts = W.points(arm)
    dsse, fired = fr.sweep(arm, pts)
    sel = W.select(fr, arm, pts, dsse, fired)
    t = sel["table"]
    a, turns = fr.date_sums()
    slide = np.array([W.pct(a[:, 0, 0] - a[:, 0, 1], a[:, 1, 0] - a[:, 1, 1], a[:, 2, 0] - a[:, 2, 1] + d[:, 0] - d[:, 1]) for d in dsse])
    t["sliding"] = slide
    print(f"\n== {arm}: base all {sel['base_all']:.2f} gripping {sel['base_grip']:.2f} sliding {W.pct(a[:, 0, 0] - a[:, 0, 1], a[:, 1, 0] - a[:, 1, 1], a[:, 2, 0] - a[:, 2, 1]):.2f}")
    if arm == "R0":
        print(t.round(2).to_string())
    else:
        print("lowest all-turns figure, any firing rate:"); print(t.sort_values("all").head(8).round(2).to_string())
        print("lowest among points active in at most 5% of gripping turns:"); print(t[t.fire_grip <= 5].sort_values("all").head(8).round(2).to_string())
        print("share of points below base:", round(float((t["all"] < sel["base_all"]).mean()), 3))
        for name in W.GRIDS[arm]:
            print("  best all by", name, t.groupby(name)["all"].min().round(2).to_dict())
