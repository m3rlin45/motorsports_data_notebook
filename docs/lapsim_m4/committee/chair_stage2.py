"""Chair only, stage 2: the single held-out read of the frozen candidate. Run once, after stage 1 passed.

    uv run --no-sync python chair_stage2.py
"""
import pickle
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context

import numpy as np
import pandas as pd

import chair_frozen as f

h = f.h
RESERVED = (5, 9)


def one(fold):
    with open(f.HERE / "chair_only" / "stage1.pkl", "rb") as handle:
        saved = pickle.load(handle)[fold]
    train = h.train(fold)
    held = pd.read_pickle(f.HERE / "chair_only" / f"held_fold{fold}.pkl").drop(columns="sig")
    assert not set(train.date) & set(held.date)
    table = h.evaluate(held, saved["xs"], saved["opt"], formula=h.formula_fit(train))
    table["fold"] = fold
    return table


def report(label, table, stable=None):
    score = h.daily(table)
    pair = h.paired(table)
    score["margin"] = score.sse - score.sse_formula
    score["se"] = pair.se
    score["below_formula"] = pair.below
    score["pass"] = score.margin <= 0.25
    diff = (h.per_date(table, "sse") - h.per_date(table, "sse_formula")).dropna()
    loo = diff.groupby("kind").apply(lambda d: pd.Series(dict(lowest=((d.sum() - d) / (len(d) - 1)).min(), highest=((d.sum() - d) / (len(d) - 1)).max())))
    score["loo_low"], score["loo_high"] = loo.lowest, loo.highest
    if stable is not None:
        both = stable[stable.window_id.isin(table.window_id)]
        against = h.paired(table, "sse", "sse", other=both)
        score["minus_stable"], score["below_stable"] = against["mean"], against.below
    print("\n==", label, "turns", len(table), "dates", table.date.nunique(), "fixes", int(table.samples.sum()),
          "nonfinite", int(table.nonfinite.sum()))
    print(score.round(3).to_string())
    print("extremes:", {c: int(table[c].sum()) for c in table if c.startswith("extreme")})


if __name__ == "__main__":
    stage1 = pd.read_csv(f.HERE / "chair_only" / "stage1.csv")
    if not stage1.ok.all():
        sys.exit("stage 1 failed: no read")
    marker = f.HERE / "chair_only" / "stage2_read.csv"
    if marker.exists():
        sys.exit("the held-out read has been made; it is not repeated")
    with ProcessPoolExecutor(9, mp_context=get_context("spawn")) as pool:
        table = pd.concat(list(pool.map(one, stage1.fold)), ignore_index=True)
    table.to_csv(marker, index=False)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    stable = pd.read_csv(f.HERE / "chair_only" / "confirm_stable_published.csv")
    stable["date"] = stable.date.astype(str)
    table["date"] = table.date.astype(str)
    report("all 38 dates (the published score's form)", table, stable)
    report("11 reserved dates (outer folds 5 and 9)", table[table.fold.isin(RESERVED)], stable)
    report("27 development dates", table[~table.fold.isin(RESERVED)], stable)
    print("\nsteady bias (deg/s):"); print(h.steady_bias(table).round(3).to_string())
    print("\nperturbed, all turns:", {c: round(float(h.daily(table, (c,)).loc["all", c]), 3) for c in table if c.startswith("sse_") and c != "sse_formula"})
    print("\nper-date margins, gentle:"); print((h.per_date(table, "sse") - h.per_date(table, "sse_formula")).loc["gentle"].round(3).to_string())
