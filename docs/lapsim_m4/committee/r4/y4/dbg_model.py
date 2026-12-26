"""Y4 debugging before the header, on the same 192 turns of rotation 1's fit frame as dbg_inputs.py.
1. Known answer: with s0 = 1e9 the module's state arrays equal harness.run's exactly (V1's saved rotation-1 values).
2. Smoke: a few evaluations of one start; the s0 column of the Jacobian is not zero. No merit number is produced."""
import sys, time
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).parent
sys.path.insert(0, str(HERE))
import y4
from y4 import h, c
fit1, _ = h.rotation(h.dev(), 1)
s = h.draw(fit1, 16, 4)
t0 = time.monotonic()
dev = y4.load(rotations=(1,))
print("slip tables", round(time.monotonic() - t0), "s")
xs = pd.read_pickle(y4.COMMITTEE / "r2/z3/eval/V1_r1_814.pkl")["xs"]
plain = y4._h_prepare(s, c.A)
worst = 0.0
for cal in (1, 2):
    opt = y4.options(y4.S0_OFF, cal, 1)
    mine = y4.prepare(s, opt)
    t0 = time.monotonic()
    for a, b in zip(plain, mine):
        x6 = np.asarray(xs[a.period], dtype=float)
        ref = y4._h_run(a, x6, c.A)
        out = y4.run(b, x6, opt)
        worst = max(worst, float(np.max(np.abs(out - ref))))
        assert np.array_equal(out, ref)
    print("calibration", cal, "max |module - harness| over", len(s), "turns:", worst, "| two sims per turn in", round(time.monotonic() - t0, 1), "s")
# through the rebound harness: evaluate() gives the same sse as the plain harness
base = h.evaluate(s, xs, c.A, perturb=False)
y4.install()
again = h.evaluate(s, xs, y4.options(y4.S0_OFF, 2, 1), perturb=False)
print("evaluate through the rebound harness, max |sse difference|:", float((base.sse - again.sse).abs().max()))
# the cut is felt: at s0 = 0.05 the output differs
opt = y4.options(0.05, 2, 1)
mine = y4.prepare(s, opt)
diff = [float(np.max(np.abs(y4.run(b, np.asarray(xs[b.period], dtype=float), opt)[:, 2] - y4._h_run(a, np.asarray(xs[a.period], dtype=float), c.A)[:, 2]))) for a, b in zip(plain, mine)]
print("s0 = 0.05: turns whose yaw differs from V1:", int(np.sum(np.array(diff) > 0)), "of", len(s), "| finite:", bool(np.isfinite(diff).all()))
# slip sanity on these turns (inputs only)
T = y4.TABLES[1]
for cal in (1, 2):
    sl = np.concatenate([T.slip[cal][w] for w in s.window_id]); lv = np.concatenate([T.live[cal][w] for w in s.window_id])
    print("calibration", cal, "live share", round(float(lv.mean()), 3), "slip quantiles 1/5/50/95/99%", np.round(np.quantile(sl[lv], [.01, .05, .5, .95, .99]), 3), "held nonzero fixes", int(((~lv) & (sl != 0)).sum()))
print("calibration 1 cells", {k: (round(v, 1), T.n1[k]) for k, v in sorted(T.ratio1_cell.items())}, "gear fallback", {k: round(v, 1) for k, v in T.ratio1_gear.items()})
print("calibration 2 cells", len(T.ratio2_cell), "of", len(T.n2), "session-gear cells; sessions with a constant", len(T.session_constant))
# smoke fit: 6 evaluations of start 0, calibration 2
t0 = time.monotonic()
r, sp = y4.fit_start(s, 2, 1, 0, max_nfev=6)
print("smoke fit", round(time.monotonic() - t0), "s; nfev", r["nfev"], "njev", r["njev"], "start", np.round(r["start"], 3), "theta", np.round(r["theta"], 4))
print("starts", [list(np.round(x[:4], 3)) for x in sp["starts"]]); print("lower", sp["lower"]); print("upper", sp["upper"]); print("layout", sp["layout"])
