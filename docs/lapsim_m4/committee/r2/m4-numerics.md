# Round 2 memo: numerical methods and identification (m4-numerics)

## Summary for the chair

Verdicts on my round-1 hypotheses:
- H1 (rear-grip wall set by the brake split): the wall stands, my cause is **killed**. The load law sets it.
- H2 (load transfer swings the balance): slope **confirmed**; my stiffness-only fix and rear-stiffness minimum were **wrong**.
- H3 (pooled loss barely locates the ratio): **confirmed**; gentle gain smaller than predicted.
- H4 (draw, budget): the draw matters at 96 turns; the budget changed no fit.
- H5 (timing): real but small. **Dropped.**

Ranked proposals:
1. Rehearse the full candidate on three rotations and three draw seeds: exponents 0.5, score-matched loss, rear grip pinned.
2. Settle how the two rear parameters are pinned, by a rule written now.
3. Run the missing arm (grip exponent 0.5 only): #814 fixes the stiffness law in words but not the grip law.

**No candidate is ready.** Exponents 0.5 alone leave the gentle margin plus two standard errors at 0.253. The score-matched
loss was run on one rotation only, the easy one, and never with exponents 0.5. Rear stiffness still reaches its bound in one
rotation. Section 4 defines the candidate so that round 3 can freeze it or record "no candidate".

## 1. Verdicts (triples are rotations 1 / 2 / 3, development turns)

| Mine | Prediction | Result | Verdict |
|---|---|---|---|
| H1 | Split by axle load lowers the wall by 0.3 or more and removes the front-grip +10% extremes | 0.06 (exponents 0.5: 0.54); 16 to 9 (X1) | wrong |
| H1 | Loss flat within 1.5% from the wall to rear grip 8 | 1.66%, 1.78%, 0.49%; falling all the way to 8 in six of six profiles | missed; one-sided stands |
| H2 | Slope of bias against effort below -2 while p = 1 | -3.34 / -3.32 / -3.63 | confirmed |
| H2 | Stiffness independent of load: slope within 1, rear stiffness under 45, ratio 15.5 or more | +1.14 / +1.00 / -1.76; 45 in all; 15.0 | wrong, all three |
| H2 | Rear-stiffness profile lowest between 55 and 110, rising by 250 | lowest at 130 / 250 / 200, flat to 250, 1.5 to 4.2% below 45 (X5) | wrong |
| H3 | Ratio 14 to 15.5 costs at most 2.5% of pooled loss | +1.28 / +1.13 / +0.17% | confirmed |
| H3 | Gentle check RMSE falls 15% or more; gentle bias under +0.5 | 6.8 / 9.6 / 14.6%; +0.18 / +0.76 / +0.61 | missed; kill not fired |
| H4 | Ratio range over draws 1.0 or more at 96 turns, 0.3 or less at 480; loss on other draws +10%, then 3% or less | 1.23 and 0.40; +1.5% and +0.8% | half |
| H5 | Steering shifted with the yaw closes the A-to-B gap | not run as I wrote it; one delay per installation gains 0.3 to 1.2% | dropped |

Where I was wrong: the brake split is not the mechanism (my round-1 slice changed a constant brake share and was not
re-optimised). I wrote that the fit "is not trying to become the formula"; under the shipped law it is (X5). My inflation metric
measured how hard each draw is. The 36-evaluation budget changed none of 11 selected fits.

Reports I read with care. **X4** is rotation 1 only, where the control's gentle margin is +0.03 (against +0.41 and +0.37), and
its larger draws share 31% of their turns: its score-matched result is a lead, not a finding. **X2 and X3** select by loss on a
240-turn draw, which cannot see the frame: S0 in rotation 3 was selected with 73 extreme turns on its fit frame. **X3(a)**'s kill
fired for a pooled steady fit in which gentle turns are 7 to 12% of samples; it does not close the family. The rest I trust.

## 2. What the evidence now says

**(a) Spins and start dependence. Established:** the lowest rear grip without extremes is 1.92 under the shipped law and 1.38
with both exponents at 0.5; the split, drag and smoothing move it 0.05 to 0.06 (X1). Starts that end elsewhere or run out of
budget all began at rear grip 1.6, below that wall. With exponents 0.5 all 8 starts agree in every rotation (X2). *Conjecture:*
the grip exponent carries the wall and the stiffness exponent the slope (S0: wall 1.68, stiffness still 45); p = 1, q = 0.5 was not run.

