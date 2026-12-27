
"""m4-validation, round 4. Read-only checks on saved development tables: what the figure's rows resolve. No fit, no held-out file."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows()
t = pd.read_pickle(C / "chair_target_dc.pkl")[["window_id", "sse", "sse_formula", "sse_shift_gain", "sse_gain", "sse_nobias", "n_cross", "sse_cross"]]
ctrl = pd.concat([pd.read_pickle(C / "r2" / "z3" / "eval" / f"control_r{k}_814.pkl")["check"] for k in (1, 2, 3)])[["window_id", "sse"]].rename(columns={"sse": "sse_ctrl"})
t = w.merge(t, on="window_id").merge(ctrl, on="window_id")
COLS = {"V1": "sse", "control": "sse_ctrl", "formula": "sse_formula", "oracle": "sse_shift_gain"}
ROWS = {"all": lambda d: d, **{k: (lambda d, k=k: d[d.kind == k]) for k in merit.KINDS}, "gripping": lambda d: d[d.group == "gripping"], "sliding": lambda d: d[d.group == "sliding"]}

def per_date(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return np.sqrt(s[col] / s.samples), np.sqrt(s.yaw2 / s.samples)

def M(d, col):
    r, y = per_date(d, col)
    return 100 * r.mean() / y.mean()

print("== figure, check dates"); print(pd.DataFrame({n: {r: M(f(t), c) for r, f in ROWS.items()} for n, c in COLS.items()}).round(1).to_string())
print("dates in each row:", {r: f(t).date.nunique() for r, f in ROWS.items()})

# bootstrap over dates (the figure's unit), paired for differences
rng = np.random.default_rng(4)
dates = np.array(sorted(t.date.unique()))
tabs = {r: {n: per_date(f(t), c) for n, c in COLS.items()} for r, f in ROWS.items()}
boot = {r: {n: [] for n in COLS} for r in ROWS}
for _ in range(2000):
    pick = rng.choice(dates, len(dates))
    for r in ROWS:
        for n in COLS:
            rm, ym = tabs[r][n]
            idx = [d for d in pick if d in rm.index]
            boot[r][n].append(100 * rm.loc[idx].mean() / ym.loc[idx].mean())
rows = {}
for r in ROWS:
    b = {n: np.array(v) for n, v in boot[r].items()}
    rows[r] = {"V1 se": b["V1"].std(), "V1 5%": np.percentile(b["V1"], 5), "V1 95%": np.percentile(b["V1"], 95), "control-V1": (b["control"] - b["V1"]).mean(), "se(control-V1)": (b["control"] - b["V1"]).std(),
               "formula-V1": (b["formula"] - b["V1"]).mean(), "se(formula-V1)": (b["formula"] - b["V1"]).std()}
print("== bootstrap over 27 dates"); print(pd.DataFrame(rows).T.round(2).to_string())

# leave one date out
loo = {r: [M(f(t[t.date != d]), "sse") for d in dates] for r, f in ROWS.items()}
print("== V1 leaving one date out: min, max:", {r: (round(min(v), 1), round(max(v), 1)) for r, v in loo.items()})

# sliding row: what the date average does
sl = t[t.group == "sliding"]
g = sl.groupby("date").agg(turns=("sse", "size"), fixes=("samples", "sum"), sse=("sse", "sum"), yaw2=("yaw2", "sum"))
g["rmse"] = np.sqrt(g.sse / g.fixes); g["rms"] = np.sqrt(g.yaw2 / g.fixes); g["pct"] = 100 * g.rmse / g.rms
print("== sliding turns per date"); print(g.round(1).to_string())
print("sliding row: date mean (figure)", round(M(sl, "sse"), 1), "| pooled over fixes", round(100 * np.sqrt(sl.sse.sum() / sl.yaw2.sum()), 1),
      "| dates with 5 or fewer sliding turns:", int((g.turns <= 5).sum()), "of", len(g), "holding", int(g.turns[g.turns <= 5].sum()), "of", int(g.turns.sum()), "turns")
for lim in (1, 5, 10):
    keep = g.index[g.turns > lim]
    print(f"  sliding row on dates with more than {lim} sliding turns ({len(keep)} dates): {M(sl[sl.date.isin(keep)], 'sse'):.1f}")
print("all row pooled over fixes instead of date mean:", round(100 * np.sqrt(t.sse.sum() / t.yaw2.sum()), 1), "| gripping pooled", round(100 * np.sqrt(t.sse[t.group == 'gripping'].sum() / t.yaw2[t.group == 'gripping'].sum()), 1))
allr, ally = per_date(t, "sse")
share = t.assign(sl=t.group == "sliding").groupby("date").apply(lambda d: d.samples[d.sl].sum() / d.samples.sum())
print("per-date all-turns pct: min %.1f median %.1f max %.1f; rank correlation with the date's share of sliding fixes: %.2f" % ((100 * allr / ally).min(), (100 * allr / ally).median(), (100 * allr / ally).max(), (allr / ally).corr(share, method="spearman")))
print(pd.DataFrame({"pct": (100 * allr / ally).round(1), "slide_share_pct": (100 * share).round(1), "circuit": t.groupby("date").circuit.first()}).sort_values("pct").to_string())

# flag threshold
print("== threshold of the flag (run of yaw opposing steering), V1")
for lim in (0.04, 0.08, 0.12, 0.16, 0.2, 0.3, 0.6):
    s = t.counter_s >= lim - 1e-9
    print(f"  {lim:.2f} s: {int(s.sum())} turns, {100 * t.samples[s].sum() / t.samples.sum():.1f}% of fixes, {100 * t.sse[s].sum() / t.sse.sum():.0f}% of squared error; sliding {M(t[s], 'sse'):.1f} gripping {M(t[~s], 'sse'):.1f}; formula sliding {M(t[s], 'sse_formula'):.1f} gripping {M(t[~s], 'sse_formula'):.1f}; oracle gripping {M(t[~s], 'sse_shift_gain'):.1f}; swing>8 share {100 * (t.swing[s] > 8).mean():.0f}%")
for lim in (5, 8, 12):
    s = t.swing > lim
    print(f"  swing > {lim} deg: {int(s.sum())} turns, {100 * t.sse[s].sum() / t.sse.sum():.0f}% of squared error; those {M(t[s], 'sse'):.1f}, the rest {M(t[~s], 'sse'):.1f}; flagged at 0.12 s among them {100 * (t.counter_s[s] >= 0.12).mean():.0f}%")
dc = t[t.kind == "direction change"]
print("== direction changes: flag rate by period and circuit")
print((100 * dc.assign(f12=dc.counter_s >= 0.12, f30=dc.counter_s >= 0.3, sw8=dc.swing > 8).groupby("period")[["f12", "f30", "sw8"]].mean()).round(1).to_string())
print((100 * dc.assign(f12=dc.counter_s >= 0.12, f30=dc.counter_s >= 0.3, sw8=dc.swing > 8).groupby("circuit")[["f12", "f30", "sw8"]].mean()).round(1).to_string())
mid = t[(t.counter_s >= 0.12) & (t.counter_s < 0.3)]
print("0.12 to 0.3 s group:", len(mid), "turns,", round(100 * mid.sse.sum() / t.sse.sum(), 1), "% of squared error; pct", round(M(mid, 'sse'), 1), "; formula", round(M(mid, 'sse_formula'), 1), "; oracle", round(M(mid, 'sse_shift_gain'), 1))
