# Y7 frozen header: what a learner on causal inputs removes from V1's error

Written before any run on check dates. Not edited afterwards; changes of plan go in the report (`r4/exp-y7.md`).

## What was seen before this header

- Only the debugging the common brief allows: 200 turns of rotation 1's fit frame (`peek.py`, `peek2.py`, and one pass of the whole
  pipeline with pseudo groups inside those 200 turns: `out_peek.txt`, `out_score_debug.txt`, `work_debug/`). 89 of those turns
  served as a pseudo check set, 4 of them flagged. Those numbers are plumbing, not evidence, and the predictions below were not
  moved by them.
- V1's reference rows from the committee's files: all 17.2, gentle 11.4, medium 11.2, near limit 12.9, direction change 24.7,
  gripping 12.4, sliding 40.4; runs of 0.3 s or more 55.9 (136 turns), runs of 0.12 to 0.3 s 30.6 (252 turns), direction changes
  without the flag 13.3 (`r4/brief.md`, `r4/m4-validation/figure_rows.txt`).

## Mechanism

Part of V1's residual on check dates is a function of the last 2 s of the causal inputs:
1. on gripping turns, errors of gain and lag that depend on the state (speed, steering rate, how the speed is changing), and with
   the pedals the split of the longitudinal force between the axles;
2. on flagged turns, the driver's opposite lock and, with engine rpm, driven-wheel slip mark the slide, so a map from inputs to
   yaw rate can stop following the steering there.
A learner measures how much of that residual a predictor on each tier of inputs removes. It is not a candidate and has no candidate arm.

## Arms

Target of every learner arm: V1's residual per fix (measured yaw rate minus V1's simulated yaw rate), V1 being the saved round-2
fit of the rotation (`r2/z3/eval/V1_r{k}_814.pkl`, `["xs"]`), simulated on the rotation's fit dates (training) and check dates
(scoring). The arm's yaw rate is V1's plus the learned correction.

| Arm | Inputs | Features |
|---|---|---:|
| T0 | steering, speed, bank, grade (and V1's own simulated outputs, which are functions of those and of the first yaw sample) | 140 |
| T1 | T0 plus throttle, brake pressure, gear | 202 |
| T2 | T1 plus engine rpm | 258 |
| Control 1, known change | T0 features; target = V1 simulated with rear stiffness 25 (instead of 35) minus V1 | 140 |
| Control 2, placebo | T2 features taken from another window of the same date, on another lap and more than 100 m away (lap and position are used only to draw the partner), aligned by time since the window start; target = this window's residual | 258 |
| Control 3, held out by circuit | T2 features, T2's capacity; fitted on the rotation's fit dates at the other circuits only, for each circuit of the check dates (fuji_gp, sodegaura, tsukuba_2000) | 258 |
| Control 4, slides | T0 features; target = V1 simulated with rear grip 1.35 (instead of 2.0) minus V1; turns whose 1.35 simulation is nonfinite or extreme (\|sideways speed\| > forward speed) are left out of fit and score, because a simulated spin is not determined by a 2 s window of the real driver's inputs | 140 |

## Feature list (complete; names as in `work/names.json`)

Every feature at time t uses samples at or before t (zero-order hold on the fix clock; a lag that reaches before the window
start is missing). The only exception is V1's own simulation, which uses the shipped effort (a centred difference of speed over
one fix), as the brief keeps. Signed quantities are multiplied by s(t) = sign of V1's simulated yaw rate at t, and so is the
target (mirror symmetry); s is itself a feature. Lags (s): 0, 0.04, 0.08, 0.12, 0.16, 0.20, 0.28, 0.36, 0.48, 0.60, 0.80, 1.00, 1.24, 1.48, 1.76, 2.00 (16).

- **T0 (140).** At the 16 lags: steering (signed), speed, bank (signed), grade, V1's yaw rate (signed), V1's sideslip angle
  (signed), V1's lateral tire g (signed). At t: time since the window start; s; setup period (A, B, C as 0, 1, 2); backward
  difference of speed over 0.04, 0.20, 0.48, 1.00 s; backward difference of steering over 0.04, 0.12, 0.28 s (signed);
  steering x speed and steering x speed^2 at lags 0, 0.20, 0.48, 1.00 (signed); over the trailing 0.48, 1.0 and 2.0 s: largest
  and smallest signed steering and the largest steering rate; time since the last change of steering sign.
- **T1 adds (62).** At the 16 lags: throttle, brake pressure, gear. Backward differences of throttle and of brake over 0.04 and
  0.20 s; over the trailing 0.48, 1.0, 2.0 s: largest and smallest throttle, largest brake; time since the last gear change.
