"""m4-physics, round 4. Gripping turns: where V1's error sits, and what the axles carried (measured, diagnostics only).
Reads samples.pkl. Development check dates."""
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
t = t.join(w[["group", "counter_s"]], on="window_id")


def smooth(x, n=5):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")


def slow(x, n=25):
    return np.convolve(np.pad(x, n // 2, mode="edge"), np.ones(n) / n, mode="valid")[:len(x)]


cols = {k: [] for k in ("wid", "date", "kind", "group", "e", "es", "yaw", "lat", "lon", "u", "thr", "brake", "mur", "muf", "slow2", "fast2", "steer_rate", "pred", "bank", "eff")}
for i, r in enumerate(t.itertuples()):
    tt = r.t.astype(float); n = len(tt)
    yaw, lat, lon, u = r.yaw.astype(float), r.lat_g.astype(float), r.long_g.astype(float), np.maximum(r.speed.astype(float), 8)
    e = r.pred.astype(float) - yaw
    sg = np.sign(lat)
    rdot = np.radians(np.gradient(smooth(yaw), tt))
    ay = lat * G
    cols["mur"].append((1 - S) * (ay - B * rdot) / (G * np.clip(1 - S + H * lon, 0.05, None)) * sg)
    cols["muf"].append(S * (ay + A * rdot) / (G * np.clip(S - H * lon, 0.05, None)) * sg)
    es = slow(e) if n >= 25 else np.full(n, e.mean())
    cols["wid"].append(np.full(n, i)); cols["date"].append(np.full(n, str(r.date))); cols["kind"].append(np.full(n, r.kind)); cols["group"].append(np.full(n, r.group))
    cols["e"].append(e); cols["es"].append(e * sg); cols["yaw"].append(yaw); cols["lat"].append(lat); cols["lon"].append(lon); cols["u"].append(u)
    cols["thr"].append(r.throttle.astype(float)); cols["brake"].append(r.brake.astype(float)); cols["slow2"].append(es**2); cols["fast2"].append((e - es) ** 2)
    cols["steer_rate"].append(np.abs(np.gradient(r.steer.astype(float), tt))); cols["pred"].append(r.pred.astype(float)); cols["bank"].append(r.bank.astype(float)); cols["eff"].append(r.effort.astype(float) / G)
d = pd.DataFrame({k: np.concatenate(v) for k, v in cols.items()})
d["e2"] = d.e**2; d["y2"] = d.yaw**2


def pct(x):
    s = x.groupby("date")[["e2", "y2"]].mean()
    return float(100 * np.sqrt(s.e2).mean() / np.sqrt(s.y2).mean())


def pct_of(x, col):
    s = x.groupby("date")[[col, "y2"]].mean()
    return float(100 * np.sqrt(s[col]).mean() / np.sqrt(s.y2).mean())


g = d[d.group == "gripping"]
print("fixes", len(d), "gripping", len(g), "| gripping figure", round(pct(g), 2), "| slow part (1 s running mean of the error)", round(pct_of(g, "slow2"), 2), "| fast part", round(pct_of(g, "fast2"), 2))
for kind, x in g.groupby("kind"):
    print(f"  {kind}: {pct(x):.1f}; slow {pct_of(x, 'slow2'):.1f}; fast {pct_of(x, 'fast2'):.1f}; share of gripping squared error {100 * x.e2.sum() / g.e2.sum():.0f}%")

print("\nA. Gripping turns, share of squared error and turn-signed mean error (deg/s, + = model turns more) by lateral g and longitudinal g (GPS):")
g = g.assign(latb=pd.cut(g.lat.abs(), [0, 0.3, 0.6, 0.9, 1.1, 2]), lonb=pd.cut(g.lon, [-2, -0.6, -0.3, -0.1, 0.1, 0.25, 2]))
tab = g.groupby(["latb", "lonb"], observed=True).agg(fixes=("e2", "size"), sse=("e2", "sum"), bias=("es", "mean"), rms=("e2", lambda s: np.sqrt(s.mean())))
tab["fixes%"] = 100 * tab.fixes / len(g); tab["sse%"] = 100 * tab.sse / g.e2.sum()
print(tab[["fixes%", "sse%", "bias", "rms"]].round(2).unstack("lonb").round(2).to_string())
print("\nB. Same, by steering rate (deg/s):")
g = g.assign(srb=pd.cut(g.steer_rate, [-1, 20, 60, 150, 400, 1e5]))
tab = g.groupby("srb", observed=True).agg(fixes=("e2", "size"), sse=("e2", "sum"), bias=("es", "mean"), rms=("e2", lambda s: np.sqrt(s.mean())), yaw_rms=("y2", lambda s: np.sqrt(s.mean())))
tab["fixes%"] = 100 * tab.fixes / len(g); tab["sse%"] = 100 * tab.sse / g.e2.sum(); print(tab.round(2).to_string())
print("\nC. Lateral g above 0.8, by throttle and brake (turn-signed mean error):")
hi = g[g.lat.abs() > 0.8]
hi = hi.assign(ctx=np.select([hi.brake > 2, hi.thr < 0.05, hi.thr < 0.3, hi.thr < 0.7], ["braking", "off", "throttle to 0.3", "0.3 to 0.7"], "above 0.7"))
tab = hi.groupby("ctx").agg(fixes=("e2", "size"), bias=("es", "mean"), rms=("e2", lambda s: np.sqrt(s.mean())), lon=("lon", "mean"), u=("u", "mean"))
tab["sse%"] = 100 * hi.groupby("ctx").e2.sum() / g.e2.sum(); print(tab.round(2).to_string())
print("\nD. By speed (m/s), lateral g above 0.6:")
x = g[g.lat.abs() > 0.6]; x = x.assign(ub=pd.cut(x.u, [0, 15, 20, 25, 30, 35, 45, 90]))
print(x.groupby("ub", observed=True).agg(fixes=("e2", "size"), bias=("es", "mean"), rms=("e2", lambda s: np.sqrt(s.mean())), rel=("es", lambda s: 0)).drop(columns="rel").round(2).T.to_string())

print("\nE. What the axles carried (measured; lateral force over axle load from the rigid-body balance, turn-signed), gripping turns, lateral g above 0.5:")
x = d[(d.group == "gripping") & (d.lat.abs() > 0.5)]
x = x.assign(lonb=pd.cut(x.lon, [-2, -0.8, -0.6, -0.4, -0.2, 0.0, 0.15, 0.3, 2]))
x = x.assign(rear_long=np.where(x.lon < 0, 0.35 * x.lon.abs(), x.lon) / np.clip(1 - S + H * x.lon, 0.05, None))
x = x.assign(rear_total=np.hypot(x.mur, x.rear_long), front_total=np.hypot(x.muf, np.where(x.lon < 0, 0.65 * x.lon.abs(), 0) / np.clip(S - H * x.lon, 0.05, None)))
q = lambda p: (lambda s: s.quantile(p))
tab = x.groupby("lonb", observed=True).agg(fixes=("mur", "size"), rear_p50=("mur", "median"), rear_p90=("mur", q(.9)), rear_p99=("mur", q(.99)), rear_total_p90=("rear_total", q(.9)), rear_total_p99=("rear_total", q(.99)),
                                           front_p50=("muf", "median"), front_p90=("muf", q(.9)), front_p99=("muf", q(.99)), front_total_p90=("front_total", q(.9)), front_total_p99=("front_total", q(.99)))
print(tab.round(2).to_string())
print("same for sliding turns:")
x2 = d[(d.group == "sliding") & (d.lat.abs() > 0.5)]
x2 = x2.assign(lonb=pd.cut(x2.lon, [-2, -0.4, -0.2, 0.0, 0.15, 0.3, 2]))
print(x2.groupby("lonb", observed=True).agg(fixes=("mur", "size"), rear_p50=("mur", "median"), rear_p90=("mur", q(.9)), rear_p99=("mur", q(.99)), front_p50=("muf", "median"), front_p90=("muf", q(.9)), front_p99=("muf", q(.99))).round(2).to_string())

print("\nF. Turn-level components, gripping turns: per-turn gain (measured over predicted, least squares) by date and by session")
tl = d[d.group == "gripping"].assign(py=lambda z: z.pred * z.yaw, pp=lambda z: z.pred**2).groupby("wid").agg(date=("date", "first"), kind=("kind", "first"), py=("py", "sum"), pp=("pp", "sum"), e2=("e2", "sum"), y2=("y2", "sum"), n=("e2", "size"))
tl["sid"] = t.sid.to_numpy()[tl.index]; tl["circuit"] = t.circuit.to_numpy()[tl.index]; tl["period"] = t.period.to_numpy()[tl.index]
bydate = tl.groupby("date").agg(py=("py", "sum"), pp=("pp", "sum")); bydate["gain"] = bydate.py / bydate.pp
print("gain by date: quartiles", bydate.gain.quantile([0, .25, .5, .75, 1]).round(3).tolist(), "sd", round(float(bydate.gain.std()), 3))
bysid = tl.groupby("sid").agg(py=("py", "sum"), pp=("pp", "sum"), date=("date", "first")); bysid["gain"] = bysid.py / bysid.pp
print("gain by session: sd", round(float(bysid.gain.std()), 3), "| sd within date", round(float(bysid.groupby("date").gain.std().mean()), 3), "| sessions", len(bysid))
for name, key in (("one gain per date", "date"), ("one gain per session", "sid")):
    gmap = (tl.groupby(key).py.sum() / tl.groupby(key).pp.sum())
    gg = d[d.group == "gripping"].assign(k=lambda z: gmap.reindex(tl[key].reindex(z.wid).to_numpy()).to_numpy())
    gg = gg.assign(e2=(gg.k * gg.pred - gg.yaw) ** 2)
    print(f"gripping figure with {name} (oracle, fitted on the same turns): {pct(gg):.2f}")
