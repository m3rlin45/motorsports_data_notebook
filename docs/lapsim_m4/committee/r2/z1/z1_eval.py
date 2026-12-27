"""Z1 evaluation: the selected fit of every arm and rotation on its fit frame and check frame. Reads z1/fits, writes z1/eval.

Run from the experimenter's worktree:  uv run --no-sync python <this file> [workers]
"""
import json
import pickle
import sys
import time
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402
import candidate as c  # noqa: E402

HERE = Path(__file__).parent
FITS = HERE / "fits"
OUT = HERE / "eval"
OUT.mkdir(exist_ok=True)
ARMS = {"shipped-pooled": (h.SHIPPED, "pooled"), "shipped-score": (h.SHIPPED, "score"), "A-pooled": (c.A, "pooled"), "A-score": (c.A, "score")}
DATA = {}


def load_fits(arm, k):
    rows = [json.loads(p.read_text()) for p in sorted(FITS.glob(f"{arm}_r{k}_s*.json"))]
    good = [r for r in rows if r["error"] is None and np.isfinite(r["cost"]) and np.isfinite(r["theta"]).all()]
    for r in good:
        r["theta"] = np.array(r["theta"])
    return sorted(good, key=lambda r: r["cost"]), [r for r in rows if r not in good]


def steady_by_date(table, column="steady_sum"):
    sums = table.groupby(["kind", "period", "date"])[[column, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per = (sums[column] / sums.steady_n).groupby(["kind", "period"])
    return pd.DataFrame(dict(mean=per.mean(), se=per.std() / np.sqrt(per.size()), dates=per.size()))


def extremes_by_drop(table):
    columns = [x for x in table if x.startswith("extreme")]
    bins = pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9], labels=["0-10", "10-15", "15-20", "over 20"])
    out = table.groupby(bins, observed=False)[columns].sum().astype(int)
    out["turns"] = table.groupby(bins, observed=False).size()
    out.loc["all"] = out.sum()
    return out


def draw_objectives(draw):
    """Pooled RMSE and the score-matched objective (mean over kinds of the mean over dates of RMSE) on the draw's turns."""
    pooled = float(np.sqrt(draw.sse.sum() / draw.samples.sum()))
    cells = draw.groupby(["kind", "date"])[["sse", "samples"]].sum()
    by_kind = np.sqrt(cells.sse / cells.samples).groupby("kind").mean()
    return pooled, float(by_kind.mean()), by_kind


def job(key):
    arm, k = key
    began = time.monotonic()
    fit_df, check_df, draw_ids, formula = DATA[k]
    names = h.periods(fit_df)
    opt, loss = ARMS[arm]
    fits, rejected = load_fits(arm, k)
    spec = c.pinned(names, opt)
    best = fits[0]
    xs = h.expand_standard(best["theta"], names)
    result = dict(arm=arm, rotation=k, theta=best["theta"], fits=fits, rejected=rejected, bounds=c.bounds_hit(best["theta"], spec),
                  reaching=c.reaching(fits), spread=c.spread(fits))
    for label, frame in (("fit", fit_df), ("check", check_df)):
        table = h.evaluate(frame, xs, opt, formula=formula)
        table["in_draw"] = table.window_id.isin(draw_ids)
        table.to_csv(OUT / f"table_{arm}_r{k}_{label}.csv", index=False)
        numeric = table.select_dtypes("number").to_numpy()
        result[label] = dict(table=table, nonfinite=int(table.nonfinite.sum()) + int((~np.isfinite(numeric)).sum()),
                             steady=steady_by_date(table), steady_formula=steady_by_date(table, "steady_sum_formula"),
                             extremes=extremes_by_drop(table), daily=h.daily(table), paired=h.paired(table))
    draw = result["fit"]["table"]
    draw = draw[draw.in_draw]
    result["draw_pooled"], result["draw_score"], result["draw_by_kind"] = draw_objectives(draw)
    result["draw_extremes"] = {x: int(draw[x].sum()) for x in draw if x.startswith("extreme")}
    own = result["draw_pooled"] if loss == "pooled" else result["draw_score"]
    with open(OUT / f"{arm}_r{k}.pkl", "wb") as f:
        pickle.dump(result, f)
    return key, f"own objective {own:.4f} (fit said {best['rmse']:.4f}) pooled {result['draw_pooled']:.4f} score {result['draw_score']:.4f} nonfinite {result['fit']['nonfinite']}/{result['check']['nonfinite']} {time.monotonic() - began:.0f}s"


def main():
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 8
    began = time.monotonic()
    df = h.dev()
    for k in (1, 2, 3):
        fit_df, check_df = h.rotation(df, k)
        DATA[k] = fit_df, check_df, set(h.draw(fit_df, 40, 814).window_id), h.formula_fit(fit_df)
    case = h.prepare(DATA[1][0].iloc[:1])[0]
    h.run(case, np.array([14.0, 0.1, 2.0, 45.0, 1.2, 30.0]), c.A)
    keys = [(arm, k) for k in (1, 2, 3) for arm in ARMS]
    with get_context("fork").Pool(workers) as pool:
        for key, note in pool.imap_unordered(job, keys, chunksize=1):
            print(f"{time.monotonic() - began:7.0f}s", key, note, flush=True)
    print("done", round(time.monotonic() - began), "s", flush=True)


if __name__ == "__main__":
    main()
