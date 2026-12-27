"""m4-physics, round 4. Follow-up from saved tables (no simulation, nothing fitted):
A  rear grip sweep: per-turn oracle at 1.6 and 1.4; 1.4 split by setup period.
B  matched passes: slide and match variances solved separately; slides matched with slides only.
C  held limit without the gyro timing: start at the first opposite-lock sample (flag still from the gyro), and a crude
   rule that uses V1's own yaw in place of the gyro, applied to every turn.
D  place and regime maps: the seven rows.
E  flagged direction changes: did the car turn both ways?"""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
w = merit.windows().set_index("window_id")
t = pd.read_pickle(HERE / "samples.pkl").set_index("window_id")
on = pd.read_pickle(HERE / "onsets.pkl").set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index, name="sse")


def rows_of(v):
    return merit.merit(pd.DataFrame({"window_id": v.index, "v": v.to_numpy()}), "v").pct


print("== A. rear grip")
rg = pd.read_pickle(HERE / "reargrip.pkl").join(w[["group", "yaw2"]], on="window_id").join(t[["period"]], on="window_id")
hi = rg[rg.grip == 2.0].set_index("window_id")
for grip in (1.6, 1.4):
    lo = rg[rg.grip == grip].set_index("window_id").loc[hi.index]
    print(f"oracle choice per turn between 2.0 and {grip}:", rows_of(np.minimum(hi.sse, lo.sse)).round(1).to_dict())
lo = rg[rg.grip == 1.4].set_index("window_id").loc[hi.index]
print("1.4: extremes by period and group:"); print(pd.crosstab(lo.period, lo.group, values=lo.extreme, aggfunc="sum").to_string())
print("turns by period and group:"); print(pd.crosstab(lo.period, lo.group).to_string())
print("front grip by period (V1):", t.groupby("period").fgrip.agg(["min", "max"]).round(2).to_dict("index"))
for period, idx in hi.groupby("period").groups.items():
    a, b = rows_of(hi.sse[idx]), rows_of(lo.sse[idx])
    print(f"{period}: 2.0 all {a['all']:.1f} gripping {a['gripping']:.1f} sliding {a['sliding']:.1f} | 1.4 all {b['all']:.1f} gripping {b['gripping']:.1f} sliding {b['sliding']:.1f} | sliding turns better by 20%: {int((lo.sse[idx] < 0.8 * hi.sse[idx])[hi.group[idx] == 'sliding'].sum())} of {int((hi.group[idx] == 'sliding').sum())}; worse: {int((lo.sse[idx] > 1.25 * hi.sse[idx])[hi.group[idx] == 'sliding'].sum())}")
    ok = idx[~lo.extreme[idx].to_numpy()]
    print(f"   turns without an extreme at 1.4 ({len(ok)} of {len(idx)}): 2.0 gripping {rows_of(hi.sse[ok])['gripping']:.1f} sliding {rows_of(hi.sse[ok])['sliding']:.1f} | 1.4 gripping {rows_of(lo.sse[ok])['gripping']:.1f} sliding {rows_of(lo.sse[ok])['sliding']:.1f}")

print("\n== B. matched passes, variances solved separately (windows with one and three matches)")
m = pd.read_pickle(HERE / "matched.pkl").set_index("window_id")
for pool in ("cross", "same"):
    x = m[m[f"sse_{pool}3"].notna() & m[f"sse_{pool}1"].notna()]
    t1, t3 = x[f"sse_{pool}1"], x[f"sse_{pool}3"]
    own = 1.5 * t3 - 0.5 * t1; match = 1.5 * (t1 - t3)
    print(pool, "windows", len(x), "| V1", rows_of(x.sse).round(1).to_dict())
    print("   the turn's own non-repeating part:", rows_of(own).round(1).to_dict()); print("   its matches' part:", rows_of(match).round(1).to_dict())
# slides matched with slides only
G = 9.80665
fl = t.loc[on.index]
def coarse(x, n=16):
    return np.interp(np.linspace(0, 1, n), np.linspace(0, 1, len(x)), x)
