"""X2 fits: every arm and rotation, one process per start, 6 at a time. Results are checkpointed to x2/fits/*.json.

Run from the experimenter's worktree:  uv run --no-sync python <this file> gate|all [workers]
"""
import json
import sys
import time
from multiprocessing import get_context
from pathlib import Path

import numpy as np

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

HERE = Path(__file__).parent
FITS = HERE / "fits"
FITS.mkdir(exist_ok=True)
ARMS = {  # slate order
    "control": h.options(1.0, 1.0),
    "A": h.options(0.5, 0.5),
    "B": h.options(0.7, 0.9),
    "S0": h.options(0.0, 1.0),
    "C": None,  # fitted shared exponent
    "D": h.options(0.5, 0.5, split=True),
}
SAMPLES = {}


def bounds(names):
    return h.LOWER + [0.6, 3.0] * len(names), h.UPPER + [2.0, 45.0] * len(names)


def c_expand(names):
    def expand(theta):
        return h.expand_standard(theta[:-1], names), h.options(theta[-1], theta[-1])
    return expand


def starts_of(arm, names):
    base = h.stable_starts(len(names))
    if arm != "C":
        return base
    return [np.r_[s, e] for e in (0.5, 1.0) for s in base]


def job(key):
    arm, k, i = key
    path = FITS / f"{arm}_r{k}_s{i:02d}.json"
    if path.exists():
        return key, "cached"
    sample = SAMPLES[k]
    names = h.periods(sample)
    lower, upper = bounds(names)
    start = starts_of(arm, names)[i]
    began = time.monotonic()
    try:
        if arm == "C":
            f = h.fit(sample, h.SHIPPED, starts=[start], expand=c_expand(names), lower=lower + [0.0], upper=upper + [1.0], workers=1)[0]
        else:
            f = h.fit(sample, ARMS[arm], starts=[start], workers=1)[0]
        out = dict(arm=arm, rotation=k, start_index=i, theta=[float(x) for x in f["theta"]], rmse=f["rmse"], cost=f["cost"],
                   nfev=int(f["nfev"]), njev=int(f["njev"]), status=int(f["status"]), optimality=f["optimality"],
                   start=[float(x) for x in f["start"]], seconds=time.monotonic() - began, error=None)
    except Exception as error:  # a nonfinite residual raises inside least_squares: record and reject
        out = dict(arm=arm, rotation=k, start_index=i, theta=None, rmse=None, cost=None, nfev=None, njev=None, status=None,
                   optimality=None, start=[float(x) for x in start], seconds=time.monotonic() - began, error=repr(error))
    path.write_text(json.dumps(out))
    return key, f"{out['rmse']} nfev {out['nfev']} {out['seconds']:.0f}s {out['error'] or ''}"


def main():
    mode = sys.argv[1]
    workers = int(sys.argv[2]) if len(sys.argv) > 2 else 6
    began = time.monotonic()
    df = h.dev()
    for k in (1, 2, 3):
        fit_df, check_df = h.rotation(df, k)
        SAMPLES[k] = h.draw(fit_df, 20, 814)
        print("rotation", k, "fit frame", len(fit_df), "turns", fit_df.date.nunique(), "dates; check frame", len(check_df), "turns",
              check_df.date.nunique(), "dates; draw", len(SAMPLES[k]), "turns, ids hash", hash(tuple(SAMPLES[k].window_id)) % 10**8, flush=True)
    case = h.prepare(SAMPLES[1].iloc[:1])[0]  # compile before forking
    h.run(case, np.array([14.0, 0.1, 2.0, 45.0, 1.2, 30.0]), h.options(0.5, 0.5, True))
    if mode == "gate":
        keys = [("control", 1, i) for i in range(8)]
    else:
        keys = [(arm, k, i) for arm in ARMS for k in (1, 2, 3) for i in range(16 if arm == "C" else 8)]
    with get_context("fork").Pool(workers) as pool:
        for key, note in pool.imap_unordered(job, keys, chunksize=1):
            print(f"{time.monotonic() - began:7.0f}s", key, note, flush=True)
    if mode == "gate":
        rows = sorted((json.loads((FITS / f"control_r1_s{i:02d}.json").read_text()) for i in range(8)), key=lambda r: r["cost"])
        for r in rows:
            print(round(r["rmse"], 4), r["nfev"], r["status"], np.round(r["theta"], 3))
        best = rows[0]
        ok = round(best["rmse"], 3) == 3.335 and round(best["theta"][2], 3) == 2.0 and round(best["theta"][3], 3) == 45.0
        print("GATE", "PASS" if ok else "FAIL", "all 8 at 3.335:", all(round(r["rmse"], 3) == 3.335 for r in rows))
    print("done", round(time.monotonic() - began), "s", flush=True)


if __name__ == "__main__":
    main()
