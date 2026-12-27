# Round 2 slate (final)

Sources: `r2/m4-numerics.md`, `r2/m4-physics.md`, `r2/m4-validation.md`. All three say: no candidate is ready; the load law
(exponents 0.5) is necessary; the loss that mirrors the score has only been seen on rotation 1 under the shipped law; the rear axle
needs a rule. Round 2 therefore rehearses the provisional candidate and settles the points where the members differ, so that round 3
can freeze or record "no candidate". Protocol, development turns and rotations as in round 1. Helpers added beside the harness in
`data/candidate.py` (score-matched labels and weights; fits with rear grip and/or rear stiffness pinned; start grids; a frame-wide
extreme screen; agreement of starts including parameter spread).

**Common settings unless an arm says otherwise:** "A" = `h.options(p=0.5, q=0.5)`. Draw `h.draw(fit_df, 40, seed)`, seed 814.
"Score-matched" loss = mean over turn types of the mean over dates of RMSE (labels (date, kind), weight 1 / dates having that kind).
`max_nfev` 200. Shipped bounds. Tanh. Brake split and inputs as shipped.

## Z1. Load law crossed with the loss (validation P1, numerics P1, physics P2's reference arms)
- Rotations 1 to 3. Arms: shipped-pooled; shipped-score; A-pooled; A-score. All parameters free, 8 stable starts. Protocol tables.
- Predictions. Validation: A-score gentle margin pooled over 27 check dates at most +0.06 (at most +0.21 with two se); gentle lower
  than A-pooled in 3 of 3 rotations by at least 0.04; near-limit and direction-change margins rise by under 0.15 against A-pooled
  and stay below zero by more than two se. Numerics: the two gains add.
- Kill: A-score minus A-pooled on gentle above -0.02; or near-limit or direction-change margin plus two se above +0.25.

## Z2. A rule for the rear axle (numerics P2, validation P2, physics P1)
Under A with the score-matched loss, rotations 1 to 3, seed 814.
- (i) Rear grip fixed at 1.6, 1.8, 2.0, 2.2, 2.5 (rear stiffness fitted, shipped bounds): margins by type, extremes at +-10%.
- (ii) Rear stiffness fixed at 20, 25, 30, 35, 45, 60, 90, 130 (front stiffness bound 150), two chained starts per point, the rest
  refitted, with rear grip fixed at 2.0; repeated at 25, 35, 45, 90 with rear grip fitted. Lowest three points repeated at 2.5 ms.
  Each point also reports its pooled RMSE on the draw.
- (iii) Rear grip 2.0, rear stiffness fitted with all stiffness upper bounds at 150; seeds 814, 815, 816.
- Predictions. Numerics: check RMSE of every type differs by under 0.03 between rear grip 1.8 and 2.5; no extreme at +-10% from 2.0
  up, some at 1.6; stiffness profile lowest between 25 and 60 and within 1.5% from 27 to 60. Validation: with rear grip 2.0 no extreme
  at the fit or +-10% in 3 of 3; margins within 0.03 between 1.8, 2.0 and 2.2; with bounds at 150 rear stiffness under 100 and under
  twice every front stiffness in 3 of 3. Physics: loss within 1.0% of the profile's lowest from 30 to 60 in every rotation; loss at
  130 less than 1.5% below the loss at 35 in at least two rotations.
- Kill: any +-10% extreme with rear grip 2.0 in two or more rotations; a margin moving more than 0.05 between 1.8 and 2.2; loss at
  130 more than 1.5% below the loss at 35 in two rotations, or a free fit above 100 or above twice a front stiffness in two or more
  rotations (the rigid rear again: no candidate from this family).

## Z3. Rehearsal of the provisional candidate against the freeze rule (all three)
A, score-matched loss, 40 per cell, rotations 1 to 3. Three variants, one per open question:
- V1 (numerics, validation): rear grip fixed 2.0, rear stiffness fixed 35. Seeds 814 to 818.
- V2 (validation; numerics with a lower bound): rear grip fixed 2.0, rear stiffness fitted, stiffness upper bounds 150. Seeds 814 to 816.
- V3 (physics): rear grip fitted (shipped bounds), rear stiffness fixed 35. Seeds 814 to 816.
Starts: 8 per fit from `candidate.py` (ratio 12 or 16 crossed with the two free axes among delay 0.05 / 0.10, rear grip 1.6 / 1.9,
rear stiffness 25 / 40, front grip 1.15 / 1.40).
Report every item of the three freeze rules: bounds; extremes at the fit and at +-10% on fit and check frames; starts (objective
within 1%, ratio within 1%, other parameters within 3% and 5%, starts reaching the best, none at the budget); over seeds, ratio range
and sd of each type's margin and of gentle check RMSE; rear stiffness against 100 and twice the front; margins per type pooled over
27 check dates with se, per rotation means and signs; near limit and direction change against the formula.
- Predictions. Numerics: gentle margin plus two se at most +0.20; near-limit and direction-change margins plus two se below 0;
  gentle steady bias at most +0.35 in every rotation; no extreme; ratio range over seeds at most 0.3; sd of gentle check RMSE at most
  0.03. Physics: pooled gentle margin between -0.10 and +0.10 with rotation 3 below +0.25; 8 of 8 starts agree.