- **T2 adds (56).** At the 16 lags: rpm; log(rpm / speed); slip = (rpm / speed) over the reference for that gear, minus 1, where
  the reference is the median over the rotation's fit dates at light throttle (0.05 to 0.4), no brake, no gear change within
  0.3 s. Backward differences of rpm over 0.04 and 0.20 s and of log(rpm / speed) over 0.20, 0.48, 1.00 s; largest slip over the
  trailing 0.48, 1.0, 2.0 s. Windows without rpm or gear have those features missing.
- **Never a feature:** gyro, `raw_yaw`, accelerometers, `lat_g` and its variants, `lat_tyre`, `long_g`, `course`, `x`, `y`,
  `lap`, turn type, `counter_s`, `swing`, `group`, session, date, circuit, `mu`, `session_start`. The first yaw sample enters
  only through V1's simulation. No centred window anywhere.

Names: T0.steer_000, T0.steer_004, T0.steer_008, T0.steer_012, T0.steer_016, T0.steer_020, T0.steer_028, T0.steer_036, T0.steer_048, T0.steer_060, T0.steer_080, T0.steer_100, T0.steer_124, T0.steer_148, T0.steer_176, T0.steer_200, T0.speed_000, T0.speed_004, T0.speed_008, T0.speed_012, T0.speed_016, T0.speed_020, T0.speed_028, T0.speed_036, T0.speed_048, T0.speed_060, T0.speed_080, T0.speed_100, T0.speed_124, T0.speed_148, T0.speed_176, T0.speed_200, T0.bank_000, T0.bank_004, T0.bank_008, T0.bank_012, T0.bank_016, T0.bank_020, T0.bank_028, T0.bank_036, T0.bank_048, T0.bank_060, T0.bank_080, T0.bank_100, T0.bank_124, T0.bank_148, T0.bank_176, T0.bank_200, T0.grade_000, T0.grade_004, T0.grade_008, T0.grade_012, T0.grade_016, T0.grade_020, T0.grade_028, T0.grade_036, T0.grade_048, T0.grade_060, T0.grade_080, T0.grade_100, T0.grade_124, T0.grade_148, T0.grade_176, T0.grade_200, T0.v1yaw_000, T0.v1yaw_004, T0.v1yaw_008, T0.v1yaw_012, T0.v1yaw_016, T0.v1yaw_020, T0.v1yaw_028, T0.v1yaw_036, T0.v1yaw_048, T0.v1yaw_060, T0.v1yaw_080, T0.v1yaw_100, T0.v1yaw_124, T0.v1yaw_148, T0.v1yaw_176, T0.v1yaw_200, T0.v1beta_000, T0.v1beta_004, T0.v1beta_008, T0.v1beta_012, T0.v1beta_016, T0.v1beta_020, T0.v1beta_028, T0.v1beta_036, T0.v1beta_048, T0.v1beta_060, T0.v1beta_080, T0.v1beta_100, T0.v1beta_124, T0.v1beta_148, T0.v1beta_176, T0.v1beta_200, T0.v1lat_000, T0.v1lat_004, T0.v1lat_008, T0.v1lat_012, T0.v1lat_016, T0.v1lat_020, T0.v1lat_028, T0.v1lat_036, T0.v1lat_048, T0.v1lat_060, T0.v1lat_080, T0.v1lat_100, T0.v1lat_124, T0.v1lat_148, T0.v1lat_176, T0.v1lat_200, T0.tau, T0.s, T0.period, T0.acc_004, T0.acc_020, T0.acc_048, T0.acc_100, T0.steerrate_004, T0.steerrate_012, T0.steerrate_028, T0.steer_speed_000, T0.steer_speed2_000, T0.steer_speed_020, T0.steer_speed2_020, T0.steer_speed_048, T0.steer_speed2_048, T0.steer_speed_100, T0.steer_speed2_100, T0.steer_max_048, T0.steer_min_048, T0.steerrate_max_048, T0.steer_max_100, T0.steer_min_100, T0.steerrate_max_100, T0.steer_max_200, T0.steer_min_200, T0.steerrate_max_200, T0.since_steer_sign, T1.throttle_000, T1.throttle_004, T1.throttle_008, T1.throttle_012, T1.throttle_016, T1.throttle_020, T1.throttle_028, T1.throttle_036, T1.throttle_048, T1.throttle_060, T1.throttle_080, T1.throttle_100, T1.throttle_124, T1.throttle_148, T1.throttle_176, T1.throttle_200, T1.brake_000, T1.brake_004, T1.brake_008, T1.brake_012, T1.brake_016, T1.brake_020, T1.brake_028, T1.brake_036, T1.brake_048, T1.brake_060, T1.brake_080, T1.brake_100, T1.brake_124, T1.brake_148, T1.brake_176, T1.brake_200, T1.gear_000, T1.gear_004, T1.gear_008, T1.gear_012, T1.gear_016, T1.gear_020, T1.gear_028, T1.gear_036, T1.gear_048, T1.gear_060, T1.gear_080, T1.gear_100, T1.gear_124, T1.gear_148, T1.gear_176, T1.gear_200, T1.throttlerate_004, T1.throttlerate_020, T1.brakerate_004, T1.brakerate_020, T1.throttle_max_048, T1.throttle_min_048, T1.brake_max_048, T1.throttle_max_100, T1.throttle_min_100, T1.brake_max_100, T1.throttle_max_200, T1.throttle_min_200, T1.brake_max_200, T1.since_gear_change, T2.rpm_000, T2.rpm_004, T2.rpm_008, T2.rpm_012, T2.rpm_016, T2.rpm_020, T2.rpm_028, T2.rpm_036, T2.rpm_048, T2.rpm_060, T2.rpm_080, T2.rpm_100, T2.rpm_124, T2.rpm_148, T2.rpm_176, T2.rpm_200, T2.logratio_000, T2.logratio_004, T2.logratio_008, T2.logratio_012, T2.logratio_016, T2.logratio_020, T2.logratio_028, T2.logratio_036, T2.logratio_048, T2.logratio_060, T2.logratio_080, T2.logratio_100, T2.logratio_124, T2.logratio_148, T2.logratio_176, T2.logratio_200, T2.slip_000, T2.slip_004, T2.slip_008, T2.slip_012, T2.slip_016, T2.slip_020, T2.slip_028, T2.slip_036, T2.slip_048, T2.slip_060, T2.slip_080, T2.slip_100, T2.slip_124, T2.slip_148, T2.slip_176, T2.slip_200, T2.rpmrate_004, T2.rpmrate_020, T2.logratiorate_020, T2.logratiorate_048, T2.logratiorate_100, T2.slip_max_048, T2.slip_max_100, T2.slip_max_200.

