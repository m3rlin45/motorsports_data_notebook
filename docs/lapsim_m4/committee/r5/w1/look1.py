"""W1 look after the scores (not in the header): where U0 and K0 lose against V1, beside Y7's T2 circuit-unseen run (loco7)."""
import numpy as np
import pandas as pd

import w1lib as L
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
fix, wins, logs = L.assemble(False)
mw = merit.windows().set_index("window_id")
wins["group"] = wins.window_id.map(mw.group)
fix = fix.merge(wins[["win", "circuit", "group", "kind", "date"]], on="win")
arms = ["T0", "loco7", "U0", "K0", "P0", "PU"]
fix["V1e"] = (fix.v1 - fix.yaw) ** 2
for a in arms:
    fix[a + "e"] = (fix.v1 + fix[a] - fix.yaw) ** 2
fix["y2"] = fix.yaw ** 2
cell = np.load(L.work(False) / "fix_cell.npy"); grp = np.load(L.work(False) / "fix_group.npy")
fix["cell"] = cell[fix.row.to_numpy()]; fix["pg"] = grp[fix.row.to_numpy()]
g = fix[fix.group == "gripping"]
def pct(d):
    return pd.Series({c: 100 * np.sqrt(d[c + "e"].sum() / d.y2.sum()) for c in ["V1"] + arms} | {"fixes": len(d), "rms corr U0": np.sqrt((d.U0 ** 2).mean()), "rms corr T0": np.sqrt((d.T0 ** 2).mean()), "rms corr loco7": np.sqrt((d.loco7 ** 2).mean()), "rms yaw": np.sqrt(d.y2.mean())})
print("gripping turns, pooled over fixes, by circuit and rotation")
print(g.groupby(["circuit", "rotation"]).apply(pct, include_groups=False).round(1).to_string())
print("\ngripping turns at fuji_gp by cell (place group in brackets)")
f = g[g.circuit == "fuji_gp"]
t = f.groupby(["pg", "cell"]).apply(pct, include_groups=False).round(1)
print(t.to_string())
print("\ngripping turns at fuji_gp by date")
print(f.groupby(["rotation", "date"]).apply(pct, include_groups=False).round(1).to_string())
print("\ncorrelation of corrections on gripping fixes at fuji: U0 vs T0", np.corrcoef(f.U0, f.T0)[0, 1].round(3), "| loco7 vs T0", np.corrcoef(f.loco7, f.T0)[0, 1].round(3), "| K0 vs T0", np.corrcoef(f.K0, f.T0)[0, 1].round(3), "| U0 vs K0", np.corrcoef(f.U0, f.K0)[0, 1].round(3))
q = [0.5, 0.9, 0.99, 0.999]
print("quantiles of |correction| at fuji gripping fixes, deg/s:", {a: np.round(np.quantile(np.abs(f[a]), q), 1).tolist() for a in arms})
print("share of U0's squared error at fuji gripping fixes carried by the 1% of fixes with the largest U0 error:", round(float(np.sort(f.U0e)[-len(f) // 100:].sum() / f.U0e.sum()), 3))
