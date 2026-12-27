"""Small read-only look-ups for the report from saved outputs (no simulation)."""
import pickle, sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
pd.set_option("display.width", 250, "display.max_rows", 500)
b = pd.read_csv(HERE / "tables" / "scan_best.csv")
b["gain_pct"] = 100 * (1 - b.rmse_at_best / b.rmse_at_control_delay_interp)
print(b[b.kind == "all"].round(4).to_string(index=False))
print(b[b.turns == "draw"].pivot_table(index=["rotation", "period"], columns="kind", values="best_delay").to_string())
print(b[b.turns == "fit frame"].pivot_table(index=["rotation", "period"], columns="kind", values="best_delay").to_string())
print(b[b.turns == "draw"].pivot_table(index=["rotation", "period"], columns="kind", values="at_edge").to_string())
for k in (1, 2, 3):
    s = pickle.loads((HERE / "raw" / f"scan_{k}.pkl").read_bytes())
    e = s[s.extreme]
    print(k, "scan extremes:", e[["window_id", "kind", "period", "delay", "sse", "samples"]].to_string(index=False) if len(e) else "none")
