import pandas as pd, numpy as np
pd.set_option("display.width", 250, "display.max_columns", 60, "display.max_rows", 500)
O = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/z3/"
s = pd.read_csv(O + "summary.csv"); m = pd.read_csv(O + "margins.csv"); st = pd.read_csv(O + "starts.csv")
a = s[s.variant != "control"]
print("max |own_score - objective|", (a.own_score - a.objective).abs().max(), "control |own_pooled - objective|", (s[s.variant == "control"].own_pooled - s[s.variant == "control"].objective).abs().max())
print("status counts", st.groupby([st.fit.str.split("/").str[0], "status"]).size().to_dict(), "max nfev", st.groupby(st.fit.str.split("/").str[0]).nfev.max().to_dict())
v1 = s[s.variant == "V1"].set_index(["rotation", "seed"]).objective
for v in ("V2", "V3"):
    o = s[s.variant == v].set_index(["rotation", "seed"]).objective
    r = (o / v1.reindex(o.index) - 1) * 100
    print(v, "objective vs V1 on the same draw, %: min", r.min().round(3), "max", r.max().round(3), "mean", r.mean().round(3))
v2 = s[s.variant == "V2"].copy()
v2["min_front"] = v2[["front_stiffness_A", "front_stiffness_B", "front_stiffness_C"]].min(axis=1)
v2["twice"] = 2 * v2.min_front
print(v2[["fit", "rear_stiffness", "min_front", "twice", "rear_under_twice_front", "rear_at_most_45", "objective"]].round(2).to_string())
print(a.pivot(index=["variant", "seed"], columns="rotation", values="bias_gentle").round(3).to_string())
print(a.pivot(index=["variant", "seed"], columns="rotation", values="bias_se_gentle").round(3).to_string())
print(a.pivot(index=["variant", "seed"], columns="rotation", values="rear_grip").round(3).to_string())
print(a.pivot(index=["variant", "seed"], columns="rotation", values="ratio").round(3).to_string())
print(a.pivot(index=["variant", "seed"], columns="rotation", values="check_gentle").round(3).to_string())
print(a.groupby("variant")[["delay", "front_grip_A", "front_grip_B", "front_grip_C", "front_stiffness_A", "front_stiffness_B", "front_stiffness_C", "w1_other_rel_max", "b3_other_rel_max", "w1_ratio_rel", "w1_grip_raw_max", "w1_delay_raw"]].agg(["min", "max"]).round(4).T.to_string())
print(m.groupby(["variant", "kind"], sort=False)[["mean", "se", "plus2se"]].agg(["min", "max"]).round(3).to_string())
ext = [c for c in s if "_ext_" in c and "by_drop" not in c and "any" not in c]
print(s.groupby("variant")[ext + ["check_nonfinite", "train_nonfinite"]].sum().T.to_string())
print(s[s.variant == "control"][["fit", "margin_gentle", "margin_se_gentle", "bias_gentle", "bias_se_gentle", "within_1pct"]].round(3).to_string())
c3 = st[st.fit == "control/r3/814"].sort_values("rmse")[["start", "rmse", "nfev", "status", "ratio", "delay", "rear_grip", "rear_stiffness", "front_grip_A", "front_grip_B", "front_grip_C"]]
print(c3.round(3).to_string())
vc = [c for c in s if c.startswith("vs_control_") and "_se_" not in c]
print(a.groupby(["variant", "rotation"])[vc].mean().round(3).to_string())
