"""W3: the report's tables in markdown from the saved outputs (no arm is computed)."""
import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L, S

ROWS = L.ROWS + L.EXTRA_ROWS
NAME = {"N0u": "N0 unseen", "A0u": "A0 unseen", "A0xu": "A0x unseen", "Bu": "B unseen", "Bxu": "Bx unseen"}
nm = lambda a: NAME.get(a, a)


def md(header, lines):
    print("| " + " | ".join(header) + " |"); print("|" + "|".join(["---"] + ["---:"] * (len(header) - 1)) + "|")
    for line in lines:
        print("| " + " | ".join(str(x) for x in line) + " |")
    print()


T = {s: pd.read_pickle(W.HERE / "out" / f"score_{s}.pkl") for s in (814, 815, 816)}
BS = {s: pd.read_csv(W.HERE / "out" / f"bootstrap_{s}.csv").set_index(["row", "arm"]) for s in T}
GP = {s: pd.read_csv(W.HERE / "out" / f"gaps_{s}.csv").set_index(["pair", "row"]) for s in T}
FR = {s: pd.read_csv(W.HERE / "out" / f"fire_{s}.csv").set_index(["arm", "rotation"]) for s in T}
PT = {s: pd.read_csv(W.HERE / "out" / f"points_{s}.csv") for s in T}
t = T[814]
w = L.merit.windows().set_index("window_id").loc[t.window_id]
slide = (w.group == "sliding").to_numpy()
arms = ["V1", "A0", "A0b", "A0x", "N0", "N0u", "B", "Bb", "Bx", "C", "Cx"]
figs = {a: L.figure(t.rename(columns={"sse_" + a: "sse"})) for a in arms + ["A0u", "A0xu", "Bu", "Bxu"]}
d = lambda s, r, a: f"{BS[s].loc[(r, a), 'diff']:+.2f} ({BS[s].loc[(r, a), 'dlo']:+.2f} to {BS[s].loc[(r, a), 'dhi']:+.2f})"
lv = lambda s, r, a: f"{BS[s].loc[(r, a), 'level']:.1f} ({BS[s].loc[(r, a), 'lo']:.1f} to {BS[s].loc[(r, a), 'hi']:.1f})"
gp = lambda s, p, r: f"{GP[s].loc[(p, r), 'diff']:+.2f} ({GP[s].loc[(p, r), 'dlo']:+.2f} to {GP[s].loc[(p, r), 'dhi']:+.2f})"