## Learner and capacity

- Gradient-boosted regression trees (lightgbm), squared-error loss per fix, unweighted. Fixed: learning rate 0.1, feature
  fraction 0.5, row fraction 0.5 every round, L2 penalty 1, 63 bins, seed 814.
- Fit rows: every second fix of the fit dates. Check rows: every fix.
- Capacity on an inner split of the rotation's fit dates, which are two of the three date groups: each of three sizes
  (15 leaves with at least 2000 rows per leaf; 63 with 500; 255 with 200) is fitted on one group and stopped early on the other
  (patience 50, at most 1000 rounds), both ways round. The size with the lowest pooled squared error on the two validation
  groups is kept, with the mean of its two stopping rounds. Then one fit on all fit dates and one prediction of the check dates.
  Every arm and control goes through this procedure with its own target, except control 3, which reuses T2's size and rounds.
- Seeds: 814 only (learner, partner draw of the placebo, bootstrap). No named candidate arm, so no seeds 815 and 816.

## Predictions (check dates of the three rotations, % of turn rate)

| Row | V1 | T0 | T1 | T2 |
|---|---:|---:|---:|---:|
| All turns | 17.2 | 15.7 | 15.1 | 14.7 |
| Gentle | 11.4 | 10.9 | 10.7 | 10.6 |
| Medium | 11.2 | 10.6 | 10.4 | 10.3 |
| Near limit | 12.9 | 12.2 | 11.8 | 11.7 |
| Direction change | 24.7 | 22.4 | 21.5 | 20.8 |
| Gripping | 12.4 | 11.6 | 11.3 | 11.2 |
| Sliding | 40.4 | 36.0 | 34.5 | 33.0 |
| Runs of 0.3 s or more | 55.9 | 50 | 47 | 44 |
| Runs of 0.12 to 0.3 s | 30.6 | 28.5 | 28.0 | 27.5 |
| Direction change without the flag | 13.3 | 12.5 | 12.2 | 12.1 |

- A tier's prediction "held" if all turns is within 0.7, gripping within 0.4 and sliding within 3.0 of the table.
- Gaps: T0 to T1: gripping -0.3, sliding -1.5, runs of 0.3 s or more -3. T1 to T2 (rpm alone): gripping -0.1, sliding -1.5,
  runs of 0.3 s or more -3.
