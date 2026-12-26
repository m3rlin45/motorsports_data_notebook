"""m4-physics, round 4. Where and how the measured slides start. Measured signals only (diagnostics), development check dates.
Reads samples.pkl (d01_build.py). Writes slides.pkl (one row per window) and prints tables."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

G = 9.80665
L, S, H = 2.57, 0.53, 0.18
A, B = L * (1 - S), L * S
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
t = pd.read_pickle(HERE / "samples.pkl")
w = merit.windows().set_index("window_id")

# gear constant: rpm / speed per session and gear, from fixes with the gear steady for 0.5 s either side, little lateral and longitudinal g
rows = []
for r in t.itertuples():
    gear = np.round(r.gear)
    steady = np.ones(len(gear), bool)
    for k in range(1, 13):
        steady[k:] &= gear[k:] == gear[:-k]; steady[:-k] &= gear[:-k] == gear[k:]
    m = steady & (gear >= 1) & (np.abs(r.lat_g) < 0.7) & (np.abs(r.long_g) < 0.15) & (r.speed > 10) & np.isfinite(r.rpm)
    if m.any():
        rows.append(pd.DataFrame(dict(sid=r.sid, gear=gear[m], k=r.rpm[m] / r.speed[m])))
kk = pd.concat(rows).groupby(["sid", "gear"]).k.agg(["median", "count", lambda s: s.quantile(.95) / s.quantile(.05) - 1])
kk.columns = ["k", "n", "spread"]
print("gear constant rpm/speed: session-gear cells", len(kk), "median 5-95% spread", round(float(kk.spread.median()), 3), "cells with n >= 50:", int((kk.n >= 50).sum()))
kdict = kk[kk.n >= 50].k.to_dict()


def smooth(x, n=5):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")


out, prof = [], []
REL = np.round(np.arange(-1.0, 2.0001, 0.04), 2)
for r in t.itertuples():
    tt, u = r.t.astype(float), np.maximum(r.speed.astype(float), 8)
    yaw, lat, lon = r.yaw.astype(float), r.lat_g.astype(float), r.long_g.astype(float)
    path = np.degrees(lat * G / u)
    rate = yaw - path                                    # deg/s; nose turning faster than the path
    beta = np.concatenate([[0.0], np.cumsum(0.5 * (rate[1:] + rate[:-1]) * np.diff(tt))])
    n = len(tt)
    hi = np.searchsorted(tt, tt + 2.0, "right") - 1
    best, i0, i1 = 0.0, 0, 0
    for i in range(n):
        seg = beta[i:hi[i] + 1] - beta[i]
        j = int(np.argmax(np.abs(seg)))
        if abs(seg[j]) > best:
            best, i0, i1 = abs(seg[j]), i, i + j
    sgn = np.sign(beta[i1] - beta[i0]) if best else 1.0
    grow = (beta[i0:i1 + 1] - beta[i0]) * sgn / max(best, 1e-9)
    below = np.flatnonzero(grow < 0.15)
    on = i0 + (int(below[-1]) if len(below) else 0)
    pre = slice(max(0, on - 12), on + 1)
    around = slice(max(0, on - 12), min(n, on + 13))
    gear = np.round(r.gear)
    k = np.array([kdict.get((r.sid, g), np.nan) for g in gear])
    steady = np.ones(n, bool)
    for q in range(1, 8):
        steady[q:] &= gear[q:] == gear[:-q]; steady[:-q] &= gear[:-q] == gear[q:]
    slip = np.where(steady, r.rpm / (k * u) - 1, np.nan)
    rdot = np.radians(np.gradient(smooth(yaw), tt))
    ay = lat * G
    mur = (1 - S) * (ay - B * rdot) / (G * np.clip(1 - S + H * lon, 0.05, None))
    muf = S * (ay + A * rdot) / (G * np.clip(S - H * lon, 0.05, None))
    turn = np.sign(lat[on]) if lat[on] else 1.0          # direction of the turn at onset
    tail_out = float(sgn * turn)                          # +1: nose turns into the turn faster than the path (rear steps out)
    steer_rate = np.gradient(r.steer.astype(float), tt)
    cross = np.flatnonzero(np.sign(lat[1:]) * np.sign(lat[:-1]) < 0)
    cross = cross[cross < on]
    since_cross = float(tt[on] - tt[cross[-1]]) if len(cross) else np.nan
    scross = np.flatnonzero(np.sign(r.steer[1:]) * np.sign(r.steer[:-1]) < 0)
    scross = scross[scross < on]
    since_steer = float(tt[on] - tt[scross[-1]]) if len(scross) else np.nan
    sl = slice(on, i1 + 1)
    err = (r.pred.astype(float) - yaw)
    row = dict(window_id=r.window_id, swing=best, tail_out=tail_out, t_on=float(tt[on]), t_grow=float(tt[i1] - tt[on]), n=n,
               thr=float(np.nanmean(r.throttle[pre])), thr_step=float(r.throttle[on] - r.throttle[max(0, on - 12)]),
               thr_after=float(np.nanmean(r.throttle[on:min(n, on + 13)])),
               brake=float(np.nanmean(r.brake[pre])), lon=float(np.nanmean(lon[pre])), lat=float(np.nanmean(np.abs(lat[pre]))),
               lat_on=float(abs(lat[on])), speed=float(u[on]), gear=float(gear[on]), slip_pre=float(np.nanmax(slip[pre])) if np.isfinite(slip[pre]).any() else np.nan,
               slip_around=float(np.nanmax(slip[around])) if np.isfinite(slip[around]).any() else np.nan,
               slip_grow=float(np.nanmax(slip[sl])) if np.isfinite(slip[sl]).any() else np.nan,
               steer_rate=float(np.mean(np.abs(steer_rate[pre]))), steer_on=float(r.steer[on] * turn), since_cross=since_cross, since_steer=since_steer,
               mur_on=float(np.mean(mur[pre]) * turn), muf_on=float(np.mean(muf[pre]) * turn), mur_grow=float(np.mean(mur[sl]) * turn), muf_grow=float(np.mean(muf[sl]) * turn),
               mur_peak=float(np.max(np.abs(mur))), muf_peak=float(np.max(np.abs(muf))), rear_x=float(np.mean(np.maximum(0, lon[pre]) / np.clip(1 - S + H * lon[pre], 0.05, None))),
               sse=float(err @ err), sse_before=float(err[:on] @ err[:on]), sse_grow=float(err[sl] @ err[sl]), sse_after=float(err[i1 + 1:] @ err[i1 + 1:]),
               n_grow=int(i1 + 1 - on), n_after=int(n - i1 - 1), pred_swing=float(np.sum(0.5 * ((r.pred.astype(float) - path)[on + 1:i1 + 1] + (r.pred.astype(float) - path)[on:i1]) * np.diff(tt[on:i1 + 1])) * sgn) if i1 > on else 0.0)
    out.append(row)
    idx = on + np.round(REL / 0.04).astype(int)
    ok = (idx >= 0) & (idx < n)
    p = np.full((6, len(REL)), np.nan)
    j = idx[ok]
    p[0, ok] = (yaw[j] - path[j]) * sgn; p[1, ok] = (r.pred[j] - path[j]) * sgn; p[2, ok] = r.throttle[j]; p[3, ok] = r.steer[j] * turn
    p[4, ok] = yaw[j] * turn; p[5, ok] = r.pred[j] * turn
    prof.append(p)
s = pd.DataFrame(out).set_index("window_id").join(w[["kind", "date", "circuit", "counter_s", "group", "samples"]])
s.to_pickle(HERE / "slides.pkl")
np.save(HERE / "profiles.npy", np.array(prof))
s["cls"] = pd.cut(s.counter_s, [-1, 0.0, 0.11, 0.29, 99], labels=["none", "under 0.12", "0.12-0.3", "0.3 or more"])
print("\nturns by class and kind:"); print(pd.crosstab(s.cls, s.kind).to_string())
print("\nswing (deg) and share tail-out, by class:")
print(s.groupby("cls", observed=True).agg(turns=("swing", "size"), swing_med=("swing", "median"), tail_out=("tail_out", lambda x: (x > 0).mean()), t_grow=("t_grow", "median")).round(2).to_string())


def context(d):
    c = np.select([(d.brake > 2) | (d.lon < -0.3), (d.thr < 0.10), (d.thr_step < -0.3), (d.thr > 0.6) | (d.thr_step > 0.3)], ["braking", "off throttle", "lifting", "power"], "part throttle")
    return pd.Series(c, index=d.index)


s["context"] = context(s)
s["transition"] = (s.since_cross < 1.0)
real = s[(s.swing > 8) & (s.tail_out > 0)]
print("\nturns with a tail-out swing above 8 deg:", len(real), "| by class", real.cls.value_counts().to_dict(), "| by kind", real.kind.value_counts().to_dict())
for name, d in (("flagged 0.3 s or more", s[s.cls == "0.3 or more"]), ("flagged 0.12-0.3 s", s[s.cls == "0.12-0.3"]), ("tail-out swing > 8 deg", real),
                ("base: unflagged near limit", s[(s.cls == "none") & (s.kind == "near limit")]), ("base: unflagged direction change", s[(s.cls.isin(["none", "under 0.12"])) & (s.kind == "direction change")])):
    print(f"\n== {name}: {len(d)} turns; tail-out {100 * (d.tail_out > 0).mean():.0f}%")
    print("context at onset (half second before):", (100 * d.context.value_counts(normalize=True)).round(0).to_dict(), "| within 1 s after a change of turn direction:", round(100 * d.transition.mean()), "%")
    cols = ["swing", "t_grow", "thr", "thr_step", "thr_after", "brake", "lon", "lat", "speed", "gear", "steer_rate", "steer_on", "slip_pre", "slip_around", "slip_grow", "mur_on", "muf_on", "mur_grow", "muf_grow", "rear_x", "pred_swing"]
    print(d[cols].describe(percentiles=[.25, .5, .75]).loc[["25%", "50%", "75%"]].round(2).to_string())
    print("wheel slip above 8% around onset:", round(100 * (d.slip_around > 0.08).mean()), "% ; above 15%:", round(100 * (d.slip_around > 0.15).mean()), "% ; during growth above 15%:", round(100 * (d.slip_grow > 0.15).mean()), "% ; slip known:", round(100 * d.slip_around.notna().mean()), "%")
    print("squared error split before onset / growth / after:", [round(100 * d[c].sum() / d.sse.sum()) for c in ("sse_before", "sse_grow", "sse_after")], "% ; fixes", [round(100 * x / d.n.sum()) for x in ((d.n - d.n_grow - d.n_after).sum(), d.n_grow.sum(), d.n_after.sum())])
f = s[s.cls == "0.3 or more"]
print("\nflagged 0.3 s or more by circuit:", f.circuit.value_counts().to_dict(), "| dates", f.date.nunique(), "| top dates", f.date.value_counts().head(6).to_dict())
print("share of all direction changes flagged at 0.12 by circuit:", (100 * s[s.kind == "direction change"].groupby("circuit").apply(lambda d: (d.counter_s >= 0.12).mean())).round(0).to_dict())
print("context x transition for flagged 0.3 s or more:"); print(pd.crosstab(f.context, f.transition).to_string())
P = np.load(HERE / "profiles.npy")
sel = (s.cls == "0.3 or more").to_numpy() & (s.tail_out > 0).to_numpy()
names = ["measured yaw minus path rate", "V1 yaw minus path rate", "throttle", "steering (turn-signed)", "measured yaw (turn-signed)", "V1 yaw (turn-signed)"]
print("\nmedian profiles around onset, flagged 0.3 s or more and tail-out (", int(sel.sum()), "turns ); time from onset (s):")
cols = [0, 12, 19, 25, 31, 37, 44, 50, 62, 75]
print(pd.DataFrame({names[i]: np.nanmedian(P[sel, i, :], axis=0)[cols] for i in range(6)}, index=REL[cols]).round(2).T.to_string())
