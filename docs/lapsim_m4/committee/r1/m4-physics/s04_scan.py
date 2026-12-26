
"""Check 3 (no optimizer): training loss of outer fold 0 at hand-set parameter points, on the 96 shared fit turns of the
balanced arms, plus whole-training-set replays with the load-transfer height and the speed smoothing changed.
Predictions written before the first run (see memo): on the ridge 1/cf - 1/cr = const the pooled loss falls monotonically
with cr and flattens by cr~200 (1-5 % in total); rear grip above 2 changes the loss by <1 %; rear grip 1.6 raises it by >20 %
with simulated spins; halving the load-transfer height lowers the braking over-rotation without refitting."""
import dataclasses, time
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)

df = train(0).reset_index(drop=True)
ids = shared_ids(0)
print("shared rows:", len(ids), "found:", df.window_id.isin(ids).sum())
fit = df.set_index("window_id").loc[ids].reset_index()
print(fit.groupby(["period", "kind"]).size().unstack())
GEO = bicycle.GEOMETRY[CAR]

def run(turn, x, i, geo=GEO, fourth=False):
    grid, controls, engine = bicycle._inputs(turn, None, 0.005)
    controls[:, 1] = np.deg2rad(np.interp(grid - x[1], turn.t, turn.steer)) / x[0]
    params = x[4 + 2 * i], x[5 + 2 * i], x[2], x[3]
    out = bicycle._integrate(grid, controls, engine, geo, params, np.deg2rad(turn.yaw[0]), False, bicycle._curve_forces if fourth else bicycle.forces)
    return np.interp(turn.t, grid, np.rad2deg(out[:, 2])), bool(np.any(np.abs(out[:, 1]) > out[:, 0]))

def loss(x, frame=fit, geo=GEO):
    errs, groups, ext = [], {}, 0
    for r in frame.itertuples():
        i = PERIODS.index(r.turn.period)
        yaw, e = run(r.turn, x, i, geo)
        d = yaw - r.turn.yaw
        errs.append(d); groups.setdefault((r.period, r.kind), []).append(d); ext += e
    pooled = np.sqrt(np.mean(np.concatenate(errs) ** 2))
    equal = np.mean([np.sqrt(np.mean(np.concatenate(v) ** 2)) for v in groups.values()])
    kinds = {}
    for (p, k), v in groups.items():
        kinds.setdefault(k, []).append(np.concatenate(v))
    bk = {k: round(float(np.sqrt(np.mean(np.concatenate(v) ** 2))), 3) for k, v in kinds.items()}
    return pooled, equal, ext, bk

xe, xs = selected("equal", 0), selected("sample", 0)
for name, x in (("equal-arm selected", xe), ("sample-arm selected", xs)):
    p, e, n, bk = loss(x)
    print(f"{name}: pooled {p:.4f} group-mean {e:.4f} extremes {n} {bk}")

def ridge(x, cr, mur=None, ratio=None):
    y = x.copy()
    for i in range(3):
        k = 1 / x[5 + 2 * i] - 1 / x[3]
        y[5 + 2 * i] = 1 / (k + 1 / cr)
    y[3] = cr
    if mur is not None: y[2] = mur
    if ratio is not None: y[0] = ratio
    return y
rows = []
def add(label, x, geo=GEO):
    p, e, n, bk = loss(x, geo=geo)
    rows.append(dict(point=label, pooled=p, group=e, extremes=n, **bk))
add("selected (equal arm)", xe)
for cr in (15, 25, 35, 45, 60, 90, 200, 1000):
    y = xe.copy(); y[3] = cr; add(f"cr={cr} alone", y)
for cr in (15, 25, 35, 45, 60, 90, 200, 1000):
    add(f"ridge cr={cr}", ridge(xe, cr))
for mur in (1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 3.0, 10.0):
    y = xe.copy(); y[2] = mur; add(f"rear grip={mur}", y)
for cr in (25, 45, 1000):
    for mur in (1.3, 1.6, 2.0, 10.0):
        add(f"ridge cr={cr}, rear grip={mur}", ridge(xe, cr, mur))
