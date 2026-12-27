
import pandas as pd, numpy as np
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
O = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x4/"
s = pd.read_csv(O + "summary.csv"); st = pd.read_csv(O + "starts.csv"); c = pd.read_csv(O + "cross.csv"); p = pd.read_csv(O + "paired.csv")
N = ["ratio", "delay", "rear_grip", "rear_stiff", "fgrip_A", "fstiff_A", "fgrip_B", "fstiff_B", "fgrip_C", "fstiff_C"]
print("budget stops by start index"); print(st[st.status == 0].groupby(["arm", "start"]).size().unstack(fill_value=0))
print("not within 1% by start index"); 
st["best"] = st.groupby("fit").rmse.transform("min")
print(st[st.rmse > 1.01 * st.best].groupby(["arm", "start"]).size().unstack(fill_value=0))
for a, b in (("P96-200", "P96-36"), ("P480-200", "P480-36"), ("ship-200", "ship-36")):
    x = s[s.arm == a].set_index("seed"); y = s[s.arm == b].set_index("seed")
    print(a, b, "max abs diff ratio", (x.ratio - y.ratio).abs().max(), "max rel param", ((x[N] - y[N]).abs() / x[N]).max().max(),
          "objective", (x.objective - y.objective).abs().max(), "gentle", (x.check_gentle - y.check_gentle).abs().max(),
          "all kinds", max((x[f"check_{k}"] - y[f"check_{k}"]).abs().max() for k in ["medium", "near limit", "direction change", "all"]))
ext = [x for x in s if "extreme" in x or ("_ext_" in x and "by_drop" not in x) or "nonfinite" in x]
print(s.groupby("arm", sort=False)[ext].agg(lambda v: " ".join(str(int(i)) for i in v)).T)
print(s.groupby("arm", sort=False)[["check_ext_fgrip+10_by_drop", "train_ext_fgrip+10_by_drop"]].agg(" ".join).T.to_string())
for arm, size in (("P96-200", "96"), ("P480-200", "480"), ("S480-200", "480")):
    m = c[(c.arm == arm) & c.on.str.startswith(size + "/")].pivot(index="seed", columns="on", values="pooled").to_numpy()
    t = m / np.diag(m)[None, :] - 1
    off = t[~np.eye(5, dtype=bool)]
    i = m / np.diag(m)[:, None] - 1
    offi = i[~np.eye(5, dtype=bool)]
    print(arm, "transfer vs the draw's own fit: median %.2f mean %.2f max %.2f min %.2f; inflation median %.2f mean %.2f" % (100*np.median(off), 100*off.mean(), 100*off.max(), 100*off.min(), 100*np.median(offi), 100*offi.mean()), "pairs >=10%:", int((offi >= 0.10).sum()), "pairs >3%:", int((offi > 0.03).sum()))
print(s[["fit", "ratio", "delay", "objective", "own_pooled", "check_gentle", "check_bias_gentle", "check_bias_gentle_se", "train_gentle", "train_bias_gentle"]].round(3).to_string())
g = p[(p.kind == "gentle") & (p.pair == "model-formula")].copy(); g["plus2se"] = g["mean"] + 2 * g.se
print(g.groupby("arm", sort=False).plus2se.agg(["min", "max"]).round(3))
print(g.groupby("arm", sort=False)["mean"].agg(["min", "max"]).round(3))
q = p[(p.pair == "fit-control")].groupby(["arm", "kind"], sort=False)[["mean", "se"]].agg(["min", "max"]).round(3)
print(q.loc[["S480-200", "P480-200", "P96-200"]].to_string())
print(st.groupby("arm").seconds.agg(["sum", "max"]).round(0))
print(s.groupby("arm", sort=False)[["top3_ratio_spread", "top3_max_rel_spread"]].max())
print(s.groupby("arm", sort=False)[N].agg(["min", "max"]).round(3).T.to_string())
