"""Y1: intervals of the formula-corrected and residual-transfer columns from tables.csv (formatting only)."""
import pandas as pd
import y1lib as L
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 300)
t = pd.read_csv(L.OUT / "tables.csv")
f = lambda r, k: f"{r[k]:.1f} [{r[k + '_lo']:.1f}, {r[k + '_hi']:.1f}]" if pd.notna(r[k]) else ""
rows = ["gripping", "gripping gentle", "gripping medium", "gripping near limit", "direction change, unflagged"]
for label, m in (("main", (t.scoring == "L1") & (t["shift"] == "steering") & (t.min_share == 0.6)), ("every fix scored", (t.scoring == "L0") & (t["shift"] == "steering") & (t.min_share == 0.6)),
                 ("no shift", (t.scoring == "L1") & (t["shift"] == "none") & (t.min_share == 0.6)), ("any overlap", (t.scoring == "L1") & (t["shift"] == "steering") & (t.min_share == 0.0))):
    for pool in ("other date", "same date"):
        q = t[m & (t.kind == "rung") & (t.tier == 1) & (t.pool == pool) & t.row.isin(rows)]
        if not len(q):
            continue
        out = pd.DataFrame([dict(row=r.row, rung=r.rung, pairs=r.pairs, holds=r.holds, F=f(r, "floor"), Fc_v1=f(r, "floor_v1"), Fc_formula=f(r, "floor_formula"), transfer=f(r, "floor_transfer"), V1=f(r, "v1"),
                                 F_grid=round(12.37 * r.floor / r.v1, 1) if r.row == "gripping" and pd.notna(r.floor) else None) for _, r in q.iterrows()])
        print("==", label, "|", pool); print(out.sort_values(["row", "rung"], ascending=[True, False]).to_string(index=False))
