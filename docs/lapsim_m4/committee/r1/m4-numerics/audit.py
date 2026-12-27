"""Convergence audit of the saved fits. No simulation. Reads docs/lapsim_m4/*.csv only."""
import numpy as np, pandas as pd
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 200)
D = "docs/lapsim_m4/"
bal = pd.read_csv(D + "M4-balanced.csv"); bal = bal[bal.arm != "shared"].drop(columns="window_id")
X = [f"x{i}" for i in range(10)]
lo = np.array([3.0, 0.0, 0.6, 3.0] + [0.6, 3.0] * 3); hi = np.array([30.0, 0.3, 2.0, 45.0] + [2.0, 45.0] * 3)
def atb(x): return (np.abs(x - lo) < 1e-3 * (hi - lo)) | (np.abs(x - hi) < 1e-3 * (hi - lo))
for arm, g in bal.groupby("arm"):
    print("==", arm, "status counts", g.status.value_counts().to_dict(), "fcalls==36:", int((g.fcalls >= 36).sum()), "of", len(g))
    print("   optimality quantiles", g.optimality.quantile([0, .25, .5, .75, 1]).round(1).tolist())
    best = g.loc[g.groupby("fold").training_loss.idxmin()]
    print("   selected: status", best.status.tolist(), "fcalls", best.fcalls.tolist())
    print("   selected optimality", best.optimality.round(1).tolist())
    nb = np.array([atb(r[X].to_numpy(float)) for _, r in g.iterrows()])
    print("   starts with param at bound, per param x0..x9:", nb.sum(0).tolist(), " any:", int(nb.any(1).sum()))
    # parameter spread among starts within 1% of best
    rows = []
    for fold, f in g.groupby("fold"):
        f = f.sort_values("training_loss"); near = f[f.training_loss <= 1.01 * f.training_loss.iloc[0]]
        sp = (near[X].max() - near[X].min())
        rows.append(dict(fold=fold, n_within1pct=len(near), **{k: sp[k] for k in X}, best=f.training_loss.iloc[0], worst=f.training_loss.iloc[-1]))
    print(pd.DataFrame(rows).round(3).to_string(index=False))
    # correlation across all near-best starts between ratio and K = ratio*57.3*(1/cf-1/cr)
    g = g.copy()
    for p, (mu, cf) in zip("ABC", [("x4", "x5"), ("x6", "x7"), ("x8", "x9")]):
        g["K" + p] = g.x0 * 57.2958 * (1 / g[cf] - 1 / g.x3)
        g["af" + p] = g.x0 * 57.2958 / g[cf]
    g["ar"] = g.x0 * 57.2958 / g.x3
    g["scale"] = g.x0 * 2.57 * 57.2958
    print(g.loc[g.groupby("fold").training_loss.idxmin(), ["fold", "training_loss", "x0", "x1", "x2", "x3", "scale", "KA", "KB", "KC", "ar"]].round(3).to_string(index=False))

for name in ["M4-refit.csv", "M4-curve.csv"]:
    t = pd.read_csv(D + name)
    print("==", name, list(t.columns)[:12])
    if "status" in t:
        print("  status", t.status.value_counts().to_dict(), "nfev>=36", int((t.nfev >= 36).sum()), "of", len(t), "selected status", t[t.selected].status.tolist())
        print("  optimality quantiles", t.optimality.quantile([0, .25, .5, .75, 1]).round(1).tolist(), "selected", t[t.selected].optimality.round(0).tolist())
        print(t[t.selected][["fold", "rmse", "x0", "x1", "x2", "x3", "x4", "x5", "x6", "x7", "x8", "x9"]].round(3).to_string(index=False))
    else:
        s = t[t.selected]
        print(s[[c for c in t.columns if c.startswith("fitted") or c == "fold"]].round(3).to_string(index=False))

cal = pd.read_csv(D + "M4-calibration.csv")
c = cal[(cal.car == "Inferno 86") & cal.reason.astype(str).str.startswith("used")]
c = c.assign(ratio_implied=c["scale"] * np.pi / 180 / 2.57)
print("== formula per session (full-data, session-specific yaw slope), by period")
print(c.groupby("period")[["scale", "ratio_implied", "extra", "tau", "slope", "delay", "balance"]].agg(["median", "std", "count"]).round(3).to_string())
print(c.groupby(["period", "layout"])[["scale", "ratio_implied", "extra", "tau", "slope"]].median().round(3).to_string())
