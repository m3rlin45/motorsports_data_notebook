
# Fold-0 training turns only; fold-0 saved fits only. No optimizer.
import sys, pickle, numpy as np, pandas as pd
sys.path.insert(0, "workspace/lapsim/m4/committee/data")
from loader import train
from dataclasses import replace
from motorsports_data_notebook.tire_model.lapsim import bicycle as B
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 300)
G = 9.80665; L = 2.57; K57 = 180 / np.pi
H = "workspace/lapsim/m4/committee/r1/m4-validation/"
df = train(0).reset_index(drop=True)
laws = pickle.load(open(H + "laws_fold0.pkl", "rb")); fits, formula = laws["fits"], laws["formula"]
cal = pd.read_csv("docs/lapsim_m4/M4-calibration.csv").set_index("session_id")
df["own_lag"] = cal.delay.reindex(df.sid).values
sess = df.drop_duplicates("sid")
applied = sess.groupby("installation").own_lag.median()
print("clock shift applied to the gyro target in train(0), per installation (median of training sessions):", applied.to_dict())
print("sessions' own best shift by period x circuit (median, sd, n):\n", sess.groupby(["period", "circuit"]).own_lag.agg(["median", "std", "size"]).round(3).to_string())
df["applied"] = df.installation.map(applied).values
# apparent steering -> target-yaw delay per session: shift steer by s, push through the period's steady formula law (no lag), least squares against the target
def law_formula(p, g, u):
    return p[0] * G * g / u**2 + p[1] * 1.283 * np.arctanh(np.clip(g / 1.283, -0.999999, 0.999999))
def solve(p, steer, u):
    lo, hi = -np.full(len(u), 1.2829), np.full(len(u), 1.2829)
    for _ in range(36):
        x = (lo + hi) / 2; low = law_formula(p, x, u) < steer
        lo, hi = np.where(low, x, lo), np.where(low, hi, x)
    return x
shifts = np.round(np.arange(-0.10, 0.321, 0.02), 3)
idx = np.concatenate([np.full(len(w.t), i) for i, w in enumerate(df.turn)])
u = np.concatenate([w.speed for w in df.turn]); yaw = np.concatenate([w.yaw for w in df.turn])
moving = np.concatenate([np.abs(np.gradient(w.steer, w.t)) > 20 for w in df.turn])
per = df.period.values[idx]
sse = np.zeros((len(shifts), len(df))); cnt = np.bincount(idx[moving], minlength=len(df))
for k, sft in enumerate(shifts):
    steer = np.concatenate([np.interp(w.t - sft, w.t, w.steer) for w in df.turn])
    pred = np.empty(len(u))
    for p in formula:
        m = per == p; pred[m] = np.degrees(solve(formula[p], steer[m], u[m]) * G / u[m])
    e2 = (pred - yaw) ** 2
    sse[k] = np.bincount(idx[moving], weights=e2[moving], minlength=len(df))
def best(rows):
    tot = sse[:, rows].sum(1); k = int(np.argmin(tot))
    if 0 < k < len(shifts) - 1:
        a, b, c = tot[k - 1], tot[k], tot[k + 1]; off = 0.5 * (a - c) / (a - 2 * b + c)
    else: off = 0.0
    return shifts[k] + off * 0.02
out = []
for sid, g in df.groupby("sid"):
    if cnt[g.index].sum() > 500:
        out.append(dict(sid=sid, period=g.period.iloc[0][-1], circuit=g.circuit.iloc[0], date=g.date.iloc[0], own_lag=g.own_lag.iloc[0], applied=g.applied.iloc[0], apparent=best(g.index.values), n=cnt[g.index].sum()))
o = pd.DataFrame(out); o["resid_lag"] = o.own_lag - o.applied
print("\napparent steering->target delay per session (s), samples with |d steer/dt|>20 deg/s:")
print(o.groupby("period").apparent.agg(["size", "median", "mean", "std"]).round(3).to_string())
print(o.groupby(["period", "circuit"]).agg(n=("apparent", "size"), apparent=("apparent", "median"), sd=("apparent", "std"), own_lag=("own_lag", "median")).round(3).to_string())
print("by date-cluster: period means of date medians:", o.groupby(["period", "date"]).apparent.median().groupby("period").agg(["mean", "sem", "size"]).round(4).to_dict("index"))
print("corr(apparent, own_lag) all:", round(o.apparent.corr(o.own_lag), 3), " within period:", {p: round(g.apparent.corr(g.own_lag), 3) for p, g in o.groupby("period")}, " slope apparent~own_lag within period:", {p: round(np.polyfit(g.own_lag, g.apparent, 1)[0], 3) for p, g in o.groupby("period")})
for p in formula:
    rows = df.index[df.period == p].values; print(p, "pooled best apparent delay:", round(best(rows), 3), {c: round(best(df.index[(df.period == p) & (df.circuit == c)].values), 3) for c in df.circuit.unique() if ((df.period == p) & (df.circuit == c)).sum() > 100})
