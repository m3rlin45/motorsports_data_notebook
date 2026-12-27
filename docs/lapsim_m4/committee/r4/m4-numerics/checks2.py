
"""m4-numerics, round 4. Read-only: gyro scaling, per-date gains, the model's gain against speed / steering / circuit,
and V1's error split into path turn rate and sideslip rate. Development check dates."""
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
def M(table, column="sse"):
    return merit.merit(table.reset_index(drop=True), column).pct.round(1).to_dict()

rows = []
for wid in pred.index:
    t, e = dev.turn[wid], ex.loc[wid]
    u = np.maximum(t.speed, 8); y = t.yaw; p = pred.pred[wid]
    path = np.degrees(e.lat_g * G / u); acc = np.degrees(e.lat_acc * G / u)
    bdot_m = np.gradient(pred.beta[wid], t.t)            # model sideslip rate, deg/s
    bdot_y = y - path                                    # measured: yaw minus path turn rate (sign: beta_dot = path - yaw; kept as yaw - path on both sides)
    ppath = p + bdot_m                                   # model path turn rate = yaw + beta_dot
    row = dict(window_id=wid, date=dev.date[wid], installation=dev.installation[wid], period=dev.period[wid], circuit=dev.circuit[wid], kind=dev.kind[wid], group=w.group[wid],
               speed=float(t.speed.mean()), steer_rms=float(np.sqrt(np.mean(t.steer ** 2))), n=len(y),
               yy=float(y @ y), yr=float(np.nansum(y * e.raw_yaw)), rr=float(np.nansum(e.raw_yaw ** 2)),
               ypath=float(np.nansum(y * path)), pathpath=float(np.nansum(path * path)), yacc=float(np.nansum(y * acc)), accacc=float(np.nansum(acc * acc)),
               py=float(p @ y), pp=float(p @ p), sse=float((p - y) @ (p - y)),
               sse_path=float(np.nansum((ppath - path) ** 2)), sse_bdot=float(np.nansum(((-bdot_m) - bdot_y) ** 2)), bdot2=float(np.nansum(bdot_y ** 2)), bdotm2=float(bdot_m @ bdot_m),
               bdot_cross=float(np.nansum((-bdot_m) * bdot_y)), raw_off=float(np.nanmean(y - e.raw_yaw)))
    rows.append(row)
t = pd.DataFrame(rows)
print("B1. gyro: yaw against raw_yaw. slope yaw/raw per installation and its spread over dates; mean offset deg/s")
d = t.groupby(["installation", "date"]).agg(yr=("yr", "sum"), rr=("rr", "sum"), off=("raw_off", "mean"), n=("n", "sum"))
d["slope"] = d.yr / d.rr
print(d.groupby("installation").agg(dates=("slope", "size"), slope_min=("slope", "min"), slope_med=("slope", "median"), slope_max=("slope", "max"), off_med=("off", "median")).round(4).to_string())
print("B2. per date: slope of gyro yaw on GPS path turn rate, on accelerometer path turn rate, and the model's best gain (sum p*y / sum p*p), gripping turns only")
g = t[t.group == "gripping"]
d = g.groupby(["period", "date", "circuit"]).agg(ypath=("ypath", "sum"), pathpath=("pathpath", "sum"), yacc=("yacc", "sum"), accacc=("accacc", "sum"), py=("py", "sum"), pp=("pp", "sum"), n=("n", "sum"))
d["gyro_on_gps"] = d.ypath / d.pathpath; d["gyro_on_acc"] = d.yacc / d.accacc; d["model_gain"] = d.py / d.pp
print(d[["gyro_on_gps", "gyro_on_acc", "model_gain", "n"]].round(3).to_string())
print("spread over dates (sd):", d[["gyro_on_gps", "gyro_on_acc", "model_gain"]].std().round(4).to_dict(), "| corr(model_gain, gyro_on_gps) =", round(d.model_gain.corr(d.gyro_on_gps), 2), "corr(model_gain, gyro_on_acc) =", round(d.model_gain.corr(d.gyro_on_acc), 2))
# oracle: one gain per date applied to the model (not a model; shows what date-level scale explains)
gain = d.model_gain.reset_index()[["date", "model_gain"]]
t2 = t.merge(gain, on="date")
t2["sse_dategain"] = t2.sse + (t2.model_gain ** 2 - 1) * t2.pp - 2 * (t2.model_gain - 1) * t2.py   # sum (g p - y)^2
print("figure with one gain per date (oracle):", M(t2, "sse_dategain"), "| as fitted:", M(t2))

print("\nB3. model gain (sum p*y / sum p*p) on gripping turns by speed band and circuit; then by steering rms band")
g = g.assign(sband=pd.cut(g.speed, [0, 20, 25, 30, 35, 40, 99]), aband=pd.cut(g.steer_rms, [0, 15, 30, 50, 80, 999]))
x = g.groupby(["circuit", "sband"], observed=True).agg(py=("py", "sum"), pp=("pp", "sum"), n=("n", "sum"), sse=("sse", "sum"), yy=("yy", "sum"))
x["gain"] = x.py / x.pp; x["pct"] = 100 * np.sqrt(x.sse / x.yy); x["pct_after_gain"] = 100 * np.sqrt((x.sse + (x.gain ** 2 - 1) * x.pp - 2 * (x.gain - 1) * x.py) / x.yy)
print(x[["n", "gain", "pct", "pct_after_gain"]].round(3).to_string())
x = g.groupby(["aband", "sband"], observed=True).agg(py=("py", "sum"), pp=("pp", "sum"), n=("n", "sum"))
x["gain"] = x.py / x.pp
print(x.gain.unstack().round(3).to_string()); print(x.n.unstack().to_string())
x = g.groupby(["period", "sband"], observed=True).agg(py=("py", "sum"), pp=("pp", "sum")); print((x.py / x.pp).unstack().round(3).to_string())

print("\nB4. V1's error split: path turn rate (model yaw + model sideslip rate against lat_g x g / speed) and sideslip rate (yaw - path), as figures")
print("  yaw error:", M(t)); print("  path-rate error (same denominator):", M(t, "sse_path")); print("  sideslip-rate error:", M(t, "sse_bdot"))
print("  measured sideslip-rate signal (yaw - path):", M(t, "bdot2")); print("  model sideslip-rate signal:", M(t, "bdotm2"))
for grp, dd in t.groupby("group"):
    print(f"  {grp}: share of measured sideslip-rate power explained by the model's = {1 - dd.sse_bdot.sum() / dd.bdot2.sum():+.3f}; regression gain of measured on model = {dd.bdot_cross.sum() / dd.bdotm2.sum():.2f}; correlation = {dd.bdot_cross.sum() / np.sqrt(dd.bdotm2.sum() * dd.bdot2.sum()):.2f}")
