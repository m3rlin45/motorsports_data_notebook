"""Z2 driver: controls, reference, (i) rear-grip sweep, (iii) free rear stiffness, (ii) rear-stiffness profiles, evaluation tables.

One scheduler with 8 single-process slots; every fit task is one start through c.fit(..., starts=[start], workers=1) (same result
as that start inside c.fit(..., workers=N)). Results are pickled under raw/ as they finish (restartable). No new fit is started
after CUT seconds. Run from the m4-x5 worktree: uv run --no-sync python <this file>
"""
import json
import pickle
import sys
import time
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, wait
from multiprocessing import get_context
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import numpy as np  # noqa: E402

RAW = HERE / "raw"
RAW.mkdir(exist_ok=True)
SLOTS = 8
CUT = 45 * 60
GRIPS = [1.6, 1.8, 2.0, 2.2, 2.5]
GNEXT = {2.0: [1.8, 2.2], 1.8: [1.6], 2.2: [2.5], 1.6: [], 2.5: []}
CS = [20.0, 25.0, 30.0, 35.0, 45.0, 60.0, 90.0, 130.0]
CNEXT = {35.0: [30.0, 45.0], 30.0: [25.0], 25.0: [20.0], 20.0: [], 45.0: [60.0], 60.0: [90.0], 90.0: [130.0], 130.0: []}
CFREE = [25.0, 35.0, 45.0, 90.0]
SEEDS = [814, 815, 816]
T0 = time.monotonic()

df = h.dev()
ROT = {}
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    ROT[k] = dict(fit=fit_df, check=check_df, draws={s: h.draw(fit_df, 40, s) for s in SEEDS}, formula=h.formula_fit(fit_df),
                  names=h.periods(fit_df))
STD = h.draw(ROT[1]["fit"], 20, 814)


def log(*a):
    print(f"[{time.monotonic() - T0:7.0f}s]", *a, flush=True)


def t_std(i):
    t = time.monotonic()
    r = h.fit(STD, h.SHIPPED, starts=[h.stable_starts(3)[i]], workers=1)[0]
    r["seconds"] = time.monotonic() - t
    return r


def t_fit(k, seed, rear_grip, rear_stiffness, stiff_upper, start, step):
    t = time.monotonic()
    sample = ROT[k]["draws"][seed]
    spec = c.pinned(h.periods(sample), c.A, rear_grip, rear_stiffness, stiff_upper)
    s = spec["starts"][start] if isinstance(start, int) else np.clip(np.asarray(start, dtype=float), spec["lower"], spec["upper"])
    fits, spec = c.fit(sample, c.A, loss="score", rear_grip=rear_grip, rear_stiffness=rear_stiffness, stiff_upper=stiff_upper,
                       workers=1, starts=[s], step=step)
    r = fits[0]
    r.update(layout=spec["layout"], lower=spec["lower"], upper=spec["upper"], seconds=time.monotonic() - t,
             grid_index=start if isinstance(start, int) else None, turns=len(sample))
    return r


def t_eval(k, xs, step, which):
    return h.evaluate(ROT[k][which], xs, c.A, formula=ROT[k]["formula"] if which == "check" else None, perturb=True, step=step)


FUNCS = dict(std=t_std, ref=t_fit, g=t_fit, iii=t_fit, p=t_fit, pf=t_fit, rep=t_fit, eval=t_eval)
pending, running, done, not_run = [], {}, {}, []
counter = [0]
aborted = [False]


def name_of(key):
    return "_".join(str(x) for x in key).replace(".", "p")


def add(priority, key, *args):
    if key in done or any(p[2] == key for p in pending) or key in running.values():
        return
    path = RAW / (name_of(key) + ".pkl")
    if path.exists():
        done[key] = pickle.loads(path.read_bytes())
        log("cached", key)
        on_done(key)
        return
    counter[0] += 1
    pending.append((priority, counter[0], key, args))


def best(results):
    return min(results, key=lambda r: r["cost"])


def both(prefix):
    got = [done.get(prefix + (s,)) for s in ("s1", "s2")]
    return None if any(g is None for g in got) else got


