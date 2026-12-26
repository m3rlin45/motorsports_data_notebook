# Round 1 memo: numerical methods and identification (m4-numerics)

Scope of my own checks: outer fold 0, the "sample" arm's selected fit (pooled residual, the one in `bicycle.fit`), training turns only.
No optimizer was run. A "slice" moves parameters by hand and re-optimises nothing, so it shows the loss near the saved fit and is
not a profile. One fold and one arm: treat sizes as indicative. Scripts and raw output are in `r1/m4-numerics/` (`audit.py`,
`run1.py` to `run6.py`, `out_*.txt`). The saved fit reproduces its training loss exactly (4.018194).

**One firewall slip, corrected.** `run4.py` first scored fold 0's and fold 3's fits on each other's 96 turns and on my 480, which
include turns from each fit's own held-out dates (pooled and per-type RMSE, five printed lines). I removed those lines from
`out_run4.txt` and the code from `run4.py`, and I use none of them. The replacement in `run5.py` only uses dates outside both folds.

Terms used below:
- **K**: the model's linear understeer in steering-wheel degrees per g, `ratio * (180/pi) * (1/c_front - 1/c_rear)`.
- **The 96**: the training turns the saved fit used. **The 480**: 40 training turns per setup and turn type, drawn in `run3.py`
  with `np.random.default_rng(1137)` over `train(0).reset_index(drop=True).groupby([period letter, kind])`.
- **Extreme**: a simulated turn where |sideways speed| exceeds forward speed at any 5 ms step.
- **Aligned error**: yaw error times the sign of measured yaw, on steady samples (more than 0.5 s from both ends, steering moving
  under 20 deg/s). Positive means the model turns too much.

## Answers to the chair's first question

The steady-state law of the two-wheel model, with no longitudinal force and small angles (from `bicycle.py:45-53` and `68-77`), is

    steering = ratio * (180/pi) * [ L*r/u + (mu_f/c_f)*atanh(g/mu_f) - (mu_r/c_r)*atanh(g/mu_r) ],   g = u*r/G

Four constant-steer simulations at the saved fit agree with it within 0.3% (0.5 to 1.05 g). The simple formula (`turns.py:156-157`)
is this law with the rear term removed, or with equal front and rear grip of 1.283: `scale = ratio * L * 180/pi` and `extra = K`.
So a two-wheel model can reproduce the formula's steady state in two ways, and only one of them needs a rigid rear.

Would the loss keep falling past the bounds? On these slices, no. On the 96, rear grip 2.0 to 2.5 lowers the pooled loss by 0.2%
(4.018 to 4.010) and it is back to 4.018 at 8.0. Rear stiffness, with front stiffness moved to hold K, lowers it by 1.0% at 90/rad
(3.980) and it rises again beyond 150 (4.037 at 400). The fit is not trying to become the formula. The two bounds are active for
different reasons: hypothesis 1 for grip, hypothesis 2 for stiffness.

## Hypothesis 1: rear grip is a spin-avoidance wall, not an estimate

**Claim.** Rear grip is pushed to wherever simulated spins stop, and the fixed 65/35 brake split applied to differentiated speed
puts that point at or above the 2.0 bound; the spins, the start dependence, the bound hit and the +10% front-grip fragility are one effect.

**Evidence I verified.**
- Recorded-speed mode charges all deceleration to the brakes with zero drag and splits it 65/35 regardless of load
  (`bicycle.py:106-107`, `148-150`), while load moves forward (`bicycle.py:71`).
- From the inputs alone (no fitted parameter, all 10,483 training turns): on samples braking harder than 0.2 g, the grip the rear
  needs exceeds the front's in 92.6% of 456,895 samples, by a median factor of 1.17. Its 99th percentile is 1.66 against 1.28 for
  the front. Under drive or coasting the two are even (51% and 48%). The within-turn maximum of the rear requirement exceeds 2.0 in 142 turns.
- Rear-grip slice on the 96: pooled loss 17.87 at 1.6 (2 extreme turns), 7.01 at 1.8 (1), 4.56 at 1.9 (0), 4.018 at 2.0, flat above.
- On the 480, the 148 turns without braking do not care: 1.876 at rear grip 1.2, 1.752 at 2.0. The 332 braking turns go from 204.5
  (204 extreme) at 1.2 to 4.417 (none) at 2.0.
