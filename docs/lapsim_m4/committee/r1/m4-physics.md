# Round 1 memo: vehicle dynamics and tires (m4-physics)

Scope of the evidence. Everything I computed uses **outer fold 0's training turns only** (10,483 turns, 36 dates, loader `train(0)`),
the equal-arm fit selected for fold 0 in `docs/lapsim_m4/M4-balanced.csv` (ratio 14.70, delay 0.098 s, rear grip 2.000, rear stiffness 45.0,
front grip/stiffness A 1.151/36.3, B 1.266/32.0, C 1.335/26.1) and that fold's 96 shared fit turns. My replay reproduces its saved training
loss (group 2.9432, pooled 4.0550). Nothing was refitted and no held-out turn was scored. RMSEs below are pooled over samples, not date-averaged.
One fold and one fit: every number here is a pre-test, not a result. Scripts and their output order: `r1/m4-physics/s02_steady.py` to `s10_gentle.py`
(run as the brief says, with `PYTHONPATH` set to that directory; `s02` writes `samples_fold0.pkl`, a 516 MB per-sample table of the fold-0 training
turns that the later scripts read and that can be deleted when the round closes). Statements marked *Conjecture* I did not check.
The docs CSVs come from the held-out dates, so where I cite them it is as motivation only.
One slip, since corrected: the first version of `s05` also replayed the published fold-2 fit on `train(0)`, which contains fold 2's own held-out dates,
and printed spin counts by circuit. I used none of that output and the script now replays fold 0's fit only.

Terms. "Lateral g" is speed times yaw rate over g. "Longitudinal g" is the model's own input: d(speed)/dt plus g times grade (`bicycle.py:148`),
negative under braking; I bin it after a 0.5 s running mean. "Bias" is predicted minus measured yaw rate, signed so that positive means the model
turns more than the car. "Steady" samples are more than 0.5 s from both ends of a turn with steering moving slower than 20 deg/s.

## The steady-state law (the chair's first question)

