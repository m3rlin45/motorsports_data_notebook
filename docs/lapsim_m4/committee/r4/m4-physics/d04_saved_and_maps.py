"""m4-physics, round 4. (1) The figure's seven rows for variants already saved in r2 (no fit, no simulation).
(2) How much of V1's gripping error repeats by track position or by (lateral g, longitudinal g) regime, learned on the other
two check groups and applied to the third (diagnostic; position and measured g are never model inputs)."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
rows = {}
for variant in ("control", "V1", "V2", "V3"):
    check = pd.concat([pd.read_pickle(C / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")["check"] for k in (1, 2, 3)])
    m = merit.merit(check)
    rows[variant] = m.pct
    if variant == "V1":
        rows["formula"] = merit.merit(check, "sse_formula").pct
    ext = [c for c in check.columns if c.startswith("extreme")]
    w = merit.windows()[["window_id", "group"]]
    x = check.merge(w, on="window_id")
    print(variant, "extremes by group:", {c: x.groupby("group")[c].sum().to_dict() for c in ext})
print(pd.DataFrame(rows).T.round(1).to_string())
import glob
print("other saved eval tables:", sorted(Path(p).name for p in glob.glob(str(C / "r2" / "z*" / "eval" / "*.pkl")))[:60])

# (2) maps
G = 9.80665
t = pd.read_pickle(HERE / "samples.pkl").join(merit.windows().set_index("window_id")[["group"]], on="window_id")
t = t[t.group == "gripping"]
d = pd.DataFrame(dict(rot=np.concatenate([np.full(len(r.t), r.rot) for r in t.itertuples()]), date=np.concatenate([np.full(len(r.t), str(r.date)) for r in t.itertuples()]),
                      circuit=np.concatenate([np.full(len(r.t), r.circuit) for r in t.itertuples()]), e=np.concatenate([r.pred - r.yaw for r in t.itertuples()]).astype(float),
                      yaw=np.concatenate(list(t.yaw)).astype(float), lat=np.concatenate(list(t.lat_g)).astype(float), lon=np.concatenate(list(t.long_g)).astype(float),
                      px=np.concatenate(list(t.px)).astype(float), py=np.concatenate(list(t.py)).astype(float), u=np.concatenate(list(t.speed)).astype(float)))
d["y2"] = d.yaw**2


def pct(x, col):
    s = x.assign(v=x[col] ** 2).groupby("date")[["v", "y2"]].mean()
    return float(100 * np.sqrt(s.v).mean() / np.sqrt(s.y2).mean())


print("\ngripping, as fitted:", round(pct(d, "e"), 2), "| position range by circuit:", d.groupby("circuit")[["px", "py"]].agg(["min", "max"]).round(0).to_dict("index"))
d["es"] = d.e * np.sign(d.lat)
for cell in (8.0, 15.0):
    d["cx"] = np.floor(d.px / cell).astype(int); d["cy"] = np.floor(d.py / cell).astype(int)
    d["corr"] = 0.0
    for k in (1, 2, 3):
        src = d[d.rot != k]
        m = src.groupby(["circuit", "cx", "cy"]).agg(mean=("e", "mean"), n=("e", "size"), dates=("date", "nunique"))
        m = m[(m.n >= 40) & (m.dates >= 3)]
        m["shrunk"] = m["mean"] * m.n / (m.n + 40)
        j = d.loc[d.rot == k, ["circuit", "cx", "cy"]].merge(m[["shrunk"]], left_on=["circuit", "cx", "cy"], right_index=True, how="left").shrunk.fillna(0.0)
        d.loc[d.rot == k, "corr"] = j.to_numpy()
    d["e_map"] = d.e - d["corr"]
    print(f"position map, {cell:.0f} m cells, learned on the other two groups: gripping {pct(d, 'e_map'):.2f}; cells used cover {100 * (d['corr'] != 0).mean():.0f}% of fixes")
    print("   by circuit:", {c: (round(pct(x, 'e'), 2), round(pct(x, 'e_map'), 2)) for c, x in d.groupby("circuit")})
# regime map: turn-signed mean error by lateral g, longitudinal g and speed, from the other groups
d["lb"] = pd.cut(d.lat.abs(), [0, 0.3, 0.6, 0.8, 0.95, 1.1, 3], labels=False); d["gb"] = pd.cut(d.lon, [-3, -0.6, -0.4, -0.2, -0.05, 0.05, 0.15, 0.25, 3], labels=False); d["ub"] = pd.cut(d.u, [0, 18, 24, 30, 36, 99], labels=False)
d["corr"] = 0.0
for k in (1, 2, 3):
    m = d[d.rot != k].groupby(["lb", "gb", "ub"]).es.agg(["mean", "size"])
    m = m[m["size"] >= 200]
    j = d.loc[d.rot == k, ["lb", "gb", "ub"]].merge(m[["mean"]], left_on=["lb", "gb", "ub"], right_index=True, how="left")["mean"].fillna(0.0)
    d.loc[d.rot == k, "corr"] = j.to_numpy()
d["e_reg"] = d.e - d["corr"] * np.sign(d.lat)
print(f"regime map (lateral g x longitudinal g x speed, turn-signed mean from the other two groups): gripping {pct(d, 'e_reg'):.2f}")
