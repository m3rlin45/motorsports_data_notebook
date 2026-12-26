"""X1 stage 1: extremes by arm and rear grip at one common parameter set, development braking turns. Simulation only.

Run from the m4-x1 worktree: uv run --no-sync python <this file>
Writes stage1_flags.pkl (one row per turn, one boolean column per arm | rear grip | front-grip factor) and stage1_log.txt.
"""
import sys
import time
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

OUT = Path(__file__).parent
WORKERS = 6
ARMS = {  # name: (options, smooth seconds)
    "a": (h.options(), 0.0),
    "b": (h.options(split=True), 0.0),
    "b2": (h.options(split=True, drag=h.CAR_DRAG), 0.0),
    "c": (h.options(), 0.5),
    "A": (h.options(p=0.5, q=0.5), 0.0),
    "D": (h.options(p=0.5, q=0.5, split=True), 0.0),
    "S0": (h.options(p=0.0, q=1.0), 0.0),
}
GRID = [round(1.2 + 0.1 * i, 2) for i in range(9)]
LIMIT = 0.001  # the wall: extreme share of braking turns under 0.1%

saved = pd.read_csv("docs/lapsim_m4/M4-balanced.csv", float_precision="round_trip")
saved = saved[(saved.arm == "sample") & (saved.fold == 5)].sort_values("training_loss").iloc[0]
THETA = saved.loc["x0":"x9"].to_numpy(dtype=float)
DF = h.dev()
NAMES = h.periods(DF)
XS = h.expand_standard(THETA, NAMES)
BRAKING = DF.braking.to_numpy(dtype=bool)
CHUNKS = WORKERS * 4


def work(job):
    """job: arm, chunk index, list of (rear grip or None for the saved value, front-grip factor), braking-only flag."""
    arm, chunk, settings, braking_only = job
    opt, smooth = ARMS[arm]
    rows = np.flatnonzero(BRAKING) if braking_only else np.arange(len(DF))
    rows = rows[chunk::CHUNKS]
    cases = h.prepare(DF.iloc[rows], opt, smooth)
    extreme = np.zeros((len(rows), len(settings)), dtype=bool)
    nonfinite = np.zeros((len(rows), len(settings)), dtype=bool)
    for i, case in enumerate(cases):
        for j, (rear, factor) in enumerate(settings):
            x6 = XS[case.period].copy()
            if rear is not None:
                x6[2] = rear
            x6[4] *= factor
            out = h.run(case, x6, opt)
            extreme[i, j] = h.is_extreme(out)
            nonfinite[i, j] = not np.isfinite(out).all()
    return arm, rows, extreme, nonfinite


def sweep(pool, flags, bad, arms, settings, braking_only=True):
    jobs = [(arm, chunk, settings, braking_only) for arm in arms for chunk in range(CHUNKS)]
    for arm, rows, extreme, nonfinite in pool.imap_unordered(work, jobs, chunksize=1):
        for j, (rear, factor) in enumerate(settings):
            key = f"{arm}|{'saved' if rear is None else format(rear, '.2f')}|{factor}"
            if key not in flags:
                flags[key] = np.zeros(len(DF), dtype=bool)
                bad[key] = np.zeros(len(DF), dtype=bool)
            flags[key][rows] = extreme[:, j]
            bad[key][rows] = nonfinite[:, j]


def share(flags, arm, rear):
    return flags[f"{arm}|{rear:.2f}|1.0"][BRAKING].mean()


def wall(flags, arm, values):
    """Lowest value under the limit with every higher value in the list also under it; None if the top value is over."""
    best = None
    for rear in sorted(values, reverse=True):
        if share(flags, arm, rear) < LIMIT:
            best = rear
        else:
            break
    return best


if __name__ == "__main__":
    started = time.monotonic()
    log = open(OUT / "stage1_log.txt", "w")

    def say(*args):
        print(*args, flush=True)
        print(*args, file=log, flush=True)

    say("theta", THETA.tolist())
    say("development turns", len(DF), "dates", DF.date.nunique(), "braking turns", int(BRAKING.sum()))
    flags, bad = {}, {}
    with get_context("fork").Pool(WORKERS) as pool:
        sweep(pool, flags, bad, list(ARMS), [(rear, 1.0) for rear in GRID])
        say(f"grid done {time.monotonic() - started:.0f} s")
        # front grip +10% at the saved rear grip, all development turns (nominal too, so non-braking turns are covered)
        sweep(pool, flags, bad, list(ARMS), [(None, 1.0), (None, 1.1)], braking_only=False)
        say(f"front grip +10% done {time.monotonic() - started:.0f} s")
        grids = {arm: list(GRID) for arm in ARMS}
        for arm in ARMS:  # extend the grid if the wall is outside 1.2..2.0
            while wall(flags, arm, grids[arm]) is None and max(grids[arm]) < 2.95:
                extra = round(max(grids[arm]) + 0.1, 2)
                sweep(pool, flags, bad, [arm], [(extra, 1.0)])
                grids[arm].append(extra)
            while wall(flags, arm, grids[arm]) == min(grids[arm]) and min(grids[arm]) > 0.85:
                extra = round(min(grids[arm]) - 0.1, 2)
                sweep(pool, flags, bad, [arm], [(extra, 1.0)])
                grids[arm].append(extra)
        say(f"extensions done {time.monotonic() - started:.0f} s", {a: (min(g), max(g)) for a, g in grids.items()})
        walls = {}
        for arm in ARMS:  # refinement in steps of 0.01 inside the 0.1 interval below the grid wall
            top = wall(flags, arm, grids[arm])
            if top is None:
                walls[arm] = (None, None)
                continue
            fine = [round(top - 0.01 * i, 2) for i in range(1, 10)]
            sweep(pool, flags, bad, [arm], [(rear, 1.0) for rear in fine])
            walls[arm] = (top, wall(flags, arm, fine + [top]))
        say(f"refinement done {time.monotonic() - started:.0f} s")
    say("walls (0.1 grid, 0.01 refinement):", walls)
    say("nonfinite simulations:", {k: int(v.sum()) for k, v in bad.items() if v.any()} or "none")
    table = DF[["window_id", "date", "circuit", "kind", "period", "fold", "braking"]].copy()
    table["speed_drop"] = [h.speed_drop(turn) for turn in DF.turn]
    table = pd.concat([table, pd.DataFrame(flags, index=DF.index)], axis=1)
    table.to_pickle(OUT / "stage1_flags.pkl")
    pd.Series({arm: w for arm, w in walls.items()}).to_json(OUT / "stage1_walls.json")
    say(f"wall time {time.monotonic() - started:.0f} s")
