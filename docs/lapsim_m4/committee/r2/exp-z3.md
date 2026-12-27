# Experiment Z3: rehearsal of the provisional candidate against the freeze rule

## 1. Header (written before any run; frozen)

Experimenter x4 (m4-x4), round 2, commit 81f33cfaea31, 8 worker processes, wall-time aim 60 minutes (the chair's message).
Written 2026-12-25 before any Python was run for Z3.

**Question.** Does the provisional candidate (load exponents 0.5, score-matched loss, 40 turns per cell, max_nfev 200, tanh, shipped
inputs) meet every checkable item of the three freeze rules (section 5 of r2/m4-numerics.md, m4-physics.md, m4-validation.md), and
which rear-axle rule does: V1 rear grip 2.0 and rear stiffness 35 both fixed (seeds 814 to 818); V2 rear grip 2.0 fixed, rear
stiffness fitted, all stiffness upper bounds 150 (seeds 814 to 816); V3 rear grip fitted in shipped bounds, rear stiffness fixed 35
(seeds 814 to 816). Rotations 1 to 3, `h.draw(fit_df, 40, seed)`, `c.fit(sample, c.A, loss="score", ...)`, its 8 starts.

**Predictions (copied from the slate; by amendment numerics's apply to V1 and V2, physics's to V3).**
- Numerics: gentle margin plus two se at most +0.20; near-limit and direction-change margins plus two se below 0; gentle steady
  bias at most +0.35 in every rotation; no extreme; ratio range over seeds at most 0.3; sd of gentle check RMSE at most 0.03.
- Physics: pooled gentle margin between -0.10 and +0.10 with rotation 3 below +0.25; 8 of 8 starts agree. V3 is held to zero
  extremes at +-10% on every seed.

**Kills (slate and amendments).** K1: gentle margin plus two se above +0.25 for every variant. K2: any extreme at +-10% in every
variant. Either: no candidate from this family. K3 (validation, V1): sd over seeds of any type's margin above 0.035 deg/s.
Reported, not a kill: gentle mean above +0.25 in two rotations. A variant with any extreme at the fit or at +-10% on any frame is
"not a pass". If a variant was not run, K1 and K2 are "not decidable", not "not fired".

**Controls.** (a) Round 1's standard fit `h.fit(h.draw(fit_df, 20, 814), h.SHIPPED)` on each rotation; rotation 1 must give loss
3.335, rear grip 2.000, rear stiffness 45.000. (b) V1 on rotation 1, seed 814 must reproduce candidate.py's reference: objective
2.6119 on 8 of 8 starts, ratio 15.71. If (a) on rotation 1 or (b) fails, nothing else is run and the chair is told.

**Definitions fixed now.**
- Selected fit: the start with the lowest objective. Judged seed: 814; other seeds are reported and any differing verdict is noted.
- Margin of a type: per-date RMSE of the model minus the formula's (formula refitted on the rotation's fit frame) on each rotation's
  check frame; the per-date differences of the three rotations are concatenated (27 dates) and the mean and se are over the dates
  having that type. Per-rotation means, se and signs beside it.
- Gentle steady bias: `steady_sum / steady_n` of gentle check turns per date, averaged over the rotation's check dates.
- Extremes: `h.evaluate` on the whole fit frame and the whole check frame, at the fit and with ratio and front grip x0.9 and x1.1.
- Over seeds, per rotation: ratio range and sd (n - 1) of gentle check RMSE; "met" only if all three rotations hold. V1 is judged
  over its five seeds, with seeds 814 to 816 beside it. Sd over seeds of a type's margin (K3): judged on the 27-date margin; the
  per-rotation sd is reported beside it.
- Starts: ranges over the best three and over all starts within 1% of the best objective, as relative range (max - min) / mean and
  as raw range, read against each rule's thresholds (numerics 1% ratio, 5% others; physics 3%; validation ratio 1%, grips 0.05,
  stiffnesses 10%, delay 0.010 s, at least 4 of 8 within 1%, selected start not at the budget, i.e. status not 0).
- "8 of 8 starts agree" (V3): all 8 starts within 1% of the best objective, with every fitted parameter within 3% across them, on
  seed 814 in every rotation.
- Selection screen "changes no choice": the selected start stops on tolerance and has no extreme on the fit frame at the fit or +-10%.

**Order and stop rule.** Controls; V1 (seed 814 on rotations 1, 2, 3, then 815, ... 818); V2; V3, same order. No new
(variant, seed) group starts after about 40 minutes of run time; what was not run is listed in section 7 as "not run".
**Not done.** No held-out or chronological score, no folds 5 and 9, no edit to harness.py or candidate.py, no tuning, no commits.

