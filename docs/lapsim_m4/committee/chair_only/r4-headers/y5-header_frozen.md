# Y5 header: gripping turns under power and braking (frozen before any scored run)

Experimenter Y5 (worktree m4-y5, commit 81f33cfaea31), round 4, 6 worker processes. Written 2026-12-25 about 22:10, after reading
the briefs and the three sign-off files and after three unscored checks on development data (`peek.py`: brake, throttle and gear
values on 200 turns of rotation 1's fit frame; `peek2.py`: layout of the saved V1 files and whether every development window has
the driver channels; `neutral_check.py`: the module below equals the harness on the same 200 turns). No model has been scored.

## Question and mechanism

V1 turns less than the car under power and under hard braking at high lateral g. V1 takes the tires' longitudinal force from the
change of recorded speed, books every deceleration as brake force split 65/35, and its rear axle (grip 2.0, stiffness 35) does
not respond to longitudinal force at all.
- **Arm A (numerics H3), effort booking.** Drag, engine braking and brake force are different forces on different axles; throttle,
  brake pressure and gear say which is acting. In this model the booking can only act through the front axle's friction circle.
- **Arm B (physics H3), rear stiffness falls with longitudinal force.** A driven or braked tire has less cornering stiffness, which
  rotates the car under power and under braking.

## Arms (module `r4/y5/y5model.py`, which replaces the harness's `prepare` and `run` in memory; `data/` is not edited)

