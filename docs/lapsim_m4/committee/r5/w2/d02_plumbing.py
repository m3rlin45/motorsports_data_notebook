"""W2 debugging before the header: plumbing of the three state machines, the sweep, the selection and the truncation test,
on Y3's saved debug simulation (200 turns of rotation 1's fit frame) only. No check frame and no full fit frame is read."""
import time
import numpy as np
import pandas as pd
import w2lib as W
L = W.L

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
sim = L.load(W.Y3 / "sim" / "debug.pkl")
t0 = time.monotonic(); fr = W.Frame(sim); print(f"prep {time.monotonic() - t0:.2f} s; windows {len(fr.meta)}, fixes {len(fr.r)}, dates {len(fr.dates)}")
X, cand, hv, o = L.features(sim)
print("held rate equals Y3's:", bool(np.array_equal(fr.h, hv)), "| reference equals Y3's:", bool(np.array_equal(fr.o, o)),
      "| Y3 candidate equals mine:", bool(np.array_equal(cand, (fr.s != 0) & (np.abs(fr.h) >= W.HOLD_MIN) & (fr.gap >= W.GAP_MIN))))
# RP's machine against Y3's _machine with the rule's truth as the score
p = np.array([12.0, 200.0, 8.0, 1.0, 3.0])
out, st = fr.apply("RP", p)
ind = (fr.s != 0) & (np.abs(fr.h) >= p[0]) & (fr.gap >= p[2]) & ((fr.dfall >= p[1] * W.U_REF ** 2) | (fr.s * fr.steer < 0)) & (fr.du >= -p[3])
out2, held2 = L.apply_rule(sim, o, ind, ind.astype(float), 0.5, 0.5, 3)
print("RP equals Y3's machine fed the rule's truth:", bool(np.array_equal(out, out2) and np.array_equal(st != 0, held2)))
# fast figure against merit.merit, and the sweep against apply
for arm in ("RN", "RP", "R0"):
    pts = W.points(arm)
    t0 = time.monotonic(); dsse, fired = fr.sweep(arm, pts); dt = time.monotonic() - t0
    sel = W.select(fr, arm, pts, dsse, fired)
    rng = np.random.default_rng(0)
    worst = 0.0
    for q in rng.integers(0, len(pts), 5):
        out, st = fr.apply(arm, pts[q])
        t = W.per_window(fr, out, st)
        m = L.merit.merit(t).pct
        worst = max(worst, abs(m["all"] - sel["table"]["all"].iloc[q]), abs(m["gripping"] - sel["table"]["gripping"].iloc[q]),
                    abs(100 * t.fired.to_numpy()[fr.grip].mean() - sel["table"]["fire_grip"].iloc[q]))
    base = L.merit.merit(W.per_window(fr, fr.r, np.zeros(len(fr.r), np.int8))).pct
    print(f"{arm}: {len(pts)} points, sweep {dt:.1f} s, windows that can change {len(fr.loosest(arm))}; sweep against merit.merit, largest difference {worst:.2e};"
          f" base {sel['base_all']:.3f} (merit {base['all']:.3f}); points active anywhere {int((sel['table'].fire_grip + sel['table'].fire_slide > 0).sum())}; qualifying {sel['qualifying']}; point {sel['point']}")
# truncation: every machine recomputed on arrays cut at a fix must give the same output up to the cut
rng = np.random.default_rng(1)
pick = {"RN": np.array([0.8, 40.0, 0.5, 1.3, 5.0, 5.0]), "RP": np.array([12.0, 200.0, 8.0, 1.0, 1.0]), "R0": np.array([8.0])}
full = {arm: fr.apply(arm, p) for arm, p in pick.items()}
bad, tests = {a: 0 for a in pick}, 0
for m in fr.meta.sample(60, random_state=0).itertuples():
    for i in rng.integers(5, m.samples, 5):
        tests += 1
        cut = {k: (v[m.start:m.start + i + 1] if k != "meta" else None) for k, v in sim.items()}
        cut["meta"] = pd.DataFrame([dict(window_id=m.window_id, date=m.date, kind=m.kind, period=m.period, samples=i + 1, start=0, stop=i + 1, mu_f=m.mu_f)])
        f2 = W.Frame(cut)
        for arm, p in pick.items():
            o2, s2 = f2.apply(arm, p)
            bad[arm] += not (np.array_equal(o2, full[arm][0][m.start:m.start + i + 1]) and np.array_equal(s2, full[arm][1][m.start:m.start + i + 1]))
print("truncation tests", tests, "failures", bad, "| fixes active at the test points:", {a: int((full[a][1] != 0).sum()) for a in pick})