print("T1"); md(["Row", "Turns", "Dates"] + [nm(a) for a in arms], [[r, int(figs["V1"].turns[r]), int(figs["V1"].dates[r])] + [f"{figs[a].pct[r]:.1f}" for a in arms] for r in ROWS])
print("T1 pooled"); md(["Row"] + [nm(a) for a in arms], [[r] + [f"{figs[a].pooled[r]:.1f}" for a in arms] for r in ROWS])
main = ["V1", "A0", "A0x", "Bx", "N0", "N0u", "Cx"]
print("T2 levels"); md(["Row"] + [nm(a) for a in main], [[r] + [lv(814, r, a) for a in main] for r in ROWS])
print("T2 diffs"); md(["Row"] + [nm(a) for a in main[1:]], [[r] + [d(814, r, a) for a in main[1:]] for r in ROWS])
pairs = ["A0x - A0", "A0b - A0", "A0x - A0b", "Bx - B", "Cx - C", "N0 - A0", "N0u - N0"]
print("T2b"); md(["Row"] + [p.replace("N0u", "N0 unseen").replace(" - ", " minus ") for p in pairs], [[r] + [gp(814, p, r) for p in pairs] for r in ROWS])
g = S.gate(t, arms + ["A0u", "A0xu", "Bu", "Bxu"])
print("T3"); md(["Arm"] + list(g.columns), [[nm(a)] + [f"{v:+.2f}" for v in g.loc[a]] for a in g.index])
conf = ["A0", "A0b", "A0x", "N0", "N0u", "A0u", "A0xu", "B", "Bx", "C"]
c1, _ = S.confusion(t, conf)
q = lambda s: "" if not len(s.dropna()) else " / ".join(f"{v:+.2f}" for v in s.dropna().quantile([.25, .5, .75]))
c1["exit"] = [q(t["exit_" + a][slide]) if "exit_" + a in t else "" for a in conf]
print("T4a"); md(["", *[nm(a) for a in conf]], [
    ["Flagged turns hit, of 388"] + [int(c1.loc[a, "hit"]) for a in conf],
    ["Long runs hit, of 136"] + [int(c1.loc[a, "long_hit"]) for a in conf],
    ["Short runs hit, of 252"] + [int(c1.loc[a, "short_hit"]) for a in conf],
    ["Gripping turns with a hold, of 7,280"] + [f"{int(c1.loc[a, 'false_alarm'])} ({c1.loc[a, 'false_alarm_pct']:.2f}%)" for a in conf],
    ["First applied fix minus run start, s"] + [c1.loc[a, "first_hold_minus_run_start"].replace("/", " / ") for a in conf],
    ["First applied fix minus measured onset, s"] + [c1.loc[a, "first_hold_minus_onset"].replace("/", " / ") for a in conf],
    ["Last applied fix minus the run's last fix, s"] + [c1.loc[a, "exit"] for a in conf]])
lim_arms = ["A0", "A0b", "A0x", "N0", "N0u", "B", "Bx"]
lim = S.limits(t, lim_arms)
lim.loc["of the holds outside: after the oracle's segment (gain +), %"] = pd.Series({a: 100 * float(t.loc[slide, "after_seg_" + a].sum()) / float(t.loc[slide, "oracle_gain_" + a].sum()) for a in lim_arms})
print("T5"); md(["Share of the oracle C's gain inside its segments, %"] + [nm(a) for a in lim_arms], [[r] + [f"{lim.loc[r, a]:.1f}" for a in lim_arms] for r in lim.index[1:]])
cf = S.counterfactuals(t, ["A0", "A0x"])
print("T5b"); md(["Row"] + list(cf.index), [[r] + [f"{cf.loc[i, r]:.1f}" for i in cf.index] for r in ["all", "direction change", "gripping", "sliding"]])

print("T6a shapes")
rows = []
for s in T:
    p = PT[s][PT[s].holdout == "all"]
    for r in p.itertuples():
        if r.name == "N0":
            rows.append([s, r.rotation, "N0", f"({r.th_on:g}, {r.th_off:g}, {int(r.n_on)})", "", f"{r.fit_all_V1:.2f} / {r.fit_sliding_V1:.2f}", f"{r.fit_all:.2f} / {r.fit_sliding:.2f} / {r.fit_fire_grip:.2f}%", ""])
        else:
            rows.append([s, r.rotation, r.name + "x", f"({r.y3_th_on:g}, {r.y3_th_off:g}, {int(r.y3_n_on)})", f"({r.x_th_on:g}, {r.x_th_off:g}, {int(r.x_n_on)}; {r.x_d_in:g}; {int(r.x_n_off)}; {r.x_band:g}; {int(r.x_k_b)})",
                         f"{r.fit_all_V1:.2f} / {r.fit_sliding_V1:.2f}", f"{r.fit_all:.2f} / {r.fit_sliding:.2f} / {r.fit_fire_grip:.2f}%", f"{r.fit_all_x:.2f} / {r.fit_sliding_x:.2f} / {r.fit_fire_grip_x:.2f}%"])
md(["Seed", "Rotation", "Arm", "Y3's machine (th_on, th_off, n_on)", "Shape (th_on, th_off, n_on; d_in; n_off; band; k_b)", "Fit dates, V1: all / sliding", "Fit dates, Y3's machine: all / sliding / hold in gripping", "Fit dates, shape: all / sliding / hold in gripping"], rows)

