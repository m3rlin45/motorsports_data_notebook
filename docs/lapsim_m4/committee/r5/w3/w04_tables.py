"""W3 step 3: every table of one seed from out/score_<seed>.pkl (no arm is computed here). Usage: w04_tables.py SEED [--debug]"""
import sys

import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L, S

EXPECT_V1 = [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]
ROWS = L.ROWS + L.EXTRA_ROWS
PAIRS = [("A0x", "A0"), ("A0b", "A0"), ("A0x", "A0b"), ("N0", "A0"), ("N0u", "N0"), ("A0u", "A0"), ("A0xu", "A0x"), ("A0xu", "A0u"), ("Bx", "B"), ("Bb", "B"), ("Bxu", "Bx"), ("Bu", "B"), ("Cx", "C")]


def fmt(r, what="diff"):
    return f"{r['diff']:+.2f} ({r.dlo:+.2f} to {r.dhi:+.2f})" if what == "diff" else f"{r.level:.1f} ({r.lo:.1f} to {r.hi:.1f})"


if __name__ == "__main__":
    seed = int(sys.argv[1])
    debug = "--debug" in sys.argv
    n_boot = 200 if debug else 2000
    pd.set_option("display.width", 320); pd.set_option("display.max_columns", 80); pd.set_option("display.max_colwidth", 70); pd.set_option("display.max_rows", 400)
    table = pd.read_pickle(W.HERE / "out" / f"{'debug' if debug else 'score'}_{seed}.pkl")
    pts = pd.read_csv(W.HERE / "out" / f"{'debug' if debug else 'points'}_{seed}.csv")
    arms = [c[4:] for c in table.columns if c.startswith("sse_") and c[4:] in Q.ALL_814]
    learned = [a for a in arms if a in Q.LEARNED]
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    print(f"seed {seed}: turns {len(table)}, dates {table.date.nunique()}, flagged {int(slide.sum())}, gripping {int((~slide).sum())}; arms {arms}")

    print("\n== T0. Known answers and checks")
    figs = {arm: L.figure(table.rename(columns={"sse_" + arm: "sse"})) for arm in arms}
    t1 = pd.DataFrame({arm: f.pct for arm, f in figs.items()})
    print("V1 re-simulated against V1's saved table: largest relative difference of a turn's squared error", float(np.max(np.abs(table.sse_V1 / table.sse_saved - 1))))
    if not debug:
        got = t1.loc[L.ROWS, "V1"].round(1).tolist()
        if seed == 814:
            print("V1:", got, "expected", EXPECT_V1, "->", "REPRODUCED" if got == EXPECT_V1 else "NOT REPRODUCED")
            exp = {"sliding": 26.8, "direction change": 18.4, "all": 14.5}
            gotc = {r: round(float(t1.loc[r, "C"]), 1) for r in exp}
            print("C:", gotc, "expected", exp, "->", "REPRODUCED" if all(abs(gotc[r] - exp[r]) < 0.1001 for r in exp) else "NOT REPRODUCED")
            cx = (float(t1.loc["sliding", "Cx"]), float(t1.loc["all", "Cx"]))
            print(f"Cx: sliding {cx[0]:.3f} (expected 24.0, tolerance 0.05), all {cx[1]:.3f} (expected 14.08, tolerance 0.01) ->",
                  "REPRODUCED" if abs(cx[0] - 24.0) <= 0.05 and abs(cx[1] - 14.08) <= 0.01 else "NOT REPRODUCED")
        else:
            print("V1:", got)
        old = pd.read_pickle(W.Y3 / "out" / f"score_{seed}.pkl").set_index("window_id").loc[table.window_id]
        for a in ("A0", "B", "C"):
            if "sse_" + a in table and "sse_" + a in old:
                rel = float(np.max(np.abs(table["sse_" + a].to_numpy() / old["sse_" + a].to_numpy() - 1)))
                same = int((table["fired_" + a].to_numpy() == old["fired_" + a].to_numpy()).sum())
                print(f"{a} through the new machine against r4/y3/out/score_{seed}.pkl: largest relative difference of a turn's squared error {rel:.1e}; hold applied equal in {same} of {len(table)} turns ->",
                      "REPRODUCED" if rel < 1e-12 and same == len(table) else "NOT REPRODUCED")
    main = pts[pts.holdout == "all"]
    print("out-of-fold scores rebuilt against Y3's saved selection tables (largest difference; point equal):")
    print(main[main.name.isin(["A0", "B"])][["rotation", "name", "repro", "repro_point", "nesting"]].to_string(index=False))

    print("\n== T1. Percent of turn rate (merit.merit), with turns and dates")
    t1.insert(0, "turns", figs["V1"].turns.astype(int)); t1.insert(1, "dates", figs["V1"].dates.astype(int))
    print(t1.round(2).to_string())
    print("pooled over fixes:"); print(pd.DataFrame({arm: f.pooled for arm, f in figs.items()}).round(2).to_string())

    print(f"\n== T2. Levels with 95% intervals and paired differences against V1 (bootstrap over dates, {n_boot} resamples, seed 814)")
    bs = L.bootstrap(table, ["sse_" + a for a in arms], resamples=n_boot)
    bs["level (95%)"] = [fmt(r, "level") for _, r in bs.iterrows()]
    bs["minus V1 (95%)"] = [fmt(r) for _, r in bs.iterrows()]
    print(bs.pivot(index="row", columns="arm", values="level (95%)").loc[ROWS, arms].to_string())
    print(bs.pivot(index="row", columns="arm", values="minus V1 (95%)").loc[ROWS, arms[1:]].to_string())
    bs.to_csv(W.HERE / "out" / f"{'debug_' if debug else ''}bootstrap_{seed}.csv", index=False)
    print("\n== T2b. Paired differences between arms (first minus second)")
    gaps = {}
    for a, b in PAIRS:
        if a in arms and b in arms:
            g = L.bootstrap(table, ["sse_" + b, "sse_" + a], base="sse_" + b, resamples=n_boot)
            g = g[g.arm == a].set_index("row").loc[ROWS]
            gaps[f"{a} - {b}"] = g
    print(pd.DataFrame({name: [fmt(r) for _, r in g.iterrows()] for name, g in gaps.items()}, index=ROWS).to_string())
    pd.concat([g.assign(pair=name) for name, g in gaps.items()]).to_csv(W.HERE / "out" / f"{'debug_' if debug else ''}gaps_{seed}.csv")

    print("\n== T3. Gate: model minus formula, deg/s (mean over dates of the difference of RMSE; limit +0.25)")
    gate = S.gate(table, arms)
    print(gate.round(3).to_string())
    print("largest over the four types:", {a: round(float(gate.loc[a, L.h.KINDS].max()), 3) for a in arms}, "->", "all met" if (gate[L.h.KINDS].max(axis=1) <= 0.25).all() else "NOT MET for some arm")

    c1, c2 = S.confusion(table, learned + ["C"])
    print("\n== T4a. Hold applied against the measured flag. Hit: a hold applied within 0.5 s of the measured run. Times in s (quartiles)")
    print(c1.T.to_string())
    q = lambda s: "" if not len(s.dropna()) else "/".join(f"{v:+.2f}" for v in s.dropna().quantile([.25, .5, .75]))
    print("last applied fix minus the run's last fix, s (quartiles, hit turns):", {a: q(table["exit_" + a][slide]) for a in learned if "exit_" + a in table})
    print("\n== T4b. The frozen flag applied to the output yaw, against the measured flag")
    print(S.confusion(table, arms)[1].T.to_string())
    print("\n== T5a. Where the oracle's gain goes (percent of the oracle C's gain inside its segments)")
    lim = S.limits(table, learned)
    extra = {a: 100 * float(table.loc[slide, "after_seg_" + a].sum()) / float(table.loc[slide, "oracle_gain_" + a].sum()) for a in learned}
    lim.loc["of the holds outside: after the oracle's segment (gain +), %"] = pd.Series(extra)
    print(lim.round(1).to_string())
    print("\n== T5b. Counterfactual rows (percent of turn rate)")
    print(S.counterfactuals(table, [a for a in ("A0", "A0x", "N0", "N0u") if a in arms]).round(2).to_string())

    print("\n== T6a. Operating points and shapes, chosen on fit dates (whole fit frame)")
    print(main.drop(columns=["holdout", "repro", "repro_point", "nesting"], errors="ignore").round(3).to_string(index=False))
    print("\n== T6b. Circuit unseen: what each build had (fit frame without the circuit) and what it chose")
    print(pts[pts.holdout != "all"].drop(columns=["repro", "repro_point", "nesting", "y3_th_on", "y3_th_off", "y3_n_on"], errors="ignore").round(3).to_string(index=False))
    print("\n== T6c. Hold applied in gripping turns, by rotation and pooled (turns with a hold / gripping turns, %; latched beside it), and in flagged turns")
    rows = []
    for a in learned:
        for k in list(sorted(table.rotation.unique())) + ["pooled"]:
            sel = np.ones(len(table), bool) if k == "pooled" else (table.rotation == k).to_numpy()
            g, s_ = sel & ~slide, sel & slide
            rows.append(dict(arm=a, rotation=k, gripping_turns=int(g.sum()), applied=int(table.loc[g, "fired_" + a].sum()), applied_pct=100 * table.loc[g, "fired_" + a].mean(),
                             latched_pct=100 * table.loc[g, "latched_" + a].mean(), flagged_turns=int(s_.sum()), applied_flagged_pct=100 * table.loc[s_, "fired_" + a].mean(),
                             applied_fixes_pct=100 * table.loc[sel, "held_n_" + a].sum() / table.loc[sel, "samples"].sum()))
    fire = pd.DataFrame(rows)
    print(fire.round(2).to_string(index=False))
    fire.to_csv(W.HERE / "out" / f"{'debug_' if debug else ''}fire_{seed}.csv", index=False)
    print("false alarms by kind (gripping turns with a hold):", {a: table.kind[table["fired_" + a].to_numpy() & ~slide].value_counts().to_dict() for a in learned})

    print("\n== T7. By circuit of the check turns (percent of turn rate on that circuit's turns)")
    rows = {}
    for c in W.CIRCUITS:
        sub = table[table.circuit == c]
        ws = w.loc[sub.window_id]
        for a in arms:
            pct = L.merit.merit(sub.rename(columns={"sse_" + a: "sse"})).pct
            g = (ws.group == "gripping").to_numpy()
            rows[(c, a)] = dict(turns=len(sub), dates=sub.date.nunique(), flagged=int((~g).sum()), all=pct["all"], gripping=pct["gripping"], sliding=pct["sliding"],
                                dir_change=pct["direction change"], applied_gripping_pct=100 * sub.loc[g, "fired_" + a].mean() if "fired_" + a in sub else np.nan,
                                applied_flagged_pct=100 * sub.loc[~g, "fired_" + a].mean() if "fired_" + a in sub else np.nan)
    print(pd.DataFrame(rows).T.round(2).to_string())

    print("\n== Predictions and kills")
    d = bs.set_index(["row", "arm"])
    gp = lambda pair, row: gaps[pair].loc[row]
    fires = fire.set_index(["arm", "rotation"])
    if "A0x" in arms:
        g1 = gp("A0x - A0", "sliding"); g2 = d.loc[("gripping", "A0x")]; g3 = d.loc[("direction change, unflagged", "A0x")]
        k = [g1["diff"] >= -1.0, g2["diff"] > 0.1, g3["diff"] > 0.3]
        print(f"physics E1 kill (A0x): clause 1, A0x - A0 on sliding {fmt(g1)} -> {'FIRES' if k[0] else 'no'}; clause 2, gripping against V1 {fmt(g2)} -> {'FIRES' if k[1] else 'no'}; "
              f"clause 3, unflagged direction changes against V1 {fmt(g3)} -> {'FIRES' if k[2] else 'no'}  => {'KILL' if any(k) else 'no kill'}")
        pred = {"sliding": (-8.0, -5.5), "runs 0.3 s or more": (-14, -9.5), "direction change": (-4.2, -2.9), "all": (-1.9, -1.3), "gripping": (-0.1, 0.1), "gentle": (-0.1, 0.1), "medium": (-0.1, 0.1), "near limit": (-0.1, 0.1)}
        print("physics E1 prediction (A0x):", "; ".join(f"{r} {d.loc[(r, 'A0x'), 'diff']:+.2f} in [{lo}, {hi}]: {'inside' if lo <= d.loc[(r, 'A0x'), 'diff'] <= hi else 'outside'}" for r, (lo, hi) in pred.items()))
        mine = {"all": (-1.8, -1.1), "gripping": (0.0, 0.08), "sliding": (-7.5, -4.8), "runs 0.3 s or more": (-13, -8), "direction change, unflagged": (0.10, 0.45)}
        print("my prediction (A0x):", "; ".join(f"{r} {d.loc[(r, 'A0x'), 'diff']:+.2f} in [{lo}, {hi}]: {'inside' if lo <= d.loc[(r, 'A0x'), 'diff'] <= hi else 'outside'}" for r, (lo, hi) in mine.items()),
              f"; hold applied in gripping {fires.loc[('A0x', 'pooled'), 'applied_pct']:.2f}% in [0.9, 1.6]; A0x - A0 sliding {g1['diff']:+.2f} in [-3.0, -0.3]")
    if "A0b" in arms:
        print("my prediction (A0b - A0, sliding):", fmt(gp("A0b - A0", "sliding")), "in [-1.6, -0.2]")
    if "Bx" in arms:
        print("physics E1 prediction (Bx): sliding", fmt(d.loc[("sliding", "Bx")]), "in [-13.5, -11]; all", fmt(d.loc[("all", "Bx")]), "in [-3.0, -2.3] | mine: sliding [-13, -10.3], all [-2.9, -2.2], runs 0.3 s or more",
              fmt(d.loc[("runs 0.3 s or more", "Bx")]), "in [-20, -15.5], unflagged direction changes", fmt(d.loc[("direction change, unflagged", "Bx")]), "in [0, 0.4], gripping", fmt(d.loc[("gripping", "Bx")]),
              f"in [0, 0.08], hold applied in gripping {fires.loc[('Bx', 'pooled'), 'applied_pct']:.2f}% in [0.8, 1.5]")
    if "N0" in arms:
        g = gp("N0 - A0", "sliding")
        print(f"physics E2 (A0n = N0): N0 - A0 on sliding {fmt(g)}; prediction within 0.5: {'hit' if abs(g['diff']) <= 0.5 else 'missed'}; kill (loses more than 1.0): {'FIRES' if g['diff'] > 1.0 else 'no'}")
        f0 = fires.loc[("N0", "pooled"), "applied_pct"]
        print("validation E2 prediction, N0: all", fmt(d.loc[("all", "N0")]), "in [-1.4, -0.6]; gripping", fmt(d.loc[("gripping", "N0")]), "in [-0.05, 0.05]; sliding", fmt(d.loc[("sliding", "N0")]),
              f"in [-5.5, -3.0]; hold applied in gripping {f0:.2f}% in [1.0, 1.5]")
        print("my prediction, N0: all in [-1.2, -0.8]; gripping in [-0.03, 0.05]; sliding in [-5.0, -3.5]; runs 0.3 s or more", fmt(d.loc[("runs 0.3 s or more", "N0")]), "in [-9, -6.5]; unflagged direction changes",
              fmt(d.loc[("direction change, unflagged", "N0")]), "in [0.05, 0.4]; hold applied in [1.0, 1.6]")
    if "N0u" in arms:
        gs = d.loc[("sliding", "N0u")]; fu = fires.loc[("N0u", "pooled"), "applied_pct"]
        print("validation E2 prediction, N0 circuit unseen: all", fmt(d.loc[("all", "N0u")]), "in [-1.1, -0.3]; gripping", fmt(d.loc[("gripping", "N0u")]), "in [0.0, 0.1]; sliding", fmt(gs),
              f"in [-4.5, -1.5]; hold applied in gripping {fu:.2f}% (up to 3)")
        print(f"validation E2 kill: clause 1, sliding difference weaker than -2.3: {gs['diff']:+.2f} -> {'FIRES' if gs['diff'] > -2.3 else 'no'}; clause 2, hold in more than 2% of gripping turns pooled: {fu:.2f}% -> {'FIRES' if fu > 2 else 'no'}"
              f" (N0 with the circuit seen: {fires.loc[('N0', 'pooled'), 'applied_pct']:.2f}%)")
        print("my prediction, N0 circuit unseen: all in [-1.05, -0.45]; gripping in [0, 0.1]; sliding in [-4.3, -2.0]; runs 0.3 s or more", fmt(d.loc[("runs 0.3 s or more", "N0u")]), "in [-8, -4]; unflagged direction changes",
              fmt(d.loc[("direction change, unflagged", "N0u")]), "in [0.05, 0.5]; hold applied in [1.0, 2.5]")
        kept = d.loc[("sliding", "N0u"), "diff"] / d.loc[("sliding", "N0"), "diff"]
        print(f"share of N0's sliding gain kept with the circuit unseen: {100 * kept:.0f}%")
    if "A0xu" in arms:
        print("my prediction, A0x circuit unseen: all", fmt(d.loc[("all", "A0xu")]), "in [-1.5, -0.6]; gripping", fmt(d.loc[("gripping", "A0xu")]), "in [0, 0.12]; sliding", fmt(d.loc[("sliding", "A0xu")]),
              f"in [-6.0, -2.8]; hold applied in gripping {fires.loc[('A0xu', 'pooled'), 'applied_pct']:.2f}% in [1.0, 2.5]")
    print("\n== Slate ruling 7: all turns, level with its 95% interval, against 14 / 12 / 10")
    for a in arms:
        r = d.loc[("all", a)]
        read = lambda m: "shown" if r.hi <= m else ("not clear" if r.level <= m else "not shown")
        print(f"   {a}: {r.level:.2f} ({r.lo:.2f} to {r.hi:.2f}) -> 14 {read(14)}, 12 {read(12)}, 10 {read(10)}")
