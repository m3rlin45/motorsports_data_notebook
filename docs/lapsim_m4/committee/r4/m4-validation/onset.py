
"""m4-validation, round 4. Pilot: when another pass of the same piece of track has nearly the same steering, speed and throttle in
the 1.5 s before a flagged run begins, does that pass get a flagged run there too? Pairs chosen on position and inputs only.
No fit, no model, development windows only."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
from scipy.spatial import cKDTree
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows().set_index("window_id")
dev = h.dev().set_index("window_id")
ex = merit.extra()

def runs(steer, yaw):
    c = (np.abs(steer) > 20) & (np.abs(yaw) > 8) & (np.sign(steer) != np.sign(yaw))
    out, start = [], None
    for k, f in enumerate(np.append(c, False)):
        if f and start is None:
            start = k
        if not f and start is not None:
            out.append((start, k - start)); start = None
    return out

W = []
for wid, r in dev.iterrows():
    turn, e = r.turn, ex.loc[wid]
    rr = runs(turn.steer, turn.yaw)
    W.append(dict(wid=wid, date=r.date, circuit=r.circuit, kind=r.kind, steer=turn.steer, speed=turn.speed, yaw=turn.yaw, x=e.x, y=e.y, thr=e.throttle, brk=e.brake,
                  swing=w.swing[wid], runs=rr, long=[a for a, n in rr if n >= 3], long30=[a for a, n in rr if n >= 8]))

def project(ax, ay, b):
    dx = ax[:, None] - b["x"][None, :]; dy = ay[:, None] - b["y"][None, :]
    d2 = dx * dx + dy * dy
    k = np.argmin(d2, axis=1)
    return k, np.sqrt(d2[np.arange(len(k)), k])

rows = []
for circuit in sorted({a["circuit"] for a in W}):
    ws = [a for a in W if a["circuit"] == circuit]
    pts = np.concatenate([np.column_stack([a["x"], a["y"]]) for a in ws]); owner = np.concatenate([np.full(len(a["x"]), i) for i, a in enumerate(ws)])
    tree = cKDTree(pts)
    for i, a in enumerate(ws):
        if not a["long"]:
            continue
        n_best = max(a["runs"], key=lambda r: r[1])
        on = n_best[0]                                    # first fix of the longest run
        if on < 13:
            continue                                       # under 0.5 s of this window before the run
        pre = np.arange(max(0, on - 38), on)
        cand = {int(o) for o in owner[tree.query_ball_point([a["x"][on], a["y"][on]], 3.0)]} - {i}
        for j in cand:
            b = ws[j]
            k, d = project(a["x"][pre], a["y"][pre], b)
            ok = d < 3.0
            if ok.mean() < 0.8:
                continue
            kon, don = project(a["x"][on:on + 1], a["y"][on:on + 1], b)
            near = [s for s in b["long"] if abs(s - kon[0]) <= 25]
            near30 = [s for s in b["long30"] if abs(s - kon[0]) <= 25]
            rows.append(dict(i=a["wid"], j=b["wid"], circuit=circuit, same_date=a["date"] == b["date"], date=a["date"], run_i=n_best[1] * 0.04, swing_i=a["swing"],
                             Ds=float(np.sqrt(np.mean((a["steer"][pre][ok] - b["steer"][k][ok])**2))), Dv=float(np.sqrt(np.mean((a["speed"][pre][ok] - b["speed"][k][ok])**2))),
                             Dthr=float(np.sqrt(np.mean((a["thr"][pre][ok] - b["thr"][k][ok])**2))), Dbrk=float(np.sqrt(np.mean((a["brk"][pre][ok] - b["brk"][k][ok])**2))),
                             partner_run=bool(near), partner_run30=bool(near30), pre_s=len(pre) * 0.04))
p = pd.DataFrame(rows)
p.to_pickle(C / "r4" / "m4-validation" / "onset.pkl")
print("sliding reference turns with a usable lead-in and a partner pass:", p.i.nunique(), "of", sum(bool(a["long"]) for a in W), "| pairs", len(p), "| lead-in median s", p.pre_s.median())
print(p[["Ds", "Dv", "Dthr", "Dbrk"]].describe(percentiles=[.05, .1, .25, .5]).round(2).to_string())
print("base rate: partner pass has a flagged run within 1 s of the same place:", round(100 * p.partner_run.mean(), 1), "% of pairs;", round(100 * p.groupby("i").partner_run.mean().mean(), 1), "% averaged per reference turn")

def tab(d, label):
    out = []
    for name, m in (("any", d.Ds < 1e9), ("steer<15, speed<1.5", (d.Ds < 15) & (d.Dv < 1.5)), ("steer<10, speed<1.5", (d.Ds < 10) & (d.Dv < 1.5)), ("steer<6, speed<1", (d.Ds < 6) & (d.Dv < 1.0)),
                    ("steer<10, speed<1.5, throttle<0.15", (d.Ds < 10) & (d.Dv < 1.5) & (d.Dthr < 0.15)), ("steer<6, speed<1, throttle<0.1", (d.Ds < 6) & (d.Dv < 1.0) & (d.Dthr < 0.1)),
                    ("steer<4, speed<0.7, throttle<0.07", (d.Ds < 4) & (d.Dv < 0.7) & (d.Dthr < 0.07))):
        q = d[m]
        if len(q) >= 10:
            out.append(dict(match=name, pairs=len(q), refs=q.i.nunique(), dates=q.date.nunique(), partner_run_pct=100 * q.partner_run.mean(), per_ref_pct=100 * q.groupby("i").partner_run.mean().mean(),
                            partner_run30_pct=100 * q.partner_run30.mean()))
    print("==", label); print(pd.DataFrame(out).round(1).to_string(index=False))

tab(p, "all flagged reference turns (run of 0.12 s or more)")
tab(p[p.run_i >= 0.3 - 1e-9], "reference run of 0.3 s or more")
tab(p[p.swing_i > 8], "reference turn with a sideslip swing above 8 deg")
tab(p[p.same_date], "same date only, all flagged reference turns")
tab(p[~p.same_date], "other dates only, all flagged reference turns")