print("T6c holds in gripping turns")
rows = []
for s in T:
    for a in [x for x in ("A0", "A0x", "N0", "N0u", "A0u", "A0xu", "B", "Bx", "Bu", "Bxu") if (x, "pooled") in FR[s].index]:
        f = FR[s]
        rows.append([s, nm(a)] + [f"{int(f.loc[(a, str(k)), 'applied'])} of {int(f.loc[(a, str(k)), 'gripping_turns'])} ({f.loc[(a, str(k)), 'applied_pct']:.2f}%)" for k in (1, 2, 3)]
                    + [f"{int(f.loc[(a, 'pooled'), 'applied'])} ({f.loc[(a, 'pooled'), 'applied_pct']:.2f}%)", f"{f.loc[(a, 'pooled'), 'latched_pct']:.2f}%", f"{f.loc[(a, 'pooled'), 'applied_flagged_pct']:.1f}%", f"{f.loc[(a, 'pooled'), 'applied_fixes_pct']:.2f}%"])
md(["Seed", "Arm", "Rotation 1", "Rotation 2", "Rotation 3", "Pooled, of 7,280", "Pooled, latched", "Flagged turns with a hold", "Fixes changed"], rows)

print("T7 unseen by circuit")
u = pd.read_csv(W.HERE / "out" / "unseen_by_circuit.csv")
p = PT[814][PT[814].holdout != "all"]
left = {c: " / ".join(str(int(p[(p.holdout == c) & (p.name == "N0") & (p.rotation == k)].dates.iloc[0])) for k in (1, 2, 3)) for c in W.CIRCUITS}
rows = []
for s in (814, 815, 816):
    for c in W.CIRCUITS:
        for a in ("N0", "N0u", "A0", "A0u", "A0x", "A0xu", "Bx", "Bxu"):
            r = u[(u.seed == s) & (u.circuit == c) & (u.arm == a)]
            if not len(r) or (s != 814 and a not in ("N0", "N0u")):
                continue
            r = r.iloc[0]
            rows.append([s, c, nm(a), left[c] if a.endswith("u") else "", r["all"], r["gripping"], r["sliding"], f"{int(r.false_alarms)} of {int(r.gripping_turns)} ({r.false_alarm_pct:.1f}%)", int(r.fa_dir_change), f"{r.fa_cost_pct_of_V1_gripping_sse:+.0f}%"])
md(["Seed", "Circuit of the check turns", "Arm", "Fit dates left (rotation 1 / 2 / 3)", "All, minus V1", "Gripping, minus V1", "Sliding, minus V1", "Gripping turns with a hold", "of them direction changes", "Their net squared error, share of V1's on the circuit's gripping turns"], rows)
print("T7 pooled unseen, seed 814")
ua = ["A0", "A0u", "A0x", "A0xu", "N0", "N0u", "B", "Bu", "Bx", "Bxu"]
md(["Row"] + [nm(a) for a in ua], [[r] + [d(814, r, a) for a in ua] for r in ["all", "gripping", "sliding", "runs 0.3 s or more", "direction change", "direction change, unflagged"]])

print("T8 sens")
sens = pd.read_csv(W.HERE / "out" / "sens_814.csv", index_col=[0, 1])
md(["V1's parameter", "Arm", "All", "Gripping", "Sliding", "Sliding minus V1", "Sliding move against as fitted", "Hold in gripping turns"],
   [[lab, nm(a), f"{sens.loc[(lab, a), 'all']:.1f}", f"{sens.loc[(lab, a), 'gripping']:.1f}", f"{sens.loc[(lab, a), 'sliding']:.1f}", f"{sens.loc[(lab, a), 'sliding'] - sens.loc[(lab, 'V1'), 'sliding']:+.2f}",
     f"{sens.loc[(lab, a), 'sliding'] - sens.loc[('as fitted', a), 'sliding']:+.2f}", f"{sens.loc[(lab, a), 'applied in gripping, %']:.2f}%"]
    for lab in ["as fitted", "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"] for a in ["V1", "A0", "A0x", "Bx", "N0", "N0u"]])

