"""Z4 stage 2 tables from stage2/*.pkl. Run: uv run --no-sync python <this file> > stage2_tables.txt (also writes CSVs beside it)."""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
import harness as h  # noqa: E402
import candidate as c  # noqa: E402

OUT = Path(__file__).parent
S2 = OUT / "stage2"
pd.set_option("display.width", 260, "display.max_columns", 60, "display.max_rows", 400)
ARMS = {"1,0.5": h.options(1.0, 0.5), "0.5,0.5": h.options(0.5, 0.5), "0.6,0.6": h.options(0.6, 0.6), "0.5,1": h.options(0.5, 1.0)}
REF = "0.5,0.5"
NAMES = ["Inferno 86 A", "Inferno 86 B", "Inferno 86 C"]
EXT = ["extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1"]
BINS = ["0-10", "10-15", "15-20", "over 20"]
KINDS = h.KINDS + ["all"]


def load(*key):
    path = S2 / ("_".join(str(p) for p in key) + ".pkl")
    return pickle.loads(path.read_bytes()) if path.exists() else None


def bias(table, column="steady_sum", by=("kind",)):
    sums = table.groupby(list(by) + ["date"])[[column, "steady_n"]].sum()
    sums = sums[sums.steady_n > 0]
    per_date = sums[column] / sums.steady_n
    g = per_date.groupby(list(by))
    return pd.DataFrame(dict(mean=g.mean(), se=g.std() / np.sqrt(g.size()), dates=g.size()))


def by_drop(table, column="extreme"):
    bins = pd.cut(table.speed_drop, [-1, 10, 15, 20, 1e9], labels=BINS)
    g = table.groupby(bins, observed=False)[column].agg(["sum", "size"])
    return " ".join(f"{int(r['sum'])}/{int(r['size'])}" for _, r in g.iterrows())


print("== Control: round 1's standard fit, rotation 1 ==")
ctrl = [load("ctrl", i) for i in range(8)]
for i, f in enumerate(ctrl):
    if f is not None:
        print(i, round(f["rmse"], 4), f["nfev"], f["status"], np.round(f["theta"], 3))

starts_rows, fit_rows, checks, posts = [], [], {}, {}
for k in (1, 2, 3):
    for arm, opt in ARMS.items():
        fits = [load("fit", k, arm, i) for i in range(8)]
        if any(f is None for f in fits):
            print(f"rotation {k} arm {arm}: {sum(f is not None for f in fits)} of 8 starts done; not reported")
            continue
        spec = c.pinned(NAMES, opt)
        for i, f in enumerate(fits):
            starts_rows.append(dict(rotation=k, arm=arm, start=i, start_ratio=f["start"][0], start_rear_grip=f["start"][2], start_rear_stiff=f["start"][3],
                                    objective=f["rmse"], nfev=f["nfev"], status=f["status"], seconds=f["seconds"], **f["values"]))
        ordered = sorted(fits, key=lambda f: f["cost"])
        best = ordered[0]
        reach, spread = c.reaching(ordered), c.spread(ordered)
        row = dict(rotation=k, arm=arm, objective=best["rmse"], third=ordered[2]["rmse"], worst=ordered[-1]["rmse"], within_1pct=reach["within"],
                   at_budget=reach["at_budget"], statuses="".join(str(f["status"]) for f in ordered),
                   nfev=f"{min(f['nfev'] for f in fits)}-{max(f['nfev'] for f in fits)}", bounds=",".join(c.bounds_hit(best["theta"], spec)),
                   finite=bool(np.isfinite([f["rmse"] for f in fits]).all()), **best["values"])
        row["spread_best3"] = " ".join(f"{n}:{v:.3g}" for n, v in spread["best_three"].items())
        row["spread_within1pct"] = " ".join(f"{n}:{v:.3g}" for n, v in spread["within_1pct"].items())
        post = load("post", k, arm)
        if post is not None:
            posts[(k, arm)] = post
            checks[(k, arm)] = post["check"]["table"]
            w = post["wall"]
            row.update(wall_grid=w["wall_all"][0], wall_refined=w["wall_all"][1], wall_fitframe_grid=w["wall_fit"][0], wall_fitframe_refined=w["wall_fit"][1],
                       wall_counts=" ".join(f"{r}:{int(v.sum())}" for r, v in sorted(w["flags"].items())),
                       slope_raw=post["fit"]["slope"]["raw"], slope_smooth=post["fit"]["slope"]["smooth"], slope_check_raw=post["check"]["slope"]["raw"],
                       slope_check_smooth=post["check"]["slope"]["smooth"], slope_formula_raw=post["fit"]["slope_formula"]["raw"],
                       slope_samples=post["fit"]["slope_samples"])
            for where in ("fit", "check"):
                t = post[where]["table"]
                row[f"{where}_turns"] = len(t)
                row[f"{where}_nonfinite"] = post[where]["nonfinite"]
                row[f"{where}_extremes"] = " ".join(str(int(t[col].sum())) for col in EXT)
                row[f"{where}_by_drop"] = by_drop(t)
                row[f"{where}_plus10_by_drop"] = by_drop(t, "extreme_front_grip_1.1")
        fit_rows.append(row)

