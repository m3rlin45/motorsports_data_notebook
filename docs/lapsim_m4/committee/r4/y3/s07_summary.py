"""Y3: rows of A0 and A1 by seed from the saved score tables, the kill test by seed, and the loosest grid point of the
fit-date selection beside the chosen one (out-of-fold, fit dates). Reads out/score_<seed>.pkl and the rule files."""
import numpy as np
import pandas as pd

import y3lib as L

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
w = L.merit.windows().set_index("window_id")
rows = []
for seed in (814, 815, 816):
    t = pd.read_pickle(L.HERE / "out" / f"score_{seed}.pkl")
    slide = (w.loc[t.window_id, "group"] == "sliding").to_numpy()
    bs = pd.read_csv(L.HERE / "out" / f"score_{seed}_bootstrap.csv").set_index(["arm", "row"])
    for arm in ("V1", "A0", "A1", "B", "C"):
        if "sse_" + arm not in t:
            continue
        f = L.figure(t.rename(columns={"sse_" + arm: "sse"})).pct
        fire = 100 * t.loc[~slide, "fired_" + arm].mean()
        d = bs.loc[(arm, "sliding")]
        rows.append(dict(seed=seed, arm=arm, **{k: round(float(f[k]), 2) for k in L.ROWS + L.EXTRA_ROWS[:2]}, fires_gripping_pct=round(fire, 2),
                         fires_gripping=int(t.loc[~slide, "fired_" + arm].sum()), hit=int(t.get("hit_" + arm, pd.Series(False, index=t.index)).fillna(False).sum()),
                         sliding_minus_V1=f"{d['diff']:+.2f} ({d.dlo:+.2f} to {d.dhi:+.2f})",
                         kill="" if arm not in ("A0", "A1") else ("KILL" if (f["sliding"] > 37 or f["gripping"] > 12.6 or fire > 2) else "no kill")))
out = pd.DataFrame(rows)
print("== T8. Rows by seed (V1's saved fits of that seed; learner seed the same)")
print(out.to_string(index=False))
out.to_csv(L.HERE / "out" / "summary_by_seed.csv", index=False)
print("\nmean over seeds:")
print(out[out.arm.isin(["V1", "A0", "A1"])].groupby("arm")[L.ROWS + L.EXTRA_ROWS[:2] + ["fires_gripping_pct"]].mean().round(2).to_string())

print("\n== Fit dates, out of fold (not a check-date score): the chosen point and the loosest grid point (0.5, 0.3, 1), seed 814")
rec = []
for k in (1, 2, 3):
    for arm in ("A0", "A1", "B"):
        rule = L.load(L.HERE / "rules" / f"814_r{k}_{arm}.pkl")
        sel = rule["selection"]
        for label, point in (("chosen", rule["point"]), ("loosest", (0.5, 0.3, 1))):
            r = sel[(sel.th_on == point[0]) & (sel.th_off == point[1]) & (sel.n_on == point[2])].iloc[0]
            rec.append(dict(rotation=k, arm=arm, point=label, th_on=point[0], th_off=point[1], n_on=point[2], V1_all=rule["base"]["all"], V1_sliding=rule["base"]["sliding"],
                            V1_gripping=rule["base"]["gripping"], all=r["all"], sliding=r.sliding, gripping=r.gripping, fires_gripping_pct=r.fire_grip, fires_sliding_pct=r.fire_slide))
print(pd.DataFrame(rec).round(2).to_string(index=False))
