"""Y2 pre-header debugging on the 200 debugging turns: onset port against physics's saved onsets, gear ratio by period and
session, internal shapes of the classifier's debug output. No scored number."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y2lib as L
ids = [x.strip() for x in open(HERE / "dbg_ids.txt")]
W = L.load(ids); B = L.build(W)
ph = pd.read_pickle(L.C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
same = diff = 0; deltas = []
for o in B.flag:
    wid = W[o.i].wid
    if wid in ph.index:
        deltas.append(o.on - int(ph.on[wid])); same += o.on == int(ph.on[wid]); diff += o.on != int(ph.on[wid])
print("flagged debug turns", len(B.flag), "| in physics's table", same + diff, "| same onset fix", same, "| differences (fixes)", sorted(set(deltas)))
print("columns of physics's table:", list(ph.columns)[:12])
rows = []
for a in W:
    if a.cal.any():
        for g in np.unique(a.gear[a.cal]):
            v = a.rps[a.cal & (a.gear == g)]
            rows.append(dict(sid=a.sid, period=a.period, circuit=a.circuit, gear=int(g), n=len(v), k=float(np.median(v))))
k = pd.DataFrame(rows)
print("calibration fixes per window: share of windows with any", round(float(np.mean([a.cal.any() for a in W])), 2), "| share of fixes", round(float(np.mean(np.concatenate([a.cal for a in W]))), 3))
print("rpm over speed, median per period and gear (debug windows, window medians weighted equally):")
print(k[k.n >= 5].groupby(["gear", "period"]).k.agg(["median", "count", "std"]).round(2).to_string())
print(k[k.n >= 5].groupby(["gear", "circuit"]).k.agg(["median", "count"]).round(2).to_string())
s = pd.read_pickle(HERE / "scores_primary_debug.pkl")
for name, r in s["res"].items():
    print(name, "| scores finite", int(np.isfinite(r["score"]).sum()), "of", len(r["score"]), "| pair scores finite", int(np.isfinite(r["pair_score"]).sum()), "of", len(r["pair_score"]), "| configs", r["configs"], "| fit thresholds for", list(r["thr_fit"]))
print("valid slip fixes share", round(float(np.mean(np.concatenate([a.valid for a in W]))), 3), "| gear 0 share", round(float(np.mean(np.concatenate([a.gear == 0 for a in W]))), 3))
