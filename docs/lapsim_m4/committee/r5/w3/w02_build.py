"""W3 step 1: recognisers and operating points on fit frames only. Usage: w02_build.py SEED [SEED ...]
Seed 814: A0, B, N0 on each rotation's fit frame and on the fit frame without each circuit. Other seeds: A0, N0, and N0 without
each circuit. A0 and B on the whole fit frame keep Y3's saved learner (r4/y3/rules/); their out-of-fold scores are rebuilt and
checked against the selection table saved there. Writes rules/<seed>_r<k>_<name>_<all|circuit>.pkl. Reads no check frame."""
import hashlib
import sys
import time
from multiprocessing import get_context

import numpy as np
import pandas as pd

import w3lib as W
from w3lib import L


def job(args):
    seed, k, name, holdout = args
    started = time.monotonic()
    lines = []
    sim = L.load(W.Y3 / "sim" / f"{seed}_r{k}_fit.pkl")
    saved = None
    if holdout is None:
        path = W.Y3 / "rules" / f"{seed}_r{k}_{name}.pkl"
        saved = L.load(path) if path.exists() else None
    else:
        sim = W.subset(sim, W.circuit_of(sim) != holdout)
    rule = W.build(sim, name, seed, model=None if saved is None else saved["model"], shape=name != "N0", log=lines.append)
    rule.update(rotation=k, holdout=holdout, kept_saved_model=saved is not None)
    if saved is not None:
        cols = ["all", "gripping", "sliding", "fire_grip", "fire_slide"]
        rule["repro"] = float(np.abs(rule["selection"][cols].to_numpy() - saved["selection"][cols].to_numpy()).max())
        rule["repro_point"] = tuple(rule["point"]) == tuple(saved["point"])
        lines.append(f"   out-of-fold selection table against Y3's saved rule: largest difference {rule['repro']:.1e}; point equal: {rule['repro_point']}")
    tag = f"{seed}_r{k}_{name}_{holdout or 'all'}"
    L.save(rule, W.HERE / "rules" / f"{tag}.pkl")
    return tag, lines, time.monotonic() - started


if __name__ == "__main__":
    seeds = [int(s) for s in sys.argv[1:]]
    jobs = []
    for seed in seeds:
        names = ["B", "A0", "N0"] if seed == 814 else ["A0", "N0"]
        for name in names:
            for holdout in [None] + W.CIRCUITS:
                if holdout is not None and seed != 814 and name != "N0":
                    continue
                jobs += [(seed, k, name, holdout) for k in (1, 2, 3)]
    jobs.sort(key=lambda j: (j[3] is not None, j[2] != "B"))
    print(len(jobs), "builds", flush=True)
    with get_context("spawn").Pool(6) as pool:
        for tag, lines, secs in pool.imap_unordered(job, jobs):
            print(f"== {tag}  [{secs:.0f} s]"); print("\n".join(lines), flush=True)
    for seed in seeds:
        with open(W.HERE / "rules" / f"{seed}.sha256", "w") as f:
            for path in sorted((W.HERE / "rules").glob(f"{seed}_*.pkl")):
                f.write(hashlib.sha256(path.read_bytes()).hexdigest() + "  " + path.name + "\n")
    print("hashed", flush=True)
