
"""m4-numerics, round 4. Read-only "replicate lap" check on development dates: the same corner driven on different laps of the
same day with nearly the same steering and speed. Half the mean squared difference of V1's residual between two such laps is
the part of the error that does not repeat with the inputs (no model driven by those inputs can remove it); the rest repeats.
Also: how the three instruments for the path's turn rate agree. No fit."""
from pathlib import Path
import sys
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
G = 9.80665
rng = np.random.default_rng(1137)
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")

# ---- instruments triangle (figure-like pooled ratio, gripping turns): gyro, GPS lateral g, accelerometer
acc = np.zeros(6)
for wid in pred.index:
    if w.group[wid] != "gripping":
        continue
    t, e = dev.turn[wid], ex.loc[wid]
    u = np.maximum(t.speed, 8)
    a = np.degrees(e.lat_g * G / u); b = np.degrees(e.lat_acc * G / u); y = t.yaw
    m = np.isfinite(a) & np.isfinite(b)
    d1, d2 = (y - a)[m], (y - b)[m]
    acc += [float(y[m] @ y[m]), float(d1 @ d1), float(d2 @ d2), float((a - b)[m] @ (a - b)[m]), float(d1 @ d2), m.sum()]
print("C0. gripping turns, pooled, %% of rms yaw: gyro - GPS path rate %.1f; gyro - accelerometer path rate %.1f; GPS - accelerometer %.1f; correlation of the two (gyro - path) signals %.2f"
      % (100 * np.sqrt(acc[1] / acc[0]), 100 * np.sqrt(acc[2] / acc[0]), 100 * np.sqrt(acc[3] / acc[0]), acc[4] / np.sqrt(acc[1] * acc[2])))

# ---- replicate pairs
def prep(wid):
    t, e = dev.turn[wid], ex.loc[wid]
    s = np.concatenate([[0.0], np.cumsum(0.5 * (t.speed[1:] + t.speed[:-1]) * np.diff(t.t))])
    return dict(wid=wid, s=s, steer=t.steer, speed=t.speed, yaw=t.yaw, res=t.yaw - pred.pred[wid], x=e.x, y=e.y, t0=float(t.t[0]), sid=dev.sid[wid],
                kind=dev.kind[wid], group=w.group[wid], thr=e.throttle, lap=float(np.nanmedian(e.lap)))

rows = []
for (date, circuit), ids in dev.loc[pred.index].groupby(["date", "circuit"]).groups.items():
    items = [prep(i) for i in ids]
    xy0 = np.array([[it["x"][0], it["y"][0]] for it in items])
    n = len(items)
    pairs = []
    for i in range(n):
        d = np.hypot(*(xy0[i + 1:] - xy0[i]).T)
        for j in np.nonzero(d < 20)[0] + i + 1:
            a, b = items[i], items[j]
            if a["sid"] == b["sid"] and abs(a["t0"] - b["t0"]) < 20:
                continue
            pairs.append((i, j))
    if len(pairs) > 4000:
        pairs = [pairs[k] for k in rng.choice(len(pairs), 4000, replace=False)]
    for i, j in pairs:
        a, b = items[i], items[j]
        # common start: whichever window starts further along
        ia = int(np.argmin(np.hypot(a["x"] - b["x"][0], a["y"] - b["y"][0]))); jb = int(np.argmin(np.hypot(b["x"] - a["x"][0], b["y"] - a["y"][0])))
        if ia > 0:
            sa0, sb0 = a["s"][ia], 0.0
        else:
            sa0, sb0 = 0.0, b["s"][jb]
        length = min(a["s"][-1] - sa0, b["s"][-1] - sb0)
        if length < 30 or length < 0.7 * max(a["s"][-1], b["s"][-1]):
            continue
        grid = np.arange(6.0, length - 6.0, 1.0)
        if len(grid) < 20:
            continue
        fa = {k: np.interp(grid + sa0, a["s"], a[k]) for k in ("steer", "speed", "yaw", "res", "thr")}
        best = None
        for shift in np.arange(-5.0, 5.01, 1.0):
            st = np.interp(grid + sb0 + shift, b["s"], b["steer"])
            v = float(np.mean((st - fa["steer"]) ** 2))
            if best is None or v < best[0]:
                best = (v, shift)
        fb = {k: np.interp(grid + sb0 + best[1], b["s"], b[k]) for k in ("steer", "speed", "yaw", "res", "thr")}
        steer_ms = float(np.mean((0.5 * (fa["steer"] + fb["steer"])) ** 2))
        rows.append(dict(date=date, circuit=circuit, kind_a=a["kind"], kind_b=b["kind"], group=("gripping" if a["group"] == b["group"] == "gripping" else ("sliding" if a["group"] == b["group"] else "mixed")),
                         same_session=a["sid"] == b["sid"], n=len(grid), shift=best[1],
                         din=float(np.sqrt(best[0] / max(steer_ms, 1e-9))), dspeed=float(np.sqrt(np.mean((fa["speed"] - fb["speed"]) ** 2)) / np.mean(fa["speed"])),
                         dthr=float(np.sqrt(np.nanmean((fa["thr"] - fb["thr"]) ** 2))),
                         dy=float(np.mean((fa["yaw"] - fb["yaw"]) ** 2)), de=float(np.mean((fa["res"] - fb["res"]) ** 2)),
                         e2=float(0.5 * (np.mean(fa["res"] ** 2) + np.mean(fb["res"] ** 2))), y2=float(0.5 * (np.mean(fa["yaw"] ** 2) + np.mean(fb["yaw"] ** 2))),
                         cross=float(np.mean(fa["res"] * fb["res"]))))
