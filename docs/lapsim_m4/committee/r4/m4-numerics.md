# Round 4 memo: m4-numerics (numerical methods and identification)

## Summary

1. **My reading: 14% is marginal, 12% is not reached by anything I can propose today, and I do not expect 10%.** My hypotheses together predict 13.5 to 14.
2. **The slides decide it.** With sliding turns left at 40%, gripping turns at their floor (about 6%) still give 13.3% for all turns.
3. **The sliding row is a timing problem.** A model that is perfect inside the slide but 0.12 s late scores 20% on sliding turns, 0.20 s late 26%,
   0.30 s late 31% (V1 today: 40%). With exact timing it scores 13%, because the rest of those windows keeps ordinary error.
4. **All turns, from that grid:** 14 needs slides timed to about 0.2 s at today's gripping level (14.2). 12 needs gripping 11 and 0.12 s (12.0), or
   gripping 10 and 0.20 s (12.1). 10 needs gripping 9 and about 0.10 s (10.1 at 0.12 s, 9.7 at 0.08 s).
5. **Gripping turns have room.** About 6% of turn rate (5 to 7 by type) does not repeat between laps of the same corner with the same inputs; V1 is at
   10 to 12.4%. The part that repeats (about 8%) is an upper bound on what a model can learn, because it also holds whatever belongs to the place.
6. **No drift.** On gripping turns V1's error does not grow with time in the window (12 to 13% from 1 s to beyond 8 s). The open-loop problem is slide onset alone.
7. **Lowering the fixed rear grip does not follow slides** (sensitivity only, no refit): at 1.45 it slides on 12% of the sliding turns, half of them
   more than 0.48 s late, and on 67 gripping turns; all turns go from 17.2 to 21.8.
8. **The lead I rank first is rear wheel slip** (engine rpm and gear against speed). It rises before the long slides (over 5% in 87% of them, base rate 10%),
   and on gripping turns the model turns less than the car where the wheels slip, also within one throttle band.
9. **Owner's decision that gates 14 and 12:** whether throttle and brake pressure, and rpm and gear, may be inputs. The only signal I found that times the
   long slides needs rpm and gear. Whether throttle alone would do is untested; the ceiling test's three input sets answer it.
10. **Small by my checks:** channel timing (0.3 points on gripping), one gain per date (0.5), gyro scale drift (0.2%). **Not seen:** roll or pitch
    mixed into the gyro, a delay that changes with speed.

Everything below marked "exploratory" is my own read-only check on the 27 development dates (scripts and their `out_*.txt` in `r4/m4-numerics/`).
V1 was re-simulated from its saved round-2 fits (`sim_v1.py` reproduces 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4). Nothing was fitted.

## 1. What I measured (exploratory)

**The grid that sizes the milestones** (`checks9.py`, table H6). All-turns figure; in brackets the sliding row. Rows scale V1's gripping error.
Columns: on the 388 sliding turns the 3 s around each slide (1 s before the opposing run starts to 2 s after) are replaced by the measured yaw shifted
in time (a model that is perfect there but late); the rest of those windows keeps V1's error, scaled like the row. First column: V1 on slides as today.

| Gripping | V1 on slides | Exact | 0.04 s | 0.08 s | 0.12 s | 0.20 s | 0.30 s |
|---|---:|---:|---:|---:|---:|---:|---:|
| 12.4 (today) | 17.2 (40) | 12.7 (13) | 12.8 (14) | 13.0 (17) | 13.4 (20) | 14.2 (26) | 15.1 (31) |
| 11.0 | 16.2 | 11.3 (12) | 11.4 (13) | 11.7 (16) | 12.0 (19) | 12.9 (25) | 13.9 (30) |
| 10.0 | 15.6 | 10.2 (11) | 10.4 (12) | 10.7 (15) | 11.1 (18) | 12.1 (24) | 13.1 (30) |
| 9.0 | 15.0 | 9.2 (10) | 9.3 (11) | 9.7 (14) | 10.1 (18) | 11.2 (24) | 12.3 (30) |
| 8.0 | 14.4 | 8.2 (9) | 8.3 (10) | 8.7 (13) | 9.2 (17) | 10.3 (23) | 11.5 (29) |
| 6.0 (floor) | 13.3 | 6.1 (6) | 6.3 (8) | 6.8 (12) | 7.4 (16) | 8.7 (22) | 10.0 (28) |

