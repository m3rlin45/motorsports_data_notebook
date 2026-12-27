"""Chair only. Score one frozen candidate on the held-out dates of the nine outer folds (hash_fold(date, 10, 0)).

    uv run --no-sync python chair_confirm.py <candidate-name> [workers]

A candidate is a function in chair_candidates.py: train_df -> (xs {period: x6}, options, info dict).
Everything fitted comes from the fold's training dates (loader.train(k)); held turns come from chair_only/held_fold{k}.pkl.
"""
import importlib.util
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
FOLDS = (0, 1, 2, 3, 4, 5, 6, 8, 9)


def one(args):
    name, fold = args
    import harness as h

    spec = importlib.util.spec_from_file_location("chair_candidates", HERE / "chair_candidates.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    train = h.train(fold)
    held = pd.read_pickle(HERE / "chair_only" / f"held_fold{fold}.pkl").drop(columns="sig")
    assert not set(train.date) & set(held.date)
    xs, opt, info = getattr(module, name)(train)
    table = h.evaluate(held, xs, opt, formula=h.formula_fit(train))
    table["fold"] = fold
    return table, dict(fold=fold, **info, **{f"{p[-1]}_{k}": v for p, x in xs.items() for k, v in zip(("ratio", "delay", "rear_grip", "rear_stiffness", "front_grip", "front_stiffness"), x)})


if __name__ == "__main__":
    import harness as h

    name = sys.argv[1]
    workers = int(sys.argv[2]) if len(sys.argv) > 2 else 9
    with ProcessPoolExecutor(workers, mp_context=get_context("spawn")) as pool:
        results = list(pool.map(one, [(name, f) for f in FOLDS]))
    table = pd.concat([t for t, _ in results], ignore_index=True)
    fits = pd.DataFrame([f for _, f in results])
    out = HERE / "chair_only"
    table.to_csv(out / f"confirm_{name}.csv", index=False)
    fits.to_csv(out / f"confirm_{name}_fits.csv", index=False)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    score = h.daily(table)
    score["margin"] = score.sse - score.sse_formula
    score["pass"] = score.margin <= 0.25
    pair = h.paired(table)
    score["se"] = pair.se
    score["margin_plus_2se"] = score.margin + 2 * score.se
    print(name, "turns", len(table), "dates", table.date.nunique(), "fixes", int(table.samples.sum()), "nonfinite", int(table.nonfinite.sum()))
    print(score.round(3).to_string())
    print("extremes:", {c: int(table[c].sum()) for c in table if c.startswith("extreme")})
    print("perturbed, all turns:", {c: round(float(h.daily(table, (c,)).loc["all", c]), 3) for c in table if c.startswith("sse_") and c != "sse_formula"})
    print("steady bias (deg/s):"); print(h.steady_bias(table).round(3).to_string())
    print(fits.round(4).to_string(index=False))
