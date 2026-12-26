import pandas as pd
st = pd.read_csv("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/x4/starts.csv")
st["best"] = st.groupby("fit").rmse.transform("min")
hi = st[st.start.isin([2, 3, 6, 7])].assign(rel=lambda d: d.rmse / d.best - 1)
print(hi.groupby("arm").agg(nfev_max=("nfev", "max"), rel_max=("rel", "max"), status_min=("status", "min")))
