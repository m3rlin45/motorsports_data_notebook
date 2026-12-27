"""Z4 stage 2: the A-score fit (all parameters free, score-matched loss, 480 turns) with each pair of load exponents, per rotation,
then for each selected fit the protocol tables, the slope of bias against effort (X2's definition) and the wall at the fit.

Run from the m4-x1 worktree: uv run --no-sync python <this file> [minutes before no new fit is started, default 35] [arm to run last]
The optional third argument names an arm that is not run in rotations 2 and 3 (used for the restart described in the report).
Each finished task is saved as a pickle in stage2/ (a rerun skips what is there); progress goes to stage2_log.txt.
"""
import os
import pickle
import sys
import time
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402
import candidate as c  # noqa: E402

OUT = Path(__file__).parent / "stage2"
WORKERS = 4
ARMS = {"1,0.5": h.options(1.0, 0.5), "0.5,0.5": h.options(0.5, 0.5), "0.6,0.6": h.options(0.6, 0.6), "0.5,1": h.options(0.5, 1.0)}
LIMIT = 0.001
EDGES = [-9, -0.8, -0.5, -0.3, -0.1, 0.1, 0.3, 9]
BINS = ["below -0.8", "-0.8 to -0.5", "-0.5 to -0.3", "-0.3 to -0.1", "-0.1 to 0.1", "0.1 to 0.3", "above 0.3"]

DF = h.dev()
BRAKING = np.flatnonzero(DF.braking.to_numpy(dtype=bool))
FIT, CHECK, SAMPLE, NAMES = {}, {}, {}, {}
for k in (1, 2, 3):
    FIT[k], CHECK[k] = h.rotation(DF, k)
    SAMPLE[k] = h.draw(FIT[k], 40, 814)
    NAMES[k] = h.periods(SAMPLE[k])
SAMPLE20 = h.draw(FIT[1], 20, 814)


def task_formula(k):
    return {"params": h.formula_fit(FIT[k])}


def task_ctrl(i):
    """Round 1's standard fit on rotation 1, one start."""
    started = time.monotonic()
    result = h.fit(SAMPLE20, h.SHIPPED, starts=[h.stable_starts(len(h.periods(SAMPLE20)))[i]], workers=1)[0]
    result["seconds"] = time.monotonic() - started
    return result


def task_fit(k, arm, i):
    opt = ARMS[arm]
    start = c.pinned(NAMES[k], opt)["starts"][i]
    started = time.monotonic()
    fits, spec = c.fit(SAMPLE[k], opt, loss="score", starts=[start], workers=1)
    result = fits[0]
    result["seconds"] = time.monotonic() - started
    result["layout"] = spec["layout"]
    return result


def samples(frame, xs, opt, formula):
    """X2's function: per-sample signed error on steady samples above 0.3 lateral g, with raw and smoothed longitudinal g."""
    parts, bad = [], 0
    for r, case in zip(frame.itertuples(), h.prepare(frame, opt)):
        turn = case.turn
        out = h.run(case, np.asarray(xs[case.period], dtype=float), opt)
        bad += not np.isfinite(out).all()
        sign = np.sign(turn.yaw)
        error = h.yaw_error(case, out) * sign
        keep = h.steady_mask(turn) & (np.abs(turn.speed * np.radians(turn.yaw)) > 0.3 * h.G)
        if keep.any():
            simple = (h.formula_yaw(turn, formula[case.period]) - turn.yaw) * sign
            parts.append(pd.DataFrame(dict(date=r.date, kind=r.kind, period=r.period, error=error[keep], simple=simple[keep],
                                           raw=h.effort_of(turn)[keep] / h.G, smooth=h.effort_of(turn, 0.5)[keep] / h.G)))
    return pd.concat(parts, ignore_index=True), bad


def slopes(s, column="error"):
    return {name: float(np.polyfit(s[name], s[column], 1)[0]) for name in ("raw", "smooth")}


def bias_table(s, column="error"):
    s = s.assign(bin=pd.cut(s.smooth, EDGES, labels=BINS))
    g = s.groupby("bin", observed=False)[column]
    return pd.DataFrame(dict(samples=g.size(), pooled=g.mean()))


def wall_scan(k, xs, opt):
    """Extreme flags of the braking development turns with only the rear grip changed. Scans down from 2.0 in steps of 0.1 until
    the share is 0.1% or more both over all braking turns and over the fit frame's braking turns, up from 2.0 if 2.0 fails,
    then down in steps of 0.01 below each of the two walls. Returns {rear grip: flags}, and whether each row is in the fit frame."""
    frame = DF.iloc[BRAKING]
    in_fit = ~frame.fold.isin(h.GROUPS[k]).to_numpy()
    cases = h.prepare(frame, opt)
    flags = {}

    def over(rear):
        """(all braking turns at or over the limit, fit-frame braking turns at or over the limit)"""
        rear = round(rear, 2)
        if rear not in flags:
            out = np.zeros(len(cases), dtype=bool)
            for i, case in enumerate(cases):
                x6 = np.asarray(xs[case.period], dtype=float).copy()
                x6[2] = rear
                out[i] = h.is_extreme(h.run(case, x6, opt))
            flags[rear] = out
        return flags[rear].mean() >= LIMIT, flags[rear][in_fit].mean() >= LIMIT

    walls = []
    for which in (0, 1):
        rear = 2.0
        if over(rear)[which]:
            while over(rear)[which] and rear < 2.95:
                rear += 0.1
            top = round(rear, 2) if not over(rear)[which] else None
        else:
            while rear > 0.85 and not over(rear - 0.1)[which]:
                rear -= 0.1
            top = round(rear, 2)
        fine = top
        if top is not None:
            step = 1
            while step <= 9 and not over(top - 0.01 * step)[which]:
                fine = round(top - 0.01 * step, 2)
                step += 1
        walls.append((top, fine))
    return dict(flags=flags, in_fit=in_fit, wall_all=walls[0], wall_fit=walls[1])


