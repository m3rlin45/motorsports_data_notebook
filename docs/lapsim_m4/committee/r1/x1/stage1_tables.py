"""X1 stage 1 tables from stage1_flags.pkl. Prints to stdout; run with uv run --no-sync python <this file> > stage1_tables.txt"""
from pathlib import Path

import numpy as np
import pandas as pd

OUT = Path(__file__).parent
t = pd.read_pickle(OUT / "stage1_flags.pkl")
pd.set_option("display.width", 250, "display.max_columns", 50, "display.max_rows", 200)
ARMS = ["a", "b", "b2", "c", "A", "D", "S0"]
BINS = ["0-10", "10-15", "15-20", "over 20"]
t["bin"] = pd.cut(t.speed_drop, [-1, 10, 15, 20, 1e9], labels=BINS)
b = t[t.braking]
print("development turns", len(t), "braking", len(b), "not braking", len(t) - len(b))
print("braking turns by speed-drop bin:", b.bin.value_counts().reindex(BINS).to_dict())
print("braking turns by kind:", b.kind.value_counts().to_dict())
print("braking turns by circuit:", b.circuit.value_counts().to_dict())
print("braking turns with drop over 15:", int((b.speed_drop > 15).sum()),
      "; near-limit or direction-change braking turns:", int(b.kind.isin(["near limit", "direction change"]).sum()))

grid = sorted({float(c.split("|")[1]) for c in t.columns if "|" in c and "saved" not in c})
print("\nExtremes among braking turns: count (share %) by arm and rear grip, 0.1 grid")
rows = {}
for rear in [g for g in grid if abs(g * 10 - round(g * 10)) < 1e-9]:
    rows[rear] = {arm: f"{int(b[f'{arm}|{rear:.2f}|1.0'].sum())} ({100 * b[f'{arm}|{rear:.2f}|1.0'].mean():.2f})"
                  for arm in ARMS if f"{arm}|{rear:.2f}|1.0" in b}
print(pd.DataFrame(rows).T)

print("\nRefinement (0.01 steps): extreme counts; the limit of 0.1% is", 0.001 * len(b), "turns")
for arm in ARMS:
    fine = sorted(float(c.split("|")[1]) for c in t.columns if c.startswith(arm + "|") and "saved" not in c)
    print(arm, {r: int(b[f"{arm}|{r:.2f}|1.0"].sum()) for r in fine if r >= 1.2})

print("\nBy speed-drop bin: extremes / turns in bin, per arm and rear grip")
for arm in ARMS:
    out = {}
    for rear in [round(1.2 + 0.1 * i, 2) for i in range(9)]:
        g = b.groupby("bin", observed=False)[f"{arm}|{rear:.2f}|1.0"].agg(["sum", "size"])
        out[rear] = {k: f"{int(r['sum'])}/{int(r['size'])}" for k, r in g.iterrows()}
    print("arm", arm)
    print(pd.DataFrame(out).T)

print("\nAt rear grip 1.5: removal relative to (a)")
base = b["a|1.50|1.0"]
subsets = {"all braking": np.ones(len(b), bool), "drop over 15": (b.speed_drop > 15).to_numpy(),
           "drop 15 or less": (b.speed_drop <= 15).to_numpy(),
           "near limit + direction change": b.kind.isin(["near limit", "direction change"]).to_numpy(),
           "nl+dc, drop over 15": (b.kind.isin(["near limit", "direction change"]) & (b.speed_drop > 15)).to_numpy()}
rows = []
for arm in ARMS[1:]:
    v = b[f"{arm}|1.50|1.0"]
    for name, m in subsets.items():
        na, nv = int(base[m].sum()), int(v[m].sum())
        rows.append(dict(arm=arm, subset=name, turns=int(m.sum()), control=na, arm_count=nv,
                         removed_pct=round(100 * (1 - nv / na), 1) if na else np.nan,
                         control_fixed=int((base & ~v)[m].sum()), new_in_arm=int((~base & v)[m].sum())))
print(pd.DataFrame(rows).to_string(index=False))

print("\nSame removal at every grid rear grip, all braking turns and drop over 15 (percent of control extremes removed)")
rows = {}
for rear in [round(1.2 + 0.1 * i, 2) for i in range(9)]:
    base = b[f"a|{rear:.2f}|1.0"]
    m = (b.speed_drop > 15).to_numpy()
    rows[rear] = {"control n": int(base.sum()), "control n >15": int(base[m].sum())}
    for arm in ARMS[1:]:
        v = b[f"{arm}|{rear:.2f}|1.0"]
        rows[rear][arm] = round(100 * (1 - v.sum() / base.sum()), 1) if base.sum() else np.nan
        rows[rear][arm + " >15"] = round(100 * (1 - v[m].sum() / base[m].sum()), 1) if base[m].sum() else np.nan
print(pd.DataFrame(rows).T)

print("\nAt the saved rear grip (2.000): extremes nominal and with front grip +10%")
rows = []
for arm in ARMS:
    n, p = t[f"{arm}|saved|1.0"], t[f"{arm}|saved|1.1"]
    rows.append(dict(arm=arm, braking_nominal=int(n[t.braking].sum()), braking_plus10=int(p[t.braking].sum()),
                     other_nominal=int(n[~t.braking].sum()), other_plus10=int(p[~t.braking].sum()),
                     all_plus10=int(p.sum()), plus10_drop_over_15=int(p[t.braking & (t.speed_drop > 15)].sum())))
print(pd.DataFrame(rows).to_string(index=False))
print("\n+10% front grip extremes of (a) and (b) by kind:", t[t["a|saved|1.1"]].kind.value_counts().to_dict(), t[t["b|saved|1.1"]].kind.value_counts().to_dict())
print("walls:", (OUT / "stage1_walls.json").read_text())
