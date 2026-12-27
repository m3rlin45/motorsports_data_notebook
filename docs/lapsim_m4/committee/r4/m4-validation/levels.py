
"""m4-validation, round 4. Saved per-turn table of V1 (chair_target_dc.pkl): how much of the per-turn retiming and rescaling gain is
one offset per session or per date (a calibration matter) and how much is turn by turn. Also the sizing grid. No fit, no simulation."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
C = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(C / "data"))
import merit
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
w = merit.windows()
t = w.merge(pd.read_pickle(C / "chair_target_dc.pkl").drop(columns=["date", "circuit", "kind", "period", "samples", "yaw2"]), on="window_id")
t["sid"] = t.window_id.str.split(":").str[0]
SH = [c for c in t.columns if c.startswith("shift_")]
ROWS = {"all": t.index == t.index, **{k: t.kind == k for k in merit.KINDS}, "gripping": t.group == "gripping", "sliding": t.group == "sliding"}

def M(d, col):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()

def level_shift(key, sub=None):
    base_ = t if sub is None else t[sub]
    best = base_.groupby(key)[SH].sum().idxmin(axis=1)
    col = t[key].map(best)
    out = np.array([t.at[i, c] if isinstance(c, str) else t.at[i, "sse"] for i, c in zip(t.index, col)])
    return out, best.str.replace("shift_", "").astype(float)

t["sse_shift_sid"], bs = level_shift("sid", t.group == "gripping")      # offset chosen on the session's gripping turns
t["sse_shift_date"], bd = level_shift("date", t.group == "gripping")
print("best offset per session (s), chosen on gripping turns: quartiles", bs.quantile([0, .25, .5, .75, 1]).round(2).tolist(), "| sd", round(bs.std(), 3), "| sessions", len(bs))
print("best offset per date: quartiles", bd.quantile([0, .25, .5, .75, 1]).round(2).tolist(), "| sd", round(bd.std(), 3))
per = t.groupby("sid").period.first()
print("by setup period, median offset per session:", bs.groupby(per).median().round(3).to_dict(), "| sd within period:", bs.groupby(per).std().round(3).to_dict())
for key in ("sid", "date"):
    g = t[t.group == "gripping"].groupby(key)[["pp", "py"]].sum(); gain = g.py / g.pp
    gg = t[key].map(gain)
    t[f"sse_gain_{key}"] = t.yaw2 - 2 * gg * t.py + gg * gg * t.pp
    print(f"one gain per {key}, chosen on gripping turns: quartiles", gain.quantile([0, .25, .5, .75, 1]).round(3).tolist(), "| sd", round(gain.std(), 3))
cols = {"V1": "sse", "one shift per session": "sse_shift_sid", "one shift per date": "sse_shift_date", "one gain per session": "sse_gain_sid", "one gain per date": "sse_gain_date",
        "shift per turn": "sse_shift", "gain per turn": "sse_gain", "shift and gain per turn": "sse_shift_gain"}
print(pd.DataFrame({n: {r: M(t[m], c) for r, m in ROWS.items()} for n, c in cols.items()}).round(1).to_string())
# half-sample check of the per-session offset: choose on odd turns, score on even turns
odd = (t.groupby("sid").cumcount() % 2 == 1)
best = t[odd & (t.group == "gripping")].groupby("sid")[SH].sum().idxmin(axis=1)
col = t.sid.map(best)
t["sse_shift_half"] = [t.at[i, c] if isinstance(c, str) else t.at[i, "sse"] for i, c in zip(t.index, col)]
ev = t[~odd]
print("per-session offset chosen on odd turns, scored on even turns: gripping", round(M(ev[ev.group == "gripping"], "sse_shift_half"), 1), "against", round(M(ev[ev.group == "gripping"], "sse"), 1), "| all", round(M(ev, "sse_shift_half"), 1), "against", round(M(ev, "sse"), 1))
# sizing grid
cur_g, cur_s = M(t[t.group == "gripping"], "sse"), M(t[t.group == "sliding"], "sse")
grid = {}
for g in (cur_g, 11.5, 11, 10.5, 10, 9, 8.5, 8):
    grid[f"gripping {g:.1f}"] = {f"sliding {s:.0f}": round(M(t.assign(v=t.sse * np.where(t.group == "sliding", (s / cur_s) ** 2, (g / cur_g) ** 2)), "v"), 1) for s in (cur_s, 35, 30, 25, 20, 15, 10)}
print(pd.DataFrame(grid).T.to_string())
# the same with only the long runs helped (0.3 s or more), short runs left as they are
long_ = t.counter_s >= 0.3 - 1e-9
for f in (1.0, 0.75, 0.5, 0.25):
    print(f"runs of 0.3 s or more scaled to {f:.2f} of their error, rest unchanged: all {M(t.assign(v=t.sse * np.where(long_, f * f, 1.0)), 'v'):.1f}, sliding row {M(t[t.group == 'sliding'].assign(v=lambda d: d.sse * np.where(d.counter_s >= 0.3 - 1e-9, f * f, 1.0)), 'v'):.1f}")
dcg = t[(t.kind == "direction change") & (t.group == "gripping")]
print("direction changes without the flag:", len(dcg), "turns, V1", round(M(dcg, "sse"), 1), "oracle", round(M(dcg, "sse_shift_gain"), 1), "| flagged direction changes", int(((t.kind == "direction change") & (t.group == "sliding")).sum()), "| flagged other types", t[(t.group == "sliding") & (t.kind != "direction change")].kind.value_counts().to_dict())
