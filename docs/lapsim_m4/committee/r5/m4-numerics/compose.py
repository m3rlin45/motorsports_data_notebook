
"""m4-numerics, round 5. Read-only arithmetic on saved per-turn squared errors (r4/y7/per_window.csv, r4/y3/out/score_814.pkl).
Composition by the measured flag (not causal, not an arm): one arm's squared error on gripping turns, another's on flagged turns."""
import sys
from pathlib import Path
import pandas as pd
HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "data"))
import merit
y7 = pd.read_csv(C / "r4" / "y7" / "per_window.csv").set_index("window_id")
y3 = pd.read_pickle(C / "r4" / "y3" / "out" / "score_814.pkl").set_index("window_id")
w = merit.windows().set_index("window_id")
rows = lambda s: merit.merit(pd.DataFrame(dict(window_id=s.index, sse=s.values))).pct
print("V1 columns agree:", float((y7.V1 - y3.sse_V1[y7.index]).abs().max()))
for a in ("V1", "T0", "T1", "T2", "loco"):
    m = rows(y7[a]); print(f"Y7 {a}: all {m['all']:.2f} gripping {m['gripping']:.2f} sliding {m['sliding']:.2f}")
slide = w.index[w.group == "sliding"]
print("\ngripping turns from the Y7 arm in the row, flagged turns from the Y3 arm in the column: all turns (direction change)")
out = {}
for g in ("V1", "T0", "T1", "T2", "loco"):
    r = {}
    for f in ("V1", "A0", "A1", "B", "C"):
        s = y7[g].copy(); s[slide] = y3["sse_" + f][slide]; m = rows(s); r[f] = f"{m['all']:.1f} ({m['direction change']:.1f})"
    out[g] = r
print(pd.DataFrame(out).T.to_string())
