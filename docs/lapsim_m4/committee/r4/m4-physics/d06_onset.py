"""m4-physics, round 4. Signed slide onsets (replaces the unsigned search of d02 for the flagged turns), with a base rate
from unflagged passes of the same corner at the same place. Measured signals only (diagnostics). Development check dates."""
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
DT = 0.04
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
t = pd.read_pickle(HERE / "samples.pkl").reset_index(drop=True)
w = merit.windows().set_index("window_id")
t = t.join(w[["counter_s", "group"]], on="window_id")


def smooth(x, n=5):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")


# gear constant as in d02
rows = []
for r in t.itertuples():
    gear = np.round(r.gear); steady = np.ones(len(gear), bool)
    for k in range(1, 13):
        steady[k:] &= gear[k:] == gear[:-k]; steady[:-k] &= gear[:-k] == gear[k:]
    m = steady & (gear >= 1) & (np.abs(r.lat_g) < 0.7) & (np.abs(r.long_g) < 0.15) & (r.speed > 10) & np.isfinite(r.rpm)
    if m.any():
        rows.append(pd.DataFrame(dict(sid=r.sid, gear=gear[m], k=r.rpm[m] / r.speed[m])))
kk = pd.concat(rows).groupby(["sid", "gear"]).k.agg(["median", "count"])
kdict = kk[kk["count"] >= 50]["median"].to_dict()

D = {}
for i, r in enumerate(t.itertuples()):
    tt, u = r.t.astype(float), np.maximum(r.speed.astype(float), 8)
    yaw, lat, lon, steer = r.yaw.astype(float), r.lat_g.astype(float), r.long_g.astype(float), r.steer.astype(float)
    rate = yaw - np.degrees(lat * G / u)
    beta = np.concatenate([[0.0], np.cumsum(0.5 * (rate[1:] + rate[:-1]) * np.diff(tt))])
    gear = np.round(r.gear); n = len(tt)
    k = np.array([kdict.get((r.sid, g), np.nan) for g in gear])
    steady = np.ones(n, bool)
    for q in range(1, 8):
        steady[q:] &= gear[q:] == gear[:-q]; steady[:-q] &= gear[:-q] == gear[q:]
    slip = np.where(steady, r.rpm / (k * u) - 1, np.nan)
    rdot = np.radians(np.gradient(smooth(yaw), tt)); ay = lat * G
    mur = (1 - S) * (ay - B * rdot) / (G * np.clip(1 - S + H * lon, 0.05, None))
    muf = S * (ay + A * rdot) / (G * np.clip(S - H * lon, 0.05, None))
    D[i] = dict(tt=tt, u=u, yaw=yaw, lat=lat, lon=lon, steer=steer, beta=beta, slip=slip, mur=mur, muf=muf, thr=r.throttle.astype(float), brake=r.brake.astype(float), gear=gear,
                pred=r.pred.astype(float), px=r.px.astype(float), py=r.py.astype(float), srate=np.gradient(steer, tt), mv=r.mv.astype(float))


def run_of(d):
    c = (np.abs(d["steer"]) > 20) & (np.abs(d["yaw"]) > 8) & (np.sign(d["steer"]) != np.sign(d["yaw"]))
    best, run, end = 0, 0, -1
    for j, f in enumerate(c):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, j
    return end - best + 1, end, best * DT


def features(d, on, s):
    """Context at sample on; s = direction of the turn (+1 or -1)."""
    n = len(d["tt"]); pre = slice(max(0, on - 12), on + 1); far = max(0, on - 25)
    sl = d["slip"][pre]
    return dict(thr=float(np.nanmean(d["thr"][pre])), thr_1s=float(d["thr"][far]), thr_rise=float(d["thr"][on] - d["thr"][far]), brake=float(np.nanmean(d["brake"][pre])),
                lon=float(np.nanmean(d["lon"][pre])), lat=float(np.nanmean(d["lat"][pre]) * s), speed=float(d["u"][on]), dspeed=float(d["u"][on] - d["u"][far]), gear=float(d["gear"][on]),
                slip_pre=float(np.nanmax(sl)) if np.isfinite(sl).any() else np.nan, slip_mean=float(np.nanmean(sl)) if np.isfinite(sl).any() else np.nan,
                steer=float(np.mean(d["steer"][pre]) * s), srate=float(np.mean(np.abs(d["srate"][pre]))), yaw=float(np.mean(d["yaw"][pre]) * s),
                mur=float(np.mean(d["mur"][pre]) * s), muf=float(np.mean(d["muf"][pre]) * s), rear_x=float(np.mean(np.maximum(0, d["lon"][pre]) / np.clip(1 - S + H * d["lon"][pre], 0.05, None))))


