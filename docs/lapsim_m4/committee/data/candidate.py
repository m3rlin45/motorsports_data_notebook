"""Round-2 helpers beside harness.py: the score-matched loss, fits with the rear pinned, start grids, screens.

    import sys; sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
    import harness as h, candidate as c
    fit_df, check_df = h.rotation(h.dev(), 1)
    sample = h.draw(fit_df, 40, 814)
    fits, spec = c.fit(sample, c.A, loss="score", rear_grip=2.0, rear_stiffness=35.0, workers=8)   # variant V1
    best = fits[0]                       # best["xs"] is {period: x6}; best["theta"] follows spec["layout"]
    print(c.bounds_hit(best["theta"], spec), c.spread(fits), c.reaching(fits))
    print(c.screen(fit_df, best["xs"], c.A), c.screen(check_df, best["xs"], c.A))
    table = h.evaluate(check_df, best["xs"], c.A, formula=h.formula_fit(fit_df))

c.fit(sample, opt, loss="score" | "pooled", rear_grip=None | value, rear_stiffness=None | value, stiff_upper=45.0, max_nfev=200)
    loss="score": mean over turn types of the mean over dates of RMSE on the sample (the objective h.fit reports as "rmse").
    rear_grip / rear_stiffness: None fits it inside the shipped bounds (stiffness up to stiff_upper), a value pins it.
    Starts: 8 = ratio 12 or 16 crossed with the two axes listed in spec["axes"].
"""

from itertools import product

import numpy as np

import harness as h

A = h.options(p=0.5, q=0.5)


def score_labels(sample):
    """labels and weights for h.fit: objective = mean over turn types of the mean over dates of RMSE."""
    labels = list(zip(sample.date.astype(str), sample.kind))
    dates = sample.assign(date=sample.date.astype(str)).groupby("kind").date.nunique()
    weights = {label: 1.0 / dates[label[1]] for label in set(labels)}
    return labels, weights


def pinned(names, opt, rear_grip=None, rear_stiffness=None, stiff_upper=45.0):
    count = len(names)
    free_grip, free_stiff = rear_grip is None, rear_stiffness is None
    head = ["ratio", "delay"] + ["rear_grip"] * free_grip + ["rear_stiffness"] * free_stiff
    layout = head + [f"front_{kind}_{name[-1]}" for name in names for kind in ("grip", "stiffness")]
    first = len(head)

    def expand(theta):
        i = 2
        grip = theta[i] if free_grip else rear_grip
        i += free_grip
        stiff = theta[i] if free_stiff else rear_stiffness
        xs = {
            name: np.array([theta[0], theta[1], grip, stiff, theta[first + 2 * k], theta[first + 2 * k + 1]])
            for k, name in enumerate(names)
        }
        return xs, opt

    lower = [3.0, 0.0] + [0.6] * free_grip + [3.0] * free_stiff + [0.6, 3.0] * count
    upper = [30.0, 0.3] + [2.0] * free_grip + [stiff_upper] * free_stiff + [2.0, stiff_upper] * count
    if free_grip and free_stiff:
        axes = ("rear_grip 1.6 / 1.9", "rear_stiffness 25 / 40")
        grid = [(r, 0.075, g, s, h.MU) for r, g, s in product([12.0, 16.0], [1.6, 1.9], [25.0, 40.0])]
    elif free_stiff:
        axes = ("delay 0.05 / 0.10", "rear_stiffness 25 / 40")
        grid = [(r, d, rear_grip, s, h.MU) for r, d, s in product([12.0, 16.0], [0.05, 0.10], [25.0, 40.0])]
    elif free_grip:
        axes = ("delay 0.05 / 0.10", "rear_grip 1.6 / 1.9")
        grid = [(r, d, g, rear_stiffness, h.MU) for r, d, g in product([12.0, 16.0], [0.05, 0.10], [1.6, 1.9])]
    else:
        axes = ("delay 0.05 / 0.10", "front_grip 1.15 / 1.40")
        grid = [(r, d, rear_grip, rear_stiffness, f) for r, d, f in product([12.0, 16.0], [0.05, 0.10], [1.15, 1.40])]
    starts = [
        np.array([r, d] + [g] * free_grip + [s] * free_stiff + [f, 0.75 * s] * count) for r, d, g, s, f in grid
    ]
    return dict(expand=expand, starts=starts, lower=lower, upper=upper, layout=layout, axes=axes)


