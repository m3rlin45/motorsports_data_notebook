"""Z5: build out/z5.pkl and print every table from the saved starts (out/z5_starts.pkl from z5.py, out/z5_starts_more.pkl from z5_more.py)."""
import pickle

import numpy as np
import pandas as pd

from z5 import ARMS, CR, K57, OUT, bias_table, h, predict, rmse, steady_arrays, unpack

pd.set_option("display.width", 250)
pd.set_option("display.max_rows", 500)
results = []
for name in ("z5_starts.pkl", "z5_starts_more.pkl"):
    if (OUT / name).exists():
        results += pickle.load(open(OUT / name, "rb"))["results"]
df = h.dev()
NAMES = h.periods(df)
ROT = {}
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    ROT[k] = dict(fit=steady_arrays(fit_df, NAMES), check=steady_arrays(check_df, NAMES))
done = [arm for arm in ARMS if all(any(r["rot"] == k and r["arm"] == arm for r in results) for k in (1, 2, 3))]
print("arms with saved starts:", done, "\narms not run:", [a for a in ARMS if a not in done])
summary = {}
for arm in done:
    weights, rear, curve = arm
    print(f"\n================ arm: weights {weights}, rear grip {rear}, curve {curve} ================")
    for k in (1, 2, 3):
        fit_s, check_s = ROT[k]["fit"], ROT[k]["check"]
        group = sorted([r for r in results if r["rot"] == k and r["arm"] == arm], key=lambda r: r["cost"])
        best = group[0]
        ratio, muf, cf, mur = unpack(best["theta"], rear)
        pf, capf = predict(fit_s, best["theta"], rear, curve)
        pc, capc = predict(check_s, best["theta"], rear, curve)
        same = [r for r in group if r["cost"] <= best["cost"] * (1 + 1e-4)]
        spread = np.max([r["theta"] for r in same], axis=0) - np.min([r["theta"] for r in same], axis=0)
        hits = h.at_bounds(best["theta"], best["lo"], best["hi"])
        entry = dict(theta=best["theta"], ratio=ratio, muf=muf, cf=cf, mur=mur, K=K57 * ratio * (1 / cf - 1 / CR), rmse_fit=rmse(fit_s, pf), rmse_check=rmse(check_s, pc),
                     bal_fit=rmse(fit_s, pf, True), bal_check=rmse(check_s, pc, True), bias_check=bias_table(check_s, pc, NAMES), bias_fit=bias_table(fit_s, pf, NAMES),
                     capped_fit=float(capf.mean()), capped_check=float(capc.mean()),
                     capped_check_kind={kind: float(capc[check_s["kind"] == kind].mean()) for kind in h.KINDS},
                     hits=hits, n_same=len(same), n_starts=len(group), spread=spread, nonfinite=int((~np.isfinite(pf)).sum() + (~np.isfinite(pc)).sum()), starts=group,
                     budget=sum(r["status"] == 0 for r in group))
        summary[arm, k] = entry
        print(f"-- rotation {k}: {len(same)} of {len(group)} starts within 0.01% of the best objective; spread of their parameters {np.round(spread, 4)}; at bounds (index) {hits}; "
              f"nonfinite {entry['nonfinite']}; starts stopped at the evaluation cap {entry['budget']}")
        for r in group:
            print("    start", r["start"], r["rear_start"], "objective/n", round(2 * r["cost"] / len(fit_s["yaw"]), 6), "nfev", r["nfev"], "status", r["status"], np.round(r["theta"], 4), f"{r['seconds']:.0f}s")
        print(f"   ratio {ratio:.3f} front grip {np.round(muf, 3)} front stiffness {np.round(cf, 2)} rear grip {np.round(mur, 3)} K {np.round(entry['K'], 2)}")
        print(f"   law RMSE fit {entry['rmse_fit']:.4f} check {entry['rmse_check']:.4f}; type-balanced RMSE fit {entry['bal_fit']:.4f} check {entry['bal_check']:.4f}; "
              f"capped fit {100 * entry['capped_fit']:.2f}% check {100 * entry['capped_check']:.2f}% by type {({a: round(100 * b, 2) for a, b in entry['capped_check_kind'].items()})}")
        b = entry["bias_check"]
        print("   steady bias on check dates:\n", b.pivot(index="kind", columns="setup", values="bias").round(3).to_string())
        print("   standard errors:\n", b.pivot(index="kind", columns="setup", values="se").round(3).to_string())
        print("   fit-frame bias:\n", entry["bias_fit"].pivot(index="kind", columns="setup", values="bias").round(3).to_string())
pickle.dump(dict(summary=summary, done=done, names=NAMES), open(OUT / "z5.pkl", "wb"))
