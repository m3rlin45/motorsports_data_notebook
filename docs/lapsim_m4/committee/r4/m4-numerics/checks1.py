
"""m4-numerics, round 4. Read-only checks on development check dates from v1_pred.pkl: where V1's error sits in time,
around slide onsets, how well the instruments agree with each other, and what the per-turn best shift does with speed."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
G = 9.80665
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")

def M(table, column="sse"):
    return merit.merit(table.reset_index(), column).pct.round(1).to_dict()

# ---- A3. instrument agreement: gyro yaw against the path's turn rate from other instruments (not model inputs)
rows = []
for wid in pred.index:
    t, e = dev.turn[wid], ex.loc[wid]
    u = np.maximum(t.speed, 8)
    row = dict(window_id=wid)
    for name in ("lat_g", "lat_acc", "lat_g_doppler", "lat_g_position", "lat_tyre"):
        d = t.yaw - np.degrees(e[name] * G / u)
        row["sse_" + name] = float(np.nansum(d * d))
    d = t.yaw - e.raw_yaw; row["sse_raw"] = float(np.nansum(d * d))
    c = np.unwrap(np.radians(e.course)); rate = np.degrees(np.gradient(c, t.t))
    d = t.yaw - rate; row["sse_course"] = float(np.nansum(d * d))
    # the same after a 0.3 s centred mean on both (slow part only)
    k = 7; ker = np.ones(k) / k
    if len(t.yaw) >= k:
        a = np.convolve(t.yaw, ker, "same"); b = np.convolve(np.degrees(e.lat_g * G / u), ker, "same")
        row["sse_lat_g_slow"] = float(np.nansum((a - b) ** 2))
    else:
        row["sse_lat_g_slow"] = row["sse_lat_g"]
    rows.append(row)
ins = pd.DataFrame(rows)
print("A3. gyro yaw minus path turn rate (lateral g x g / speed), as the figure M, rows all/gentle/medium/near/dc/gripping/sliding")
for c in ins.columns[1:]:
    print(f"  {c:20s}", M(ins, c))

# ---- A1. error by time since the window start
bins = [0, 0.5, 1, 2, 4, 8, 99]
acc = {}
for wid in pred.index:
    t = dev.turn[wid]; err = pred.pred[wid] - t.yaw; s = t.t - t.t[0]
    b = np.digitize(s, bins) - 1
    for i in range(len(bins) - 1):
        m = b == i
        if m.any():
            key = (w.group[wid], i)
            a = acc.setdefault(key, [0.0, 0.0, 0])
            a[0] += float(err[m] @ err[m]); a[1] += float(t.yaw[m] @ t.yaw[m]); a[2] += int(m.sum())
print("\nA1. V1 error by time since the window start: group, bin (s), fixes, 100 x rms error / rms yaw, share of group squared error")
for g in ("gripping", "sliding"):
    tot = sum(v[0] for k, v in acc.items() if k[0] == g)
    for i in range(len(bins) - 1):
        if (g, i) in acc:
            a = acc[(g, i)]
            print(f"  {g:9s} {bins[i]:>4}-{bins[i+1]:<4} {a[2]:7d} {100 * np.sqrt(a[0] / a[1]):6.1f} {100 * a[0] / tot:6.1f}")

# ---- A2. sliding turns: error around the start of the longest run of yaw opposing steering
def run_bounds(t):
    counter = (np.abs(t.steer) > 20) & (np.abs(t.yaw) > 8) & (np.sign(t.steer) != np.sign(t.yaw))
    best = run = 0; end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return end - best + 1, end

edges = [-99, -2, -1, -0.5, 0, 0.5, 1, 2, 99]
acc = np.zeros((len(edges) - 1, 4)); signed = np.zeros(len(edges) - 1)
first = []
for wid in pred.index[w.group.reindex(pred.index).values == "sliding"]:
    t = dev.turn[wid]; a, b = run_bounds(t)
    err = pred.pred[wid] - t.yaw
    rel = t.t - t.t[a]
    bi = np.digitize(rel, edges) - 1
    sgn = np.sign(np.nanmean(t.yaw[max(0, a - 12):a + 1]))      # direction the car is turning as the run starts
    for i in range(len(edges) - 1):
        m = bi == i
        acc[i] += [float(err[m] @ err[m]), float(t.yaw[m] @ t.yaw[m]), m.sum(), float((np.abs(pred.beta[wid][m])).sum())]
        signed[i] += float((err[m] * sgn).sum())
    first.append(dict(window_id=wid, onset_s=float(t.t[a] - t.t[0]), run_s=(b - a + 1) * 0.04, length_s=float(t.t[-1] - t.t[0]),
                      sse_before=float(err[:a] @ err[:a]), sse_after=float(err[a:] @ err[a:]), n_before=a, n_after=len(err) - a))
print("\nA2. sliding turns (388): time relative to the start of the longest opposing run; fixes, 100 x rms err / rms yaw, share of sliding squared error,")
print("     mean signed error in the car's turning direction (deg/s; negative = model turns less than the car), mean |model sideslip| deg")
for i in range(len(edges) - 1):
    a = acc[i]
    print(f"  {edges[i]:>5} to {edges[i+1]:<5} {int(a[2]):6d} {100 * np.sqrt(a[0] / max(a[1], 1e-9)):6.1f} {100 * a[0] / acc[:, 0].sum():6.1f} {signed[i] / max(a[2], 1):+7.2f} {a[3] / max(a[2], 1):6.2f}")
f = pd.DataFrame(first)
print("  onset time in window, quartiles (s):", f.onset_s.quantile([.25, .5, .75]).round(2).tolist(), "| window length quartiles:", f.length_s.quantile([.25, .5, .75]).round(2).tolist())
print("  share of sliding squared error before the run starts:", round(100 * f.sse_before.sum() / (f.sse_before.sum() + f.sse_after.sum()), 1), "% in", round(100 * f.n_before.sum() / (f.n_before.sum() + f.n_after.sum()), 1), "% of fixes")
# scenario: sliding turns scored only up to the start of the run (what a model that is right until the slide would keep)
sl = f.set_index("window_id")
t0 = pd.DataFrame(dict(window_id=pred.index, sse=[float(((pred.pred[x] - dev.turn[x].yaw) ** 2).sum()) for x in pred.index]))
print("  figure now:", M(t0))
t1 = t0.copy(); m = t1.window_id.isin(sl.index); t1.loc[m, "sse"] = t1.window_id[m].map(sl.sse_before)
print("  figure if the error after each slide's run start were zero (pre-onset error kept):", M(t1))
t2 = t0.copy(); t2.loc[m, "sse"] = t2.window_id[m].map(sl.sse_after)
print("  figure if the error before each slide's run start were zero:", M(t2))

# ---- A5. per-turn best shift against speed (chair's table), gripping turns
c = pd.read_pickle(HERE.parent.parent / "chair_target_dc.pkl").merge(w.reset_index()[["window_id", "group"]], on="window_id")
g = c[c.group == "gripping"].copy()
g["band"] = pd.cut(g.speed, [0, 20, 25, 30, 35, 45, 99])
print("\nA5. per-turn best shift (s; positive = model early) by mean speed (m/s), gripping turns: count, median shift, shift x speed (m)")
for kind in ("medium", "near limit", "direction change"):
    d = g[g.kind == kind]
    print(" ", kind, "spearman(shift, speed) =", round(d.best_shift.corr(d.speed, method="spearman"), 3))
    print(d.groupby("band", observed=True).agg(n=("best_shift", "size"), shift=("best_shift", "median"), gain=("gain", "median")).assign(metres=lambda x: x["shift"] * [i.mid for i in x.index]).round(3).to_string())