# sensitivity: yaw rms rate of change -> error per 20 ms of misalignment
dy = np.concatenate([np.gradient(w.yaw, w.t) for w in df.turn]); kind = df.kind.values[idx]
print("\nrms d(yaw)/dt by type (deg/s2) and the yaw error from a 20 / 50 ms time error:")
for kd in ["gentle", "medium", "near limit", "direction change"]:
    r = np.sqrt(np.mean(dy[kind == kd] ** 2)); print(f"  {kd:17s} {r:6.1f}  -> {0.02*r:.2f} / {0.05*r:.2f} deg/s")

# ---- the 96 turns bicycle.fit draws (rng 814), at the fold-0 stable fit ----
turns = list(df.turn); periods = sorted({t.period for t in turns}); rng = np.random.default_rng(814); cases = []
for i, p in enumerate(periods):
    group = [j for j, t in enumerate(turns) if t.period == p]
    for j in rng.choice(len(group), min(len(group), 96 // len(periods)), replace=False):
        cases.append((i, group[j]))
sel = df.iloc[[j for _, j in cases]]
print("\n== the 96 fitted turns (fold 0) ==")
print(sel.groupby(["period", "kind"]).size().unstack(fill_value=0).to_string())
print("by circuit:", sel.groupby("circuit").size().to_dict(), " braking:", int(sel.braking.sum()), " dates:", sel.date.nunique(), "of", df.date.nunique())
print("share of fitted samples by kind:", (sel.groupby("kind").samples.sum() / sel.samples.sum()).round(3).to_dict())
def sse_turns(x, force=B.forces):
    out = []; ext = []
    for i, j in cases:
        w = turns[j]; tire = B.Tire(x[0], x[1], x[2], x[3], x[4 + 2 * i], x[5 + 2 * i])
        try:
            m = B.simulate(w, tire, "Inferno 86")
            e = np.interp(w.t, m.t, np.degrees(m.state[:, 2])) - w.yaw
            out.append(e @ e); ext.append(bool((np.abs(m.state[:, 1]) > m.state[:, 0]).any()))
        except Exception as ex:
            out.append(np.nan); ext.append(True)
    return np.array(out), np.array(ext)
n = sel.samples.values
for name in ["stable", "published"]:
    x = np.array(fits[name]); e, ext = sse_turns(x)
    print(f"\n{name}: training RMSE on the 96 = {np.sqrt(e.sum()/n.sum()):.4f} deg/s, extremes {ext.sum()}")
    sh = pd.Series(e).groupby(sel.kind.values).sum() / e.sum()
    print("  share of squared error by kind:", sh.round(3).to_dict())
    order = np.argsort(e)[::-1]
    print("  top-1/3/5/10 turns' share of squared error:", [round(e[order[:k]].sum() / e.sum(), 3) for k in (1, 3, 5, 10)])
    print("  top 5:", [(sel.kind.values[k], sel.circuit.values[k], bool(sel.braking.values[k]), round(float(np.sqrt(e[k]/n[k])), 2)) for k in order[:5]])
x0 = np.array(fits["stable"]); e0, _ = sse_turns(x0); base = np.sqrt(e0.sum() / n.sum())
kinds = sel.kind.values
def report(label, x):
    e, ext = sse_turns(x); d = e - e0; order = np.argsort(np.abs(d))[::-1]
    bykind = {k[:4]: round(float(np.sqrt(e[kinds == k].sum() / n[kinds == k].sum())), 3) for k in ["gentle", "medium", "near limit", "direction change"]}
    print(f"  {label:38s} RMSE {np.sqrt(np.nansum(e)/n.sum()):7.4f} ({np.sqrt(np.nansum(e)/n.sum())-base:+.4f}) extremes {int(ext.sum()):2d} by kind {bykind} | top-5 share of |change| {np.abs(d[order[:5]]).sum()/max(np.abs(d).sum(),1e-12):.2f}")
print("\n== one-dimensional slices from the fold-0 stable fit (not re-optimized; front stiffness moved with rear to hold 1/cf - 1/cr) ==")
report("stable fit", x0)
for cr in (20, 25, 30, 35, 40, 60, 90, 200):
    x = x0.copy(); x[3] = cr
    for i in range(3):
        x[5 + 2 * i] = 1 / (1 / x0[5 + 2 * i] - 1 / x0[3] + 1 / cr)
    report(f"rear stiffness {cr} (K held)", x)
for cr in (30, 60):
    x = x0.copy(); x[3] = cr; report(f"rear stiffness {cr} (fronts unchanged)", x)
for mur in (1.3, 1.5, 1.7, 1.85, 2.5, 4.0):
    x = x0.copy(); x[2] = mur; report(f"rear grip {mur}", x)
for dl in (0.06, 0.08, 0.12, 0.14):
    x = x0.copy(); x[1] = dl; report(f"delay {dl}", x)
for f in (0.9, 0.95, 1.05, 1.1):
    x = x0.copy(); x[0] *= f; report(f"ratio x{f}", x)
