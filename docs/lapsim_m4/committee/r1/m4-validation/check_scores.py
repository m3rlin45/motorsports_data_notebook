
# Uses only already-computed files: docs/lapsim_m4/*.csv and workspace/lapsim/m4/held.csv. No new held-out scores.
import numpy as np, pandas as pd
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 200)
D = "docs/lapsim_m4/"
held = pd.read_csv("workspace/lapsim/m4/held.csv")
rng = np.random.default_rng(0)
print("== paired per-date (model - formula) daily RMSE, by arm and type (exploratory: dates already used for diagnosis) ==")
rows = []
for (arm, kind), g in held.groupby(["arm", "kind"]):
    s = g.groupby("date")[["samples", "yaw", "simple"]].sum()
    n_turns = g.groupby("date").size()
    d = np.sqrt(s.yaw / s.samples) - np.sqrt(s.simple / s.samples)
    boot = [d.sample(len(d), replace=True, random_state=int(rng.integers(1 << 31))).mean() for _ in range(4000)]
    lo, hi = np.percentile(boot, [2.5, 97.5])
    loo = [(d.sum() - x) / (len(d) - 1) for x in d]
    rows.append(dict(arm=arm, kind=kind, dates=len(d), mean=d.mean(), sd=d.std(ddof=1), se=d.std(ddof=1) / np.sqrt(len(d)), ci_lo=lo, ci_hi=hi,
                     loo_min=min(loo), loo_max=max(loo), frac_dates_over_025=(d > 0.25).mean(), turns_per_date_med=n_turns.median(), turns_per_date_min=n_turns.min(),
                     formula_sd=np.sqrt(s.simple / s.samples).std(ddof=1)))
print(pd.DataFrame(rows).round(3).to_string(index=False))
print("\n== gentle, by period and arm: daily RMSE mean (dates) ==")
g = held[held.kind == "gentle"]
s = g.groupby(["arm", "period", "date"])[["samples", "yaw", "simple"]].sum()
r = pd.DataFrame(dict(model=np.sqrt(s.yaw / s.samples), formula=np.sqrt(s.simple / s.samples)))
print(r.groupby(["arm", "period"]).agg(dates=("model", "size"), model=("model", "mean"), formula=("formula", "mean")).round(3).to_string())
print("\n== arm-to-arm paired difference (equal - sample) per date, by type ==")
for kind, g in held.groupby("kind"):
    s = g.groupby(["arm", "date"])[["samples", "yaw"]].sum(); r = np.sqrt(s.yaw / s.samples).unstack(0)
    d = r["equal"] - r["sample"]
    print(f"{kind:17s} mean {d.mean():+.3f} sd {d.std(ddof=1):.3f} se {d.std(ddof=1)/np.sqrt(len(d)):.3f} equal better on {(d<0).sum()}/{len(d)}")
print("\n== days.csv methods (stable control vs curve alt): paired per-date model-formula ==")
days = pd.read_csv(D + "days.csv")
print(days.method.unique(), days.kind.unique())
for (m, k), g in days.groupby(["method", "kind"]):
    for col in ["control", "alt"]:
        d = g[col] - g.simple
        print(f"{m:15s} {k:17s} {col:8s} mean {d.mean():+.3f} sd {d.std(ddof=1):.3f} se {d.std(ddof=1)/np.sqrt(len(d)):.3f} n {len(d)}")
print("\n== flagged-turn base rates (#1140 published) ==")
td = pd.read_csv(D + "M4-turn-diagnostics.csv")
td["flag"] = td.published_extreme_5ms.astype(bool)
print(td.groupby("circuit").agg(turns=("flag", "size"), flagged=("flag", "sum"), dates=("date", "nunique")).to_string())
t = td.groupby(["circuit", "kind", "braking"]).agg(turns=("flag", "size"), flagged=("flag", "sum"), dur=("duration_s", "median"), peak_gyro=("peak_abs_gyro_dps", "median"))
t["rate"] = (t.flagged / t.turns).round(4); print(t.to_string())
t = td.groupby(["circuit", "period"]).agg(turns=("flag", "size"), flagged=("flag", "sum"), dates=("date", "nunique")); t["rate"] = (t.flagged / t.turns).round(4); print(t.to_string())
fl = td[td.flag]
print("flagged by fold:", fl.groupby("fold").size().to_dict(), " by date top:", fl.groupby("date").size().sort_values(ascending=False).head(8).to_dict())
# Sodegaura flagged: which place on the lap? window ids hold a sample index only; use duration as a proxy
print("flagged duration quantiles:", fl.duration_s.quantile([.1,.5,.9]).round(2).to_dict(), " unflagged braking near-limit sodegaura:", td[(~td.flag)&(td.circuit=="sodegaura")&(td.kind=="near limit")&td.braking].duration_s.quantile([.1,.5,.9]).round(2).to_dict())
print("\n== fresh-date inventory (no residuals) ==")
cal = pd.read_csv(D + "M4-calibration.csv"); inf = cal[cal.car == "Inferno 86"]
scored = set(td.date.unique()); print("scored dates:", len(scored))
other = inf[~inf.date.isin(scored)]
print(other[["session_id", "date", "layout", "period", "reason", "gentle", "medium", "near limit", "direction change", "corr", "quality", "slope"]].to_string(index=False))
same = inf[inf.date.isin(scored) & ~inf.layout.isin(["fuji_gp", "tsukuba_2000", "sodegaura"])]
print("sessions on scored dates but other layouts:\n", same[["session_id", "date", "layout", "reason"]].to_string(index=False))
print("last scored date:", max(scored), " dates per period:", td.groupby("period").date.nunique().to_dict(), " per circuit x period:", td.groupby(["period","circuit"]).date.nunique().to_dict())