- Kill: gentle margin plus two se above +0.25 for every variant, or gentle mean above +0.25 in two rotations, or any extreme at
  +-10% in every variant: no candidate from this family.

## Z4. Which exponent has to change (numerics P3)
- X1's wall table (one common parameter set) for (p, q) = (1, 0.5), (0.5, 1), (0.6, 0.6), (0.5, 0.5). Then the A-score fit of Z1
  (all parameters free) with each pair, rotations 1 to 3: bounds, wall at the fit, slope of bias against effort, check RMSE by type.
- Predictions (numerics): (1, 0.5) has a wall within 0.1 of A's, slope below -2, and check RMSE worse than A's by two se in at least
  two types; (0.6, 0.6) has every type within 0.03 of (0.5, 0.5).
- Kill: (1, 0.5) matches A within two se in all four types with slope above -1.5: then #814's stiffness sentence need not change.

## Z5. The steady law without simulation (validation P3, physics P3)
- X3(a)'s yaw-space fit repeated with: weights pooled or balanced by turn type; rear grip at 2.0, tied to each setup's front grip,
  or one free value; curve tanh or fourth-power. Under A's load law nothing changes at constant speed on the flat, so one law serves.
- Predictions. Validation: type-balanced tanh brings gentle bias inside 0.3 in every setup but leaves near limit outside 0.5 in at
  least one setup in 2 of 3 rotations; the fourth-power curve is inside both. Physics: with rear grip tied or free and pooled
  weights, gentle bias on check dates at least halves in setups A and B, near limit stays inside 0.5, and the law's RMSE falls at
  least 1%.
- Kill. Validation: balanced tanh meets both bounds, or the curve fails them too. Physics: bias falls under 20% and RMSE under 0.5%.

## Z6. The load law as an opt-in in the repository code, with #814's checks (freeze rules, all three)
- A working-copy patch in its own worktree: `bicycle.py` gains the load exponents as an opt-in experiment in the style of the
  existing "curve" experiment; defaults and every published number unchanged bit for bit. #814's checks in
  `tests/tire_model/lapsim/test_bicycle.py` run at the new option: match with M3 within 1e-9 with no steering, mirror symmetry,
  forces add up and stay inside their limits, finite motion at full steering with full brake or throttle from 8 m/s to top speed,
  no leak after the first sample, both hand-over swaps, step halving, the steady turn within 0.1% of its exact solution.
  The patched `bicycle.simulate` must reproduce the harness's yaw at `h.options(0.5, 0.5)` within 1e-9 deg/s on rotation 1's draw.
- No prediction; the report is pass or fail per check, with the numbers.

## Not in round 2
A second delay (0.03 deg/s), the brake split by load (no better than A), a fitted exponent (cliff-edge fits), a held ratio.

## Amendments after the committee's objections (this file is the final slate; where an amendment differs from the text above, the amendment rules)

- **Z1.** Also reproduce the standard control of round 1 on rotation 1 (loss 3.335) before anything else. Numerics's prediction
  "the two gains add" means: A-score minus A-pooled on gentle check RMSE is at least half of shipped-score minus shipped-pooled,
  in every rotation.
- **Z2(i).** Rear stiffness is fixed at 35 for the rear-grip sweep (the shipped bound of 45 is already hit by arm A in rotation 2).
  Restore two clauses of validation's prediction: with rear grip 2.0 the objective is within 1% of the reference's, and all four
  margins are within 0.03 of the reference's, where the reference is the A-score fit with everything free on the same draw (run it).
- **Z2(ii).** Predictions and kills are judged on the fit's own objective on the rear-grip-2.0 profile; the pooled RMSE and the
  rear-grip-fitted repeat are reported beside it. Add check margins by type at 25, 35 and 45.
- **Z2 kills, both on record.** Numerics: any extreme at +-10% with rear grip 2.0, on any frame, in any rotation (the charter's
  "not a pass"). Validation: the same in two or more rotations. Report both readings.
- **Z2 decision rule, fixed now.** Rear stiffness is fitted under a raised bound only if (ii)'s objective at 20 and at 130 is each
  at least 0.5% above the profile's lowest in every rotation and (iii) lands below 81 in every rotation and seed; otherwise it is 35.
- **Z3.** Physics's predictions apply to V3; numerics's to V1 and V2. V3 is held to zero extremes at +-10% on every seed.
  "Gentle mean above +0.25 in two rotations" is reported, not a kill (about nine dates each). Added kill for V1 (validation):
  sd over seeds of any type's margin above 0.035 deg/s. A variant with any extreme at the fit or at +-10% on any frame is "not a pass".