- So no tier reaches 14: I predict that this learner does not show 14, 12 or 10 reachable.
- Controls: control 1 recovers 97% or more of the squared difference; the placebo stays within 0.2 of V1 on all turns; held out
  by circuit, T2 keeps less than half of its gain on all turns (16.0 or above); control 4 recovers about 60%.

## Kill and readings

- **Kill of the mechanism:** T2's paired difference against V1 on all turns is smaller than 0.5 (above -0.5), or its 95% interval
  from the bootstrap over dates includes zero. Then this learner found no removable error in the inputs. By the chair's ruling 1
  that shows only that this learner missed.
- **Tier gaps:** "the pedals and gear add" is killed if T1 minus T0 on all turns has an interval that includes zero; "rpm adds" is
  killed if T2 minus T1 on all turns has an interval that includes zero. The same two differences are reported on gripping,
  sliding and runs of 0.3 s or more.
- **Reachable (numerics's reading as amended, and validation's ruling 1 as replaced):** a tier at or below 14, 12 or 10 on all
  turns of the check dates shows that line reachable with that tier's inputs by a predictor that may recognise the corner from
  the input histories. The same line met by the arm held out by circuit shows it reachable without having seen the circuit.
  The row pair (gripping, sliding) is quoted beside each. A miss shows only that this learner missed.
- **Control 1 (known change), exact reading:** pass if the learner's prediction leaves at most 10% of the squared difference on
  check fixes pooled over the three rotations (1 - sum (prediction - difference)^2 / sum difference^2 >= 0.90). The share of the
  rms recovered is reported beside it. A fail voids the gripping rows.
- **Control 2 (placebo):** pass if the placebo's difference against V1 on all turns is above -0.2, or its interval includes zero.
  A fail means the figures carry a gain that does not come from the pass's own inputs; every gain is then quoted net of it.
- **Control 3 (held out by circuit):** no pass or fail; it is the estimate that cannot know the corner. Where it keeps less than
  half of T2's gain on a row, that row's T2 gain is read as corner-aware.
- **Control 4 (slides), exact reading:** pass if the learner recovers at least 50% of the squared difference on check fixes of
  the turns where the 1.35 simulation slides (the frozen flag on the simulated yaw, run of 0.12 s or more, or simulated sideslip
  over 8 deg) and is neither extreme nor nonfinite, pooled over the three rotations. A fail voids the sliding row and both run
  rows of every tier (numerics: "If the box cannot follow a slide that the inputs do determine, its sliding row is void").
  Reported beside it: counts of usable, extreme and nonfinite turns, the share recovered on all usable turns, and the frozen flag
  on the box's yaw against the flag on the simulated yaw (hits within 0.5 s, misses, false alarms, onset error).

## Tables the report will hold

1. V1 re-simulated against 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4 and against `chair_target_dc.pkl` (`sse`).
2. For V1, T0, T1, T2, the placebo and the arm held out by circuit: the seven rows with `merit.merit`, runs of 0.3 s or more and
   of 0.12 to 0.3 s, direction changes with and without flagged turns; each with turns, dates, the value pooled over fixes and a
   95% interval of the level (bootstrap over dates, 2,000 resamples).
3. Paired differences against V1 on the same turns for every row, and T1 minus T0, T2 minus T1, held-out-by-circuit minus T2, with
   the same bootstrap. All turns by rotation.
4. The four controls with the readings above. The arm held out by circuit also by circuit.
5. Capacity chosen per arm and rotation, the squared error removed on the inner split, the share of split gain by tier of feature.
6. Where the removed error sits (share of fixes, of V1's squared error, and the squared error removed by each tier): by flag; by
   time since the window start, gripping and sliding; on sliding turns by time from the start of the flag's longest opposing run,
   for all, for runs of 0.3 s or more and for shorter runs; in direction changes within 0.5 s of a steering reversal and
   elsewhere; on gripping turns by pedal state (brake over 5 bar, throttle over 0.6, coasting), by steering rate over 60 deg/s,
   and by type.
7. Diagnostics, cheap and not required of a learner: the gate (arm minus formula by type, direction changes with and without
   flagged turns) and the frozen flag applied to each arm's yaw against the measured flag (hit within 0.5 s, miss, false alarm
   on a gripping turn, onset error of hits). Not applicable to a learner and not reported: values at bounds, agreement of eight
   starts, simulated sideways speed and its +-10% screens.