**(b) Bounds. Established:** under the shipped law yaw rate bounds rear grip from below only: the loss falls to 8. With
exponents 0.5 the slice has a shallow minimum (1.5 / 1.5 / 1.8; 2.0 costs 1.1 / 0.5 / 0.2% without refit, and 2.0 to 3.0 another
0.7 to 1.4%) and the fits sit 0.04 / 0.13 / 0.30 above the wall, where front grip +10% can cross it: 3 check extremes for A, 14
for the two-stage fit at 1.52, 364 for C at 1.406. Least squares cannot supply a stability margin. Rear stiffness has no interior optimum up to 250 under the shipped law; with exponents 0.5 it
is 35.0 / 45.0 (bound) / 26.9, and the point at 25 with rear grip 1.5 costs 1.2 to 2.6% on the fit frame. *Conjecture:* the
rotation-2 bound hit belongs to the 240-turn draw; nothing varied the draw or the bound under the new law.

**(c) Gentle over-response. Established:** it is in-sample and a steady-state trade (X3). Pooled loss moves 0.2 to 1.3% between
ratio 14 and 15.5; the steady law alone gives 15.66 to 15.87. Gentle turns carry 4 to 7% of pooled squared error (my arithmetic from X2's
per-type RMSE, equal turn counts: 1.2 to 1.4 deg/s against 4.2 to 5.3 for direction changes). Exponents 0.5 move the ratio to 15.0 to 15.1 and gentle check RMSE by -0.138 +/- 0.034;
the margin becomes -0.14 / +0.21 / +0.36, pooled +0.107 +/- 0.073. On rotation 1 under the shipped law, the score-matched loss
gives ratio 15.05 to 15.25, gentle bias +0.11 (from +0.46), and costs +0.13 near limit and +0.20 on direction changes, both
still below the formula. The two-stage fit adds nothing under exponents 0.5 (-0.023 +/- 0.030). *Conjecture:* the two gains add.

## 3. Round-2 proposals, ranked

### P1. Rehearse the candidate: exponents 0.5 with the score-matched loss
- **Claim and mechanism.** Load law and loss weighting are separate causes of the gentle miss (2(c): braking swing; small weight); together they clear every type.
- **Prediction.** Pooled over 27 check dates: gentle margin plus two standard errors at most +0.20; near-limit and
  direction-change margins plus two standard errors below 0; gentle steady bias at most +0.35 in every rotation; no extreme at
  the fit or at +-10% on any frame; over three seeds, ratio range at most 0.3 and sd of gentle check RMSE at most 0.03.