def ctx(f):
    if f["brake"] > 2 or f["lon"] < -0.3:
        return "braking"
    if f["thr"] < 0.10:
        return "off throttle"
    if f["thr_rise"] < -0.3:
        return "lifting"
    if f["thr"] > 0.6:
        return "above 0.6"
    return "part throttle"


out = []
for i, r in enumerate(t.itertuples()):
    d = D[i]; n = len(d["tt"])
    if r.counter_s >= 0.12:
        i0, i1, dur = run_of(d)
        s = float(np.sign(np.mean(d["yaw"][i0:i1 + 1])))
        bs = s * d["beta"]
        a, b = max(0, i0 - 12), min(n - 1, i1 + 5)
        pk = a + int(np.argmax(bs[a:b + 1]))
        lo0 = max(0, pk - 50); lo = lo0 + int(np.argmin(bs[lo0:pk + 1]))
        swing = float(bs[pk] - bs[lo])
        below = np.flatnonzero(bs[lo:pk + 1] - bs[lo] < 0.15 * swing)
        on = lo + (int(below[-1]) if len(below) else 0)
        # the swing that ends at the start of the counter-steer (stricter)
        lo1 = max(0, i0 - 50); swing_run = float(bs[i0] - bs[lo1:i0 + 1].min())
        cross = np.flatnonzero(np.sign(d["lat"][1:on + 1]) * np.sign(d["lat"][:on]) < 0)
        e = d["pred"] - d["yaw"]
        f = features(d, on, s)
        f.update(i=i, window_id=r.window_id, dur=dur, dur_ok=abs(dur - r.counter_s) < 1e-6, swing=swing, swing_run=swing_run, t_on=float(d["tt"][on]), t_pk=float(d["tt"][pk] - d["tt"][on]), lead=float(d["tt"][i0] - d["tt"][on]),
                 since_cross=float(d["tt"][on] - d["tt"][cross[-1]]) if len(cross) else np.nan, on=on, pk=pk, i0=i0, i1=i1, s=s, ox=d["px"][on], oy=d["py"][on], circuit=r.circuit, kind=r.kind, date=str(r.date), sid=r.sid,
                 sse=float(e @ e), sse_before=float(e[:on] @ e[:on]), sse_out=float(e[on:pk + 1] @ e[on:pk + 1]), sse_after=float(e[pk + 1:] @ e[pk + 1:]), n=n, n_out=pk + 1 - on, n_after=n - pk - 1,
                 slip_out=float(np.nanmax(d["slip"][on:pk + 1])) if np.isfinite(d["slip"][on:pk + 1]).any() else np.nan, mur_out=float(np.mean(d["mur"][on:pk + 1]) * s), muf_out=float(np.mean(d["muf"][on:pk + 1]) * s),
                 mur_slide=float(np.mean(d["mur"][i0:i1 + 1]) * s), muf_slide=float(np.mean(d["muf"][i0:i1 + 1]) * s), slip_slide=float(np.nanmean(d["slip"][i0:i1 + 1])) if np.isfinite(d["slip"][i0:i1 + 1]).any() else np.nan,
                 thr_slide=float(np.mean(d["thr"][i0:i1 + 1])), model_beta=float(np.degrees(np.max(np.abs(np.arctan2(d["mv"], d["u"]))))), pred_at_pk=float(d["pred"][pk] * s), yaw_at_pk=float(d["yaw"][pk] * s),
                 pred_run=float(np.mean(d["pred"][i0:i1 + 1]) * s), yaw_run=float(np.mean(d["yaw"][i0:i1 + 1]) * s), steer_run=float(np.mean(d["steer"][i0:i1 + 1]) * s))
        f["context"] = ctx(f)
        out.append(f)
