
"""m4-validation, round 4. Read-only checks on development windows: how fragile the sliding flag is, and what a leaked input scores.
No fit, no model, no held-out file."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows().set_index("window_id")
v1 = pd.read_pickle(C / "chair_target_dc.pkl").set_index("window_id")[["sse", "sse_formula"]]
dev = h.dev().set_index("window_id")
ex = merit.extra()
G = 9.80665

def run_len(steer, yaw, s_lim=20.0, y_lim=8.0):
    c = (np.abs(steer) > s_lim) & (np.abs(yaw) > y_lim) & (np.sign(steer) != np.sign(yaw))
    best = run = 0
    for f in c:
        run = run + 1 if f else 0
        best = max(best, run)
    return best * 0.04

def M(t, col):
    s = t.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()

rows = []
for wid, r in dev.iterrows():
    turn, e = r.turn, ex.loc[wid]
    t, y, st = turn.t, turn.yaw, turn.steer
    row = dict(window_id=wid, dt=float(np.median(np.diff(t))), base=run_len(st, y))
    for k in (-2, -1, 1, 2):                      # yaw moved by k samples against the steering
        ys = np.interp(t - k * 0.04, t, y)
        row[f"shift{k:+d}"] = run_len(st, ys)
    row["s15_y6"] = run_len(st, y, 15, 6); row["s25_y10"] = run_len(st, y, 25, 10)
    path = np.degrees(e.lat_g * G / np.maximum(turn.speed, 8))
    acc = np.degrees(e.lat_acc * G / np.maximum(turn.speed, 8)) if np.isfinite(e.lat_acc).all() else np.full(len(y), np.nan)
    course = np.gradient(np.unwrap(np.radians(e.course)), t) * 180 / np.pi if np.isfinite(e.course).all() else np.full(len(y), np.nan)
    for name, p in (("path", path), ("acc", acc), ("course", course), ("rawyaw", e.raw_yaw), ("dopp", np.degrees(e.lat_g_doppler * G / np.maximum(turn.speed, 8))), ("tyre", np.degrees(e.lat_tyre * G / np.maximum(turn.speed, 8)))):
        p = np.asarray(p, float)
        ok = np.isfinite(p).all()
        row["sse_" + name] = float((p - y) @ (p - y)) if ok else np.nan
        if ok and float(p @ p) > 0:
            g = float(p @ y) / float(p @ p); row["sseg_" + name] = float((g * p - y) @ (g * p - y)); row["gain_" + name] = g
    row["x0"], row["y0"] = float(e.x[0]), float(e.y[0]); row["mu"] = float(e.mu); row["sid"] = e.sid; row["start"] = e.session_start
    row["has_rpm"], row["has_gear"] = bool(e.has_rpm), bool(e.has_gear)
    row["thr_nan"] = float(np.isnan(e.throttle).mean()); row["brk_nan"] = float(np.isnan(e.brake).mean())
    rows.append(row)
f = pd.DataFrame(rows).set_index("window_id").join(w).join(v1)
f.to_pickle(C / "r4" / "m4-validation" / "flag_leak.pkl")
print("median fix interval", f.dt.median(), "| base flag reproduces counter_s:", bool(np.allclose(f.base, f.counter_s)))
print("== membership of 'sliding' (run of 0.12 s or more) when the yaw clock or the thresholds move; V1 rows under that membership")
for col in ("base", "shift-2", "shift-1", "shift+1", "shift+2", "s15_y6", "s25_y10"):
    s = f[col] >= 0.12 - 1e-9; b = f.base >= 0.12 - 1e-9
    print(f"  {col:8s}: {int(s.sum())} turns; joined {int((s & ~b).sum())}, left {int((b & ~s).sum())}; sliding {M(f[s], 'sse'):.1f} gripping {M(f[~s], 'sse'):.1f}; at 0.3 s: {int((f[col] >= 0.3 - 1e-9).sum())} turns")
print("== what a leaked input scores (percent of turn rate; 'g' = with the best gain per turn)")
out = {}
for name in ("path", "acc", "course", "rawyaw", "dopp", "tyre"):
    d = f[np.isfinite(f["sse_" + name])]
    out[name] = {"turns": len(d), "all": M(d, "sse_" + name), "gripping": M(d[d.group == "gripping"], "sse_" + name), "sliding": M(d[d.group == "sliding"], "sse_" + name),
                 "all g": M(d, "sseg_" + name), "gripping g": M(d[d.group == "gripping"], "sseg_" + name), "sliding g": M(d[d.group == "sliding"], "sseg_" + name), "median gain": d["gain_" + name].median()}
print(pd.DataFrame(out).T.round(2).to_string())
print("== mu: distinct values per date", f.groupby("date").mu.nunique().value_counts().to_dict(), "| per session", f.groupby("sid").mu.nunique().value_counts().to_dict(), "| values", sorted(f.mu.round(3).unique())[:12], "... n", f.mu.nunique())
print(f.groupby("period").mu.describe().round(3).to_string())
print("rank correlation of the date's mu with the date's all-turns V1 pct:", round(f.groupby("date").mu.mean().corr(f.groupby("date").apply(lambda d: np.sqrt(d.sse.sum() / d.yaw2.sum())), method="spearman"), 2))
print("has_rpm", f.has_rpm.mean().round(3), "has_gear", f.has_gear.mean().round(3), "throttle nan share", f.thr_nan.mean().round(4), "brake nan share", f.brk_nan.mean().round(4))
print(f.groupby("period")[["has_rpm", "has_gear"]].mean().round(2).to_string())
print("== x, y frame: start positions by circuit and session (median, min, max)")
print(f.groupby("circuit")[["x0", "y0"]].agg(["min", "median", "max"]).round(0).to_string())
ses = f.groupby(["circuit", "sid"])[["x0", "y0"]].median()
print(ses.groupby("circuit").agg(["min", "max", "std"]).round(1).to_string())
print("sessions", f.sid.nunique(), "| sessions per date median", f.groupby("date").sid.nunique().median())
