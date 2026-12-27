
"""m4-numerics, round 4. Read-only: does the difference between the gyro and the path turn rate repeat from lap to lap at the
same corner with the same inputs (then it is motion or track, not noise)? And how much of V1's residual is that difference?"""
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
G = 9.80665
rng = np.random.default_rng(1137)
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")
K = 7; ker = np.ones(K) / K

def prep(wid):
    t, e = dev.turn[wid], ex.loc[wid]
    u = np.maximum(t.speed, 8)
    s = np.concatenate([[0.0], np.cumsum(0.5 * (t.speed[1:] + t.speed[:-1]) * np.diff(t.t))])
    sm = (lambda v: np.convolve(v, ker, "same")) if len(t.t) >= K else (lambda v: v)
    return dict(s=s, steer=t.steer, speed=t.speed, yaw=t.yaw, res=pred.pred[wid] - t.yaw, dg=t.yaw - np.degrees(e.lat_g * G / u), da=t.yaw - np.degrees(e.lat_acc * G / u),
                dgs=sm(t.yaw - np.degrees(e.lat_g * G / u)), x=e.x, y=e.y, t0=float(t.t[0]), sid=dev.sid[wid], group=w.group[wid])

# per-fix relation between V1's residual (model - gyro) and (gyro - path), gripping turns
S = np.zeros((3, 3)); n = 0
for wid in pred.index:
    if w.group[wid] != "gripping":
        continue
    a = prep(wid); X = np.column_stack([a["res"], a["dg"], a["da"]]); X = X[np.isfinite(X).all(axis=1)]
    S += X.T @ X; n += len(X)
print("E1. gripping: correlation of V1 residual (model - gyro) with (gyro - GPS path rate): %.2f; with (gyro - accelerometer path rate): %.2f" % (S[0, 1] / np.sqrt(S[0, 0] * S[1, 1]), S[0, 2] / np.sqrt(S[0, 0] * S[2, 2])))
print("    regression of V1 residual on (gyro - GPS path): slope %.2f, share of residual power %.3f" % (S[0, 1] / S[1, 1], S[0, 1] ** 2 / (S[0, 0] * S[1, 1])))
print("    rms: V1 residual %.2f, gyro - GPS path %.2f, model - GPS path %.2f deg/s" % (np.sqrt(S[0, 0] / n), np.sqrt(S[1, 1] / n), np.sqrt((S[0, 0] + S[1, 1] + 2 * S[0, 1]) / n)))

rows = []
keys = ("steer", "speed", "yaw", "res", "dg", "da", "dgs")
for (date, circuit), ids in dev.loc[pred.index].groupby(["date", "circuit"]).groups.items():
    items = [prep(i) for i in ids if w.group[i] == "gripping"]
    xy0 = np.array([[it["x"][0], it["y"][0]] for it in items])
    pairs = []
    for i in range(len(items)):
        d = np.hypot(*(xy0[i + 1:] - xy0[i]).T)
        for j in np.nonzero(d < 20)[0] + i + 1:
            if items[i]["sid"] == items[j]["sid"] and abs(items[i]["t0"] - items[j]["t0"]) < 20:
                continue
            pairs.append((i, j))
    if len(pairs) > 4000:
        pairs = [pairs[k] for k in rng.choice(len(pairs), 4000, replace=False)]
    for i, j in pairs:
        a, b = items[i], items[j]
        ia = int(np.argmin(np.hypot(a["x"] - b["x"][0], a["y"] - b["y"][0]))); jb = int(np.argmin(np.hypot(b["x"] - a["x"][0], b["y"] - a["y"][0])))
        sa0, sb0 = (a["s"][ia], 0.0) if ia > 0 else (0.0, b["s"][jb])
        length = min(a["s"][-1] - sa0, b["s"][-1] - sb0)
        if length < 30 or length < 0.7 * max(a["s"][-1], b["s"][-1]):
            continue
        grid = np.arange(6.0, length - 6.0, 1.0)
        if len(grid) < 20:
            continue
        fa = {k: np.interp(grid + sa0, a["s"], a[k]) for k in keys}
        best = min(((float(np.mean((np.interp(grid + sb0 + sh, b["s"], b["steer"]) - fa["steer"]) ** 2)), sh) for sh in np.arange(-5.0, 5.01, 1.0)))
        fb = {k: np.interp(grid + sb0 + best[1], b["s"], b[k]) for k in keys}
        steer_ms = float(np.mean((0.5 * (fa["steer"] + fb["steer"])) ** 2))
        row = dict(date=date, n=len(grid), din=float(np.sqrt(best[0] / max(steer_ms, 1e-9))), dspeed=float(np.sqrt(np.mean((fa["speed"] - fb["speed"]) ** 2)) / np.mean(fa["speed"])),
                   y2=float(0.5 * (np.mean(fa["yaw"] ** 2) + np.mean(fb["yaw"] ** 2))), same_session=a["sid"] == b["sid"])
        for k in ("res", "dg", "da", "dgs"):
            ok = np.isfinite(fa[k]) & np.isfinite(fb[k])
            row[k + "_2"] = float(0.5 * (np.mean(fa[k][ok] ** 2) + np.mean(fb[k][ok] ** 2))); row[k + "_x"] = float(np.mean(fa[k][ok] * fb[k][ok])); row[k + "_d"] = float(np.mean((fa[k][ok] - fb[k][ok]) ** 2))
        rows.append(row)
p = pd.DataFrame(rows)
for label, d in (("close pairs: steering mismatch under 8%, speed under 2%", p[(p.din < 0.08) & (p.dspeed < 0.02)]), ("steering mismatch under 12%, speed under 4%", p[(p.din < 0.12) & (p.dspeed < 0.04)])):
    print("\nE2.", label, "| pairs", len(d), "dates", d.date.nunique())
    for k, name in (("res", "V1 residual"), ("dg", "gyro - GPS path rate"), ("da", "gyro - accelerometer path rate"), ("dgs", "gyro - GPS path rate, 0.3 s mean")):
        tot = (d[k + "_2"] * d.n).sum(); y2 = (d.y2 * d.n).sum()
        print(f"   {name:34s}: {100 * np.sqrt(tot / y2):5.1f}% of rms yaw; lap-to-lap correlation {(d[k + '_x'] * d.n).sum() / tot:.2f}; part that does not repeat {100 * np.sqrt(0.5 * (d[k + '_d'] * d.n).sum() / y2):.1f}%")
