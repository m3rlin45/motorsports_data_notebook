"""W2 step 7: seeds side by side, each author's prediction and kill, and the mean over seeds of the paired differences against
A0 with a bootstrap over dates (the same resampled dates for every seed). Usage: s07_summary.py 814 [815 816]"""
import sys

import numpy as np
import pandas as pd

import w2lib as W
import w2score as Q

L = W.L
KEY = ["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding", "runs 0.3 s or more", "runs 0.12 to 0.3 s", "direction change, unflagged"]

if __name__ == "__main__":
    seeds = [int(a) for a in sys.argv[1:]]
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    tables = {s: pd.read_pickle(W.HERE / "out" / f"score_{s}.pkl") for s in seeds}
    Q.RULES[:] = [a for a in Q.RULES if all("sse_" + a in t for t in tables.values())]   # an arm killed on seed 814 has no other seeds
    arms = ["V1", "A0"] + Q.RULES
    cols = ["sse_" + a for a in arms]
    w = L.merit.windows().set_index("window_id").loc[tables[seeds[0]].window_id]
    slide = (w.group == "sliding").to_numpy()
    sums = {s: L.date_sums(tables[s], cols)[1] for s in seeds}
    level = {s: pd.DataFrame({row: L.pct_of(a) for row, a in sums[s].items()}, index=arms).T for s in seeds}
    rows = []
    for s in seeds:
        t = tables[s]
        for arm in arms:
            r = dict(seed=s, arm=arm, **{k: level[s].loc[k, arm] for k in KEY})
            if arm != "V1":
                r["active in gripping turns, %"] = 100 * t.loc[~slide, "fired_" + arm].mean()
                for k in (1, 2, 3):
                    r[f"rotation {k}, %"] = 100 * t.loc[~slide & (t.rotation == k).to_numpy(), "fired_" + arm].mean()
                r["active in flagged turns, %"] = 100 * t.loc[slide, "fired_" + arm].mean()
            rows.append(r)
    out = pd.DataFrame(rows)
    out.to_csv(W.HERE / "out" / "summary_by_seed.csv", index=False)
    print("== T8. Rows by seed (merit's figure), and the share of turns in which each rule is active")
    print(out.round(2).to_string(index=False))
    rng = np.random.default_rng(814)
    nd = len(next(iter(sums[seeds[0]].values())))
    draws = rng.multinomial(nd, np.full(nd, 1 / nd), size=2000).astype(float)
    print("\n== Mean over seeds", seeds, "of the paired differences (95% over dates, the same resampled dates for every seed)")
    res = []
    for base in ("V1", "A0"):
        b = arms.index(base)
        for arm in arms:
            if arm == base:
                continue
            q = arms.index(arm)
            for row in KEY:
                point = np.mean([L.pct_of(sums[s][row])[q] - L.pct_of(sums[s][row])[b] for s in seeds])
                boot = np.mean([[(lambda v: v[q] - v[b])(L.pct_of(sums[s][row], c)) for c in draws] for s in seeds], axis=0)
                lo, hi = np.nanpercentile(boot, [2.5, 97.5])
                res.append(dict(base=base, arm=arm, row=row, diff=point, lo=lo, hi=hi, by_seed=" / ".join(f"{L.pct_of(sums[s][row])[q] - L.pct_of(sums[s][row])[b]:+.2f}" for s in seeds)))
    res = pd.DataFrame(res)
    res.to_csv(W.HERE / "out" / "summary_seed_mean.csv", index=False)
    res["text"] = [f"{r['diff']:+.2f} ({r.lo:+.2f} to {r.hi:+.2f}) [{r.by_seed}]" for _, r in res.iterrows()]
    for base in ("V1", "A0"):
        print(f"minus {base}:"); print(res[res.base == base].pivot(index="row", columns="arm", values="text").loc[KEY].to_string())

    def d(arm, row, base="V1", seed=None):
        r = res[(res.arm == arm) & (res.row == row) & (res.base == base)].iloc[0]
        return r["diff"] if seed is None else level[seed].loc[row, arm] - level[seed].loc[row, base]

    act = {arm: {s: 100 * tables[s].loc[~slide, "fired_" + arm].mean() for s in seeds} for arm in Q.RULES}
    print("\n== Kills and predictions as fixed in the header")
    if len(seeds) == 3 and "RN" in Q.RULES:
        gain = -d("RN", "sliding", "A0")
        g, dc, a = d("RN", "gripping"), d("RN", "direction change, unflagged"), float(np.mean(list(act["RN"].values())))
        print(f"RN, numerics: mean over seeds of A0 minus RN on the sliding row {gain:+.2f}; active in gripping turns {a:.2f}% (by seed {[round(v, 2) for v in act['RN'].values()]});"
              f" gripping minus V1 {g:+.3f}; unflagged direction changes minus V1 {dc:+.3f}")
        common = (a > 2.0, g > 0.1, dc > 0.2)
        print("   kill, text matching hashes.sha256 (gain over A0 under 3.0 | active > 2% | gripping worse by 0.1 | unflagged direction changes worse by 0.2):",
              (gain < 3.0,) + common, "->", "FIRED" if (gain < 3.0 or any(common)) else "not fired")
        print("   kill, text on disk (worse than A0 by more than 0.5 | the same three):", (gain < -0.5,) + common, "->", "FIRED" if (gain < -0.5 or any(common)) else "not fired",
              "| a place in round 6 (beats A0 by 1.5 or more):", bool(gain >= 1.5))
    s0 = seeds[0]
    for arm in Q.RULES:
        print(f"{arm}, seed {s0}, minus V1:", {row: round(float(d(arm, row, seed=s0)), 2) for row in KEY}, f"| active in gripping turns {act[arm][s0]:.2f}%")
    if "RP" in Q.RULES:
        sl, g, dc = d("RP", "sliding", seed=s0), d("RP", "gripping", seed=s0), d("RP", "direction change, unflagged", seed=s0)
        print("RP, physics's kill on seed", s0, "(sliding difference not below -2.0 | gripping worse by more than 0.1 | unflagged direction changes worse by more than 0.5):",
              (sl >= -2.0, g > 0.1, dc > 0.5), "->", "FIRED" if (sl >= -2.0 or g > 0.1 or dc > 0.5) else "not fired")