---
(Everything below this line was written after the runs.)

## 2. Verdicts

Judged on seed 814; the range over seeds is in brackets, and no verdict differs by seed. Margins are model minus formula over the
27 check dates (26 for near limit and direction change: one rotation-2 date has neither), deg/s. Triples are rotations 1 / 2 / 3. Everything in the slate was run.

| # | Prediction (by) | V1: rear grip 2.0, rear stiffness 35 | V2: rear grip 2.0, rear stiffness fitted to 150 |
|---|---|---|---|
| N1 | Gentle margin plus two se at most +0.20 (numerics) | **met**: -0.014 +/- 0.056 = +0.098 (+0.088 to +0.119) | **met**: -0.038 +/- 0.053 = +0.067 (to +0.085) |
| N2 | Near-limit and direction-change margins plus two se below 0 | **met**: -0.339 and -0.692 (worst -0.322, -0.676) | **met**: -0.314 and -0.704 (worst -0.296, -0.696) |
| N3 | Gentle steady bias at most +0.35 in every rotation | **not met**: +0.06 / +0.64 / +0.55 (all seeds: r2 0.61 to 0.70, r3 0.55 to 0.62) | **not met**: +0.05 / +0.59 / +0.54 |
| N4 | No extreme | **met**: 0 in 15 fits | **met**: 0 in 9 fits |
| N5 | Ratio range over seeds at most 0.3 | **not met** on five seeds: 0.34 / 0.17 / 0.31 (seeds 814 to 816: 0.20 / 0.15 / 0.12) | **met**: 0.18 / 0.18 / 0.11 |
| N6 | Sd of gentle check RMSE at most 0.03 | **met**: 0.010 / 0.024 / 0.014 | **not met**: 0.011 / 0.035 / 0.012 |

| # | Prediction (physics), V3: rear grip fitted, rear stiffness 35 | Numbers | Verdict |
|---|---|---|---|
| P1 | Pooled gentle margin between -0.10 and +0.10, rotation 3 below +0.25 | -0.039, rotation 3 +0.077 (seeds 815, 816: -0.025, -0.037; +0.104, +0.083) | **met** |
| P2 | 8 of 8 starts agree | 8 of 8 within 1% in 9 of 9 fits; largest parameter range over the 8 starts 0.9% | **met** |
| P3 | Zero extremes at +-10% on every seed | front grip +10%, check frame 74 / 60 / 42 (814), 105 / 63 / 0 (815), 175 / 89 / 0 (816); fit frame 79 / 94 / 132, 139 / 118 / 1, 248 / 223 / 1 | **not met**: V3 is "not a pass" |

Kills. **K1 not fired**: gentle margin plus two se is +0.098 (V1), +0.067 (V2), +0.066 (V3), none above +0.25. **K2 not fired**: V1
and V2 have no extreme. **K3 not fired** (V1, five seeds): sd of the 27-date margin 0.009 / 0.004 / 0.006 / 0.010 (gentle / medium /
near limit / direction change); per rotation the largest is 0.024 (gentle, rotation 2). Reported, not a kill: no fit has a gentle
mean above +0.25 in any rotation (largest +0.151, V1 seed 815, rotation 2).

## 3. Results

**Controls.** Rotation 1's standard fit reproduces 3.335, rear grip 2.000, rear stiffness 45.000 on 8 of 8 starts. Rotations 2 and 3:
loss 3.522 and 3.939, both rear values on their upper bounds; 6 of 8 and 8 of 8 starts within 1% (rotation 3 holds two basins 0.5%
apart whose front grip C differs by 0.14). Control extremes at front grip +10%: 3 / 0 / 11 on check frames, 5 / 4 / 9 on fit frames.
V1 on rotation 1, seed 814 reproduces candidate.py: 2.6119 on 8 of 8 starts, ratio 15.712. Each A fit's objective recomputed from
the evaluation table equals the optimizer's within 3e-13. No nonfinite value anywhere.

**Margins, seed 814, 27 check dates: mean +/- se (plus two se).** Seeds move the means by at most 0.03.