st = np.array([[r.px[0], r.py[0]] for r in fl.itertuples()]); en = np.array([[r.px[-1], r.py[-1]] for r in fl.itertuples()]); mid = np.array([[r.px[len(r.px) // 2], r.py[len(r.py) // 2]] for r in fl.itertuples()])
date, circ, per = fl.date.astype(str).to_numpy(), fl.circuit.to_numpy(), fl.period.to_numpy()
res = []
for i, r in enumerate(fl.itertuples()):
    near = (circ == circ[i]) & (per == per[i]) & (np.hypot(*(st - st[i]).T) < 20) & (np.hypot(*(en - en[i]).T) < 20) & (np.hypot(*(mid - mid[i]).T) < 12)
    near[i] = False
    row = dict(window_id=r.Index)
    for pool, mask in (("cross", near & (date != date[i])), ("same", near & (date == date[i]))):
        best = None
        for j in np.flatnonzero(mask):
            c = fl.iloc[j]
            dist = np.hypot(r.px[:, None] - c.px[None, :], r.py[:, None] - c.py[None, :]); k = dist.argmin(axis=1)
            if (dist[np.arange(len(k)), k] < 5).mean() < 0.9:
                continue
            d = np.sqrt(np.mean(((r.steer - c.steer[k]) / 10) ** 2 + (r.speed - c.speed[k]) ** 2 + ((r.throttle - c.throttle[k]) / 0.15) ** 2) / 3)
            if best is None or d < best[0]:
                e1 = (r.yaw - r.pred) - (c.yaw[k] - c.pred[k]); e2 = r.yaw - c.yaw[k]
                best = (d, float(e1.astype(float) @ e1.astype(float)), float(e2.astype(float) @ e2.astype(float)))
        if best:
            row[f"d_{pool}"], row[f"tr_{pool}"], row[f"plain_{pool}"] = best
    res.append(row)
sm = pd.DataFrame(res).set_index("window_id")
for pool in ("cross", "same"):
    x = sm[sm.get(f"tr_{pool}").notna()]
    print(f"slides matched with slides, {pool}: {len(x)} of {len(sm)} matched; median input distance {x[f'd_{pool}'].median():.2f}; V1 on those {rows_of(sse0[x.index])['sliding']:.1f}; half the squared difference with V1 as corrector {rows_of(0.5 * x[f'tr_{pool}'])['sliding']:.1f}, with no corrector {rows_of(0.5 * x[f'plain_{pool}'])['sliding']:.1f}")
    q = x.assign(q=pd.qcut(x[f"d_{pool}"], 3, labels=False))
    print("   by third of input distance (median distance, no-corrector figure):", [(round(float(g[f"d_{pool}"].median()), 2), round(float(rows_of(0.5 * g[f"plain_{pool}"])["sliding"]), 1)) for _, g in q.groupby("q")])

print("\n== C. held limit without the gyro's timing")
def smooth(x, n=5):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")
v = sse0.copy()
for wid, f in on.iterrows():
    r = t.loc[wid]; u = np.maximum(r.speed.astype(float), 8); pred, yaw = r.pred.astype(float), r.yaw.astype(float)
    i0, i1 = int(f.i0), int(f.i1); src = max(0, i0 - 25)
    q = pred.copy(); q[i0:i1 + 1] = pred[src] * u[src] / u[i0:i1 + 1]
    v[wid] = float((q - yaw) @ (q - yaw))
print("hold from the first opposite-lock sample to the last (flag from the gyro), value = V1's yaw 1 s earlier:", rows_of(v).round(1).to_dict())
for cap in (None, 0.6, 1.0):
    v = sse0.copy(); fired = {}
    for wid, r in zip(t.index, t.itertuples()):
        u = np.maximum(r.speed.astype(float), 8); pred, yaw, steer = r.pred.astype(float), r.yaw.astype(float), r.steer.astype(float)
        n = len(u); lag = np.maximum(np.arange(n) - 25, 0)
        held = pred[lag] * u[lag] / u
        trig = (np.abs(steer) > 20) & (np.abs(held) > 8) & (np.sign(steer) != np.sign(held)) & (np.arange(n) >= 25)
        q = pred.copy(); i = 0; any_fire = False
        while i < n:
            if trig[i]:
                h0 = held[i] * u[i]; j = i
                while j < n and np.abs(steer[j]) > 20 and np.sign(steer[j]) != np.sign(h0):
                    j += 1
                if j - i >= 3 and (cap is None or (j - i) * 0.04 <= cap):
                    q[i:j] = h0 / u[i:j]; any_fire = True
                i = j + 1
            else:
                i += 1
        if any_fire:
            v[wid] = float((q - yaw) @ (q - yaw))
        fired[wid] = any_fire
    fired = pd.Series(fired)
    grp = w.loc[fired.index, "group"]
    print(f"crude rule, V1's own yaw 1 s earlier in place of the gyro, opposite lock of 0.12 s or more{'' if cap is None else f' and at most {cap} s (reads ahead by that much)'}:", rows_of(v).round(1).to_dict(),
          "| fires in", round(100 * fired[grp == "sliding"].mean()), "% of sliding and", round(100 * fired[grp == "gripping"].mean(), 1), "% of gripping turns")

print("\n== D. place and regime maps, seven rows (gripping turns corrected, sliding turns as V1)")
g = t[w.loc[t.index, "group"] == "gripping"]
lens = np.array([len(x) for x in g.yaw]); wid = np.repeat(g.index.to_numpy(), lens)
d = pd.DataFrame(dict(wid=wid, rot=np.repeat(g.rot.to_numpy(), lens), date=np.repeat(g.date.astype(str).to_numpy(), lens), circuit=np.repeat(g.circuit.to_numpy(), lens),
                      e=np.concatenate([(r.pred - r.yaw) for r in g.itertuples()]).astype(float), lat=np.concatenate(list(g.lat_g)).astype(float), lon=np.concatenate(list(g.long_g)).astype(float),
                      px=np.concatenate(list(g.px)).astype(float), py=np.concatenate(list(g.py)).astype(float), u=np.concatenate(list(g.speed)).astype(float)))
d["cx"] = np.floor(d.px / 8).astype(int); d["cy"] = np.floor(d.py / 8).astype(int); d["es"] = d.e * np.sign(d.lat)
d["lb"] = pd.cut(d.lat.abs(), [0, 0.3, 0.6, 0.8, 0.95, 1.1, 3], labels=False); d["gb"] = pd.cut(d.lon, [-3, -0.6, -0.4, -0.2, -0.05, 0.05, 0.15, 0.25, 3], labels=False); d["ub"] = pd.cut(d.u, [0, 18, 24, 30, 36, 99], labels=False)
d["cp"] = 0.0; d["cr"] = 0.0
for k in (1, 2, 3):
    src = d[d.rot != k]; sel = d.rot == k
    mp = src.groupby(["circuit", "cx", "cy"]).agg(mean=("e", "mean"), n=("e", "size"), dates=("date", "nunique")); mp = mp[(mp.n >= 40) & (mp.dates >= 3)]; mp["s"] = mp["mean"] * mp.n / (mp.n + 40)
    d.loc[sel, "cp"] = d.loc[sel, ["circuit", "cx", "cy"]].merge(mp[["s"]], left_on=["circuit", "cx", "cy"], right_index=True, how="left").s.fillna(0.0).to_numpy()
    mr = src.groupby(["lb", "gb", "ub"]).es.agg(["mean", "size"]); mr = mr[mr["size"] >= 200]
    d.loc[sel, "cr"] = d.loc[sel, ["lb", "gb", "ub"]].merge(mr[["mean"]], left_on=["lb", "gb", "ub"], right_index=True, how="left")["mean"].fillna(0.0).to_numpy()
d["e_reg"] = d.e - d.cr * np.sign(d.lat)
# both: regime first, then a place map of what is left
d["cp2"] = 0.0
for k in (1, 2, 3):
    src = d[d.rot != k]; sel = d.rot == k
    mp = src.groupby(["circuit", "cx", "cy"]).agg(mean=("e_reg", "mean"), n=("e_reg", "size"), dates=("date", "nunique")); mp = mp[(mp.n >= 40) & (mp.dates >= 3)]; mp["s"] = mp["mean"] * mp.n / (mp.n + 40)
    d.loc[sel, "cp2"] = d.loc[sel, ["circuit", "cx", "cy"]].merge(mp[["s"]], left_on=["circuit", "cx", "cy"], right_index=True, how="left").s.fillna(0.0).to_numpy()
out = {"V1": rows_of(sse0)}
for name, col in (("place map", d.e - d.cp), ("regime map", d.e_reg), ("regime then place", d.e_reg - d.cp2)):
    s = (col**2).groupby(d.wid).sum(); v = sse0.copy(); v.loc[s.index] = s
    out[name] = rows_of(v)
print(pd.DataFrame(out).T.round(1).to_string())

print("\n== E. flagged direction changes: the car's own turning")
dc = on[on.kind == "direction change"]
one_way = 0; steer_both = 0
for wid, f in dc.iterrows():
    r = t.loc[wid]; y = r.yaw.astype(float) * f.s; sgn = r.steer.astype(float) * f.s
    one_way += int(y.min() > -8)
    outside = np.ones(len(y), bool); outside[max(0, int(f.on)):min(len(y), int(f.i1) + 26)] = False
    steer_both += int((sgn[outside] < -20).any())
print(f"{len(dc)} flagged direction changes: measured yaw never passes 8 deg/s the other way in {one_way}; steering beyond 20 deg the other way outside onset..1 s after the counter-steer in {steer_both}")
ug = t[(w.loc[t.index, 'counter_s'] == 0) & (t.kind == 'direction change')]
ow = sum(int(min((r.yaw * np.sign(r.yaw[np.argmax(np.abs(r.yaw))])).astype(float)) > -8) for r in ug.itertuples())
print(f"unflagged direction changes ({len(ug)}): yaw never passes 8 deg/s the other way in {ow}")
