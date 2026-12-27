"""Y3 debugging before the header: plumbing and the causality test, on the 200 debug turns of rotation 1's fit frame only."""
import time

import numpy as np
import pandas as pd

import y3lib as L

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
sim = L.load(L.HERE / "sim" / "debug.pkl")
meta = sim["meta"]
print("windows", len(meta), "fixes", len(sim["r"]), "| throttle missing in", int(np.isnan(sim["thr"]).sum()), "fixes")
w = L.merit.windows().set_index("window_id").loc[meta.window_id]
print("groups", w.group.value_counts().to_dict(), "kinds", w.kind.value_counts().to_dict())
t0 = time.monotonic()
X, cand, hv, o = L.features(sim)
print(f"features {time.monotonic() - t0:.2f} s; candidate fixes {int(cand.sum())} ({100 * cand.mean():.1f}%); in turns: {int((np.add.reduceat(cand.astype(int), meta.start.to_numpy()) > 0).sum())}")
print("NaN share per column (candidates):", {L.NAMES[j]: round(float(np.isnan(X[cand][:, j]).mean()), 3) for j in range(48) if np.isnan(X[cand][:, j]).any()})
print(pd.DataFrame(X[cand], columns=L.NAMES).describe().T[["min", "50%", "max"]].round(2).to_string())

# causality: recompute on truncated inputs
rng = np.random.default_rng(0)
bad = {"A": 0, "B": 0, "machine": 0}
tests = 0
for m in meta.sample(60, random_state=0).itertuples():
    sl = slice(m.start, m.stop)
    arr = {k: sim[k][sl] for k in ("steer", "speed", "r", "v", "fyf", "fxr", "fyr", "bank", "grade", "thr")}
    full = L._features(*arr.values(), m.mu_f, L.SHARE, L.G, L.WIN, L.AHEAD, L.HOLD_MIN, L.GAP_MIN)
    p = rng.random(m.samples)
    out_full, held_full = L._machine(arr["r"], arr["speed"], full[3], full[1], p, 0.5, 0.3, 3)
    for i in rng.integers(5, m.samples, 6):
        tests += 1
        cut = {k: v[: i + 1] for k, v in arr.items()}
        part = L._features(*cut.values(), m.mu_f, L.SHARE, L.G, L.WIN, L.AHEAD, L.HOLD_MIN, L.GAP_MIN)
        same = np.array_equal(part[0][:, :38], full[0][: i + 1, :38], equal_nan=True) and np.array_equal(part[1], full[1][: i + 1]) and np.array_equal(part[2], full[2][: i + 1]) and np.array_equal(part[3], full[3][: i + 1])
        bad["A"] += not same
        o2, h2 = L._machine(cut["r"], cut["speed"], part[3], part[1], p[: i + 1], 0.5, 0.3, 3)
        bad["machine"] += not (np.array_equal(o2, out_full[: i + 1]) and np.array_equal(h2, held_full[: i + 1]))
        # arm B: steering known to i + AHEAD, everything else to i
        j = min(m.samples, i + 1 + L.AHEAD)
        cutb = {k: (v[:j] if k == "steer" else np.r_[v[: i + 1], np.full(j - i - 1, 1e6)]) for k, v in arr.items()}
        partb = L._features(*cutb.values(), m.mu_f, L.SHARE, L.G, L.WIN, L.AHEAD, L.HOLD_MIN, L.GAP_MIN)
        bad["B"] += not np.array_equal(partb[0][: i + 1], full[0][: i + 1], equal_nan=True)
print("causality tests", tests, "failures", bad)

# the label, the learner, the operating point, the scoring helpers
y, wgt, b = L.labels(sim, hv, cand)
print("labels: positive", int(y.sum()), "of", len(y), "| weight quantiles", np.quantile(wgt, [.5, .9, .99]).round(0).tolist())
rules = {}
for arm in ("A0", "A1", "B"):
    t0 = time.monotonic()
    rules[arm] = L.build_rule(sim, arm, 814)
    print(f"   {time.monotonic() - t0:.1f} s")
    print(rules[arm]["selection"].round(2).to_string())
table = L.per_window(sim, sim["r"]).rename(columns={"sse": "sse_V1"})
print("sse identical to the simulation's:", np.allclose(table.sse_V1, meta.sse, rtol=1e-12))
for arm, rule in rules.items():
    rule = dict(rule, point=(0.5, 0.3, 1))
    out, held, p, cand2, hv2, o2 = L.score_rule(sim, rule)
    t = L.per_window(sim, out, held)
    table["sse_" + arm] = t.sse.to_numpy(); table["fired_" + arm] = t.fired.to_numpy()
    print(arm, "in-sample at (0.5, 0.3, 1): fired", int(t.fired.sum()), "turns; held fixes", int(held.sum()))
fig = L.figure(table.rename(columns={"sse_V1": "sse"}))
print(fig.round(2).to_string())
m = L.merit.merit(table.rename(columns={"sse_V1": "sse"}))
cols = ["sse_V1", "sse_A0", "sse_A1", "sse_B"]
dates, sums = L.date_sums(table, cols)
mine = pd.DataFrame({name: L.pct_of(a) for name, a in sums.items()}, index=cols).T
print("identity resample against merit.merit (V1 column):", float(np.abs(mine.loc[L.ROWS, "sse_V1"].to_numpy() - m.pct[L.ROWS].to_numpy()).max()))
print("extra rows against figure():", float(np.abs(mine.loc[L.EXTRA_ROWS, "sse_V1"].to_numpy() - fig.pct[L.EXTRA_ROWS].to_numpy()).max()))
bs = L.bootstrap(table, cols, resamples=200)
print(bs[bs.row.isin(["all", "sliding"])].round(2).to_string())
runs = [L.flag_run(sim["steer"][m.start:m.stop], sim["yaw"][m.start:m.stop]) for m in meta.itertuples()]
print("flag run length agrees with merit.windows():", int(np.isclose([r[2] for r in runs], w.counter_s.to_numpy()).sum()), "of", len(runs))
