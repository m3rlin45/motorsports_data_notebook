"""Z5: compact tables and the numbers behind each verdict, from out/z5.pkl."""
import pickle
from pathlib import Path

import numpy as np
import pandas as pd

pd.set_option("display.width", 260)
pd.set_option("display.max_rows", 500)
pd.set_option("display.max_columns", 60)
S = pickle.load(open(Path(__file__).parent / "out" / "z5.pkl", "rb"))
summary, done = S["summary"], S["done"]


def bias(e, kind, setup, what="bias", frame="bias_check"):
    b = e[frame]
    return float(b[(b.kind == kind) & (b.setup == setup)][what].iloc[0])


rows = []
for arm in done:
    for k in (1, 2, 3):
        e = summary[arm, k]
        rows.append(dict(weights=arm[0], rear=arm[1], curve=arm[2], rot=k, ratio=e["ratio"], fgA=e["muf"][0], fgB=e["muf"][1], fgC=e["muf"][2], rear_grip=e["mur"][0] if arm[1] != "tied" else np.nan,
                         KA=e["K"][0], KB=e["K"][1], KC=e["K"][2], rmse_fit=e["rmse_fit"], rmse_chk=e["rmse_check"], bal_fit=e["bal_fit"], bal_chk=e["bal_check"],
                         **{f"g{s}": bias(e, "gentle", s) for s in "ABC"}, g_all=bias(e, "gentle", "all"), **{f"n{s}": bias(e, "near limit", s) for s in "ABC"}, n_all=bias(e, "near limit", "all"),
                         m_all=bias(e, "medium", "all"), d_all=bias(e, "direction change", "all"), cap_fit=100 * e["capped_fit"], cap_chk=100 * e["capped_check"],
                         cap_near=100 * e["capped_check_kind"]["near limit"], hits=str(e["hits"]), same=f"{e['n_same']}/{e['n_starts']}", nonfinite=e["nonfinite"],
                         **{f"fit_g{s}": bias(e, "gentle", s, frame="bias_fit") for s in "ABC"}, fit_g=bias(e, "gentle", "all", frame="bias_fit"), fit_n=bias(e, "near limit", "all", frame="bias_fit")))
t = pd.DataFrame(rows)
print(t.round(3).to_string(index=False))
num = t.drop(columns=["rot", "hits", "same"]).groupby(["weights", "rear", "curve"], sort=False).mean()
print("\nmeans over rotations")
print(num.round(3).to_string())
print("\nstandard errors of gentle and near-limit bias on check dates (A / B / C), per arm and rotation")
for arm in done:
    print(arm, " | ".join("r%d gentle %s near %s" % (k, "/".join(f"{bias(summary[arm, k], 'gentle', s, 'se'):.2f}" for s in "ABC"), "/".join(f"{bias(summary[arm, k], 'near limit', s, 'se'):.2f}" for s in "ABC")) for k in (1, 2, 3)))


def sel(w, r, c):
    return t[(t.weights == w) & (t.rear == r) & (t.curve == c)].set_index("rot")


def holds(values, test):
    """Rule over rotations: on the mean and in at least two of three."""
    values = np.asarray(values, dtype=float)
    return bool(test(values.mean()) and sum(test(v) for v in values) >= 2)


print("\n===== validation: balanced weights, rear grip 2.0 =====")
for curve in ("tanh", "fourth"):
    a = sel("balanced", "2.0", curve)
    if a.empty:
        continue
    for s in "ABC":
        print(curve, s, "gentle", np.round(a[f"g{s}"].values, 3), "mean", round(a[f"g{s}"].mean(), 3), "inside 0.3:", holds(a[f"g{s}"], lambda v: abs(v) <= 0.3),
              "| near limit", np.round(a[f"n{s}"].values, 3), "mean", round(a[f"n{s}"].mean(), 3), "inside 0.5:", holds(a[f"n{s}"], lambda v: abs(v) <= 0.5))
    out = [[s for s in "ABC" if abs(a[f"n{s}"][k]) > 0.5] for k in (1, 2, 3)]
    both = [all(abs(a[f"g{s}"][k]) <= 0.3 and abs(a[f"n{s}"][k]) <= 0.5 for s in "ABC") for k in (1, 2, 3)]
    print(curve, "setups with near limit outside 0.5, by rotation:", out, "| every setup inside both bounds, by rotation:", both)
print("\n===== physics: pooled tanh, rear grip tied or free, against the control =====")
c = sel("pooled", "2.0", "tanh")
for rear in ("tied", "free"):
    a = sel("pooled", rear, "tanh")
    if a.empty:
        continue
    for s in "AB":
        red = 1 - a[f"g{s}"].abs() / c[f"g{s}"].abs()
        print(rear, s, "gentle control", np.round(c[f"g{s}"].values, 3), "arm", np.round(a[f"g{s}"].values, 3), "reduction of |bias| %", np.round(100 * red.values, 1),
              "of means %", round(100 * (1 - abs(a[f"g{s}"].mean()) / abs(c[f"g{s}"].mean())), 1), "of mean |bias| %", round(100 * (1 - a[f"g{s}"].abs().mean() / c[f"g{s}"].abs().mean()), 1))
    for s in "ABC":
        print(rear, s, "near limit", np.round(a[f"n{s}"].values, 3), "mean", round(a[f"n{s}"].mean(), 3), "inside 0.5:", holds(a[f"n{s}"], lambda v: abs(v) <= 0.5), "(control", np.round(c[f"n{s}"].values, 3), ")")
    print(rear, "law RMSE change %", np.round(100 * (a.rmse_fit / c.rmse_fit - 1).values, 3), "mean", round(100 * (a.rmse_fit / c.rmse_fit - 1).mean(), 3), "| check RMSE change %", np.round(100 * (a.rmse_chk / c.rmse_chk - 1).values, 3),
          "| rear grip", np.round(a.rear_grip.values, 3), "front grips", np.round(a[["fgA", "fgB", "fgC"]].values, 3).tolist())
print("\n===== side question: every arm against the control, gentle |bias| in A and B (% reduction per rotation), law RMSE change % =====")
for arm in done:
    a = sel(*arm)
    print(arm, {s: np.round(100 * (1 - a[f"g{s}"].abs() / c[f"g{s}"].abs()).values, 0).tolist() for s in "AB"}, "rmse fit %", np.round(100 * (a.rmse_fit / c.rmse_fit - 1).values, 2), "check %", np.round(100 * (a.rmse_chk / c.rmse_chk - 1).values, 2),
          "balanced rmse fit %", np.round(100 * (a.bal_fit / c.bal_fit - 1).values, 2))
