"""X4 driver: control, then the draw / budget / loss grid of the slate, rotation 1 only.

Run from the m4-x4 worktree:  uv run --no-sync python <this file> [--eval-only]
One job per (fit, start), 8 processes. Each job calls h.fit(sample, starts=[one start], workers=1), which is the same
computation per start as h.fit(sample, workers=8). Results are appended to fits.jsonl as they finish; when the 8 starts of a
fit are in, its selected start (lowest cost) is evaluated on every draw, on the check frame and on the whole fit frame
(eval/<fit>.pkl). No new fit is started after DEADLINE seconds.
"""

import json
import pickle
import sys
import time
import traceback
from collections import defaultdict, deque
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, wait
from multiprocessing import get_context
from pathlib import Path

import numpy as np

COMMITTEE = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
OUT = COMMITTEE / "r1" / "x4"
sys.path.insert(0, str(COMMITTEE / "data"))
import harness as h  # noqa: E402

SEEDS = [814, 815, 816, 817, 818]
WORKERS = 8
DEADLINE = 45 * 60
T0 = time.monotonic()


def log(*parts):
    line = f"[{time.monotonic() - T0:7.0f} s] " + " ".join(str(p) for p in parts)
    print(line, flush=True)


df = h.dev()
fit_df, check_df = h.rotation(df, 1)
NAMES = h.periods(fit_df)
STARTS = h.stable_starts(len(NAMES))
DRAWS = {("240", 814): h.draw(fit_df, 20, 814), ("ship", 814): h.draw_shipped(fit_df, 814)}
for seed in SEEDS:
    DRAWS[("96", seed)] = h.draw(fit_df, 8, seed)
    DRAWS[("480", seed)] = h.draw(fit_df, 40, seed)
FORMULA = h.formula_fit(fit_df)

# fit id -> (size key, seed, max_nfev, loss), in run order
SPEC = {"control/814": ("240", 814, 100, "pooled")}
for seed in SEEDS:
    SPEC[f"P96-200/{seed}"] = ("96", seed, 200, "pooled")
SPEC["ship-200/814"] = ("ship", 814, 200, "pooled")
for seed in SEEDS:
    SPEC[f"P480-200/{seed}"] = ("480", seed, 200, "pooled")
for seed in SEEDS:
    SPEC[f"P96-36/{seed}"] = ("96", seed, 36, "pooled")
SPEC["ship-36/814"] = ("ship", 814, 36, "pooled")
for seed in SEEDS:
    SPEC[f"P480-36/{seed}"] = ("480", seed, 36, "pooled")
for seed in SEEDS:
    SPEC[f"S480-200/{seed}"] = ("480", seed, 200, "score")


def score_labels(sample):
    """(date, kind) labels and weights 1 / (dates in the sample having that kind)."""
    labels = list(zip(sample.date, sample.kind))
    dates = sample.groupby("kind").date.nunique()
    return labels, {label: 1.0 / dates[label[1]] for label in set(labels)}


def record(fid, index, r, seconds):
    return dict(fit=fid, start=index, theta=[float(x) for x in r["theta"]], rmse=r["rmse"], cost=r["cost"], nfev=int(r["nfev"]),
                njev=int(r["njev"]), status=int(r["status"]), optimality=r["optimality"], start_theta=[float(x) for x in r["start"]],
                seconds=seconds)


def fit_job(fid, index):
    size, seed, nfev, loss = SPEC[fid]
    sample = DRAWS[(size, seed)]
    extra = {}
    if loss == "score":
        extra["labels"], extra["weights"] = score_labels(sample)
    started = time.monotonic()
    r = h.fit(sample, h.SHIPPED, starts=[STARTS[index]], max_nfev=nfev, workers=1, **extra)[0]
    return record(fid, index, r, time.monotonic() - started)


def losses(sample, xs):
    """Pooled RMSE and the score-matched objective of parameters xs on a sample, and whether every output was finite."""
    errors, finite = [], True
    for case in h.prepare(sample):
        out = h.run(case, xs[case.period])
        finite = finite and bool(np.isfinite(out).all())
        errors.append(h.yaw_error(case, out))
    pooled = float(np.sqrt(np.mean(np.concatenate(errors) ** 2)))
    labels, weights = score_labels(sample)
    groups = defaultdict(list)
    for label, e in zip(labels, errors):
        groups[label].append(e)
    score = sum(weights[g] * float(np.sqrt(np.mean(np.concatenate(es) ** 2))) for g, es in groups.items()) / sum(weights.values())
    return dict(pooled=pooled, score=float(score), finite=finite, turns=len(sample))


def eval_job(fid, theta):
    started = time.monotonic()
    xs = h.expand_standard(np.asarray(theta, dtype=float), NAMES)
    cross = {f"{size}/{seed}": losses(frame, xs) for (size, seed), frame in DRAWS.items()}
    check = h.evaluate(check_df, xs, h.SHIPPED, formula=FORMULA)
    train = h.evaluate(fit_df, xs, h.SHIPPED, formula=FORMULA)
    path = OUT / "eval" / (fid.replace("/", "_") + ".pkl")
    with open(path, "wb") as f:
        pickle.dump(dict(fit=fid, theta=list(theta), cross=cross, check=check, train=train), f)
    return fid, time.monotonic() - started


