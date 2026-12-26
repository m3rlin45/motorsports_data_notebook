
"""Y1 pre-header look, inputs and structure only (no yaw comparison, no scored number)."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit, harness as h
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
dev = h.dev(); ex = merit.extra(); w = merit.windows().set_index("window_id")
dev["group"] = dev.window_id.map(w.group); dev["counter_s"] = dev.window_id.map(w.counter_s)
dev["dur"] = [x.t[-1] - x.t[0] for x in dev.turn]
dev["srms"] = [float(np.sqrt(np.mean(x.steer ** 2))) for x in dev.turn]
dev["vmean"] = [float(np.mean(x.speed)) for x in dev.turn]
dev["rot"] = dev.fold.map({f: k for k, fs in h.GROUPS.items() for f in fs})
print(dev.groupby("kind")[["dur", "srms", "vmean"]].describe(percentiles=[.1, .5, .9]).round(1).T.to_string())
print("windows under 2 s:", (dev.dur < 2).sum(), "under 3 s:", (dev.dur < 3).sum(), "by kind", dev[dev.dur < 2].kind.value_counts().to_dict())
print(dev.groupby(["circuit", "period", "rot"]).agg(dates=("date", "nunique"), turns=("window_id", "size")).to_string())
print(dev.groupby(["kind", "group"]).size().unstack().to_string())
br = np.concatenate([ex.brake[i] for i in dev.window_id]); th = np.concatenate([ex.throttle[i] for i in dev.window_id])
print("brake bar quantiles of nonzero", np.quantile(br[br > 0.5], [.5, .9, .95, .99]).round(1), "share > 0.5 bar", (br > 0.5).mean().round(3), "throttle quantiles", np.quantile(th, [.1, .5, .9, .99]).round(2))
g = np.concatenate([ex.gear[i] for i in dev.window_id]); r = np.concatenate([ex.rpm[i] for i in dev.window_id])
print("gear values", np.unique(g, return_counts=True), "rpm quantiles", np.quantile(r, [.01, .5, .99]))
print("bank/grade None:", sum(x.bank is None for x in dev.turn), sum(x.grade is None for x in dev.turn))
print("long runs", (dev.counter_s >= 0.3 - 1e-9).sum(), ((dev.counter_s >= 0.12 - 1e-9) & (dev.counter_s < 0.3 - 1e-9)).sum())
