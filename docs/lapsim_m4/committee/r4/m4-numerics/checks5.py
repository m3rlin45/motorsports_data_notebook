
"""m4-numerics, round 4. Read-only: is the gyro signal mixed with roll or pitch rate? The stored yaw is raw_yaw times 0.973
(9 dates) or 1.139 (18 dates). If 1.139 is a tilt of the sensor (29 deg), the raw signal also carries 0.48 of the rate about a
horizontal axis. Roll rate is close to roll gradient x d(lateral g)/dt, pitch rate to pitch gradient x d(longitudinal g)/dt.
Regress (gyro yaw - path turn rate) on those derivatives, by installation, gripping turns."""
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
G = 9.80665
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")
K = 5
ker = np.ones(K) / K
acc = {}
for wid in pred.index:
    if w.group[wid] != "gripping":
        continue
    t, e = dev.turn[wid], ex.loc[wid]
    if len(t.t) < 30:
        continue
    u = np.maximum(t.speed, 8); y = t.yaw
    sm = lambda v: np.convolve(v, ker, "same")
    path = np.degrees(e.lat_g * G / u)
    d = sm(y - path)
    x1 = np.gradient(sm(e.lat_acc), t.t)                 # g/s, roll-rate proxy
    x2 = np.gradient(sm(e.long_acc), t.t)                # g/s, pitch-rate proxy
    x3 = np.degrees(np.gradient(sm(np.radians(y) / u), t.t))   # d(yaw/speed)/dt, deg/s per metre: the kinematic sideslip term per metre of lever arm
    x4 = np.gradient(sm(e.lat_g), t.t)                   # g/s from GPS
    res = pred.pred[wid] - y
    X = np.column_stack([x1, x2, x3, x4, d, sm(res), np.gradient(sm(y), t.t)])[K:-K]
    X = X[np.isfinite(X).all(axis=1)]
    key = str(dev.installation[wid])
    a = acc.setdefault(key, [np.zeros((7, 7)), 0, 0.0])
    a[0] += X.T @ X; a[1] += len(X); a[2] += float(y @ y)
names = ["d(lat_acc)/dt", "d(long_acc)/dt", "d(yaw/u)/dt", "d(lat_g)/dt", "gyro-path", "V1 residual", "yaw rate of change"]
for key, (S, n, yy) in acc.items():
    print("installation", key, "fixes", n)
    for target, label in ((4, "gyro - path (GPS)"), (5, "V1 residual (model - gyro)")):
        for cols in ([0], [0, 1], [0, 1, 2], [6]):
            A = S[np.ix_(cols, cols)]; b = S[cols, target]
            coef = np.linalg.solve(A, b)
            r2 = float(coef @ b) / S[target, target]
            print(f"   {label:28s} on {[names[c] for c in cols]}: coef {np.round(coef, 3).tolist()}  share of power explained {r2:.3f}")
