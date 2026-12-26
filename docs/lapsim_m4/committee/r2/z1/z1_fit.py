"""Z1 fits: four arms x three rotations x 8 stable starts, one process per start. Checkpoints in z1/fits/*.json.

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
import candidate as c  # noqa: E402

HERE = Path(__file__).parent
FITS = HERE / "fits"
FITS.mkdir(exist_ok=True)
ARMS = {"shipped-pooled": (h.SHIPPED, "pooled"), "shipped-score": (h.SHIPPED, "score"), "A-pooled": (c.A, "pooled"), "A-score": (c.A, "score")}
SAMPLES = {}
GATE = {}


def job(key):
    arm, k, i = key
    path = FITS / f"{arm}_r{k}_s{i}.json"
    if path.exists():
        return key, "cached"
    began = time.monotonic()
    try:
        if arm == "gate":
            sample = GATE[1]
            f = h.fit(sample, h.SHIPPED, starts=[h.stable_starts(len(h.periods(sample)))[i]], workers=1)[0]
            values = None
        else:
            opt, loss = ARMS[arm]
            sample = SAMPLES[k]
            spec = c.pinned(h.periods(sample), opt)
            f = c.fit(sample, opt, loss=loss, starts=[spec["starts"][i]], workers=1)[0][0]
            values = f["values"]
        out = dict(arm=arm, rotation=k, start_index=i, theta=[float(x) for x in f["theta"]], values=values, rmse=f["rmse"], cost=f["cost"],
                   nfev=int(f["nfev"]), njev=int(f["njev"]), status=int(f["status"]), optimality=f["optimality"],
                   start=[float(x) for x in f["start"]], seconds=time.monotonic() - began, error=None)
    except Exception as error:  # a nonfinite residual raises inside least_squares: record and reject
        out = dict(arm=arm, rotation=k, start_index=i, theta=None, values=None, rmse=None, cost=None, nfev=None, njev=None, status=None,
                   optimality=None, start=None, seconds=time.monotonic() - began, error=repr(error))
    path.write_text(json.dumps(out))
    return key, f"{out['rmse']} nfev {out['nfev']} status {out['status']} {out['seconds']:.0f}s {out['error'] or ''}"


def main():
    mode = sys.argv[1]
    workers = int(sys.argv[2]) if len(sys.argv) > 2 else 8
    began = time.monotonic()
    df = h.dev()
    for k in (1, 2, 3):
        fit_df, check_df = h.rotation(df, k)
        SAMPLES[k] = h.draw(fit_df, 40, 814)
        names = h.periods(SAMPLES[k])
        for opt in (h.SHIPPED, c.A):
            spec = c.pinned(names, opt)
            assert all(np.array_equal(a, b) for a, b in zip(spec["starts"], h.stable_starts(len(names)))) and len(spec["starts"]) == 8
            assert spec["lower"] == h.LOWER + [0.6, 3.0] * len(names) and spec["upper"] == h.UPPER + [2.0, 45.0] * len(names)
        if k == 1:
            GATE[1] = h.draw(fit_df, 20, 814)
        print("rotation", k, "fit frame", len(fit_df), "check frame", len(check_df), "draw", len(SAMPLES[k]), "turns on", SAMPLES[k].date.nunique(), "dates", flush=True)
    case = h.prepare(SAMPLES[1].iloc[:1])[0]  # compile before forking
    h.run(case, np.array([14.0, 0.1, 2.0, 45.0, 1.2, 30.0]), c.A)
    if mode == "gate":
        keys = [("gate", 1, i) for i in range(8)]
    else:
        keys = [("A-score", 1, i) for i in range(8)]
        keys += [(arm, k, i) for k in (1, 2, 3) for arm in ARMS for i in range(8) if (arm, k) != ("A-score", 1)]
    with get_context("fork").Pool(workers) as pool:
        for key, note in pool.imap_unordered(job, keys, chunksize=1):
            print(f"{time.monotonic() - began:7.0f}s", key, note, flush=True)
    if mode == "gate":
        rows = sorted((json.loads((FITS / f"gate_r1_s{i}.json").read_text()) for i in range(8)), key=lambda r: r["cost"])
        for r in rows:
            print(round(r["rmse"], 4), r["nfev"], r["status"], np.round(r["theta"], 3))
        best = rows[0]
        ok = round(best["rmse"], 3) == 3.335 and round(best["theta"][2], 3) == 2.0 and round(best["theta"][3], 3) == 45.0
        print("GATE", "PASS" if ok else "FAIL", "all 8 at 3.335:", all(round(r["rmse"], 3) == 3.335 for r in rows))
    print("done", round(time.monotonic() - began), "s", flush=True)


if __name__ == "__main__":
    main()
