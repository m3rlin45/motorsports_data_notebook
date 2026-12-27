"""Chair. Are the turns where measured yaw opposes the steering real slides? Measured signals only, development dates."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h

pd.set_option("display.width", 250)
dev = h.dev().set_index("window_id")
extra = pd.read_pickle(HERE / "data" / "dev_extra.pkl").set_index("window_id")
rows = []
for wid, r in dev.iterrows():
    turn, e = r.turn, extra.loc[wid]
    t = turn.t
    rate = turn.yaw - np.degrees(e.lat_g * 9.80665 / np.maximum(turn.speed, 8))   # sideslip rate, deg/s: yaw minus the path's turn rate
    cum = np.concatenate([[0.0], np.cumsum(0.5 * (rate[1:] + rate[:-1]) * np.diff(t))])
    hi = np.searchsorted(t, t + 2.0, "right") - 1
    swing = float(np.nanmax(np.abs(cum[hi] - cum)))                                # largest change of sideslip angle within any 2 s
    counter = (np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8) & (np.sign(turn.steer) != np.sign(turn.yaw))
    best = run = 0; end = -1
    for i, flag in enumerate(counter):
        run = run + 1 if flag else 0
        if run > best:
            best, end = run, i
    row = dict(window_id=wid, kind=r.kind, date=r.date, circuit=r.circuit, counter_s=best * 0.04, swing=swing, rate_rms=float(np.sqrt(np.nanmean(rate**2))))
    if best:
        a = end - best + 1
        pre = slice(max(0, a - 25), a + 1)                                         # the second before the run starts
        row.update(throttle_pre=float(np.nanmean(e.throttle[pre])), brake_pre=float(np.nanmean(e.brake[pre])), long_pre=float(np.nanmean(e.long_g[pre])),
                   lat_pre=float(np.nanmean(np.abs(e.lat_g[pre]))), speed_pre=float(turn.speed[a]),
                   rpm_rise=float(np.nanmax(e.rpm[pre]) / max(np.nanmin(e.rpm[pre]), 1) - 1), speed_rise=float(turn.speed[pre].max() / turn.speed[pre].min() - 1),
                   rate_into=float(np.nanmean((rate * np.sign(turn.yaw))[max(0, a - 12):end + 1])))
    rows.append(row)
t = pd.DataFrame(rows)
t.to_pickle(HERE / "chair_sideslip.pkl")
t["group"] = pd.cut(t.counter_s, [-1, 0.0, 0.11, 0.29, 0.59, 99], labels=["none", "under 0.12 s", "0.12-0.3 s", "0.3-0.6 s", "0.6 s or more"])
q = t.groupby("group", observed=True).swing.describe(percentiles=[.25, .5, .75, .9]).round(1)
print("largest change of sideslip angle within 2 s (deg), by longest run of yaw opposing steering:"); print(q.to_string())
for limit in (5, 8, 12):
    print(f"share of turns with a swing above {limit} deg:", (100 * t.groupby("group", observed=True).swing.apply(lambda s: (s > limit).mean())).round(0).to_dict())
f = t[t.counter_s >= 0.3]
print("\nthe second before runs of 0.3 s or more (", len(f), "turns ):")
print(f[["throttle_pre", "brake_pre", "long_pre", "lat_pre", "speed_pre", "rpm_rise", "speed_rise", "rate_into"]].describe(percentiles=[.25, .5, .75]).round(2).to_string())
f = f.assign(context=np.select([f.brake_pre > 2, f.throttle_pre > 0.5, f.throttle_pre < 0.15], ["braking", "on throttle", "off throttle, no brake"], "part throttle"))
print(f.context.value_counts().to_dict())
print("wheelspin sign (rpm rising more than 5 points faster than speed in that second):", round(float(((f.rpm_rise - f.speed_rise) > 0.05).mean()), 2))
print("by circuit:", f.circuit.value_counts().to_dict(), "| by date (top 8):", f.date.value_counts().head(8).to_dict(), "| dates", f.date.nunique())
big = t[t.swing > 8]
print("\nturns with a sideslip swing above 8 deg:", len(big), "of", len(t), "by kind", big.kind.value_counts().to_dict(), "| of them flagged at 0.12 s:", int((big.counter_s >= 0.12).sum()))