- The shift applies to the whole 3 s, not to the onset alone. Shifting the whole window instead (table H1) gives sliding 18, 26, 34 at 0.12, 0.20, 0.30 s.

**Where V1's error sits in time** (`checks1.py`).
- Gripping turns, by time since the window start: 15.6% in the first 0.5 s, then 14.1, 12.3, 12.1, 13.1, 13.4% (beyond 8 s). No growth.
- Sliding turns, relative to the start of the flag's opposing run: before -1 s the error is 17 to 18% (ordinary). The 0.5 s before the run holds 14% of
  sliding squared error with a mean error of -16 deg/s (the model turns less than the car); the 0.5 s after holds 43% (-28 deg/s); the next 0.5 s 16%.
  Model sideslip stays near 0.5 deg throughout.
- So the slide starts before the flag's run. **Onset has to be redefined from yaw minus path turn rate (diagnostic only) before anything is timed against it.**

**Replicate laps: the floor on gripping turns** (`checks3.py`, `checks9.py`). Pairs of windows at the same corner on the same day, different laps,
aligned by distance; V1's residual compared between the two laps.

| Match (steering rms difference, speed, throttle) | Pairs, dates | V1 | Does not repeat | Repeats | Lap-to-lap correlation |
|---|---|---:|---:|---:|---:|
| under 8%, 2%, 0.15 | 92, 15 | 10.2 | 5.9 | 8.3 | 0.67 |
| under 12%, 3%, 0.15 | 804, 27 | 10.4 | 5.9 | 8.6 | 0.68 |
| same, by type: gentle / medium / near limit | 58 / 509 / 180 | 11.0 / 11.0 / 9.6 | 7.4 / 6.2 / 5.4 | 8.2 / 9.0 / 7.9 | 0.55 / 0.68 / 0.68 |
| extrapolated to zero mismatch (regression over pairs under 20% steering, 5% speed) | | | 5.5 | | |

- Units: % of rms yaw on those pairs. Limits: "repeats" means with the inputs or with the place (camber, kerbs, bank error); error that differs between
  dates is invisible to it; there are only 2 matched direction-change pairs, so that type has no floor; sliding turns have no replicate at all
  (a sliding lap and a gripping lap of the same corner differ by 50% in steering).

**Instruments** (`checks1.py`, `checks2.py`, `checks3.py`, `checks4.py`, `checks5.py`, `checks6.py`), gripping turns.
- The stored yaw is the raw gyro times 0.973 (9 dates) or 1.139 (18 dates), steady over dates (0.9721 to 0.9747; 1.1387 to 1.1393). Against the GPS path
  turn rate its slope is 1.000 with sd 0.002 over dates. Scale is not a limit.
- Gyro minus path turn rate (lateral g x g / speed): 11.0% of turn rate with GPS lateral g, 10.6% with the accelerometer; the two lateral instruments
  differ by 6.9%. The best common lag changes nothing. Roll-rate and pitch-rate proxies explain 0.1% of it or less. It repeats lap to lap (correlation 0.63
  with the accelerometer, 0.46 with GPS). So a good part of it is motion: sideslip rate. V1's own sideslip rate is 4.2% and explains 15% of the measured one.
- Timing costs 1.06% of turn rate per 10 ms on gripping turns. One best shift per session moves gripping from 12.4 to 12.1. Best shift per turn does not
  change with speed (medians within 0.02 s in every band).

**Where the gripping error is** (`checks8.py`; shares of gripping squared error).

| Cut | Fixes | Squared error | % of rms yaw | Model gain on gyro |
|---|---:|---:|---:|---:|
| Coasting (throttle under 0.2, no brake) | 20% | 11% | 9.4 | 1.01 |
| Brake over 5 bar | 18% | 20% | 15.0 | 0.95 |
| Throttle over 0.6 | 31% | 30% | 15.7 | 0.94 |
| Wheel slip within 2%, steering rate under 60 deg/s | 56% | 33% | 10.9 | 0.99 |
| Wheel slip over 2% (either sign), steering rate under 60 | 15% | 22% | 12.3 | 0.96 |
| Wheel slip over 2% (either sign), steering rate over 60 | 4.5% | 21% | 18.9 | 0.90 |
| Wheel slip within 2%, steering rate over 60 | 6.4% | 10% | 14.3 | 0.97 |
| Lateral g under 0.4 | 14% | 7% | 24.0 | 1.07 |