Both arms are V1's procedure with one new fitted value, shared by all setups: `h.draw(fit_df, 40, 814)`, options `c.A`, rear grip
2.0, rear stiffness 35, score loss (`c.score_labels`), eight starts, `max_nfev` 200, `h.fit` itself. Selected fit: lowest objective.
- **Arm A (tier T1 inputs; evidence, a candidate arm only on an owner's ruling).** Per fix, T = d(speed)/dt + g x grade +
  2.4e-4 x speed^2 (the harness's drag switch with `CAR_DRAG`: drag goes to the body). T at or above zero is rear drive, as in V1.
  Of a negative T: brake pressure above zero: brake force, **bias** (fitted, bounds 0.30 to 0.95, V1's fixed value is 0.65) to the
  front and the rest to the rear; brake pressure zero, throttle under 0.05 and gear 1 or higher: engine braking, all to the rear;
  otherwise (on throttle, or gear 0): to the body, no tire force, still counted in the load transfer. No engine braking is booked
  while the brake is pressed. The parts are formed at each fix from that fix's brake, throttle and gear and interpolated to the
  5 ms grid like the other inputs. Starts: V1's eight, bias 0.55 or 0.75 by the parity of the three grid indices.
- **Arm B (no new input; the round's only unconditional candidate arm).** Rear cornering stiffness divided by
  (1 + **k** x |rear longitudinal force| / rear axle load), drive and braking alike, force after the grip cap, load as the harness
  computes it. k fitted, bounds 0 to 3; grip cap and friction circle untouched. Starts: V1's eight, k 0.2 or 0.8 by the same parity.
  (A brush tire gives a slope of about 1 / (3 x grip), so k near 0.25 is the textbook size.)
- **Arm A+B**, both new values, seed 814 only, run only if neither A's nor B's kill fires.
- **Seeds.** 814 for everything. B is refitted on seeds 815 and 816 (three rotations each) only if its kill does not fire on 814.
- **Neutral.** Arm B's neutral is k = 0. Arm A has no neutral bias (drag and engine braking move whatever the bias), so its
  neutral is the booking switched off. With both off the module must equal the harness exactly (done on 200 turns: identical arrays).

## Gates before any arm is read (if one fails, nothing else is run and the report says so)

1. V1's saved values (`r2/z3/eval/V1_r{k}_814.pkl`) through this module on the three check frames: per-turn `sse` equal to the saved
   table, and `merit.merit` gives 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4.
2. This module's fit with no new value on rotation 1, seed 814: objective 2.6119 on 8 of 8 starts, ratio 15.71.
3. My table code on V1's predictions: bias -2.85 deg/s (physics), gain 0.94 and 0.92 (numerics, brake over 5 bar, lateral g 0.8 to
   1.1 and above 1.1), and numerics's gains by phase (0.95 brake over 5 bar, 0.94 throttle over 0.6, 1.01 coasting).

## Predictions (rows of the figure; V1 is 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4)

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Other |
|---|---|---|---|---|---|---|---|---|
| A, numerics | | | | 12.3 | | 11.7 to 12.0 | unchanged | gain (below) at or above 0.95 |
| A, mine | 17.0 to 17.2 | 11.25 to 11.55 | 11.05 to 11.35 | 12.5 to 12.85 | 24.5 to 24.8 | 12.1 to 12.35 | 39.9 to 40.9 | gain 0.95 to 0.97; bias fitted 0.30 to 0.55, at its lower bound in at least one rotation |
| B, physics | 16.8 to 17.1 | | | 12.4 to 12.7 | | 11.9 to 12.2 | unchanged | bias (below) from -2.85 to within 1.43 |
| B, mine | 17.0 to 17.3 | 11.3 to 11.6 | 11.05 to 11.35 | 12.6 to 12.9 | 24.5 to 24.9 | 12.15 to 12.4 | 39.9 to 40.9 | bias -2.5 to -1.5; k 0.3 to 1.5; no extreme on a check frame |

My expectation: A's gripping row improves by under 0.3 (its kill fires on that clause, not on the gain); B's bias does not halve,
because at 0.9 to 1.1 lateral g under power the model's front axle is close to its grip limit and a softer rear adds little
(its kill fires on that clause). "Unchanged" for the sliding row is read as within 0.5 of V1.

## Kills (exact readings; all on the check dates of the three rotations together, seed 814, V1 from gate 1, unrounded values)

- **A fires if** (a) gain = sum(model yaw x gyro yaw) / sum(gyro yaw^2) over fixes of gripping turns with brake above 5 bar and
  |`lat_g`| above 0.8 is below 0.95 (the two bands 0.8 to 1.1 and above 1.1 are reported beside it; V1 0.94 and 0.92), **or**
  (b) V1's gripping row minus A's is under 0.3.
- **B fires if** (a) the bias, mean of (model yaw minus gyro yaw) x sign(`lat_g`) over fixes of gripping turns with |`lat_g`| above
  0.9 and up to 1.1 and `long_g` above 0.25 (`d03_grip.py` table A's bins), is beyond 1.43 in size on either side (V1 -2.85), **or**
  (b) the gentle or the medium row is above V1's by 0.2 or more, **or** (c) `h.evaluate` counts any extreme at the fitted values
  with front grip x 1.1 on any rotation, check frame or fit frame, gripping or sliding.
- A prediction missed without a kill clause firing is reported as missed, not as killed.

## What will be reported

1. Rows against V1 for each arm: the seven rows, runs of 0.3 s or more (136 turns) and of 0.12 to 0.3 s (252), direction changes
   with and without flagged turns; each with turns, dates, the figure (`merit._one` on the subset), the pooled value
   (100 x sqrt(sum of squared error / sum of squared yaw) over the subset's fixes), and the per-rotation figures.
   Against V1: per-date RMSE difference (mean, standard error, share of dates below zero), and the difference of the figure.
   Bootstrap: the dates having the row are resampled with replacement 2,000 times (`np.random.default_rng(814)`), the figure is
   recomputed for arm and V1 on each resample; 2.5 to 97.5% percentile intervals for each level and for arm minus V1.
2. The gate: per-date RMSE of model minus formula (formula refitted on each rotation's fit frame), the four types and direction
   changes with and without flagged turns, mean and standard error over the 27 dates and per rotation, limit +0.25.
3. Fits: values per rotation, objective, evaluations, stop status; values at bounds (`h.at_bounds`, plus k under 0.01 as "at
   neutral"); the eight starts (`c.reaching`, `c.spread`); the new value over starts and over rotations.
4. Extremes (`h.evaluate`): at the fit and at ratio and front grip +-10%, check and fit frames, gripping and sliding apart;
   nonfinite counts; the sliding row at each of the four changes (a move of more than 3 is reported as a fit on a cliff).
5. The frozen flag on the simulated yaw (|steering| above 20 deg, |simulated yaw| above 8 deg/s, opposite signs, run of 0.12 s or
   more) against the measured flag: hit (a simulated run starts within 0.5 s of the start of the turn's longest measured run),
   miss, false alarm (a simulated run on a gripping turn), and the onset time error of hits (simulated minus measured start).
6. Bias table as numerics's (`checks8.py`: phase, lateral g, phase x lateral g, wheel slip x steering rate; fixes, share of
   gripping squared error, % of rms yaw, gain) and as physics's (`d03_grip.py` table A: turn-signed mean error by lateral and
   longitudinal g), for V1, A and B. rpm, `lat_g` and `long_g` are used here as diagnostics only.
7. If run: A+B (items 1 to 5), and B on seeds 815 and 816 (rows, gate, fitted values, extremes).

## Not done

No held-out or chronological score; `chair_only/` is not opened; no edit to `data/` or `r1/` to `r3/`; no tracked file changed;
no commit. No arm, form, bound or threshold beyond those above; a change of plan goes in the report, not here.
