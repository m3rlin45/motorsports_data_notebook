"""Steady bias by turn type and setup on check dates (average within date, then over dates, with se): steady.csv."""
import pickle
from pathlib import Path

import pandas as pd

OUT = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/z3")
rows = []
for path in sorted((OUT / "eval").glob("*.pkl")):
    with open(path, "rb") as f:
        e = pickle.load(f)
    variant, rot, seed = e["fit"].split("/")
    for frame in ("check", "train"):
        t = e[frame]
        sums = t.groupby(["kind", "period", "date"])[["steady_sum", "steady_n"]].sum()
        sums = sums[sums.steady_n > 0]
        per = (sums.steady_sum / sums.steady_n).groupby(["kind", "period"])
        for (kind, period), bias in per.mean().items():
            rows.append(dict(fit=e["fit"], variant=variant, rotation=int(rot[1:]), seed=int(seed), frame=frame, kind=kind, setup=period[-1],
                             bias=bias, se=per.sem()[(kind, period)], dates=int(per.size()[(kind, period)])))
steady = pd.DataFrame(rows)
steady.to_csv(OUT / "steady.csv", index=False)
pd.set_option("display.width", 250, "display.max_rows", 500)
g = steady[(steady.frame == "check") & (steady.seed == 814) & (steady.kind == "gentle")]
print(g.pivot(index=["variant", "rotation"], columns="setup", values=["bias", "se", "dates"]).round(2).to_string())
v = steady[(steady.frame == "check") & (steady.variant == "V1") & (steady.kind == "gentle")]
print(v.groupby(["rotation", "setup"]).bias.agg(["min", "max"]).round(2).to_string())
