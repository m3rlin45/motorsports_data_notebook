"""Y4 tables (the frozen header's list, 1 to 8) from eval/*.pkl and fits.jsonl. Read-only; writes nothing but its print-out."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE))
import y4  # noqa: E402
from y4 import c, h, merit  # noqa: E402

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 300)
ROTATIONS = (1, 2, 3)
ARMS = [a for a in ("V1", "Y4-i", "Y4-ii") if all((HERE / "eval" / f"{a}_r{k}.pkl").exists() for k in ROTATIONS)]
E = {a: {k: pd.read_pickle(HERE / "eval" / f"{a}_r{k}.pkl") for k in ROTATIONS} for a in ARMS}
T = {a: pd.concat([E[a][k]["check"].assign(rotation=k) for k in ROTATIONS], ignore_index=True) for a in ARMS}
W = merit.windows().set_index("window_id")
DEV = y4.load()
TURN = DEV.set_index("window_id").turn
print("arms with all three evaluations:", ARMS, "| turns", {a: len(T[a]) for a in ARMS})
for a in ARMS:
    assert list(T[a].window_id) == list(T["V1"].window_id)
ids = T["V1"].window_id.to_numpy()
meta = W.loc[ids].reset_index()
SUBSETS = {
    "all": np.ones(len(meta), bool),
    **{kind: (meta.kind == kind).to_numpy() for kind in merit.KINDS},
    "gripping": (meta.group == "gripping").to_numpy(),
    "sliding": (meta.group == "sliding").to_numpy(),
    "runs of 0.3 s or more": (meta.counter_s >= 0.3 - 1e-9).to_numpy(),
    "runs of 0.12 to 0.3 s": ((meta.counter_s >= merit.SLIDE_S) & (meta.counter_s < 0.3 - 1e-9)).to_numpy(),
    "direction change, unflagged": ((meta.kind == "direction change") & (meta.group == "gripping")).to_numpy(),
    "direction change, flagged": ((meta.kind == "direction change") & (meta.group == "sliding")).to_numpy(),
}
assert SUBSETS["runs of 0.3 s or more"].sum() == 136 and SUBSETS["runs of 0.12 to 0.3 s"].sum() == 252 and SUBSETS["sliding"].sum() == 388
DATES = np.array(sorted(meta.date.unique()))
date_index = meta.date.map({d: i for i, d in enumerate(DATES)}).to_numpy()


def per_date(mask, values):
    return np.bincount(date_index[mask], weights=values[mask], minlength=len(DATES))


def figure(rm, ry):
    """The figure's form from per-date RMSE and RMS yaw arrays (nan where the date has no such turn)."""
    return 100 * np.nanmean(rm, axis=-1) / np.nanmean(ry, axis=-1)


def rows_table(column="sse", arms=None, title=""):
    arms = ARMS if arms is None else arms
    rng = np.random.default_rng(4)
    draws = rng.integers(0, len(DATES), size=(2000, len(DATES)))
    out = []
    for name, mask in SUBSETS.items():
        n = per_date(mask, meta.samples.to_numpy(float))
        with np.errstate(invalid="ignore", divide="ignore"):
            ry = np.sqrt(per_date(mask, meta.yaw2.to_numpy()) / n)
            rm = {a: np.sqrt(per_date(mask, T[a][column].to_numpy()) / n) for a in arms}
        row = dict(row=name, turns=int(mask.sum()), dates=int((n > 0).sum()))
        for a in arms:
            level = figure(rm[a], ry)
            check = merit._one(meta[mask].assign(**{column: T[a][column].to_numpy()[mask]}), column)["pct"]
            assert abs(level - check) < 1e-9, (name, a, level, check)
            boot = figure(rm[a][draws], ry[draws])
            row[a] = level
            row[a + " lo"], row[a + " hi"] = np.nanpercentile(boot, [2.5, 97.5])
            row[a + " pooled"] = 100 * np.sqrt(T[a][column].to_numpy()[mask].sum() / meta.yaw2.to_numpy()[mask].sum())
            if a != "V1" and "V1" in arms:
                diff = boot - figure(rm["V1"][draws], ry[draws])
                row[a + " - V1"] = level - figure(rm["V1"], ry)
                row[a + " d lo"], row[a + " d hi"] = np.nanpercentile(diff, [2.5, 97.5])
        out.append(row)
    out = pd.DataFrame(out).set_index("row")
    print("\n" + title)
    print(out.round(2).to_string())
    return out


