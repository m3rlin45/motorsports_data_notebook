"""X5 driver: controls, delay scans, two-delay fits, rear-stiffness profile (5 ms), 2.5 ms repeats, evaluation tables.

One scheduler with 4 single-process slots. Every fit task is one start run through h.fit(..., starts=[start], workers=1), which
gives the same result as that start inside h.fit(..., workers=N). Results are pickled under raw/ as they finish (restartable).
Run from the m4-x5 worktree: uv run --no-sync python <this file>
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
import harness as h  # noqa: E402
import numpy as np  # noqa: E402
import pandas as pd  # noqa: E402

RAW = HERE / "raw"
RAW.mkdir(exist_ok=True)
SLOTS = 4
CS = [30.0, 45.0, 60.0, 90.0, 130.0, 200.0, 250.0]
NEXT = {45.0: [60.0, 30.0], 60.0: [90.0], 90.0: [130.0], 130.0: [200.0], 200.0: [250.0], 30.0: [], 250.0: []}
DELAYS = [round(0.02 * i, 2) for i in range(1, 11)]
T0 = time.monotonic()

df = h.dev()
ROT = {}
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    sample = h.draw(fit_df, 20, 814)
    names = h.periods(sample)
    assert names == h.periods(fit_df) == h.periods(check_df) and len(names) == 3
    inst = fit_df.groupby("period").installation.first()
    order = sorted(set(inst), key=str)
    assert len(order) == 2 and list(inst.map(order.index)) == [0, 1, 1], inst  # A alone; B and C together
    ROT[k] = dict(fit=fit_df, check=check_df, draw=sample, names=names, delay_index=[1 + order.index(inst[p]) for p in names],
                  formula=h.formula_fit(fit_df))
STABLE = h.stable_starts(3)
LOW2, UP2 = [3.0, 0.0, 0.0, 0.6, 3.0] + [0.6, 3.0] * 3, [30.0, 0.3, 0.3, 2.0, 45.0] + [2.0, 45.0] * 3
LOWP, UPP = [3.0, 0.0, 0.6] + [0.6, 3.0] * 3, [30.0, 0.3, 2.0] + [2.0, 150.0] * 3


def log(*a):
    print(f"[{time.monotonic() - T0:7.0f}s]", *a, flush=True)


def expand_two(k):
    names, index = ROT[k]["names"], ROT[k]["delay_index"]
    return lambda theta: ({p: np.r_[theta[0], theta[index[i]], theta[3:5], theta[5 + 2 * i:7 + 2 * i]] for i, p in enumerate(names)}, h.SHIPPED)


def expand_prof(k, c):
    names = ROT[k]["names"]
    return lambda theta: ({p: np.r_[theta[:3], c, theta[3 + 2 * i:5 + 2 * i]] for i, p in enumerate(names)}, h.SHIPPED)


def timed(f):
    def g(*a):
        t = time.monotonic()
        out = f(*a)
        if isinstance(out, dict):
            out["seconds"] = time.monotonic() - t
        return out
    g.__name__ = f.__name__
    return g


def t_control(k, i):
    t = time.monotonic()
    r = h.fit(ROT[k]["draw"], h.SHIPPED, starts=[STABLE[i]], workers=1)[0]
    r["seconds"] = time.monotonic() - t
    return r


def t_two(k, i):
    t = time.monotonic()
    s = STABLE[i]
    start = np.r_[s[0], s[1], s[1], s[2:]]
    r = h.fit(ROT[k]["draw"], h.SHIPPED, starts=[start], expand=expand_two(k), lower=LOW2, upper=UP2, workers=1)[0]
    r["seconds"] = time.monotonic() - t
    return r


def t_prof(k, c, start, step):
    t = time.monotonic()
    start = np.clip(np.asarray(start, dtype=float), LOWP, UPP)
    r = h.fit(ROT[k]["draw"], h.SHIPPED, starts=[start], expand=expand_prof(k, c), lower=LOWP, upper=UPP, step=step, workers=1)[0]
    r["seconds"] = time.monotonic() - t
    return r


def t_scan(k, theta):
    xs = h.expand_standard(theta, ROT[k]["names"])
    parts = []
    for d in DELAYS:
        moved = {p: np.r_[x[0], d, x[2:]] for p, x in xs.items()}
        table = h.evaluate(ROT[k]["fit"], moved, h.SHIPPED, perturb=False)
        parts.append(table[["window_id", "date", "kind", "period", "samples", "sse", "extreme", "nonfinite"]].assign(delay=d))
    return pd.concat(parts, ignore_index=True)


def t_eval(k, xs, step, which):
    frame = ROT[k][which]
    return h.evaluate(frame, xs, h.SHIPPED, formula=ROT[k]["formula"] if which == "check" else None, perturb=True, step=step)


FUNCS = dict(control=t_control, two=t_two, prof=t_prof, rep=t_prof, scan=t_scan, eval=t_eval)
PRIORITY = dict(control=0, scan=1, two=2, prof=3, rep=4, eval=6)
pending, running, done = [], {}, {}
counter = [0]
aborted = [False]


def name_of(key):
    return "_".join(str(x) for x in key).replace(".", "p")


def add(key, *args):
    """key[0] selects the function; args are its arguments."""
    if key in done or any(p[2] == key for p in pending) or key in running.values():
        return
    path = RAW / (name_of(key) + ".pkl")
    if path.exists():
        done[key] = pickle.loads(path.read_bytes())
        log("cached", key)
        on_done(key)
        return
    counter[0] += 1
    pending.append((PRIORITY[key[0]], counter[0], key, args))


def best(results):
    return min(results, key=lambda r: r["cost"])


def xs_of(key_kind, k, theta, c=None):
    if key_kind == "control":
        return h.expand_standard(theta, ROT[k]["names"])
    if key_kind == "two":
        return expand_two(k)(theta)[0]
    return expand_prof(k, c)(theta)[0]


def add_evals(tag, k, xs, step):
    for which in ("fit", "check"):
        add(("eval", tag, k, which), k, xs, step, which)


def on_done(key):
    kind = key[0]
    if kind == "control":
        k = key[1]
        got = [done.get(("control", k, i)) for i in range(8)]
        if any(g is None for g in got):
            return
        top = best(got)
        log("control", k, "best", round(top["rmse"], 4), np.round(top["theta"], 3), "all", [round(g["rmse"], 4) for g in got])
        if k == 1 and not (round(top["rmse"], 3) == 3.335 and round(top["theta"][2], 3) == 2.0 and round(top["theta"][3], 3) == 45.0):
            log("ABORT: rotation 1 control does not reproduce 3.335 / 2.000 / 45.000")
            (HERE / "ABORT").write_text("control mismatch")
            aborted[0] = True
            pending.clear()
            return
        add(("scan", k), k, top["theta"])
        for i in range(8):
            add(("two", k, i), k, i)
        add_evals("control", k, xs_of("control", k, top["theta"]), 0.005)
        s1 = np.delete(top["start"], 3)
        for c in [45.0, 60.0, 30.0, 90.0, 130.0, 200.0, 250.0]:
            add(("prof", k, c, "s1"), k, c, s1, 0.005)
        add(("prof", k, 45.0, "s2"), k, 45.0, np.delete(top["theta"], 3), 0.005)
    elif kind == "two":
        k = key[1]
        got = [done.get(("two", k, i)) for i in range(8)]
        if any(g is None for g in got):
            return
        top = best(got)
        log("two-delay", k, "best", round(top["rmse"], 4), np.round(top["theta"], 3))
        add_evals("two", k, xs_of("two", k, top["theta"]), 0.005)
    elif kind == "prof":
        _, k, c, _ = key
        got = [done.get(("prof", k, c, s)) for s in ("s1", "s2")]
        if any(g is None for g in got):
            return
        top = best(got)
        log("profile", k, c, "loss", round(top["rmse"], 4), [round(g["rmse"], 4) for g in got], np.round(top["theta"], 3))
        for nxt in NEXT[c]:
            add(("prof", k, nxt, "s2"), k, nxt, top["theta"], 0.005)
        add_evals(f"prof{c:g}", k, xs_of("prof", k, top["theta"], c), 0.005)
        points = {x: [done.get(("prof", k, x, s)) for s in ("s1", "s2")] for x in CS}
        if all(g is not None for pair in points.values() for g in pair):
            ranked = sorted(CS, key=lambda x: best(points[x])["cost"])[:3]
            log("profile", k, "three best", ranked)
            for x in ranked:
                for s in ("s1", "s2"):
                    add(("rep", k, x, s), k, x, done[("prof", k, x, s)]["start"], 0.0025)
    elif kind == "rep":
        _, k, c, _ = key
        got = [done.get(("rep", k, c, s)) for s in ("s1", "s2")]
        if any(g is None for g in got):
            return
        top = best(got)
        log("repeat 2.5 ms", k, c, "loss", round(top["rmse"], 4), [round(g["rmse"], 4) for g in got], np.round(top["theta"], 3))
        add_evals(f"rep{c:g}", k, xs_of("prof", k, top["theta"], c), 0.0025)


def main():
    log("data ready;", {k: (len(v["fit"]), len(v["check"]), len(v["draw"])) for k, v in ROT.items()})
    for k in (1, 2, 3):
        for i in range(8):
            add(("control", k, i), k, i)
    with ProcessPoolExecutor(SLOTS, mp_context=get_context("fork")) as pool:
        while (pending or running) and not (aborted[0] and not running):
            pending.sort(key=lambda p: p[:2])
            while pending and len(running) < SLOTS:
                _, _, key, args = pending.pop(0)
                running[pool.submit(FUNCS[key[0]], *args)] = key
            finished, _ = wait(list(running), return_when=FIRST_COMPLETED)
            for future in finished:
                key = running.pop(future)
                result = future.result()
                done[key] = result
                (RAW / (name_of(key) + ".pkl")).write_bytes(pickle.dumps(result))
                if isinstance(result, dict):
                    row = dict(key=name_of(key), rmse=result["rmse"], nfev=result["nfev"], status=result["status"],
                               seconds=round(result["seconds"], 1), theta=json.dumps([round(float(x), 6) for x in result["theta"]]),
                               start=json.dumps([round(float(x), 6) for x in result["start"]]))
                    with open(HERE / "fits.jsonl", "a") as out:
                        out.write(json.dumps(row) + "\n")
                    log("done", key, round(result["rmse"], 4), "nfev", result["nfev"], "status", result["status"], f"{result['seconds']:.0f}s")
                else:
                    log("done", key, len(result), "rows")
                on_done(key)
    log("ABORTED" if aborted[0] else "ALL DONE")


if __name__ == "__main__":
    main()