def main():
    eval_only = "--eval-only" in sys.argv
    (OUT / "eval").mkdir(parents=True, exist_ok=True)
    log("fit frame", len(fit_df), "turns", fit_df.date.nunique(), "dates; check frame", len(check_df), "turns",
        check_df.date.nunique(), "dates; periods", NAMES, "; window_id unique", bool(fit_df.window_id.is_unique))
    log("fit-frame cells", fit_df.groupby(["period", "kind"]).size().to_dict())
    log("fit-frame dates per cell", fit_df.groupby(["period", "kind"]).date.nunique().to_dict())
    draws = {f"{size}/{seed}": dict(window_id=[str(w) for w in frame.window_id], date=[str(d) for d in frame.date],
                                    kind=list(frame.kind), period=list(frame.period))
             for (size, seed), frame in DRAWS.items()}
    (OUT / "draws.json").write_text(json.dumps(draws))
    for key, d in draws.items():
        log("draw", key, "turns", len(d["window_id"]), "dates", len(set(d["date"])))

    results = defaultdict(list)
    fits_path = OUT / "fits.jsonl"
    if eval_only:
        for line in fits_path.read_text().splitlines():
            r = json.loads(line)
            results[r["fit"]].append(r)
        pending = deque(("eval", fid, min(rs, key=lambda r: r["cost"])["theta"]) for fid, rs in results.items() if len(rs) == 8)
    else:
        # Control first, exactly as the slate writes it, in this process with the harness's own pool.
        started = time.monotonic()
        control = h.fit(DRAWS[("240", 814)], h.SHIPPED, workers=WORKERS)
        seconds = time.monotonic() - started
        log(f"control: {seconds:.0f} s")
        with open(fits_path, "a") as f:
            for r in control:
                index = next(i for i, s in enumerate(STARTS) if np.array_equal(s, r["start"]))
                row = record("control/814", index, r, seconds)
                results["control/814"].append(row)
                f.write(json.dumps(row) + "\n")
                log("control start", index, round(r["rmse"], 4), r["nfev"], r["status"], np.round(r["theta"], 3).tolist())
        best = control[0]
        ok = round(best["rmse"], 3) == 3.335 and round(best["theta"][2], 3) == 2.0 and round(best["theta"][3], 3) == 45.0
        log("control reproduces 3.335 / 2.000 / 45.000:", ok, "; all 8 starts at 3.335:",
            all(round(r["rmse"], 3) == 3.335 for r in control))
        if not ok:
            log("CONTROL FAILED; nothing else is run")
            return
        pending = deque([("eval", "control/814", [float(x) for x in best["theta"]])])
        for fid in SPEC:
            if fid != "control/814":
                pending.extend(("fit", fid, i) for i in range(len(STARTS)))

    begun, skipped, inflight = set(), [], {}
    with ProcessPoolExecutor(WORKERS, mp_context=get_context("fork")) as pool, open(fits_path, "a") as f:
        while pending or inflight:
            while pending and len(inflight) < WORKERS:
                job = pending.popleft()
                if job[0] == "fit":
                    fid = job[1]
                    if fid not in begun and time.monotonic() - T0 > DEADLINE:
                        if fid not in skipped:
                            skipped.append(fid)
                            log("NOT RUN (deadline):", fid)
                        continue
                    if fid not in begun:
                        begun.add(fid)
                        log("begin", fid)
                    inflight[pool.submit(fit_job, fid, job[2])] = job
                else:
                    inflight[pool.submit(eval_job, job[1], job[2])] = job
            if not inflight:
                break
            done, _ = wait(inflight, return_when=FIRST_COMPLETED)
            for future in done:
                job = inflight.pop(future)
                try:
                    out = future.result()
                except Exception:
                    log("ERROR in", job[:2], traceback.format_exc())
                    continue
                if job[0] == "fit":
                    f.write(json.dumps(out) + "\n")
                    f.flush()
                    results[out["fit"]].append(out)
                    log("fit", out["fit"], "start", out["start"], f"rmse {out['rmse']:.4f} nfev {out['nfev']} status {out['status']}",
                        f"{out['seconds']:.0f} s", np.round(out["theta"][:4], 3).tolist())
                    if len(results[out["fit"]]) == len(STARTS):
                        best = min(results[out["fit"]], key=lambda r: r["cost"])
                        pending.appendleft(("eval", out["fit"], best["theta"]))
                else:
                    log("evaluated", out[0], f"{out[1]:.0f} s")
    (OUT / "not_run.json").write_text(json.dumps(skipped))
    log("DONE; not run:", skipped)


if __name__ == "__main__":
    main()