def add_evals(priority, tag, k, xs, step=0.005):
    for which in ("fit", "check"):
        add(priority, ("eval", tag, k, which), k, xs, step, which)


def maybe_free(k, x):
    """(ii) with rear grip fitted at stiffness x: needs the rear-grip-2.0 point and the reference of the rotation."""
    pair, ref = both(("p", k, x)), [done.get(("ref", k, i)) for i in range(8)]
    if x not in CFREE or pair is None or any(r is None for r in ref):
        return
    top, rtop = best(pair), best(ref)
    add(5, ("pf", k, x, "s1"), k, 814, None, x, 150.0, np.r_[top["theta"][:2], 1.9, top["theta"][2:]], 0.005)
    add(5, ("pf", k, x, "s2"), k, 814, None, x, 150.0, np.delete(rtop["theta"], 3), 0.005)


def on_done(key):
    kind = key[0]
    if kind == "std":
        got = [done.get(("std", i)) for i in range(8)]
        if all(g is not None for g in got):
            top = best(got)
            log("round-1 standard control R1:", round(top["rmse"], 4), np.round(top["theta"][:4], 3), [round(g["rmse"], 4) for g in got])
    elif kind == "ref":
        k = key[1]
        got = [done.get(("ref", k, i)) for i in range(8)]
        if any(g is None for g in got):
            return
        top = best(got)
        log("reference", k, round(top["rmse"], 4), np.round(top["theta"], 3), [round(g["rmse"], 4) for g in got])
        add_evals(2.5, "ref", k, top["xs"])
        for x in CFREE:
            maybe_free(k, x)
    elif kind == "g":
        _, k, g, _ = key
        if g == 2.0:
            got = [done.get(("g", k, 2.0, i)) for i in range(8)]
            if any(x is None for x in got):
                return
            top = best(got)
            log("(i) rear grip 2.0, rotation", k, round(top["rmse"], 4), np.round(top["theta"], 3), [round(x["rmse"], 4) for x in got])
            if k == 1 and not (all(round(x["rmse"], 4) == 2.6119 for x in got) and round(top["theta"][0], 2) == 15.71):
                log("ABORT: rotation 1, rear grip 2.0, rear stiffness 35 does not reproduce 2.6119 on 8 of 8 / ratio 15.71")
                (HERE / "ABORT").write_text("control mismatch")
                aborted[0] = True
                pending.clear()
                return
            j = top["grid_index"]
            for nxt in GNEXT[2.0]:
                add(2.2, ("g", k, nxt, "s1"), k, 814, nxt, 35.0, 45.0, j, 0.005)
                add(2.2, ("g", k, nxt, "s2"), k, 814, nxt, 35.0, 45.0, top["theta"], 0.005)
            add(4, ("p", k, 35.0, "s2"), k, 814, 2.0, 35.0, 150.0, top["theta"], 0.005)
            for x in [35.0, 30.0, 45.0, 25.0, 60.0, 20.0, 90.0, 130.0]:
                add(4, ("p", k, x, "s1"), k, 814, 2.0, x, 150.0, j, 0.005)
        else:
            got = both(("g", k, g))
            if got is None:
                return
            top = best(got)
            log("(i) rear grip", g, "rotation", k, round(top["rmse"], 4), [round(x["rmse"], 4) for x in got], np.round(top["theta"], 3))
            j = done[("g", k, g, "s1")]["grid_index"]
            for nxt in GNEXT[g]:
                add(2.2, ("g", k, nxt, "s1"), k, 814, nxt, 35.0, 45.0, j, 0.005)
                add(2.2, ("g", k, nxt, "s2"), k, 814, nxt, 35.0, 45.0, top["theta"], 0.005)
        add_evals(2.5, f"g{g:g}", k, top["xs"])
    elif kind == "iii":
        _, k, seed, _ = key
        got = [done.get(("iii", k, seed, i)) for i in range(8)]
        if any(x is None for x in got):
            return
        top = best(got)
        log("(iii) rotation", k, "seed", seed, round(top["rmse"], 4), np.round(top["theta"], 3), [round(x["rmse"], 4) for x in got])
        add_evals(3.5, f"iii{seed}", k, top["xs"])
    elif kind == "p":
        _, k, x, _ = key
        got = both(("p", k, x))
        if got is None:
            return
        top = best(got)
        log("(ii) rear stiffness", x, "rotation", k, round(top["rmse"], 4), [round(v["rmse"], 4) for v in got], np.round(top["theta"], 3))
        for nxt in CNEXT[x]:
            add(4, ("p", k, nxt, "s2"), k, 814, 2.0, nxt, 150.0, top["theta"], 0.005)
        add_evals(4.5, f"p{x:g}", k, top["xs"])
        maybe_free(k, x)
        points = {v: both(("p", k, v)) for v in CS}
        if all(pair is not None for pair in points.values()):
            ranked = sorted(CS, key=lambda v: best(points[v])["cost"])[:3]
            log("(ii) rotation", k, "three lowest", ranked)
            for v in ranked:
                for s in ("s1", "s2"):
                    add(6, ("rep", k, v, s), k, 814, 2.0, v, 150.0, done[("p", k, v, s)]["start"], 0.0025)
    elif kind in ("pf", "rep"):
        _, k, x, _ = key
        got = both((kind, k, x))
        if got is None:
            return
        top = best(got)
        log(kind, "rear stiffness", x, "rotation", k, round(top["rmse"], 4), [round(v["rmse"], 4) for v in got], np.round(top["theta"], 3))
        add_evals(5.5 if kind == "pf" else 6.5, f"{kind}{x:g}", k, top["xs"], 0.005 if kind == "pf" else 0.0025)


