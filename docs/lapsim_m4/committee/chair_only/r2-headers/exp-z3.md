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
