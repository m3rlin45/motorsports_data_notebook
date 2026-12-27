# Round 4 memo: m4-physics (vehicle dynamics and tires)

## Summary

1. 14% needs sliding at or below 24.0 with gripping at 12.4, 27.5 with 11.6, or 29.8 with 11.0. The best I measured is sliding 26.8 (hold with the gyro's timing) and gripping 11.5 (repeating error removed). So 14 is in reach only if a slide can be recognised from the inputs about as well as the gyro flags it.
2. 12% needs sliding 22.1 with gripping 10.3; 10% needs sliding 16.4 with gripping 9.0. No bound I measured comes near either. I cannot show they are unreachable; the ceiling test in section 6 is what would.
3. Slides are not started by anything distinctive in the commands. Against unflagged passes of the same corner at the same place, a flagged pass has the same throttle, brake and gear, and is 0.8 m/s faster with 0.06 g more lateral g.
4. Rivals: wheelspin precedes about one long slide in five (23% against a 5% base); braking (14% against 14%) and lifting (2% against 2%) match the base; 1 to 3% begin just after a change of direction, but 145 of the 388 end in one.
5. In every class the car keeps turning after the wheel has reversed: measured yaw crosses zero 0.36 to 1.34 s after the steering does, V1's after 0.16 s. V1 has at most 3.5 deg of sideslip where the car swings 6.5 deg (median).
6. Rear grip values tried with V1's other values and no refit (1.6, 1.4, 1.25, 1.15, 1.05): none follows the slides. 1.6 changes nothing (sliding 40.3); 1.4 worsens sliding in all three setups and brings 169 extremes; the better of 2.0 and any lower value turn by turn leaves sliding at 40.0 to 40.3.
7. The measured rear carries 1.03 times its load sideways through a slide, about what it carries in ordinary passes of those corners (1.01). My reading: the slide is a state the driver holds, and the replay has no such loop.
8. Holding V1's limit turn through the slide gives sliding 26.8 and all turns 14.5 with the gyro's onset, and 29.7 and 14.9 when started at the first opposite-lock sample (flag still from the gyro). A crude rule with V1's own yaw in place of the gyro gains nothing (sliding 37 to 38, gripping 12.8 to 13.5). Recognition is the open problem.
9. Gripping turns: error that repeats by place gives 11.6, by lateral and longitudinal g 11.9, both 11.5, one gain per session 11.8. The gain is in near-limit turns (12.9 to 11.7).
10. Matched passes: gripping turns differ by 10.0 to 11.1% per pass across dates at near-equal inputs (an upper estimate of their floor). Flagged turns matched with flagged turns differ by 22.3%, falling to 17.4% for the closest third; that is conditional on the gyro's flag, so it supports the hold, not the recognition.
11. Ranked: H1 a slide is a held limit turn; H2 error that belongs to the place; H3 V1's rear ignores drive and braking; H4 wheelspin onsets.
12. My expectation for this cycle is all turns 15 to 16. My size predictions missed in cycle 1; figures here are tied to bounds measured in this memo, and where one is a judgement it says so.
13. This file was revised after the slate was merged from its first version. Section 9 lists what changed. The predictions and kills quoted in `brief-y2.md`, `brief-y3.md` and `brief-y5.md` are unchanged.
14. Owner: commands (throttle, brake, gear) apart from rpm; reading the steering ahead of time; maps by place; whether a held-limit rule is still the model; extremes inside slides; what follows if the ceiling test puts the gripping floor at 10.

## 1. What was run

All on the development check dates of the three rotations (27 dates, 7,668 turns), measured signals as diagnostics only, nothing fitted, three workers. Scripts and derived tables are in `r4/m4-physics/`.

- `d01_build.py` re-simulates V1's saved fits (`r2/z3/eval/V1_r{k}_814.pkl`) and reproduces the chair's row: all 17.2, gentle 11.4, medium 11.2, near limit 12.9, direction change 24.7, gripping 12.4, sliding 40.4.
- Slides: `d06_onset.py` (onsets, same-place base), `d13_classes.py`, `d08_reargrip.py` (rear grip changed, no refit), `d10_hold.py` and `d12_followup.py` (held limit). Gripping: `d03_grip.py`, `d04_saved_and_maps.py`, `d09_steer_rate.py`, `d12`. Ceiling and sizing: `d05_matched.py`, `d07_bounds.py`, `d12`.
- Definitions. Over-rotation is measured yaw rate minus lateral g times g over speed, integrated. For a flagged turn the tail-out swing is the rise of over-rotation (signed by the yaw during the opposite lock) up to its peak near the opposite lock; onset is where 15% of that rise is reached. Axle "lateral over load" is the rigid-body balance from lateral g, yaw acceleration and longitudinal g with the model's geometry. Wheel slip is rpm over speed against the session's median for that gear. Inside one session and gear the 5 to 95% spread of rpm over speed on the calibration fixes is 3.1% (median over 220 session-gear cells, from `d02_slides.py`); that is scatter within a session. I did not measure how the constant differs between sessions.

## 2. The measured slides

Verified.

- Size: tail-out swing median 6.5 deg, 90% point 11.8, 99% point 35.5; 9 of 388 are below 3 deg (unflagged turns: median 2.0, 99% point 6.8). Onset to opposite lock 0.78 s (quartiles 0.56 to 1.08); onset to peak 0.96 s.
- Where the error is: onset to peak holds 56% of the flagged turns' squared error in 8% of their fixes. That is a third of V1's squared error over all turns in under 1% of all fixes.
- By class (share of V1's squared error over all turns; time from the steering crossing zero to the yaw crossing zero, median where it crosses):

| Opposite lock | Car keeps turning one way | Car turns the other way within 2 s | Share of all squared error | Tail-out swing | Yaw crosses after, measured | V1 |
|---|---|---|---|---|---|---|
| 0.12 to 0.3 s | 177 turns | 75 | 17.0% | 5.4 to 6.2 deg | 0.36 to 0.44 s | 0.16 s |
| 0.3 to 0.6 s | 50 | 39 | 15.6% | 7.7 to 8.5 | 0.68 to 0.80 | 0.16 |
| 0.6 s or more | 16 | 31 | 24.0% | 11.8 to 14.3 | 1.16 to 1.34 | 0.16 |

  The 47 longest hold 24% of all of V1's squared error. In the one-way turns the yaw never crosses in 57 to 63%: the wheel comes back and the car carries on.
- What V1 does (136 turns with 0.3 s or more, medians, turn-signed):

| Seconds from onset | -1.0 | 0 | 0.24 | 0.48 | 0.76 | 1.0 | 1.48 |
|---|---|---|---|---|---|---|---|
| Measured yaw, deg/s | 30 | 35 | 35 | 34 | 31 | 25 | 15 |
| V1 yaw, deg/s | 28 | 27 | 23 | 12 | -10 | -17 | -15 |
| Steering, deg | 73 | 64 | 43 | 4 | -33 | -42 | -23 |
| Throttle | 0.18 | 0.34 | 0.35 | 0.36 | 0.37 | 0.36 | 0.44 |
| Wheel slip | 1% | 4% | 5% | 6% | 7% | 6% | 3% |
| Rear lateral over load | 1.11 | 1.03 | 1.05 | 1.03 | 1.02 | 1.00 | 0.85 |

  V1's largest sideslip inside any flagged turn is 3.5 deg (median 1.5). The car turns on at the limit rate with its tail out; the model has no tail-out state, so it follows the wheel.
- Base rate. For 379 of the 388 I found unflagged passes of the same corner (2,952) and read them at the place where the slide began. Half second before:

| | Flagged | Same place, unflagged | Paired difference (share of pairs above zero) |
|---|---|---|---|
| Throttle | 0.30 | 0.25 | -0.01 (45%) |
| Longitudinal g | 0.07 | 0.05 | 0.00 (51%) |
| Speed, m/s | 23.0 | 21.8 | +0.8 (69%) |
| Lateral g | 1.08 | 1.03 | +0.06 (70%) |
| Yaw, deg/s | 27.8 | 25.9 | +1.9 (75%) |
| Steering, deg | 64 | 62 | +1.7 (59%) |
| Front lateral over load | 1.11 | 1.04 | +0.09 (77%) |
| Rear lateral over load | 1.03 | 1.01 | +0.04 (60%) |

- Rival mechanisms, weighted by that comparison:

| Mechanism | Flagged | Base | Weight |
|---|---|---|---|
| Limit exceeded in steady part-throttle cornering (a little more speed) | part throttle 68% (75% with 0.3 s or more) | 59% (66%) | Most of them |
| Wheelspin: wheel speed 8% over road speed before onset | 12% of all; 23% with 0.3 s or more; 27% of swings above 8 deg | 4%; 5%; 7% | About one long slide in five; few short ones (6% against 4%) |
| Braking or trail braking | 14% (9% with 0.3 s or more) | 14% (9%) | No more than base |
| Lift-off | 2% | 2% | None |
| Flick: lateral g changed sign within 1 s before onset (2 s) | 1% (3%) | | None as a cause |
| Entry to the next turn made with the tail out | 145 of 388 turn the other way within 2 s after the opposite lock | | 37% of the flagged turns, 25.5% of all squared error; same persistence as the rest |
| Deliberate drifting | 59 of 72 sessions have a flagged turn; 0.3 s or more in 44 sessions, 23 dates; ten places hold half | | Cannot be told from the inputs; not a few sessions |

Conjecture: most are ordinary limit oversteer in second and third gear corners (onset speed quartiles 18 to 28 m/s), separated from a gripping pass by about 4% in speed, which I expect is inside the day-to-day variation of grip. I did not measure that variation. Whether the slide causes the change of direction in the 145 or the driver starts it on purpose, I cannot tell.

## 3. What the rear axle needs

Verified.

- The rear plateau. During the opposite lock the rear carries 1.03 times its load sideways (quartiles 0.92 to 1.11) at throttle 0.34, with drive at about 0.18 of its load. It stays flat for the first second (table above): no sign of a peak followed by a fall. In gripping turns at the same longitudinal g the rear's 90% and 99% points are 1.13 and 1.28.
- V1's 2.0 and V3's fitted 1.43 to 1.48 are both above that plateau, and so are V1's front grips (A 1.21 to 1.33, B 1.28 to 1.31, C 1.41 to 1.44).
- Rear grip changed, V1's other values kept, front not refitted (`d08`, `d12`):

| Rear grip | All | Gripping | Sliding | Extremes, gripping / sliding | Sliding turns 20% better, of 388 | Better of this and 2.0 per turn, sliding |
|---|---|---|---|---|---|---|
| 2.0 | 17.2 | 12.4 | 40.4 | 0 / 0 | | |
| 1.6 | 17.1 | 12.3 | 40.3 | 0 / 0 | 3 | 40.1 |
| 1.4 | 53.0 | 45.0 | 90.8 | 153 / 16 | 16 | 40.0 |
| 1.25 | 643 | 609 | 820 | 3,266 / 288 | 5 | 40.1 |

  At 1.6 the simulated sideslip passes 5 deg in 0.3% of sliding turns. At 1.4, by setup: A gripping 12.5 to 17.9 and sliding 43.3 to 44.4 (1 of 76 sliding turns better); B 12.4 to 14.9 and 41.0 to 43.6 (13 of 276 better, 32 worse); C, whose front grip is above 1.4, has 107 of the 169 extremes. On turns with no extreme at 1.4, sliding is 43.3 to 43.5 in A and 41.5 to 42.8 in B. 1.15 and 1.05 are worse than 1.25.
- V3, the one joint fit on record (rear grip fitted with everything else, 1.43 to 1.48), scores 17.1 / 12.3 / 40.3 and has 157 gripping and 19 sliding extremes at front grip +10%.
- So among the values tried there is none at which the model follows the slides; it goes from never sliding to spinning. The limits of this test are the missing refit of the front and the gap between 1.6 and 1.4.

Reading (conjecture, consistent with the above). A slide is an unstable state that the driver holds. The recorded wheel is the driver's correction for the real car's angle. A replay that integrates sideslip through a saturated rear has nothing to hold it: a rear limit wrong by 5% is a yaw acceleration of about 11 deg/s2 with nothing to oppose it, against a measured over-rotation of about 7 deg/s (6.5 deg in 0.96 s). What the rear needs is therefore not a grip value. The model has to stop integrating through the slide and carry the limit turn instead (H1).

## 4. What limits gripping turns at 12%

Verified (gripping turns, 1.42 million fixes).

- The error is slow: its 1 s running mean alone scores 9.6; the remainder 6.7.
- Little of it repeats. Bounds, each a diagnostic that uses check dates (maps learned on the other two check groups):

| | All | Gentle | Medium | Near limit | Direction change | Gripping |
|---|---|---|---|---|---|---|
| V1 | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 |
| Mean error by place (8 m cells) | 16.7 | 12.9 | 11.3 | 11.7 | 24.5 | 11.6 |
| Turn-signed mean error by lateral g, longitudinal g and speed | 16.9 | 11.1 | 11.1 | 12.2 | 24.5 | 11.9 |
| Both, one after the other | 16.7 | 11.8 | 10.9 | 11.7 | 24.6 | 11.5 |

  By circuit the place map gives Tsukuba 10.2 to 9.0, Fuji 12.1 to 11.5, Sodegaura 13.5 to 12.9. It makes gentle turns worse. One gain per session, fitted on the same turns, gives 11.8 (the gain differs by 3.6% between sessions, 1.7% within a date).
- The chair's per-turn shift and gain is 10.3. Nothing I measured that a model could carry from one date to another gets gripping below 11.5.
- Where the bias is: at 0.9 to 1.1 lateral g the model turns less than the car by 2.9 deg/s above 0.25 g of acceleration, 1.2 at 0.1 to 0.25, 0.0 at steady speed, 0.8 at 0.1 to 0.3 of braking and 1.6 at 0.3 to 0.6. Under power and under braking the car rotates more than V1.
- Fast steering: fixes with the wheel moving above 60 deg/s are 13.7% of fixes and 33.5% of the gripping squared error. The model turns less than the car both when the wheel is wound on (1.1 deg/s; 5.0 above 150 deg/s) and when it is wound off (1.2; 2.9). Winding off with the car still turning is the slide pattern at small size; I did not separate it from turn-in lag.

## 5. Hypotheses, ranked

**H1. A slide is a held limit turn; the model must carry it instead of integrating through it.**
- Mechanism: section 3. Once the rear is saturated the turn rate is set by the grip limit and speed, not by the wheel, until the car is caught or turns the other way.
- Evidence. From measured onset to the end of the opposite lock, "V1's yaw at onset times onset speed over speed" has an RMSE of 12.5 deg/s where V1 has 27.1; 354 of 388 turns improve by 20% or more and 1 worsens. Rows: sliding 26.8, direction change 18.4, all 14.5 (held to the peak only: 29.5, 19.7, 15.1). Started at the first opposite-lock sample with V1's yaw from 1 s earlier (flag still from the gyro): 29.7, 19.2, 14.9. Adding the rate at which the road wheels unwind makes it worse (13.6 deg/s), so I drop that. Independently, the mean measured yaw of three matched passes scores 24.4 on sliding turns (`d07`).
- What is not measured: the flag is defined by yaw against the wheel, so improvement inside the run is partly built in. The cost is false alarms on ordinary changes of direction. A crude rule that puts V1's own yaw from 1 s earlier in place of the gyro and holds while the wheel stays opposite fires in 91 to 96% of sliding and 1.9 to 2.4% of gripping turns and gains nothing: sliding 37.3 to 38.4, gripping 12.8 to 13.5 (limited to opposite lock under 0.6 or 1.0 s; unlimited it wrecks every real change of direction, all turns 58.7). It cannot tell an opposite lock from the next turn and has no rule for ending the hold.
- Prediction (as quoted in `brief-y3.md`, unchanged): with a rule that sees only inputs and V1's own simulated state, sliding 40.4 to 30-35, direction change 24.7 to 20-22.5, all 17.2 to 15.1-16.1; gentle, medium and near limit within 0.1; gripping not above 12.6.
- Kill (unchanged): sliding stays above 37, or gripping rises above 12.6, or the rule fires in more than 2% of unflagged turns.
- Recorded before any Y3 result: the range has no measured bound behind it. After the crude-rule check I think it is optimistic and would say 31 to 37; the quoted prediction stands.
- Cheapest experiment: no simulation beyond V1's saved fits. On the fit dates of each rotation build the recogniser from steering, speed, throttle and V1's simulated yaw and axle forces (candidates: simulated lateral g before the wheel reverses, wheel rate, how long the wheel stays opposite), with a rule for ending the hold. Score the seven rows on check dates in two versions, past steering only and reading up to 1 s ahead; report hits and false alarms against the frozen flag. One experimenter, minutes of compute, `dev_extra.pkl` for throttle only.

**H2. Part of the gripping error belongs to the place, not the car.**
- Mechanism: bank, camber and grade as mapped differ from the road under the car's line; the error repeats at the same place across dates.
- Prediction, bounded by the place-map row: an effective-bank correction per place, fitted on fit dates with lateral g as the second residual, takes gripping 12.4 to 11.6-12.0 and all 17.2 to 16.6-16.9; sliding unchanged. By type the measured bound moves near limit only (12.9 to 11.7) and makes gentle worse (section 4).
- Kill: under 0.3 gained on check dates, or the map from one group of dates does not help another.
- Cheapest experiment: residual map by place from fit dates, applied to check dates through the harness's bank input; position from `dev_extra.pkl` (x, y); one experimenter, one re-simulation per rotation.

**H3. V1's rear does not respond to drive or braking.**
- Mechanism: in `_axle` the lateral force at small slip is stiffness times slip whatever the longitudinal force, and at grip 2.0 the circle never bites. A real tire loses cornering stiffness as it is driven or braked, which rotates the car under power and under braking; that is the sign of the bias in section 4. This is not the constant rear stiffness cycle 1 found unidentified from 30 to 130: delay and front stiffness can absorb a constant, not a change with drive and braking.
- Prediction, bounded by the regime-map row: rear cornering stiffness scaled down with the longitudinal force (one parameter; the grip cap left where it is, so the spin wall does not move) takes gripping 12.4 to 11.9-12.2, near limit 12.9 to 12.4-12.7, all 17.2 to 16.8-17.1 (as quoted in `brief-y5.md`, unchanged); sliding unchanged. The bias above 0.25 g of acceleration at 0.9 to 1.1 lateral g falls from 2.9 to under 1.5 deg/s.
- Kill: that bias does not halve, or gentle or medium worsen by 0.2, or any extreme appears at front grip +10%.
- Cheapest experiment: a new module beside the report wrapping the harness; V1's procedure with one added parameter on the three rotations; one experimenter, about the cost of Z3's V1 runs. H2 and H3 together are bounded by 11.5.

**H4 (rival for the slides). Wheelspin takes the rear's sideways grip.**
- Mechanism: combined slip. The model takes drive from the change of speed, which is small (0.07 g) while the wheels spin.
- Prediction: it can time at most the 23% of long slides that show it, so sliding 40.4 to 38-40 and all turns down by under 0.5; the other rows unchanged. It needs rpm, which is a response of the car.
- Kill: on fit dates the same-place comparison shows less than twice the base rate, or slip before onset does not rank slides above gripping passes better than speed does.
- Cheapest experiment: repeat `d06`'s same-place comparison on fit dates with rpm, gear and speed from `dev_extra.pkl`; no simulation; one experimenter, minutes. Run it only if the owner would consider rpm as an input.

## 6. The ceiling test I would trust: matched passes

Idea. Two passes of the same corner with the same input histories get the same prediction from any deterministic model driven by those inputs and by constants per setup. Half the mean squared difference of their measured yaw is therefore error no such model can remove.

Pilot (`d05`, `d07`, `d12`). Same circuit and setup period, start, middle and end within 12 to 20 m, mapped by position. Inputs compared: steering, speed, throttle (distance 1 = 10 deg of wheel, 1 m/s, 0.15 throttle, RMS).

- Gripping turns, V1's prediction removing the effect of the remaining input difference, non-repeating part per pass: other dates 10.0 (nearest pass, equal variances assumed), 10.4 (three nearest), 11.1 (variances of turn and match solved separately); same day 8.3, 8.8, 9.5. Coverage 81 to 93%. Median distance of the nearest pass 1.06, which is not small, so these are upper estimates. Relative to V1's error on the same turns the figure did not fall across the three closest quartiles of distance (0.75 to 1.21): weak evidence that it is not all input mismatch.
- Sliding turns. Matched against any pass the test fails: the matches are mostly gripping passes and V1 as corrector does the work. Matched with flagged passes only, no corrector: other dates 22.3 (280 of 388 matched, median distance 2.08), by thirds of distance 17.4, 20.4, 28.8 at 1.72, 2.08, 2.94; same day 20.3 (258 matched), 16.6, 18.8, 23.1. With V1 as corrector it is worse (27.8, 25.1). It falls steeply with distance and shows no floor. The flag comes from the gyro, so this pairing selects on yaw: the figures are conditional on knowing that the turn is a slide. They say that, given a slide, its inputs fix its yaw closely (the hold in H1); they say nothing about recognising one, and they are not a floor.
- I give no all-turns figure from the pilot.

How to run it without fooling ourselves.
1. State before running: the distance, five tolerance bins, both pools (other dates; same day) and the extrapolation (a line in squared distance to zero). The intercept, put through `merit.py` on the covered windows beside V1 on the same windows, is the floor estimate.
2. Gripping turns: repeat with the formula in place of V1 as corrector, and with none. If the three intercepts differ by more than 0.5, the corrector is doing the work and the test has failed for that row.
3. Sliding turns: pairs are chosen on position and inputs only, never on yaw or on the flag, as `brief-y1.md` item 1 rules; if too few twins exist, the answer is "no floor available". Pairing flagged with flagged (my pilot) is a separate figure, conditional on the flag, and never a floor.
4. Report coverage for each row; no figure for a row with under 80% of its windows, and no all-turns figure unless both rows qualify. Intervals by resampling dates.
5. Run the distance with and without brake, gear and rpm. If the intercept falls when they are added, they carry information the model lacks; that is the evidence for the owner's input decision.
6. Development dates only. It reads no reserved date and fits nothing.

What it would decide: 10 needs gripping at 9.0. If the gripping intercept across dates stays near 10 or above, 10 is beyond any model of this kind and 12 needs sliding at 22 or below.

## 7. Owner's decisions

1. Inputs under #814. Throttle, brake pressure and gear are driver commands; rpm is rear wheel speed, a response of the car and the closest of the four to measured motion. My view: commands yes, rpm only if H4's fit-date check shows it is worth it. Evidence so far: the commands do not separate flagged passes from unflagged ones (section 2).
2. Reading the steering ahead. The opposite lock starts 0.78 s after the slide begins, and starting the hold there instead of at onset costs 2.9 on the sliding row (29.7 against 26.8). Telling an opposite lock from the next turn also needs the wheel's next half second or more. It is an allowed input used out of time order, and in a slide the wheel is the driver's report of the motion. Allowed or not?
3. Maps by place. Bank and grade already enter by position. Is an effective-bank correction learned from the residual by place (H2) an allowed input? I would not allow a curvature map: it predicts the turn without the steering.
4. Is a model that switches to a held-limit rule in a recognised slide (H1) still the model #1137 asks for? It is not a rigid rear and not the formula, but for under 1% of fixes it is a rule in place of the two-wheel equations.
5. Extremes inside measured slides. Sideways speed above forward speed is 45 deg of sideslip. Measured tail-out swings in the 388 flagged turns: median 6.5 deg, 99% point 35.5; 10 above 20 deg, 5 above 30, 3 above 45 (88.6, 54.5, 50.4, each with opposite lock of 1.3 s or more). So a simulated extreme inside a measured slide is nearly always a spin the car did not have. My view: keep it disqualifying, with the turns whose measured swing passes 30 deg listed and exempt.
6. If the ceiling test puts the gripping floor near 10, then 10 is beyond the allowed inputs. The choices would be to stop at the furthest milestone reached, to allow same-day information, or to judge the gripping and sliding rows separately.

## 8. Limits of this memo

- Lateral g and position come from GPS; I did not check their smoothing. The axle figures assume V1's geometry and a rigid body. Wheel slip assumes no clutch slip and is unknown in 13% of flagged turns (gear changing).
- Tail-out swing integrates a difference of two measured rates; the three largest values may include drift.
- The bounds in sections 4 to 6 are diagnostics on check dates, not scores of candidates. The sweep in section 3 is a sensitivity with no refit.
- Not separated: day-to-day grip variation; turn-in lag against small slides in the fast-steering error; how far the place map and the session gain overlap.
- How `kind` is assigned is not in the committee's data files. Measured: in 154 of the 356 flagged direction changes the yaw never passes 8 deg/s the other way anywhere in the window, against 0 of 515 unflagged ones. Inference: for those 154 the label comes from the opposite lock.
- Nonblocker: `d02_slides.py` used an unsigned search that mixes recoveries with onsets for the flagged classes; `d06_onset.py` replaces it. The only figure here from `d02` is the 3.1% in section 1.

## 9. Revision after the slate (2026-12-25, about 21:30 to 22:00)

The slate and briefs were merged from the first version of this file. Sections 1 to 8 were rewritten before I read the slate, the briefs or the other members' files. After reading the slate and briefs I restored the quoted predictions and kills, corrected the two readings marked "after reading" below, and added this section. No Y report existed in `r4/` when this was saved.

- Withdrawn: the first version's sliding and all-turns columns of the matched-pass pilot (24.5 to 29.1 and 12.4 to 13.5) and the sentences built on them ("12 is at the floor and 10 is below it", "10% is out of reach"). A slide's matches were mostly gripping passes, so that conversion did not hold. Section 6 now gives gripping only, plus slides matched with slides.
- Withdrawn: "the direction-change label on 356 of them is the counter-steer itself". 145 of the 388 flagged turns go on to turn the other way (section 2, class table).
- Withdrawn: "three routes agree that a model stops near 10 to 10.5"; the three figures measure different things.
- Added: the per-turn oracle at 1.6 and 1.4 and the split of 1.4 by setup (section 3); the claim is now scoped to the values tried with the front not refitted.
- Added: the hold started at the first opposite-lock sample (29.7), the crude rule without the gyro (no gain), the seven rows of the place and regime maps, and the gripping figure with variances solved separately (11.1).
- After reading: the 3.1% is scatter of rpm over speed within one session and gear, not a spread across sessions. `brief-y2.md` item 6 reads it as across sessions; that reading is not supported by my number.
- After reading: pairing flagged turns with flagged turns selects on yaw, which `brief-y1.md` item 1 forbids. The brief's rule governs; section 6 item 3 now says so, and the 22.3 and 17.4 are conditional on the flag.
- The slate's line for my gripping pilot (8.3 to 10.4) now reads 10.0 to 11.1 across dates and 8.3 to 9.5 on the same day.
- Unchanged: every prediction and kill quoted in the briefs. My later view of H1's range is recorded under H1 and does not replace it. The first version's expectation for the cycle was 14.5 to 15.5; it is now 15 to 16.