def main():
    log("data ready;", {k: (len(v["fit"]), len(v["check"]), {s: len(d) for s, d in v["draws"].items()}) for k, v in ROT.items()})
    for i in range(8):
        add(0, ("std", i), i)
    for k in (1, 2, 3):
        for i in range(8):
            add(1 if k == 1 else 2, ("g", k, 2.0, i), k, 814, 2.0, 35.0, 45.0, i, 0.005)
            add(1 + 0.01 * k, ("ref", k, i), k, 814, None, None, 45.0, i, 0.005)
        for seed in SEEDS:
            for i in range(8):
                add(3 + 0.1 * (seed - 814), ("iii", k, seed, i), k, seed, 2.0, None, 150.0, i, 0.005)
    with ProcessPoolExecutor(SLOTS, mp_context=get_context("fork")) as pool:
        while (pending or running) and not (aborted[0] and not running):
            pending.sort(key=lambda p: p[:2])
            while pending and len(running) < SLOTS:
                _, _, key, args = pending.pop(0)
                if key[0] != "eval" and time.monotonic() - T0 > CUT:
                    not_run.append(key)
                    log("NOT RUN (time limit)", key)
                    continue
                running[pool.submit(FUNCS[key[0]], *args)] = key
            if not running:
                continue
            finished, _ = wait(list(running), return_when=FIRST_COMPLETED)
            for future in finished:
                key = running.pop(future)
                result = future.result()
                done[key] = result
                (RAW / (name_of(key) + ".pkl")).write_bytes(pickle.dumps(result))
                if isinstance(result, dict):
                    row = dict(key=name_of(key), rmse=result["rmse"], nfev=result["nfev"], status=result["status"],
                               seconds=round(result["seconds"], 1), theta=json.dumps([round(float(v), 6) for v in result["theta"]]),
                               start=json.dumps([round(float(v), 6) for v in result["start"]]), layout=result.get("layout"))
                    with open(HERE / "fits.jsonl", "a") as out:
                        out.write(json.dumps(row) + "\n")
                    log("done", key, round(result["rmse"], 4), "nfev", result["nfev"], "status", result["status"], f"{result['seconds']:.0f}s")
                else:
                    log("done", key, len(result), "rows")
                on_done(key)
    (HERE / "not_run.json").write_text(json.dumps([list(map(str, k)) for k in not_run]))
    log("ABORTED" if aborted[0] else "ALL DONE", "not run:", len(not_run))


if __name__ == "__main__":
    main()