Derived from `bicycle.py:45-77` and checked against `bicycle.simulate` on 12 constant-speed, constant-steer runs (agreement within 0.008 deg/s
up to 0.9 g and within 0.09 deg/s from 0.96 to 1.14 g, where my closed form's small-angle shortcuts show). With no longitudinal force, and n the lateral g the tires carry:

    steering wheel angle / ratio = L * yaw / speed + (mu_f / c_f) * atanh(n / mu_f) - (mu_r / c_r) * atanh(n / mu_r)

- Because stiffness is proportional to load, the weight split cancels. The small-angle understeer gradient is `1/c_f - 1/c_r` radians per g.
  Steady turning identifies only the ratio, that difference and the shape of the knee. The level of the two stiffnesses is not identified by steady turning.
- The simple formula (`turns.py:150-171`) is this law with `scale = 57.3 * ratio * L`, `extra = 57.3 * ratio * (1/c_f - 1/c_r)` and equal front and
  rear grip (1.283). A rigid rear is one way to get there, but any rear stiffness with equal grips gives the same steady curve. So the rear does not
  have to be rigid for the model to contain the formula in steady state. What the formula lacks is bank and any effect of longitudinal force.
- At the bounds the rear is not rigid. Its compliance (1/45 rad/g, 18.7 deg/g at the steering wheel) is 0.81, 0.71 and 0.58 of the front's in A, B and C.
  The fitted understeer (4.5, 7.6, 13.6 deg/g for A, B, C) is a small difference of two large numbers.
- Would the loss keep falling past the bounds? On the 96 fit turns, moving along the ridge (`1/c_f - 1/c_r` held, nothing else changed):

  | rear stiffness | 25 | 35 | 45 (bound) | 60 | 90 | 200 |
  |---|---:|---:|---:|---:|---:|---:|
  | pooled RMSE | 4.947 | 4.482 | 4.055 | 4.017 | 4.019 | 4.061 |
  | group-mean RMSE | 3.452 | 3.165 | 2.943 | 2.886 | 2.863 | 2.878 |

  It falls another 1% (pooled) or 2.7% (group mean) and is flat from about 60 to 200. I predicted a monotone fall; that was wrong, it is a shallow
  minimum just outside the bound. Rear grip: 4.055 at 2.0, 4.042 at 2.5, 4.044 at 3.0, 4.053 at 10. Below the bound it is a cliff: 8.67 at 1.8,
  21.5 at 1.6, 41.9 at 1.4.
  So the fit is not running away to a rigid rear. Rear stiffness wants to be 1.3 to 2 times its bound, and rear grip sits where the loss stops being
  a cliff and becomes flat.

## Hypotheses, ranked

### 1. The simulated car's balance swings too much with braking and power, and stiff axles are the optimizer's only way to damp that

**Claim.** Full geometric load transfer (0.18 g of axle load per g) acting on stiffness and grip that are both proportional to load makes the model
oversteer under braking and understeer under power far more than the car does; the swing is proportional to the axle compliances, so the fit drives
both stiffnesses up until the rear hits its bound.

**Mechanism, verified.**
- Algebra from `bicycle.py:71-74`: with longitudinal g = gx the understeer gradient is `(s/(s - h*gx))/c_f - ((1-s)/(1-s+h*gx))/c_r` (s = 0.53, h = 0.18).
  Its slope at gx = 0 is `h * (1/(s*c_f) + 1/((1-s)*c_r))`: 15.0, 16.1, 18.1 deg/g per g at the steering wheel for A, B, C at the selected fit, and 25.9 to 29.0
  for the same understeer with rear stiffness 25. At the selected fit the gradient changes sign at 0.29 g of braking in A, 0.46 g in B and 0.72 g in C.
- Bias of the selected fit against longitudinal g, 930,175 steady samples above 0.3 lateral g (`s04`, `s08`). "Half height" sets CG height over wheelbase to 0.09.
  "p, q" replaces load by static load times (load/static load) to the power p for stiffness and q for grip, in an untracked copy of the force function
  (p = q = 1 reproduces the shipped replay to 6e-13 deg/s). Nothing is refitted in any column.

  | longitudinal g | samples | shipped | half height | p = q = 0.5 | p 0.7, q 0.9 | ridge, rear 200 | formula |
  |---|---:|---:|---:|---:|---:|---:|---:|
  | below -0.8 | 1,659 | +9.79 | -0.16 | -0.25 | +3.42 | +1.75 | -0.65 |
  | -0.8 to -0.5 | 22,326 | +3.83 | +0.02 | +0.02 | +1.66 | +0.74 | -0.80 |
  | -0.5 to -0.3 | 59,763 | +0.68 | -1.21 | -1.21 | -0.25 | -0.15 | -1.11 |
  | -0.3 to -0.1 | 160,437 | +0.44 | -0.43 | -0.43 | +0.05 | +0.76 | +0.06 |
  | -0.1 to 0.1 | 314,574 | +0.31 | +0.36 | +0.36 | +0.34 | +1.25 | +0.90 |
  | 0.1 to 0.3 | 354,353 | -0.76 | -0.20 | -0.21 | -0.50 | +0.38 | +0.47 |
  | above 0.3 | 17,063 | -1.60 | -0.81 | -0.82 | -1.21 | -0.58 | -1.25 |

  The shipped law has a monotone trend of 11 deg/s from hard braking to power; the formula, which ignores longitudinal force, has none.
  Halving the coupling removes the trend. Stiffening both axles along the ridge (the optimizer's route) also shrinks it.
- Training RMSE on all 10,483 turns, parameters unchanged (`s04`, `s08`):

  | turn type | shipped | half height | p = q = 0.5 | p 0.7, q 0.9 | p = q = 0.5, rear grip 1.5 | formula |
  |---|---:|---:|---:|---:|---:|---:|
  | direction change | 6.075 | 5.817 | 5.815 | 5.865 | 5.819 | 6.695 |
  | gentle | 1.608 | 1.518 | 1.518 | 1.534 | 1.556 | 1.358 |
  | medium | 2.168 | 2.023 | 2.023 | 2.067 | 2.096 | 2.325 |
  | near limit | 3.263 | 2.868 | 2.870 | 2.914 | 2.805 | 3.330 |

  All four types improve with weaker coupling although every parameter was tuned for the shipped law.
- With p = q = 0.5 a compliant, ordinary rear costs nothing on the 96 fit turns: rear stiffness 25 and rear grip 1.5 on the ridge gives pooled 4.014,
  group 2.927, against 4.055, 2.943 for the selected at-bound fit. Under the shipped law the same point gives 31.5 with 6 simulated spins.
- But the weaker law does not pin the stiffness level; it makes it flat (`s09`, pooled RMSE on the ridge, nothing refitted):

  | rear stiffness | 25 | 35 | 45 | 60 | 90 | 200 |
  |---|---:|---:|---:|---:|---:|---:|
  | shipped, rear grip 2.0 | 4.947 | 4.482 | 4.055 | 4.017 | 4.019 | 4.061 |
  | p = q = 0.5, rear grip 2.0 | 4.085 | 4.027 | 4.012 | 4.013 | 4.034 | 4.086 |
  | p = q = 0.5, rear grip 1.5 | 4.014 | 3.996 | 4.003 | 4.022 | 4.055 | 4.112 |

  The 22% penalty for a compliant rear becomes 2% or less, and the best value moves from beyond the bound to between 35 and 60. That is still at or next to
  the bound of 45, with nothing steep on either side.
- Half height and p = q = 0.5 give the same numbers because yaw data see only the product of the two: how strongly balance follows longitudinal g.
  I propose the load law because the height is a property of the car (taken from `heat_input`, `bicycle.py:39-41`), while proportionality to load is a modelling assumption.
- The model is close to the edge in this direction: CG height over wheelbase 0.225 instead of 0.18 gives pooled 14.4 with a spin on the 96 turns.
- The noise in the inferred longitudinal g is not the cause: its rms about the 0.5 s mean is 0.093 g, and replaying with speed smoothed over 0.5 s
  leaves the trend (+8.3, +3.5 in the two hardest braking bins).

**Conjecture.** Real tires gain stiffness and grip less than in proportion to load, and a real rear axle has further stabilizers under braking
(toe change, rear brake limiting, rear downforce). An exponent near 0.5 on grip is stronger than tire data alone would give (I recall roughly 0.6 to 0.8
for stiffness and 0.85 to 0.9 for grip), so a fitted exponent would be an effective axle property, like the stiffnesses, not a tire measurement.

**Prediction.** Refitting with p = q = 0.5 against a p = q = 1 refit in the same harness, per fold: bias in the -0.8 to -0.5 g bin within 1.5 deg/s
(control about +3.8); training group loss at least 2% lower; at the refitted point, moving along the ridge to rear stiffness 25 with rear grip 1.5 costs
less than 3% of pooled loss (control: more than doubles); simulated spins on the training turns with front grip +10% cut to a tenth or fewer.
I do **not** predict where rear stiffness or rear grip will stop: both directions are flat to about 2% under the weaker law, so either may still end at a bound.
The charter counts that as not a pass, so this change alone cannot promise a candidate (see "If true").

**Test.** In a working-copy patch of `bicycle._forces` replace `load` by `static * (load/static)**p` in the stiffness term and `**q` in the grip limit
of both axles (`s08_loadlaw.py` has the function). Refit all 9 folds with `bicycle.fit`'s stable starts on the 96 shared turns per fold (window ids are the
"shared" rows of `M4-balanced.csv`), group-mean loss as in the equal arm (its residual is defined in `docs/lapsim_m4/README.md`; I did not find the optimizer that produced the saved fits in `scripts/` or `src/`, only the replay). Arms: control p = q = 1, refitted in the same harness, which must reproduce the saved equal-arm losses before the other arms count; A: p = q = 0.5 fixed;
B: p = 0.7, q = 0.9 fixed; C: one shared exponent p = q fitted in [0, 1], started at 0.5 and at 1. Read out per fold: selected parameters against bounds,
top-three agreement, spins on all training turns at nominal, ratio +-10% and front grip +-10%, the bias table above, training loss, and the two ridge and
rear-grip profiles above at the refitted point. Then rerun #814's checks. About 25 s per start, so roughly 2.5 core-hours for four arms.

**Kill.** In arms A and C alike: the -0.8 to -0.5 g bias stays above 2.5 deg/s; or training loss is not below the control in 5 or more folds; or the
front-grip +10% spins are not at least halved; or the compliant-rear point (stiffness 25, grip 1.5) still costs more than 20%.

**If true.** Change the load law of the force function. This is **not within #814**, which says "Stiffness grows in proportion to the load on the tire",
and chose that rule so that a four-wheel model agrees with the two-wheel one (0.01 against 0.17 deg/s). A weaker law reopens that for M5. Owner's decision.
The steady-turn exact solution in #814's checks would need the new law.
It would also leave the stiffness level unidentified (the flat table above, and #814's own "very different pairs fit equally well"). To have no parameter
on a bound, the rear stiffness would then have to be set to an assumed value and only each period's front stiffness fitted, which fixes the understeer
gradient and nothing else. #814 lists both stiffnesses as fitted: also the owner's decision.

### 2. Rear grip 2.0 is a feasibility threshold of the force bookkeeping, not information about the tire

**Claim.** Under the model's rigid-body bookkeeping the measured motion itself needs more rear grip than any start below about 1.8 supplies in a large
share of braking turns, the loss is flat above that, so rear grip is pinned by a cliff on one side and a plateau on the other.

**Mechanism, verified.**
- Inverse dynamics on the training turns (`s03`): from measured yaw rate, its derivative, speed, bank and the model's own axle loads and brake split,
  the grip each axle must have. Share of turns in which some sample needs more than the stated grip:

  | circuit | turns | rear above 1.3 | rear above 1.6 | rear above 2.0 | front above 1.6 | front above 2.0 |
  |---|---:|---:|---:|---:|---:|---:|
  | Sodegaura | 7,195 | 55.0% | 15.1% | 1.6% | 5.7% | 0.4% |
  | Fuji | 1,884 | 59.9% | 22.2% | 1.7% | 8.7% | 0.5% |
  | Tsukuba | 1,404 | 33.9% | 6.7% | 0.6% | 1.4% | 0.4% |

  By type, rear above 1.6: direction change 41%, near limit 22%, medium 0.8%, gentle 0.1%. Single samples carry gyro and speed-derivative noise:
  with each turn's 98th percentile instead of its maximum the rear-above-1.6 shares are 5.4%, 5.4% and 0.9%.
- The requirement grows with braking exactly on the rear: 99th percentile of required rear grip 1.38 coasting, 1.64 at 0.3 to 0.5 g, 1.74 at 0.5 to 0.67 g,
  1.84 at 0.67 to 0.85 g, 2.01 at 0.85 to 1.0 g, while the front's falls from 1.38 to 1.22. The rear-to-front ratio of those percentiles (1.26, 1.38, 1.51, 1.66 in the four braking bins) rises as
  `R(d) = (s + h*d)(1 - s) / ((1 - s - h*d) * s)` does but stays below it (1.34, 1.54, 1.78, 2.03 at the bin centres). R(d) is the load ratio the model
  imposes: 1.65 at 0.67 g, 2.17 at 1.0 g. It is also the least rear-to-front grip ratio for which a saturated front cannot out-turn the rear, which I take
  to be why +10% front grip produces spins at fits that are clean at nominal (derived, not tested).
- **The brake split and the missing drag are not the cause.** Splitting brake force in proportion to axle load and taking drag (2.4e-4 u^2, `car.py:30`)
  off the tires moves rear-above-1.6 only from 15.1% to 13.4% at Sodegaura. Replaying the 96 turns with brake bias 0.75 or 0.85 changes pooled loss
  from 4.055 to 4.034 and 4.033 (0.55 gives 7.75). The lateral force the rear must carry on its reduced load dominates.
- Rear grip profile on the 96 fit turns, pooled RMSE, other parameters as selected (`s04`, `s08`):

  | rear grip | 1.3 | 1.4 | 1.5 | 1.6 | 1.8 | 2.0 | 2.5 |
  |---|---:|---:|---:|---:|---:|---:|---:|
  | shipped law | 98.3 | 41.9 | 28.9 | 21.5 | 8.67 | 4.055 | 4.042 |
  | p 0.7, q 0.9 | 85.6 | 29.1 | 21.5 | 12.9 | 3.992 | 3.996 | 4.008 |
  | p = q = 0.5 | 65.5 | 4.066 | 4.003 | 4.001 | 4.005 | 4.012 | 4.025 |

  The cliff moves from about 1.9 to about 1.7 to about 1.35 as the load law weakens. With p = q = 0.5 and rear grip 1.5 there is no spin in 10,483 training
  turns; the shipped law at 1.5 has 726.
- The published start box drew rear grip from 1.0 to 1.6 (`bicycle.py:215-216`), wholly on the cliff. This matches the diagnosis's finding that starts
  at 1.9 converge and starts at 1.6 mostly do not.

**Conjecture.** The car did not spin because the driver corrects it; the replay is open loop, so any rear saturation the real driver caught runs away.

**Prediction.** In every fold, under the shipped law, pooled training loss changes by less than 1% between rear grip 2.0 and 3.0 and more than doubles
at 1.8 or 1.7. Under p = q = 0.5 the loss is within 2% of its best at rear grip 1.5.

**Test.** No optimizer. For each of the 9 folds, at its selected equal-arm fit, evaluate pooled and group loss on its 96 fit turns for rear grip
1.2 to 3.0 in steps of 0.1, under the shipped law and under hypothesis 1's arm A fit. Also repeat the inverse-dynamics table per fold. Minutes on one core.

**Kill.** Shipped-law loss falls by more than 2% between 2.0 and 3.0 in most folds (then the bound hides a real optimum), or does not double by 1.7
(then no cliff holds the parameter up).

**If true.** Raising the bound would not help: the parameter is unidentified above the cliff and would wander. After hypothesis 1's change the cliff sits below
ordinary tire values and rear grip gets a shallow interior optimum (pooled 4.001 at 1.6 in the table). If it is still too flat, tie rear grip to front grip
by a fixed factor; #814 lists rear grip as fitted per car, so that is the owner's decision.

### 3. The gentle-turn excess is a steady-state error: ratio 11 to 15% below the low-g steering gain, understeer too high

**Claim.** Gentle turns are slow and almost pure geometry; the fit's steady-state pair is rotated away from the data (steering ratio too low, understeer
gradient too high), which cancels at medium speed and lateral g and leaves slow gentle turns over-responding.

**Mechanism, verified** (`s02`).
- On 78,775 steady gentle samples the simulated bias is +0.956 deg/s; the closed-form law above gives +0.990; the formula +0.046. So the excess is algebraic.
  It is not a transient, timing or integration effect. By period: A +1.06, B +0.90, C +0.43.
- The kinematic term is 94% of gentle steering (median). The formula's training scales (2,422, 2,524, 2,534 deg m) imply ratios 16.45, 17.14, 17.21
  for A, B, C with L = 2.57 m; the fit has 14.70. Those are fitted low-g steering gains; I did not check the car's actual rack ratio. With the ratio raised 10% the closed-form gentle bias is -0.03; with the formula-implied ratio per period, -0.37.
- The fit trades this against understeer: at the wheel it has 4.5, 7.6, 13.6 deg/g against the formula's 4.3, 4.4, 9.8. Bias on steady coasting samples
  runs from +0.9 to +1.0 below 20 m/s to -0.7 at 30 to 40 m/s and -1.0 above; by lateral g from +1.15 (0.2 to 0.4 g) to +0.48 (0.8 to 1.0 g).
- The gentle turns in the fit sample pull the ratio up only weakly, and one of them is unusable (`s09`, `s10`). With the other parameters held, the RMSE
  of the 24 gentle fit turns is 3.27, 3.10, 3.03, 3.07, 3.21 at ratios 14, 14.7, 15.5, 16.5, 17.5. One period-A Sodegaura turn (16 March 2025, window
  `...a0086:turn:1701129`, steering from -51 to +28 deg while yaw runs from -11 to +30 deg/s) has RMSE 9.9 for the model and 11.2 for the formula and
  carries about 90% of the gentle squared error in this draw, so the A-gentle term of the equal arm's loss is nearly constant. Without it the other 23
  give 1.33, 1.00, 0.95, 1.26, 1.71: a minimum near 15.5, because raising the ratio alone leaves the understeer too high for the fast gentle bends in the draw.
  Medium moves 2.07, 1.95, 2.09, 2.52, 3.07 and near limit 2.31, 2.30, 2.45, 2.83, 3.32 over the same ratios.
- Sharing one ratio across periods is not the cause: the three implied ratios differ by 4.5%, worth about +-0.25 deg/s in gentle turns; the fit is below all three.
- A point with the formula's steady law inside the model (ratio 16.93, front grip 1.283, front stiffness from the formula's extra, rear 45 and 2.0) scores
  pooled 4.276, group 3.188 on the 96 turns: worse than the selected fit (4.055, 2.943), better than the formula itself (4.727, 3.368).

