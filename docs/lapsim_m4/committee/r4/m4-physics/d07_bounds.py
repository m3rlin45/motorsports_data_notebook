"""m4-physics, round 4. (1) d05's matched-pass rows with the right baseline for each subset and converted to the part
that does not repeat between passes. (2) What 14, 12 and 10 need, by scaling V1's squared errors through merit.
(3) Saved fitted values of V1 and V3 (rear grip fitted). No fit, no simulation."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
m = pd.read_pickle(HERE / "matched.pkl")
rows = {}
for pool in ("cross", "same"):
    for k, factor in ((1, 0.5), (3, 0.75)):
        col = f"sse_{pool}{k}"; sub = m[m[col].notna()]
        rows[f"{pool} k={k}: V1 on the matched {len(sub)}"] = merit.merit(sub).pct
        rows[f"{pool} k={k}: transfer"] = merit.merit(sub.assign(v=sub[col]), "v").pct
        rows[f"{pool} k={k}: non-repeating part (x{factor})"] = merit.merit(sub.assign(v=factor * sub[col]), "v").pct
    sub = m[m[f"sse_{pool}_plain"].notna()]
    rows[f"{pool}: mean measured yaw of 3 matched passes"] = merit.merit(sub.assign(v=sub[f"sse_{pool}_plain"]), "v").pct
print(pd.DataFrame(rows).T.round(1).to_string())
w = merit.windows().set_index("window_id")
x = m.join(w[["group"]], on="window_id")
print("median input distance of the nearest pass (1 = 10 deg of wheel, 1 m/s, 0.15 throttle, rms): cross", x.groupby("group").d_cross1.median().round(2).to_dict(), "same", x.groupby("group").d_same1.median().round(2).to_dict())
# hybrid rows: V1 on gripping, matched mean on sliding (and the reverse), V1 where unmatched
for pool in ("cross", "same"):
    v = np.where((x.group == "sliding") & x[f"sse_{pool}_plain"].notna(), x[f"sse_{pool}_plain"], x.sse)
    print(f"V1 on gripping turns, mean of 3 matched {pool} passes on sliding turns (V1 where unmatched):", merit.merit(x.assign(v=v), "v").pct.round(1).to_dict())

print("\nsizing through merit (scale V1's squared errors by group):")
base = merit.merit(x)
g0, s0 = base.pct["gripping"], base.pct["sliding"]
tab = {}
for g in (12.4, 11.6, 11.0, 10.3, 10.0, 9.0, 8.5):
    tab[g] = {s: merit.merit(x.assign(v=x.sse * np.where(x.group == "sliding", (s / s0) ** 2, (g / g0) ** 2)), "v").pct["all"] for s in (40.4, 35, 30, 25, 22, 20, 15)}
print(pd.DataFrame(tab).T.round(1).rename_axis("gripping / sliding").to_string())
for target in (14.0, 12.0, 10.0):
    need = {}
    for g in (12.4, 11.6, 11.0, 10.3, 9.0):
        lo, hi = 0.0, 60.0
        for _ in range(40):
            mid = (lo + hi) / 2
            val = merit.merit(x.assign(v=x.sse * np.where(x.group == "sliding", (mid / s0) ** 2, (g / g0) ** 2)), "v").pct["all"]
            lo, hi = (mid, hi) if val < target else (lo, mid)
        need[g] = round(lo, 1)
    print(f"all turns {target}: sliding must be at or below (by gripping figure):", need)

for variant in ("V1", "V3"):
    for k in (1, 2, 3):
        e = pd.read_pickle(C / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")
        print(variant, "rotation", k, {p: np.round(np.asarray(v, float), 3).tolist() for p, v in e["xs"].items()})
