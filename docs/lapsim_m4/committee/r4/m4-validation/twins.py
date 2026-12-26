
"""m4-validation, round 4. Pilot of a model-free floor: passes of the same piece of track with nearly the same steering and speed.
How much does the measured yaw rate still differ? Pairs are chosen on inputs and position only, never on yaw. No fit, no model."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
from scipy.spatial import cKDTree
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
rng = np.random.default_rng(11)
w = merit.windows().set_index("window_id")
v1 = pd.read_pickle(C / "chair_target_dc.pkl").set_index("window_id")[["sse", "sse_shift_gain"]]
dev = h.dev().set_index("window_id")
ex = merit.extra()
W = []
for wid, r in dev.iterrows():
    turn, e = r.turn, ex.loc[wid]
    if not (np.isfinite(e.x).all() and np.isfinite(e.y).all()):
        continue
    W.append(dict(wid=wid, date=r.date, circuit=r.circuit, kind=r.kind, group=w.group[wid], t=turn.t - turn.t[0], steer=turn.steer, speed=turn.speed, yaw=turn.yaw,
                  x=e.x, y=e.y, thr=e.throttle, ends=np.array([e.x[0], e.y[0], e.x[-1], e.y[-1]]),
                  feat=np.array([turn.speed.mean(), turn.speed[0], turn.speed[-1], turn.steer.max(), turn.steer.min(), np.abs(turn.steer).mean(), e.throttle.mean()])))
print("windows with position", len(W), "of", len(dev))

def onto(a, b):
    """Signals of pass b at the positions of pass a's fixes (projection on b's path), and the distance to b's path."""
    dx = a["x"][:, None] - b["x"][None, :]; dy = a["y"][:, None] - b["y"][None, :]
    k = np.argmin(dx * dx + dy * dy, axis=1)
    n = len(b["x"]); best_d = np.full(len(k), np.inf); best_f = k.astype(float)
    for lo in (np.clip(k - 1, 0, n - 2), np.clip(k, 0, n - 2)):
        ax, ay = b["x"][lo], b["y"][lo]; sx, sy = b["x"][lo + 1] - ax, b["y"][lo + 1] - ay
        u = np.clip(((a["x"] - ax) * sx + (a["y"] - ay) * sy) / np.maximum(sx * sx + sy * sy, 1e-9), 0, 1)
        d = np.hypot(a["x"] - ax - u * sx, a["y"] - ay - u * sy)
        better = d < best_d
        best_d[better], best_f[better] = d[better], (lo + u)[better]
    idx = np.arange(n)
    return {s: np.interp(best_f, idx, b[s]) for s in ("steer", "speed", "yaw", "thr")}, best_d, best_f

rows = []
for circuit in sorted({a["circuit"] for a in W}):
    ws = [a for a in W if a["circuit"] == circuit]
    tree = cKDTree(np.array([a["ends"] for a in ws]))
    F = np.array([a["feat"] for a in ws]); F = (F - F.mean(0)) / F.std(0)
    dates = np.array([a["date"] for a in ws])
    for i, a in enumerate(ws):
        near = np.array([j for j in tree.query_ball_point(a["ends"], 25.0) if j != i], dtype=int)
        if not len(near):
            continue
        dist = np.linalg.norm(F[near] - F[i], axis=1)
        same = near[dates[near] == a["date"]][np.argsort(dist[dates[near] == a["date"]])[:4]]
        other = near[dates[near] != a["date"]][np.argsort(dist[dates[near] != a["date"]])[:4]]
        for j, rel in [(j, "same date") for j in same] + [(j, "other date") for j in other]:
            b = ws[j]
            sig, d, f = onto(a, b)
            ok = (d < 3.0) & (f > 0) & (f < len(b["x"]) - 1)
            if ok.sum() < max(25, 0.6 * len(d)):
                continue
            ds, dv, dy_ = a["steer"][ok] - sig["steer"][ok], a["speed"][ok] - sig["speed"][ok], a["yaw"][ok] - sig["yaw"][ok]
            rows.append(dict(i=a["wid"], j=b["wid"], circuit=circuit, rel=rel, kind=a["kind"], group=a["group"], group_j=b["group"], n=int(ok.sum()), date=a["date"],
                             Ds=float(np.sqrt(np.mean(ds**2))), Dv=float(np.sqrt(np.mean(dv**2))), Dthr=float(np.sqrt(np.mean((a["thr"][ok] - sig["thr"][ok])**2))),
                             E2=float(np.mean(dy_**2)), Y2=float(0.5 * (np.mean(a["yaw"][ok]**2) + np.mean(sig["yaw"][ok]**2))), off=float(np.mean(d[ok])),
                             bias=float(np.mean(dy_)), gain=float(np.mean(a["yaw"][ok] * sig["yaw"][ok]) / max(np.mean(sig["yaw"][ok]**2), 1e-9))))
