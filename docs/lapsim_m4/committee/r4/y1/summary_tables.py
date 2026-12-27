"""Y1: compact views of tables.csv and tiers.csv for the report (formatting only)."""
import pandas as pd
import y1lib as L
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 300)
t = pd.read_csv(L.OUT / "tables.csv")
base = (t.scoring == "L1") & (t["shift"] == "steering") & (t.kind == "rung") & (t.min_share == 0.6)
READ = ["gripping", "gripping gentle", "gripping medium", "gripping near limit", "direction change, unflagged"]
def fmt(r, k):
    return f"{r[k]:.1f} [{r[k + '_lo']:.1f}, {r[k + '_hi']:.1f}]" if pd.notna(r.get(k)) else ""
for pool in ("other date", "same date"):
    m = t[base & (t.pool == pool) & (t.tier == 1) & t.row.isin(READ + ["sliding", "runs of 0.3 s or more", "runs of 0.12 to 0.3 s", "direction change", "direction change, flagged"])]
    out = pd.DataFrame([dict(row=r.row, rung=r.rung, pairs=r.pairs, windows=r.windows, dates=r.dates, cover=round(r.cover, 1), fixes=round(r.cover_fixes, 1) if pd.notna(r.cover_fixes) else None, holds=r.holds,
                             P=fmt(r, "partner"), F=fmt(r, "floor"), B_v1=round(r.bias_v1, 1) if pd.notna(r.bias_v1) else None, Fc_v1=fmt(r, "floor_v1"), Fc_formula=round(r.floor_formula, 1) if pd.notna(r.floor_formula) else None,
                             transfer=fmt(r, "floor_transfer"), V1=fmt(r, "v1"), P_minus_V1=fmt(r, "partner_minus_v1"), P_pooled=round(r.partner_pooled, 1) if pd.notna(r.partner_pooled) else None,
                             V1_pooled=round(r.v1_pooled, 1) if pd.notna(r.v1_pooled) else None) for _, r in m.iterrows()])
    print("==", pool); print(out.to_string(index=False))
x = pd.read_csv(L.OUT / "tiers.csv")
print(x[(x.pool == "other date") & x.holds].round(2).to_string(index=False))
print(x[(x.pool == "same date") & x.holds & (x.rung == 10)].round(2).to_string(index=False))