def fit(sample, opt=A, *, loss="score", rear_grip=None, rear_stiffness=None, stiff_upper=45.0, max_nfev=200,
        workers=1, starts=None, step=0.005):
    spec = pinned(h.periods(sample), opt, rear_grip, rear_stiffness, stiff_upper)
    labels, weights = score_labels(sample) if loss == "score" else (None, None)
    fits = h.fit(sample, opt, starts=spec["starts"] if starts is None else starts, expand=spec["expand"],
                 lower=spec["lower"], upper=spec["upper"], labels=labels, weights=weights, max_nfev=max_nfev,
                 workers=workers, step=step)
    for f in fits:
        f["xs"] = spec["expand"](f["theta"])[0]
        f["values"] = dict(zip(spec["layout"], (float(v) for v in f["theta"])))
    return fits, spec


def bounds_hit(theta, spec):
    """Names of fitted parameters within 0.5% of a bound."""
    return [spec["layout"][i] for i in h.at_bounds(theta, spec["lower"], spec["upper"])]


def reaching(fits, tolerance=0.01):
    """How many starts end within 1% of the best objective, and how many stopped at the evaluation budget."""
    best = fits[0]["rmse"]
    return dict(within=sum(f["rmse"] <= best * (1 + tolerance) for f in fits), starts=len(fits),
                at_budget=sum(f["status"] == 0 for f in fits))


def spread(fits, count=3, tolerance=0.01):
    """Over the best three starts (count): relative range of the objective and of each parameter (delay as an absolute
    range in s); and the same over every start within 1% of the best."""
    def ranges(group):
        thetas = np.array([f["theta"] for f in group])
        names = list(group[0]["values"])
        out = {"objective": float(max(f["rmse"] for f in group) / min(f["rmse"] for f in group) - 1)}
        for i, name in enumerate(names):
            column = thetas[:, i]
            out[name] = float(np.ptp(column)) if name == "delay" else float(np.ptp(column) / np.mean(column))
        return out

    near = [f for f in fits if f["rmse"] <= fits[0]["rmse"] * (1 + tolerance)]
    return dict(best_three=ranges(fits[:count]), within_1pct=ranges(near))


def screen(frame, xs, opt=A):
    """Extreme and nonfinite counts over a whole frame: at the fit and with ratio and front grip changed by 10%."""
    table = h.evaluate(frame, xs, opt)
    out = {c: int(table[c].sum()) for c in table if c.startswith("extreme")}
    out["nonfinite"] = int(table.nonfinite.sum())
    out["turns"] = len(table)
    return out


if __name__ == "__main__":
    import time

    fit_df, check_df = h.rotation(h.dev(), 1)
    sample = h.draw(fit_df, 40, 814)
    for label, kw in (("V1 both pinned", dict(rear_grip=2.0, rear_stiffness=35.0)), ("free rear", dict())):
        started = time.monotonic()
        fits, spec = fit(sample, A, workers=8, **kw)
        print(label, f"{time.monotonic() - started:.0f} s", spec["axes"], spec["layout"])
        for f in fits:
            print(round(f["rmse"], 4), f["nfev"], f["status"], np.round(f["theta"], 3))
        best = fits[0]
        print("bounds", bounds_hit(best["theta"], spec), "reaching", reaching(fits))
        print("screen fit frame", screen(fit_df, best["xs"]), "check", screen(check_df, best["xs"]))
        table = h.evaluate(check_df, best["xs"], A, formula=h.formula_fit(fit_df))
        print(h.daily(table).round(3).to_string())
        print(h.paired(table).round(3).to_string())
