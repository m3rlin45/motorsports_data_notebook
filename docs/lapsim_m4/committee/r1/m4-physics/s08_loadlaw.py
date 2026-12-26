
"""Pre-test for hypotheses 1 and 2 (no optimizer, no refit): replace load-proportional stiffness and grip by
static * (load/static)**p (stiffness) and **q (grip) in an untracked copy of the force function, at the selected
equal-arm fold-0 parameters. p = q = 1 is the shipped law and must reproduce the saved training loss.
Predictions written before the first run: (0.5, 0.5) flattens the braking bias to within +-1.5 deg/s, lowers the
whole-training RMSE of medium and near-limit turns, and moves the rear-grip cliff (pooled loss doubling on the 96 fit
turns) from about 1.8 to 1.6 or lower."""
import math, time
import numpy as np, pandas as pd
from numba import njit
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
Gc = float(G)

@njit(cache=False)
def _axle2(demand, slip, limit, stiff):
    along = max(-limit, min(limit, demand))
    free = math.sqrt(max(0.0, limit**2 - along**2))
    if not free:
        return along, 0.0
    return along, free * math.tanh(stiff * slip / free)

@njit(cache=False)
def forces_pq(u, v, yaw, angle, gx, gy, front, rear, geometry, tire):
    length, share, height, bias = geometry
    mu_f, cf, mu_r, cr, p, q = tire
    load = Gc * min(1.0, max(0.0, share - height * gx))
    sf, sr = Gc * share, Gc * (1 - share)
    a, b = length * (1 - share), length * share
    fx, fy = _axle2(front, angle - math.atan2(v + a * yaw, u), mu_f * sf * (load / sf) ** q, cf * sf * (load / sf) ** p)
    rl = Gc - load
    rx, ry = _axle2(rear, math.atan2(b * yaw - v, u), mu_r * sr * (rl / sr) ** q, cr * sr * (rl / sr) ** p)
    c, s = math.cos(angle), math.sin(angle)
    x, y = c * fx - s * fy, s * fx + c * fy
    return x + rx, y + ry, a * y - b * ry, x, y, rx, ry

GEO = bicycle.GEOMETRY[CAR]
def run(turn, x, i, p, q):
    grid, controls, engine = bicycle._inputs(turn, None, 0.005)
    controls[:, 1] = np.deg2rad(np.interp(grid - x[1], turn.t, turn.steer)) / x[0]
    params = (x[4 + 2 * i], x[5 + 2 * i], x[2], x[3], p, q)
    out = bicycle._integrate(grid, controls, engine, GEO, params, np.deg2rad(turn.yaw[0]), False, forces_pq)
    return np.interp(turn.t, grid, np.rad2deg(out[:, 2])), bool(np.any(np.abs(out[:, 1]) > out[:, 0]))

df = train(0).reset_index(drop=True)
fit = df.set_index("window_id").loc[shared_ids(0)].reset_index()
def loss(x, p, q, frame=fit):
    errs, groups, ext = [], {}, 0
    for r in frame.itertuples():
        yaw, e = run(r.turn, x, PERIODS.index(r.turn.period), p, q)
        d = yaw - r.turn.yaw
        errs.append(d); groups.setdefault((r.period, r.kind), []).append(d); ext += e
    kinds = {}
    for (pp, k), v in groups.items():
        kinds.setdefault(k, []).append(np.concatenate(v))
    return dict(pooled=np.sqrt(np.mean(np.concatenate(errs) ** 2)), group=np.mean([np.sqrt(np.mean(np.concatenate(v) ** 2)) for v in groups.values()]), extremes=ext,
                **{k: float(np.sqrt(np.mean(np.concatenate(v) ** 2))) for k, v in kinds.items()})
xe = selected("equal", 0)
rows = []
for p, q in ((1, 1), (0.7, 0.9), (0.5, 1), (1, 0.5), (0.5, 0.5), (0.0, 1), (0.0, 0.0)):
    rows.append(dict(p_stiffness=p, q_grip=q, rear_grip=xe[2], **loss(xe, float(p), float(q))))
for p, q in ((1, 1), (0.7, 0.9), (0.5, 0.5)):
    for mur in (1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2.5):
        y = xe.copy(); y[2] = mur
        rows.append(dict(p_stiffness=p, q_grip=q, rear_grip=mur, **loss(y, float(p), float(q))))
# rear tied to a plausible tyre: rear grip = 1.1 x the period's front grip is not expressible with a shared rear; use 1.4 and cr 25 on the ridge
def ridge(x, cr):
    y = x.copy()
    for i in range(3):
        y[5 + 2 * i] = 1 / (1 / x[5 + 2 * i] - 1 / x[3] + 1 / cr)
    y[3] = cr
    return y
for p, q in ((1, 1), (0.7, 0.9), (0.5, 0.5)):
    for cr in (25.0, 35.0):
        rows.append(dict(p_stiffness=p, q_grip=q, rear_grip=2.0, note=f"ridge cr={cr}", **loss(ridge(xe, cr), float(p), float(q))))
        y = ridge(xe, cr); y[2] = 1.5
        rows.append(dict(p_stiffness=p, q_grip=q, rear_grip=1.5, note=f"ridge cr={cr}", **loss(y, float(p), float(q))))
print(pd.DataFrame(rows).round(3).to_string())

S = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/samples_fold0.pkl").sort_values(["turn", "k"]).reset_index(drop=True)
S["eff_s"] = S.groupby("turn", sort=False).eff.transform(lambda x: x.rolling(13, center=True, min_periods=1).mean())
def whole(label, p, q, x=xe):
    tic = time.time(); out, ext = [], 0
    for r in df.itertuples():
        yaw, e = run(r.turn, x, PERIODS.index(r.turn.period), float(p), float(q))
        out.append(yaw); ext += e
    S[label] = np.concatenate(out)
    print(label, "extreme turns", ext, round(time.time() - tic, 1), "s")
whole("p1q1", 1, 1); whole("p.7q.9", 0.7, 0.9); whole("p.5q.5", 0.5, 0.5); whole("p.5q1", 0.5, 1)
y = xe.copy(); y[2] = 1.5
whole("p.5q.5_mur1.5", 0.5, 0.5, y); whole("p1q1_mur1.5", 1, 1, y)
print("max |p1q1 - saved sim| deg/s:", float(np.abs(S.p1q1 - S.sim).max()))
cols = ["p1q1", "p.7q.9", "p.5q.5", "p.5q1", "p.5q.5_mur1.5", "p1q1_mur1.5", "form"]
q_ = S[(S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20) & ((S.u * np.radians(S.yaw)).abs() > 0.3 * G)].copy()
sg = np.sign(q_.yaw)
for c in cols:
    q_["b_" + c] = (q_[c] - q_.yaw) * sg
q_["ebin"] = pd.cut(q_.eff_s / G, [-9, -0.8, -0.5, -0.3, -0.1, 0.1, 0.3, 9])
print("signed yaw bias (deg/s) by smoothed inferred longitudinal g")
print(q_.groupby("ebin")[["b_" + c for c in cols]].mean().round(3).to_string())
print("pooled training RMSE by kind, all 10,483 turns")
print(S.groupby("kind").apply(lambda g: pd.Series({c: np.sqrt(np.mean((g[c] - g.yaw) ** 2)) for c in cols})).round(3).to_string())