print("\n=== TABLE 1. Rows (figure's form), 95% bootstrap interval over the 27 dates, pooled value, paired difference against V1 ===")
for a in ARMS:
    print("merit.merit,", a); print(merit.merit(T[a]).round(2).to_string())
ROWS = rows_table(title="levels, intervals, pooled values and paired differences (lo / hi = 2.5 / 97.5%; d = arm minus V1)")
print("\nper rotation (merit.merit on that rotation's check dates): all / gripping / sliding")
for a in ARMS:
    for k in ROTATIONS:
        m = merit.merit(T[a][T[a].rotation == k])
        print(f"   {a:6s} r{k}: {m.pct['all']:.2f} / {m.pct['gripping']:.2f} / {m.pct['sliding']:.2f}   (direction change {m.pct['direction change']:.2f}; turns {int(m.turns['all'])}, sliding {int(m.turns['sliding'])})")

print("\n=== TABLE 2. Gate: per-date RMSE of the model minus the formula's, deg/s (mean, se, dates, share of dates below zero); limit +0.25 ===")
gate_rows = {**{kind: SUBSETS[kind] for kind in merit.KINDS}, "direction change, unflagged": SUBSETS["direction change, unflagged"], "direction change, flagged": SUBSETS["direction change, flagged"]}
for a in ARMS:
    out = []
    for name, mask in gate_rows.items():
        n = per_date(mask, meta.samples.to_numpy(float))
        with np.errstate(invalid="ignore", divide="ignore"):
            d = np.sqrt(per_date(mask, T[a].sse.to_numpy()) / n) - np.sqrt(per_date(mask, T[a].sse_formula.to_numpy()) / n)
        d = d[np.isfinite(d)]
        out.append(dict(row=name, mean=d.mean(), se=d.std(ddof=1) / np.sqrt(len(d)), dates=len(d), below=float((d < 0).mean()), within=bool(d.mean() <= 0.25)))
    print(a); print(pd.DataFrame(out).set_index("row").round(3).to_string())

print("\n=== TABLE 3. Fits ===")
fits = {}
path = HERE / "fits.jsonl"
if path.exists():
    for line in path.read_text().splitlines():
        r = json.loads(line)
        fits.setdefault((r["arm"], r["rotation"]), []).append(r)
for a in ARMS:
    for k in ROTATIONS:
        if a == "V1":
            print(f"V1 r{k} (saved):", {p[-1]: [round(float(v), 4) for v in x] for p, x in E[a][k]["xs"].items()})
            continue
        group = sorted(fits[(a, k)], key=lambda r: r["cost"])
        best = group[0]
        layout = best["layout"]
        print(f"\n{a} r{k}: starts {len(group)}; selected start {best['start']}; values", {n: round(v, 4) for n, v in best["values"].items()})
        for r in group:
            print(f"   start {r['start']} (s0 start {r['start_theta'][2]}): objective {r['rmse']:.4f} s0 {r['values']['s0']:.4f} ratio {r['values']['ratio']:.3f} delay {r['values']['delay']:.4f} nfev {r['nfev']} status {r['status']} {r['seconds']:.0f} s")
        within = [r for r in group if r["rmse"] <= best["rmse"] * 1.01]
        hits = [layout[i] for i in h.at_bounds(best["theta"], best["lower"], best["upper"])]
        def ranges(g):
            th = np.array([r["theta"] for r in g])
            o = {"objective": max(r["rmse"] for r in g) / min(r["rmse"] for r in g) - 1}
            for i, n in enumerate(layout):
                o[n] = float(np.ptp(th[:, i])) if n == "delay" else float(np.ptp(th[:, i]) / np.mean(th[:, i]))
            return {n: round(v, 4) for n, v in o.items()}
        print("   within 1% of the best:", len(within), "of", len(group), "| at the evaluation budget:", sum(r["status"] == 0 for r in group), "| third best within 1%:", len(group) >= 3 and group[2]["rmse"] <= 1.01 * best["rmse"])
        print("   values at bounds (selected):", hits, "| any start at a bound:", sorted({layout[i] for r in group for i in h.at_bounds(r["theta"], r["lower"], r["upper"])}))
        print("   ranges over the best three (relative; delay in s):", ranges(group[:3]))
        print("   ranges over starts within 1%:", ranges(within))
        print("   s0 over the eight starts: min", round(min(r["values"]["s0"] for r in group), 4), "max", round(max(r["values"]["s0"] for r in group), 4))

