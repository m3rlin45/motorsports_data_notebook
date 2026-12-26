# Round 1 slate (final, after the committee's objections)

Sources: `r1/m4-numerics.md`, `r1/m4-physics.md`, `r1/m4-validation.md`, and the members' objections to the draft.
All five experiments follow the "Protocol for experimenters" at the end of `r1/m4-validation.md` and use the shared harness
`data/harness.py` (read its docstring; `python data/harness.py` from a worktree prints the control of rotation 1).

**Standard fit** (the control everywhere unless the experiment is about the fit itself): `h.fit(h.draw(fit_df, 20, 814), opt)`:
stable start grid (8 starts), tanh, pooled squared error, shipped bounds, 20 turns per setup and turn type from the inner-training
dates (240 turns), `max_nfev` 100. Rotation 1's control: loss 3.335 on all 8 starts, rear grip 2.000 and rear stiffness 45.000 (both bounds).

**Terms.** "Extreme": a simulated turn with |sideways speed| above forward speed at any 5 ms step. "Wall": the lowest rear grip at
which extremes are under 0.1% of braking windows. "Speed drop": `h.speed_drop`. "Steady bias": `h.steady_bias`.
Arms are harness options: split = brake force by current axle load; drag = `h.CAR_DRAG` taken off the tires; p, q = load exponents
of stiffness and grip.

## X1. Brake force bookkeeping, and one wall table for every arm
From numerics H1 and validation H1. Physics H2 says the split is not the cause; after reading each other, numerics and validation
now also expect the load law to matter more. This experiment settles it with one table.
- Stage 1, simulation only, at ONE common parameter set (the saved fold-5 "sample" fit in `docs/lapsim_m4/M4-balanced.csv`, as the
  harness self-test loads it) on all development turns with braking. Arms: (a) control; (b) split by load; (b2) split by load plus drag;
  (c) control with effort smoothed over 0.5 s; (A) p = q = 0.5; (D) p = q = 0.5 plus split by load; (S0) p = 0, q = 1.
  For each arm and rear grip 1.2 to 2.0 in steps of 0.1: extremes as a count and share of braking windows, by speed-drop bin, and the
  wall. At the saved rear grip also the extremes with front grip +10%.
- Stage 2, per rotation, arms (a) and (b): rear grip fixed at 1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4, 8, the rest refitted (two starts per
  point: the best standard start and the previous grid point's solution). Training loss, extremes on fit and check turns.
- Predictions on record. Numerics (original): wall drops at least 0.3 under (b); no extreme at front grip +10%; profile flat within
  1.5% from the wall to 8. Validation (original): (b) removes at least 80% of extremes in windows with a speed drop over 15 m/s at rear
  grip 1.5; (c) removes under 30%. Physics: (b) and (b2) move the wall by less than 0.1; under (A) the wall is near 1.35.
  Numerics (after objections): if (A) moves the wall at least twice as far as (b), the load law ranks first.
- Kill for the brake split as the mechanism: (b) removes under 30% of extremes at rear grip 1.5. The wall clause alone does not kill.

## X2. Load law of the two tires
From physics H1 and H2 and numerics H2.
- Arms: control p = q = 1; (A) p = q = 0.5; (B) p = 0.7, q = 0.9; (S0) p = 0, q = 1 (stiffness independent of load);
  (C) one shared exponent p = q fitted in [0, 1], started at 0.5 and at 1; (D) arm A plus split by load.
- Standard fit per rotation for each arm. For every arm: fitted values against bounds, agreement of starts, training loss,
  the protocol's check-turn tables, and the steady bias of yaw against inferred longitudinal g (bins below -0.8, -0.8 to -0.5,
  -0.5 to -0.3, -0.3 to -0.1, -0.1 to 0.1, 0.1 to 0.3, above 0.3; steady samples above 0.3 lateral g) with its slope in deg/s per g.
  For control and A: a rear-grip slice from 1.2 to 3.0 in steps of 0.1 at the fitted values (no refit), on the fit turns.
- Predictions on record. Physics: under A, rear stiffness below 40 and rear grip below 1.9 in every rotation; bias in the -0.8 to -0.5 g
  bin within 1.5 deg/s; training loss at least 2% below control; extremes at front grip +10% cut to a tenth or fewer; slice loss within
  2% of its best at rear grip 1.5. Numerics: under S0 the slope of bias against effort is within 1 deg/s per g of zero, rear stiffness
  below 45 and ratio at least 15.5; in arms with p = 1 the slope stays below -2.
- Kill: under A and C rear stiffness is at 44.9 or more in two or more rotations; or training loss is not below control in two or
  more rotations; or the +10% front-grip extremes are not at least halved; or A's slice loss at rear grip 1.5 is more than 2% above
  its best. (Rear grip sitting on its bound does not kill by itself: all three members expect a flat loss above the wall.)

## X3. Steady-state law and the steering ratio
From numerics H3, validation H2 and physics H3.
- (a) No simulation. Yaw-space least squares of the model's steady law on steady fit-frame samples (ratio shared, front grip and
  front stiffness per setup, rear held at 2.0 and 45): the ratio, per-setup understeer `57.3 * ratio * (1/cf - 1/cr)`, front grip,
  and steady bias by type and setup on the check dates. Variant: one ratio per setup. Also report, for comparison only, the
  steer-space regression on samples with |longitudinal g| under 0.1 and lateral g under 0.6 (validation warns it is biased upward
  by the 10-degree window rule).
