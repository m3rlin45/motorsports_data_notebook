# Experiment Y6: lateral g as a second residual to place the rear axle

## Header (written before any scored run; frozen)

Experimenter y6 (worktree m4-y6, commit 81f33cfaea31), round 4, 4 worker processes. Before this header only `debug.py` was run:
192 turns of rotation 1's fit frame (`h.draw(fit_df, 16, 1)`), output in `debug_out.txt`; no check date, no full draw.

**Question.** Yaw rate alone does not place the rear axle. Reference: Z3's V2 (rear grip pinned at 2.0, rear stiffness free to 150,
the same nine draws) selected rear stiffness 41.8 to 85.5, max / min 2.05; Z3's V3 (rear stiffness pinned at 35, rear grip free)
selected rear grip 1.398 to 1.534. Does adding the path's turn rate as a second residual place both?

**Mechanism (numerics H2).** Yaw rate fixes the difference of the axle compliances and one lag. The path's turn rate is yaw rate
plus sideslip rate, and the sideslip angle is set by the rear slip angle, so a residual on it should fix the rear by itself.

**Module.** `r4/y6/y6.py` (new; `data/` untouched). `h.fit` hardcodes the yaw residual, so its loop is copied: same residual
weighting, same forward-difference Jacobian, same `least_squares` call. Layout, bounds and starts are `candidate.pinned`'s.
- Objective = sum over (date, type) labels of w x [ RMSE_yaw + lambda x (s_yaw / s_path) x RMSE_path ], w as
  `candidate.score_labels` (V1's score loss is the first term).
- **The two scales:** s_yaw = 6.0% of rms yaw (the part of V1's yaw residual that does not repeat lap to lap), s_path = 7.6% of rms
  yaw (the same for gyro minus GPS path rate: 7.3 and 7.8 on its two tolerances). Both from `r4/m4-numerics/out_checks6.txt`, E2.
  s_yaw / s_path = 0.789. lambda = 1 for the arm; no other value is run.
- Measured path turn rate: degrees(`lat_g` x 9.80665 / max(speed, 8)), deg/s, as `merit.py` forms it. A residual only.
- Model path turn rate: the model's course (heading + atan2(v, u)) on the 5 ms grid, through a centred difference over 0.5 s
  (`geometry.SMOOTH_S`), which is what `frame.ground_series` does to the GPS course. In deg/s at the fixes.
- RMSE_path uses the fixes with a full 0.25 s of simulation on both sides and a finite `lat_g` (the measured value near a window
  edge was formed from data outside the window; the model has none). On the debug turns that is 94% of fixes.
- Inputs are V1's (steering, speed, bank, grade). Nothing measured enters the simulation.

**Arms.**
- **Y6** (the arm; an enabler, not a candidate arm; no candidate arm is named): lambda = 1; rear grip free in 0.6 to 2.0 and rear
  stiffness free in 3 to 150, one value each for all setups; front grip and stiffness per setup, front stiffness bound 150 too
  (`candidate.pinned(names, c.A, None, None, 150.0)` ties the two bounds, as V2 had them). Otherwise V1's procedure: options
  `c.A`, 40 turns per cell (`h.draw(fit_df, 40, seed)`), eight starts (ratio 12 / 16, rear grip 1.6 / 1.9, rear stiffness 25 / 40),
  200 evaluations. Nine fits: rotations 1 to 3 by seeds 814, 815, 816. All nine are run whatever seed 814 shows (the brief asks it).
- **Y6-0** (control, fit side only): the same module and layout with lambda = 0 on the same nine draws. It is not scored on check
  dates. It is there because the 42 to 86 reference had rear grip pinned: it says what part of any placing is the second residual.
- **V1** (reference): Z3's saved fits `r2/z3/eval/V1_r{k}_{seed}.pkl`, re-simulated; Y6 on seed s is compared with V1 on seed s.

**Gates (run first; if either fails nothing else is run and the report says so).**
- (a) V1's saved values for seed 814 through this experiment's evaluation give 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4.
  Subset code is checked on V1 against published values: runs of 0.3 s or more 55.9, direction changes without the flag 13.3,
  sliding pooled 42.9, sideslip share on gripping turns 0.147.
- (b) lambda = 0, rear pinned at 2.0 and 35, stiffness bound 45, rotation 1, seed 814: objective 2.6119 on 8 of 8 starts and ratio
  15.71, and the selected values equal the saved V1 values to 1e-6 relative. Rotations 2 and 3 are run the same way and compared.

**Numerics's prediction, as read here.** Over the nine selected fits: rear stiffness max / min at or below 1.15 ("within 15%"; the
looser reading, every fit within 15% of the median, is reported beside it); rear grip max minus min at or below 0.1. A rear value
at a bound in a selected fit counts as not placed. Rows (seed 814): gripping 12.4 to 11.9-12.1; direction change 24.7 to about 24,
read as 23.7 to 24.3.

**Kill, as read here.** K1: rear stiffness max / min over the nine selected fits above 1.5. K2: any of the seven rows of the figure
worse than V1 by more than 0.2 (Y6 minus V1 in the figure's units, point value, same turns, check dates of the three rotations
together), judged on seed 814. The same reading on seeds 815 and 816 and on the mean of the three seeds is reported; a verdict that
differs by seed is stated, not merged. Between prediction and kill: "missed, not killed". The rear is shared by the setups, so the
per-setup reading of the amendment does not arise.

**My prediction (experimenter).**
- Rear stiffness: placed more tightly than by yaw alone but not to 15%: all nine between 20 and 45, max / min 1.15 to 1.4 (K1 not
  fired). Lower than the yaw-only fits, because V1's sideslip rate at 35 already has gain 1.0 on the measured one and a stiffer
  rear reverses its sign. Eight of eight starts within 1% of the best objective in at least seven of nine fits.
- Rear grip: 1.35 to 1.65, max minus min 0.1 to 0.25 (numerics's 0.1 missed). Above the measured plateau of 1.03 in every fit.
- It still spins: extremes on gripping turns at front grip +10% in at least five of the nine fits; none at the fit itself.
- Rows, seed 814: gripping 12.3 to 12.6 (numerics's 11.9 to 12.1 missed); direction change 24.5 to 25.0; sliding 40.0 to 41.0; all
  17.1 to 17.5; gentle 11.4 to 11.8. Worst row against V1 between +0.1 and +0.4, most likely gentle: K2 more likely fired than not.
- Sideslip share on gripping turns (numerics's definition): 0.15 for V1, 0.15 to 0.22 for Y6.
- Y6-0: rear stiffness max / min above 1.5; rear grip 1.4 to 1.55.

**Definitions fixed now.**
- Selected fit: the start with the lowest objective. Bounds: `candidate.bounds_hit` (within 0.5%). Starts: `candidate.reaching`
  and `candidate.spread` on the two-part objective, plus the range of rear grip and rear stiffness over all eight starts.
- Scoring: `merit.merit` on the check tables of the three rotations together (`h.evaluate` squared errors). Extra rows by the same
  formula: runs of 0.3 s or more and 0.12 to 0.3 s (`merit.windows().counter_s`), direction changes with and without flagged turns;
  each with turns, dates and the pooled value 100 x sqrt(sum of squared error / sum of squared yaw).
- Against V1: Y6 minus V1 per row, with a bootstrap over dates (2,000 resamples of the dates that have the row, generator seed
  1137, 2.5 to 97.5%); each level with its interval from the same resamples.
- Gate: per type, per-date RMSE of the model minus the formula's (formula fitted on the rotation's fit frame), deg/s, mean and se
  over the dates of the three rotations together; limit +0.25. Direction changes with and without flagged turns.
- Extremes: `h.evaluate` on each rotation's check frame and fit frame, at the fit and with ratio and front grip x0.9 and x1.1,
  counted separately for gripping and sliding turns. Cliff: a sliding row that moves by more than 3 under any of the four changes.
- Confusion: the frozen flag (|steering| > 20 deg, |yaw| > 8 deg/s, opposite signs, 0.12 s or more) applied to the simulated yaw at
  the fixes. Measured sliding turn: hit if a simulated run of 0.12 s or more starts within 0.5 s of the start of the measured
  longest run, else miss. Gripping turn with any simulated run of 0.12 s or more: false alarm. Onset error of a hit: simulated
  start minus measured start.
- Sideslip rate: (a) numerics's B4: share = 1 - sum((model - measured)^2) / sum(measured^2), measured = yaw minus path rate, model =
  minus the time gradient of the simulated sideslip angle at the fixes, pooled over gripping (and over sliding) check turns, with
  the regression gain and correlation; (b) the same with the model's path rate through the 0.5 s difference, on the second part's fixes.
- Also reported: RMSE of the path part on check dates for V1 and Y6 (deg/s and % of rms yaw on those fixes).

**Tables.** 1 the nine fitted rears (Y6, Y6-0, with V2 and V3 beside), bounds, start agreement, objective parts. 2 rows per seed
against V1 with intervals, and the extra rows. 3 gate. 4 extremes by group and frame, cliff check. 5 confusion. 6 sideslip rate
and path part. 7 other fitted values (ratio, delay, fronts) against V1.

**Order.** Gate (a), gate (b), Y6 seed 814 (rotations 1 to 3), 815, 816, then Y6-0. One job per (fit, start), 4 processes.
**Not done.** No held-out or chronological score, nothing from `chair_only/`, no folds 5 and 9, no edit to `data/` or r1 to r3, no
other lambda, no tuning after seeing a check score, no commit.