fl = pd.DataFrame(out)
fl.to_pickle(HERE / "onsets.pkl")
print("flagged turns", len(fl), "| run lengths agree with merit:", int(fl.dur_ok.sum()))
# floor: the same signed search in unflagged turns (largest rise of turn-signed over-rotation within 2 s)
base_sw = []
for i, r in enumerate(t.itertuples()):
    if r.counter_s == 0:
        d = D[i]; s = np.sign(d["yaw"][np.argmax(np.abs(d["yaw"]))]); bs = s * d["beta"]
        base_sw.append(max(bs[j] - bs[max(0, j - 50):j + 1].min() for j in range(0, len(bs), 2)))
base_sw = np.array(base_sw)
print("unflagged turns: largest 2 s tail-out swing, quantiles 50/90/99 %:", np.quantile(base_sw, [.5, .9, .99]).round(1).tolist(), "deg")
fl["cls"] = pd.cut(fl.dur, [0, 0.29, 0.59, 99], labels=["0.12-0.3", "0.3-0.6", "0.6 or more"])
print("flagged turns, tail-out swing up to the peak (deg) by length of counter-steer:")
print(fl.groupby("cls", observed=True).swing.describe(percentiles=[.1, .5, .9, .99]).round(1).to_string())
print("all flagged: swing quantiles 50/90/99/max:", fl.swing.quantile([.5, .9, .99, 1]).round(1).tolist(), "| below 3 deg:", int((fl.swing < 3).sum()), "| below 5 deg:", int((fl.swing < 5).sum()), "| above 8:", int((fl.swing > 8).sum()), "| above 20:", int((fl.swing > 20).sum()))
print("swing that ends at the start of the counter-steer: quantiles 50/90:", fl.swing_run.quantile([.5, .9]).round(1).tolist(), "| below 3 deg:", int((fl.swing_run < 3).sum()))
print("V1's largest sideslip angle inside flagged turns: 50/99/max", fl.model_beta.quantile([.5, .99, 1]).round(1).tolist(), "deg")
print("time from onset to counter-steer start (s), quartiles:", fl.lead.quantile([.25, .5, .75]).round(2).tolist(), "| onset to peak:", fl.t_pk.quantile([.25, .5, .75]).round(2).tolist())
print("onset less than 1 s into the window (history unknown):", round(100 * (fl.t_on < 1).mean()), "% | of the rest, lateral g changed sign within 1 s before onset:", round(100 * (fl[fl.t_on >= 1].since_cross < 1).mean()), "% | within 2 s (onset 2 s or more into the window):", round(100 * (fl[fl.t_on >= 2].since_cross < 2).mean()), "% of", int((fl.t_on >= 2).sum()))

# base: unflagged passes of the same corner, at the place where the flagged pass began to slide
st = np.array([[D[i]["px"][0], D[i]["py"][0]] for i in range(len(t))]); en = np.array([[D[i]["px"][-1], D[i]["py"][-1]] for i in range(len(t))])
circ, cs = t.circuit.to_numpy(), t.counter_s.to_numpy()
rng = np.random.default_rng(0)
base = []
for f in fl.itertuples():
    i = f.i
    cand = np.flatnonzero((circ == circ[i]) & (cs == 0) & (np.hypot(*(st - st[i]).T) < 25) & (np.hypot(*(en - en[i]).T) < 25))
    rng.shuffle(cand)
    got = 0
    for j in cand:
        d = D[j]; dist = np.hypot(d["px"] - f.ox, d["py"] - f.oy); m = int(np.argmin(dist))
        if dist[m] > 6 or np.sign(np.mean(d["yaw"][max(0, m - 12):m + 1])) != f.s:
            continue
        g = features(d, m, f.s); g["context"] = ctx(g); g["of"] = f.window_id; base.append(g); got += 1
        if got == 8:
            break
bs = pd.DataFrame(base)
cols = ["thr", "thr_1s", "thr_rise", "brake", "lon", "lat", "speed", "dspeed", "gear", "slip_pre", "slip_mean", "steer", "srate", "yaw", "mur", "muf", "rear_x"]
bm = bs.groupby("of")[cols].mean()
print("\nflagged turns with at least one unflagged pass of the same corner at the onset place:", len(bm), "of", len(fl), "| base passes", len(bs))


