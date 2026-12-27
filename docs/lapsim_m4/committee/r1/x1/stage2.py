"""X1 stage 2: standard fits and rear-grip profiles, arms (a) control and (b) brake force split by axle load, per rotation.

Run from the m4-x1 worktree: uv run --no-sync python <this file> [minutes before no new fit is started, default 45]
Each finished task is saved as a pickle in stage2/ (a rerun skips what is there); progress goes to stage2_log.txt.
"""
import os
import pickle
import sys
import time
from multiprocessing import get_context
from pathlib import Path

import numpy as np

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

OUT = Path(__file__).parent / "stage2"
WORKERS = 6
ARMS = {"a": h.options(), "b": h.options(split=True)}
REARS = [1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4.0, 8.0]
PREVIOUS = {1.8: 2.0, 1.6: 1.8, 1.4: 1.6, 1.2: 1.4, 2.5: 2.0, 4.0: 2.5, 8.0: 4.0}  # walking outward from 2.0
ORDER = {2.0: 0, 1.8: 1, 2.5: 1, 1.6: 2, 4.0: 2, 1.4: 3, 8.0: 3, 1.2: 4}

DF = h.dev()
FIT, CHECK, SAMPLE, NAMES = {}, {}, {}, {}
for k in (1, 2, 3):
    FIT[k], CHECK[k] = h.rotation(DF, k)
    SAMPLE[k] = h.draw(FIT[k], 20, 814)
    NAMES[k] = h.periods(SAMPLE[k])


def timed(function):
    def wrapped(*args):
        started = time.monotonic()
        result = function(*args)
        if isinstance(result, dict):
            result["seconds"] = time.monotonic() - started
        return result
    wrapped.__name__ = function.__name__
    return wrapped


def task_formula(k):
    return {"params": h.formula_fit(FIT[k])}


def task_std(k, arm, i):
    start = h.stable_starts(len(NAMES[k]))[i]
    started = time.monotonic()
    result = h.fit(SAMPLE[k], ARMS[arm], starts=[start], workers=1)[0]
    result["seconds"] = time.monotonic() - started
    return result


def task_prof(k, arm, rear, start9):
    names, opt = NAMES[k], ARMS[arm]
    lower = [3.0, 0.0, 3.0] + [0.6, 3.0] * len(names)
    upper = [30.0, 0.3, 45.0] + [2.0, 45.0] * len(names)
    start = np.clip(np.asarray(start9, dtype=float), lower, upper)
    started = time.monotonic()
    result = h.fit(SAMPLE[k], opt, starts=[start], lower=lower, upper=upper, workers=1,
                   expand=lambda theta: (h.expand_standard(np.insert(theta, 2, rear), names), opt))[0]
    result["seconds"] = time.monotonic() - started
    result["theta10"] = np.insert(result["theta"], 2, rear)
    return result


def task_eval(k, arm, theta10, formula):
    xs = h.expand_standard(np.asarray(theta10, dtype=float), NAMES[k])
    started = time.monotonic()
    fit_table = h.evaluate(FIT[k], xs, ARMS[arm], formula=formula)
    check_table = h.evaluate(CHECK[k], xs, ARMS[arm], formula=formula)
    return {"theta10": np.asarray(theta10), "fit": fit_table, "check": check_table, "seconds": time.monotonic() - started}


def name_of(key):
    return "_".join(str(part) for part in key) + ".pkl"


def best(results):
    return min(results, key=lambda r: r["cost"])


def plan():
    """key -> (priority, dependencies, is a fit, function, argument builder from finished results)."""
    tasks = {}
    for k in (1, 2, 3):
        tasks[("formula", k)] = ((k, 0, 0), [], False, task_formula, lambda done, k=k: (k,))
        for arm in ARMS:
            std = [("std", k, arm, i) for i in range(8)]
            for i in range(8):
                tasks[std[i]] = ((k, 0, i), [], True, task_std, lambda done, k=k, arm=arm, i=i: (k, arm, i))
            tasks[("evalstd", k, arm)] = (
                (k, 8, 0), std + [("formula", k)], False, task_eval,
                lambda done, k=k, arm=arm, std=std: (k, arm, best([done[s] for s in std])["theta"], done[("formula", k)]["params"]),
            )
            for rear in REARS:
                pair = [("prof", k, arm, rear, s) for s in (0, 1)]
                tasks[pair[0]] = (
                    (k, 1 + ORDER[rear], 0), std, True, task_prof,
                    lambda done, k=k, arm=arm, rear=rear, std=std: (k, arm, rear, np.delete(best([done[s] for s in std])["start"], 2)),
                )
                if rear == 2.0:
                    deps = std
                    build = lambda done, k=k, arm=arm, rear=rear, std=std: (k, arm, rear, np.delete(best([done[s] for s in std])["theta"], 2))  # noqa: E731
                else:
                    deps = [("prof", k, arm, PREVIOUS[rear], s) for s in (0, 1)]
                    build = lambda done, k=k, arm=arm, rear=rear, deps=deps: (k, arm, rear, best([done[d] for d in deps])["theta"])  # noqa: E731
                tasks[pair[1]] = ((k, 1 + ORDER[rear], 1), deps, True, task_prof, build)
                tasks[("evalprof", k, arm, rear)] = (
                    (k, 9, ORDER[rear]), pair, False, task_eval,
                    lambda done, k=k, arm=arm, pair=pair: (k, arm, best([done[p] for p in pair])["theta10"], None),
                )
    return tasks


if __name__ == "__main__":
    minutes = float(sys.argv[1]) if len(sys.argv) > 1 else 45.0
    OUT.mkdir(exist_ok=True)
    began = time.monotonic()
    log = open(OUT.parent / "stage2_log.txt", "a")

    def say(*args):
        print(f"{time.monotonic() - began:7.0f} s", *args, flush=True)
        print(f"{time.monotonic() - began:7.0f} s", *args, file=log, flush=True)

    tasks = plan()
    done, failed, running = {}, set(), {}
    for key in tasks:
        path = OUT / name_of(key)
        if path.exists():
            done[key] = pickle.loads(path.read_bytes())
    say("start", len(tasks), "tasks,", len(done), "already done; no new fit after", minutes, "minutes")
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
                    note = f"rmse {result['rmse']:.4f} nfev {result['nfev']} status {result['status']}" if "rmse" in result else ""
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
