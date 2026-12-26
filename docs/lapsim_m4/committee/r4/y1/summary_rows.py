"""Y1: the figure's rows for the partner predictor on covered fixes (formatting of tables.csv only)."""
import pandas as pd
import y1lib as L
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 300)
t = pd.read_csv(L.OUT / "tables.csv")
base = (t.scoring == "L1") & (t["shift"] == "steering") & (t.kind == "rung") & (t.min_share == 0.6) & (t.tier == 1)
rows = ["gentle", "medium", "near limit", "direction change", "direction change, unflagged", "direction change, flagged", "gripping", "sliding", "runs of 0.3 s or more", "runs of 0.12 to 0.3 s"]
for pool in ("other date", "other date, fit dates only", "same date"):
    m = t[base & (t.pool == pool) & t.row.isin(rows) & t.rung.isin([20, 15, 10])]
    f = lambda r, k: f"{r[k]:.1f} [{r[k + '_lo']:.1f}, {r[k + '_hi']:.1f}]" if pd.notna(r[k]) else ""
    out = pd.DataFrame([dict(rung=r.rung, row=r.row, turns=r.windows, of=None, dates=r.dates, pairs=r.pairs, holds=r.holds, P=f(r, "partner"), P_pooled=round(r.partner_pooled, 1) if pd.notna(r.partner_pooled) else None,
                             F=f(r, "floor"), Fc_v1=f(r, "floor_v1"), V1=f(r, "v1"), V1_pooled=round(r.v1_pooled, 1) if pd.notna(r.v1_pooled) else None, P_minus_V1=f(r, "partner_minus_v1")) for _, r in m.iterrows()]).drop(columns="of")
    print("==", pool); print(out.to_string(index=False))