| Fit | Gentle | Medium | Near limit | Direction change | All | Gentle by rotation |
|---|---|---|---|---|---|---|
| control | +0.245 +/- 0.087 (+0.419) | +0.112 +/- 0.086 (+0.285) | -0.245 +/- 0.074 (-0.097) | -0.823 +/- 0.112 (-0.599) | -0.357 +/- 0.057 | +0.03 / +0.41 / +0.37 |
| V1 | -0.014 +/- 0.056 (+0.098) | -0.198 +/- 0.046 (-0.106) | -0.422 +/- 0.042 (-0.339) | -0.824 +/- 0.066 (-0.692) | -0.500 +/- 0.029 | -0.19 / +0.10 / +0.12 |
| V2 | -0.038 +/- 0.053 (+0.067) | -0.190 +/- 0.046 (-0.097) | -0.400 +/- 0.043 (-0.314) | -0.843 +/- 0.070 (-0.704) | -0.502 +/- 0.030 | -0.20 / +0.04 / +0.11 |
| V3 | -0.039 +/- 0.053 (+0.066) | -0.189 +/- 0.048 (-0.094) | -0.455 +/- 0.039 (-0.376) | -0.841 +/- 0.069 (-0.703) | -0.515 +/- 0.032 | -0.20 / +0.06 / +0.08 |

Per-rotation se of the gentle margin is 0.06 to 0.12. Check RMSE, seed 814, V1 against formula: gentle 1.163 / 1.198 / 1.076
against 1.355 / 1.099 / 0.956. V1 minus control, gentle, per-date paired: -0.223 +/- 0.071 / -0.310 +/- 0.085 / -0.250 +/- 0.052
(over two se, same sign in 3 of 3); direction change +0.154 +/- 0.065 / +0.009 +/- 0.071 / -0.256 +/- 0.207.

**Fitted values (range over all fits of the variant).**
- V1: ratio 15.19 to 15.71, delay 57 to 80 ms, front grip 1.20 to 1.36 / 1.25 to 1.32 / 1.38 to 1.44 (A / B / C), front stiffness 26.4
  to 30.6 / 28.5 to 30.1 / 22.7 to 23.8; objective 2.51 to 2.87.
- V2: ratio 15.32 to 15.73, delay 68 to 91 ms, rear stiffness 41.8 / 85.5 / 42.6 (seed 814), 51.8 / 55.2 / 65.3 (815), 81.1 / 70.9 /
  48.4 (816); front stiffness 31.0 to 57.3 / 34.3 to 53.5 / 25.7 to 37.6. Objective below V1's on the same draw by 0.03% to 0.52%.
- V3: ratio 15.26 to 15.66, delay 53 to 76 ms, rear grip 1.48 / 1.44 / 1.43 (814), 1.44 / 1.42 / 1.52 (815), 1.40 / 1.42 / 1.53 (816).
  Objective below V1's by 0.36% to 0.93%.

**Freeze-rule items** (N, P, V = numerics, physics, validation rule; item number after the letter). Fits: V1 15, V2 9, V3 9.

| Item | V1 | V2 | V3 |
|---|---|---|---|
| Bounds: no fitted value within 0.5% (N1, P2, V1) | holds | holds | holds |
| Extremes at the fit and +-10%, both frames; nonfinite (N2, P3, V2) | 0 | 0 | **fails**: front grip +10% only, 608 on check frames and 1,035 on fit frames, at least 1 in every fit |
| All starts stop on tolerance; selected not at budget (N3, V3) | 120 of 120, at most 10 evaluations | 72 of 72, at most 28 | 72 of 72, at most 16 |
| Starts within 1% of the best (P4 count; V3 at least 4) | 8 of 8 in every fit | 8 of 8 | 8 of 8 |
| Best three: ratio 1%; others 5% (N3), 3% (P4); grips 0.05, stiffness 10%, delay 0.010 s (V3) | holds: ratio 0.06%, others 0.9% | holds: ratio 0.07%, rear stiffness up to 2.8% | holds: 0.06%, 0.8% |
| No start within 1% outside that spread (N3 5%, P4 3%) | holds: largest 1.3% (delay) | **fails** in rotation 1, seed 814 (rear stiffness range 20% over starts 0.03% apart in objective); rotation 3, seed 814 at 4.6% fails P4 only | holds: largest 0.9% |
| Selection screen changes no choice (N3) | holds | holds | **fails** in 9 of 9 (selected start has fit-frame extremes) |
| Ratio range over seeds at most 0.3 (N4, P5) | five seeds 0.34 / 0.17 / 0.31 **fails**; the rules' seeds 814 to 816: 0.20 / 0.15 / 0.12 holds | holds: 0.18 / 0.18 / 0.11 | holds: 0.22 / 0.17 / 0.11 |
| Sd of gentle check RMSE at most 0.03 (N4, P5) | holds: 0.010 / 0.024 / 0.014 (814 to 816: 0.012 / 0.026 / 0.013) | **fails** rotation 2: 0.011 / 0.035 / 0.012 | holds: 0.011 / 0.025 / 0.014 |
| Sd over seeds of each type's 27-date margin at most 0.035 (V4); largest per-rotation sd beside it | holds: at most 0.010; per rotation 0.024 | holds: at most 0.008; per rotation 0.0351 (gentle, rotation 2), over the line on that reading | holds: at most 0.008; per rotation 0.025 |
| Rear stiffness under 100 and under twice every front stiffness (V5); at most 45 (P7) | holds (35 fixed; smallest front 22.7) | under 100 in 9 of 9; **fails** twice-front in 3 of 9 (85.5 against 75.2, 81.1 against 75.1, 65.3 against 65.1); above 45 in 7 of 9 | holds (35 fixed) |
| Each type's margin plus two se at most +0.25 (N5, P8, V6) | holds, every seed: gentle at most +0.119 | holds: at most +0.085 | holds: at most +0.090 |
| Mean at most +0.25 in two rotations; no rotation with mean minus two se above +0.25 (N5, P8) | 3 of 3 for every type and seed; none | same | same |
| Near limit and direction change below the formula by over two se (P7) | holds | holds | holds |
| Signs by rotation (P8) | gentle - / + / +; the other three types negative in 3 of 3 | same | same |

