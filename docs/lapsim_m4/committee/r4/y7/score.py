"""Y7 step 4. Scores every arm on the check dates of the three rotations with data/merit.py and writes the report's tables.
usage: score.py [debug]"""
import json
import sys

import numpy as np
import pandas as pd

import y7lib as L

import harness as h  # noqa: E402
import merit  # noqa: E402

ARMS = ["T0", "T1", "T2", "placebo", "loco"]
B = 2000
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 500)


def figure(sums):
    """merit's formula on per-date sums (arrays: dates x ...). sums: samples, yaw2, sse."""
    n, y2, e2 = sums
    return 100 * np.sqrt(e2 / n).mean(0) / np.sqrt(y2 / n).mean(0)


def boot(t, cols, rng):
    """Bootstrap over dates of the figure for each column of squared-error sums; returns point values and resampled values."""
    g = t.groupby("date")[["samples", "yaw2", *cols]].sum()
    n, y2 = g.samples.to_numpy()[:, None], g.yaw2.to_numpy()[:, None]
    e2 = g[cols].to_numpy()
    point = figure((n, y2, e2))
    draws = rng.integers(0, len(g), size=(B, len(g)))
    res = np.array([figure((n[d], y2[d], e2[d])) for d in draws])
    return point, res


def ci(x):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return f"[{lo:.1f}, {hi:.1f}]"


def ci2(x):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return f"[{lo:+.2f}, {hi:+.2f}]"


