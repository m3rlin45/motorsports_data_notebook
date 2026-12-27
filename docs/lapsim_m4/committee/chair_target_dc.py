"""Chair. Diagnostic on development check dates: what kind of error V1 leaves. Simulation only, no fit, no held-out read."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
KINDS = ["gentle", "medium", "near limit", "direction change", "all"]
SHIFTS = np.round(np.arange(-0.30, 0.3001, 0.02), 2)


def one(k):
    import harness as h
    import candidate as c

    e = pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    _, check = h.rotation(h.dev(), k)
    formula = h.formula_fit(h.rotation(h.dev(), k)[0])
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        turn = case.turn
        out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
        p = np.interp(turn.t, case.grid, np.rad2deg(out[:, 2]))
        y = turn.yaw
        err = p - y
        row = dict(window_id=r.window_id, date=r.date, circuit=r.circuit, kind=r.kind, period=r.period, samples=len(y),
                   yaw2=float(y @ y), sse=float(err @ err))
        by_shift = np.array([float(((q := np.interp(turn.t - s, turn.t, p)) - y) @ (q - y)) for s in SHIFTS])
        for s, v in zip(SHIFTS, by_shift):
            row[f"shift_{s:+.2f}"] = v
        row["sse_shift"] = by_shift.min(); row["best_shift"] = float(SHIFTS[by_shift.argmin()])
        g = float(p @ y) / max(float(p @ p), 1e-9)
        row["gain"] = g; row["sse_gain"] = float((g * p - y) @ (g * p - y)); row["pp"] = float(p @ p); row["py"] = float(p @ y)
        q = np.interp(turn.t - row["best_shift"], turn.t, p); g2 = float(q @ y) / max(float(q @ q), 1e-9)
        row["sse_shift_gain"] = float((g2 * q - y) @ (g2 * q - y))
        row["sse_nobias"] = float((err - err.mean()) @ (err - err.mean()))
        # phase split: fixes within 0.5 s of a steering sign change, where the steering passed 30 degrees on both sides
        sign = np.sign(turn.steer); cross = turn.t[1:][sign[1:] * sign[:-1] < 0]
        near = np.zeros(len(y), bool)
        for tc in cross:
            near |= np.abs(turn.t - tc) <= 0.5
        row["n_cross"] = int(near.sum()); row["sse_cross"] = float(err[near] @ err[near]); row["yaw2_cross"] = float(y[near] @ y[near])
        row["over"] = float((np.abs(p) - np.abs(y)).sum())
        row["peak_meas"] = float(np.abs(y).max()); row["peak_pred"] = float(np.abs(p).max())
        row["peak_rate"] = float(np.abs(np.gradient(y, turn.t)).max())
        ef = h.formula_yaw(turn, formula[case.period]) - y
        row["sse_formula"] = float(ef @ ef); row["sse_formula_cross"] = float(ef[near] @ ef[near])
        row["speed"] = float(turn.speed.mean()); row["steer_peak"] = float(np.abs(turn.steer).max())
        rows.append(row)
    return pd.DataFrame(rows)


def pct(table, column):
    both = pd.concat([table, table.assign(kind="all")])
    sums = both.groupby(["kind", "date"])[["samples", "yaw2", column]].sum()
    return (100 * np.sqrt(sums[column] / sums.samples).groupby("kind").mean() / np.sqrt(sums.yaw2 / sums.samples).groupby("kind").mean()).reindex(KINDS)


if __name__ == "__main__":
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        t = pd.concat(list(pool.map(one, (1, 2, 3))), ignore_index=True)
    t.to_pickle(HERE / "chair_target_dc.pkl")
    print("turns", len(t), "dates", t.date.nunique())
    ladder = pd.DataFrame({name: pct(t, col) for name, col in (("as fitted", "sse"), ("formula", "sse_formula"), ("mean error per turn removed", "sse_nobias"),
              ("best time shift per turn", "sse_shift"), ("best gain per turn", "sse_gain"), ("shift and gain per turn", "sse_shift_gain"))})
    print(ladder.round(1).to_string())
    # one shift or one gain per turn type (systematic part)
    for kind, d in t.groupby("kind"):
        tot = d[[f"shift_{s:+.2f}" for s in SHIFTS]].sum()
        g = d.py.sum() / d.pp.sum()
        print(f"{kind}: best single shift {SHIFTS[tot.values.argmin()]:+.2f} s cuts squared error {100 * (1 - tot.min() / d.sse.sum()):.1f}%; single gain {g:.3f};"
              f" per-turn best shift median {d.best_shift.median():+.2f} (quartiles {d.best_shift.quantile(.25):+.2f} {d.best_shift.quantile(.75):+.2f});"
              f" per-turn gain median {d.gain.median():.3f} (quartiles {d.gain.quantile(.25):.3f} {d.gain.quantile(.75):.3f}); mean |pred|-|meas| {d.over.sum() / d.samples.sum():+.2f} deg/s")
    dc = t[t.kind == "direction change"].copy()
    print("\nDIRECTION CHANGES", len(dc))
    print(f"fixes within 0.5 s of a steering reversal: {100 * dc.n_cross.sum() / dc.samples.sum():.0f}% of fixes, {100 * dc.sse_cross.sum() / dc.sse.sum():.0f}% of model squared error,"
          f" {100 * dc.sse_formula_cross.sum() / dc.sse_formula.sum():.0f}% of formula squared error")
    dc["rmse"] = np.sqrt(dc.sse / dc.samples)
    by = dc.groupby("circuit").agg(turns=("sse", "size"), fixes=("samples", "sum"), sse=("sse", "sum"), yaw2=("yaw2", "sum"), sse_f=("sse_formula", "sum"))
    by["pct"] = 100 * np.sqrt(by.sse / by.yaw2); by["formula_pct"] = 100 * np.sqrt(by.sse_f / by.yaw2); by["share_sse"] = 100 * by.sse / by.sse.sum()
    print(by.round(1).to_string())
    by = dc.groupby("period").agg(turns=("sse", "size"), sse=("sse", "sum"), yaw2=("yaw2", "sum"))
    by["pct"] = 100 * np.sqrt(by.sse / by.yaw2); print(by.round(1).to_string())
    worst = dc.nlargest(len(dc) // 10, "sse")
    rest = dc.drop(worst.index)
    cols = ["speed", "steer_peak", "peak_meas", "peak_pred", "peak_rate", "gain", "best_shift", "rmse", "samples"]
    print("worst tenth against the rest (medians):"); print(pd.DataFrame({"worst": worst[cols].median(), "rest": rest[cols].median()}).round(2).to_string())
    print("worst tenth by circuit:", worst.circuit.value_counts().to_dict(), "| dates:", worst.date.nunique(), "of", dc.date.nunique())
    dc["pos"] = dc.window_id.str.split(":").str[-1].astype(int)
    print("worst tenth: peak predicted / peak measured quartiles", (worst.peak_pred / worst.peak_meas).quantile([.25, .5, .75]).round(2).tolist(),
          "| rest", (rest.peak_pred / rest.peak_meas).quantile([.25, .5, .75]).round(2).tolist())
    print("DC without its worst tenth: ", round(float(pct(t.drop(worst.index), "sse")["direction change"]), 1), "% ; all turns then", round(float(pct(t.drop(worst.index), "sse")["all"]), 1))
