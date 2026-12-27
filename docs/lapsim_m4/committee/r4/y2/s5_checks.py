"""Y2 checks after the freeze: the onset port against physics's saved table on all flagged turns; counts for the report.
Added after the header (it promised the comparison); no new scored number."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y2lib as L
W = L.load(); B = L.build(W)
ph = pd.read_pickle(L.C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
d = np.array([o.on - int(ph.on[W[o.i].wid]) for o in B.flag])
print("flagged turns", len(B.flag), "| same onset fix as physics's table:", int((d == 0).sum()), "| differences in fixes:", sorted(set(d.tolist())))
long = [o for o in B.flag if o.long]
print("runs of 0.3 s or more:", len(long), "| dates", len({W[o.i].date for o in long}), "| sessions", len({W[o.i].sid for o in long}), "| by circuit", pd.Series([W[o.i].circuit for o in long]).value_counts().to_dict(),
      "| by period", pd.Series([W[o.i].period for o in long]).value_counts().to_dict(), "| by check group", pd.Series([W[o.i].rot for o in long]).value_counts().sort_index().to_dict())
print("shorter runs:", len(B.flag) - len(long), "| dates", len({W[o.i].date for o in B.flag if not o.long}))
print("onset to decision fix: 8 fixes; onset fix index (long) quantiles 0/5/25/50 %:", np.quantile([o.on for o in long], [0, .05, .25, .5]).tolist())
print("sessions", len({a.sid for a in W}), "| circuits", sorted({a.circuit for a in W}), "| dates per circuit", pd.Series({a.date: a.circuit for a in W}).value_counts().to_dict())
z = pd.read_csv(HERE / "zero_check.csv")
print(z.reindex(z["zero i"].abs().sort_values(ascending=False).index).head(4).to_string(index=False))
s = pd.read_pickle(HERE / "scores_primary.pkl")
y = s["design"]["y"]; print("primary examples", len(y), "positives", int(y.sum()))