Gentle steady bias on check dates, seed 814 (se 0.14 to 0.18): V1 +0.06 / +0.64 / +0.55; V2 +0.05 / +0.59 / +0.54; V3 -0.01 /
+0.57 / +0.50; control +0.43 / +0.99 / +0.81. By setup for V1, seed 814 (A, B, C; se 0.1 to 0.4; some cells are one date):
rotation 1 -0.22, +0.27, +0.39; rotation 2 +0.87, +0.66, +0.26; rotation 3 +0.63, +0.80, +0.03 (`steady.csv`). V3's extremes are spread over all speed-drop bins (for example 10 / 9 / 4 / 51 in the
0-10 / 10-15 / 15-20 / over 20 m/s bins on rotation 1's check frame), unlike the control's, which are all over 15 m/s.

## 4. What this does and does not show

- V1 holds every item of the three rules that Z3 can check on the rules' own seeds (814 to 816 for the draw items). On five seeds
  the ratio range exceeds 0.3 in two rotations (0.34, 0.31). It misses numerics's steady-bias prediction: gentle turns still
  over-respond by +0.55 to +0.70 deg/s in rotations 2 and 3, though the gentle margin is inside the limit with two se to spare.
- V2 gives the same margins as V1 (within 0.035 on every type and seed) but does not determine the rear stiffness: 41.8 to 85.5 over rotations and seeds
  for at most 0.52% of objective, above twice a front stiffness in 3 of 9 fits and with starts 20% apart in one fit.
- V3 has the lowest objective and near-limit margin but spins at front grip +10% in every fit (rear grip 1.40 to 1.53).
- The three variants differ in margin by at most 0.03 on gentle, medium and direction change and by 0.06 on near limit (V3 lowest),
  against standard errors of 0.04 to 0.07; what separates them is extremes and identifiability.
- The gentle margin is negative in rotation 1 and positive in rotations 2 and 3 for every variant and seed.
- Not shown here: #814's checks under the new law (Z6); the rule items that need Z2 (profile at 130, rear stiffness 25 and 45); the
  "written down first" items; physics's fit on all development turns (not in Z3's slate). No held-out or chronological score.

## 5. Exploratory

None beyond the tables in `r2/z3/`.

## 6. Nonblockers

- `h.draw(fit_df, 40, seed)` returns 476 turns in rotations 1 and 2 and 468 in rotation 3; "40 per cell" is nominal.
- `c.spread` gives grips only as relative ranges and delay only as an absolute one, so validation's thresholds (grips 0.05) and
  numerics's and physics's (delay in percent) need raw ranges computed outside it, as `z3_report.py` does.

## 7. Wall time, files, what was not run

- Nothing was left out: 3 controls and 33 candidate fits (288 starts), each selected fit evaluated on its whole fit frame and
  check frame. Driver wall time 40 minutes on 8 processes, 4.5 core-hours of fitting; about 50 minutes from assignment to tables,
  with the machine's load average near 30. No code change, so no patch; `sl status` in m4-x4 is clean; nothing committed.
- In `r2/z3/`: `z3_run.py` (driver), `z3_report.py` (tables), `run.log`, `fits.jsonl` and `starts.csv` (every start), `summary.csv`
  (one row per selected fit: values, bounds, start ranges, rule flags, extremes by perturbation and frame, check RMSE, margins,
  bias, difference from control), `perdate.csv` (per-date RMSE), `margins.csv` (27-date margins per variant and seed), `seeds.csv`,
  `steady.csv` (bias by type and setup, from `z3_steady.py`), `draws.json`, `eval/*.pkl` (per-turn tables), `report_out.txt`,
  `z3_peek.py`, `header_frozen.md` and `header.sha256` (the hash of the header alone, as first written to this file).
