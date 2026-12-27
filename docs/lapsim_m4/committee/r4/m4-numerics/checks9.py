
"""m4-numerics, round 4. Read-only, from saved tables of this directory: (1) all-turns figure for a grid of gripping levels and
slide timing errors; (2) replicate pairs also matched on throttle, by turn type with pair counts."""
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250)
dev = h.dev().set_index("window_id"); w = merit.windows().set_index("window_id")
base = pd.read_pickle(HERE / "v1_pred.pkl")
b = pd.DataFrame(dict(window_id=base.window_id, sse=[float(((p - dev.turn[x].yaw) ** 2).sum()) for x, p in zip(base.window_id, base.pred)])).set_index("window_id")
slide = w.index[w.group == "sliding"]; grip = w.index[w.group == "gripping"]
shifted = {}
for shift in (0.04, 0.08, 0.12, 0.2, 0.3):
    shifted[shift] = pd.Series({x: float(((np.interp(dev.turn[x].t - shift, dev.turn[x].t, dev.turn[x].yaw) - dev.turn[x].yaw) ** 2).sum()) for x in slide})
print("H1. all-turns figure. rows: gripping level (V1's gripping error scaled); columns: sliding turns = measured yaw shifted by that many seconds, or V1 as is")
rows = {}
for g in (12.4, 11.0, 10.0, 9.0, 8.0, 6.0):
    row = {}
    for name, s in [("V1 (40.4)", None)] + [(f"{k:.2f} s", v) for k, v in shifted.items()]:
        t = b.copy(); t.loc[grip, "sse"] *= (g / 12.37) ** 2
        if s is not None:
            t.loc[slide, "sse"] = s
        m = merit.merit(t.reset_index()).pct
        row[name] = f"{m['all']:.1f} ({m['sliding']:.0f})"
    rows[f"gripping {g}"] = row
print(pd.DataFrame(rows).T.to_string())

p = pd.read_pickle(HERE / "pairs.pkl"); g = p[p.group == "gripping"]
def tab(d, label):
    out = []
    for kind in ("gentle", "medium", "near limit", "direction change", "all"):
        x = d if kind == "all" else d[(d.kind_a == kind) & (d.kind_b == kind)]
        if len(x) == 0:
            out.append(dict(kind=kind, pairs=0)); continue
        y2 = (x.y2 * x.n).sum()
        out.append(dict(kind=kind, pairs=len(x), dates=x.date.nunique(), v1=100 * np.sqrt((x.e2 * x.n).sum() / y2), notrepeat=100 * np.sqrt(0.5 * (x.de * x.n).sum() / y2),
                        repeat=100 * np.sqrt(max((x.cross * x.n).sum(), 0) / y2), corr=(x.cross * x.n).sum() / (x.e2 * x.n).sum()))
    print("\n" + label); print(pd.DataFrame(out).round(2).to_string(index=False))
tab(g[(g.din < 0.08) & (g.dspeed < 0.02) & (g.dthr < 0.15)], "H2. steering mismatch under 8%, speed under 2%, throttle rms difference under 0.15")
tab(g[(g.din < 0.12) & (g.dspeed < 0.03) & (g.dthr < 0.15)], "H3. steering under 12%, speed under 3%, throttle under 0.15")
tab(g[(g.din < 0.12) & (g.dspeed < 0.03)], "H4. steering under 12%, speed under 3%, throttle not matched")
tab(g[(g.din < 0.2) & (g.dspeed < 0.04) & (g.dthr < 0.2)], "H5. steering under 20%, speed under 4%, throttle under 0.2")

# H6. the same grid when only the fixes from 1 s before to 2 s after the start of the opposing run are the shifted measurement;
# the other fixes of each sliding window keep V1's error, scaled with the gripping level (ordinary error on those windows)
def run_bounds(t):
    counter = (np.abs(t.steer) > 20) & (np.abs(t.yaw) > 8) & (np.sign(t.steer) != np.sign(t.yaw))
    best = run = 0; end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return end - best + 1
pr = base.set_index("window_id").pred
core = {}; outside = {}
for x in slide:
    t = dev.turn[x]; a = run_bounds(t); rel = t.t - t.t[a]; inside = (rel >= -1.0) & (rel <= 2.0); err = pr[x] - t.yaw
    outside[x] = float(err[~inside] @ err[~inside])
    core[x] = {s: float((((np.interp(t.t - s, t.t, t.yaw) - t.yaw)[inside]) ** 2).sum()) for s in (0.0, 0.04, 0.08, 0.12, 0.2, 0.3)}
print("\nH6. as H1, but only the 3 s around each slide are the shifted measurement; the rest of the sliding window keeps V1's error (scaled with the gripping level)")
rows = {}
for g in (12.4, 11.0, 10.0, 9.0, 8.0, 6.0):
    row = {}
    for s in (0.0, 0.04, 0.08, 0.12, 0.2, 0.3):
        t = b.copy(); k = (g / 12.37) ** 2; t.loc[grip, "sse"] *= k
        t.loc[slide, "sse"] = pd.Series({x: outside[x] * k + core[x][s] for x in slide})
        m = merit.merit(t.reset_index()).pct
        row[f"{s:.2f} s"] = f"{m['all']:.1f} ({m['sliding']:.0f})"
    rows[f"gripping {g}"] = row
print(pd.DataFrame(rows).T.to_string())
