"""Y6 debugging before the header: at most 200 turns of rotation 1's fit frame (h.draw(fit_df, 16, 1): 192 turns). No check date,
no scored number. Checks: sign, units and coverage of the measured path turn rate; the model's path turn rate against a 0.5 s mean
of yaw + sideslip rate; the module at weight zero against candidate.fit; timing."""
import sys
import time
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, str(Path(__file__).parent))
import y6
from y6 import c, h, merit

fit_df, _ = h.rotation(h.dev(), 1)
sample = h.draw(fit_df, 16, 1)
extra = merit.extra()
print("debug turns", len(sample), "dates", sample.date.nunique(), "cells", sample.groupby(["period", "kind"]).size().to_dict())
assert len(sample) <= 200

# 1. measured path turn rate
S = np.zeros(4); n = bad = 0; ident = []
for r in sample.itertuples():
    turn = r.turn; e = extra.loc[r.window_id]
    p = y6.path_measured(turn, e.lat_g)
    ok = np.isfinite(p); bad += int((~ok).sum()); n += len(p)
    S += [float(turn.yaw[ok] @ p[ok]), float(p[ok] @ p[ok]), float(turn.yaw[ok] @ turn.yaw[ok]), float(((turn.yaw - p)[ok] ** 2).sum())]
    # lat_g against a centred difference of the stored course over 0.5 s (inside the window only)
    t = turn.t; inner = (t - t[0] >= y6.HALF) & (t[-1] - t >= y6.HALF) & ok
    rate = np.degrees((np.interp(t + y6.HALF, t, e.course) - np.interp(t - y6.HALF, t, e.course)) / (2 * y6.HALF))
    lat = np.degrees(np.asarray(e.lat_g) * y6.G / turn.speed)
    if inner.any() and np.isfinite(rate[inner]).all():
        ident.append(float(np.max(np.abs(rate[inner] - lat[inner]))))
print(f"measured path rate: non-finite fixes {bad} of {n}; slope of yaw on path {S[0] / S[1]:.4f}; correlation {S[0] / np.sqrt(S[1] * S[2]):.4f};"
      f" rms yaw {np.sqrt(S[2] / (n - bad)):.2f}, rms (yaw - path) {np.sqrt(S[3] / (n - bad)):.2f} deg/s")
print(f"lat_g * g / speed against the centred 0.5 s difference of course: largest |difference| per turn, median {np.median(ident):.2e}, max {np.max(ident):.2e} deg/s over {len(ident)} turns")
print("minimum speed in the debug turns", round(min(float(tn.speed.min()) for tn in sample.turn), 2), "m/s; fix spacing", round(float(np.median(np.diff(sample.turn[0].t))), 4))

# 2. model path rate, at V1's saved values for rotation 1 (a saved fit; nothing fitted here)
xs = {p: np.asarray(x, dtype=float) for p, x in pd.read_pickle(y6.COMMITTEE / "r2" / "z3" / "eval" / "V1_r1_814.pkl")["xs"].items()}
worst = []; masked = total = 0
for r, case in zip(sample.itertuples(), h.prepare(sample, c.A)):
    out = h.run(case, xs[case.period], c.A)
    model = y6.path_model(case, out)
    measured = y6.path_measured(case.turn, extra.lat_g[r.window_id]); mask = y6.path_mask(case.turn, measured)
    masked += int(mask.sum()); total += len(mask)
    g = case.grid; beta = np.arctan2(out[:, 1], out[:, 0])
    inst = np.rad2deg(out[:, 2] + np.gradient(beta, g))       # yaw + sideslip rate = lateral acceleration over speed
    cum = np.concatenate([[0.0], np.cumsum(0.5 * (inst[1:] + inst[:-1]) * np.diff(g))])
    mean = (np.interp(case.turn.t + y6.HALF, g, cum) - np.interp(case.turn.t - y6.HALF, g, cum)) / (2 * y6.HALF)
    worst.append(float(np.max(np.abs(model - mean)[mask])) if mask.any() else 0.0)
print(f"model path rate against the 0.5 s mean of (yaw + sideslip rate): largest |difference| {max(worst):.3e} deg/s; fixes used by the second part {masked} of {total}")
tr = y6.trace(sample, xs, extra)
print(f"V1 on the debug turns: yaw rms error {np.sqrt(tr.sse.sum() / tr.samples.sum()):.3f}, path rms error {np.sqrt(tr.path_sse.sum() / tr.path_n.sum()):.3f} deg/s,"
      f" yaw rms error on the same fixes {np.sqrt(tr.yaw_sse_masked.sum() / tr.path_n.sum()):.3f}; extremes {int(tr.extreme.sum())}; simulated flags {int(tr.sim_flag.sum())};"
      f" measured flags {int((tr.meas_counter_s >= merit.SLIDE_S).sum())}")
w = merit.windows().set_index("window_id")
print("measured run length equals merit's counter_s on the debug turns:", bool(np.allclose(tr.meas_counter_s.to_numpy(), w.counter_s[tr.window_id].to_numpy())))
ev = h.evaluate(sample, xs, c.A, perturb=False)
print("trace sse equals h.evaluate sse:", bool(np.array_equal(tr.sse.to_numpy(), ev.sse.to_numpy())))

# 3. the module at weight zero against candidate.fit (rear pinned), two starts, 6 evaluations
kw = dict(rear_grip=2.0, rear_stiffness=35.0)
spec = c.pinned(h.periods(sample), c.A, **kw)
two = [spec["starts"][0], spec["starts"][5]]
started = time.monotonic()
ref, _ = c.fit(sample, c.A, loss="score", starts=two, max_nfev=6, workers=1, **kw)
t_ref = time.monotonic() - started
started = time.monotonic()
mine, _ = y6.fit(sample, extra, lam=0.0, stiff_upper=45.0, starts=two, max_nfev=6, **kw)
t_mine = time.monotonic() - started
for a, b in zip(ref, mine):
    print("candidate.fit", round(a["rmse"], 6), a["nfev"], "| y6.fit", round(b["rmse"], 6), b["nfev"], "| theta identical:", bool(np.array_equal(a["theta"], b["theta"])),
          "| objective identical:", a["rmse"] == b["rmse"], "| path part at that point", round(b["path"], 4))
print(f"time: candidate.fit {t_ref:.0f} s, y6.fit {t_mine:.0f} s for 2 starts x 6 evaluations on {len(sample)} turns")

# 4. the two-part path runs (free rear, weight 1), one start, 6 evaluations: code path only
started = time.monotonic()
free, spec = y6.fit(sample, extra, lam=1.0, starts=[c.pinned(h.periods(sample), c.A, None, None, 150.0)["starts"][0]], max_nfev=6)
f = free[0]
print(f"two-part, free rear, 6 evaluations: {time.monotonic() - started:.0f} s; layout {spec['layout']}; objective {f['rmse']:.4f} = yaw {f['yaw']:.4f} + {y6.RATIO:.3f} x path {f['path']:.4f};"
      f" check {f['yaw'] + y6.RATIO * f['path']:.4f}; finite {bool(np.isfinite(f['theta']).all())}; lower {spec['lower']}; upper {spec['upper']}")
