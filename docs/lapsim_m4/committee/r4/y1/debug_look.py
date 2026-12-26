"""Y1 debugging (200 turns of rotation 1's fit frame): how the alignment shift and the overlap behave. Inputs only."""
import numpy as np, pandas as pd
import y1lib as L
pd.set_option("display.width", 250)
p = pd.read_pickle(L.OUT / "pairs.pkl")
for name, q in (("same date", p[p.same_date]), ("other date", p[~p.same_date])):
    for lo, hi in ((0, .1), (.1, .15), (.15, .2)):
        g = q[(q.dsteer > lo) & (q.dsteer <= hi)]
        if len(g):
            print(name, f"dsteer {lo}-{hi}: pairs {len(g)} | delta quantiles", np.quantile(g.delta, [.05, .25, .5, .75, .95]), "| at an end", round(float((g.delta.abs() >= 6).mean()), 2),
                  "| dsteer without shift median", round(float(g.dsteer0.median()), 3), "| share_ov quartiles", np.quantile(g.share_ov, [.25, .5, .75]).round(2), "| dspeed median", round(float(g.dspeed.median()), 3))
big = p[p.share_ov >= 0.6]
print("pairs with overlap of 60% or more:", len(big), "of", len(p), "| within 15% steering:", int((big.dsteer <= .15).sum()), "of", int((p.dsteer <= .15).sum()))
print("delta by same session:", p.groupby(["same_date", "same_sid"]).delta.describe().round(2).to_string())
