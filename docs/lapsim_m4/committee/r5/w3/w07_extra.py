"""W3, tables added after the header from the saved per-turn tables (no arm is computed): the summary by seed, the exact
values the kills and predictions are read from, and where the circuit-unseen damage sits."""
import numpy as np
import pandas as pd

import w3lib as W
from w3lib import L

pd.set_option("display.width", 320); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 400)
ROWS = ["all", "gripping", "sliding", "runs 0.3 s or more", "runs 0.12 to 0.3 s", "direction change", "direction change, unflagged", "gentle", "medium", "near limit"]
print("== S1. By seed: level, and paired difference against V1 with its 95% interval")
out = []
for seed in (814, 815, 816):
    bs = pd.read_csv(W.HERE / "out" / f"bootstrap_{seed}.csv").set_index(["row", "arm"])
    fire = pd.read_csv(W.HERE / "out" / f"fire_{seed}.csv").set_index(["arm", "rotation"])
    for arm in ("V1", "A0", "A0b", "A0x", "N0", "N0u", "C", "Cx"):
        row = dict(seed=seed, arm=arm)
        for r in ROWS:
            b = bs.loc[(r, arm)]
            row[r] = f"{b.level:.2f}" if arm == "V1" else f"{b.level:.2f} | {b['diff']:+.3f} ({b.dlo:+.2f} to {b.dhi:+.2f})"
        if (arm, "pooled") in fire.index:
            row["hold in gripping turns, %: pooled | r1 / r2 / r3"] = f"{fire.loc[(arm, 'pooled'), 'applied_pct']:.2f} | " + " / ".join(f"{fire.loc[(arm, str(k)), 'applied_pct']:.2f}" for k in (1, 2, 3))
        out.append(row)
s1 = pd.DataFrame(out)
print(s1.to_string(index=False))
s1.to_csv(W.HERE / "out" / "summary_by_seed.csv", index=False)

print("\n== S2. Paired differences between arms by seed (first minus second)")
out = []
for seed in (814, 815, 816):
    g = pd.read_csv(W.HERE / "out" / f"gaps_{seed}.csv")
    for pair in ("A0x - A0", "A0b - A0", "A0x - A0b", "N0 - A0", "N0u - N0", "Cx - C"):
        row = dict(seed=seed, pair=pair)
        for r in ROWS[:7]:
            b = g[(g.pair == pair) & (g.row == r)].iloc[0]
            row[r] = f"{b['diff']:+.3f} ({b.dlo:+.2f} to {b.dhi:+.2f})"
        out.append(row)
print(pd.DataFrame(out).to_string(index=False))

print("\n== S3. Circuit unseen, by circuit and seed: paired difference against V1 on that circuit's turns (bootstrap over that circuit's dates)")
out = []
for seed in (814, 815, 816):
    t = pd.read_pickle(W.HERE / "out" / f"score_{seed}.pkl")
    arms = [a for a in ("A0", "A0x", "N0", "N0u", "A0u", "A0xu", "Bx", "Bxu") if "sse_" + a in t]
    w = L.merit.windows().set_index("window_id").loc[t.window_id]
    slide = (w.group == "sliding").to_numpy()
    for c in W.CIRCUITS:
        sub = t[t.circuit == c]
        bs = L.bootstrap(sub, ["sse_V1"] + ["sse_" + a for a in arms]).set_index(["row", "arm"])
        g = (~slide)[(t.circuit == c).to_numpy()]
        for a in arms:
            fa = sub["fired_" + a].to_numpy() & g
            cost = float((sub.loc[fa, "sse_" + a] - sub.loc[fa, "sse_V1"]).sum() / sub.loc[g, "sse_V1"].sum())
            out.append(dict(seed=seed, circuit=c, arm=a, dates=sub.date.nunique(), gripping_turns=int(g.sum()), false_alarms=int(fa.sum()), false_alarm_pct=100 * fa.sum() / g.sum(),
                            fa_dir_change=int((sub.kind[fa] == "direction change").sum()), fa_applied_fixes_median=float(sub.loc[fa, "held_n_" + a].median()) if fa.any() else np.nan,
                            fa_cost_pct_of_V1_gripping_sse=100 * cost,
                            **{r: f"{bs.loc[(r, a), 'diff']:+.2f} ({bs.loc[(r, a), 'dlo']:+.2f} to {bs.loc[(r, a), 'dhi']:+.2f})" for r in ("all", "gripping", "sliding")}))
s3 = pd.DataFrame(out)
print(s3.round(2).to_string(index=False))
s3.to_csv(W.HERE / "out" / "unseen_by_circuit.csv", index=False)

print("\n== S4. Circuit unseen, pooled without Fuji's check turns (sodegaura and tsukuba_2000 only), seed by seed: paired against V1")
for seed in (814, 815, 816):
    t = pd.read_pickle(W.HERE / "out" / f"score_{seed}.pkl")
    sub = t[t.circuit != "fuji_gp"]
    arms = [a for a in ("A0", "A0x", "N0", "N0u", "A0u", "A0xu") if "sse_" + a in t]
    bs = L.bootstrap(sub, ["sse_V1"] + ["sse_" + a for a in arms]).set_index(["row", "arm"])
    print(seed, "turns", len(sub), "dates", sub.date.nunique(), "|", "; ".join(f"{a}: all {bs.loc[('all', a), 'diff']:+.2f}, gripping {bs.loc[('gripping', a), 'diff']:+.2f}, sliding {bs.loc[('sliding', a), 'diff']:+.2f} ({bs.loc[('sliding', a), 'dlo']:+.2f} to {bs.loc[('sliding', a), 'dhi']:+.2f})" for a in arms))

print("\n== S5. Speed and the inputs outside the two-circuit range (fit frames, seed 814, rotation 1): share of candidate fixes of the held-out circuit outside the range of the other two")
sim = L.load(W.Y3 / "sim" / "814_r1_fit.pkl")
f = W.feats(sim)
circ = np.repeat(W.circuit_of(sim), sim["meta"].samples.to_numpy())
X = f["X"]; cand = f["cand"]
tab = {}
for c in W.CIRCUITS:
    inside, outside = X[cand & (circ != c)][:, :30], X[cand & (circ == c)][:, :30]
    lo, hi = np.nanpercentile(inside, 0.5, axis=0), np.nanpercentile(inside, 99.5, axis=0)
    share = 100 * np.nanmean((outside < lo) | (outside > hi), axis=0)
    top = np.argsort(-share)[:4]
    tab[c] = {"candidate fixes": int(len(outside)), **{f"top {i + 1}": f"{L.NAMES[j]} {share[j]:.1f}%" for i, j in enumerate(top)}, "speed u, median (m/s)": float(np.nanmedian(outside[:, 16])),
              "speed u, 99th percentile": float(np.nanpercentile(outside[:, 16], 99))}
print(pd.DataFrame(tab).to_string())