- Five of the 96 turns carry 90.8% of the squared norm of the rear-grip Jacobian column. All five are braking turns.
- The wall moves with the assumed brake split. Lowest rear grip (grid of 0.2) with no extreme turn among the braking turns of the
  480: 2.0 at front share 0.65, 1.8 at 0.72, 1.6 at 0.80. With +10% front grip at the saved fit: 2 extreme turns and pooled 5.81 at
  0.65, none and 4.32 at 0.72, none and 4.20 at 0.80.
- The published starts drew rear grip from 1.0 to 1.6 (`bicycle.py:213-217`), all below the wall. At a stable-grid start
  (ratio 12, rear grip 1.6, stiffness 25) the 96 have RMSE 22.1, and three turns carry 92.5% of the squared error.
- Sodegaura has 124 of the 156 training turns whose rear requirement (95th percentile within the turn) exceeds 1.6, which is 79%,
  and 69% of all training turns. The rate is 1.7% there, 1.5% at Fuji, 0.2% at Tsukuba.

**Conjecture.** The real car's rear is less loaded by braking than this split says (drag, engine braking, ABS). With yaw rate as the
only measurement and a driver who rarely spins, the data give rear grip a lower limit and no upper limit. Sodegaura's 93% share of
#1140's extremes is mostly its share of turns and of high rear demand; I did not look for the remainder.

**Prediction.** (a) With the brake force split by current axle load, the lowest rear grip with no extreme training turn drops by at
least 0.3, and +10% front grip gives no extreme training turn. (b) In every arm the profile of rear grip is flat within 1.5% from
the wall up to 8.0.

**Test (the factorial I would run first).** Fold 0, then 3 and 5. Four arms: brake split {65/35, by current axle load} crossed with
stiffness {proportional to load, independent of load} (the second factor is for hypothesis 2). In each arm fit all ten parameters
on the 480 from the eight stable starts, with `max_nfev` 200 and upper bounds widened to 4 for grip and 150 for stiffness so that a
bound hit is informative, with a 2.5 ms re-evaluation of the selected fit. Then fix rear grip at 1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4, 8
and refit the rest. Record, over all training turns of the fold: training loss, per-type RMSE, bound hits, extreme turns at the
fit and with ratio and front grip changed by 10%, and the slope of aligned error against inferred effort (hypothesis 2).
Control: evaluate the saved fold-0 sample-arm point on the 96 without fitting; it must return 4.018. One evaluation of the 480
takes 0.34 s, so at most about 15 core-hours per fold.

**Kill.** With the split by axle load, +10% front grip still gives extreme training turns, or the wall moves by less than 0.1.
For (b): the current-split arm has an interior minimum with the loss at least 3% higher by rear grip 4.

**If true.** No choice of bound makes free rear grip an interior estimate. A candidate needs a different brake split in
recorded-speed mode and rear grip tied to front grip instead of free. Both change #814's settings, so both are the owner's decision.
Raising the bound alone only relabels the problem.

## Hypothesis 2: load transfer shifts the model's balance far more than the data do, and that is what sets the stiffnesses

**Claim.** Because stiffness is proportional to load, the model oversteers under braking and understeers under power by an amount
proportional to the sum of the two axle compliances; the data show almost none of this, so the fit drives both stiffnesses up
until the rear one hits its bound.

**Evidence I verified.**
- Aligned error over all training turns, steady samples with 0.3 to 0.9 lateral g, by inferred longitudinal effort:

  | Effort (g) | Saved fit | Rear stiffness 90, same K | Formula | Samples |
  |---|---:|---:|---:|---:|
  | below -0.6 | +5.34 | +2.95 | 0.00 | 14,298 |
  | -0.6 to -0.4 | +2.36 | +1.36 | -0.48 | 23,851 |
  | -0.4 to -0.2 | +1.44 | +1.22 | -0.03 | 52,211 |
  | -0.2 to -0.1 | +1.24 | +1.35 | +0.25 | 51,765 |
  | -0.1 to 0.1 | +1.02 | +1.39 | +0.60 | 167,632 |
  | 0.1 to 0.2 | +0.06 | +0.61 | +0.66 | 135,227 |
  | 0.2 to 0.4 | -0.50 | +0.07 | +0.03 | 110,019 |
  | above 0.4 | -1.52 | -0.88 | -1.07 | 6,470 |

  Slope: -4.51 deg/s per g for the saved fit, -2.33 with rear stiffness 90, +0.38 for the formula.
