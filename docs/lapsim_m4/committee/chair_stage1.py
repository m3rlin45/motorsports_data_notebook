"""Chair only, stage 1 of the held-out read: fit the nine outer folds with the frozen procedure. No held-out turn is loaded.

    uv run --no-sync python chair_stage1.py [fit workers]

Checks items 2, 3 (training turns), 4 and 6 of r2/freeze-rule.md on every fold; saves the fits for stage 2.
"""
import pickle
import sys

import pandas as pd

import chair_frozen as f

FOLDS = (0, 1, 2, 3, 4, 5, 6, 8, 9)

if __name__ == "__main__":
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 8
    rows, saved = [], {}
    for fold in FOLDS:
        train = f.h.train(fold)
        fits, layout, opt = f.procedure(train, workers)
        row = dict(fold=fold, **f.checks(fits, layout, opt, train))
        rows.append(row)
        saved[fold] = dict(xs=fits[0]["xs"], opt=opt, fits=[(x["rmse"], x["status"], x["nfev"], x["theta"]) for x in fits])
        print(fold, "ok" if row["ok"] else "FAIL", round(row["objective"], 4), flush=True)
    table = pd.DataFrame(rows)
    out = f.HERE / "chair_only"
    table.to_csv(out / "stage1.csv", index=False)
    with open(out / "stage1.pkl", "wb") as handle:
        pickle.dump(saved, handle)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
    print(table.round(4).T.to_string())
    print("STAGE 1", "PASS" if table.ok.all() else "FAIL: no read")