**Conjecture.** The extra understeer is the fit's counterweight to the braking over-rotation of hypothesis 1, so the ratio would rise by itself once that is fixed.

**Prediction.** A linear least-squares fit of `steer = 57.3*ratio*L*yaw/speed + K_period*lateral g` on steady training samples with |longitudinal g| below 0.1
and lateral g below 0.6 gives a ratio of 16.0 to 17.5 in every fold, at least 8% above that fold's selected ratio (a wider-range version in `s03` gave 16.2,
16.9, 17.0 for A, B, C in fold 0). Holding the ratio and each period's gradient there and refitting the rest: gentle steady bias falls below 0.3 deg/s.
Direction only, since I have one unrefitted point to go on: the cost in medium plus near-limit training RMSE is larger under the shipped law than under
hypothesis 1's arm A.

**Test.** (a) No simulation: the least-squares ratio per fold, and the closed-form gentle bias of each fold's selected fit against its simulated bias
(`common.steady_law_yaw`). Minutes. (b) Two refits per fold with the ratio and gradients fixed at the values from (a), shipped law and arm A, same turns, starts and loss, against the unconstrained
refits of hypothesis 1 as controls; compare training RMSE by type and the bias table. About 1.5 core-hours.

**Kill.** The least-squares ratio is within 5% of the selected ratio; or the closed-form bias misses the simulated gentle bias by more than 0.3 deg/s in any fold.
If only the conjecture fails (the constraint costs as much under arm A as under the shipped law), the model needs the low ratio for a reason I have not found.