- The algebra agrees. Differentiating the steady law with each axle's stiffness scaled by its load gives a balance shift of
  `(h/share) * front compliance + (h/(1-share)) * rear compliance` per g of longitudinal acceleration: 14.9 deg/g per g for setup A
  at the saved fit, 8.5 with rear stiffness 90. Ratio 0.57; the measured slopes have ratio 0.52.
- Rear-stiffness slice with front stiffness moved to hold K (the 96, pooled): 4.526 at 25, 4.143 at 35, 4.018 at 45, 3.983 at 60,
  3.980 at 90, 3.998 at 150, 4.037 at 400. Moving rear stiffness alone raises the loss in both directions.
- Heavy braking is where the model loses to the formula. All training samples braking harder than 0.4 g, model against formula
  RMSE: gentle 5.27 / 2.73, medium 3.42 / 2.61, near limit 4.83 / 3.45. In every other effort band the model is ahead in medium,
  near limit and direction change.
- Locally the stiffness level is the weakest direction of the Jacobian (all four stiffnesses together, singular value 0.118
  against 1.91), but the condition number is only 16.
- Step control: 2.5 ms against 5 ms changes yaw by at most 0.017 deg/s at rear stiffness 45, 0.051 at 150 and 0.197 at 400.

**Conjecture.** Direction-change and near-limit turns spend 42 to 46% of their steady samples under power, where the model
under-responds, and that is why they prefer a lower ratio (hypothesis 3). Over-rotation under braking also feeds the wall in
hypothesis 1. With axle point masses each axle's lateral mode has rate `G * c / u`, so I expect the 5 ms step to go unstable above
about `2u / (G * dt)`, 326 per radian at 8 m/s (derived, not simulated).

**Prediction.** In the factorial's arms with stiffness independent of load, the slope of aligned error against effort is within
1 deg/s per g of zero, the fitted rear stiffness is below 45, and the fitted ratio is at least 15.5. In the arms with stiffness
proportional to load the slope stays below -2 and rear stiffness lands between 55 and 110.

**Test.** The factorial under hypothesis 1. No extra runs.

**Kill.** With stiffness independent of load the slope is still below -2 deg/s per g, or rear stiffness still exceeds 45.

**If true.** The rule "stiffness grows in proportion to load" is in #814's text, with a stated reason (agreement with the four-wheel
prototype). Weakening it is the owner's decision. Raising the stiffness bound to about 150 would give an interior value without a
rigid rear, but 60 to 90 per radian would be a compensation, not a tire property.

## Hypothesis 3: the pooled loss barely locates the split between steering geometry and understeer

**Claim.** Pooled squared error changes by a few percent along a path on which gentle-turn error changes by a quarter, and the
turns that own the squared error tip the fit to a low ratio that over-responds in gentle turns.

**Evidence I verified.**
- The formula fitted on fold 0's training turns gives scale 2,422 / 2,524 / 2,534 for A / B / C, which is a ratio of 16.45 / 17.14 /
  17.21 by the law above, with extra 4.31 / 4.40 / 9.79. The saved fit has ratio 14.06 (scale 2,070) and K 5.91 / 7.69 / 14.23.
- The over-response is already in training: aligned error on gentle turns is +1.225 deg/s for the model and +0.046 for the formula
  (A +1.24, B +1.32, C +0.61). It is nearly the same in every effort band (+0.94 to +1.73), so it is a level error, not load transfer.
- It has the wrong shape in lateral g (coasting samples): +1.05, +1.34, +1.21, +0.96, +0.51, -0.57, -2.86 deg/s over bins of 0.2 g
  from 0 to 1.2 and then above 1.2. The formula stays between +0.2 and +1.4 below 1.2 g.
- Ratio slices at fixed K on the 480: the best ratio is 15.5 for gentle (A 15.5, B 16.0, C 15.5), 15.0 for medium, 13.5 for near
  limit, 14.0 for direction change, 14.0 pooled. Per setup over all types it is 14.0 / 14.5 / 14.0. The conflict is between turn
  types, not between setups, so sharing the ratio across setups costs little.