def task_post(k, arm, xs, formula):
    opt = ARMS[arm]
    started = time.monotonic()
    result = {"xs": xs}
    for label, frame in (("fit", FIT[k]), ("check", CHECK[k])):
        table = h.evaluate(frame, xs, opt, formula=formula)
        s, bad = samples(frame, xs, opt, formula)
        result[label] = dict(table=table, slope=slopes(s), slope_formula=slopes(s, "simple"), bias=bias_table(s),
                             bias_formula=bias_table(s, "simple"), slope_samples=len(s), nonfinite=int(bad) + int(table.nonfinite.sum()))
    result["wall"] = wall_scan(k, xs, opt)
    result["seconds"] = time.monotonic() - started
    return result


def name_of(key):
    return "_".join(str(part) for part in key) + ".pkl"


def best(results):
    return min(results, key=lambda r: r["cost"])


def plan(last=None):
    """key -> (priority, dependencies, is a fit, function, argument builder from finished results)."""
    tasks = {}
    for i in range(8):
        tasks[("ctrl", i)] = ((0, 0, i), [], True, task_ctrl, lambda done, i=i: (i,))
    for k in (1, 2, 3):
        tasks[("formula", k)] = ((k, 0, 0, 0), [], False, task_formula, lambda done, k=k: (k,))
        for order, arm in enumerate(ARMS):
            if arm == last and k > 1:
                continue
            fits = [("fit", k, arm, i) for i in range(8)]
            for i in range(8):
                tasks[fits[i]] = ((k, 1, order, i), [], True, task_fit, lambda done, k=k, arm=arm, i=i: (k, arm, i))
            tasks[("post", k, arm)] = (
                (k, 2, order, 0), fits + [("formula", k)], False, task_post,
                lambda done, k=k, arm=arm, fits=fits: (k, arm, best([done[f] for f in fits])["xs"], done[("formula", k)]["params"]),
            )
    return tasks


if __name__ == "__main__":
    minutes = float(sys.argv[1]) if len(sys.argv) > 1 else 35.0
    OUT.mkdir(exist_ok=True)
    began = time.monotonic()
    log = open(OUT.parent / "stage2_log.txt", "a")

    def say(*args):
        print(f"{time.monotonic() - began:7.0f} s", *args, flush=True)
        print(f"{time.monotonic() - began:7.0f} s", *args, file=log, flush=True)

    tasks = plan(sys.argv[2] if len(sys.argv) > 2 else None)
    done, failed, running = {}, set(), {}
    for key in tasks:
        path = OUT / name_of(key)
        if path.exists():
            done[key] = pickle.loads(path.read_bytes())
    say("start", len(tasks), "tasks,", len(done), "already done; no new fit after", minutes, "minutes; arm not run in rotations 2 and 3:", sys.argv[2] if len(sys.argv) > 2 else None)
    with get_context("fork").Pool(WORKERS) as pool:
        while True:
            for key, handle in list(running.items()):
                if handle.ready():
                    del running[key]
                    try:
                        result = handle.get()
                    except Exception as error:  # reported, dependents never start
                        failed.add(key)
                        say("FAILED", key, repr(error))
                        continue
                    done[key] = result
                    temporary = OUT / (name_of(key) + ".tmp")
                    temporary.write_bytes(pickle.dumps(result))
                    os.replace(temporary, OUT / name_of(key))
                    note = f"objective {result['rmse']:.4f} nfev {result['nfev']} status {result['status']}" if "rmse" in result else ""
                    if "wall" in result:
                        note = f"wall {result['wall']['wall_all']} fit-frame {result['wall']['wall_fit']} slope {result['fit']['slope']['raw']:.2f}"
                    say("done", key, f"{result.get('seconds', 0):.0f} s", note)
            late = time.monotonic() - began > minutes * 60
            ready = sorted(
                (spec[0], key) for key, spec in tasks.items()
                if key not in done and key not in running and key not in failed and all(d in done for d in spec[1])
                and not (late and spec[2])
            )
            for _, key in ready:
                if len(running) >= WORKERS:
                    break
                spec = tasks[key]
                running[key] = pool.apply_async(spec[3], spec[4](done))
            if not running:
                break
            time.sleep(0.5)
    missing = [key for key in tasks if key not in done]
    say("finished;", len(done), "tasks done;", "not run:", missing or "none")
