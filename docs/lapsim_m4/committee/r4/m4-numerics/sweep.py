
"""m4-numerics, round 4. Sensitivity only, no fit and no candidate: V1's saved fits on the development check dates with the
fixed rear grip lowered (everything else as fitted). Does a rear that can let go slide where the car slid, and when?
Also: what a perfect slide that is mistimed would score (measured yaw shifted in time, sliding turns)."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
ROOT = HERE.parent.parent
GRIPS = (1.6, 1.45, 1.35, 1.25)


def run_of(steer, yaw):
    counter = (np.abs(steer) > 20) & (np.abs(yaw) > 8) & (np.sign(steer) != np.sign(yaw))
    best = run = 0; end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return best * 0.04, end - best + 1


def one(job):
    k, grip = job
    import harness as h
    import candidate as c

    e = pd.read_pickle(ROOT / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    _, check = h.rotation(h.dev(), k)
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        turn = case.turn
        x = np.asarray(e["xs"][case.period], dtype=float).copy(); x[2] = grip
        out = h.run(case, x, c.A)
        p = np.interp(turn.t, case.grid, np.rad2deg(out[:, 2]))
        beta = np.rad2deg(np.arctan2(out[:, 1], out[:, 0]))
        err = p - turn.yaw
        sim_s, sim_a = run_of(turn.steer, p); real_s, real_a = run_of(turn.steer, turn.yaw)
        rows.append(dict(window_id=r.window_id, grip=grip, sse=float(err @ err), finite=bool(np.isfinite(out).all()), extreme=bool(h.is_extreme(out)),
                         beta_max=float(np.nanmax(np.abs(beta))), sim_s=sim_s, sim_t=float(turn.t[sim_a] - turn.t[0]) if sim_s else np.nan,
                         real_s=real_s, real_t=float(turn.t[real_a] - turn.t[0]) if real_s else np.nan))
    return pd.DataFrame(rows)


if __name__ == "__main__":
    import harness as h, merit
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    jobs = [(k, g) for g in GRIPS for k in (1, 2, 3)]
    with ProcessPoolExecutor(4, mp_context=get_context("spawn")) as pool:
        t = pd.concat(list(pool.map(one, jobs)), ignore_index=True)
    t.to_pickle(HERE / "sweep.pkl")
    w = merit.windows().set_index("window_id")
    t["group"] = t.window_id.map(w.group); t["kind"] = t.window_id.map(w.kind)
    base = pd.read_pickle(HERE / "v1_pred.pkl"); dev = h.dev().set_index("window_id")
    b = pd.DataFrame(dict(window_id=base.window_id, sse0=[float(((p - dev.turn[x].yaw) ** 2).sum()) for x, p in zip(base.window_id, base.pred)]))
    print("rear grip 2.0 (V1):", merit.merit(b, "sse0").pct.round(1).to_dict())
    for g, d in t.groupby("grip", sort=False):
        d = d.merge(b, on="window_id")
        d["sse"] = d.sse.where(np.isfinite(d.sse), d.sse0 * 100)
        print(f"\nrear grip {g}: figure", merit.merit(d).pct.round(1).to_dict(), "| nonfinite", int((~d.finite).sum()))
        sim = (d.sim_s >= 0.12) | d.extreme | (d.beta_max > 8)
        for grp, dd in d.groupby("group"):
            s = sim[dd.index]
            print(f"   measured {grp}: {len(dd)} turns; simulated slide (opposing run 0.12 s, or sideslip over 8 deg, or extreme) in {int(s.sum())} ({100 * s.mean():.1f}%); extremes {int(dd.extreme.sum())};"
                  f" squared error against V1: turns with a simulated slide x{dd.sse[s].sum() / max(dd.sse0[s].sum(), 1e-9):.2f}, others x{dd.sse[~s].sum() / max(dd.sse0[~s].sum(), 1e-9):.2f}")
        hit = d[(d.group == "sliding") & (d.sim_s >= 0.12)]
        if len(hit):
            dt = hit.sim_t - hit.real_t
            print(f"   sliding turns with a simulated opposing run: {len(hit)}; simulated minus measured start of the run (s): quartiles {dt.quantile([.1, .25, .5, .75, .9]).round(2).tolist()}; within 0.2 s: {100 * (dt.abs() <= 0.2).mean():.0f}%; better than V1 in {100 * (hit.sse < hit.sse0).mean():.0f}% of them")
    # a perfect model of the slide, mistimed: measured yaw shifted in time, sliding turns only (gripping turns keep V1's error)
    print("\nmeasured yaw against itself shifted in time (a perfect model that is late or early), figure rows sliding / direction change / all, V1 on the rest:")
    slide = w.index[w.group == "sliding"]
    for shift in (0.04, 0.08, 0.12, 0.2, 0.3, 0.5):
        tab = b.rename(columns=dict(sse0="sse")).copy().set_index("window_id")
        for x in slide:
            tt = dev.turn[x]; q = np.interp(tt.t - shift, tt.t, tt.yaw)
            tab.loc[x, "sse"] = float(((q - tt.yaw) ** 2).sum())
        m = merit.merit(tab.reset_index()).pct
        print(f"   shift {shift:.2f} s: sliding {m['sliding']:.1f}, direction change {m['direction change']:.1f}, all {m['all']:.1f}")