print("\n=== TABLE 4. Extremes (|sideways speed| > forward speed) and nonfinite runs, by group; the sliding row under +-10% ===")
variants = ["", "_ratio_0.9", "_ratio_1.1", "_front_grip_0.9", "_front_grip_1.1"]
grp = meta.group.to_numpy()
for a in ARMS:
    out = {}
    for v in variants:
        out["check" + (v or " at the fit")] = {g: int(T[a]["extreme" + v].to_numpy()[grp == g].sum()) for g in ("gripping", "sliding")} | {"nonfinite": int(T[a]["nonfinite" + v].sum())}
    if a != "V1":
        tr = pd.concat([E[a][k]["train"] for k in ROTATIONS], ignore_index=True)
        tg = W.group.loc[tr.window_id].to_numpy()
        for v in variants:
            out["fit frames" + (v or " at the fit")] = {g: int(tr["extreme" + v].to_numpy()[tg == g].sum()) for g in ("gripping", "sliding")} | {"nonfinite": int(tr["nonfinite" + v].sum())}
        print(a, "fit-frame turns (three rotations, a date is in two):", len(tr), {g: int((tg == g).sum()) for g in ("gripping", "sliding")})
    print(a); print(pd.DataFrame(out).T.to_string())
    line = {}
    for v in variants:
        m = merit.merit(T[a], "sse" + v)
        line[v or "at the fit"] = (round(float(m.pct["all"]), 2), round(float(m.pct["gripping"]), 2), round(float(m.pct["sliding"]), 2))
    print("   all / gripping / sliding under each change:", line)
    base = line["at the fit"][2]
    print("   sliding row moves by more than 3 (a fit on a cliff):", {v: round(x[2] - base, 2) for v, x in line.items() if abs(x[2] - base) > 3} or "no")

print("\n=== TABLE 5. Confusion: the frozen flag on the simulated yaw against the measured flag ===")


def runs_of(steer, yaw):
    counter = (np.abs(steer) > 20) & (np.abs(yaw) > 8) & (np.sign(steer) != np.sign(yaw))
    out, start = [], None
    for i, f in enumerate(counter):
        if f and start is None:
            start = i
        if not f and start is not None:
            out.append((start, i - start)); start = None
    if start is not None:
        out.append((start, len(counter) - start))
    return out


