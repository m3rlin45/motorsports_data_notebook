"""m4-physics, round 5. Read-only sizing on development data, nothing fitted to the bicycle model.
(1) Delay grid: sliding and all-turn rows if a flagged turn keeps V1's error from the measured onset for d seconds and is then
    (a) perfect to the end of the opposite lock, (b) on the oracle hold. Outside the segment V1 as it is.
(2) What the hold's value and shape are worth with the gyro's timing: coefficients from the other two check groups.
Reads r4/m4-physics/samples.pkl and onsets.pkl."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
C = HERE.parent.parent
sys.path.insert(0, str(C / "data"))
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
G = 9.80665
t = pd.read_pickle(C / "r4" / "m4-physics" / "samples.pkl").set_index("window_id")
on = pd.read_pickle(C / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")
w = merit.windows().set_index("window_id")
sse0 = pd.Series([float(((p - y).astype(float) ** 2).sum()) for p, y in zip(t.pred, t.yaw)], index=t.index)
grp = w.loc[t.index, "group"]
g0 = merit.merit(pd.DataFrame({"window_id": sse0.index, "v": sse0.to_numpy()}), "v").pct


def rows(v, gscale=1.0):
    x = v.copy()
    x[grp == "gripping"] *= gscale**2
    m = merit.merit(pd.DataFrame({"window_id": x.index, "v": x.to_numpy()}), "v").pct
    return m


seg = {}
for wid, f in on.iterrows():
    r = t.loc[wid]
    tt, u = r.t.astype(float), np.maximum(r.speed.astype(float), 8)
    y, p = r.yaw.astype(float), r.pred.astype(float)
    o, end = int(f.on), int(max(f.pk, f.i1))
    seg[wid] = dict(tt=tt, u=u, y=y, p=p, o=o, end=end, s=f.s, rot=int(r.rot), dur=f.dur, steer=r.steer.astype(float), i0=int(f.i0))

print("V1:", g0.round(2).to_dict())
print("\n(1) delay grid. Flagged turns: V1's error kept from onset for d seconds, then perfect or oracle hold, to the end of the opposite lock.")
out = {}
for d in (0.0, 0.08, 0.16, 0.32, 0.48, 0.64, 0.8, 1.0):
    k = int(round(d / 0.04))
    vp, vh = sse0.copy(), sse0.copy()
    for wid, s in seg.items():
        e = s["p"] - s["y"]; a = min(s["o"] + k, s["end"] + 1); b = s["end"] + 1
        hold = s["p"][s["o"]] * s["u"][s["o"]] / s["u"]
        vp[wid] = float(e[:a] @ e[:a] + e[b:] @ e[b:])
        eh = hold[a:b] - s["y"][a:b]
        vh[wid] = float(e[:a] @ e[:a] + eh @ eh + e[b:] @ e[b:])
    rp, rh = rows(vp), rows(vh)
    out[d] = {"perfect: sliding": rp["sliding"], "perfect: all": rp["all"], "hold: sliding": rh["sliding"], "hold: all": rh["all"],
              "perfect, gripping 11.3: all": rows(vp, 11.3 / g0["gripping"])["all"], "perfect, gripping 9.0: all": rows(vp, 9.0 / g0["gripping"])["all"], "perfect, gripping 7.6: all": rows(vp, 7.6 / g0["gripping"])["all"]}
print(pd.DataFrame(out).T.round(1).rename_axis("d, s").to_string())
# gripping needed for 10 and 12 at each delay, perfect after
for target in (14.0, 12.0, 10.0):
    need = {}
    for d in (0.0, 0.16, 0.32, 0.48, 0.8):
        k = int(round(d / 0.04)); vp = sse0.copy()
        for wid, s in seg.items():
            e = s["p"] - s["y"]; a = min(s["o"] + k, s["end"] + 1); b = s["end"] + 1
            vp[wid] = float(e[:a] @ e[:a] + e[b:] @ e[b:])
        lo, hi = 0.0, 14.0
        for _ in range(40):
            mid = (lo + hi) / 2
            lo, hi = (mid, hi) if rows(vp, mid / g0["gripping"])["all"] < target else (lo, mid)
        need[d] = round(lo, 1)
    print(f"all turns {target}: gripping must be at or below, by delay after onset (perfect inside the slide afterwards):", need)
# where the flagged turns' error is, V1
tot = sse0[list(seg)].sum()
b4 = sum(float((s["p"] - s["y"])[:s["o"]] @ (s["p"] - s["y"])[:s["o"]]) for s in seg.values()); af = sum(float((s["p"] - s["y"])[s["end"] + 1:] @ (s["p"] - s["y"])[s["end"] + 1:]) for s in seg.values())
print("flagged turns, share of their squared error: before onset", round(100 * b4 / tot, 1), "% | onset to end of opposite lock", round(100 * (tot - b4 - af) / tot, 1), "% | after", round(100 * af / tot, 1), "%")

print("\n(2) the hold's value and shape, gyro timing (onset to end of opposite lock); coefficients from the other two check groups")
def design(s, kind):
    sl = slice(s["o"], s["end"] + 1)
    A = (s["p"][s["o"]] * s["u"][s["o"]] / s["u"])[sl]
    tau = s["tt"][sl] - s["tt"][s["o"]]
    lim = s["s"] * np.degrees(G / s["u"][sl])
    p = s["p"][sl]
    X = {"hold": [A], "hold x k": [A], "limit rate (mu g / speed)": [lim], "hold, linear in time": [A, A * tau], "hold, quadratic in time": [A, A * tau, A * tau**2],
         "hold and V1's current yaw": [A, p], "hold quadratic and V1's current yaw": [A, A * tau, A * tau**2, p], "hold and limit rate": [A, lim], "hold, limit, time, V1": [A, lim, A * tau, A * tau**2, p]}[kind]
    return np.column_stack(X), s["y"][sl]
res, coefs = {}, {}
for kind in ("hold", "hold x k", "limit rate (mu g / speed)", "hold, linear in time", "hold, quadratic in time", "hold and V1's current yaw", "hold quadratic and V1's current yaw", "hold and limit rate", "hold, limit, time, V1"):
    v = sse0.copy(); n = 0; se = 0.0
    for k in (1, 2, 3):
        if kind == "hold":
            beta = np.array([1.0])
        else:
            Xs, ys = zip(*[design(s, kind) for s in seg.values() if s["rot"] != k])
            beta = np.linalg.lstsq(np.vstack(Xs), np.concatenate(ys), rcond=None)[0]
        coefs.setdefault(kind, []).append(np.round(beta, 3).tolist())
        for wid, s in seg.items():
            if s["rot"] != k:
                continue
            X, y = design(s, kind); e = s["p"] - s["y"]; eh = X @ beta - y
            v[wid] = float(e[:s["o"]] @ e[:s["o"]] + eh @ eh + e[s["end"] + 1:] @ e[s["end"] + 1:]); n += len(y); se += float(eh @ eh)
    r = rows(v)
    res[kind] = {"rmse in segment, deg/s": np.sqrt(se / n), "sliding": r["sliding"], "direction change": r["direction change"], "all": r["all"]}
print(pd.DataFrame(res).T.round(2).to_string())
for kind, c in coefs.items():
    print("  ", kind, c)
# the same from the first opposite-lock fix (what a causal recogniser sees), value from 1 s earlier
print("\n(3) started at the first opposite-lock fix (flag from the gyro), to the end of the opposite lock")
def design2(s, kind):
    i0 = s["i0"]; sl = slice(i0, s["end"] + 1); src = max(0, i0 - 25)
    A = (s["p"][src] * s["u"][src] / s["u"])[sl]; tau = s["tt"][sl] - s["tt"][i0]; p = s["p"][sl]
    X = {"hold": [A], "hold x k": [A], "hold, quadratic in time": [A, A * tau, A * tau**2], "hold quadratic and V1's current yaw": [A, A * tau, A * tau**2, p]}[kind]
    return np.column_stack(X), s["y"][sl]
res = {}
for kind in ("hold", "hold x k", "hold, quadratic in time", "hold quadratic and V1's current yaw"):
    v = sse0.copy()
    for k in (1, 2, 3):
        if kind == "hold":
            beta = np.array([1.0])
        else:
            Xs, ys = zip(*[design2(s, kind) for s in seg.values() if s["rot"] != k and s["end"] >= s["i0"]])
            beta = np.linalg.lstsq(np.vstack(Xs), np.concatenate(ys), rcond=None)[0]
        for wid, s in seg.items():
            if s["rot"] != k or s["end"] < s["i0"]:
                continue
            X, y = design2(s, kind); e = s["p"] - s["y"]; eh = X @ beta - y
            v[wid] = float(e[:s["i0"]] @ e[:s["i0"]] + eh @ eh + e[s["end"] + 1:] @ e[s["end"] + 1:])
    r = rows(v); res[kind] = {"sliding": r["sliding"], "direction change": r["direction change"], "all": r["all"]}
print(pd.DataFrame(res).T.round(2).to_string())
