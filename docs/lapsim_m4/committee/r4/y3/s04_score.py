"""Y3 steps 2 and 4: score on the check dates of the three rotations. Usage: s04_score.py SEED [--oracle-only] [--debug]
--oracle-only: V1's row and the oracle (known answers) without any rule. --debug: plumbing on the 200 debug turns."""
import sys

import numpy as np
import pandas as pd

import y3lib as L
import y3score as S

EXPECT_V1 = [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]
EXPECT_C = {"C": {"sliding": 26.8, "direction change": 18.4, "all": 14.5}, "Cpk": {"sliding": 29.5, "direction change": 19.7, "all": 15.1}}

if __name__ == "__main__":
    seed = int(sys.argv[1])
    debug, oracle_only = "--debug" in sys.argv, "--oracle-only" in sys.argv
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_colwidth", 60)
    on = S.onsets()
    arms = [] if oracle_only else next((a.split("=")[1].split(",") for a in sys.argv if a.startswith("--arms=")), ["A0", "A1", "B"])
    tables, points = [], []
    for k in ((1,) if debug else (1, 2, 3)):
        sim = L.load(L.HERE / "sim" / ("debug.pkl" if debug else f"{seed}_r{k}_check.pkl"))
        rules = {arm: L.load(L.HERE / "rules" / (f"debug_{arm}.pkl" if debug else f"{seed}_r{k}_{arm}.pkl")) for arm in arms}
        for arm, rule in rules.items():
            points.append(dict(rotation=k, arm=arm, th_on=rule["point"][0], th_off=rule["point"][1], n_on=rule["point"][2], candidates=rule["candidates"], positives=rule["positives"]))
        t = S.window_table(sim, S.run_arms(sim, rules, on), on)
        saved = L.v1_fit(k, seed)["train" if debug else "check"].set_index("window_id")
        t["sse_saved"] = saved.loc[t.window_id, "sse"].to_numpy()
        t["sse_formula"] = saved.loc[t.window_id, "sse_formula"].to_numpy()
        t["rotation"] = k
        tables.append(t)
    table = pd.concat(tables, ignore_index=True)
    tag = "debug" if debug else ("oracle" if oracle_only else "score")
    table.to_pickle(L.HERE / "out" / f"{tag}_{seed}.pkl")
    show = ["V1"] + arms + ["C", "Cpk"]
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    print(f"turns {len(table)}, dates {table.date.nunique()}, flagged {int((w.group == 'sliding').sum())}, gripping {int((w.group == 'gripping').sum())}")
    print("V1 re-simulated against the saved table: largest relative difference of a turn's squared error", float(np.max(np.abs(table.sse_V1 / table.sse_saved - 1))))
    print("measured run of this script against merit.windows(): equal in", int(np.isclose(table.run_s, w.counter_s.to_numpy()).sum()), "turns; against onsets.pkl (i0, i1): equal in",
          int(((on.i0.reindex(table.window_id).to_numpy() == table.i0) & (on.i1.reindex(table.window_id).to_numpy() == table.i1)).sum()), "of", int(on.index.isin(table.window_id).sum()))

    print("\n== T1. Percent of turn rate (merit.merit), with turns, dates and the pooled value")
    figs = {arm: L.figure(table.rename(columns={"sse_" + arm: "sse"})) for arm in show}
    t1 = pd.DataFrame({arm: f.pct for arm, f in figs.items()})
    t1.insert(0, "turns", figs["V1"].turns.astype(int)); t1.insert(1, "dates", figs["V1"].dates.astype(int))
    print(t1.round(2).to_string())
    print("pooled over fixes:"); print(pd.DataFrame({arm: f.pooled for arm, f in figs.items()}).round(2).to_string())
    if not debug and seed == 814:
        got = t1.loc[L.ROWS, "V1"].round(1).tolist()
        print("\nknown answer, V1:", got, "expected", EXPECT_V1, "->", "REPRODUCED" if got == EXPECT_V1 else "NOT REPRODUCED")
        for arm, exp in EXPECT_C.items():
            got = {r: round(float(t1.loc[r, arm]), 1) for r in exp}
            print(f"known answer, oracle {arm}:", got, "expected", exp, "->", "REPRODUCED" if all(abs(got[r] - exp[r]) < 0.1001 for r in exp) else "NOT REPRODUCED")

    print("\n== T2. Levels with 95% intervals, and paired differences against V1 (bootstrap over dates, 2,000 resamples, seed 814)")
    cols = ["sse_" + a for a in show]
    bs = L.bootstrap(table, cols, resamples=200 if debug else 2000)
    bs["level (95%)"] = [f"{r.level:.1f} ({r.lo:.1f} to {r.hi:.1f})" for r in bs.itertuples()]
    bs["minus V1 (95%)"] = [f"{r['diff']:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" for _, r in bs.iterrows()]
    print(bs.pivot(index="row", columns="arm", values="level (95%)").loc[L.ROWS + L.EXTRA_ROWS, show].to_string())
    print(bs.pivot(index="row", columns="arm", values="minus V1 (95%)").loc[L.ROWS + L.EXTRA_ROWS, show[1:]].to_string())
    bs.to_csv(L.HERE / "out" / f"{tag}_{seed}_bootstrap.csv", index=False)
    if arms:
        for a, b, what in (("A1", "A0", "throttle"), ("B", "A1", "reading the steering 1 s ahead")):
            if a not in arms or b not in arms:
                continue
            g = L.bootstrap(table, ["sse_" + b, "sse_" + a], base="sse_" + b, resamples=200 if debug else 2000)
            g = g[g.arm == a].set_index("row").loc[L.ROWS + L.EXTRA_ROWS]
            print(f"gap {a} minus {b} ({what}):", "; ".join(f"{r.Index} {r.diff:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" for r in g.itertuples()))

    print("\n== T3. Gate: model minus formula, deg/s (mean over dates of the difference of RMSE; limit +0.25)")
    print(S.gate(table, show).round(3).to_string())

    if arms:
        c1, c2 = S.confusion(table, arms + ["C"])
        print("\n== T4a. The rule's firing against the measured flag. Hit: a hold applied within 0.5 s of the measured run. Times in s (quartiles)")
        print(c1.T.to_string())
        print("\n== T4b. The frozen flag applied to the output yaw, against the measured flag (hit: its run within 0.5 s of the measured run)")
        c1v, c2v = S.confusion(table, show)
        print(c2v.T.to_string())
        print("\n== T5a. Where the oracle's gain goes (percent of the oracle's gain inside its segments)")
        print(S.limits(table, arms).round(1).to_string())
        print("\n== T5b. Counterfactual rows (percent of turn rate)")
        print(S.counterfactuals(table, arms).round(2).to_string())
        print("\n== T6. Operating points (chosen on fit dates) and firing by rotation on check dates")
        pts = pd.DataFrame(points)
        slide = (w.group == "sliding").to_numpy()
        for arm in arms:
            for k in sorted(table.rotation.unique()):
                sel = (table.rotation == k).to_numpy()
                pts.loc[(pts.arm == arm) & (pts.rotation == k), ["fires in gripping, %", "fires in sliding, %", "held fixes, %"]] = [
                    100 * table.loc[sel & ~slide, "fired_" + arm].mean(), 100 * table.loc[sel & slide, "fired_" + arm].mean(),
                    100 * table.loc[sel, "held_n_" + arm].sum() / table.loc[sel, "samples"].sum()]
        print(pts.round(3).to_string())
        print("\n== Kill (physics, reading of the sign-off): sliding above 37, or gripping above 12.6, or the hold applied in more than 2% of the gripping turns")
        for arm in ("A0", "A1"):
            fire = 100 * table.loc[~slide, "fired_" + arm].mean()
            s_, g_ = float(t1.loc["sliding", arm]), float(t1.loc["gripping", arm])
            print(f"{arm}: sliding {s_:.2f}, gripping {g_:.2f}, fires in {int(table.loc[~slide, 'fired_' + arm].sum())} of {int((~slide).sum())} gripping turns ({fire:.2f}%) ->",
                  "KILL" if (s_ > 37 or g_ > 12.6 or fire > 2) else "no kill", "| prediction 30-35:", "inside" if 30 <= s_ <= 35 else ("below 30" if s_ < 30 else "missed"))
