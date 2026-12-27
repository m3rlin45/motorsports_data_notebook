"""Z3 driver: controls, then V1, V2, V3 of the slate on rotations 1 to 3.

Run from the m4-x4 worktree:  uv run --no-sync python <this file> [--eval-only]
One job per (fit, start), 8 processes; each job is c.fit(sample, c.A, loss="score", ..., starts=[one start], workers=1), the same
computation per start as c.fit(..., workers=8). Results go to fits.jsonl as they finish; when the 8 starts of a fit are in, its
selected start (lowest objective) is evaluated on the rotation's whole fit frame and check frame (eval/<fit>.pkl).
No new (variant, seed) group is started after DEADLINE seconds.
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
OUT = COMMITTEE / "r2" / "z3"
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402

WORKERS = 8
DEADLINE = 40 * 60
T0 = time.monotonic()
VARIANTS = {
    "V1": (dict(rear_grip=2.0, rear_stiffness=35.0), [814, 815, 816, 817, 818]),
    "V2": (dict(rear_grip=2.0, stiff_upper=150.0), [814, 815, 816]),
    "V3": (dict(rear_stiffness=35.0), [814, 815, 816]),
}
ROTATIONS = (1, 2, 3)


def log(*parts):
    print(f"[{time.monotonic() - T0:7.0f} s] " + " ".join(str(p) for p in parts), flush=True)


df = h.dev()
FIT, CHECK, FORMULA, DRAWS = {}, {}, {}, {}
for k in ROTATIONS:
    FIT[k], CHECK[k] = h.rotation(df, k)
    FORMULA[k] = h.formula_fit(FIT[k])
    DRAWS[("control", k, 814)] = h.draw(FIT[k], 20, 814)
    for seed in VARIANTS["V1"][1]:
        DRAWS[("A", k, seed)] = h.draw(FIT[k], 40, seed)

# fit id "variant/rK/seed" -> (variant, rotation, seed), in run order: variant, then seed, then rotation
SPEC = {f"control/r{k}/814": ("control", k, 814) for k in ROTATIONS}
for variant, (_, seeds) in VARIANTS.items():
    for seed in seeds:
        for k in ROTATIONS:
            SPEC[f"{variant}/r{k}/{seed}"] = (variant, k, seed)


def record(fid, index, r, seconds, values, xs):
    return dict(fit=fid, start=index, theta=[float(x) for x in r["theta"]], values=values,
                xs={p: [float(v) for v in x] for p, x in xs.items()}, rmse=float(r["rmse"]), cost=float(r["cost"]),
                nfev=int(r["nfev"]), njev=int(r["njev"]), status=int(r["status"]), optimality=float(r["optimality"]),
                start_theta=[float(x) for x in r["start"]], seconds=seconds)


def control_record(fid, index, r, seconds, names):
    layout = ["ratio", "delay", "rear_grip", "rear_stiffness"] + [f"front_{kind}_{n[-1]}" for n in names for kind in ("grip", "stiffness")]
    values = dict(zip(layout, (float(v) for v in r["theta"])))
    return record(fid, index, r, seconds, values, h.expand_standard(r["theta"], names))


def fit_job(fid, index):
    variant, k, seed = SPEC[fid]
    started = time.monotonic()
    if variant == "control":
        sample = DRAWS[("control", k, seed)]
        names = h.periods(sample)
        r = h.fit(sample, h.SHIPPED, starts=[h.stable_starts(len(names))[index]], workers=1)[0]
        return control_record(fid, index, r, time.monotonic() - started, names)
    sample = DRAWS[("A", k, seed)]
    kw = VARIANTS[variant][0]
    spec = c.pinned(h.periods(sample), c.A, **kw)
    fits, _ = c.fit(sample, c.A, loss="score", starts=[spec["starts"][index]], workers=1, **kw)
    r = fits[0]
    return record(fid, index, r, time.monotonic() - started, r["values"], r["xs"])


def eval_job(fid, xs):
    variant, k, seed = SPEC[fid]
    started = time.monotonic()
    opt = h.SHIPPED if variant == "control" else c.A
    xs = {p: np.asarray(x, dtype=float) for p, x in xs.items()}
    check = h.evaluate(CHECK[k], xs, opt, formula=FORMULA[k])
    train = h.evaluate(FIT[k], xs, opt, formula=FORMULA[k])
    with open(OUT / "eval" / (fid.replace("/", "_") + ".pkl"), "wb") as f:
        pickle.dump(dict(fit=fid, xs={p: list(x) for p, x in xs.items()}, check=check, train=train), f)
    return fid, time.monotonic() - started


def main():
    eval_only = "--eval-only" in sys.argv
    (OUT / "eval").mkdir(parents=True, exist_ok=True)
    for k in ROTATIONS:
        log("rotation", k, "fit frame", len(FIT[k]), "turns", FIT[k].date.nunique(), "dates; check frame", len(CHECK[k]), "turns",
            CHECK[k].date.nunique(), "dates; periods", h.periods(FIT[k]))
    draws = {f"{a}/r{k}/{seed}": dict(window_id=[str(w) for w in frame.window_id], date=[str(d) for d in frame.date],
                                      kind=list(frame.kind), period=list(frame.period))
             for (a, k, seed), frame in DRAWS.items()}
    (OUT / "draws.json").write_text(json.dumps(draws))
    for key, d in draws.items():
        log("draw", key, "turns", len(d["window_id"]), "dates", len(set(d["date"])), "periods", sorted(set(d["period"])))

    results = defaultdict(list)
    fits_path = OUT / "fits.jsonl"
    if eval_only:
        for line in fits_path.read_text().splitlines():
            r = json.loads(line)
            results[r["fit"]].append(r)
        pending = deque(("eval", fid, min(rs, key=lambda r: r["cost"])["xs"]) for fid, rs in results.items() if len(rs) == 8)
    else:
        pending = deque()
        with open(fits_path, "a") as f:
            # Gate (a): round 1's standard control on rotation 1, as the slate writes it.
            started = time.monotonic()
            sample = DRAWS[("control", 1, 814)]
            names = h.periods(sample)
            control = h.fit(sample, h.SHIPPED, workers=WORKERS)
            seconds = time.monotonic() - started
            for r in control:
                index = next(i for i, s in enumerate(h.stable_starts(len(names))) if np.array_equal(s, r["start"]))
                row = control_record("control/r1/814", index, r, seconds, names)
                results["control/r1/814"].append(row)
                f.write(json.dumps(row) + "\n")
            best = control[0]
            ok = round(best["rmse"], 3) == 3.335 and round(best["theta"][2], 3) == 2.0 and round(best["theta"][3], 3) == 45.0
            log(f"control r1: {seconds:.0f} s; reproduces 3.335 / 2.000 / 45.000:", ok, [round(r["rmse"], 4) for r in control])
            if not ok:
                log("GATE FAILED (control); nothing else is run")
                return
            # Gate (b): candidate.py's reference, V1 on rotation 1, seed 814.
            started = time.monotonic()
            fits, spec = c.fit(DRAWS[("A", 1, 814)], c.A, loss="score", workers=WORKERS, **VARIANTS["V1"][0])
            seconds = time.monotonic() - started
            for r in fits:
                index = next(i for i, s in enumerate(spec["starts"]) if np.array_equal(s, r["start"]))
                row = record("V1/r1/814", index, r, seconds, r["values"], r["xs"])
                results["V1/r1/814"].append(row)
                f.write(json.dumps(row) + "\n")
            ok = all(round(r["rmse"], 4) == 2.6119 for r in fits) and round(fits[0]["values"]["ratio"], 2) == 15.71
            log(f"V1 r1 814: {seconds:.0f} s; reproduces 2.6119 on 8 of 8 and ratio 15.71:", ok, [round(r["rmse"], 4) for r in fits],
                round(fits[0]["values"]["ratio"], 3))
            if not ok:
                log("GATE FAILED (candidate reference); nothing else is run")
                return
        pending.append(("eval", "control/r1/814", results["control/r1/814"][0]["xs"]))
        pending.append(("eval", "V1/r1/814", results["V1/r1/814"][0]["xs"]))
        for fid in SPEC:
            if fid not in results:
                pending.extend(("fit", fid, i) for i in range(8))

    begun, skipped, inflight = {("control", 814), ("V1", 814)}, [], {}
    with ProcessPoolExecutor(WORKERS, mp_context=get_context("fork")) as pool, open(fits_path, "a") as f:
        while pending or inflight:
            while pending and len(inflight) < WORKERS:
                job = pending.popleft()
                if job[0] == "fit":
                    fid = job[1]
                    group = (SPEC[fid][0], SPEC[fid][2])
                    if group not in begun and time.monotonic() - T0 > DEADLINE:
                        if fid not in skipped:
                            skipped.append(fid)
                            log("NOT RUN (deadline):", fid)
                        continue
                    if group not in begun:
                        begun.add(group)
                        log("begin group", group)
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
                    log("fit", out["fit"], "start", out["start"], f"obj {out['rmse']:.4f} nfev {out['nfev']} status {out['status']}",
                        f"{out['seconds']:.0f} s", {k: round(v, 3) for k, v in list(out["values"].items())[:4]})
                    if len(results[out["fit"]]) == 8:
                        best = min(results[out["fit"]], key=lambda r: r["cost"])
                        pending.appendleft(("eval", out["fit"], best["xs"]))
                else:
                    log("evaluated", out[0], f"{out[1]:.0f} s")
    (OUT / "not_run.json").write_text(json.dumps(skipped))
    log("DONE; not run:", skipped)


if __name__ == "__main__":
    main()
