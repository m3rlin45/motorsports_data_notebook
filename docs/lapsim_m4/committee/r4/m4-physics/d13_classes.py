"""m4-physics, round 4. Flagged turns split by whether the car went on to turn the other way (a change of direction)
or kept turning one way (a caught slide), and by length of the opposite lock. From saved tables; nothing fitted."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
w = merit.windows().set_index("window_id")
t = pd.read_pickle(HERE / "samples.pkl").set_index("window_id")
on = pd.read_pickle(HERE / "onsets.pkl").set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index)
total = sse0.sum()
rows = []
for wid, f in on.iterrows():
    r = t.loc[wid]; s = f.s; tt = r.t.astype(float)
    y, p, st, u = r.yaw.astype(float) * s, r.pred.astype(float) * s, r.steer.astype(float) * s, np.maximum(r.speed.astype(float), 8)
    i0, i1, o, pk = int(f.i0), int(f.i1), int(f.on), int(f.pk)
    after = slice(i1 + 1, min(len(y), i1 + 51))
    other = bool((y[after] < -8).any())                      # within 2 s after the opposite lock the car turns the other way
    # steering crosses zero (last crossing before the run) and the yaw's crossing after it
    zc = np.flatnonzero(st[:i0 + 1] > 0); zs = int(zc[-1]) if len(zc) else 0
    ym = np.flatnonzero(y[zs:] < 0); yp = np.flatnonzero(p[zs:] < 0)
    hold_end = max(pk, i1)
    held = p[o] * u[o] / u
    e = p - y
    rows.append(dict(window_id=wid, other=other, dur=f.dur, swing=f.swing, sse=sse0[wid], sse_run=float(e[i0:i1 + 1] @ e[i0:i1 + 1]), sse_seg=float(e[o:hold_end + 1] @ e[o:hold_end + 1]),
                     sse_hold=float((held - y)[o:hold_end + 1] @ (held - y)[o:hold_end + 1]), n_seg=hold_end + 1 - o,
                     lag_meas=float(tt[zs + ym[0]] - tt[zs]) if len(ym) else np.nan, lag_v1=float(tt[zs + yp[0]] - tt[zs]) if len(yp) else np.nan,
                     steer_rate=float(np.max(np.abs(np.gradient(st, tt)[max(0, i0 - 12):i0 + 1]))), yaw_run=float(np.mean(y[i0:i1 + 1])), pred_run=float(np.mean(p[i0:i1 + 1])), steer_run=float(np.mean(st[i0:i1 + 1])),
                     yaw_after=float(np.min(y[after])) if after.start < len(y) else np.nan, speed=f.speed, slip_pre=f.slip_pre, thr=f.thr, lat=f.lat))
x = pd.DataFrame(rows).set_index("window_id")
x["cls"] = pd.cut(x.dur, [0, 0.29, 0.59, 99], labels=["0.12-0.3", "0.3-0.6", "0.6 or more"])
x["type"] = np.where(x.other, "then turns the other way", "keeps turning one way")
g = x.groupby(["type", "cls"], observed=True).agg(turns=("sse", "size"), share_all_sse=("sse", lambda v: 100 * v.sum() / total), swing=("swing", "median"), speed=("speed", "median"), steer_rate=("steer_rate", "median"),
                                                    yaw_run=("yaw_run", "median"), v1_run=("pred_run", "median"), steer_run=("steer_run", "median"), lag_meas=("lag_meas", "median"), lag_v1=("lag_v1", "median"),
                                                    no_cross_meas=("lag_meas", lambda v: 100 * v.isna().mean()), thr=("thr", "median"), lat=("lat", "median"), slip8=("slip_pre", lambda v: 100 * (v > 0.08).sum() / max(1, v.notna().sum())))
g["rmse_seg_v1"] = np.sqrt(x.groupby(["type", "cls"], observed=True).sse_seg.sum() / x.groupby(["type", "cls"], observed=True).n_seg.sum())
g["rmse_seg_hold"] = np.sqrt(x.groupby(["type", "cls"], observed=True).sse_hold.sum() / x.groupby(["type", "cls"], observed=True).n_seg.sum())
print(g.round(2).to_string())
print("\nby type:"); print(x.groupby("type").agg(turns=("sse", "size"), share_all_sse=("sse", lambda v: 100 * v.sum() / total), swing=("swing", "median"), lag_meas=("lag_meas", "median"), lag_v1=("lag_v1", "median")).round(2).to_string())
print("share of all-turn squared error in flagged turns:", round(100 * x.sse.sum() / total, 1), "%")
x.to_pickle(HERE / "classes.pkl")
# same-place base for the two types, from d06's features: speed and lateral g differences