p = pd.DataFrame(rows)
p.to_pickle(HERE / "pairs.pkl")
print("pairs", len(p), "dates", p.date.nunique(), p.group.value_counts().to_dict())

def table(d, by):
    g = d.groupby(by, observed=True).apply(lambda x: pd.Series(dict(
        pairs=len(x), dates=x.date.nunique(),
        din=np.average(x.din, weights=x.n), dspeed=np.average(x.dspeed, weights=x.n),
        v1_pct=100 * np.sqrt((x.e2 * x.n).sum() / (x.y2 * x.n).sum()),
        notrepeat_pct=100 * np.sqrt(0.5 * (x.de * x.n).sum() / (x.y2 * x.n).sum()),
        yawdiff_pct=100 * np.sqrt(0.5 * (x.dy * x.n).sum() / (x.y2 * x.n).sum()),
        share_notrepeat=0.5 * (x.de * x.n).sum() / (x.e2 * x.n).sum(),
        res_corr=(x.cross * x.n).sum() / (x.e2 * x.n).sum())))
    return g.round(3)

g = p[p.group == "gripping"].copy()
g["din_band"] = pd.cut(g.din, [0, 0.05, 0.08, 0.12, 0.2, 0.4, 9])
g["spd_band"] = pd.cut(g.dspeed, [0, 0.01, 0.02, 0.04, 0.08, 9])
print("\nC1. gripping pairs by steering mismatch (rms steering difference / rms steering). v1_pct: V1 residual, % of rms yaw on these pairs;")
print("    notrepeat_pct: sqrt(half the mean squared difference of the two residuals); share_notrepeat: that as a share of V1's squared error")
print(table(g, "din_band").to_string())
print("\nC2. the same for pairs with speed mismatch under 2%, by steering mismatch"); print(table(g[g.dspeed < 0.02], "din_band").to_string())
close = g[(g.din < 0.08) & (g.dspeed < 0.02)]
print("\nC3. close pairs (steering mismatch under 8%, speed under 2%):", len(close)); print(table(close.assign(all="all"), "all").to_string())
print(table(close[close.kind_a == close.kind_b], "kind_a").to_string()); print(table(close, "same_session").to_string()); print(table(close, "circuit").to_string())
# extrapolation to zero mismatch: regress de/2 on din^2 and dspeed^2 over gripping pairs with din < 0.2 (weighted by n), normalised by e2
x = g[(g.din < 0.2) & (g.dspeed < 0.05)]
A = np.column_stack([np.ones(len(x)), x.din ** 2 * x.y2, x.dspeed ** 2 * x.y2]); wgt = np.sqrt(x.n.values)
coef, *_ = np.linalg.lstsq(A * wgt[:, None], 0.5 * x.de.values * wgt, rcond=None)
print("\nC4. regression of half the squared residual difference on mismatch (pairs with steering mismatch under 20%):")
print("    intercept %.3f (deg/s)^2 = %.1f%% of rms yaw; mean V1 squared residual on those pairs %.3f; intercept share %.2f" % (coef[0], 100 * np.sqrt(coef[0] / np.average(x.y2, weights=x.n)), np.average(x.e2, weights=x.n), coef[0] / np.average(x.e2, weights=x.n)))
for kind in ("gentle", "medium", "near limit", "direction change"):
    xx = x[(x.kind_a == kind) & (x.kind_b == kind)]
    if len(xx) > 200:
        A = np.column_stack([np.ones(len(xx)), xx.din ** 2 * xx.y2, xx.dspeed ** 2 * xx.y2]); wgt = np.sqrt(xx.n.values)
        c, *_ = np.linalg.lstsq(A * wgt[:, None], 0.5 * xx.de.values * wgt, rcond=None)
        print(f"    {kind}: pairs {len(xx)}, intercept {100 * np.sqrt(max(c[0], 0) / np.average(xx.y2, weights=xx.n)):.1f}% of rms yaw, V1 {100 * np.sqrt(np.average(xx.e2, weights=xx.n) / np.average(xx.y2, weights=xx.n)):.1f}%, share {c[0] / np.average(xx.e2, weights=xx.n):.2f}")
m = p[p.group == "mixed"]
print("\nC5. pairs of a sliding lap with a gripping lap of the same corner:", len(m), "| steering mismatch quartiles", m.din.quantile([.25, .5, .75]).round(2).tolist(), "| gripping pairs:", g.din.quantile([.25, .5, .75]).round(2).tolist())
