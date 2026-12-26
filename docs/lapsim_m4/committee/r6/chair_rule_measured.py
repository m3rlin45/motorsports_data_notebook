"""Measured-only facts for choosing the slide rule's thresholds. Reads no model output and no error column."""
import sys, numpy as np, pandas as pd
sys.path.insert(0, 'data')
import merit, harness as h
pd.set_option('display.width', 250); pd.set_option('display.max_rows', 200)
dev = h.dev(); w = merit.windows().set_index('window_id')
dts = np.concatenate([np.diff(r.turn.t) for r in dev.itertuples()]); print('sample step: median %.3f s' % np.median(dts))
# gyro and steering noise: sample-to-sample scatter about a 5-point median, and yaw while the wheel is near centre
from scipy.signal import medfilt
hf_y, hf_s, centre = [], [], []
for r in dev.itertuples():
    y, s = r.turn.yaw, r.turn.steer
    hf_y.append(y - medfilt(y, 5)); hf_s.append(s - medfilt(s, 5)); centre.append(y[np.abs(s) < 2])
hf_y, hf_s, centre = map(np.concatenate, (hf_y, hf_s, centre))
print('gyro sample scatter: sd %.2f deg/s, 99.9%% %.2f' % (hf_y.std(), np.percentile(np.abs(hf_y), 99.9)))
print('steering sample scatter: sd %.2f deg, 99.9%% %.2f' % (hf_s.std(), np.percentile(np.abs(hf_s), 99.9)))
print('yaw with wheel within 2 deg of centre (%d fixes): median |yaw| %.1f, 95%% %.1f deg/s' % (len(centre), np.median(np.abs(centre)), np.percentile(np.abs(centre), 95)))
def run(turn, st, yw):
    m = (np.abs(turn.steer) > st) & (np.abs(turn.yaw) > yw) & (np.sign(turn.steer) != np.sign(turn.yaw))
    b = c = 0
    for f in m:
        c = c + 1 if f else 0; b = max(b, c)
    return b
rows = []
ids = [r.window_id for r in dev.itertuples()]
kind = w.loc[ids, 'kind'].to_numpy(); swing = w.loc[ids, 'swing'].to_numpy(); cur = (w.loc[ids, 'counter_s'] >= 0.12).to_numpy()
for st in (10, 20, 30):
    for yw in (3, 5, 8, 10):
        n = np.array([run(r.turn, st, yw) for r in dev.itertuples()])
        for T in (3, 5, 8, 13):
            f = n >= T
            rows.append(dict(steer=st, yaw=yw, secs=round(T*0.04, 2), turns=int(f.sum()), pct=round(100*f.mean(), 1), in_dc=int((f & (kind == 'direction change')).sum()),
                             dc_left=int((~f & (kind == 'direction change')).sum()), swing_gt5_pct=round(100*(swing[f] > 5).mean(), 0), median_swing=round(float(np.median(swing[f])), 1),
                             also_current=int((f & cur).sum()), current_missed=int((cur & ~f).sum())))
print(pd.DataFrame(rows).to_string(index=False))
print('unflagged-by-anything baseline: swing>5 in %.0f%% of all turns, median %.1f' % (100*(swing > 5).mean(), np.median(swing)))
