
import numpy as np, pandas as pd
import harness as h, merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
dev = h.dev()
print(dev.columns.tolist(), len(dev))
r = dev.iloc[0]
t = r.turn
print(type(t), [a for a in dir(t) if not a.startswith('_')])
print(r.window_id, r.date, r.kind, r.period, r.circuit, len(t.t), t.t[:5], np.median(np.diff(t.t)))
w = merit.windows()
print(w.head().to_string()); print(w.groupby('kind').samples.describe().round(0).to_string())
print(w.groupby(['date','circuit']).size().to_string())
e = merit.extra()
print(e.columns.tolist())
x = e.loc[r.window_id]
for c in ['lat_g','long_g','throttle','brake','rpm','gear','lat_acc','long_acc','lat_tyre','x','y','course','lap','lat_g_doppler','lat_g_position','raw_yaw']:
    v = x[c]; print(c, None if v is None else (np.round(v[:4],3), np.isfinite(v).mean()))
print(x.session_start, x.mu, x.throttle_channel, x.brake_channel, x.has_rpm, x.has_gear)
print(dev.window_id.head(8).tolist())
t2 = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/chair_target_dc.pkl"); print(t2.columns.tolist()[:12], t2.columns.tolist()[-22:])
ev = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/z3/eval/V1_r1_814.pkl"); print(type(ev), list(ev) if isinstance(ev, dict) else None); print(ev['check'].columns.tolist()); print(ev['xs'])