CONF = {}
for a in ARMS:
    rec = []
    for wid, pred, beta in zip(T[a].window_id, T[a].pred, T[a].beta):
        turn = TURN[wid]
        sim = [(s, n) for s, n in runs_of(turn.steer, pred) if n * 0.04 >= merit.SLIDE_S - 1e-9]
        row = dict(window_id=wid, sim_flag=bool(sim), beta_max=float(np.max(np.abs(beta))), sim_longest=max([n for _, n in sim], default=0) * 0.04)
        if W.group[wid] == "sliding":
            meas = runs_of(turn.steer, turn.yaw)
            longest = max(n for _, n in meas)
            start = next(s for s, n in meas if n == longest)
            near = [turn.t[s] - turn.t[start] for s, _ in sim if abs(turn.t[s] - turn.t[start]) <= 0.5 + 1e-9]
            row["hit"] = bool(near)
            row["onset_error"] = min(near, key=abs) if near else np.nan
            row["meas_start"] = start
        rec.append(row)
    CONF[a] = pd.DataFrame(rec).set_index("window_id")
    cf = CONF[a].join(W[["group", "counter_s", "kind"]])
    sl, gr = cf[cf.group == "sliding"], cf[cf.group == "gripping"]
    print(f"\n{a}: sliding turns {len(sl)}: hit {int(sl.hit.sum())}, miss {int((~sl.hit.astype(bool)).sum())} (of the misses, a simulated run elsewhere in the turn: {int((sl.sim_flag & ~sl.hit.astype(bool)).sum())}); gripping turns {len(gr)}: false alarm {int(gr.sim_flag.sum())} ({100 * gr.sim_flag.mean():.2f}%)")
    for name, m in (("runs of 0.3 s or more", sl.counter_s >= 0.3 - 1e-9), ("runs of 0.12 to 0.3 s", sl.counter_s < 0.3 - 1e-9)):
        print(f"   {name}: {int(m.sum())} turns, hit {int(sl.hit[m].sum())}")
    if sl.hit.any():
        e = sl.onset_error.dropna()
        print(f"   onset error of hits (simulated minus measured start, s): quartiles {np.round(e.quantile([.25, .5, .75]).to_numpy(), 2)}, mean {e.mean():+.2f}, within 0.12 s: {int((e.abs() <= 0.12 + 1e-9).sum())} of {len(e)}")
    print("   false alarms by turn type:", gr[gr.sim_flag].kind.value_counts().to_dict())
    for g, d in (("gripping", gr), ("sliding", sl)):
        print(f"   largest simulated sideslip angle, {g}: median {d.beta_max.median():.2f} deg, 90% {d.beta_max.quantile(.9):.2f}, 99% {d.beta_max.quantile(.99):.2f}, max {d.beta_max.max():.1f}; above 5 deg: {int((d.beta_max > 5).sum())}, above 10 deg: {int((d.beta_max > 10).sum())}")

print("\n=== TABLE 6. The kill's gain: gripping turns, live fixes, calibration (ii)'s slip; gain = sum(model x gyro) / sum(gyro^2) ===")
ref = "Y4-ii" if "Y4-ii" in ARMS else "V1"   # V1's evaluation was saved with calibration (ii)'s slip of the same rotation
grip_ids = [w for w in ids if W.group[w] == "gripping"]
pos = {w: i for i, w in enumerate(ids)}
slip = np.concatenate([T[ref].slip[pos[w]] for w in grip_ids]); live = np.concatenate([T[ref].live[pos[w]] for w in grip_ids])
gyro = np.concatenate([TURN[w].yaw for w in grip_ids])
if "Y4-ii" in ARMS:
    assert all(np.array_equal(T["V1"].slip[i], T["Y4-ii"].slip[i]) for i in range(0, len(ids), 50))
bands = {"positive slip over 2% (the kill's cut)": (0.02, 9), "2 to 5%": (0.02, 0.05), "5 to 10%": (0.05, 0.10), "over 10%": (0.10, 9), "within 2%": (-0.02, 0.02),
         "negative slip beyond -2%": (-9, -0.02), "-2 to -5%": (-0.05, -0.02), "beyond -5%": (-9, -0.05)}
out = []
for name, (lo, hi) in bands.items():
    m = live & (slip > lo) & (slip <= hi)
    row = dict(cut=name, fixes=int(m.sum()), share=100 * m.sum() / len(m))
    for a in ARMS:
        p = np.concatenate([T[a].pred[pos[w]] for w in grip_ids])
        row[a + " gain"] = float((p[m] * gyro[m]).sum() / (gyro[m] ** 2).sum())
        row[a + " %"] = 100 * float(np.sqrt(((p[m] - gyro[m]) ** 2).sum() / (gyro[m] ** 2).sum()))
    out.append(row)
m = ~live
row = dict(cut="not live (held or zero)", fixes=int(m.sum()), share=100 * m.mean())
for a in ARMS:
    p = np.concatenate([T[a].pred[pos[w]] for w in grip_ids])
    row[a + " gain"] = float((p[m] * gyro[m]).sum() / (gyro[m] ** 2).sum()); row[a + " %"] = 100 * float(np.sqrt(((p[m] - gyro[m]) ** 2).sum() / (gyro[m] ** 2).sum()))
