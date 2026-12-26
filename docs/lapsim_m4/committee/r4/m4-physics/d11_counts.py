"""m4-physics, round 4. A few counts for the memo from onsets.pkl and samples.pkl."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit
on = pd.read_pickle(HERE / "onsets.pkl")
print("flagged turns with tail-out swing above 20 / 30 / 45 deg:", int((on.swing > 20).sum()), int((on.swing > 30).sum()), int((on.swing > 45).sum()), "of", len(on))
print("largest five swings:", on.swing.nlargest(5).round(1).tolist(), "| their counter-steer lengths", on.loc[on.swing.nlargest(5).index, "dur"].round(2).tolist())
print("speed at onset quartiles:", on.speed.quantile([.25, .5, .75]).round(1).tolist(), "| 0.3 s or more:", on[on.dur >= 0.3].speed.quantile([.25, .5, .75]).round(1).tolist())
print("sessions with a flagged turn:", on.sid.nunique(), "| dates", on.date.nunique())
t = pd.read_pickle(HERE / "samples.pkl")
print("sessions in all:", t.sid.nunique(), "| V1 front grip range", round(float(t.fgrip.min()), 2), round(float(t.fgrip.max()), 2), "| ratio", round(float(t.ratio.min()), 2), round(float(t.ratio.max()), 2), "| delay", round(float(t.delay.min()), 3), round(float(t.delay.max()), 3))
w = merit.windows().set_index("window_id")
x = on.set_index("window_id").join(w[["samples"]])
print("fixes from onset to end of counter-steer as share of all fixes:", round(100 * float((np.maximum(on.pk, on.i1) + 1 - on.on).sum()) / float(w.loc[t.window_id, "samples"].sum()), 2), "%")
print("share of V1 squared error of all turns inside onset..end of counter-steer:", round(100 * float(on.sse_out.sum()) / float(sum(float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw))), 1), "% (onset to peak only)")
