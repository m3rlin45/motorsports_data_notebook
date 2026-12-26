# Experiment Z1 (round 2): load law crossed with the loss

## 1. Header (written 2026-12-25T17:01:31Z, before any run; frozen)

Experimenter x2, worktree `m4-x2` at commit 81f33cfaea31, 8 worker processes. No model code is changed: every arm is a harness option.

**Mechanism under test.** The load law (exponents 0.5, "A") and a loss that mirrors the score correct different errors: A removes the
swing of balance with braking, the score-matched loss gives gentle turns weight in the fit. Their gains on gentle turns should add.

**From the slate (copied).**
> Rotations 1 to 3. Arms: shipped-pooled; shipped-score; A-pooled; A-score. All parameters free, 8 stable starts. Protocol tables.
> Predictions. Validation: A-score gentle margin pooled over 27 check dates at most +0.06 (at most +0.21 with two se); gentle lower
> than A-pooled in 3 of 3 rotations by at least 0.04; near-limit and direction-change margins rise by under 0.15 against A-pooled
> and stay below zero by more than two se. Numerics: the two gains add.
> Kill: A-score minus A-pooled on gentle above -0.02; or near-limit or direction-change margin plus two se above +0.25.
> Amendment: Also reproduce the standard control of round 1 on rotation 1 (loss 3.335) before anything else. Numerics's prediction
> "the two gains add" means: A-score minus A-pooled on gentle check RMSE is at least half of shipped-score minus shipped-pooled,
> in every rotation.

**Primary number.** A-score's gentle margin pooled over the 27 check dates (predicted at most +0.06 deg/s).

**Settings.** `h.dev()`; rotations 1, 2, 3 (check groups G1, G2, G3). Fit draw `h.draw(fit_df, 40, 814)` (480 turns), the same for all four arms
of a rotation. Fits through `c.fit(draw, opt, loss=..., starts=[one start], workers=1)`, 8 at a time: shipped bounds, tanh, `max_nfev` 200,
all ten parameters free, the 8 stable starts (asserted equal to `h.stable_starts`). "shipped" = `h.SHIPPED`, "A" = `c.A`; "pooled" = pooled
squared error, "score" = the score-matched loss of `c.score_labels`. Formula refitted per rotation with `h.formula_fit(fit_df)`.
**Control on this draw: shipped-pooled.** Gates: (1) round 1's standard control on rotation 1 (`h.draw(fit_df, 20, 814)`, `max_nfev` 100) must
give loss 3.335, rear grip 2.000, rear stiffness 45.000, run and checked before anything else; (2) A-score on rotation 1 must match
`candidate.py`'s reference (objective 2.5942, rear grip 1.476, 58 / 49 extremes at front grip +10% on the fit / check frame). If either fails I stop.
Order of work: A-score rotation 1 first (gate 2), then rotation by rotation, arms in the slate's order.

**Definitions fixed now.** Selected fit = the start with the lowest value of its own objective, whatever its bounds or extremes.
- *Fit draw*: the 480 fit turns. *Fit frame* / *check frame*: all development turns on the rotation's fit / check dates.
- *Check RMSE*: yaw RMSE per date and turn type on the check frame. *Margin*: per-date paired difference, model minus formula.
  *Pooled*: over the 27 check dates, each date in the rotation that checks it (fewer where a date lacks a type); se = sd / sqrt(dates).
- Validation, one verdict each: (a) A-score pooled gentle margin at most +0.06; (b) the same plus two se at most +0.21; (c) mean over check dates
  of gentle RMSE, A-score minus A-pooled, at most -0.04 in each of the three rotations (the pooled paired difference is reported beside it);
  (d) pooled paired difference A-score minus A-pooled below +0.15 for near limit and for direction change; (e) A-score pooled margin plus
  two se below 0 for near limit and for direction change.
- Numerics: gain = gentle check RMSE (mean over dates) under the pooled loss minus under the score loss, per rotation. Met when the gain under A
  is at least half the gain under the shipped law in all three rotations. A rotation whose shipped gain is zero or negative is "not testable"
  and is reported as such; the verdict then rests on the others and says so.
- Kill clause 1: pooled paired gentle difference A-score minus A-pooled above -0.02. Clause 2: A-score pooled margin plus two se above +0.25
  for near limit or direction change.
- The two objectives are not comparable, so every selected fit reports both its pooled RMSE and its score objective on the draw.
- Extremes (|sideways speed| above forward speed), bound hits (within 0.5%, `c.bounds_hit`) and agreement of starts (`c.reaching`, `c.spread`)
  are reported as the charter's "not a pass" facts; they are not kills of Z1. Nonfinite output is rejected and reported.
- Contrasts reported: each arm against the formula and against shipped-pooled; A-score against A-pooled; shipped-score against shipped-pooled.

---
