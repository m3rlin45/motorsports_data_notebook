
import numpy as np, pandas as pd
from common import *
P = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r1/m4-physics/"
S = pd.read_pickle(P + "samples_fold0.pkl").sort_values(["turn", "k"]).reset_index(drop=True)
S["eff_s"] = S.groupby("turn", sort=False).eff.transform(lambda x: x.rolling(13, center=True, min_periods=1).mean())
r = np.radians(S.yaw)
S["lat"] = S.u * r / G
S["tire_lat"] = (S.u * r * np.cos(S.bank) - G * np.sin(S.bank)) / G
S["help_deg"] = np.degrees(S.bank) * np.sign(r)      # + = bank carries part of the lateral force
S["grade_pct"] = 100 * S.grade
c = S[(-S.eff_s / G > 0.3) & (S.lat.abs() > 0.9)]
print(c.groupby("circuit").agg(n=("u", "size"), help_deg=("help_deg", "mean"), help_p10=("help_deg", lambda x: np.percentile(x, 10)), help_p90=("help_deg", lambda x: np.percentile(x, 90)),
      lat=("lat", lambda x: np.abs(x).mean()), tire_lat=("tire_lat", lambda x: np.abs(x).mean()), grade=("grade_pct", "mean"), dec=("eff_s", lambda x: -x.mean() / G), dvdt=("eff", lambda x: 0)).round(3).to_string())
# corr check of the bank sign with data: steady coasting samples, formula residual in steer vs helpful bank