**If true.** Fit in two stages: ratio and each period's understeer gradient from steady training samples in closed form (unique, no starting points), then delay,
stiffness level and grips by simulation with those held. The same parameters stay shared as in #814, so I read this as within the specification, but it changes
the fit procedure the report describes; the chair should confirm with the owner.

### 4. One fitted delay cannot serve two gyro time bases

**Claim.** The yaw reference is shifted in time per gyro installation before scoring, the model has one delay for all periods, and period A ends up
mistimed by 60 to 100 ms.

**Mechanism, verified.**
- `turn_score.py:60-66` shifts and scales the gyro by the training median of each installation's GPS alignment. Full-data medians in
  `M4-calibration.csv` (exploratory): -0.06 s for A, -0.02 s for B, +0.02 s for C; B and C are one installation.
- Shifting the selected fit's prediction in time on the training turns (`s05`): period A's RMSE is lowest with the prediction 0.10 s later
  (3.575 to 3.420, 4.3%), B's 0.02 s later (4.482 to 4.445), C's at zero. The best shift does not change with speed within any period at 20 ms resolution.
- Not corroborated by the formula: it wants 0.10 to 0.12 s in every period (A at the edge of my scan), but it has its own lag per period, so it is no clean control.

**Prediction.** With a delay per period, B and C agree within 0.02 s and A is 0.06 to 0.10 s longer; period A's training RMSE falls 3 to 5%, mostly in
direction changes; bound hits and gentle bias do not change.

