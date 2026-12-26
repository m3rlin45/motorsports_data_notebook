"""Y3 step 1: re-simulate V1's saved fits (no fit). Usage: s01_sim.py SEED [--debug] [--perturb]
Writes sim/<seed>_r<k>_<part>[_<name>].pkl. --debug: only the 200 debug turns of rotation 1's fit frame (sim/debug.pkl)."""
import sys
from multiprocessing import get_context

import numpy as np
import pandas as pd

import y3lib as L

PERTURB = {"ratio_0.9": (0, 0.9), "ratio_1.1": (0, 1.1), "front_grip_0.9": (4, 0.9), "front_grip_1.1": (4, 1.1)}


def debug_ids():
    """At most 200 turns of rotation 1's fit frame, chosen once (seed 814): 80 flagged, 60 unflagged direction changes,
    60 other unflagged turns."""
    path = L.HERE / "debug_ids.txt"
    if path.exists():
        return path.read_text().split("\n")
    fit, _ = L.h.rotation(L.h.dev(), 1)
    w = L.merit.windows().set_index("window_id").loc[fit.window_id]
    rng = np.random.default_rng(814)
    flagged = w.index[w.group == "sliding"].to_numpy()
    dc = w.index[(w.group == "gripping") & (w.kind == "direction change")].to_numpy()
    rest = w.index[(w.group == "gripping") & (w.kind != "direction change")].to_numpy()
    ids = list(rng.choice(flagged, 80, replace=False)) + list(rng.choice(dc, 60, replace=False)) + list(rng.choice(rest, 60, replace=False))
    path.write_text("\n".join(ids))
    return ids


def job(args):
    seed, k, part, name = args
    fit, check = L.h.rotation(L.h.dev(), k)
    frame = fit if part == "fit" else check
    debug = name is not None and name.startswith("debug")
    if debug:
        frame = frame[frame.window_id.isin(debug_ids())].reset_index(drop=True)
        name = name[6:] or None
    extra = L.merit.extra()
    sim = L.simulate(frame, L.v1_fit(k, seed)["xs"], extra, PERTURB.get(name))
    tag = ("debug" + (f"_{name}" if name else "")) if debug else f"{seed}_r{k}_{part}" + (f"_{name}" if name else "")
    L.save(sim, L.HERE / "sim" / f"{tag}.pkl")
    return tag, len(sim["meta"]), int(sim["meta"].extreme.sum()), int(sim["meta"].nonfinite.sum())


if __name__ == "__main__":
    seed = int(sys.argv[1])
    if "--debug" in sys.argv:
        for name in [""] + list(PERTURB):
            print(job((seed, 1, "fit", "debug_" + name)))
        sys.exit()
    jobs = [(seed, k, part, None) for k in (1, 2, 3) for part in ("fit", "check")]
    if "--perturb" in sys.argv:
        jobs = [(seed, k, "check", name) for k in (1, 2, 3) for name in PERTURB]
    with get_context("spawn").Pool(4) as pool:
        for result in pool.imap_unordered(job, jobs):
            print(result, flush=True)
