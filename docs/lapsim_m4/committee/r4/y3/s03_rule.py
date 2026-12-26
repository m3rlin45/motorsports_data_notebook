"""Y3 step 3: build each rotation's recogniser on its fit frame (arms A0, A1, B). Usage: s03_rule.py SEED
Writes rules/<seed>_r<k>_<arm>.pkl and rules/<seed>.sha256. Reads no check frame."""
import hashlib
import sys
import time
from multiprocessing import get_context

import pandas as pd

import y3lib as L


def job(args):
    seed, k, arm = args
    started = time.monotonic()
    lines = []
    sim = L.load(L.HERE / "sim" / f"{seed}_r{k}_fit.pkl")
    rule = L.build_rule(sim, arm, seed, log=lines.append)
    rule["rotation"] = k
    L.save(rule, L.HERE / "rules" / f"{seed}_r{k}_{arm}.pkl")
    return k, arm, rule["point"], lines, rule["selection"], time.monotonic() - started


if __name__ == "__main__":
    seed = int(sys.argv[1])
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    arms = next((a.split("=")[1].split(",") for a in sys.argv if a.startswith("--arms=")), ["A0", "A1", "B"])
    jobs = [(seed, k, arm) for k in (1, 2, 3) for arm in arms]
    with get_context("spawn").Pool(4) as pool:
        for k, arm, point, lines, sel, secs in pool.imap(job, jobs):
            print(f"== rotation {k} arm {arm}: operating point (th_on, th_off, n_on) = {point}  [{secs:.0f} s]")
            print("\n".join(lines))
            print("out-of-fold on fit dates, by grid point (percent of turn rate; fire = percent of turns with a hold):")
            print(sel.round(2).to_string(), flush=True)
    with open(L.HERE / "rules" / f"{seed}.sha256", "w") as f:
        for k, arm in [(k, arm) for k in (1, 2, 3) for arm in arms]:
            name = f"{seed}_r{k}_{arm}.pkl"
            f.write(hashlib.sha256((L.HERE / "rules" / name).read_bytes()).hexdigest() + "  " + name + "\n")
    print(open(L.HERE / "rules" / f"{seed}.sha256").read())