def main(debug):
    W = L.work(debug)
    ks = (1,) if debug else (1, 2, 3)
    dev = L.frame(debug).set_index("window_id")
    ex = merit.extra()
    fix, wins = [], []
    logs = {}
    for k in ks:
        rows = np.load(W / f"rows_r{k}.npy")
        w = pd.read_pickle(W / f"wins_r{k}.pkl")
        keep = w.grp.to_numpy()[rows[:, 0].astype(int)] == k
        f = pd.DataFrame(rows[keep], columns=["win", "fix", "tau", "yaw", "v1", "s", "v1k", "v1g"])
        f["window_id"] = w.window_id.to_numpy()[f.win.astype(int)]
        for arm in ARMS + ["c1", "c4"]:
            p = W / f"pred_{arm}_r{k}.npy"
            f[arm] = np.load(p)[keep] if p.exists() else np.nan
            lp = W / f"log_{arm}_r{k}.json"
            if lp.exists():
                logs[arm, k] = json.loads(lp.read_text())
        fix.append(f)
        wins.append(w[w.grp == k].assign(rotation=k))
    fix = pd.concat(fix, ignore_index=True)
    wins = pd.concat(wins, ignore_index=True)
    mw = merit.windows().set_index("window_id")
    wins["counter_s"] = wins.window_id.map(mw.counter_s); wins["group"] = wins.window_id.map(mw.group); wins["yaw2"] = wins.window_id.map(mw.yaw2)
    # per-fix context for the "where" tables (measured signals as diagnostics only)
    parts = []
    for wid, g in fix.groupby("window_id", sort=False):
        turn, e, me = dev.turn[wid], ex.loc[wid], wins[wins.window_id == wid].iloc[0]
        t = turn.t
        sign = np.sign(turn.steer); cross = t[1:][sign[1:] * sign[:-1] < 0]
        near = np.zeros(len(t), bool)
        for tc in cross:
            near |= np.abs(t - tc) <= 0.5
        rate = np.abs(np.gradient(turn.steer, t))
        rel = t - t[me.run_i] if me.run_s >= merit.SLIDE_S else np.full(len(t), np.nan)
        parts.append(pd.DataFrame(dict(reversal=near, steer_rate=rate, rel=rel, throttle=np.asarray(e.throttle, float), brake=np.asarray(e.brake, float),
                                       steer=turn.steer), index=g.index))
    fix = fix.join(pd.concat(parts))
    fix["e_V1"] = fix.v1 - fix.yaw
    for arm in ARMS:
        fix["e_" + arm] = fix.v1 + fix[arm] - fix.yaw
    cols = ["V1"] + ARMS
    per = fix.assign(**{c: fix["e_" + c] ** 2 for c in cols}).groupby("window_id")[cols].sum(min_count=1)
    t = wins.merge(per, left_on="window_id", right_index=True)
    out = []

    def say(*a):
        line = " ".join(str(x) for x in a)
        print(line); out.append(line)

    say(f"turns {len(t)}, dates {t.date.nunique()}, fixes {len(fix)}; windows without rpm {int((~t.has_rpm).sum())}, without gear {int((~t.has_gear).sum())}")
    # --- V1 reproduced
    m = merit.merit(t.rename(columns={"V1": "sse"}))
    say("\n== V1 re-simulated (must be 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4):", " / ".join(f"{v:.1f}" for v in m.pct))
    if not debug:
        chair = pd.read_pickle(L.C / "chair_target_dc.pkl").set_index("window_id").sse
        say("largest |sse - chair_target_dc.sse| over turns:", float((t.set_index("window_id").V1 - chair).abs().max()))
    # --- figure rows
    rows = {"all": t.index == t.index, **{k: (t.kind == k).to_numpy() for k in merit.KINDS}, "gripping": (t.group == "gripping").to_numpy(),
            "sliding": (t.group == "sliding").to_numpy(), "runs 0.3 s or more": (t.counter_s >= 0.3 - 1e-9).to_numpy(),
            "runs 0.12 to 0.3 s": ((t.counter_s >= merit.SLIDE_S - 1e-9) & (t.counter_s < 0.3 - 1e-9)).to_numpy(),
            "direction change, flagged": ((t.kind == "direction change") & (t.group == "sliding")).to_numpy(),
            "direction change, not flagged": ((t.kind == "direction change") & (t.group == "gripping")).to_numpy()}
    official = {c: merit.merit(t.rename(columns={c: "sse"})).pct for c in cols if t[c].notna().all()}
    live = [c for c in cols if t[c].notna().all()]
    level, diff, gaps, counts = {}, {}, {}, {}
    for name, mask in rows.items():
        d = t[mask]
        if not len(d):
            continue
        rng = np.random.default_rng(L.SEED)
        point, res = boot(d, live, rng)
        one = merit._one(d.rename(columns={"V1": "sse"}), "sse")
        assert abs(one["pct"] - point[0]) < 1e-9
        if name in official["V1"].index:
            for i, c in enumerate(live):
                assert abs(official[c][name] - point[i]) < 1e-9, (name, c)
        counts[name] = dict(turns=len(d), dates=d.date.nunique(), fixes=int(d.samples.sum()),
                            **{f"pooled {c}": 100 * np.sqrt(d[c].sum() / d.yaw2.sum()) for c in live})
        level[name] = {c: f"{point[i]:.1f} {ci(res[:, i])}" for i, c in enumerate(live)}
        diff[name] = {c: f"{point[i] - point[0]:+.2f} {ci2(res[:, i] - res[:, 0])}" for i, c in enumerate(live) if c != "V1"}
        ix = {c: i for i, c in enumerate(live)}
        gaps[name] = {f"{b} - {a}": f"{point[ix[b]] - point[ix[a]]:+.2f} {ci2(res[:, ix[b]] - res[:, ix[a]])}"
                      for a, b in (("T0", "T1"), ("T1", "T2"), ("T2", "loco"), ("T0", "T2")) if a in ix and b in ix}
    say("\n== Figure by row, % of turn rate, with a 95% interval from a bootstrap over dates (2,000 resamples)")
    say(pd.DataFrame(level).T.to_string())
    say("\n== Turns, dates, fixes and the value pooled over fixes")
    say(pd.DataFrame(counts).T.round(1).to_string())
    say("\n== Paired difference against V1 on the same turns (arm minus V1), bootstrap over dates")
    say(pd.DataFrame(diff).T.to_string())
    say("\n== Gain between tiers (second minus first; negative = the second is better), bootstrap over dates")
    say(pd.DataFrame(gaps).T.to_string())
    say("\n== All turns by rotation")
    say(pd.DataFrame({k: {c: merit._one(d, c)["pct"] for c in live} for k, d in t.groupby("rotation")}).round(1).to_string())
    say("\n== Reading (numerics, as amended): all turns at or below 14 / 12 / 10 on check dates")
    for c in live[1:4]:
        v = official[c]["all"]
        say(f"  {c}: all {v:.1f}; gripping {official[c]['gripping']:.1f} with sliding {official[c]['sliding']:.1f};", "at or below 14:", v <= 14, "| 12:", v <= 12, "| 10:", v <= 10)
    # --- capacity
    say("\n== Capacity fixed on the inner split (fit dates only)")
    cap = []
    for (arm, k), info in sorted(logs.items()):
        if "chosen" in info:
            cap.append(dict(arm=arm, rotation=k, features=info["features"], leaves=info["chosen"]["config"]["num_leaves"], min_leaf=info["chosen"]["config"]["min_data_in_leaf"],
                            rounds=info["chosen"]["rounds"], inner_removed_pct=100 * info["inner_removed"], fit_fixes=info["fit_rows"], seconds=info["seconds"],
                            **{f"gain {tier}": info["gain_by_tier"][tier] for tier in ("T0", "T1", "T2")}))
    say(pd.DataFrame(cap).round(2).to_string(index=False))
    for arm in ("T0", "T1", "T2"):
        if (arm, 1) in logs:
            say(f"  top features {arm}, rotation 1:", list(logs[arm, 1]["top_features"].items())[:10])
    # --- controls
    say("\n== Control 1, known change: target = V1 with rear stiffness 25 minus V1; T0 features")
    fix["d1"] = fix.v1k - fix.v1
    grp = fix.window_id.map(mw.group)
    def recovered(d, target, pred):
        return 100 * (1 - ((d[pred] - d[target]) ** 2).sum() / (d[target] ** 2).sum())
    if fix.c1.notna().any():
        line = {"all": recovered(fix, "d1", "c1"), **{f"rotation {k}": recovered(d, "d1", "c1") for k, d in fix.groupby(fix.window_id.map(t.set_index("window_id").rotation))},
                "gripping": recovered(fix[grp == "gripping"], "d1", "c1"), "sliding": recovered(fix[grp == "sliding"], "d1", "c1")}
        say("  share of the squared difference recovered on check fixes, %:", {k: round(v, 1) for k, v in line.items()})
        say(f"  rms of the difference {np.sqrt((fix.d1 ** 2).mean()):.2f} deg/s; rms left {np.sqrt(((fix.c1 - fix.d1) ** 2).mean()):.2f} deg/s"
            f" ({100 * (1 - np.sqrt(((fix.c1 - fix.d1) ** 2).mean() / (fix.d1 ** 2).mean())):.1f}% of the rms recovered); pass at 90% of the squared difference:", line["all"] >= 90)
    say("\n== Control 2, placebo: every window gets the features of another window of its date (another lap, over 100 m away)")
    if "placebo" in live:
        say("  all turns:", level["all"]["placebo"], "| against V1:", diff["all"]["placebo"], "| gripping", diff["gripping"]["placebo"], "| sliding", diff["sliding"]["placebo"],
            "| fallbacks in the partner draw:", [logs["placebo", k].get("partner_fallbacks") for k in ks])
    say("\n== Control 3, held out by circuit (T2 features, capacity of T2): fit on the rotation's fit dates at the other circuits")
    if "loco" in live:
        say("  rows:", {r: level[r]["loco"] for r in ("all", "gripping", "sliding", "runs 0.3 s or more") if r in level})
        say("  against V1:", {r: diff[r]["loco"] for r in ("all", "gripping", "sliding", "runs 0.3 s or more") if r in diff})
        say("  against T2:", {r: gaps[r]["loco - T2"] for r in ("all", "gripping", "sliding", "runs 0.3 s or more") if r in gaps})
        bc = {}
        for c, d in t.groupby("circuit"):
            bc[c] = dict(turns=len(d), dates=d.date.nunique(), **{a: merit._one(d, a)["pct"] for a in ("V1", "T2", "loco")})
        say(pd.DataFrame(bc).T.round(1).to_string())
        say("  training sets:", {k: logs["loco", k]["circuits"] for k in ks})
    say("\n== Control 4, slides: target = V1 with rear grip 1.35 minus V1; T0 features; turns with an extreme or nonfinite simulation left out")
    if fix.c4.notna().any():
        fix["d4"] = fix.v1g - fix.v1
        tw = t.set_index("window_id")
        usable = (tw.g_finite & ~tw.g_extreme)
        simslide = usable & ((tw.g_run_s >= merit.SLIDE_S - 1e-9) | (tw.g_beta_max > 8))
        say(f"  check turns {len(tw)}: nonfinite {int((~tw.g_finite).sum())}, extreme {int(tw.g_extreme.sum())}, usable {int(usable.sum())};"
            f" simulated slide (opposing run of 0.12 s or more, or sideslip over 8 deg) among usable {int(simslide.sum())}"
            f" ({int((simslide & (tw.group == 'sliding')).sum())} on measured sliding turns, {int((simslide & (tw.group == 'gripping')).sum())} on gripping turns);"
            f" extremes on measured sliding turns {int((tw.g_extreme & (tw.group == 'sliding')).sum())} of {int((tw.group == 'sliding').sum())}")
        u = fix[fix.window_id.map(usable) & fix.c4.notna()]
        ss = u[u.window_id.map(simslide)]
        res = {"usable turns": recovered(u, "d4", "c4"), "simulated-slide turns": recovered(ss, "d4", "c4"),
               "simulated-slide turns that are measured sliding": recovered(ss[ss.window_id.map(tw.group) == "sliding"], "d4", "c4"),
               "usable turns without a simulated slide": recovered(u[~u.window_id.map(simslide)], "d4", "c4")}
        say("  share of the squared difference recovered on check fixes, %:", {k: round(v, 1) for k, v in res.items()})
        say(f"  rms of the difference on simulated-slide turns {np.sqrt((ss.d4 ** 2).mean()):.2f} deg/s, left {np.sqrt(((ss.c4 - ss.d4) ** 2).mean()):.2f} deg/s;"
            f" pass at 50% on simulated-slide turns:", res["simulated-slide turns"] >= 50)
        # the frozen flag on the box's yaw against the flag on the simulated yaw
        hits, miss, false, err = 0, 0, 0, []
        for wid, g in u.groupby("window_id", sort=False):
            steer = g.steer.to_numpy()
            ref_s, ref_i = L.run_of(steer, g.v1g.to_numpy()); got_s, got_i = L.run_of(steer, (g.v1 + g.c4).to_numpy())
            if ref_s >= merit.SLIDE_S - 1e-9:
                if got_s >= merit.SLIDE_S - 1e-9 and abs(got_i - ref_i) * 0.04 <= 0.5:
                    hits += 1; err.append((got_i - ref_i) * 0.04)
                else:
                    miss += 1
            elif got_s >= merit.SLIDE_S - 1e-9:
                false += 1
        say(f"  frozen flag on the box's yaw against the flag on the simulated yaw: hits {hits}, misses {miss}, false alarms {false};"
            f" onset error of hits (s), quartiles {np.round(np.percentile(err, [25, 50, 75]), 2).tolist() if err else None}")
    # --- where the removed error sits
    tiers = [a for a in ("T0", "T1", "T2") if a in live]
    def where(d, by, title):
        g = d.groupby(by, observed=True)
        tab = pd.DataFrame({"fixes %": 100 * g.size() / len(d), "V1 squared error %": 100 * g.apply(lambda x: (x.e_V1 ** 2).sum()) / (d.e_V1 ** 2).sum(),
                            "V1 rms deg/s": g.apply(lambda x: np.sqrt((x.e_V1 ** 2).mean())), "V1 mean error": g.e_V1.mean() if False else g.apply(lambda x: (x.e_V1 * np.sign(x.yaw)).mean()),
                            **{f"removed by {a} %": g.apply(lambda x, a=a: 100 * (1 - (x["e_" + a] ** 2).sum() / (x.e_V1 ** 2).sum())) for a in tiers},
                            **{f"share of {a}'s removal %": 100 * g.apply(lambda x, a=a: (x.e_V1 ** 2).sum() - (x["e_" + a] ** 2).sum()) / ((d.e_V1 ** 2).sum() - (d["e_" + a] ** 2).sum()) for a in tiers}})
        say(f"\n-- {title} ({len(d)} fixes; squared error removed overall: " + ", ".join(f"{a} {100 * (1 - (d['e_' + a] ** 2).sum() / (d.e_V1 ** 2).sum()):.1f}%" for a in tiers) + ")")
        say(tab.round(1).to_string())
    fix["group"] = grp
    fix["kind"] = fix.window_id.map(mw.kind)
    fix["run"] = fix.window_id.map(mw.counter_s)
    say("\n== Where the removed error sits (pooled squared error over check fixes; 'V1 mean error' is model minus measured along the measured turn direction)")
    where(fix, "group", "all fixes by flag")
    tb = pd.cut(fix.tau, [-1, 0.5, 1, 2, 4, 8, 1e9], labels=["0 to 0.5 s", "0.5 to 1", "1 to 2", "2 to 4", "4 to 8", "over 8"])
    where(fix[fix.group == "gripping"], tb[fix.group == "gripping"], "gripping turns by time since the window start")
    where(fix[fix.group == "sliding"], tb[fix.group == "sliding"], "sliding turns by time since the window start")
    rb = pd.cut(fix.rel, [-1e9, -1, -0.5, 0, 0.5, 1, 2, 1e9], right=False, labels=["before -1 s", "-1 to -0.5", "-0.5 to 0", "0 to 0.5", "0.5 to 1", "1 to 2", "after 2"])
    long = (fix.group == "sliding") & (fix.run >= 0.3 - 1e-9); short = (fix.group == "sliding") & ~long
    where(fix[fix.group == "sliding"], rb[fix.group == "sliding"], "sliding turns by time from the start of the flag's longest opposing run")
    where(fix[long], rb[long], "runs of 0.3 s or more, same clock")
    where(fix[short], rb[short], "runs of 0.12 to 0.3 s, same clock")
    dc = fix.kind == "direction change"
    where(fix[dc], np.where(fix.reversal[dc], "within 0.5 s of a steering reversal", "elsewhere"), "direction changes")
    where(fix[dc & (fix.group == "gripping")], np.where(fix.reversal[dc & (fix.group == "gripping")], "within 0.5 s of a steering reversal", "elsewhere"), "direction changes without the flag")
    gr = fix.group == "gripping"
    ctx = np.select([fix.brake > 5, fix.throttle > 0.6, (fix.throttle < 0.2) & (fix.brake <= 0)], ["brake over 5 bar", "throttle over 0.6", "coasting (throttle under 0.2, no brake)"], "other")
    where(fix[gr], ctx[gr], "gripping turns by pedal state")
    where(fix[gr], np.where(fix.steer_rate[gr] > 60, "steering rate over 60 deg/s", "under 60 deg/s"), "gripping turns by steering rate")
    where(fix[gr], fix.kind[gr], "gripping turns by type")
    # --- diagnostics asked of model arms that also apply to a learner: the gate and the flag's confusion table
    if not debug:
        formula = pd.concat([pd.read_pickle(L.C / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")["check"][["window_id", "sse_formula"]] for k in ks])
        tg = t.merge(formula, on="window_id")
        say("\n== Gate (diagnostic; the learner is not a candidate): arm minus formula, deg/s, mean over dates of the per-date RMSE difference; limit +0.25")
        gate = {}
        for c in live:
            p = h.paired(tg.assign(sse=tg[c]))["mean"]
            nf = tg[~((tg.kind == "direction change") & (tg.group == "sliding"))]
            p["direction change, not flagged"] = h.paired(nf.assign(sse=nf[c]))["mean"]["direction change"]
            gate[c] = p
        say(pd.DataFrame(gate).round(2).to_string())
    say("\n== Frozen flag applied to each arm's yaw against the measured flag (hit: a run of 0.12 s or more starting within 0.5 s of the measured one)")
    conf = {}
    for c in live:
        hits, miss, false, err = 0, 0, 0, []
        hit_long, n_long = 0, 0
        for wid, g in fix.groupby("window_id", sort=False):
            me = mw.loc[wid]
            steer = g.steer.to_numpy()
            ref_s, ref_i = L.run_of(steer, g.yaw.to_numpy()); got_s, got_i = L.run_of(steer, (g.yaw + g["e_" + c]).to_numpy())
            if me.group == "sliding":
                ok = got_s >= merit.SLIDE_S - 1e-9 and abs(got_i - ref_i) * 0.04 <= 0.5
                hits += ok; miss += not ok
                if ok:
                    err.append((got_i - ref_i) * 0.04)
                if me.counter_s >= 0.3 - 1e-9:
                    n_long += 1; hit_long += ok
            elif got_s >= merit.SLIDE_S - 1e-9:
                false += 1
        q = np.round(np.percentile(err, [25, 50, 75]), 2).tolist() if err else [np.nan] * 3
        conf[c] = dict(hits=hits, misses=miss, false_alarms=false, hits_long_runs=hit_long, long_runs=n_long, onset_q25=q[0], onset_median=q[1], onset_q75=q[2])
    say(pd.DataFrame(conf).T.to_string())
    (W.parent / ("out_score_debug.txt" if debug else "out_score.txt")).write_text("\n".join(out) + "\n")
    t.drop(columns=["row0"]).to_csv(W.parent / ("per_window_debug.csv" if debug else "per_window.csv"), index=False)


if __name__ == "__main__":
    main("debug" in sys.argv)