form = formula_params(df)
rbar = float(np.mean([form[p][1] for p in PERIODS]) / (57.2958 * L))
for cr, mur in ((1000, 10.0), (45, 2.0), (25, 1.283), (25, 2.0)):
    y = xe.copy(); y[0] = rbar; y[2] = mur; y[3] = cr
    for i, p in enumerate(PERIODS):
        y[4 + 2 * i] = 1.283
        y[5 + 2 * i] = 1 / (form[p][2] / (57.2958 * rbar) + 1 / cr)
    add(f"formula-equivalent steady law: ratio {rbar:.2f}, front grip 1.283, cr={cr}, rear grip={mur}", y)
for ratio in (14.0, 15.5, 16.5, 17.5):
    y = xe.copy(); y[0] = ratio; add(f"ratio={ratio} alone", y)
for h in (0.0, 0.09, 0.135, 0.18, 0.225):
    add(f"CG height/wheelbase={h} (selected otherwise)", xe, geo=(GEO[0], GEO[1], h, GEO[3]))
for b in (0.55, 0.65, 0.75, 0.85):
    add(f"brake bias={b} (selected otherwise)", xe, geo=(GEO[0], GEO[1], GEO[2], b))
R = pd.DataFrame(rows)
print(R.round(3).to_string())
# formula on the same 96 turns
fe, groups = [], {}
for r in fit.itertuples():
    d = formula_yaw(r.turn, form[r.turn.period]) - r.turn.yaw
    fe.append(d); groups.setdefault((r.period, r.kind), []).append(d)
print("formula on the same 96 turns: pooled", round(float(np.sqrt(np.mean(np.concatenate(fe) ** 2))), 4), "group-mean",
      round(float(np.mean([np.sqrt(np.mean(np.concatenate(v) ** 2)) for v in groups.values()])), 4))

# whole training set at changed height / smoothed speed: bias against inferred longitudinal g
S = pd.read_pickle("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/samples_fold0.pkl").sort_values(["turn", "k"]).reset_index(drop=True)
S["eff_s"] = S.groupby("turn", sort=False).eff.transform(lambda x: x.rolling(13, center=True, min_periods=1).mean())
print("rms of raw minus 0.5 s-smoothed inferred effort (g):", round(float(np.sqrt(np.mean((S.eff - S.eff_s) ** 2)) / G), 4),
      "| rms smoothed effort (g):", round(float(np.sqrt(np.mean(S.eff_s ** 2)) / G), 4))
def whole(label, geo=GEO, smooth=False, x=xe):
    tic = time.time(); out, ext = [], 0
    for r in df.itertuples():
        w = r.turn
        if smooth:
            sp = pd.Series(w.speed).rolling(13, center=True, min_periods=1).mean().values
            w = dataclasses.replace(w, speed=sp)
        yaw, e = run(w, x, PERIODS.index(w.period), geo)
        out.append(yaw); ext += e
    S[label] = np.concatenate(out)
    print(label, "extreme turns", ext, round(time.time() - tic, 1), "s")
whole("h0.09", geo=(GEO[0], GEO[1], 0.09, GEO[3]))
whole("h0", geo=(GEO[0], GEO[1], 0.0, GEO[3]))
whole("smooth", smooth=True)
whole("ridge200", x=ridge(xe, 200.0))
q = S[(S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20) & ((S.u * np.radians(S.yaw)).abs() > 0.3 * G)].copy()
sg = np.sign(q.yaw)
cols = ["sim", "h0.09", "h0", "smooth", "ridge200", "form"]
for c in cols:
    q["b_" + c] = (q[c] - q.yaw) * sg
q["ebin"] = pd.cut(q.eff_s / G, [-9, -0.8, -0.5, -0.3, -0.1, 0.1, 0.3, 9])
print("signed yaw bias (deg/s) by smoothed inferred longitudinal g, away from turn ends, |dsteer/dt|<20, |lat|>0.3 g")
print(q.groupby("ebin")[["b_" + c for c in cols]].mean().round(3).assign(n=q.groupby("ebin").size()).to_string())
print("pooled training RMSE by kind (all samples)")
print(S.groupby("kind").apply(lambda g: pd.Series({c: np.sqrt(np.mean((g[c] - g.yaw) ** 2)) for c in cols})).round(3).to_string())
st = S[(S.t > 0.5) & (S.te > 0.5) & (S.dsteer.abs() < 20) & (S.kind == "gentle")]
print("gentle steady signed bias:", {c: round(float(((st[c] - st.yaw) * np.sign(st.yaw)).mean()), 3) for c in cols})