- Setup B: training gentle RMSE, model against formula, is A 1.816 / 1.601, B 1.888 / 0.967, C 1.213 / 1.027. The model is no worse
  in B than in A; the formula is much better there.
- What a higher ratio costs on the 480 (pooled; gentle / medium / near limit / direction change):

  | Point | Pooled | Gentle | Medium | Near limit | Direction change |
  |---|---:|---:|---:|---:|---:|
  | Saved sample-arm fit (ratio 14.06) | 4.170 | 1.792 | 2.034 | 3.098 | 5.367 |
  | Saved equal-arm fit (ratio 14.70) | 4.217 | 1.644 | 1.935 | 3.178 | 5.443 |
  | Ratio 15.5, K fixed, rest as saved | 4.263 | 1.500 | 2.002 | 3.294 | 5.482 |
  | Ratio 16.5, K fixed, rest as saved | 4.442 | 1.545 | 2.259 | 3.543 | 5.658 |
  | Ratio 16.93, K and front grip from the formula, rear stiffness 45 | 4.529 | 1.922 | 2.114 | 3.666 | 5.756 |
  | Same with rear stiffness 90, delay 0.08 | 4.311 | 1.303 | 2.037 | 3.097 | 5.620 |
  | Simple formula | 4.792 | 1.315 | 2.339 | 3.303 | 6.278 |

  All rows but the two saved fits and the formula were placed by hand. Inside the current bounds, +2.2% pooled buys -16% gentle.
  A formula-like steady state costs +3.4% and only works with a rear stiffer than the bound allows, which links this to hypothesis 2.
- Squared-error shares on the 480: direction change 81%, gentle 1.9%; turns with braking 97.7%.

**Prediction.** Profile over ratio inside the current bounds: from ratio 14 to 15.5 the pooled training loss rises by at most 2.5%,
gentle RMSE on inner-validation turns falls by at least 15%, and aligned gentle error falls below +0.5 deg/s.

**Test.** Folds 0, 3 and 5, current model and bounds. Fix ratio at 13, 14, 15, 15.5, 16, 16.5, 17 and refit the other nine on the 480,
once with the pooled objective and once with the group-balanced one (residual `e / sqrt(n * sqrt(mean(e^2) + 1e-12))` within each
of the 12 setup-by-type groups of n samples, as the README describes; it is not in the checked-in code). `max_nfev` 200, two starts.
Score each on a second 480 from other training dates of the same fold: per-type RMSE, aligned gentle error, extreme turns, bound
hits. Control: a free-ratio fit on the same 480. At most about 5 core-hours per fold.

**Kill.** At ratio 15.5 the pooled loss is more than 4% above its minimum, or gentle falls by less than 8%.

**If true.** Fit in two stages: ratio and each setup's K from steady training samples with the model's own steady law, then the
remaining parameters by simulation with front stiffness tied to rear stiffness through K. Or keep one stage with a group-balanced
objective. Same parameters and same sharing as #814, so I read it as fit procedure inside the specification. The chair should
check it against the AGENTS.md rule.

## Hypothesis 4: each fit is decided by about a dozen turns and often stops early

**Claim.** With 96 turns and 36 evaluations the fitted values are a property of the draw, not of the training fold.

**Evidence I verified.**
- Effective number of turns in the squared error, (sum)^2 / sum of squares: 12.1 of the 96. Five turns carry 52%, ten carry 71%.
  Gentle RMSE is 3.06 on the 96 against 1.81 over all training gentle turns.
- Fits do not transfer between draws, on dates outside both folds. On fold 3's draw (92 turns): fold 3's fit 3.727, fold 0's fit
  5.286. On fold 0's draw (90 turns): fold 0's fit 4.034, fold 3's fit 4.354. On the 480 (434 turns): fold 0's fit 4.171 with no
  extreme turn, fold 3's fit 5.792 with 3. Fold 3's "better interior solution" is a feature of its draw.
- Selected ratio across folds, whose training dates overlap by about eight ninths: 12.57 to 14.99 (sample arm).
- Budget: 16 of 72 sample-arm fits, 38 of 72 equal-arm fits and 25 of 72 curve fits stopped at 36 evaluations, including the selected
  fit in sample fold 3 and equal fold 4.
