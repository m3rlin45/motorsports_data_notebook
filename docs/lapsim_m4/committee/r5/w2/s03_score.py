"""W2 step 3: score on the check dates of the three rotations. Usage: s03_score.py SEED [--debug] [--skip=RP]
Needs step 1 (A0's saved output) and step 2 (the fitted numbers). --debug: plumbing on the 200 debug turns with made-up numbers."""
import sys

import numpy as np
import pandas as pd

import w2lib as W
import w2score as Q
import y3score as S

L = W.L
DEBUG_POINTS = {"RN": [1.0, 60.0, 0.5, 1.3, 3.0, 8.0], "RP": [24.0, 200.0, 8.0, 0.5, 3.0], "R0": [5.0]}

if __name__ == "__main__":
    seed, debug = int(sys.argv[1]), "--debug" in sys.argv
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_colwidth", 70)
    skip = next((a.split("=")[1].split(",") for a in sys.argv if a.startswith("--skip=")), [])
    Q.RULES[:] = [a for a in Q.RULES if a not in skip]
    on = S.onsets()
    tables, at_hold, fitted = [], [], []
    for k in ((1,) if debug else (1, 2, 3)):
        fr = W.Frame(L.load(W.Y3 / "sim" / "debug.pkl")) if debug else W.load_frame(seed, k, "check")
        points = DEBUG_POINTS if debug else {arm: Q.load_rule(seed, k, arm)["point"] for arm in Q.RULES}
        z = np.load(W.HERE / "out" / ("a0_debug.npz" if debug else f"a0_{seed}_r{k}.npz"))
        outs, states = Q.outputs(fr, points, (z["out"], z["held"]), on)
        t = Q.window_table(fr, outs, states, on)
        saved = L.v1_fit(k, seed)["train" if debug else "check"].set_index("window_id")
        t["sse_saved"] = saved.loc[t.window_id, "sse"].to_numpy()
        t["sse_formula"] = saved.loc[t.window_id, "sse_formula"].to_numpy()
        t["rotation"] = k
        tables.append(t)
        h = Q.at_a0_hold(fr, outs, t, points)
        p = points
        if len(h):
            h["rotation"] = k
            rn, rp = p.get("RN"), p.get("RP")
            h["RN_g_ok"] = h.gref >= rn[0] if rn else False
            h["RN_unwound_ok"] = h.U >= rn[1] if rn else False
            h["RN_unwound_before_ok"] = h.U_before >= rn[1] if rn else False
            h["RP_level_ok"] = h.h >= rp[0] if rp else False
            h["RP_margin_ok"] = h.gap >= rp[2] if rp else False
            h["RP_wheel_ok"] = ((h.fall >= rp[1]) | h.opposite) if rp else False
            h["RP_speed_ok"] = h.du >= -rp[3] if rp else False
        at_hold.append(h)
        for arm in Q.RULES:
            fitted.append(dict(rotation=k, arm=arm, **(dict(zip(W.GRIDS[arm], points[arm])) if points[arm] else {"never fires": True})))
    table = pd.concat(tables, ignore_index=True)
    at_hold = pd.concat(at_hold, ignore_index=True)
    tag = "debug" if debug else "score"
    table.to_pickle(W.HERE / "out" / f"{tag}_{seed}.pkl")
    at_hold.to_pickle(W.HERE / "out" / f"{tag}_{seed}_at_a0_hold.pkl")
    show = ["V1", "A0"] + Q.RULES
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    print(f"seed {seed}: turns {len(table)}, dates {table.date.nunique()}, flagged {int(slide.sum())}, gripping {int((~slide).sum())}")
    print("V1 against V1's saved table: largest relative difference of a turn's squared error", float(np.max(np.abs(table.sse_V1 / table.sse_saved - 1))))
    print("\n== Fitted numbers (from each rotation's fit dates)")
    for arm in Q.RULES:
        print(pd.DataFrame([f for f in fitted if f["arm"] == arm]).to_string(index=False))

    print("\n== T1. Percent of turn rate (merit.merit), with turns, dates and the pooled value")
    figs = {arm: L.figure(table[["window_id", "sse_" + arm]].rename(columns={"sse_" + arm: "sse"})) for arm in show + ["C"]}
    t1 = pd.DataFrame({arm: f.pct for arm, f in figs.items()})
    t1.insert(0, "turns", figs["V1"].turns.astype(int)); t1.insert(1, "dates", figs["V1"].dates.astype(int))
    print(t1.round(2).to_string())
    print("pooled over fixes:"); print(pd.DataFrame({arm: f.pooled for arm, f in figs.items()}).round(2).to_string())
    if not debug and seed == 814:
        for arm, exp in (("V1", Q.EXPECT_V1), ("A0", Q.EXPECT_A0)):
            got = t1.loc[L.ROWS, arm].round(1).tolist()
            print(f"known answer, {arm}:", got, "expected", exp, "->", "REPRODUCED" if got == exp else "NOT REPRODUCED")

    n = 200 if debug else 2000
    cols = ["sse_" + a for a in show]
    for base in ("V1", "A0"):
        bs = L.bootstrap(table, cols, base="sse_" + base, resamples=n)
        bs["level (95%)"] = [f"{r.level:.2f} ({r.lo:.1f} to {r.hi:.1f})" for r in bs.itertuples()]
        bs["minus"] = [f"{r['diff']:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" for _, r in bs.iterrows()]
        if base == "V1":
            print(f"\n== T2. Levels with 95% intervals (bootstrap over dates, {n} resamples, seed 814)")
            print(bs.pivot(index="row", columns="arm", values="level (95%)").loc[L.ROWS + L.EXTRA_ROWS, show].to_string())
        print(f"\n== T2. Paired differences against {base} (95%)")
        print(bs.pivot(index="row", columns="arm", values="minus").loc[L.ROWS + L.EXTRA_ROWS, [a for a in show if a != base]].to_string())
        bs.to_csv(W.HERE / "out" / f"{tag}_{seed}_bootstrap_vs_{base}.csv", index=False)

    print("\n== T3. Gate: model minus formula, deg/s (mean over dates of the difference of RMSE; limit +0.25)")
    print(S.gate(table, show).round(3).to_string())

    c1, c2 = S.confusion(table, show[1:] + ["C"])
    print("\n== T4a. Each rule against the measured flag. Hit: the rule active (hold or clip) within 0.5 s of the measured run. Times in s (quartiles)")
    print(c1.T.to_string())
    _, c2v = S.confusion(table, show + ["C"])
    print("\n== T4b. The frozen flag applied to the output yaw, against the measured flag (hit: its run within 0.5 s of the measured run)")
    print(c2v.T.to_string())
    print("false alarms by turn type:", {arm: table.loc[~slide & table["fired_" + arm].to_numpy(), "kind"].value_counts().to_dict() for arm in show[1:]})
    print("gripping turns with a measured opposite-lock run shorter than 0.12 s among the false alarms:",
          {arm: int(((table.run_s > 0) & ~slide & table["fired_" + arm].to_numpy()).sum()) for arm in show[1:]})
    print("flagged turns better than V1 by 20% or more / worse by 25% or more:",
          {arm: (int((table["sse_" + arm] < 0.8 * table.sse_V1)[slide].sum()), int((table["sse_" + arm] > 1.25 * table.sse_V1)[slide].sum())) for arm in show[1:]})

    print("\n== T5a. Where the oracle's gain goes (percent of the oracle's gain inside its segments)")
    print(Q.limits(table, ["A0"] + Q.RULES).round(1).to_string())
    for arm in Q.RULES:
        who, cf = Q.against_a0(table, arm)
        print(f"\n== T5b. {arm} against A0 on the flagged turns (shares are percent of A0's net gain on flagged turns)")
        print(who.round(1).to_string()); print(cf.round(2).to_string())
    if len(at_hold):
        only = {arm: at_hold[~table.set_index("window_id").loc[at_hold.window_id, "hit_" + arm].fillna(False).to_numpy(dtype=bool)] for arm in Q.RULES}
        print("\n== T5c. At A0's first held fix, on flagged turns A0 hits and the rule misses: the rule's own tests")
        o = only.get("RN", at_hold.iloc[:0])
        print(f"RN misses {len(o)}: tire g at the reference passes in {int(o.RN_g_ok.sum())}; unwound within 0.48 s passes in {int(o.RN_unwound_ok.sum())}"
              f" (at some fix of the 0.48 s before: {int(o.RN_unwound_before_ok.sum())}); both pass in {int((o.RN_g_ok & o.RN_unwound_ok).sum())}")
        print("   quartiles there: tire g", o.gref.quantile([.25, .5, .75]).round(2).tolist(), "| deg unwound within 0.48 s", o.U.quantile([.25, .5, .75]).round(0).tolist(),
              "| all A0 hits: tire g", at_hold.gref.quantile([.25, .5, .75]).round(2).tolist(), "deg unwound", at_hold.U.quantile([.25, .5, .75]).round(0).tolist())
        o = only.get("RP", at_hold.iloc[:0])
        print(f"RP misses {len(o)}: level passes in {int(o.RP_level_ok.sum())}, margin {int(o.RP_margin_ok.sum())}, wheel (falling or opposite) {int(o.RP_wheel_ok.sum())},"
              f" speed {int(o.RP_speed_ok.sum())}, all four {int((o.RP_level_ok & o.RP_margin_ok & o.RP_wheel_ok & o.RP_speed_ok).sum())}")
        print("   quartiles there: held rate", o.h.quantile([.25, .5, .75]).round(1).tolist(), "| margin", o.gap.quantile([.25, .5, .75]).round(1).tolist(),
              "| speed change over 0.48 s", o.du.quantile([.25, .5, .75]).round(2).tolist(), "| wheel opposite in", int(o.opposite.sum()))
        o = only.get("R0", at_hold.iloc[:0])
        print(f"R0 misses {len(o)}: the flag's test with the held rate is true at that fix in {int(o.r0_test.sum())}")

    print("\n== T6. Activity by rotation on check dates (active: hold or clip at any fix of the turn)")
    rows = []
    for arm in show[1:]:
        for k in sorted(table.rotation.unique()) + ["all"]:
            sel = np.ones(len(table), bool) if k == "all" else (table.rotation == k).to_numpy()
            row = dict(arm=arm, rotation=k, gripping_turns=int((sel & ~slide).sum()), active_gripping=int(table.loc[sel & ~slide, "fired_" + arm].sum()),
                       active_gripping_pct=100 * table.loc[sel & ~slide, "fired_" + arm].mean(), active_flagged_pct=100 * table.loc[sel & slide, "fired_" + arm].mean(),
                       active_fixes_pct=100 * table.loc[sel, "held_n_" + arm].sum() / table.loc[sel, "samples"].sum())
            if arm in Q.RULES:
                row["hold_fixes"], row["clip_fixes"] = int(table.loc[sel, "hold_n_" + arm].sum()), int(table.loc[sel, "clip_n_" + arm].sum())
            rows.append(row)
    print(pd.DataFrame(rows).round(3).to_string(index=False))
