"""Chair. Reading aid: the figure of merit with turns split by whether the driver was on opposite lock (measured signals only)."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))
import harness as h
import candidate as c

KINDS = ["gentle", "medium", "near limit", "direction change", "all"]
pd.set_option("display.width", 250)


def lock(frame):
    rows = []
    for r in frame.itertuples():
        turn = r.turn
        counter = (np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8) & (np.sign(turn.steer) != np.sign(turn.yaw))
        run = best = 0
        for flag in counter:
            run = run + 1 if flag else 0
            best = max(best, run)
        rows.append(dict(window_id=r.window_id, counter_s=best * 0.04, yaw2=float(turn.yaw @ turn.yaw)))
    return pd.DataFrame(rows)


def pct(table, column):
    both = pd.concat([table, table.assign(kind="all")])
    sums = both.groupby(["kind", "date"])[["samples", "yaw2", column]].sum()
    return (100 * np.sqrt(sums[column] / sums.samples).groupby("kind").mean() / np.sqrt(sums.yaw2 / sums.samples).groupby("kind").mean()).reindex(KINDS)


def report(label, t, columns):
    print("\n==", label, "turns", len(t), "dates", t.date.nunique())
    for limit in (0.12, 0.3):
        slide = t.counter_s >= limit
        print(f"opposite lock for {limit} s or more: {int(slide.sum())} turns ({100 * slide.mean():.1f}%), {100 * t.samples[slide].sum() / t.samples.sum():.1f}% of fixes;",
              "by type", t[slide].kind.value_counts().to_dict(), "; dates with one", t[slide].date.nunique())
        for col in columns:
            print(f"   {col}: share of squared error in those turns {100 * t[col][slide].sum() / t[col].sum():.0f}%")
            print(pd.DataFrame({"all turns": pct(t, col), "without them": pct(t[~slide], col), "those turns only": pct(t[slide], col)}).round(1).T.to_string())


dev = h.dev()
ld = lock(dev)
for variant in ("V1", "control"):
    check = pd.concat([pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"{variant}_r{k}_814.pkl")["check"] for k in (1, 2, 3)]).merge(ld, on="window_id")
    report(f"development dates, {variant}", check, ["sse", "sse_formula"] if variant == "V1" else ["sse"])

held = pd.concat([pd.read_pickle(p).drop(columns="sig") for p in sorted((HERE / "chair_only").glob("held_fold*.pkl"))])
lh = lock(held)
csv = pd.read_csv(HERE.parent / "held.csv")
t = csv[csv.arm == "equal"].merge(lh, on="window_id", validate="one_to_one")
report("38 dates, tuned fit from the handoff (equal arm) and formula", t, ["yaw", "simple"])

# two clean example traces: the largest-error opposite-lock turn at Sodegaura and a median direction change
tt = pd.read_pickle(HERE / "chair_target_dc.pkl").merge(ld[["window_id", "counter_s"]], on="window_id")
dc = tt[tt.kind == "direction change"].assign(rmse=lambda d: np.sqrt(d.sse / d.samples))
a = dc[(dc.counter_s >= 0.3) & (dc.circuit == "sodegaura")].sort_values("sse", ascending=False).window_id.iloc[10]
b = dc[dc.counter_s < 0.12].sort_values("rmse").window_id.iloc[int((dc.counter_s < 0.12).sum() // 2)]
frame = dev.set_index("window_id")
fig, axes = plt.subplots(1, 2, figsize=(13, 4.6))
for ax, wid, title in zip(axes, (b, a), ("Car gripping: simulator follows the gyro", "Car sliding: driver on opposite lock, simulator turns the wrong way")):
    row = frame.loc[wid]; turn = row.turn
    k = next(k for k in (1, 2, 3) if row.fold in h.GROUPS[k])
    e = pd.read_pickle(HERE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    case = h.prepare(pd.DataFrame([dict(row, window_id=wid)]), c.A)[0]
    out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
    p = np.interp(turn.t, case.grid, np.rad2deg(out[:, 2]))
    x = turn.t - turn.t[0]
    ax.plot(x, turn.yaw, color="black", lw=2.2, label="Measured (gyro)")
    ax.plot(x, p, color="#1f77b4", lw=1.8, label="Simulated")
    ax.plot(x, turn.steer / 4, color="#ff7f0e", lw=1.2, alpha=0.9, label="Steering wheel angle / 4")
    ax.axhline(0, color="gray", lw=0.6)
    info = dc.set_index("window_id").loc[wid]
    ax.set_title(f"{title}\n{row.circuit}, {row.date}: error {100 * np.sqrt(info.sse / info.yaw2):.0f}% of turn rate", fontsize=10)
    ax.set_xlabel("Seconds"); ax.set_ylabel("Yaw rate, deg/s (steering in deg / 4)"); ax.legend(fontsize=8, frameon=False)
    for side in ("top", "right"):
        ax.spines[side].set_visible(False)
fig.tight_layout(); fig.savefig(HERE / "merit_grip_vs_slide.png", dpi=110)
print("examples", b, a)