starts = pd.DataFrame(starts_rows)
fits = pd.DataFrame(fit_rows)
starts.to_csv(OUT / "stage2_starts.csv", index=False)
fits.to_csv(OUT / "stage2_fits.csv", index=False)
print("\n== Every start ==")
print(starts.round(4).to_string(index=False))
print("\n== Selected fits ==")
print(fits.round(4).T.to_string())
print("extreme columns:", EXT, "; by_drop bins:", BINS)

print("\n== Bias against longitudinal g on the fit frame (deg/s; samples), per rotation and arm ==")
for (k, arm), post in posts.items():
    b = post["fit"]["bias"]
    print(k, arm, " ".join(f"{v:+.2f}" for v in b.pooled), "| samples", " ".join(str(int(v)) for v in b.samples))
for k in (1, 2, 3):
    if (k, REF) in posts:
        print(k, "formula", " ".join(f"{v:+.2f}" for v in posts[(k, REF)]["fit"]["bias_formula"].pooled))

print("\n== Check dates per rotation: RMSE per date averaged over dates, model minus formula, arm minus (0.5,0.5) ==")
for (k, arm), t in checks.items():
    print(f"rotation {k} arm {arm}")
    print(h.daily(t).round(3).to_string())
    print(h.paired(t).round(3).to_string())
    if arm != REF and (k, REF) in checks:
        print("arm minus (0.5,0.5)")
        print(h.paired(t, "sse", "sse", other=checks[(k, REF)]).round(4).to_string())

done = [k for k in (1, 2, 3) if all((k, arm) in checks for arm in ARMS if arm != "0.5,1")]  # (0.5,1) was run on rotation 1 only
print("\n== Pooled over rotations", done, "==")
if done:
    pooled = {arm: pd.concat([checks[(k, arm)] for k in done]) for arm in ARMS if all((k, arm) in checks for k in done)}
    print("arms pooled:", list(pooled))
    per_date = pd.DataFrame({arm: h.per_date(t) for arm, t in pooled.items()})
    per_date["formula"] = h.per_date(pooled[REF], "sse_formula")
    per_date.to_csv(OUT / "stage2_check_per_date.csv")
    print("check dates:", pooled[REF].date.nunique())
    for arm, t in pooled.items():
        print(f"arm {arm}: daily RMSE; model minus formula; steady bias by kind")
        print(h.daily(t).round(3).to_string())
        m = h.paired(t)
        m["plus_2se"] = m["mean"] + 2 * m.se
        print(m.round(3).to_string())
        print(bias(t).round(3).to_string())
        print(bias(t, by=("kind", "period")).round(3).to_string())
    print("formula steady bias by kind")
    print(bias(pooled[REF], "steady_sum_formula").round(3).to_string())
    print("\n== Arm minus (0.5,0.5): per-date paired difference of check RMSE, pooled ==")
    for arm, t in pooled.items():
        if arm == REF:
            continue
        p = h.paired(t, "sse", "sse", other=pooled[REF])
        p["t"] = p["mean"] / p.se
        signs = {kind: "" for kind in KINDS}
        for k in done:
            pk = h.paired(checks[(k, arm)], "sse", "sse", other=checks[(k, REF)])
            for kind in KINDS:
                signs[kind] += "+" if pk["mean"][kind] > 0 else "-"
            p[f"r{k}"] = pk["mean"]
        p["signs"] = pd.Series(signs)
        print("arm", arm)
        print(p.round(4).to_string())
