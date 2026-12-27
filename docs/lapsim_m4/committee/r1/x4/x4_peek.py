
import pandas as pd, numpy as np, json
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
O = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x4/"
s = pd.read_csv(O + "summary.csv"); st = pd.read_csv(O + "starts.csv"); c = pd.read_csv(O + "cross.csv"); p = pd.read_csv(O + "paired.csv"); sd = pd.read_csv(O + "steady.csv")
cols = ["fit", "finite"] + [x for x in s if "extreme" in x or "_ext_" in x or "nonfinite" in x]
print(s[cols].iloc[22:].to_string())
print("own score vs objective, S480:"); print(s[s.arm == "S480-200"][["fit", "objective", "own_score", "own_pooled"]])
print("max |own_pooled - objective| pooled arms", (s[s.arm != "S480-200"].own_pooled - s[s.arm != "S480-200"].objective).abs().max())
print("max |own_score - objective| S480", (s[s.arm == "S480-200"].own_score - s[s.arm == "S480-200"].objective).abs().max())
for fid in ["P96-200/816", "P96-200/818", "ship-200/814", "P480-200/818", "S480-200/818", "P96-36/815", "P480-36/814", "ship-36/814"]:
    print(fid); print(st[st.fit == fid].sort_values("cost")[["start", "rmse", "nfev", "status", "ratio", "delay", "rear_grip", "rear_stiff", "fgrip_A", "fstiff_A", "fgrip_B", "fstiff_B", "fgrip_C", "fstiff_C", "seconds"]].round(3).to_string())
for arm, size in (("P96-200", "96"), ("P480-200", "480"), ("S480-200", "480")):
    m = c[(c.arm == arm) & c.on.str.startswith(size + "/")].pivot(index="seed", columns="on", values="pooled")
    print(arm, "pooled RMSE: rows = fit seed, columns = draw"); print(m.round(3).to_string())
print(c[(c.arm == "ship-200")][["on", "pooled"]].round(3).to_string())
print(c[(c.arm == "control")][["on", "pooled"]].round(3).to_string())
print(p[p.fit == "control/814"].round(3).to_string())
print(p[(p.pair == "model-formula") & (p.kind == "gentle")][["fit", "mean", "sd", "se", "below"]].round(3).to_string())
print(sd[(sd.fit == "control/814")].round(3).to_string())
print("status counts by arm"); print(st.groupby(["arm", "status"]).size().unstack(fill_value=0))
print("nfev by arm"); print(st.groupby("arm").nfev.describe().round(1))
print("seconds total", st[st.arm != "control"].seconds.sum())
print("starts within 1% by arm"); print(s.groupby("arm", sort=False).starts_within_1pct.apply(list))
s2 = s[s.arm.isin(["P96-200", "P480-200", "S480-200"])]
print(s2.groupby("arm")[["train_samples_rmse", "check_samples_rmse"]].agg(["min", "max", "mean"]).round(3))
print(s2.groupby("arm")[["check_bias_gentle"]].agg(["min", "max", "mean", "std"]).round(3))