- **Test.** Rotations 1 to 3. Control: the standard fit (20 per cell, seed 814). At 40 per cell: shipped law, score-matched,
  seed 814; exponents 0.5, pooled, seed 814; candidate with rear stiffness fitted under a bound of 90, seeds 814 to 816 (the same nine
  fits as P2(ii)'s free fits); candidate with it pinned at 35, same seeds. 27 fits, about 6 core-hours. Harness: no model change;
  add X4's score-matched `labels` and `weights` and a frame-wide extreme screen as helpers.
- **Kill.** Gentle margin plus two standard errors above +0.25 for both candidate variants, or gentle mean above +0.25 in two
  rotations, or any extreme at +-10%: no candidate from this family. **If true.** Section 4's candidate goes to the freeze rule.

### P2. How the rear axle is pinned
- **Claim and mechanism.** Rear grip above the wall and rear stiffness over a wide range barely change the score (2(b)), so they are conventions.
- **Prediction.** Under the candidate's law, loss and draw: (i) check RMSE of every type differs by under 0.03 between rear grip
  1.8 and 2.5; no extreme at +-10% from 2.0 up, some at 1.6. (ii) The rear-stiffness profile is lowest between 25 and 60 in every
  rotation and varies under 1.5% from 27 to 60.
- **Test.** Rotations 1 to 3, seed 814, two chained starts per point. (i) Rear grip fixed at 1.6, 1.8, 2.0, 2.5. (ii) Rear
  stiffness fixed at 20, 27, 35, 45, 60, 90, 130 with rear grip 2.0; free fits under a bound of 90 on seeds 814 to 816.
  About 3 core-hours. Harness: nothing new (`expand`, `upper`).
- **Kill.** (i) An extreme at +-10% with rear grip 2.0, or a type moving more than 0.05 and two standard errors between 1.8 and
  2.5. (ii) A free fit at 81 or above, or a profile still falling at 130: the rigid rear again, and no candidate.
- **If true.** Rule, fixed now: rear grip is 2.0. Rear stiffness is fitted under a bound of 90 if every rotation and seed lands
  below 81 and the loss at 20 and at 90 is each 0.5% above the profile's lowest point; otherwise it is 35, the middle of arm A's three.

### P3. Which exponent has to change
- **Claim.** Both: the grip exponent sets the wall, the stiffness exponent the braking swing.
- **Mechanism.** The rear-to-front grip needed under braking scales with the load ratio to the power q; the swing of understeer with p.
- **Prediction.** p = 1, q = 0.5: wall within 0.1 of arm A's, slope below -2, check RMSE worse than A's by two standard errors
  in at least two types. p = q = 0.6: every type within 0.03 of p = q = 0.5.
- **Test.** X1's wall table for (1, 0.5), (0.5, 1), (0.6, 0.6); the candidate's fit with each, rotations 1 to 3, seed 814. 2 core-hours. Harness: nothing new.
- **Kill.** p = 1, q = 0.5 matches A within two standard errors in all four types with slope above -1.5: then #814's stiffness
  sentence need not change and the candidate uses (1, 0.5). **If true.** Both change, and 0.5 is not a tuned value. No exponent scan.

## 4. Candidate (defined now; not ready until P1, P2 and P3 report)

| Element | Definition | #814 or owner | Why it is not tuning to a gate |
|---|---|---|---|
| Load law | Axle stiffness and grip = static value times (load / static load)^0.5; (1, 0.5) instead if P3's kill fires | Owner for stiffness: #814 says "in proportion to the load", citing a four-wheel prototype. #814 is silent on grip; owner should confirm | On the slate before X2; a fitted exponent gives 0.58 to 0.62; judged on training loss, slope and wall |
| Inputs, fitted | Inputs unchanged (65/35 split, no drag). Ratio, delay and rear stiffness per car (unless P2 pins it); front grip and stiffness per setup | Inside | #814's sharing; the split changes loss by under 1% |
| Rear grip | Fixed at 2.0 | Owner: #814 fits it | Can be read as pinning to pass the +-10% rule or to dodge the bound rule. Defence: arm A's free fit is interior (1.54 / 1.53 / 1.80), so no bound is dodged; the value and its kill are written before any run; P2 must show no type depends on it |
| Bounds | Shipped; rear stiffness up to 90 only if P2's rule says it is fitted | Owner if raised (shipped default) | Rule on training loss, written before any margin |
| Turns | `h.draw(fit, 40, 814)`: 40 per setup and type | Owner: 96 is the shipped default, not in #814 | Size set by spread over seeds (X4) |
| Loss | Mean over types of the mean over dates of RMSE | Inside #814's text (it names no loss); changes a shipped default, owner confirms | Can be read as shifting weight to the failing type. Defence: it is the score's own form, equal weight per type as the limit applies it, no fitted weight; P1 reports all four types |
| Starts, budget | 8: ratio 12 or 16, rear stiffness 25 or 40 (delay 0.05 or 0.10 if pinned), front grip 1.15 or 1.40; 200 evaluations | Inside #814's text (8 starts); changes shipped defaults, owner confirms | No start below the wall; the budget changed no fit in X4 |
| Selection | Lowest objective among starts that stop on tolerance with no extreme on the training frame at the fit and at +-10% | Inside #814's text; new behaviour, owner confirms | Can be read as filtering starts on a pass criterion. Defence: training turns only, and freeze item 3 fails the candidate if the screen ever changes the choice |

Without the owner's agreement to the load law there is no candidate: all 28 shipped-law fits in X4 keep both rear values on bounds.

## 5. Freeze rule (development turns, three rotations, seeds 814 to 816; all items must hold)

1. **Bounds, not rigid.** No fitted value within 0.5% of a bound; rear stiffness interior or pinned at 35, and P2's profile not still falling at 130.
2. **Extremes.** None at the fit or with ratio or front grip changed 10%, on every fit and check frame. No nonfinite value.
3. **Starts.** All stop on tolerance. The best three agree within 1% in objective, 1% in ratio and 5% in every other
   parameter; no start within 1% of the best lies outside that spread. The selection screen changes no choice.
4. **Draws.** Per rotation over the seeds: ratio range at most 0.3, sd of gentle check RMSE at most 0.03, same verdict on item 5.
5. **Margins.** Each of the four types, pooled over the 27 check dates: mean of model minus formula plus two standard errors
   at most +0.25, and the mean at most +0.25 in at least two rotations.
6. **#814's checks rerun under the new law.** Match with M3 at 1e-9 without steering, mirror symmetry, forces adding up, finite
   motion, no leak of measured motion, swappable force function, steady turn within 0.1% of its exact solution, step halving.
7. **Frozen first.** Patch, option values, seeds and the fit script are written and hashed before the single held-out read.
