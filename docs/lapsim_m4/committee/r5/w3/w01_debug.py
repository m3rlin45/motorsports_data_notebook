"""W3 debugging before the header: plumbing only, pass / fail, on Y3's 200 debug turns of rotation 1's fit frame (r4/y3/sim/debug.pkl)
with Y3's debug learners (r4/y3/rules/debug_*.pkl). No setting is chosen from this output."""
import time

import numpy as np
import pandas as pd

import w3lib as W
from w3lib import L, S

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
sim = L.load(W.Y3 / "sim" / "debug.pkl")
meta = sim["meta"]
ids = (W.Y3 / "debug_ids.txt").read_text().split("\n")
print("windows", len(meta), "all in Y3's debug list:", bool(meta.window_id.isin(ids).all()), "| fixes", len(sim["r"]))
f = W.feats(sim)
rules = {a: L.load(W.Y3 / "rules" / f"debug_{a}.pkl") for a in ("A0", "B")}
P = {a: W.scores(f, rules[a]["model"], W.COLS[a]) for a in rules}
rng = np.random.default_rng(5)

# 1. nesting: the shape machine at (no ramp, one fix, band 5, no blend) is Y3's machine
bad = tests = 0
for a in P:
    for point in L.GRID:
        o1, h1 = L.apply_rule(sim, f["o"], f["cand"], P[a], *point)
        o2, ap, la = W.run_soft(sim, f, P[a], W.y3_point(point))
        tests += 1
        bad += not (np.array_equal(o1, o2) and np.array_equal(h1, la) and np.array_equal(h1, ap))
print("1. nesting against y3lib._machine:", tests, "points, failures", bad)

# 2. the exit blend against a transcription of physics's e03 lines (oracle, start at the onset)
on = S.onsets()
bad = tests = 0
for k_b in (0, 3, 5, 8):
    out, ap, held = W.oracle(sim, on, k_b)
    for m in meta.itertuples():
        if m.window_id not in on.index:
            continue
        fo = on.loc[m.window_id]
        p = sim["r"][m.start:m.stop]; u = np.maximum(sim["speed"][m.start:m.stop], 8); n = len(p)
        a = int(fo.on); hold = p[a] * u[a] / u; b = int(max(fo.pk, fo.i1)) + 1
        q = p.copy(); q[a:b] = hold[a:b]
        if k_b and b < n:
            j = np.arange(b, min(n, b + k_b)); wgt = 1 - (j - b + 1) / (k_b + 1); q[j] = wgt * hold[j] + (1 - wgt) * p[j]
        tests += 1
        bad += not np.allclose(q, out[m.start:m.stop], rtol=0, atol=1e-12)
print("2. oracle with blend against e03's lines:", tests, "turn x length cases, failures", bad)
# the same blend inside the shape machine: after a latched hold, the k_b fixes follow the same weights
bad = tests = 0
for trial in range(40):
    point = L.GRID[rng.integers(len(L.GRID))]
    k_b = int(rng.choice([3, 5, 8]))
    o0, _, la0 = W.run_soft(sim, f, P["A0"], W.y3_point(point))
    o1, _, la1 = W.run_soft(sim, f, P["A0"], W.y3_point(point, k_b))
    u = np.maximum(sim["speed"], 8.0)
    for m in meta.itertuples():
        la = la0[m.start:m.stop]
        if not la.any():
            continue
        idx = np.flatnonzero(la)
        if not np.array_equal(la, la1[m.start:m.stop]):
            continue                      # a re-entry inside a tail may differ: counted below
        ends = idx[np.r_[np.diff(idx) > 1, True]]
        for e in ends:
            start = e
            while start > 0 and la[start - 1]:
                start -= 1
            # reference of that hold from the output itself: hold x speed is constant
            c0 = o0[m.start + e] * u[m.start + e]
            for j in range(1, k_b + 1):
                i = e + j
                if i >= m.samples or la[i]:
                    break
                want = (1 - j / (k_b + 1)) * c0 / u[m.start + i] + (j / (k_b + 1)) * sim["r"][m.start + i]
                tests += 1
                bad += abs(o1[m.start + i] - want) > 1e-9
print("2b. blend weights inside the shape machine:", tests, "fixes checked, failures", bad)

# 3. ramp: output between V1 and the held rate; a hold applied wherever it is latched
bad = tests = 0
for trial in range(60):
    prm = W.SHAPE_GRID[rng.integers(len(W.SHAPE_GRID))]
    out, ap, la = W.run_soft(sim, f, P["A0"], prm)
    tests += 1
    ramp = ap & ~la
    lo, hi = np.minimum(sim["r"], f["hv"]), np.maximum(sim["r"], f["hv"])
    inside = True
    if prm[6] == 0:                        # without a blend every changed, unlatched fix is a ramp fix
        inside = bool(((out[ramp] >= lo[ramp] - 1e-9) & (out[ramp] <= hi[ramp] + 1e-9)).all())
    bad += not (inside and not (la & ~ap).any() and (prm[3] > 0 or prm[6] > 0 or not ramp.any()))
print("3. ramp bounds and masks:", tests, "points, failures", bad)

