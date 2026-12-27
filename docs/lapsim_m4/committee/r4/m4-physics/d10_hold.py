"""m4-physics, round 4. A kinematic check of one reading of the slides, with the timing taken from the measured signals
(an oracle on when; not a candidate, nothing fitted). Between the measured onset and the end of the counter-steer, replace
V1's yaw by
  A  the limit turn held: V1's yaw at onset scaled by onset speed over speed (constant lateral acceleration);
  B  A plus the rate at which the road wheels are unwound (steering rate over V1's fitted ratio): the driver keeps the
     front wheels along the path while the body rotates over them.
Reads samples.pkl and onsets.pkl."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

pd.set_option("display.width", 250)
t = pd.read_pickle(HERE / "samples.pkl").set_index("window_id")
on = pd.read_pickle(HERE / "onsets.pkl").set_index("window_id")


def smooth(x, n=5):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")


rows = []
seg_stats = {k: [0.0, 0.0, 0.0, 0] for k in ("to peak", "to end of counter-steer")}
for wid, f in on.iterrows():
    r = t.loc[wid]; s = f.s
    tt, u, yaw, pred, steer = r.t.astype(float), np.maximum(r.speed.astype(float), 8), r.yaw.astype(float), r.pred.astype(float), r.steer.astype(float)
    o, pk, i1 = int(f.on), int(f.pk), int(f.i1)
    hold = pred[o] * u[o] / u
    unwind = -np.gradient(smooth(steer), tt) / r.ratio
    e0 = pred - yaw
    row = dict(window_id=wid, sse=float(e0 @ e0))
    for name, end in (("to peak", pk), ("to end of counter-steer", max(pk, i1))):
        sl = slice(o, end + 1)
        for rule, guess in (("A", hold), ("B", hold + unwind)):
            q = pred.copy(); q[sl] = guess[sl]; e = q - yaw
            row[f"{rule} {name}"] = float(e @ e)
        seg_stats[name][0] += float(e0[sl] @ e0[sl]); seg_stats[name][1] += float((hold[sl] - yaw[sl]) @ (hold[sl] - yaw[sl])); seg_stats[name][2] += float((hold[sl] + unwind[sl] - yaw[sl]) @ (hold[sl] + unwind[sl] - yaw[sl])); seg_stats[name][3] += end + 1 - o
    rows.append(row)
x = pd.DataFrame(rows).set_index("window_id")
for name, (a, b, c, n) in seg_stats.items():
    print(f"inside the segment '{name}' ({n} fixes): rmse V1 {np.sqrt(a / n):.1f}, rule A {np.sqrt(b / n):.1f}, rule B {np.sqrt(c / n):.1f} deg/s")
allw = merit.windows()[["window_id"]].merge(t.assign(sse=[float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)])[["sse"]], left_on="window_id", right_index=True)
out = {"V1": merit.merit(allw).pct}
for col in [c for c in x.columns if c != "sse"]:
    v = allw.set_index("window_id").sse.copy(); v.loc[x.index] = x[col]
    out[col] = merit.merit(v.rename("v").reset_index(), "v").pct
print(pd.DataFrame(out).T.round(1).to_string())
for col in [c for c in x.columns if c != "sse"]:
    print(col, ": flagged turns better", int((x[col] < 0.8 * x.sse).sum()), "worse", int((x[col] > 1.25 * x.sse).sum()), "| by counter-steer 0.3 s or more: better", int((x[col] < 0.8 * x.sse)[on.dur >= 0.3].sum()), "worse", int((x[col] > 1.25 * x.sse)[on.dur >= 0.3].sum()))
