# Round 1 slate (draft for the committee's objections)

Sources: `r1/m4-numerics.md`, `r1/m4-physics.md`, `r1/m4-validation.md`. All five experiments follow the "Protocol for experimenters"
in `r1/m4-validation.md` (development set = `train(5)` without fold 9's dates; inner rotations G1 = {0,1,6}, G2 = {2,3}, G3 = {4,8};
outer folds 5 and 9 never touched by experimenters). The chair supplies one shared harness (`data/harness.py`): a copy of the
recorded-speed integrator with switches (load exponents p and q for stiffness and grip, brake split fixed or by axle load, drag taken
off the tires, tanh or fourth-power curve), checked to reproduce `bicycle._integrate` at the shipped settings, plus the turn draw,
the fit, the formula refit and the metrics the protocol lists. Every experiment uses it so that controls are identical.

**Standard fit** (the control everywhere unless the experiment is about the fit itself): stable start grid (8 starts), tanh,
pooled squared error, shipped bounds, a seeded draw of 20 turns per setup and turn type (240 turns) from the inner-training dates,
`max_nfev` 100. X4 tests how that differs from the shipped 96 turns and 36 evaluations.

Where the three memos disagree, the slate tests both sides with each side's stated prediction.

## X1. Brake force bookkeeping in recorded-speed mode
From numerics H1 and validation H1. Physics H2 says it will fail ("brake split and missing drag are not the cause").
- Arms: (a) control; (b) brake force split in proportion to current axle load; (b2) arm b plus drag (2.4e-4 u^2) taken off the tires;
  (c) control with inferred effort smoothed over 0.5 s.
- Stage 1, simulation only, at the saved fold-5 stable parameters on development turns: rear grip set to 1.3 to 2.0 in steps of 0.1;
  count extremes by speed-drop bin and at front grip +10%; lowest rear grip with no extreme (the "wall").
- Stage 2, per rotation, arms a and b: profile of rear grip fixed at 1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4, 8 with the rest refitted.
- Predictions on record: numerics: wall drops by at least 0.3 under (b), no extreme at front grip +10%, profile flat within 1.5% from
  the wall to 8. Validation: (b) removes at least 80% of extremes in windows with a speed drop over 15 m/s at rear grip 1.5, (c) under 30%.
  Physics: (b) and (b2) change the wall by less than 0.1.
- Kill for the brake-split hypothesis: (b) removes under 30% of extremes at rear grip 1.5, or the wall moves by less than 0.1.

## X2. Load law of the two tires
From physics H1 and H2.
- Arms: control p = q = 1; (A) p = q = 0.5; (B) p = 0.7, q = 0.9; (C) one shared exponent fitted in [0, 1], started at 0.5 and 1;
  (D) arm A plus X1's load-proportional brake split.
- Standard fit per rotation for each arm; then, for control and A, the bias of yaw against longitudinal g on steady samples
  (physics's table), and a rear-grip slice from 1.2 to 3.0 at the fitted values.
- Predictions on record (physics): under A, selected rear grip below 1.9 and rear stiffness below 40 in every rotation; bias in the
  -0.8 to -0.5 g bin within 1.5 deg/s; training loss at least 2% below control; extremes at front grip +10% cut to a tenth or fewer;
  loss within 2% of its best at rear grip 1.5.
- Kill: A and C both leave rear grip at 1.99 or more, or rear stiffness at 44.9 or more, in two or more rotations; or training loss
  not below control in two or more rotations; or the +10% front-grip extremes are not at least halved.

## X3. Steady-state law and the steering ratio
From numerics H2, validation H2 and physics H3.
- (a) No simulation: least-squares ratio and per-setup understeer from steady training samples (|longitudinal g| under 0.1, lateral g
  under 0.6), and a yaw-space fit of the model's steady law with front grip free; steady bias by type and setup on inner-validation dates.
- (b) Ratio profile: ratio fixed at 13, 14, 15, 15.5, 16, 16.5, 17, 18, the rest refitted (standard fit), under the shipped law and
  under p = q = 0.5. Per-type RMSE and gentle steady bias on inner-validation dates.
- (c) Standard fit on turns without braking only, against the control.
- (d) Two-stage fit: ratio and each setup's understeer from (a) held, the rest by simulation with front stiffness tied to rear through
  the understeer. Shipped law and p = q = 0.5.
- Predictions on record: numerics: pooled loss within 2% between ratio 14 and 17, gentle inner-validation RMSE down at least 20% from
  14 to 16.5, steady gentle bias crosses zero between 15.5 and 17. Physics: least-squares ratio 16.3 to 17.3; holding it costs more than
  5% of medium plus near-limit RMSE under the shipped law and under 2% with p = q = 0.5. Validation: a no-braking fit puts front grip
  above 1.30 / 1.41 / 1.41 (A / B / C) and gentle steady bias under +0.4 deg/s.
- Kill: pooled profile rises more than 5% at 16.5; or gentle improves under 10%; or (c) keeps front grip below 1.09 / 1.21 / 1.21
  with gentle bias at +0.8 or more.

## X4. How much of a fit is the draw, the budget and the loss
From numerics H3 and validation H3.
- One rotation (fit on G2 and G3, check on G1). Five draw seeds at 96 turns and five at 960, `max_nfev` 36 and 200, pooled loss.
  Then the score-matched loss (RMSE per date, turn types weighted equally) on 960 turns with the same five seeds.
- Record: every start, parameters, own-draw loss, loss on the other draws, stops at budget, per-type RMSE on inner validation.
- Predictions on record: numerics: at 96 turns the ratio range over draws is at least 1.0 and loss on other draws at least 10% above
  own-draw loss; at 960, at most 0.3 and 3%. Validation: sd of gentle inner-validation RMSE across 96-turn draws at least 0.10 deg/s,
  at least halved by the score-matched loss on many turns.
- Kill: at 96 turns the ratio range is under 0.3 and the inflation under 3%; gentle sd under 0.05.

## X5. Two cheap profiles
- (i) Timing, from numerics H5, validation H4 and physics H4. Delay scan (0.02 to 0.20 s) per setup at the saved parameters, then a
  standard fit with one delay per gyro installation (A; B and C). Predictions: per-setup best delays differ by at least 0.05 s between
  A and C; A's training RMSE falls 3 to 5%; bound hits and gentle bias unchanged. Kill: delays within 0.02 s or A improves under 1%.
- (ii) Rear stiffness, from numerics H4. Rear stiffness fixed at 30, 45, 60, 90, 130, 200, 250 with front bound raised to 150 and the
  rest refitted, 2.5 ms step as control for the integrator. Prediction: minimum between 55 and 110, at most 1.5% below the loss at 45,
  at least 0.5% higher again by 250. Kill: loss at 200 more than 2% below 45 and still falling.

## Not in round 1
Validation H5 (resolution of the gate) needs no run: every experiment reports per-date paired differences, and the committee's freeze
rule will quote margin plus two standard errors. Crest and sag load terms, yaw inertia, relaxation: not ranked by anyone.
