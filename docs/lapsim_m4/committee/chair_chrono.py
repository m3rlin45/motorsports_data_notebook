"""Chair only: the chronological stress check of docs/lapsim_m4/README.md, after the held-out read. Descriptive.

    uv run --no-sync python chair_chrono.py [fit workers]

Blocks come from chair_chrono_dump.py (turn table hash checked there). Per block: the formula refitted on the block's
training dates, the published stable fit (bicycle.fit, "stable") and the frozen candidate; both scored on the block's dates.
"""
import sys

import numpy as np
import pandas as pd

import chair_frozen as f
from motorsports_data_notebook.tire_model.lapsim import bicycle

h = f.h

if __name__ == "__main__":
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 8
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
    tables, rows = [], []
    for letter in "ABC":
        train = pd.read_pickle(f.HERE / "chair_only" / f"chrono_{letter}_train.pkl")
        held = pd.read_pickle(f.HERE / "chair_only" / f"chrono_{letter}_held.pkl").drop(columns="sig")
        assert not set(train.date) & set(held.date) and not set(train.sid) & set(held.sid)
        formula = h.formula_fit(train)
        tires, losses = bicycle.fit(list(train.turn), h.CAR, "stable")
        stable_xs = {p: np.array([getattr(t, k) for k in f.NAMES]) for p, t in tires.items()}
        fits, layout, opt = f.procedure(train, workers)
        check = f.checks(fits, layout, opt, train)
        rows.append(dict(block=letter, stable_losses=np.round(losses, 4).tolist(),
                         stable_agree=bool(losses[2] <= 1.01 * losses[0]),
                         stable_rear=[round(float(v), 3) for v in next(iter(stable_xs.values()))[2:4]],
                         candidate_objectives=[round(x["rmse"], 4) for x in fits], **check))
        cand = h.evaluate(held, fits[0]["xs"], opt, formula=formula)
        stab = h.evaluate(held, stable_xs, h.SHIPPED)
        cand["sse_stable"] = stab.sse.to_numpy()
        for column in stab:
            if column.startswith("extreme") or column == "nonfinite":
                cand["stable_" + column] = stab[column].to_numpy()
        cand["block"] = letter
        tables.append(cand)
        print("block", letter, "done", flush=True)
    table = pd.concat(tables, ignore_index=True)
    table.to_csv(f.HERE / "chair_only" / "chrono.csv", index=False)
    pd.DataFrame(rows).to_csv(f.HERE / "chair_only" / "chrono_fits.csv", index=False)
    print(pd.DataFrame(rows).T.to_string())
    print("turns", len(table), "fixes", int(table.samples.sum()), "nonfinite", int(table.nonfinite.sum()), int(table.stable_nonfinite.sum()))
    columns = ("sse", "sse_stable", "sse_formula")
    for label, part in [("A", table[table.block == "A"]), ("B", table[table.block == "B"]), ("C", table[table.block == "C"]), ("12 dates", table)]:
        score = h.daily(part, columns)
        score["minus_formula"] = score.sse - score.sse_formula
        score["stable_minus_formula"] = score.sse_stable - score.sse_formula
        print("\n== block", label); print(score.round(3).to_string())
        print("extremes candidate:", {c: int(part[c].sum()) for c in part if c.startswith("extreme")},
              "stable:", {c: int(part[c].sum()) for c in part if c.startswith("stable_extreme")})
    print("\nper date:")
    per = pd.DataFrame({c: h.per_date(table, c) for c in columns}).round(3)
    print(per.to_string())
