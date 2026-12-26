
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit
pd.set_option("display.width", 250)
w = merit.windows()
out = {}; tabs = {}
for v in ("V1", "V2", "V3", "control"):
    try:
        t = pd.concat([pd.read_pickle(C / "r2" / "z3" / "eval" / f"{v}_r{k}_814.pkl")["check"] for k in (1, 2, 3)])
    except Exception as err:
        print(v, "missing", err); continue
    tabs[v] = t
    m = merit.merit(t)
    out[v] = m.pct
    j = w.merge(t[["window_id", "sse", "extreme", "extreme_front_grip_1.1"]], on="window_id")
    long_ = j[j.counter_s >= 0.3 - 1e-9]; short = j[(j.counter_s >= 0.12 - 1e-9) & (j.counter_s < 0.3 - 1e-9)]
    def M(d):
        s = d.groupby("date")[["samples", "yaw2", "sse"]].sum(); return 100 * np.sqrt(s.sse / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()
    out[v] = pd.concat([m.pct, pd.Series({"runs 0.3 s or more": M(long_), "runs 0.12 to 0.3 s": M(short), "extremes at fit gripping": j.extreme[j.group == "gripping"].sum(), "extremes at fit sliding": j.extreme[j.group == "sliding"].sum(),
                                           "extremes front grip +10% gripping": j["extreme_front_grip_1.1"][j.group == "gripping"].sum(), "extremes front grip +10% sliding": j["extreme_front_grip_1.1"][j.group == "sliding"].sum()})])
print(pd.DataFrame(out).round(1).to_string())
# paired bootstrap V3 minus V1
if "V3" in tabs:
    j = w.merge(tabs["V1"][["window_id", "sse"]], on="window_id").merge(tabs["V3"][["window_id", "sse"]].rename(columns={"sse": "sse3"}), on="window_id")
    rng = np.random.default_rng(3); dates = np.array(sorted(j.date.unique()))
    for name, d in (("all", j), ("gripping", j[j.group == "gripping"]), ("sliding", j[j.group == "sliding"]), ("runs 0.3 s or more", j[j.counter_s >= 0.3 - 1e-9])):
        s = d.groupby("date")[["samples", "yaw2", "sse", "sse3"]].sum()
        r1, r3, y = np.sqrt(s.sse / s.samples), np.sqrt(s.sse3 / s.samples), np.sqrt(s.yaw2 / s.samples)
        diffs = []
        for _ in range(2000):
            p = [x for x in rng.choice(dates, len(dates)) if x in s.index]
            diffs.append(100 * (r3.loc[p].mean() - r1.loc[p].mean()) / y.loc[p].mean())
        print(f"V3 minus V1, {name}: {100 * (r3.mean() - r1.mean()) / y.mean():+.2f} (se {np.std(diffs):.2f})")
    import json
    e = pd.read_pickle(C / "r2" / "z3" / "eval" / "V3_r1_814.pkl"); print("V3 r1 xs", {k: np.round(v, 3).tolist() for k, v in e["xs"].items()})
