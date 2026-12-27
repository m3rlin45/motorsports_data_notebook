"""Y4 debugging before the header: input channels only (rpm, gear, speed, throttle, brake) on 192 turns of rotation 1's fit frame.
No yaw, no flag, no simulation, no score."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import harness as h, merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
fit1, _ = h.rotation(h.dev(), 1)
s = h.draw(fit1, 16, 4)
ex = merit.extra()
print("debug turns", len(s), "dates", s.date.nunique(), "sessions", s.sid.nunique())
rows = []
for r in s.itertuples():
    t, e = r.turn, ex.loc[r.window_id]
    gear = np.round(e.gear)
    d = pd.DataFrame(dict(wid=r.window_id, sid=r.sid, period=r.period, t=t.t - t.t[0], speed=t.speed, rpm=e.rpm, gear=gear, thr=e.throttle, brk=e.brake,
                          acc=np.gradient(t.speed, t.t) / 9.80665))
    d["rho"] = d.rpm / d.speed
    d["chg"] = np.concatenate([[False], np.diff(gear) != 0])
    rows.append(d)
f = pd.concat(rows, ignore_index=True)
print("fixes", len(f), "gear counts", f.gear.value_counts().to_dict())
print("speed range", f.speed.min(), f.speed.max(), "rpm range", f.rpm.min(), f.rpm.max())
print("throttle range", f.thr.min(), f.thr.max(), "brake range", f.brk.min(), f.brk.max())
light = (f.thr < 0.3) & (f.brk < 1) & (f.acc.abs() < 0.15) & (f.gear >= 1) & (f.speed > 8) & (f.rpm > 1500)
print("light fixes", int(light.sum()))
print("rho by gear, light fixes:"); print(f[light].groupby("gear").rho.describe(percentiles=[.05, .5, .95]).round(2))
print("rho by gear and period, light fixes (median, n):"); print(f[light].groupby(["period", "gear"]).rho.agg(["median", "count"]).round(2))
ref = f[light].groupby("gear").rho.median()
f["slip"] = f.rho / f.gear.map(ref) - 1
# gear 0
z = f[f.gear == 0]
print("gear 0 fixes", len(z), "in turns", z.wid.nunique(), "of", f.wid.nunique(), "sessions", z.sid.nunique(), "of", f.sid.nunique())
print("gear 0: speed", z.speed.describe().round(1).to_dict()); print("gear 0: thr", z.thr.describe().round(2).to_dict()); print("gear 0: brk", z.brk.describe().round(1).to_dict())
print("gear 0: rpm", z.rpm.describe().round(0).to_dict())
for g in ref.index:
    print(" gear 0 fixes with rho within 5% of gear", g, ":", int(((z.rho / ref[g] - 1).abs() < 0.05).sum()))
frac0 = f.groupby("wid").apply(lambda d: (d.gear == 0).mean())
print("share of a turn's fixes at gear 0: quantiles", frac0.quantile([.5, .75, .9, .95, 1]).round(2).to_dict(), "turns entirely 0:", int((frac0 == 1).sum()))
# runs of gear 0: lengths
lens = []
for wid, d in f.groupby("wid"):
    g0 = (d.gear.values == 0).astype(int); run = 0
    for v in g0:
        if v: run += 1
        elif run: lens.append(run); run = 0
    if run: lens.append(run)
print("gear-0 run lengths (fixes): n", len(lens), "quantiles", np.quantile(lens, [.1, .25, .5, .75, .9, 1]) if lens else None)
# transitions
trans = {}
for wid, d in f.groupby("wid"):
    g = d.gear.values
    for i in np.flatnonzero(g[1:] != g[:-1]):
        trans[(g[i], g[i + 1])] = trans.get((g[i], g[i + 1]), 0) + 1
print("gear transitions", trans)
# slip around gear changes (to nonzero gear from nonzero or zero): slip in the new gear by fixes after the change; slip in the old gear by fixes before
for name, cond in (("into a gear (from any)", lambda a, b: b >= 1), ("out of a gear (to any)", lambda a, b: a >= 1)):
    acc = {}
    for wid, d in f.groupby("wid"):
        g = d.gear.values; sl = d.slip.values
        for i in np.flatnonzero(g[1:] != g[:-1]):
            if not cond(g[i], g[i + 1]): continue
            for k in range(-12, 13):
                j = i + 1 + k
                if 0 <= j < len(g) and ((k >= 0 and g[j] == g[i + 1]) or (k < 0 and g[j] == g[i])) and np.isfinite(sl[j]):
                    acc.setdefault(k, []).append(sl[j])
    print(name, "| fixes relative to the change: median slip, 10%, 90%, n")
    for k in sorted(acc):
        a = np.array(acc[k]); print(f"   {k:+3d}: {np.median(a):+.3f} {np.quantile(a, .1):+.3f} {np.quantile(a, .9):+.3f} {len(a)}")
# slip distribution by throttle away from changes (8 fixes after a change excluded, causal)
since = []
for wid, d in f.groupby("wid"):
    c = d.chg.values; k = 99; out = []
    for v in c:
        k = 0 if v else k + 1; out.append(k)
    since += out
f["since"] = since
ok = (f.gear >= 1) & (f.since >= 8) & (f.speed > 8) & (f.rpm > 1500)
f["thrband"] = pd.cut(f.thr, [-1, 0.05, 0.3, 0.6, 2])
print("slip by throttle band, valid fixes:"); print(f[ok].groupby("thrband", observed=True).slip.describe(percentiles=[.01, .05, .5, .95, .99]).round(3))
print("slip under braking over 5 bar:"); print(f[ok & (f.brk > 5)].slip.describe(percentiles=[.01, .05, .5, .95, .99]).round(3))
print("per session light-throttle median slip (session offset): n sessions", f[light].groupby("sid").slip.median().describe().round(4).to_dict())
print("within session-gear scatter (5-95%) of light slip, median over cells with 50+:", f[light].groupby(["sid", "gear"]).slip.agg(lambda x: x.quantile(.95) - x.quantile(.05) if len(x) >= 50 else np.nan).median())
print("valid share of fixes:", ok.mean())
print("speed<8 share", (f.speed <= 8).mean(), "rpm<1500 share", (f.rpm <= 1500).mean())
