"""X3: extremes with front grip +10% by speed-drop bin, summed over the three rotations, for the selected fits."""
import pandas as pd

from x3lib import OUT

for name in ("control", "A0", "c", "d_shipped", "d_half", "b_shipped_15.5", "b_half_15.5"):
    for frame in ("fit", "check"):
        t = pd.concat([pd.read_pickle(OUT / "tables" / f"r{k}_{name}_{frame}.pkl") for k in (1, 2, 3)])
        bins = pd.cut(t.speed_drop, [-1, 10, 15, 20, 1e9], labels=["0-10", "10-15", "15-20", "over 20"])
        g = t.groupby(bins, observed=False)["extreme_front_grip_1.1"].agg(["sum", "size"])
        kinds = t[t["extreme_front_grip_1.1"]].groupby("kind").size().to_dict()
        print(name, frame, {b: f"{int(r['sum'])}/{int(r['size'])}" for b, r in g.iterrows()}, "braking share", round(float(t[t["extreme_front_grip_1.1"]].braking.mean()), 2) if t["extreme_front_grip_1.1"].any() else "-", kinds)