out.append(row)
GAIN = pd.DataFrame(out).set_index("cut")
print(GAIN.round(3).to_string())

print("\n=== TABLE 7. The slip signal ===")
check_rot = {}
for k in ROTATIONS:
    for wid in E["V1"][k]["check"].window_id:
        check_rot[wid] = k
sid = DEV.set_index("window_id").sid
for cal, label in ((1, "calibration (i)"), (2, "calibration (ii)")):
    per = {}
    src = {}
    nlive = ntot = 0
    for wid in ids:
        tab = y4.TABLES[check_rot[wid]]
        ch = tab.ch[wid]
        ratio, source = tab._ratios(cal, W.period[wid], sid[wid], ch["gear"])
        m = ch["light"] & np.isfinite(ratio)
        s = ch["rho"][m] / ratio[m] - 1
        for g in np.unique(ch["gear"][m]):
            per.setdefault((sid[wid], int(g)), []).append(ch["rho"][m & (ch["gear"] == g)] / ratio[m & (ch["gear"] == g)] - 1)
        for code, n in zip(*np.unique(source[ch["gear"] >= 1], return_counts=True)):
            src[int(code)] = src.get(int(code), 0) + int(n)
        nlive += int(tab.live[cal][wid].sum()); ntot += len(ch["gear"])
    sess = {}
    for (s_, g), v in per.items():
        sess.setdefault(s_, []).append(np.concatenate(v))
    med = pd.Series({s_: float(np.median(np.concatenate(v))) for s_, v in sess.items() if sum(len(x) for x in v) >= y4.MIN_CELL})
    cell = pd.Series({key: float(np.median(np.concatenate(v))) for key, v in per.items() if sum(len(x) for x in v) >= y4.MIN_CELL})
    scat = pd.Series({key: float(np.subtract(*np.quantile(np.concatenate(v), [.95, .05]))) for key, v in per.items() if sum(len(x) for x in v) >= y4.MIN_CELL})
    print(f"{label}: zero check on check sessions' calibration fixes. Sessions with 50 fixes or more: {len(med)} of {len(sess)}")
    print(f"   median slip per session: min {med.min():+.4f}, 5% {med.quantile(.05):+.4f}, median {med.median():+.4f}, 95% {med.quantile(.95):+.4f}, max {med.max():+.4f}; |median| over 1%: {int((med.abs() > 0.01).sum())}, over 2%: {int((med.abs() > 0.02).sum())}")
    print(f"   median slip per session and gear ({len(cell)} cells): min {cell.min():+.4f}, 5% {cell.quantile(.05):+.4f}, 95% {cell.quantile(.95):+.4f}, max {cell.max():+.4f}; |median| over 1%: {int((cell.abs() > 0.01).sum())}, over 2%: {int((cell.abs() > 0.02).sum())}")
    print(f"   scatter inside a session and gear (5 to 95%): median over cells {scat.median():.4f}")
    names = {1: {0: "period and gear", 1: "gear only", -1: "none"}, 2: {0: "session and gear", 1: "session constant x (i)", 2: "(i)", -1: "none"}}[cal]
    tot = sum(src.values())
    print("   source of the ratio, fixes in a gear:", {names[c_]: f"{100 * n / tot:.2f}%" for c_, n in sorted(src.items())}, "| live share of all check fixes:", round(100 * nlive / ntot, 1), "%")
gear0 = sum(int((y4.TABLES[check_rot[w]].ch[w]["gear"] == 0).sum()) for w in ids); total = int(meta.samples.sum())
print(f"gear channel at 0: {100 * gear0 / total:.1f}% of check fixes")
# coverage before long runs, calibration (ii)
rec = []
for wid in ids[SUBSETS["sliding"]]:
    i = pos[wid]; turn = TURN[wid]; start = int(CONF["V1"].meas_start[wid])
    m = (turn.t >= turn.t[start] - 1.0 - 1e-9) & (turn.t <= turn.t[start] + 1e-9)
    lv, sl_ = T[ref].live[i][m], T[ref].slip[i][m]
    rec.append(dict(window_id=wid, long=bool(W.counter_s[wid] >= 0.3 - 1e-9), live_share=float(lv.mean()), any_live=bool(lv.any()),
                    slip_max=float(sl_[lv].max()) if lv.any() else np.nan, gear0_share=float((y4.TABLES[check_rot[wid]].ch[wid]["gear"][m] == 0).mean())))
