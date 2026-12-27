"""X3: the ratio profile as means over the three rotations, relative to each law's free fit."""
import pickle

import pandas as pd

from x3lib import OUT

pd.set_option("display.width", 250)
P = pickle.load(open(OUT / "summary.pkl", "rb"))["profile"]
for law, ref in (("shipped", "control"), ("half", "A0")):
    rows = []
    for k in (1, 2, 3):
        s = P[(P.law == law) & (P.rot == k)].set_index("point")
        for point in s.index:
            r = s.loc[point]
            rows.append(dict(point=point, ratio=r.ratio, loss_pct=100 * (r.loss / s.loss[ref] - 1), mid_pct=100 * (r.mid / s.mid[ref] - 1), gentle=r["chk gentle"], medium=r["chk medium"],
                             near=r["chk near limit"], direction=r["chk direction change"], bias_gentle=r.bias_gentle, bias_near=r.bias_near, KA=r.KA, KB=r.KB, KC=r.KC,
                             fgA=r.fgA, fgB=r.fgB, fgC=r.fgC, ext_fg11=r.ext_fit_fg11 + r.ext_chk_fg11, ext=r.ext_fit + r.ext_chk))
    t = pd.DataFrame(rows)
    order = [ref, "13.0", "14.0", "15.0", "15.5", "16.0", "16.5", "17.0", "18.0"]
    print(law)
    print(t.groupby("point").mean().loc[order].round(3).to_string())