# 4. the grid evaluation against the frame machine, y3lib.per_window and merit.merit
t0 = time.monotonic()
point_s, sel = W.select_shape(sim, f, P["A0"], L.merit.merit(L.per_window(sim, sim["r"])).pct.to_dict())
secs = time.monotonic() - t0
w = L.merit.windows().set_index("window_id").loc[meta.window_id]
grip = (w.group == "gripping").to_numpy()
worst = 0.0
for g in rng.integers(len(W.SHAPE_GRID), size=40):
    out, ap, la = W.run_soft(sim, f, P["A0"], W.SHAPE_GRID[g])
    t = L.per_window(sim, out, ap)
    pct = L.merit.merit(t).pct
    worst = max(worst, abs(pct["all"] - sel["all"][g]), abs(pct["gripping"] - sel.gripping[g]), abs(pct["sliding"] - sel.sliding[g]),
                abs(100 * t.fired.to_numpy()[grip].mean() - sel.fire_grip[g]), abs(100 * (np.add.reduceat(la.astype(int), meta.start.to_numpy()) > 0)[grip].mean() - sel.latch_grip[g]))
print(f"4. grid evaluation ({len(sel)} points, {secs:.1f} s) against merit.merit at 40 points: largest difference {worst:.1e} ->", "pass" if worst < 1e-9 else "FAIL")

# 5. subset(): features of a circuit's windows are those of the full frame
circ = W.circuit_of(sim)
bad = 0
for name in W.CIRCUITS:
    sub = W.subset(sim, circ == name)
    fs = W.feats(sub)
    rows = np.concatenate([np.arange(a, b) for a, b in zip(meta.start[circ == name], meta.stop[circ == name])])
    bad += not (np.array_equal(fs["X"], f["X"][rows], equal_nan=True) and np.array_equal(fs["cand"], f["cand"][rows]) and np.array_equal(fs["hv"], f["hv"][rows]))
    print("   ", name, "windows", len(sub["meta"]), "dates", sub["meta"].date.nunique())
print("5. subset by circuit: failures", bad)

# 6. build() end to end on the debug turns (N0 with the shape switched off, A0 with it), and the hard selection against Y3's debug rule
t0 = time.monotonic()
b_n0 = W.build(sim, "N0", 814, shape=False)
b_a0 = W.build(sim, "A0", 814)
same = np.abs(b_a0["selection"][["all", "gripping", "fire_grip"]].to_numpy() - rules["A0"]["selection"][["all", "gripping", "fire_grip"]].to_numpy()).max()
print(f"6. build: {time.monotonic() - t0:.0f} s; A0's out-of-fold selection table against Y3's saved debug rule: largest difference {same:.1e}; point {b_a0['point']} against {rules['A0']['point']}")
pa = b_a0["model"].predict_proba(f["X"][f["cand"]][:, W.COLS["A0"]])[:, 1]
print("   final A0 learner refitted against Y3's saved one, largest score difference:", float(np.abs(pa - P["A0"][f["cand"]]).max()), "| N0 columns:", [L.NAMES[j] for j in range(48) if j in W.COLS["A0"] and j not in W.COLS["N0"]], "removed")

# 7. truncation, both forms, on 60 debug turns x 4 cuts (the turn objects come from rotation 1's fit frame)
fit, _ = L.h.rotation(L.h.dev(), 1)
turns = fit.set_index("window_id").loc[meta.window_id]
xs = L.v1_fit(1, 814)["xs"]
extra = L.merit.extra()
arms = {"A0 hard": (rules["A0"]["model"], W.COLS["A0"], (0.5, 0.3, 3), True, False),
        "A0 shape": (rules["A0"]["model"], W.COLS["A0"], np.array([0.6, 0.4, 3, 0.4, 3, 5.0, 5]), False, False),
        "N0 hard": (b_n0["model"], W.COLS["N0"], (0.5, 0.3, 1), True, False),
        "B shape": (rules["B"]["model"], W.COLS["B"], np.array([0.6, 0.4, 1, 0.2, 6, 10.0, 8]), False, True)}
res = {a: dict(tests=0, fail1=0, fail2=0, worst1=0.0, worst2=0.0, moved3=0, worst3=0.0, held3=0) for a in arms}
worst_same, worst_own, worst_full = 0.0, 0.0, 0.0
for m in meta.sample(60, random_state=1).itertuples():
    turn = turns.loc[m.window_id, "turn"]
    thr = extra.at[m.window_id, "throttle"]
    full = {k: sim[k][m.start:m.stop] for k in L.ARRAYS}
    again, mu = W.simulate_turn(turn, xs[m.period], thr)
    worst_full = max(worst_full, max(float(np.abs(again[k] - full[k]).max()) for k in L.ARRAYS))
    for c in rng.integers(5, m.samples - 1, 4):
        for a, (model, cols, prm, hard, ahead) in arms.items():
            r = W.truncation(turn, xs[m.period], thr, full, m.mu_f, int(c), model, cols, prm, hard, ahead)
            s = res[a]
            s["tests"] += 1; s["fail1"] += not (r[1][0] == 0.0 and r[1][1]); s["fail2"] += not (r[2][0] <= 1e-6 and r[2][1])
            s["worst1"] = max(s["worst1"], r[1][0]); s["worst2"] = max(s["worst2"], r[2][0])
            s["moved3"] += r[3][0] > 1e-6; s["worst3"] = max(s["worst3"], r[3][0]); s["held3"] += not r[3][1]
            worst_same = max(worst_same, r["state2"]); worst_own = max(worst_own, r["state3"])
print("7. one-turn simulation against the saved debug simulation, largest difference of any array:", worst_full)
print("   V1 re-simulated on inputs cut after c + 2, largest difference of its state up to c: on the full turn's grid", worst_same, "| on the grid the harness lays on the cut turn", worst_own)
print(pd.DataFrame(res).T.to_string())