**Test.** Repeat the shift scan for all 9 folds, out to 0.2 s (minutes). Then one refit per fold with a delay per period (three values), against the one-delay
refit in the same harness (hypothesis 1's control), same turns, starts and loss. B and C agreeing while A differs confirms the installation. About 40 core-minutes.

**Kill.** A's fitted delay is within 0.02 s of B's and C's, or B and C differ by as much as A does, or period A's training RMSE improves by less than 1%.

**If true.** One delay per gyro installation. #814 lists the delay as one value per car: owner's decision. It does not address the instability or the gentle miss.

## Remaining chair questions

- **Bank and grade.** Signs agree: bank is positive with the left edge higher (`circuit.py:2`), `circuit.tire_lateral_g` (`circuit.py:185-187`) and
  `bicycle.py:115` are the same relation, and dividing by cos(bank) is right for heading rate in the horizontal plane. Grade enters as a slope with the right sign
  (`bicycle.py:114`, `148`). The normal load has no bank, grade or crest term, although `circuit.load_terms` exists; the omitted crest and sag term
  (speed times rate of change of grade over g) spans -0.11 to +0.15 g between the 1st and 99th percentile at Sodegaura. Not tested.
- **Why Sodegaura.** Partly answered. Replaying the published fold-0 fit (rear grip 1.471) on the training turns gives 490 spins, none without braking and
  none in gentle turns: 6.1% of Sodegaura turns, 2.9% of Tsukuba's, 0.7% of Fuji's. Sodegaura and Fuji spend the same share of samples braking above 0.3 g while
  above 0.9 lateral g (4.1% and 3.9%; Tsukuba 1.6%), so exposure explains Tsukuba but predicts 107 spins at Fuji where there are 14. Bank help at those samples
  (2.2 deg at Fuji, 0.7 deg at Sodegaura) leaves the tire lateral g nearly equal (1.06 and 1.07). Input noise is the same (0.086 and 0.091 g). I did not find what separates Fuji.
  In the published flags (exploratory) the folds whose fits reached rear grip 2.0 have none, and one of them holds no Sodegaura turns, so part of the 260 of 279
  is which folds had bad fits.
- **Recorded speed imposed as forward speed, zero drag.** The force side is covered under hypothesis 2. From the diagnosis's trace the imposed speed matters once
  sideslip is large, that is after a spin has started; I did not test it.

## What I would not spend time on

- Brake proportioning, aerodynamic drag and engine braking booked as brake force: measured above, 2 points of 15 and 0.5% of loss.
- Smoothing the inferred longitudinal g: the trend survives it.
- Raising the bounds as a remedy: rear grip is flat above 2 and rear stiffness gains 1 to 3%.
- A tilted gyro in the second installation (its scale 0.877 is about cos 29 deg): a tilt would make the best time shift grow with speed, and it does not.
- Yaw inertia, relaxation length, steering compliance: the errors I found are steady-state or tied to longitudinal force. The diagnosis (held-out, exploratory)
  puts 5.4% of the gentle excess in the first half second; I did not measure the transient share on training turns.
- Bank sign and the cos(bank) term: consistent, and bank is 2% of lateral force at the median.

## Nonblockers

- Derived, not isolated: the two-stage integrator at 5 ms is unstable for a rear stiffer than about 40.8 times speed (326 per radian at 8 m/s). My rear-1000
  scan points behaved oddly (gentle RMSE 3.4 to 5.2), so any experiment that raises the stiffness bound should stay well below that.
- One turn in fold 0's shared draw (hypothesis 3) cannot be fitted by the model or the formula and carries about 90% of its group's squared error.
- `turns.fit` leaves the formula about 0.1 s early on training turns (period A RMSE 4.108 to 3.626 with a 0.12 s shift).
- Normal load in `bicycle._forces` ignores bank, grade and crest although `circuit.load_terms` provides them.