PRE = pd.DataFrame(rec).set_index("window_id")
for name, d in (("runs of 0.3 s or more", PRE[PRE.long]), ("runs of 0.12 to 0.3 s", PRE[~PRE.long])):
    print(f"second before the measured onset, {name} ({len(d)} turns): live share of fixes {100 * d.live_share.mean():.0f}%; turns with a live fix {int(d.any_live.sum())}; gear channel at 0 in {100 * d.gear0_share.mean():.0f}% of those fixes; "
          f"largest live slip over 5%: {int((d.slip_max > 0.05).sum())} ({100 * (d.slip_max > 0.05).sum() / len(d):.0f}%), over 10%: {int((d.slip_max > 0.10).sum())} ({100 * (d.slip_max > 0.10).sum() / len(d):.0f}%), median {d.slip_max.median():+.3f}")
print("how deep the cut goes: share of fixes with k under 0.9 / 0.7 / 0.55, and turns whose smallest k is under 0.7 / 0.55")
for a in ARMS:
    if a == "V1":
        continue
    for g in ("gripping", "sliding"):
        kk = [T[a].k[pos[w]] for w in ids[SUBSETS[g]]]
        allk = np.concatenate(kk); mins = np.array([x.min() for x in kk])
        print(f"   {a} {g}: {100 * (allk < 0.9).mean():.2f}% / {100 * (allk < 0.7).mean():.2f}% / {100 * (allk < 0.55).mean():.3f}% of fixes; turns {int((mins < 0.7).sum())} / {int((mins < 0.55).sum())} of {len(mins)}; median of the smallest k per turn {np.median(mins):.3f}")

print("\n=== TABLE 8. Sliding turns by the largest live slip (calibration ii) in the second before the measured onset ===")
for name, sel in (("over 5%", PRE.slip_max > 0.05), ("5% or under", PRE.slip_max <= 0.05), ("no live fix", ~PRE.any_live)):
    mask = np.isin(ids, PRE.index[sel])
    if not mask.any():
        print(f"   {name}: 0 turns"); continue
    line = f"   {name}: {int(mask.sum())} turns, {meta.date[mask].nunique()} dates (runs of 0.3 s or more: {int((mask & SUBSETS['runs of 0.3 s or more']).sum())});"
    for a in ARMS:
        o = merit._one(meta[mask].assign(sse=T[a].sse.to_numpy()[mask]), "sse")
        line += f" {a} {o['pct']:.1f} (pooled {100 * np.sqrt(T[a].sse.to_numpy()[mask].sum() / meta.yaw2.to_numpy()[mask].sum()):.1f});"
    print(line)

if "Y4-ii" in ARMS:
    print("\n=== Verdict quantities (frozen rules) ===")
    s = float(ROWS.loc["sliding", "Y4-ii"]); gain = float(GAIN.loc["positive slip over 2% (the kill's cut)", "Y4-ii gain"])
    cf, cv = CONF["Y4-ii"].join(W.group), CONF["V1"].join(W.group)
    fa, fa_v1 = int(cf.sim_flag[cf.group == "gripping"].sum()), int(cv.sim_flag[cv.group == "gripping"].sum())
    ext = int(T["Y4-ii"].extreme.to_numpy()[grp == "gripping"].sum())
    print(f"Y4-ii sliding {s:.2f} (kill limb 1 fires above 36: {s > 36}); gain on the kill's cut {gain:.3f} (limb 2 fires below 0.95: {gain < 0.95}); V1's gain there {float(GAIN.loc[GAIN.index[0], 'V1 gain']):.3f}")
    print(f"physics (a) sliding at 38 or above: {s >= 38}; (b) false alarms beyond V1's {fa} - {fa_v1} = {fa - fa_v1} (limit 73), extremes on gripping turns at the fit {ext}: {(fa - fa_v1 > 73) or ext > 0}")
