"""The remaining direction changes whose yaw never reverses: measured signals only."""
import sys, numpy as np, pandas as pd
sys.path.insert(0, 'data')
import merit, harness as h
t = pd.read_pickle('r6/recut_S.pkl').set_index('window_id')
dev = h.dev()
def longest(m):
    b = c = 0
    for f in m:
        c = c + 1 if f else 0; b = max(b, c)
    return b * 0.04
rows = []
for r in dev.itertuples():
    x = t.loc[r.window_id]
    if x.kind != 'direction change' or x.S or x.yawrev: continue
    s, y, tt = r.turn.steer, r.turn.yaw, r.turn.t
    main = np.sign(np.sum(y))                      # the way the car turns
    against = np.sign(s) == -main
    rows.append(dict(window_id=r.window_id, circuit=x.circuit, dur=tt[-1]-tt[0], old_flag=bool(x.slide),
        t_against30=float(np.sum(against & (np.abs(s) > 30)) * 0.04), run_against30=longest(against & (np.abs(s) > 30)),
        run_S=longest((np.abs(s) > 30) & (np.abs(y) > 5) & (np.sign(s) != np.sign(y))),
        peak_against=float(np.max(np.abs(s[against])) if against.any() else 0), yaw_other=float(np.max(-main * y)),
        yaw_during=float(np.median(np.abs(y[against & (np.abs(s) > 30)])) if (against & (np.abs(s) > 30)).any() else np.nan),
        where=float(np.mean(tt[against & (np.abs(s) > 30)] - tt[0]) / (tt[-1]-tt[0])) if (against & (np.abs(s) > 30)).any() else np.nan))
d = pd.DataFrame(rows); print(len(d), 'turns;', d.circuit.value_counts().to_dict(), '; caught by the earlier 20/8/0.12 flag:', int(d.old_flag.sum()))
print(d[['dur','t_against30','run_against30','run_S','peak_against','yaw_other','yaw_during','where']].describe(percentiles=[.1,.25,.5,.75,.9]).round(2).to_string())
print('longest counter-steer beyond 30 deg: under 0.12 s %d, 0.12-0.2 s %d, 0.2 s or more %d' % ((d.run_against30 < 0.12-1e-9).sum(), ((d.run_against30 >= 0.12-1e-9) & (d.run_against30 < 0.2-1e-9)).sum(), (d.run_against30 >= 0.2-1e-9).sum()))
print('of those 0.2 s or more: rule-S run (needs yaw over 5 deg/s the other way)', d[d.run_against30 >= 0.2-1e-9].run_S.round(2).tolist()[:40])
print('opposite steering sits in: first third %d, middle %d, last third %d' % ((d['where'] < 1/3).sum(), ((d['where'] >= 1/3) & (d['where'] <= 2/3)).sum(), (d['where'] > 2/3).sum()))
print('yaw the other way peaks: under 3 deg/s %d, 3-8 %d, over 8 (but under 0.12 s) %d' % ((d.yaw_other < 3).sum(), ((d.yaw_other >= 3) & (d.yaw_other < 8)).sum(), (d.yaw_other >= 8).sum()))
