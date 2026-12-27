
# Fold-0 training turns, fold-0 published (#1140) parameters: where do extreme simulations occur at one fixed parameter set? No optimizer, no held-out turns.
import sys, pickle, numpy as np, pandas as pd
sys.path.insert(0, "workspace/lapsim/m4/committee/data")
from loader import train
from motorsports_data_notebook.tire_model.lapsim import bicycle as B
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 300)
G = 9.80665
H = "workspace/lapsim/m4/committee/r1/m4-validation/"
pub = pd.read_csv("docs/lapsim_m4/M4-fits.csv"); pub = pub[pub.car == "Inferno 86"]
td = pd.read_csv("docs/lapsim_m4/M4-turn-diagnostics.csv")
fl = td.groupby("fold").agg(turns=("kind", "size"), flagged=("published_extreme_5ms", "sum"))
p1 = pub.pivot_table(index="fold", columns="period", values="front_grip").round(3); p1.columns = ["muf_" + c[-1] for c in p1.columns]
print(pub.drop_duplicates("fold").set_index("fold")[["ratio", "delay", "rear_grip", "rear_stiffness", "best"]].round(3).join(p1).join(fl).sort_index().to_string())
df = train(0).reset_index(drop=True)
laws = pickle.load(open(H + "laws_fold0.pkl", "rb")); x = laws["fits"]["published"]
pers = sorted(df.period.unique())
d = df[df.braking & df.kind.isin(["near limit", "direction change"])].copy()
rows = []
for r in d.itertuples():
    w = r.turn; pi = pers.index(w.period); tire = B.Tire(x[0], x[1], x[2], x[3], x[4 + 2 * pi], x[5 + 2 * pi])
    m = B.simulate(w, tire, "Inferno 86")
    ext = np.abs(m.state[:, 1]) > m.state[:, 0]
    eff = (np.gradient(w.speed, w.t) + G * w.grade) / G
    g = np.radians(w.yaw) * w.speed / G
    brk = np.maximum(0, -eff)
    k = int(np.argmax(np.convolve(brk, np.ones(6) / 6, "same")))
    rows.append(dict(ext=bool(ext.any()), t_ext=(m.t[np.argmax(ext)] - m.t[0]) if ext.any() else np.nan, dur=w.t[-1] - w.t[0], u0=w.speed[0], umin=w.speed.min(), umax=w.speed.max(),
                     brk_max=np.convolve(brk, np.ones(6) / 6, "same").max(), t_brk=w.t[k] - w.t[0], g_at_brk=abs(g[k]), steer_at_brk=abs(w.steer[k]), grade=np.mean(w.grade), bank_abs=np.mean(np.abs(w.bank)),
                     brk_time=np.sum(brk > 0.3) * 0.04, trail=np.sum((brk > 0.3) & (np.abs(g) > 0.6)) * 0.04, drop=w.speed[0] - w.speed.min()))
f = pd.concat([d.reset_index(drop=True)[["circuit", "kind", "period", "date"]], pd.DataFrame(rows)], axis=1)
f.to_pickle(H + "sode_fold0.pkl")
print("\nextreme simulations at the fold-0 published parameters on fold-0 TRAINING braking turns, by circuit x kind:")
a = f.groupby(["circuit", "kind"]).ext.agg(["size", "sum", "mean"]).round(4); print(a.to_string())
print(f.groupby(["circuit", "period"]).ext.agg(["size", "sum", "mean"]).round(4).to_string())
print("\nfeatures, median, flagged vs not, by circuit:")
cols = ["dur", "u0", "umin", "umax", "drop", "brk_max", "t_brk", "g_at_brk", "steer_at_brk", "brk_time", "trail", "grade", "bank_abs"]
print(f.groupby(["circuit", "ext"])[cols].median().round(3).to_string())
so = f[f.circuit == "sodegaura"]
print("\nSodegaura: extreme rate by bins")
for c, bins in [("trail", [-.1, 0.2, 0.6, 1.2, 2, 10]), ("dur", [0, 5, 8, 10, 12, 40]), ("t_brk", [-.1, 1, 3, 5, 8, 40]), ("umax", [0, 30, 35, 38, 41, 60]), ("drop", [-1, 5, 10, 15, 20, 40])]:
    print(c, so.groupby(pd.cut(so[c], bins), observed=True).ext.agg(["size", "mean"]).round(3).to_dict("index"))
print("same bins, Fuji:")
fu = f[f.circuit == "fuji_gp"]
for c, bins in [("trail", [-.1, 0.2, 0.6, 1.2, 2, 10]), ("t_brk", [-.1, 1, 3, 5, 8, 40]), ("drop", [-1, 5, 10, 15, 20, 40])]:
    print(c, fu.groupby(pd.cut(fu[c], bins), observed=True).ext.agg(["size", "mean"]).round(3).to_dict("index"))
print("time of first extreme (s) quantiles:", f.t_ext.quantile([.1, .5, .9]).round(2).to_dict())
