"""Y2 pre-header debugging: data schema on at most 200 turns of rotation 1's fit frame. No scored number."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(C / "data"))
import harness as h, merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
dev = h.dev()
print("dev columns", list(dev.columns), "rows", len(dev))
fit, check = h.rotation(dev, 1)
w = merit.windows().set_index("window_id")
print("windows columns", list(w.columns))
# 200 turns of the fit frame: every 30th plus the first flagged long ones up to 200
ids = list(fit.window_id[::max(1, len(fit) // 150)][:150])
longs = [x for x in fit.window_id if w.counter_s[x] >= 0.3 and x not in ids][:50]
ids = ids + longs
print("debug turns", len(ids))
sub = fit[fit.window_id.isin(ids)].reset_index(drop=True)
ex = merit.extra()
print("extra columns", list(ex.columns))
e = ex.loc[sub.window_id]
r = sub.iloc[0]; t = r.turn
print("row example", {k: (v if not hasattr(v, 't') else 'Turn') for k, v in r.items()})
print("turn fields", [a for a in dir(t) if not a.startswith('_')])
print("dt", np.round(np.diff(t.t)[:5], 4), "len", len(t.t), "t0", t.t[0])
x = e.iloc[0]
for k, v in x.items():
    if isinstance(v, np.ndarray):
        print(k, v.dtype, v.shape, "nan%", round(100 * float(np.mean(~np.isfinite(v))), 1), np.round(v[:6], 3))
    else:
        print(k, type(v), v)
print("window_id examples", list(sub.window_id[:5]))
print("circuits", sub.circuit.value_counts().to_dict(), "| sids", sub.sid.nunique(), "| dates", sub.date.nunique(), "| periods", sub.period.value_counts().to_dict())
print("installation", sub.installation.value_counts().to_dict() if 'installation' in sub else None)
dts = np.concatenate([np.diff(tt.t) for tt in sub.turn]); print("dt quantiles", np.quantile(dts, [0, .01, .5, .99, 1]).round(4))
ln = np.array([len(tt.t) for tt in sub.turn]); print("samples quantiles", np.quantile(ln, [0, .1, .5, .9, 1]))
g = np.concatenate([np.asarray(v, float) for v in e.gear if v is not None]); print("gear values", pd.Series(np.round(g, 2)).value_counts().head(15).to_dict(), "nan%", 100 * np.mean(~np.isfinite(g)))
rp = np.concatenate([np.asarray(v, float) for v in e.rpm if v is not None]); print("rpm quantiles", np.nanquantile(rp, [0, .01, .5, .99, 1]).round(0), "nan%", 100 * np.mean(~np.isfinite(rp)))
print("None counts", {c: int(e[c].map(lambda v: v is None).sum()) for c in e.columns})
th = np.concatenate([np.asarray(v, float) for v in e.throttle]); print("throttle q", np.nanquantile(th, [0, .1, .5, .9, 1]).round(2))
bk = np.concatenate([np.asarray(v, float) for v in e.brake]); print("brake q", np.nanquantile(bk, [0, .1, .5, .9, .99, 1]).round(2))
print("bank none", sum(tt.bank is None for tt in sub.turn), "grade none", sum(tt.grade is None for tt in sub.turn))
print("session_start", e.session_start.iloc[:3].tolist(), "lap ex", np.unique(e.lap.iloc[0])[:5])
# rpm stair-step? check update rate of rpm, throttle, x
for name in ("rpm", "throttle", "brake", "x", "gear", "lat_g", "course"):
    v = np.asarray(e[name].iloc[1], float); print(name, "share of fixes equal to previous:", round(float(np.mean(np.diff(v) == 0)), 2))
print("speed vs steer repeated:", round(float(np.mean(np.diff(sub.turn[1].speed) == 0)), 2), round(float(np.mean(np.diff(sub.turn[1].steer) == 0)), 2))
print("turn-length overlap? consecutive windows same sid:", sub.window_id[:3].tolist())
print(w.loc[ids, ["counter_s", "group", "kind"]].groupby(["group", "kind"]).size())
