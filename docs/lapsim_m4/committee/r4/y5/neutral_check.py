"""Y5, before the header: with both switches off this module's simulation equals the harness's, on the 200 turns of rotation 1's
fit frame that peek.py read (h.draw(fit_df, 40, 814).iloc[:200]). Also that the switches change something, that the booked parts
add up, and the wall time of one simulation. No score is computed."""
import sys, time
from pathlib import Path
import numpy as np
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y5model as m
import harness as h, candidate as c

fit_df, _ = h.rotation(h.dev(), 1)
sample = h.draw(fit_df, 40, 814).iloc[:200]
x = {p: np.array([15.0, 0.07, 2.0, 35.0, 1.3, 28.0]) for p in h.periods(sample)}
ref = [h.run(case, x[case.period], c.A) for case in h.prepare(sample, c.A)]
worst = {}
for label, opt in (("neutral", m.NEUTRAL), ("k=0.5", m.options(k=0.5)), ("booking bias 0.65", m.options(booking=True, bias=0.65)), ("booking bias 0.5", m.options(booking=True, bias=0.5))):
    started = time.monotonic()
    cases = m.prepare(sample, opt)
    outs = [m.run(case, x[case.period], opt) for case in cases]
    seconds = time.monotonic() - started
    diff = max(float(np.max(np.abs(a - b))) for a, b in zip(outs, ref))
    same = all(np.array_equal(a, b) for a, b in zip(outs, ref))
    finite = all(np.isfinite(a).all() for a in outs)
    print(f"{label}: max |module - harness| over {len(outs)} turns = {diff:.3g}; identical arrays: {same}; finite: {finite}; {seconds:.1f} s")
m.install()
outs = [h.run(case, x[case.period], c.A) for case in h.prepare(sample, c.A)]
print("installed, called through h.prepare / h.run with c.A: identical arrays:", all(np.array_equal(a, b) for a, b in zip(outs, ref)))
m.uninstall()
ex = m._channels()
gap = 0.0
for r in sample.itertuples():
    demand, b, e, o = m.book(r.turn, *ex[r.window_id])
    gap = max(gap, float(np.max(np.abs(b + e + o - np.maximum(0, -demand)))))
print("booked parts sum to the whole loss: max gap", gap)
for arm in ("V1", "A", "B", "AB"):
    s = m.spec(h.periods(sample), arm)
    print(arm, s["layout"], "lower", s["lower"][-2:], "upper", s["upper"][-2:]); print(np.round(np.array(s["starts"]), 3))