- For a given draw the starts do agree: among starts within 1% of the best, the ratio spread is at most 0.08 in 16 of 18 fold-arms
  (0.41 and 0.68 in sample folds 8 and 9). "Agreement" means one basin for that draw.
- Cost is not the reason: a warm evaluation takes 0.7 ms per turn, about 7 s for all 10,483 training turns on one core.

**Prediction.** Five independent 96-turn draws in fold 0 give a ratio range of at least 1.0 and a median loss on the other draws at
least 10% above the own-draw loss. With 960 turns per draw the range is at most 0.3 and the inflation at most 3%.

**Test.** Fold 0, current model and bounds, stable starts, `max_nfev` 200. Five seeds at 96 turns and five at 960 (same stratification).
Record parameters, own-draw loss, loss on the other draws, stops at budget. At most about 12 core-hours.

**Kill.** At 96 turns the ratio range is under 0.3 and the inflation under 3%.

**If true.** Fit on at least 1,000 turns, or all of them, with a budget that lets every start end on tolerance. This is fit
procedure, but 96 turns and 36 evaluations are shipped values, so adopting it is the owner's decision.

## Hypothesis 5: one shared delay absorbs setup-specific timing of the yaw reference

**Claim.** The gyro is shifted to the GPS clock per installation while the steering is not shifted, so setup A needs a longer
model delay than B and C, and one shared value is a compromise.

**Evidence I verified.**
- `turn_score.py:60-65` shifts the yaw by the installation's median lag; `turn_score.py:38` takes the steering unshifted.
- Delay slices on the 480 at the saved fit: best delay 0.18 s for A, 0.12 for B, 0.08 for C; the shared fit is 0.122.
  Cost of sharing: A 4.832 against 4.742 (1.9%), C 3.308 against 3.268 (1.2%).
- Session medians of the alignment lag in `M4-calibration.csv` (column `delay`): A -0.06, B -0.02, C +0.02 s. B and C share one
  installation, so the applied shift differs only between A and the others, by 0.04 s. That accounts for about 0.04 of the
  0.06 s gap between A and B and for none of the 0.04 s gap between B and C.
- The formula's own lag is 0.043 / 0.068 / 0.020 s, which does not put A above B.

**Conjecture.** Steering and gyro share the logger clock, so the shift itself creates the A-to-B difference.

**Prediction.** With the steering shifted by the same lag as the yaw, the gap between A's and B's best delays falls from 0.06 s to
at most 0.03 s and pooled training loss falls by about 0.5%. The gap between B and C does not change.

**Test.** Fold 0, the 480, saved fit: repeat my delay slice with shifted steering, then one refit. Under 1 core-hour.

**Kill.** The gap between A and B stays at 0.05 s or more.

**If true.** An input alignment change in the #813 calibration path, applied to the model and the formula alike. Owner's decision.
A small effect; I rank it last.

## What I would not spend time on

- **Jacobian step.** Forward differences at 1e-6 match central differences within 1e-4 relative in every column at the saved fit,
  and cost slopes agree within 2% at a spin-regime start.
- **Integrator step.** 5 ms against 2.5 ms changes yaw by at most 0.017 deg/s at the saved fit.
- **Kinks from clipping and the `if not free` branch.** The cost sampled every 1e-5 in rear grip is smooth and monotone at both the
  saved fit and the spin-regime start.
- **A steering ratio per setup.** Best ratios per setup are within 0.5 of each other.
- **More starts or a different local optimiser.** Starts already agree for a given draw.
- **Imposed forward speed as the cause of spins.** I have little evidence either way: in four steady runs sideways speed stays under
  1% of forward speed, and the diagnosis places spin onset at rear saturation. It makes a spin's error unbounded once one starts.

## Nonblockers

- The equal arm's objective is described in `docs/lapsim_m4/README.md` but is not in the checked-in code, so that arm cannot be refitted from the stack.
- The agreement check (`turn_score.py:126`) does not look at whether the compared fits stopped on the evaluation budget.
- `bicycle.forces` accepts sideways g and ignores it (`bicycle.py:57-59`).
- `turn_score._split` gives setup C the lag of B's installation, although C's sessions have a different median in `M4-calibration.csv`.
