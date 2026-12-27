"""X2 evaluation: selected fit of every arm and rotation on the fit frame and the check frame; bias against longitudinal g;
rear-grip slices for control and A. Reads x2/fits/*.json, writes x2/eval/<arm>_r<k>.pkl and tables as CSV.

Run from the experimenter's worktree:  uv run --no-sync python <this file> [workers] [arm,arm,...]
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

HERE = Path(__file__).parent
FITS = HERE / "fits"
OUT = HERE / "eval"
OUT.mkdir(exist_ok=True)
ARM_OPT = {"control": h.options(1.0, 1.0), "A": h.options(0.5, 0.5), "B": h.options(0.7, 0.9), "S0": h.options(0.0, 1.0),
           "D": h.options(0.5, 0.5, split=True)}
ARMS = ["control", "A", "B", "S0", "C", "D"]
EDGES = [-9, -0.8, -0.5, -0.3, -0.1, 0.1, 0.3, 9]
BINS = ["below -0.8", "-0.8 to -0.5", "-0.5 to -0.3", "-0.3 to -0.1", "-0.1 to 0.1", "0.1 to 0.3", "above 0.3"]
GRID = [round(1.2 + 0.1 * i, 1) for i in range(19)]
DATA = {}


def load_fits(arm, k):
    rows = [json.loads(p.read_text()) for p in sorted(FITS.glob(f"{arm}_r{k}_s*.json"))]
    good = [r for r in rows if r["error"] is None and np.isfinite(r["cost"]) and np.isfinite(r["theta"]).all()]
    return sorted(good, key=lambda r: r["cost"]), [r for r in rows if r not in good]


def samples(frame, xs, opt, formula):
    """Per-sample signed error on steady samples above 0.3 lateral g, with raw and smoothed longitudinal g."""
    parts = []
    total, count, bad = 0.0, 0, 0
    for r, case in zip(frame.itertuples(), h.prepare(frame, opt)):
        turn = case.turn
        out = h.run(case, np.asarray(xs[case.period], dtype=float), opt)
        bad += not np.isfinite(out).all()
        sign = np.sign(turn.yaw)
        error = h.yaw_error(case, out) * sign
        steady = h.steady_mask(turn)
        total += float(error[steady].sum())
        count += int(steady.sum())
        keep = steady & (np.abs(turn.speed * np.radians(turn.yaw)) > 0.3 * h.G)
        if keep.any():
            simple = (h.formula_yaw(turn, formula[case.period]) - turn.yaw) * sign
            parts.append(pd.DataFrame(dict(date=r.date, kind=r.kind, period=r.period, error=error[keep], simple=simple[keep],
                                           raw=h.effort_of(turn)[keep] / h.G, smooth=h.effort_of(turn, 0.5)[keep] / h.G)))
    return pd.concat(parts, ignore_index=True), total, count, bad


def bias_table(s, column="error"):
    s = s.assign(bin=pd.cut(s.smooth, EDGES, labels=BINS))
    g = s.groupby("bin", observed=False)[column]
    out = pd.DataFrame(dict(samples=g.size(), pooled=g.mean()))
    by_date = s.groupby(["bin", "date"], observed=False)[column].agg(["mean", "size"]).reset_index()
    by_date = by_date[by_date["size"] >= 20]
    d = by_date.groupby("bin", observed=False)["mean"]
    out["date_mean"], out["date_se"], out["dates"] = d.mean(), d.std() / np.sqrt(d.size()), d.size()
    return out


def slopes(s, column="error"):
    return {name: float(np.polyfit(s[name], s[column], 1)[0]) for name in ("raw", "smooth")}


def steady_by_date(table, column="steady_sum"):
    """Steady bias by type and setup: mean over dates of per-date means, standard error, dates."""
    sums = table.groupby(["kind", "period", "date"])[[column, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per = (sums[column] / sums.steady_n).groupby(["kind", "period"])
    return pd.DataFrame(dict(mean=per.mean(), se=per.std() / np.sqrt(per.size()), dates=per.size()))


def extremes_by_drop(table):
    columns = [c for c in table if c.startswith("extreme")]
    bins = pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9], labels=["0-10", "10-15", "15-20", "over 20"])
    out = table.groupby(bins, observed=False)[columns].sum().astype(int)
    out["turns"] = table.groupby(bins, observed=False).size()
    out.loc["all"] = out.sum()
    return out


def slice_rear_grip(frame, xs, opt, in_draw):
    rows = []
    cases = h.prepare(frame, opt)
    n = np.array([len(c.turn.t) for c in cases])
    for grip in GRID:
        sse, ext, bad = np.zeros(len(cases)), np.zeros(len(cases), bool), 0
        for i, case in enumerate(cases):
            x6 = np.asarray(xs[case.period], dtype=float).copy()
            x6[2] = grip
            out = h.run(case, x6, opt)
            bad += not np.isfinite(out).all()
            e = h.yaw_error(case, out)
            sse[i], ext[i] = e @ e, h.is_extreme(out)
        rows.append(dict(rear_grip=grip, draw_rmse=float(np.sqrt(sse[in_draw].sum() / n[in_draw].sum())), draw_extreme=int(ext[in_draw].sum()),
                         frame_rmse=float(np.sqrt(sse.sum() / n.sum())), frame_extreme=int(ext.sum()), nonfinite=int(bad)))
    return pd.DataFrame(rows)


def job(key):
    arm, k = key
    began = time.monotonic()
    fit_df, check_df, draw_ids, formula = DATA[k]
    names = h.periods(fit_df)
    fits, rejected = load_fits(arm, k)
    best = fits[0]
    theta = np.array(best["theta"])
    if arm == "C":
        xs, opt = h.expand_standard(theta[:-1], names), h.options(theta[-1], theta[-1])
    else:
        xs, opt = h.expand_standard(theta, names), ARM_OPT[arm]
    result = dict(arm=arm, rotation=k, theta=theta, opt=opt, fits=fits, rejected=rejected)
    for label, frame in (("fit", fit_df), ("check", check_df)):
        table = h.evaluate(frame, xs, opt, formula=formula)
        table["in_draw"] = table.window_id.isin(draw_ids)
        table.to_csv(OUT / f"table_{arm}_r{k}_{label}.csv", index=False)
        s, total, count, bad = samples(frame, xs, opt, formula)
        mismatch = abs(total - table.steady_sum.sum()) + abs(count - table.steady_n.sum())
        numeric = table.select_dtypes("number").to_numpy()
        result[label] = dict(
            table=table, nonfinite=int(table.nonfinite.sum()) + int(bad) + int((~np.isfinite(numeric)).sum()), steady_mismatch=float(mismatch),
            bias=bias_table(s), bias_formula=bias_table(s, "simple"), slope=slopes(s), slope_formula=slopes(s, "simple"),
            bias_samples=len(s), steady=steady_by_date(table), steady_formula=steady_by_date(table, "steady_sum_formula"),
            extremes=extremes_by_drop(table), daily=h.daily(table), paired=h.paired(table),
        )
    draw = result["fit"]["table"]
    draw = draw[draw.in_draw]
    result["draw_rmse"] = float(np.sqrt(draw.sse.sum() / draw.samples.sum()))
    result["draw_rmse_by_kind"] = np.sqrt(draw.groupby("kind").sse.sum() / draw.groupby("kind").samples.sum())
    if arm in ("control", "A"):
        result["slice"] = slice_rear_grip(fit_df, xs, opt, fit_df.window_id.isin(draw_ids).to_numpy())
        result["slice"].to_csv(OUT / f"slice_{arm}_r{k}.csv", index=False)
    with open(OUT / f"{arm}_r{k}.pkl", "wb") as f:
        pickle.dump(result, f)
    return key, f"draw rmse {result['draw_rmse']:.4f} (fit said {best['rmse']:.4f}) nonfinite {result['fit']['nonfinite']}/{result['check']['nonfinite']} mismatch {result['fit']['steady_mismatch']:.2g} {time.monotonic() - began:.0f}s"


def main():
    workers = int(sys.argv[1]) if len(sys.argv) > 1 else 6
    arms = sys.argv[2].split(",") if len(sys.argv) > 2 else ARMS
    began = time.monotonic()
    df = h.dev()
    for k in (1, 2, 3):
        fit_df, check_df = h.rotation(df, k)
        DATA[k] = fit_df, check_df, set(h.draw(fit_df, 20, 814).window_id), h.formula_fit(fit_df)
    case = h.prepare(DATA[1][0].iloc[:1])[0]
    h.run(case, np.array([14.0, 0.1, 2.0, 45.0, 1.2, 30.0]), h.options(0.5, 0.5, True))
    keys = [(arm, k) for arm in arms for k in (1, 2, 3)]
    with get_context("fork").Pool(workers) as pool:
        for key, note in pool.imap_unordered(job, keys, chunksize=1):
            print(f"{time.monotonic() - began:7.0f}s", key, note, flush=True)
    print("done", round(time.monotonic() - began), "s", flush=True)


if __name__ == "__main__":
    main()