def show(name, sel):
    x = fl[sel]; x = x[x.window_id.isin(bm.index)]
    b = bs[bs.of.isin(x.window_id)]
    print(f"\n== {name}: {int(sel.sum())} flagged turns, {len(x)} with a same-corner base ({len(b)} base passes)")
    print("context, slides:", (100 * x.context.value_counts(normalize=True)).round(0).to_dict()); print("context, same place gripping:", (100 * b.context.value_counts(normalize=True)).round(0).to_dict())
    q = pd.DataFrame({"slide p25": x[cols].quantile(.25), "slide p50": x[cols].median(), "slide p75": x[cols].quantile(.75), "base p25": b[cols].quantile(.25), "base p50": b[cols].median(), "base p75": b[cols].quantile(.75),
                      "paired diff p50": (x.set_index("window_id")[cols] - bm.loc[x.window_id]).median(), "share diff > 0": ((x.set_index("window_id")[cols] - bm.loc[x.window_id]) > 0).mean()})
    print(q.round(2).T.to_string())
    for thr in (0.05, 0.08, 0.12):
        print(f"wheel speed over road speed by more than {100 * thr:.0f}% in the half second before onset: slides {100 * (x.slip_pre > thr).sum() / x.slip_pre.notna().sum():.0f}%, same place gripping {100 * (b.slip_pre > thr).sum() / b.slip_pre.notna().sum():.0f}%")
    print("slip known: slides", round(100 * x.slip_pre.notna().mean()), "% base", round(100 * b.slip_pre.notna().mean()), "%")
    print("while counter-steering: rear lateral force over load", x.mur_slide.quantile([.25, .5, .75]).round(2).tolist(), "front", x.muf_slide.quantile([.25, .5, .75]).round(2).tolist(), "throttle", x.thr_slide.quantile([.25, .5, .75]).round(2).tolist(), "wheel slip", x.slip_slide.quantile([.25, .5, .75]).round(2).tolist())
    print("squared error before onset / onset to peak / after:", [round(100 * x[c].sum() / x.sse.sum()) for c in ("sse_before", "sse_out", "sse_after")], "% ; fixes", [round(100 * v / x.n.sum()) for v in ((x.n - x.n_out - x.n_after).sum(), x.n_out.sum(), x.n_after.sum())], "%")
    print("during the counter-steer run, turn-signed medians: steering", round(x.steer_run.median(), 1), "deg; measured yaw", round(x.yaw_run.median(), 1), "; V1 yaw", round(x.pred_run.median(), 1), "deg/s")


show("all flagged", fl.swing > -1)
show("counter-steer 0.3 s or more", fl.dur >= 0.3)
show("counter-steer 0.12 to 0.3 s", fl.dur < 0.3)
show("swing above 8 deg", fl.swing > 8)
big = fl[fl.dur >= 0.3]
print("\ncounter-steer 0.3 s or more, by circuit:", big.circuit.value_counts().to_dict(), "| corners (40 m cells of the onset place) holding half of them:",
      int((big.groupby([big.circuit, np.round(big.ox / 40), np.round(big.oy / 40)]).size().sort_values(ascending=False).cumsum() < len(big) / 2).sum() + 1), "| dates", big.date.nunique(), "| sessions", big.sid.nunique())
print("share of sessions with at least one:", round(100 * big.sid.nunique() / t.sid.nunique()), "% | slides per session, top 5:", big.sid.value_counts().head(5).tolist())
# median profiles around the signed onset
REL = np.arange(-25, 51)
P = np.full((len(fl), 6, len(REL)), np.nan)
for a, f in enumerate(fl.itertuples()):
    d = D[f.i]; idx = f.on + REL; ok = (idx >= 0) & (idx < len(d["tt"])); j = idx[ok]
    P[a, 0, ok] = d["yaw"][j] * f.s; P[a, 1, ok] = d["pred"][j] * f.s; P[a, 2, ok] = d["steer"][j] * f.s; P[a, 3, ok] = d["thr"][j]; P[a, 4, ok] = d["slip"][j]; P[a, 5, ok] = d["mur"][j] * f.s
sel = (fl.dur >= 0.3).to_numpy()
pick = [0, 6, 12, 19, 25, 31, 37, 44, 50, 62, 75]
print("\nmedian around onset, counter-steer 0.3 s or more (", int(sel.sum()), "turns ); seconds from onset:")
print(pd.DataFrame({n: np.nanmedian(P[sel, k, :], axis=0)[pick] for k, n in enumerate(["measured yaw", "V1 yaw", "steering", "throttle", "wheel slip", "rear lateral/load"])}, index=(REL[pick] * DT).round(2)).round(2).T.to_string())
