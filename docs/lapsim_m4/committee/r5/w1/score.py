"""W1 scores. Every arm on the check dates of the three rotations with data/merit.py; intervals from a bootstrap over dates.
usage: score.py [debug]"""
import json
import sys

import numpy as np
import pandas as pd

import w1lib as L
import y7lib

import merit  # noqa: E402

pd.set_option("display.width", 260); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 500)
LABEL = {"V1": "V1", "T0": "T0 (Y7, circuit and corner seen)", "U0": "U0 circuit unseen", "K0": "K0 corner unseen", "P0": "P0 no place inputs",
         "PU": "PU no place inputs, circuit unseen", "PL": "PL placebo (T0 features)"}


def ci(x, f="{:.1f}"):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return "[" + f.format(lo) + ", " + f.format(hi) + "]"


def main(debug):
    fix, wins, logs = L.assemble(debug)
    out = []

    def say(*a):
        line = " ".join(str(x) for x in a); print(line); out.append(line)

    arms = [a for a in ["T0", "U0", "K0", "P0", "PU", "PL"] if fix[a].notna().all()]
    if debug:
        ok = fix.groupby("win")[["U0", "PU"]].apply(lambda d: d.notna().all().all())
        fix = fix[fix.win.isin(ok[ok].index)]; wins = wins[wins.win.isin(ok[ok].index)].reset_index(drop=True)
        arms = ["T0", "U0", "K0", "P0", "PU", "PL"]
    cols = ["V1"] + arms
    fix = fix.assign(V1=(fix.v1 - fix.yaw) ** 2, **{a: (fix.v1 + fix[a] - fix.yaw) ** 2 for a in arms}, **{"c_" + a: fix[a] for a in arms})
    mw = merit.windows().set_index("window_id")
    t = wins.merge(fix.groupby("win")[cols].sum(), left_on="win", right_index=True)
    t["counter_s"] = t.window_id.map(mw.counter_s); t["group"] = t.window_id.map(mw.group); t["yaw2"] = t.window_id.map(mw.yaw2)
    say(f"turns {len(t)}, dates {t.date.nunique()}, fixes {len(fix)}; arms scored: {arms}")
    m = merit.merit(t.rename(columns={"V1": "sse"}))
    say("\n== S0. V1 from Y7's saved simulation (must be 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4):", " / ".join(f"{v:.1f}" for v in m.pct))
    # reproduction of Y7's T0 by this script (R0, rotation 1)
    r0 = fix[fix.R0.notna()]
    if len(r0):
        say(f"   R0 (Y7's T0 fitted again by r5/w1/learn.py, rotation 1): largest |correction - Y7's saved correction| {np.abs(r0.R0 - r0.c_T0).max():.3g} deg/s over {len(r0)} fixes")
    # flagged turns at V1's error (ruling 6, 'otherwise')
    slide = (t.group == "sliding").to_numpy()
    for a in arms:
        t[a + "*"] = np.where(slide, t.V1, t[a])
    star = [a + "*" for a in arms]
    rows = {"all": np.ones(len(t), bool), **{k: (t.kind == k).to_numpy() for k in merit.KINDS}, "gripping": ~slide, "sliding": slide,
            "runs 0.3 s or more": (t.counter_s >= 0.3 - 1e-9).to_numpy(),
            "runs 0.12 to 0.3 s": ((t.counter_s >= merit.SLIDE_S - 1e-9) & (t.counter_s < 0.3 - 1e-9)).to_numpy(),
            "direction change, flagged": ((t.kind == "direction change") & slide).to_numpy(),
            "direction change, not flagged": ((t.kind == "direction change") & ~slide).to_numpy()}
    official = {c: merit.merit(t.rename(columns={c: "sse"})).pct for c in cols}
    level, diff, vsT0, counts, pairs, res_all = {}, {}, {}, {}, {}, {}
    PAIRS = [("K0", "T0"), ("U0", "T0"), ("U0", "K0"), ("P0", "T0"), ("PU", "P0"), ("PU", "U0")]
    for name, mask in rows.items():
        d = t[mask]
        if not len(d):
            continue
        point, res = L.boot(d, cols + star)
        assert abs(merit._one(d.rename(columns={"V1": "sse"}), "sse")["pct"] - point[0]) < 1e-9
        if name in official["V1"].index:
            for i, c in enumerate(cols):
                assert abs(official[c][name] - point[i]) < 1e-9, (name, c)
        ix = {c: i for i, c in enumerate(cols + star)}
        res_all[name] = (point, res, ix)
        counts[name] = dict(turns=len(d), dates=d.date.nunique(), fixes=int(d.samples.sum()), **{f"pooled {c}": 100 * np.sqrt(d[c].sum() / d.yaw2.sum()) for c in cols})
        level[name] = {LABEL[c]: f"{point[i]:.1f} {ci(res[:, i])}" for i, c in enumerate(cols)}
        diff[name] = {LABEL[c]: f"{point[ix[c]] - point[0]:+.2f} {ci(res[:, ix[c]] - res[:, 0], '{:+.2f}')}" for c in arms}
        pairs[name] = {f"{a} - {b}": f"{point[ix[a]] - point[ix[b]]:+.2f} {ci(res[:, ix[a]] - res[:, ix[b]], '{:+.2f}')}" for a, b in PAIRS if a in ix and b in ix}
    say("\n== S1. Figure by row, % of turn rate, with a 95% interval from a bootstrap over dates (2,000 resamples)")
    say(pd.DataFrame(level).T.to_string())
    say("\n== S2. Turns, dates, fixes and the value pooled over fixes")
    say(pd.DataFrame(counts).T.round(1).to_string())
    say("\n== S3. Paired difference against V1 on the same turns (arm minus V1), bootstrap over dates")
    say(pd.DataFrame(diff).T.to_string())
    say("\n== S4. Paired differences between arms (first minus second; positive = the first is worse). T0 - K0 is what knowing the corner buys, T0 - U0 the circuit")
    say(pd.DataFrame(pairs).T.to_string())
    # ruling 7
    point, res, ix = res_all["all"]
    say("\n== S5. Ruling 7: a milestone is shown only if the upper end of the 95% interval of all turns is at or below it")
    def reading(p, hi, mark):
        return "shown" if hi <= mark else ("not clear" if p <= mark else "not shown")
    tab = []
    for c in arms:
        for tag, col in (("flagged rows counted (ruling 6 met)", c), ("flagged turns at V1's error (ruling 6 not met)", c + "*")):
            p, (lo, hi) = point[ix[col]], np.percentile(res[:, ix[col]], [2.5, 97.5])
            tab.append(dict(arm=LABEL[c], reading=tag, all_turns=f"{p:.1f} [{lo:.1f}, {hi:.1f}]", **{f"at {mk}": reading(p, hi, mk) for mk in (14, 12, 10)}))
    say(pd.DataFrame(tab).to_string(index=False))
    say("   paired against V1, flagged turns at V1's error:", {LABEL[c]: f"{point[ix[c + '*']] - point[0]:+.2f} {ci(res[:, ix[c + '*']] - res[:, 0], '{:+.2f}')}" for c in arms})
    # by rotation, by circuit
    say("\n== S6. By rotation: all turns / gripping / sliding")
    say(pd.DataFrame({k: {LABEL[c]: " / ".join(f"{merit._one(x, c)['pct']:.1f}" for x in (d, d[d.group == 'gripping'], d[d.group == 'sliding'])) for c in cols} for k, d in t.groupby("rotation")}).to_string())
    say("\n== S7. By circuit: turns, dates, then all turns / gripping / sliding")
    say(pd.DataFrame({k: {"turns": len(d), "dates": d.date.nunique(), **{LABEL[c]: " / ".join(f"{merit._one(x, c)['pct']:.1f}" for x in (d, d[d.group == 'gripping'], d[d.group == 'sliding'])) for c in cols}} for k, d in t.groupby("circuit")}).to_string())
    # per date
    say("\n== S8. Per date: arm minus V1 (per-date RMSE over the date's mean |yaw| scale is merit's; here the figure of the date alone), all turns and gripping")
    pd_rows = []
    for date, d in t.groupby("date"):
        g = d[d.group == "gripping"]
        pd_rows.append(dict(date=date, rotation=int(d.rotation.iloc[0]), circuit=d.circuit.iloc[0], turns=len(d), flagged=int((d.group == "sliding").sum()), V1=merit._one(d, "V1")["pct"],
                            **{c: merit._one(d, c)["pct"] - merit._one(d, "V1")["pct"] for c in arms}, **{c + " grip": merit._one(g, c)["pct"] - merit._one(g, "V1")["pct"] for c in arms}))
    P = pd.DataFrame(pd_rows)
    say(P.round(1).to_string(index=False))
    say("   dates below V1 (all turns):", {c: f"{int((P[c] < 0).sum())}/{len(P)}" for c in arms}, "| gripping:", {c: f"{int((P[c + ' grip'] < 0).sum())}/{len(P)}" for c in arms})
    # K0 by place group; training sets
    say("\n== S9. Training sets and capacity")
    cap = []
    for (arm, k, unit), info in sorted(logs.items()):
        ch = info["chosen"]
        cap.append(dict(arm=arm, rotation=k, unit=unit, features=info["features"], leaves=ch["config"]["num_leaves"], rounds=ch["rounds"], train_fixes=info.get("train_rows"),
                        of_fit_fixes=info.get("fit_rows_all"), train_dates=info.get("train_dates"), train_windows=info.get("train_windows"), check_fixes=info.get("check_rows"),
                        inner_removed_pct=None if "inner_removed" not in info else round(100 * info["inner_removed"], 1), seconds=info["seconds"]))
    say(pd.DataFrame(cap).to_string(index=False))
    for arm in ("P0", "PL"):
        if (arm, 1, "all") in logs:
            say(f"  top features {arm}, rotation 1:", list(logs[arm, 1, "all"]["top_features"].items())[:10])
    places = json.loads((L.work(debug) / "places.json").read_text())
    say("  places (12 cells per circuit, dealt into 3 groups):", {c: dict(group_fixes=v["group_fixes"], dropped_from_fit_share=v["near_share"], cell_diagonal_m=sorted(x["diagonal_m"] for x in v["cells"]))
                                                                  for c, v in places.items() if isinstance(v, dict)})
    grp = np.load(L.work(debug) / "fix_group.npy")
    fix["place_group"] = grp[fix.row.to_numpy()]
    fix["grip"] = fix.win.map(t.set_index("win").group) == "gripping"
    yy = fix.yaw ** 2
    say("\n== S10. By place group of the fix (pooled over fixes, % of rms yaw rate): all fixes / fixes of gripping turns")
    say(pd.DataFrame({g: {LABEL[c]: f"{100 * np.sqrt(d[c].sum() / (d.yaw ** 2).sum()):.1f} / {100 * np.sqrt(d[d.grip][c].sum() / (d[d.grip].yaw ** 2).sum()):.1f}" for c in cols} for g, d in fix.groupby("place_group")}).to_string())
    # frozen flag on each arm's yaw rate (ruling 9: stands in for 'holds in gripping turns')
    say("\n== S11. Frozen flag applied to each arm's yaw rate (ruling 9: the learner has no hold; this stands in for 'holds in gripping turns')")
    dev = y7lib.frame(debug)
    steer = {i: dev.turn[i].steer for i in t.win}
    recs = []
    for win, g in fix.groupby("win", sort=False):
        w = t[t.win == win].iloc[0]
        st = steer[win]
        for c in cols:
            p = g.v1.to_numpy() + (0.0 if c == "V1" else g["c_" + c].to_numpy())
            s, i = y7lib.run_of(st, p)
            fl = s >= merit.SLIDE_S - 1e-9
            recs.append(dict(arm=LABEL[c], rotation=w.rotation, sliding=w.group == "sliding", flag=fl, hit=bool(fl and w.group == "sliding" and abs(i - w.run_i) * 0.04 <= 0.5)))
    Fg = pd.DataFrame(recs)
    def flags(d):
        return pd.Series(dict(sliding_turns=int(d.sliding.sum()), hits=int(d.hit.sum()), gripping_turns=int((~d.sliding).sum()), false_alarms=int((d.flag & ~d.sliding).sum()),
                              false_alarm_pct=round(100 * (d.flag & ~d.sliding).sum() / max(1, (~d.sliding).sum()), 2)))
    say(Fg.groupby("arm", sort=False).apply(flags, include_groups=False).to_string())
    say("  by rotation (false alarms on gripping turns / hits):")
    say(Fg.groupby(["arm", "rotation"], sort=False).apply(lambda d: f"{int((d.flag & ~d.sliding).sum())} / {int(d.hit.sum())}", include_groups=False).unstack().to_string())
    # predictions and kills
    say("\n== S12. Predictions and kills (header sections 5 and 6)")
    def lv(name, c):
        p, r, ix = res_all[name]; return p[ix[c]], np.percentile(r[:, ix[c]], [2.5, 97.5])
    def df(name, c):
        p, r, ix = res_all[name]; return p[ix[c]] - p[0], np.percentile(r[:, ix[c]] - r[:, 0], [2.5, 97.5])
    def inside(v, lo, hi):
        return "inside" if lo <= v <= hi else ("below" if v < lo else "above")
    if "U0" in arms:
        say("  numerics (2), U0 differences:", "; ".join(f"{n} {df(n, 'U0')[0]:+.1f} ({inside(round(df(n, 'U0')[0], 1), lo, hi)} {lo} to {hi})" for n, lo, hi in (("all", -3.0, -2.2), ("sliding", -16, -13), ("gripping", -0.5, 0.0))),
            f"; all turns level {lv('all', 'U0')[0]:.1f} ({inside(round(lv('all', 'U0')[0], 1), 14.2, 15.0)} 14.2 to 15.0)")
        say("  validation, U0 differences:", "; ".join(f"{n} {df(n, 'U0')[0]:+.1f} ({inside(round(df(n, 'U0')[0], 1), lo, hi)} {lo} to {hi})" for n, lo, hi in (("all", -5.2, -1.6), ("gripping", -1.3, 0.9), ("sliding", -20, -13), ("runs 0.3 s or more", -31, -19))))
    if "K0" in arms:
        say("  validation, K0 differences:", "; ".join(f"{n} {df(n, 'K0')[0]:+.1f} ({inside(round(df(n, 'K0')[0], 1), lo, hi)} {lo} to {hi})" for n, lo, hi in (("all", -6.2, -3.0), ("gripping", -1.6, 0.0), ("sliding", -21, -15), ("runs 0.3 s or more", -32, -22))))
        g, s = df("gripping", "K0"), df("sliding", "K0")
        say(f"  validation's kill: K0 gripping {g[0]:+.2f} [{g[1][0]:+.2f}, {g[1][1]:+.2f}] (kill if stronger than -1.5): {'FIRES' if g[0] < -1.5 else 'does not fire'};"
            f" K0 sliding {s[0]:+.2f} [{s[1][0]:+.2f}, {s[1][1]:+.2f}] (kill if weaker than -12): {'FIRES' if s[0] > -12 else 'does not fire'}")
    if "P0" in arms:
        g, s = df("gripping", "P0"), df("sliding", "P0")
        say(f"  numerics (3), P0 differences: gripping {g[0]:+.1f} ({inside(round(g[0], 1), -2.1, -0.9)} -2.1 to -0.9); sliding {s[0]:+.1f} ({'within' if abs(round(s[0], 1) + 19.5) <= 1.5 else 'outside'} 1.5 of -19.5)")
    if "PL" in arms:
        a, (lo, hi) = df("all", "PL")
        say(f"  placebo (ruling 6, second condition; Y7's mark): all turns {a:+.2f} [{lo:+.2f}, {hi:+.2f}]: {'gains nothing (met)' if a > -0.2 or (lo <= 0 <= hi) else 'GAINS (not met)'};"
            f" gripping {df('gripping', 'PL')[0]:+.2f}, sliding {df('sliding', 'PL')[0]:+.2f} {ci(res_all['sliding'][1][:, res_all['sliding'][2]['PL']] - res_all['sliding'][1][:, 0], '{:+.2f}')}")
    t.to_csv(L.HERE / ("per_window_debug.csv" if debug else "per_window.csv"), index=False)
    (L.HERE / ("out_score_debug.txt" if debug else "out_score.txt")).write_text("\n".join(out) + "\n")


if __name__ == "__main__":
    main("debug" in sys.argv)
