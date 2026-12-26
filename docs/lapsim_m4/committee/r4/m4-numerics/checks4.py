
"""m4-numerics, round 4. Read-only: channel timing. Lag between the gyro and the two lateral-acceleration instruments, what a
timing offset costs in the figure, and what one model shift per session or per date would buy (oracle, not a model)."""
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
G = 9.80665
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")
LAGS = np.round(np.arange(-0.20, 0.2001, 0.02), 2)
def M(table, column="sse"):
    return merit.merit(table.reset_index(drop=True), column).pct.round(1).to_dict()

rows = []
for wid in pred.index:
    t, e = dev.turn[wid], ex.loc[wid]
    u = np.maximum(t.speed, 8); y = t.yaw
    row = dict(window_id=wid, date=dev.date[wid], sid=dev.sid[wid], installation=str(dev.installation[wid]), period=dev.period[wid], group=w.group[wid], kind=dev.kind[wid], n=len(y), yy=float(y @ y))
    rate = np.gradient(y, t.t); row["rate2"] = float(rate @ rate)
    srate = np.gradient(t.steer, t.t); row["srate2"] = float(srate @ srate); row["ss"] = float(t.steer @ t.steer)
    inner = slice(6, len(y) - 6)
    for name in ("lat_g", "lat_acc"):
        path = np.degrees(e[name] * G / u)
        for lag in LAGS:                       # compare yaw(t) with path(t + lag): positive lag = the path signal is late
            q = np.interp(t.t + lag, t.t, path)
            d = (y - q)[inner]
            row[f"{name}_{lag:+.2f}"] = float(np.nansum(d * d))
    row["yy_inner"] = float(y[inner] @ y[inner])
    rows.append(row)
t = pd.DataFrame(rows)
g = t[t.group == "gripping"]
print("D1. cost of timing: rms yaw acceleration / rms yaw (1/s), so each 10 ms of timing error is that many %% of turn rate")
for grp, d in t.groupby("group"):
    print(f"   {grp}: {np.sqrt(d.rate2.sum() / d.yy.sum()):.2f} per s -> {np.sqrt(d.rate2.sum() / d.yy.sum()):.2f}% per 10 ms; steering: {np.sqrt(d.srate2.sum() / d.ss.sum()):.2f} per s")
for kind, d in g.groupby("kind"):
    print(f"   gripping {kind}: {np.sqrt(d.rate2.sum() / d.yy.sum()):.2f}% per 10 ms")
print("\nD2. gyro against path turn rate at the best common lag (gripping turns, inner fixes), by installation: best lag s, % of rms yaw at lag 0 and at the best lag")
for name in ("lat_g", "lat_acc"):
    cols = [f"{name}_{lag:+.2f}" for lag in LAGS]
    for inst, d in g.groupby("installation"):
        tot = d[cols].sum().values
        print(f"   {name:8s} {inst}: best lag {LAGS[tot.argmin()]:+.2f}; at 0: {100 * np.sqrt(d[cols[int(np.argmin(np.abs(LAGS)))]].sum() / d.yy_inner.sum()):.1f}; at best: {100 * np.sqrt(tot.min() / d.yy_inner.sum()):.1f}")
    per = g.groupby("date")[cols].sum()
    best = pd.Series(LAGS[per.values.argmin(axis=1)], index=per.index)
    print(f"   {name}: best lag per date: min {best.min():+.2f} median {best.median():+.2f} max {best.max():+.2f}; counts {best.value_counts().sort_index().to_dict()}")
    per = g.groupby("sid")[cols].sum(); best = pd.Series(LAGS[per.values.argmin(axis=1)], index=per.index)
    print(f"   {name}: best lag per session ({len(best)} sessions): counts {best.value_counts().sort_index().to_dict()}")

c = pd.read_pickle(HERE.parent.parent / "chair_target_dc.pkl").merge(t[["window_id", "sid", "installation", "group"]], on="window_id")
SH = np.round(np.arange(-0.30, 0.3001, 0.02), 2); cols = [f"shift_{s:+.2f}" for s in SH]
print("\nD3. V1 with one time shift per date / per session / per turn (oracle; chair's table). Figures:")
print("   as fitted            ", M(c))
for level in ("installation", "period", "date", "sid"):
    grp = c[c.group == "gripping"].groupby(level)[cols].sum()
    best = pd.Series(SH[grp.values.argmin(axis=1)], index=grp.index)
    pick = c[level].map(best)
    c["sse_lvl"] = [row[f"shift_{s:+.2f}"] if np.isfinite(s) else row["sse"] for s, (_, row) in zip(pick.fillna(0.0), c.iterrows())]
    print(f"   one shift per {level:12s}", M(c, "sse_lvl"), "| shifts:", best.value_counts().sort_index().to_dict() if len(best) < 40 else f"sd {best.std():.3f}, range {best.min():+.2f} to {best.max():+.2f}")
print("   best shift per turn  ", M(c, "sse_shift"))
print("   shift and gain per turn", M(c, "sse_shift_gain"))