- (b) Ratio profile: ratio fixed at 13, 14, 15, 15.5, 16, 16.5, 17, 18, the rest refitted (standard fit, two starts per point), under
  the shipped law and under p = q = 0.5. Training loss, per-type check RMSE, gentle steady bias on check dates.
- (c) Standard fit on a pool without the windows whose speed drop exceeds 15 m/s, against the control.
- (d) Two-stage fit: ratio and each setup's understeer from (a)'s yaw-space fit held; delay, rear grip, rear stiffness and front
  grips by simulation, front stiffness tied to rear stiffness through the understeer. Shipped law and p = q = 0.5.
- Predictions on record. Numerics: from ratio 14 to 15.5 pooled training loss rises at most 2.5%, gentle check RMSE falls at least
  15%, gentle steady bias below +0.5 deg/s. Physics: steer-space ratio 16.3 to 17.3; holding the ratio there costs more than 5% of
  medium plus near-limit RMSE under the shipped law and under 2% with p = q = 0.5. Validation: (a) yaw-space fit has front grip at or
  above 1.30 / 1.41 / 1.41 (A / B / C) with gentle steady bias inside 0.3 and near-limit inside 0.5 deg/s on check dates; (c) gives
  front grip above 1.09 / 1.21 / 1.21 and at least halves the gentle steady bias in A and B.
- Kill. Numerics: pooled loss more than 4% above its minimum at ratio 15.5, or gentle falls under 8%. Validation: (a) cannot bring
  gentle inside 0.3 and near-limit inside 0.5 together; (c) keeps front grip below 1.09 / 1.21 / 1.21 with the bias down under 20%.

## X4. How much of a fit is the draw, the budget and the loss
From numerics H4 and validation H3.
- Rotation 1 only. Draws with `h.draw` (per setup and turn type), five seeds, at 8 per cell (96 turns) and at 40 per cell (480 turns);
  plus one shipped-style draw `h.draw_shipped` (per setup only, seed 814) for reference. `max_nfev` 36 and 200. Pooled loss.
  Then, on the 480-turn draws, the score-matched loss: `labels` = (date, kind) with weight 1 / (dates having that kind), so the
  objective is the mean over turn types of the mean over dates of RMSE.
- Record: every start; parameters; own-draw loss; the same fit's loss on the other draws of the same size; stops at budget;
  per-type check RMSE and gentle steady bias.
- Predictions on record. Numerics: at 96 turns the ratio's range over draws is at least 1.0 and loss on other draws at least 10%
  above own-draw loss; at the larger size, at most 0.3 and 3%. Validation: sd of gentle check RMSE across 96-turn draws at least
  0.10 deg/s; the score-matched loss on many turns at least halves it.
- Kill: at 96 turns the ratio range is under 0.3 and the inflation under 3%; gentle sd under 0.05.

## X5. Two cheap profiles
- (i) Timing, from numerics H5, validation H4 and physics H4. At the rotation's control fit: delay scanned from 0.02 to 0.20 s in
  steps of 0.02, RMSE by setup and type on fit turns. Then a fit with one delay per gyro installation (A; B and C together) through
  `expand`, against the control. Predictions: per-setup best delays differ by at least 0.05 s between A and C; A's training RMSE falls
  3 to 5%; bound hits and gentle bias unchanged. Kill: delays within 0.02 s, or A improves under 1%.
- (ii) Rear stiffness, from numerics H2. Rear stiffness fixed at 30, 45, 60, 90, 130, 200, 250 (front stiffness bound raised to 150),
  the rest refitted, under the shipped law; repeat the three best points with a 2.5 ms step. Prediction: minimum between 55 and 110,
  higher again by 250 by at least 0.5%. Kill: loss at 200 more than 2% below the loss at 45 and still falling.
  Mind the integrator: at 5 ms it is unstable for a rear stiffer than about 40.8 times speed (326 per radian at 8 m/s).

## Not in round 1
Validation H5 (what the gate can resolve) needs no run: every experiment reports per-date paired differences, and the freeze rule
will quote margin plus two standard errors. Crest and sag load terms, yaw inertia, relaxation: ranked by nobody.

## Addendum (chair, before any result): corrections from m4-physics, received after launch

- X1: physics gave no wall prediction in its memo. Its prediction now on record: (b) moves the wall by at most 0.2 and arm (A) by at
  least 0.4; it withdraws its "the split is not the cause" wording if (b) moves the wall 0.3 or more.
- X2: physics had withdrawn "rear grip below 1.9, rear stiffness below 40" (both are flat under A and may end on a bound). Its kill
  for A is instead: bias in the -0.8 to -0.5 g bin above 2.5 deg/s; or training loss not below control; or the +10% front-grip
  extremes not halved; or the point "rear stiffness 25, rear grip 1.5, each setup's front stiffness moved to hold
  1/cf - 1/cr" costing more than 20% of A's fitted training loss. X2 adds that one ridge point (no refit) for control and A.
- X3: physics's ratio range is 16.0 to 17.5 and is judged on the yaw-space fit only; its cost prediction is a direction, not a size.
