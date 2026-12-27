
import pandas as pd
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
t = pd.read_csv("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/z2/tables/part_ii_profile.csv")
print(list(t.columns))
cols = [c for c in t.columns if c.startswith("margin") or c in ("rotation", "arm", "rear_stiff", "bounds", "objective") or "x_" in c]
print(t[cols].round(3).to_string())
