"""Y7 orientation before the header: structure only, at most 200 turns of rotation 1's fit frame. No scored number."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import harness as h, merit, candidate as c
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows()
print("windows", len(w), "dates", w.date.nunique(), "fixes", int(w.samples.sum()), "columns", list(w.columns))
print("samples per window quantiles", w.samples.quantile([0, .1, .5, .9, 1]).tolist())
w["grp"] = w.fold.map({fo: k for k, fs in h.GROUPS.items() for fo in fs})
print(w.groupby(["grp", "circuit"]).agg(dates=("date", "nunique"), turns=("window_id", "size"), fixes=("samples", "sum")).to_string())
print(w.groupby(["grp", "period"]).agg(dates=("date", "nunique"), turns=("window_id", "size")).to_string())
print(w.groupby("grp").agg(dates=("date", "nunique"), turns=("window_id", "size"), fixes=("samples", "sum")).to_string())
dev = h.dev()
print("dev columns", list(dev.columns))
fit_df, check_df = h.rotation(dev, 1)
sub = fit_df.iloc[:: max(1, len(fit_df) // 200)].iloc[:200].reset_index(drop=True)
print("debug turns", len(sub), "dates", sub.date.nunique())
ex = merit.extra()
print("extra columns", list(ex.columns))
e = ex.loc[sub.window_id[0]]; turn = sub.turn[0]
print("turn fields", [a for a in dir(turn) if not a.startswith("_")])
for name in ex.columns:
    v = e[name]
    print(name, type(v).__name__, getattr(v, "shape", None), (np.asarray(v)[:5] if hasattr(v, "__len__") and not isinstance(v, str) else v))
print("len t", len(turn.t), "dt unique", np.unique(np.round(np.diff(turn.t), 4))[:10], "t0", turn.t[:3])
dts = np.concatenate([np.diff(t.t) for t in sub.turn]); print("dt quantiles over debug turns", np.quantile(dts, [0, .01, .5, .99, 1]))
nan = {name: int(sum(np.isnan(np.asarray(ex.loc[wid][name], dtype=float)).sum() for wid in sub.window_id)) for name in ("throttle", "brake", "rpm", "gear")}
print("nan counts", nan, "lengths equal", all(len(ex.loc[wid].throttle) == len(tn.t) for wid, tn in zip(sub.window_id, sub.turn)))
print("gear values", np.unique(np.concatenate([np.asarray(ex.loc[wid].gear) for wid in sub.window_id]))[:20])
print("bank none", sum(t.bank is None for t in sub.turn), "grade none", sum(t.grade is None for t in sub.turn))
print("steer range", min(t.steer.min() for t in sub.turn), max(t.steer.max() for t in sub.turn), "speed range", min(t.speed.min() for t in sub.turn), max(t.speed.max() for t in sub.turn))
v1 = pd.read_pickle(C / "r2" / "z3" / "eval" / "V1_r1_814.pkl")
print("V1 eval keys", list(v1.keys()) if isinstance(v1, dict) else type(v1)); print("xs", v1["xs"])
print("check columns", list(v1["check"].columns))
# size of a known change on the debug turns (fit dates, rotation 1): V1 with rear stiffness 25 / 45 and rear grip 1.35 minus V1
rows = []
for case in h.prepare(sub, c.A):
    x = np.asarray(v1["xs"][case.period], dtype=float)
    base = np.interp(case.turn.t, case.grid, np.rad2deg(h.run(case, x, c.A)[:, 2]))
    r = dict(n=len(base), res2=float(((case.turn.yaw - base) ** 2).sum()), yaw2=float((case.turn.yaw ** 2).sum()))
    for label, idx, val in (("k25", 3, 25.0), ("k20", 3, 20.0), ("k45", 3, 45.0), ("g135", 2, 1.35)):
        y = x.copy(); y[idx] = val
        out = h.run(case, y, c.A)
        p = np.interp(case.turn.t, case.grid, np.rad2deg(out[:, 2]))
        r[label] = float(((p - base) ** 2).sum()); r[label + "_finite"] = bool(np.isfinite(out).all()); r[label + "_extreme"] = h.is_extreme(out); r[label + "_max"] = float(np.nanmax(np.abs(p)))
    rows.append(r)
r = pd.DataFrame(rows)
print("debug turns: rms yaw", np.sqrt(r.yaw2.sum() / r.n.sum()), "rms V1 residual", np.sqrt(r.res2.sum() / r.n.sum()))
for label in ("k25", "k20", "k45", "g135"):
    ok = r[label + "_finite"]
    print(label, "rms difference to V1 (finite turns)", np.sqrt(r[label][ok].sum() / r.n[ok].sum()), "nonfinite", int((~ok).sum()), "extreme", int(r[label + "_extreme"].sum()), "max |yaw| quantiles", r[label + "_max"].quantile([.5, .9, .99, 1]).round(1).tolist(),
          "rms difference without extremes", np.sqrt(r[label][ok & ~r[label + "_extreme"]].sum() / r.n[ok & ~r[label + "_extreme"]].sum()))
