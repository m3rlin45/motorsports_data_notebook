"""After the scored runs: descriptions made from saved outputs only (no new run of any rule on a check date).
(1) fit dates: for each value of RN's 'unwound' threshold, the lowest all-turns figure of any grid point (from out/sweep_*.pkl);
(2) check dates, seed 814: the gripping turns in which RN is active and their share of the gripping row's change;
(3) check dates, seed 814: flagged turns by length of run, RN better or worse than V1.
Not in the frozen header; reported as an addition."""
import sys
import numpy as np
import pandas as pd
import w2lib as W

pd.set_option("display.width", 250)
seed = int(sys.argv[1]) if len(sys.argv) > 1 else 814
print("== P1. Fit dates: RN's lowest all-turns figure of any grid point, by the 'unwound' threshold (minus V1 on the same fit dates)")
for k in (1, 2, 3):
    t = pd.read_pickle(W.HERE / "out" / f"sweep_{seed}_r{k}_RN.pkl")
    import json
    rule = json.load(open(W.HERE / "rules" / f"{seed}_r{k}_RN.json"))
    rows = []
    for u, g in t.groupby("unwound"):
        b = g.loc[g["all"].idxmin()]
        q = g[g["ok"]]
        bq = q.loc[q["all"].idxmin()] if len(q) else None
        rows.append({"unwound": u, "all - V1": b["all"] - rule["base_all"], "gripping - V1": b["gripping"] - rule["base_grip"],
                     "sliding - V1": b["sliding"] - rule["base_slide"] if "sliding" in b and pd.notna(b["sliding"]) else np.nan,
                     "active gripping %": b["fire_grip"], "active flagged %": b["fire_slide"], "g_ref": b["g_ref"], "clip": b["clip_fixes"],
                     "qualifying: all - V1": (bq["all"] - rule["base_all"]) if bq is not None else np.nan})
    for u in (120.0, 100.0):
        b = t[(t["unwound"] == u) & (t["all"] < rule["base_all"])]
        print(f"rotation {k}, unwound {u:.0f}: points below V1 on all turns {len(b)}" + (f"; smallest rise of the gripping row among them {(b['gripping'] - rule['base_grip']).min():+.3f}; lowest active in gripping turns {b['fire_grip'].min():.3f}%" if len(b) else ""))
    print(f"rotation {k} (V1 all {rule['base_all']:.2f}, gripping {rule['base_grip']:.2f})")
    print(pd.DataFrame(rows).sort_values("unwound", ascending=False).round(3).to_string(index=False))

t = pd.read_pickle(W.HERE / "out" / f"score_{seed}.pkl")
import y3lib as L
flag = t["run_s"].to_numpy() >= 0.12 - 1e-9
assert flag.sum() == 388 and (t["run_s"] >= 0.3 - 1e-9).sum() == 136
act = t["fired_RN"].to_numpy().astype(bool)
print(f"\n== P2. Check dates, seed {seed}: gripping turns in which RN is active")
g = t[(~flag) & act]
print(g[["window_id", "date", "kind", "samples", "held_n_RN", "sse_V1", "sse_RN"]].to_string(index=False))
d = t["sse_RN"] - t["sse_V1"]
print(f"change of squared error on gripping turns: total {d[~flag].sum():.0f}, on these turns {d[(~flag) & act].sum():.0f}; gripping turns changed {(d[~flag] != 0).sum()}")
alt = t.copy()
alt.loc[(~flag) & act, "sse_RN"] = alt.loc[(~flag) & act, "sse_V1"]
for name, tab in (("RN", t), ("RN with V1's error on these turns", alt)):
    f = L.figure(tab, "sse_RN")
    print(name, {r: round(float(f.loc[r, "pct"]), 2) for r in ("all", "gripping", "sliding", "direction change", "direction change, unflagged")})
print(f"\n== P3. Check dates, seed {seed}: flagged turns by run length")
rows = []
for name, m in (("runs 0.3 s or more", t["run_s"] >= 0.3 - 1e-9), ("runs 0.12 to 0.3 s", (t["run_s"] >= 0.12 - 1e-9) & (t["run_s"] < 0.3 - 1e-9))):
    for arm in ("A0", "RN"):
        a = t[f"fired_{arm}"].astype(bool)
        dd = t[f"sse_{arm}"] - t["sse_V1"]
        rows.append({"rows": name, "arm": arm, "turns": int(m.sum()), "active": int((m & a).sum()),
                     "active, better than V1": int((m & a & (dd < 0)).sum()), "active, worse than V1": int((m & a & (dd > 0)).sum()),
                     "change of squared error where better, % of V1's on the rows": 100 * dd[m & (dd < 0)].sum() / t.loc[m, "sse_V1"].sum(),
                     "where worse, %": 100 * dd[m & (dd > 0)].sum() / t.loc[m, "sse_V1"].sum()})
print(pd.DataFrame(rows).round(2).to_string(index=False))
