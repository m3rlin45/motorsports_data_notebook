
import numpy as np, pandas as pd
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40); pd.set_option("display.max_rows", 200)
D = "docs/lapsim_m4/"
cal = pd.read_csv(D + "M4-calibration.csv")
print("reasons by car:\n", cal.groupby(["car", "reason"], dropna=False).size().to_string())
inf = cal[cal.car == "Inferno 86"].copy()
print("\nInferno layouts x reason:\n", inf.groupby(["layout", "reason"], dropna=False).size().to_string())
used = inf[inf.reason.astype(str).str.startswith("used")].copy()
used["ratio_implied"] = used["scale"] / (2.57 * 180 / np.pi)
used["rel_slope"] = used.slope * used.yaw_scale  # session slope / installation median
q = lambda s: pd.Series(dict(n=len(s), med=s.median(), q10=s.quantile(.1), q90=s.quantile(.9), sd=s.std()))
for col in ["scale", "ratio_implied", "extra", "tau", "slope", "rel_slope", "delay", "zero", "balance", "corr", "quality"]:
    print(f"\n{col} by period (sessions used):\n", used.groupby("period")[col].apply(q).unstack().round(4).to_string())
print("\nscale by period x layout (median, n):\n", used.groupby(["period", "layout"]).agg(n=("scale", "size"), scale=("scale", "median"), ratio=("ratio_implied", "median"), extra=("extra", "median"), tau=("tau", "median"), slope=("slope", "median"), delay=("delay", "median")).round(3).to_string())
# per-date medians
bd = used.groupby(["period", "date"]).agg(n=("scale", "size"), layout=("layout", "first"), ratio=("ratio_implied", "median"), extra=("extra", "median"), slope=("slope", "median"), delay=("delay", "median"), zero_sd=("zero", "std"), zero=("zero", "median")).round(3)
print("\nper-date:\n", bd.to_string())
print("\ndelay value counts by period:\n", used.groupby("period").delay.value_counts().unstack(0).fillna(0).astype(int).to_string())
