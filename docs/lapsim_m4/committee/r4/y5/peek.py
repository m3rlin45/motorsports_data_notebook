"""Y5, before the header: structure of the T1 channels on 200 turns of rotation 1's fit frame (no model, no score)."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
COMMITTEE = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(COMMITTEE / "data"))
import harness as h, merit
pd.set_option("display.width", 220)
fit_df, _ = h.rotation(h.dev(), 1)
sample = h.draw(fit_df, 40, 814).iloc[:200]
ex = merit.extra()
print("GEO", h.GEO, "MU", h.MU, "extra columns", list(ex.columns))
print(ex.dtypes.to_string())
thr, brk, gear, eff, n, bad = [], [], [], [], 0, 0
for r in sample.itertuples():
    e = ex.loc[r.window_id]; t = r.turn
    for name in ("throttle", "brake", "gear"):
        a = e[name]
        if a is None or len(a) != len(t.t) or not np.isfinite(np.asarray(a, float)).all():
            bad += 1; print("bad", r.window_id, name, None if a is None else (len(a), len(t.t), int((~np.isfinite(np.asarray(a, float))).sum())))
    thr.append(np.asarray(e.throttle, float)); brk.append(np.asarray(e.brake, float)); gear.append(np.asarray(e.gear, float)); eff.append(h.effort_of(t)); n += len(t.t)
thr, brk, gear, eff = map(np.concatenate, (thr, brk, gear, eff))
print("turns", len(sample), "fixes", n, "bad channel count", bad, "dt", np.round(np.median(np.diff(sample.turn.iloc[0].t)), 4))
q = [0, .01, .05, .1, .25, .5, .75, .9, .95, .99, 1]
print("throttle quantiles", np.round(np.nanquantile(thr, q), 3))
print("brake quantiles", np.round(np.nanquantile(brk, q), 3))
print("brake: share <=0", np.mean(brk <= 0), "share in (0,0.5]", np.mean((brk > 0) & (brk <= 0.5)), "(0.5,1]", np.mean((brk > 0.5) & (brk <= 1)), "(1,2]", np.mean((brk > 1) & (brk <= 2)), ">2", np.mean(brk > 2))
print("brake histogram below 3 bar", np.histogram(brk[brk < 3], bins=np.arange(-1, 3.01, 0.25)))
print("gear values", dict(zip(*np.unique(np.round(gear[np.isfinite(gear)], 2), return_counts=True))), "nan", int((~np.isfinite(gear)).sum()))
print("throttle histogram", np.histogram(thr[np.isfinite(thr)], bins=[-1, 0, 0.01, 0.02, 0.05, 0.1, 0.2, 0.4, 0.6, 0.8, 0.95, 1.01, 2]))
G = h.G
T = eff + h.CAR_DRAG * np.concatenate([r.turn.speed for r in sample.itertuples()]) ** 2
dec = T < 0
print("effort (g) quantiles", np.round(np.quantile(eff / G, q), 3))
for name, m in (("brake>0.5", brk > 0.5), ("brake<=0.5 thr<0.05", (brk <= 0.5) & (thr < 0.05)), ("brake<=0.5 thr 0.05-0.2", (brk <= 0.5) & (thr >= 0.05) & (thr < 0.2)), ("brake<=0.5 thr>=0.2", (brk <= 0.5) & (thr >= 0.2))):
    print(f"{name}: share of fixes {m.mean():.3f}; of these decelerating after drag {np.mean(dec[m]):.3f}; mean T/g when decelerating {np.mean(T[m & dec]) / G:.3f}; share of all tire deceleration impulse {T[m & dec].sum() / T[dec].sum():.3f}")
print("gear when brake<=0.5 thr<0.05:", dict(zip(*np.unique(np.round(gear[(brk <= 0.5) & (thr < 0.05)]), return_counts=True))))
