"""X2 addendum: the ridge point (rear stiffness 25, rear grip 1.5, front stiffness moved to hold 1/cf - 1/cr), no refit,
for control and A in each rotation, on the fit frame (the fit draw is flagged). Writes x2/eval/ridge_<arm>_r<k>.csv and ridge.txt.

Run from the experimenter's worktree:  uv run --no-sync python <this file>
"""
import pickle
import sys
from multiprocessing import get_context
from pathlib import Path

import numpy as np

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402

HERE = Path(__file__).parent
OPT = {"control": h.options(1.0, 1.0), "A": h.options(0.5, 0.5)}
DATA = {}


def stats(table):
    d = table[table.in_draw]
    return dict(draw_rmse=float(np.sqrt(d.sse.sum() / d.samples.sum())), frame_rmse=float(np.sqrt(table.sse.sum() / table.samples.sum())),
                draw_extreme=int(d.extreme.sum()), frame_extreme=int(table.extreme.sum()),
                draw_extreme_fg11=int(d["extreme_front_grip_1.1"].sum()), frame_extreme_fg11=int(table["extreme_front_grip_1.1"].sum()),
                nonfinite=int(table.nonfinite.sum()) + int((~np.isfinite(table.select_dtypes("number").to_numpy())).sum()))


def job(key):
    arm, k = key
    fit_df, draw_ids = DATA[k]
    names = h.periods(fit_df)
    saved = pickle.load(open(HERE / "eval" / f"{arm}_r{k}.pkl", "rb"))
    theta = np.array(saved["theta"], dtype=float)
    ridge = theta.copy()
    ridge[2], ridge[3] = 1.5, 25.0
    for i in range(len(names)):
        ridge[5 + 2 * i] = 1.0 / (1.0 / theta[5 + 2 * i] - 1.0 / theta[3] + 1.0 / 25.0)
    table = h.evaluate(fit_df, h.expand_standard(ridge, names), OPT[arm])
    table["in_draw"] = table.window_id.isin(draw_ids)
    table.to_csv(HERE / "eval" / f"ridge_{arm}_r{k}.csv", index=False)
    return arm, k, theta, ridge, stats(saved["fit"]["table"]), stats(table), saved["fits"][0]["rmse"]


def main():
    df = h.dev()
    for k in (1, 2, 3):
        fit_df, _ = h.rotation(df, k)
        DATA[k] = fit_df, set(h.draw(fit_df, 20, 814).window_id)
    case = h.prepare(DATA[1][0].iloc[:1])[0]
    h.run(case, np.array([14.0, 0.1, 2.0, 45.0, 1.2, 30.0]), OPT["A"])
    keys = [(arm, k) for arm in ("control", "A") for k in (1, 2, 3)]
    with get_context("fork").Pool(6) as pool:
        results = sorted(pool.map(job, keys, chunksize=1), key=lambda r: (r[0] != "control", r[1]))
    for arm, k, theta, ridge, fitted, point, loss in results:
        print(arm, k, "fitted theta", np.round(theta, 3).tolist())
        print(arm, k, "ridge  theta", np.round(ridge, 3).tolist(), "K check", np.round([1 / ridge[5 + 2 * i] - 1 / ridge[3] - (1 / theta[5 + 2 * i] - 1 / theta[3]) for i in range(3)], 12).tolist())
        print(arm, k, "fitted", fitted, "fit said", round(loss, 4))
        print(arm, k, "ridge ", point, f"draw {100 * (point['draw_rmse'] / fitted['draw_rmse'] - 1):+.2f}% frame {100 * (point['frame_rmse'] / fitted['frame_rmse'] - 1):+.2f}%")


if __name__ == "__main__":
    main()
