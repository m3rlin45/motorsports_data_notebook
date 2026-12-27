"""Z4 stage 1 tables from stage1_flags.pkl. Run: uv run --no-sync python <this file> > stage1_tables.txt"""
from pathlib import Path

import pandas as pd

OUT = Path(__file__).parent
t = pd.read_pickle(OUT / "stage1_flags.pkl")
pd.set_option("display.width", 250, "display.max_columns", 50, "display.max_rows", 200)
ARMS = ["1,1", "1,0.5", "0.5,1", "0.6,0.6", "0.5,0.5"]
BINS = ["0-10", "10-15", "15-20", "over 20"]
GRID = [round(1.2 + 0.1 * i, 2) for i in range(9)]
t["bin"] = pd.cut(t.speed_drop, [-1, 10, 15, 20, 1e9], labels=BINS)
b = t[t.braking]
print("development turns", len(t), "braking", len(b), "not braking", len(t) - len(b))
print("braking turns by speed-drop bin:", b.bin.value_counts().reindex(BINS).to_dict())
print("\nExtremes among braking turns: count (share %) by arm (p,q) and rear grip, 0.1 grid")
rows = {rear: {arm: f"{int(b[f'{arm}|{rear:.2f}|1.0'].sum())} ({100 * b[f'{arm}|{rear:.2f}|1.0'].mean():.2f})" for arm in ARMS} for rear in GRID}
print(pd.DataFrame(rows).T)
print("\nMarkdown rows")
for rear in GRID:
    print(f"| {rear} | " + " | ".join(
        (lambda n, s: f"{n:,} ({s:.1f}%)" if s >= 1 else (f"{n} ({s:.2f}%)" if n else "0"))(int(b[f"{arm}|{rear:.2f}|1.0"].sum()), 100 * b[f"{arm}|{rear:.2f}|1.0"].mean())
        for arm in ARMS) + " |")
print("\nRefinement (0.01 steps): extreme counts; the limit of 0.1% is", 0.001 * len(b), "turns")
for arm in ARMS:
    fine = sorted(float(c.split("|")[1]) for c in t.columns if c.startswith(arm + "|") and "saved" not in c)
    print(arm, {r: int(b[f"{arm}|{r:.2f}|1.0"].sum()) for r in fine if r >= 1.2})
print("\nBy speed-drop bin: extremes / turns in bin, per arm and rear grip")
for arm in ARMS:
    out = {}
    for rear in GRID:
        g = b.groupby("bin", observed=False)[f"{arm}|{rear:.2f}|1.0"].agg(["sum", "size"])
        out[rear] = {k: f"{int(r['sum'])}/{int(r['size'])}" for k, r in g.iterrows()}
    print("arm", arm)
    print(pd.DataFrame(out).T)
print("\nAt the saved rear grip (2.000): extremes nominal and with front grip +10%")
rows = []
for arm in ARMS:
    n, p = t[f"{arm}|saved|1.0"], t[f"{arm}|saved|1.1"]
    rows.append(dict(arm=arm, braking_nominal=int(n[t.braking].sum()), braking_plus10=int(p[t.braking].sum()),
                     other_nominal=int(n[~t.braking].sum()), other_plus10=int(p[~t.braking].sum()), all_plus10=int(p.sum())))
print(pd.DataFrame(rows).to_string(index=False))
print("walls (0.1 grid, refined):", (OUT / "stage1_walls.json").read_text())