- Wheel slip = (rpm / speed) over that date's median for the same gear at light throttle, minus 1; fixes within 0.3 s of a gear change left out.
- Brake over 5 bar above 0.8 lateral g: gain 0.92 to 0.94 (the model turns less); under 0.4 lateral g: 1.09 (it turns more).

**Wheel slip around the slides** (`checks7.py`). Largest slip in each half second, median over the 388 sliding turns: +1.1% (3 to 2 s before the run),
+3.1%, +4.3%, +6.2% (last half second; over 5% in 64%), +6.3% after, back to +2% a second later. Runs of 0.3 s or more (136): over 5% in the second
before in 87%, over 10% in 48%; brake over 5 bar in 6%. Shorter runs (252): 59%, 13%, 17%. Base rate on gripping near-limit and direction-change turns,
a random 1.2 s stretch: over 5% in 10%, over 10% in 0%. Caveats: the base rate is not matched to corner exits, and because the slide starts before
the run, slip may be partly the slide's effect. Cause and order are open until the onset is redefined.

**Rear grip sensitivity** (`sweep.py`; V1's other values, no refit, no value to be picked from it).

| Fixed rear grip | All | Gripping | Sliding | Simulated slides on gripping turns | On sliding turns |
|---|---:|---:|---:|---:|---:|
| 2.0 (V1) | 17.2 | 12.4 | 40.4 | 0 | 0 |
| 1.6 | 17.1 | 12.3 | 40.3 | 0 | 15 (4%) |
| 1.45 | 21.8 | 15.8 | 50.2 | 67 (17 extremes) | 48 (12%); 46 with an opposing run: late by 0.29 / 0.48 / 0.76 s (quartiles), 28% better than V1 |
| 1.35 | 164 | 153 | 247 | 869 (555 extremes) | 171 (44%) |

## 2. Hypotheses, ranked

### H1. Driven-wheel slip takes the rear's side force (the long slides and the smaller under-rotation on throttle)
- **Mechanism.** The replay infers the drive force from the recorded speed. Spinning wheels do not accelerate the car (longitudinal g is +0.03 in the half
  second before the run), so the model sees almost no rear demand exactly when the rear tire is used up. Engine rpm and gear give the slip directly.
- **Prediction.** Sliding 40.4 to 28 to 33 (the 136 long runs hold 71% of sliding squared error; halving to quartering that part). Gripping 12.4 to
  11.5 to 12.0 (bringing the slipping fixes to the level of the others removes 13% of gripping squared error). Direction change 24.7 to 19 to 21.
  All turns 17.2 to 13.8 to 15.2. Gentle and medium unchanged within 0.2.
- **Confound.** Slip of 2 to 5% under power is also how a driven tire makes force, and rpm reads the differential, which can spin one unloaded wheel.
  One exploratory check (`checks8.py`, table G9, gripping fixes above 0.8 lateral g): within a throttle band the model's gain on the gyro falls with slip.
  Throttle 0.2 to 0.6: 0.99 (slip within 2%), 0.96 (2 to 5%), 0.92 (over 5%). Throttle over 0.6: 0.95, 0.92, 0.84. So slip says more than throttle does;
  throttle over 0.6 without slip is still at 0.95, which slip does not explain.
- **Kill.** Before any model: with onset redefined, slip in the half second before onset does not separate sliding laps from gripping laps of the same
  corner on the same day (area under the curve below 0.75); or, date-blocked, slip explains nothing of V1's residual within throttle and lateral-g bands.
  After a fit: sliding above 36, or gripping fixes with slip over 2% still at gain below 0.95.
- **Cheapest experiment.** Step 1, no simulation, 30 minutes: onset from yaw minus path rate; slip lead with the matched base rate; date-blocked regression of
  V1's residual on slip within throttle and lateral-g bands. Step 2, about 1.5 hours: a new module where rear side force and stiffness are scaled by 1 / sqrt(1 + (slip / s0)^2), one new fitted
  value s0, V1's procedure otherwise, three rotations. Needs rpm, gear, speed from `dev_extra.pkl`. One experimenter.

### H2. Lateral g as a second residual places the rear axle (an enabler more than a gain)
- **Mechanism.** Yaw rate fixes the difference of the axle compliances and one lag; it cannot place the rear (cycle 1: free fits 42 to 86). The measured
  sideslip rate is about 2.6 times V1's (noise included) and V1 explains 15% of it. A rear that is this wrong cannot be asked to let go at the right moment.
- **Prediction.** Direct gain is small: V1's residual shares 8% of its power with (gyro minus path rate), so gripping 12.4 to 11.9 to 12.1 and direction
  change 24.7 to about 24. The identification gain is the point: rear stiffness within 15% and rear grip within 0.1 over three rotations and three seeds.
- **Kill.** Rear stiffness still ranges by more than 1.5 times over the nine fits; or any yaw row worse by more than 0.2.
- **Cheapest experiment.** New module with a two-part loss: yaw rate and path turn rate (model lateral force / speed against `lat_g` x g / speed, both in
  deg/s), each scaled by its non-repeating level; rear grip and stiffness free; nine fits, about 1.5 hours. Needs `lat_g` as a residual only, never as an input.

### H3. Speed changes are booked to the tires by a fixed 65/35 rule; throttle and brake pressure say which axle really carries them
- **Mechanism.** Coasting fixes are at 9.4%; brake over 5 bar 15.0%; throttle over 0.6 15.7%. Under heavy braking the model turns less than the car above
  0.8 lateral g and more below 0.4. Drag and engine braking are booked as brake force on both axles; engine braking acts on the rear only.
  Off throttle above 0.8 lateral g, where the rear wheels turn over 2% slower than the car the gain is 0.94, against 0.99 where they do not (table G9).
- **Prediction.** Near limit 12.9 to 12.3; gripping 12.4 to 11.7 to 12.0 (braking fixes hold 29% of gripping squared error; bringing them to 11% removes
  about 11%). Sliding unchanged (brake over 5 bar before 6% of long runs). The rear-grip wall under braking moves below 1.3.
- **Kill.** Gain under brake over 5 bar above 0.8 lateral g stays below 0.95, or gripping improves by under 0.3.
- **Cheapest experiment.** New effort rule in a new module: brake force only when brake pressure is above zero, split by one fitted bias; engine braking to the
  rear when off throttle in gear; drag to the body. X1's wall table, then V1's fit. About 1.5 hours. Needs brake, throttle, gear.

### H4. Quick reversals need left-right load transfer (not worth a slot before M5)
- **Mechanism.** Fixes with steering rate over 60 deg/s and no wheel slip: 6.4% of fixes, 10% of gripping squared error, 14.3% against 10.9% for slow steering.
- **Prediction.** At most gripping 12.4 to 12.1 (bringing those fixes to 10.9% removes 4% of gripping squared error). **Kill.** After H1 to H3 that cut is
  at or below 12%: nothing is left for it. **Experiment.** None this round; every arm's report shows that cut.

H1 and H3 overlap on throttle, and H1 and the fast-steering cut overlap (21 of the 34% of squared error at steering rates over 60 deg/s is also slipping).
Do not add the predictions: together I expect gripping near 10.5 to 11, sliding near 30, all turns 13.5 to 14.

**Every arm reports** all seven rows, the four gate margins against the simple formula, and extremes split by gripping and sliding (`cycle2.md`).

### Rival mechanisms for the slides, and the test that separates them
| Rival | What I have | Its prediction |
|---|---|---|
| Wheel slip under power (H1) | slip over 5% before 87% of long runs, base rate 10% | long runs improve, short runs less |
| A realistic rear grip saturated by the inferred drive force, no new input | sensitivity table: late, and false slides first | sliding stays above 38 after a refit |
| Lift-off or trail braking | brake over 5 bar before 6% of long runs, 17% of short | at most a sixth of sliding squared error |
| Not slides: response lag tripping the 0.12 s flag | best shift per turn moves sliding only 40.4 to 36.2 | short runs improve with H2 or H4, not with H1 |

**Separating test:** report the sliding row split by run length (0.3 s or more, shorter) and by context in the second before the redefined onset
(on throttle with slip over 5%; braking; neither), for every arm. Each rival claims a different cell.

## 3. The ceiling test I would trust: a bracket, not one number

**Floor (error no model can remove).** The replicate-lap table above, redone by an experimenter: matched on steering, speed, throttle and brake; by type
with pair counts; bootstrap over dates; direction changes matched in halves if whole windows do not match. Today's value: 5 to 7% on gentle, medium and
near-limit turns; none for direction changes.

**Achievable (error some model driven by the inputs does remove).** A black-box map from causal windows of the inputs (the last 2 s) to V1's residual.
- Fit on each rotation's fit dates, capacity fixed on an inner split of those dates, scored once on check dates with `merit`, all seven rows.
- Three input sets: (a) what #814 allows today (steering, speed, bank, grade); (b) plus throttle and brake pressure; (c) plus rpm and gear.
  The two gaps size the owner's two decisions.
- Feature list written first. Never: gyro, accelerometers, lateral g, course, x, y, lap, time of day.
- Control, gripping: target = V1 simulated with another rear stiffness; the box must recover at least 90% of the difference.
- Control, slides: target = V1 simulated at rear grip 1.35 (it slides on 44% of the sliding turns). If the box cannot follow a slide that the inputs
  do determine, its sliding row is void.
- Control, placebo: another lap's inputs must gain nothing. Control, place: a leave-one-circuit-out arm, because steering and speed histories identify the corner.
- It is an estimate, never a candidate.

**How to read it (written now).** The two sides are not symmetric.
- **A box below a line shows that line reachable with those inputs:** all turns at or below 14, 12 or 10 on check dates, or a row pair of the grid
  (for example gripping 11 with sliding 19 for 12).
- **A box that misses shows only that this box missed.** Only the floor can close a milestone, and it exists for gentle, medium and near-limit turns alone.
  With gripping at its floor of 6, 10% still needs sliding at or below about 28.
- **Nothing in the bracket bounds the sliding row from below.** Slides have no replicate, and the box is weakest there (finite memory through an
  instability). A miss on sliding with the slide control passed is evidence that 2 s of those inputs do not time the slides, not proof.
  Stopping on it would be the owner's call on cost, not a result.

## 4. What a fit can and cannot identify
- **A slide set off by a threshold in the simulated state gives the fit a cliff.** At V1's other values and without a refit, rear grip 1.6 gives no
  slide and 1.45 gives 67 false ones with 53 times the squared error on those turns. A refit may move the cliff (the rivals table leaves that open).
  My expectation, not a result: the slide has to be driven by a measured signal.
- **Recorded counter-steer is the driver's answer to the real car.** Replayed into a model that is not sliding at that moment it turns the model the
  wrong way (-28 deg/s in the half second after the run starts). Being right on average is worth nothing here; only timing is.
- **Yaw alone cannot place the rear stiffness, the delay and the yaw inertia separately.** H2 is the remedy; without it any slide-capable rear is unanchored.

## 5. For the owner
1. **rpm and gear as inputs.** They are measured motion of the driveline, so #814's "no leak" rule may exclude them. Evidence for: the slip numbers above.
   Whether throttle alone times the slides is untested. On my reading this gates 14% and 12%.
2. **Throttle and brake pressure as inputs.** Driver commands, not motion. They gate H3.
3. **Extremes inside a measured slide.** A model that follows a real slide will carry large sideslip there. If that still disqualifies, H1 cannot be a candidate.
4. **Lateral g as a second residual** is permitted by `cycle2.md`; shipping a two-part loss changes the published fit.
5. **The gyro scale.** If 1.139 is a mounting tilt (29 deg), the raw signal would also carry roll or pitch rate. I find no trace of that; the owner may know
   the mounting.

## Nonblockers
- `course` in `dev_extra.pkl` is in radians; my first use of it assumed degrees. I did not use it afterwards.