print("T9 seeds")
rows = []
for a in ("V1", "A0", "A0b", "A0x", "N0", "N0u", "C", "Cx"):
    for s in T:
        f = L.figure(T[s].rename(columns={"sse_" + a: "sse"}))
        rows.append([nm(a), s] + [f"{f.pct[r]:.1f}" for r in ["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding", "runs 0.3 s or more"]]
                    + ([d(s, "all", a), d(s, "sliding", a), d(s, "gripping", a), d(s, "direction change, unflagged", a)] if a != "V1" else ["", "", "", ""])
                    + [f"{FR[s].loc[(a, 'pooled'), 'applied_pct']:.2f}%" if (a, "pooled") in FR[s].index else ""])
md(["Arm", "Seed", "All", "Gentle", "Medium", "Near limit", "Dir. change", "Gripping", "Sliding", "Runs 0.3 s+", "All, minus V1", "Sliding, minus V1", "Gripping, minus V1", "Unflagged dir. change, minus V1", "Hold in gripping turns"], rows)
print("T9b pairs by seed")
md(["Pair", "Row"] + [str(s) for s in T], [[p.replace("N0u", "N0 unseen").replace(" - ", " minus "), r] + [gp(s, p, r) for s in T] for p in ["A0x - A0", "A0b - A0", "A0x - A0b", "N0 - A0", "N0u - N0"] for r in ["all", "sliding", "runs 0.3 s or more", "gripping", "direction change, unflagged"]])

print("T10 truncation")
a = pd.read_csv(W.HERE / "out" / "trunc_814.csv"); b = pd.read_csv(W.HERE / "out" / "trunc_hold_814.csv")
rows = []
for label, x in (("header's draw: 300 random cuts", a), ("added: cuts inside or after a hold", b)):
    for arm, gg in x.groupby("arm"):
        with_hold = int(gg.changed_before_cut.sum()) if "changed_before_cut" in gg else len(gg)
        rows.append([label, arm, len(gg), with_hold, int(((gg.d1 != 0) | ~gg.same1).sum()), f"{gg.d1.max():.0e}", int(((gg.d2 > 1e-6) | ~gg.same2).sum()), f"{gg.d2.max():.0e}", int((gg.d3 > 1e-6).sum()), f"{gg.d3.median():.4f}", f"{gg.d3.max():.3f}", int((~gg.same3).sum())])
md(["Draw", "Arm", "Cuts", "with a hold before the cut", "Form 1 failures", "largest difference", "Form 2 failures", "largest difference", "Form 3: cuts where the output moves", "median move, deg/s", "largest, deg/s", "latched state changed"], rows)
print("flagged better / worse:", {a: (int((t.loc[slide, "sse_" + a] < 0.8 * t.loc[slide, "sse_V1"]).sum()), int((t.loc[slide, "sse_" + a] > 1.25 * t.loc[slide, "sse_V1"]).sum())) for a in ("A0", "A0x", "N0", "N0u", "Bx", "Cx")})
print("near limit, A0x minus V1, seed 814, exact:", BS[814].loc[("near limit", "A0x"), "diff"], "| gentle:", BS[814].loc[("gentle", "A0x"), "diff"], "| N0 gripping:", BS[814].loc[("gripping", "N0"), "diff"])
print("date-level: dates on which the all-turns figure is below V1's:", {a: int((L.h.per_date(t, "sse_" + a)["all"] < L.h.per_date(t, "sse_V1")["all"]).sum()) for a in ("A0", "A0x", "N0", "N0u", "Bx")}, "of", t.date.nunique())