p = pd.DataFrame(rows)
p.to_pickle(C / "r4" / "m4-validation" / "twins.pkl")
p = p.join(v1, on="i").join(w[["samples", "yaw2"]], on="i")
print("pairs", len(p), "| reference turns with a pair", p.i.nunique(), "| by circuit", p.circuit.value_counts().to_dict())
print(p[["Ds", "Dv", "Dthr", "off", "n"]].describe(percentiles=[.1, .25, .5, .75]).round(2).to_string())

def floor(d):
    return 100 * np.sqrt(d.E2.mean() / 2) / np.sqrt(d.Y2.mean())

def table(d, label):
    out = []
    for rel in ("same date", "other date"):
        for lo, hi in ((0, 3), (3, 5), (5, 8), (8, 12), (12, 20), (20, 999)):
            q = d[(d.rel == rel) & (d.Ds >= lo) & (d.Ds < hi) & (d.Dv < 1.5)]
            if len(q) >= 20:
                out.append(dict(rel=rel, steer_diff=f"{lo}-{hi}", pairs=len(q), turns=q.i.nunique(), dates=q.date.nunique(), Ds=q.Ds.median(), Dv=q.Dv.median(), floor_pct=floor(q),
                                v1_pct=100 * np.sqrt(q.sse.sum() / q.yaw2.sum()), oracle_pct=100 * np.sqrt(q.sse_shift_gain.sum() / q.yaw2.sum())))
    print("==", label); print(pd.DataFrame(out).round(2).to_string(index=False))

table(p[(p.group == "gripping") & (p.group_j == "gripping")], "both passes gripping: half the mean squared yaw difference, as percent of turn rate (speed difference under 1.5 m/s)")
for kind in merit.KINDS:
    table(p[(p.group == "gripping") & (p.group_j == "gripping") & (p.kind == kind)], "gripping, " + kind)
table(p[(p.group == "sliding")], "reference pass sliding (partner any)")
table(p[(p.group == "sliding") & (p.group_j == "sliding")], "both sliding")

# extrapolation to equal inputs: E2 = a + b Ds^2 + c Dv^2 on pairs with small differences; floor = sqrt(a / 2)
def extrap(d, label):
    d = d[(d.Ds < 12) & (d.Dv < 2.0)]
    if len(d) < 200:
        print(label, "too few pairs", len(d)); return
    X = np.column_stack([np.ones(len(d)), d.Ds**2, d.Dv**2]); y = d.E2.values
    coef, *_ = np.linalg.lstsq(X, y, rcond=None)
    boots = []
    dts = d.date.unique()
    for _ in range(300):
        pick = rng.choice(dts, len(dts)); q = pd.concat([d[d.date == x] for x in pick])
        c, *_ = np.linalg.lstsq(np.column_stack([np.ones(len(q)), q.Ds**2, q.Dv**2]), q.E2.values, rcond=None)
        boots.append(100 * np.sqrt(max(c[0], 0) / 2) / np.sqrt(q.Y2.mean()))
    print(f"{label}: pairs {len(d)}, intercept floor {100 * np.sqrt(max(coef[0], 0) / 2) / np.sqrt(d.Y2.mean()):.1f}% (5 to 95% over dates {np.percentile(boots, 5):.1f} to {np.percentile(boots, 95):.1f}); yaw difference per degree of steering difference {np.sqrt(max(coef[1], 0)):.2f} deg/s")
print("== extrapolated to equal steering and speed")
for rel in ("same date", "other date"):
    g = p[(p.rel == rel) & (p.group == "gripping") & (p.group_j == "gripping")]
    extrap(g, rel + ", gripping, all types")
    for kind in merit.KINDS:
        extrap(g[g.kind == kind], rel + ", gripping, " + kind)
    extrap(p[(p.rel == rel) & (p.group == "sliding")], rel + ", reference sliding")
# does a near twin of a sliding pass slide too? (inputs matched; flag from measured signals)
s = p[(p.group == "sliding")]
for lo, hi in ((0, 5), (5, 10), (10, 20), (20, 999)):
    q = s[(s.Ds >= lo) & (s.Ds < hi)]
    if len(q):
        print(f"reference sliding, steering difference {lo}-{hi} deg: {len(q)} pairs, partner also flagged {100 * (q.group_j == 'sliding').mean():.0f}%")
