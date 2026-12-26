"""Y5: the report's tables as markdown, from the csv and json files y5_report.py wrote (formatting only). Prints fragments."""
import json
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
rows = pd.read_csv(HERE / "rows_814.csv")
gate = pd.read_csv(HERE / "gate_814.csv")
fits = pd.read_csv(HERE / "fits_814.csv")
kills = json.loads((HERE / "kills_814.json").read_text())
ORDER = list(dict.fromkeys(rows.row))
LABEL = {"all": "All", "gentle": "Gentle", "medium": "Medium", "near limit": "Near limit", "direction change": "Direction change", "gripping": "Gripping", "sliding": "Sliding",
         "runs of 0.3 s or more": "Runs of 0.3 s or more", "runs of 0.12 to 0.3 s": "Runs of 0.12 to 0.3 s", "direction change, flagged": "Direction change, flagged",
         "direction change, unflagged": "Direction change, unflagged"}
at = rows.set_index(["row", "arm"])


def signed(v, digits=2):
    return f"{v:+.{digits}f}"


print("#T1 figure with interval, arm minus V1 with interval")
print("| Row | Turns | Dates | V1 | A | A minus V1 | B | B minus V1 |")
print("|---|---:|---:|---|---|---|---|---|")
for name in ORDER:
    v, a, b = at.loc[(name, "V1")], at.loc[(name, "A")], at.loc[(name, "B")]
    print(f"| {LABEL[name]} | {int(v.turns)} | {int(v.dates)} | {v.figure:.2f} ({v.lo:.1f} to {v.hi:.1f}) | {a.figure:.2f} ({a.lo:.1f} to {a.hi:.1f}) | {signed(a.minus_V1)} ({signed(a.d_lo)} to {signed(a.d_hi)}) "
          f"| {b.figure:.2f} ({b.lo:.1f} to {b.hi:.1f}) | {signed(b.minus_V1)} ({signed(b.d_lo)} to {signed(b.d_hi)}) |")
print("\n#T2 pooled value, per-date RMSE difference, rotations")
print("| Row | Pooled V1 / A / B | A: RMSE difference per date, deg/s (se; dates below zero) | B: same | V1 by rotation | A by rotation | B by rotation |")
print("|---|---|---|---|---|---|---|")
for name in ORDER:
    v, a, b = at.loc[(name, "V1")], at.loc[(name, "A")], at.loc[(name, "B")]
    rot = lambda r: f"{r.r1:.2f} / {r.r2:.2f} / {r.r3:.2f}"
    diff = lambda r: f"{r.rmse_diff:+.3f} ({r.rmse_diff_se:.3f}; {100 * r.dates_below:.0f}%)"
    print(f"| {LABEL[name]} | {v.pooled:.2f} / {a.pooled:.2f} / {b.pooled:.2f} | {diff(a)} | {diff(b)} | {rot(v)} | {rot(a)} | {rot(b)} |")
print("\n#T3 gate")
print("| Type | Dates | Formula, deg/s | V1 margin (se) | A margin (se) | B margin (se) | A by rotation | B by rotation |")
print("|---|---:|---:|---|---|---|---|---|")
g = gate.set_index(["type", "arm"])
for name in dict.fromkeys(gate.type):
    v, a, b = g.loc[(name, "V1")], g.loc[(name, "A")], g.loc[(name, "B")]
    rot = lambda r: f"{r.r1:+.2f} / {r.r2:+.2f} / {r.r3:+.2f}"
    print(f"| {LABEL[name]} | {int(v.dates)} | {v.formula:.3f} | {v.margin:+.3f} ({v.se:.3f}) | {a.margin:+.3f} ({a.se:.3f}) | {b.margin:+.3f} ({b.se:.3f}) | {rot(a)} | {rot(b)} |")
print("\n#T4 fits")
print("| Fit | Objective | Evaluations | Stop | Starts within 1% | At budget | At bounds | Ratio | Delay, s | Front grip A / B / C | Front stiffness A / B / C | New value | New value over the eight starts | Largest relative range over starts within 1% |")
print("|---|---:|---:|---:|---:|---:|---|---:|---:|---|---|---:|---|---:|")
for r in fits.itertuples():
    arm = r.fit.split("/")[0]
    new = "" if arm == "V1" else (f"bias {r.bias:.3f}" if arm == "A" else f"k {r.k:.3f}")
    over = "" if arm == "V1" else (r.bias_all8 if arm == "A" else r.k_all8)
    print(f"| {r.fit} | {r.objective:.4f} | {r.nfev} | {r.status} | {r.within_1pct} of 8 | {r.at_budget} | {r.bounds} | {r.ratio:.3f} | {r.delay:.4f} | {r.front_grip_A:.3f} / {r.front_grip_B:.3f} / {r.front_grip_C:.3f} "
          f"| {r.front_stiffness_A:.2f} / {r.front_stiffness_B:.2f} / {r.front_stiffness_C:.2f} | {new} | {over} | {100 * r.within1pct_max_rel_range:.1f}% |")
print("\n#T7 physics table")
for arm in ("V1", "A", "B"):
    t = pd.read_csv(HERE / f"bias_{arm}_814.csv", index_col=0)
    if arm == "V1":
        print("| Arm | Lateral g | " + " | ".join(t.columns) + " |"); print("|---|---|" + "---:|" * len(t.columns))
    for band, r in t.iterrows():
        print(f"| {arm} | {band} | " + " | ".join("" if np.isnan(x) else f"{x:+.2f}" for x in r) + " |")
print("\n#T6 numerics cuts")
for title in ("phase", "lateral_g", "steering_rate_x_wheel_slip", "phase_x_lateral_g"):
    t = pd.read_csv(HERE / f"cuts_{title}_814.csv")
    keys = [c for c in t.columns if c in ("phase", "latband", "fast", "slipping")]
    print(f"-- {title}")
    print("| " + " | ".join(keys) + " | Fixes, % | Share of squared error V1 / A / B, % | % of rms yaw V1 / A / B | Gain V1 / A / B |"); print("|" + "---|" * len(keys) + "---:|---|---|---|")
    for r in t.itertuples(index=False):
        d = r._asdict() if hasattr(r, "_asdict") else dict(zip(t.columns, r))
        d = dict(zip(t.columns, r))
        print("| " + " | ".join(str(d[k]) for k in keys) + f" | {d['fixes%']:.1f} | {d['V1 sse%']:.1f} / {d['A sse%']:.1f} / {d['B sse%']:.1f} | {d['V1 pct']:.1f} / {d['A pct']:.1f} / {d['B pct']:.1f} "
              f"| {d['V1 gain']:.3f} / {d['A gain']:.3f} / {d['B gain']:.3f} |")
print("\n#kills"); print(json.dumps({a: {k: v for k, v in d.items() if k != "rows"} for a, d in kills.items()}, indent=1))
