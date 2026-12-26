# Round 1 memo: validation design and measurement (m4-validation)

Scope of what I ran: read-only analysis of `docs/lapsim_m4/*.csv`, `workspace/lapsim/m4/held.csv`, and outer fold 0's training turns through the loader.
Fold-0 saved parameters were simulated only on `train(0)`. No optimizer fit, no new held-out score, `chair_only/` and the other members' folders not opened.
Scripts are in `r1/m4-validation/` (`check_csv.py`, `check_scores.py`, `steady.py`, `timing_loss.py`, `demand.py`, `sodegaura.py`, `verify_counts.py`, `bias_by_date.py`, `law_check.py`); each prints the numbers quoted here. Run `steady.py 0` first: it writes the 500 MB `long_fold0.pkl` that `demand.py` reads, which I removed afterwards.
"Steady bias" everywhere below is predicted minus measured yaw, aligned to turn direction, on samples over 0.5 s from both ends with steering rate under 20 deg/s, averaged within each date and then over dates.
"Checked" below means I computed or read it myself. "Conjecture" means I did not.

## Answers to the chair's questions, in brief

- **Steady-state law.** On a flat road with no braking the model's law is
  `steer_deg = ratio * 57.3 * [ L*r/u + (muf/cf)*atanh(g/muf) - (mur/cr)*atanh(g/mur) ]` (from `bicycle.py:45-53, 71-74`; g is lateral g).
  The formula (`turns.py:156-157, 180`) is the same law with the rear term dropped, mu fixed at 1.283, `scale = 57.3*ratio*L` and `extra = 57.3*ratio/cf`.
  Checked: `law_check.py` reproduces `bicycle.simulate` steady yaw within 0.2%. Steady state sees only `1/cf - 1/cr`. At the bounds the rear is not rigid in steady state: it still gives about 19 deg/g at the wheel.
- **Would the loss keep falling past the bounds?** Checked on the 96 fitted turns of fold 0, as one-dimensional slices from the stable fit, not re-optimized.
  Rear stiffness with `1/cf - 1/cr` held: 25 -> +0.458, 35 -> +0.111, 45 -> 2.891 deg/s, 60 -> -0.057, 90 -> -0.076, 200 -> -0.044. A shallow minimum near 90/rad, worth 2.6%.
  Rear grip: 1.3 -> 61.7 deg/s with 25 extremes, 1.5 -> 13.6 with 3 extremes, 1.7 -> +0.068, 1.85 -> +0.016, 2.5 -> -0.012, 4.0 -> -0.012. A cliff below about 1.6 and flat above 1.85.
- **Formula per period against shared model settings; period B.** Checked: on fold-0 training turns the formula's per-period scale is 16.45 / 17.14 / 17.21 in steering-ratio units (A/B/C), against a fitted model ratio of 14.0 to 14.7. The formula's scale also absorbs understeer, so it is not an estimate of the ratio.
  B is not special on training folds: the steady gentle bias of the fold-0 equal fit is +1.03 (A), +0.54 (B), +0.31 (C) deg/s.
- **Sodegaura.** Checked: the excess is real and belongs to the turn windows, not to the fold or the circuit data. See H1.
- **Gyro scale and time alignment.** Checked: the scale is not a problem (B and C medians 0.8777 and 0.8757; per-session scatter 0.2 to 0.4%, under 0.05 deg/s on a gentle turn). The time alignment is: see H4.

## H1. Windows that contain a long heavy braking zone are what produce the spins and set the floor under the rear grip

1. **Claim.** The simulated spins, their concentration at Sodegaura and the floor under the rear grip come from the windows that start steered at high speed and contain a full braking zone (922 of Sodegaura's 3,990 braking near-limit and direction-change training windows), where the replay's input rule asks the rear for more than it can give for several seconds.
2. **Mechanism.**
   - Checked: `bicycle.py:148-149` turns every loss of recorded speed into brake force, and `bicycle.py:106-107` gives 35% of it to the rear at any deceleration (`bicycle.py:41`). Rear brake demand alone is then 0.71, 1.02 and 1.21 times rear load at 0.7, 0.9 and 1.0 g (front: 0.69, 0.85, 0.92). At 0.9 g or more a rear grip of 1.0 to 1.2 leaves no lateral force.
   - Checked: at one fixed parameter set (fold-0 published fit, rear grip 1.47) on fold-0 training braking turns, extremes are 422 of 3,990 at Sodegaura (10.6%), 13 of 1,156 at Fuji (1.1%), 40 of 626 at Tsukuba (6.4%).
   - Checked: the extreme rate follows the window's speed drop, not the circuit. Sodegaura: drop under 10 m/s 2 of 2,737; 10 to 15 m/s 8.8%; 15 to 20 m/s 24.1%; over 20 m/s 67.0% (394 windows). Fuji: 20% and 60% in the last two bins, but only 25 windows there. Windows with a drop over 15 m/s are 23% of Sodegaura's braking near-limit and direction-change windows and 2.2% of Fuji's.
   - Checked: the median extreme Sodegaura window starts at 40.1 m/s, falls to 18.4 m/s, peaks at 0.87 g of inferred braking 3.4 s in, and first exceeds 45 degrees of sideslip at 4.2 s. Of Sodegaura's 422 extremes, 391 are in windows with a drop over 15 m/s.
   - Checked: extreme Sodegaura windows brake harder and far longer than the others: a peak of 0.87 g against 0.56 g, and over 0.3 g for a median 3.8 s against 1.2 s. But peak rear friction demand under the split does not separate the circuits: its per-window median is 1.44 at Fuji against 1.38 at Sodegaura, and it passes 1.6 in 13% against 10% of near-limit braking windows. So my checks single out the long braking zone; they do not show that the 65/35 split is the cause.
   - Checked: of the 96 fitted turns of fold 0, 15 have a drop over 15 m/s. At rear grip 1.3, 11 of those 15 spin against 14 of the other 81. At rear grip 1.5 three turns spin (drops 0.0, 16.0 and 23.6 m/s) and one of them carries 85% of the loss increase. A handful of turns sets where the rear-grip cliff sits.
   - Checked and ruled out as the Sodegaura difference: bank (p99 0.023 rad, the flattest of the three), grade, and noise in d(speed)/dt (0.09 g high-frequency sd on every circuit and period).
   - Conjecture: the real car's rear brake share falls with deceleration, and part of the speed loss is drag and engine braking, so the rear demand over a long braking zone is an artefact of the input rule, not of the tire.
3. **Prediction.** At rear grip 1.5 and otherwise saved parameters, splitting inferred deceleration in proportion to instantaneous axle load removes at least 80% of extremes in windows with a speed drop over 15 m/s. Smoothing the inferred effort over 0.5 s with the 65/35 split removes under 30%.
4. **Test.** Simulation only, no fit, about 10 CPU-minutes. On development training turns (see Protocol), braking near-limit and direction-change windows, at the saved stable parameters of the fold whose training set is used:
   - set rear grip to 1.3, 1.5 and 1.7;
   - run (a) the code as is, (b) `front, rear` at `bicycle.py:106-107` with `bias` replaced by the front load share `share - height*gx`, (c) as is but with effort smoothed over 0.5 s;
   - count extremes by speed-drop bin (0-10, 10-15, 15-20, over 20 m/s) and at front grip +10%.
   If (b) passes, follow with one refit per inner group, control against (b), reporting rear grip and a re-optimized profile over rear grip at 1.2, 1.4, 1.6, 1.8, 2.0, 2.5.
5. **Kill criterion.** (b) removes under 30% of extremes at rear grip 1.5. Then the split is not the cause and the imposed total speed (`bicycle.py:96`) is the remaining suspect.
6. **If true.** Change the recorded-speed input rule. #814's settings table lists wheelbase, weight split and inertia as assumed and does not mention the brake share or how recorded-speed deceleration is split; the 0.65 comes from `bicycle.py:41` and the assumption table in `M4-report.md`. The experiment does not contradict #814, but `GEOMETRY` is a shipped default: adopting a change is the owner's decision.
   Expect the rear grip to stay unidentified from above even then (flat from 1.85 to 4.0 today). If the profile confirms that, "no parameter at a bound" needs rear grip tied or fixed, which changes #814's settings table: owner's decision.

## H2. The gentle over-response is a steady-state error of the fit: low-g understeer is too small and front grip is set inside the lateral g the car uses

1. **Claim.** The fits get the steady steering law wrong at low g, by an amount that explains the gentle miss, and at least in period A the model family does not force that error.
2. **Mechanism.**
   - Checked: steady bias of the law alone (no replay) on fold-0 training turns, deg/s, gentle / near limit:
     equal fit A +1.03 / -0.44, B +0.54 / -0.48, C +0.31 / -0.12; sample fit A +1.19 / -0.68, B +0.88 / -0.21, C +0.46 / -0.15; stable fit A +1.04 / -0.58, B +0.96 / -0.22, C +0.42 / -0.27; formula A +0.09 / +0.41, B +0.10 / +0.37, C +0.09 / +0.46.
     Standard errors over dates are 0.06 to 0.15 for gentle and 0.15 to 0.28 for near limit (formula up to 0.44). The gentle over-response is firm (positive on 12 of 12, 15 of 17 and 7 of 7 dates for the equal fit); the near-limit under-response is firm only in period B. This reproduces the size of the diagnosis's +1.1 deg/s without running the replay.
   - Checked: fitted front grip is 1.15 / 1.27 / 1.34 (fold-0 equal fit; 1.06 to 1.37 over all folds per `baseline.md`). Measured steady lateral g has p90 1.09 / 1.21 / 1.21 and p99 1.30 / 1.41 / 1.41. The model's front runs out of grip inside the range the car uses.
   - Checked: linear understeer of that fit is 4.5 / 7.6 / 13.6 deg/g at the wheel. A steer-space regression on steady samples under 0.4 g gives 12.9 / 11.0 / 20.7 (under 0.6 g: 9.3 / 8.1 / 18.2), with kinematic ratio 14.8 / 15.7 / 14.3. Caveat: windows are selected on steering over 10 degrees (`turns.py:89`), which biases a steer-space regression upward at low g; treat these as upper estimates.
   - Checked, illustration only with hand-set values, not a fit: doubling period A's low-g understeer and setting front grip to 1.6 gives a steady bias of +0.37 / +0.20 / +0.06 (gentle / medium / near limit) against +1.03 / +0.72 / -0.44. In period A the family can do much better in steady state than the fit does. The same hand-set change overshoots in B and C (B: -0.69 / -1.62 / -1.58), and I did not look for a better point there.
   - Conjecture: the fit lowers front grip because that is the other way to stop the H1 spins (10% more front grip gives 33 to 41 extremes per `baseline.md`), and then has to under-state low-g understeer to keep the near-limit turns right.
3. **Prediction.** (i) A direct least-squares fit of the steady law in yaw space gets the gentle steady bias inside +/-0.3 deg/s and the near-limit one inside +/-0.5 deg/s in every period on inner-validation dates, with front grip at or above the measured p99 (1.30 / 1.41 / 1.41). (ii) A replay fit that leaves out only the training windows with a speed drop over 15 m/s raises front grip above the measured p90 in every period and at least halves the gentle steady bias in A and B.
4. **Test.** Development training turns, three inner groups (Protocol).
   - (i) No replay, seconds: fit ratio, per-period front grip and stiffness to steady samples by minimizing yaw error of the law above, rear held at 2.0 and 45. Report steady bias by type and period on the inner-validation dates. Variant: one ratio per period.
   - (ii) Control fit (stable starts, tanh, published loss) against the same fit with windows whose speed drop (first sample minus minimum) exceeds 15 m/s removed from the training pool before the 96 are drawn. Report front grip, `57.3*ratio*(1/cf - 1/cr)`, and steady bias by type on inner-validation dates. Six fits; I did not time a fit, so time the control first.
5. **Kill criterion.** (i) cannot meet both bounds together in some period: the curve shape is the limit there and a model change is needed. (ii) leaves front grip below the measured p90 and lowers the gentle bias by under 20%: the heavy-braking windows are not what distorts the steady law.
6. **If true.** A two-stage fit: steady law from steady samples first, then delay and the transient settings with the steady law held. A fit procedure, inside #814. It needs H1's input fix first, or the spins return when front grip rises. A per-period ratio only if the variant in (i) shows it is needed: owner's decision.

## H3. The loss barely sees gentle turns and is flat along the directions that decide them, so start agreement and the gentle result are within fit noise

1. **Claim.** With pooled squared error on 96 turns, the gentle result is set by directions the loss cannot resolve, and "top three within 1%" can hold while the parameters differ materially.
2. **Mechanism.**
   - Checked: the 96 turns of fold 0 (`bicycle.py:228-234`) hold 10 gentle turns: 6.8% of samples and 2.4% of squared error at the stable fit. The top 5 turns carry 32% of squared error and the top 10 carry 47%; all of the top 5 involve braking.
   - Checked: ratio +5% raises the 96-turn loss by 2.1% and lowers gentle RMSE from 1.72 to 1.47; ratio -5% raises the loss by 2.3% and raises gentle to 2.15. Delay from 0.06 to 0.14 s stays within 2.4%. Rear stiffness from 35 to 200 stays within 4%.
   - Checked on `held.csv` (exploratory): equal against sample arm, gentle, paired by date: -0.254 +/- 0.026 deg/s, better on 36 of 38 dates. The weighting alone moves gentle by a full margin.
   - Conjecture: a different draw of 96 turns moves the fitted ratio by several percent.
3. **Prediction.** Over five different draws of the 96 turns with the control method, the fitted ratio has an sd of at least 2.5% and gentle inner-validation RMSE an sd of at least 0.10 deg/s. A loss that mirrors the score (per-date RMSE, each type weighted equally) on all training turns of the inner-training dates at least halves both.
4. **Test.** One inner group. Control fit with the draw seed (`bicycle.py:228`) set to five values; then the score-matched loss with the same five seeds for the starts. Ten fits. Report every start, parameters, per-type RMSE on all inner-training turns and on inner-validation dates. Cost per evaluation grows with the number of turns: cap the score-matched fit at 8 turns per date and type (about seven times the 96) and time the control first.
5. **Kill criterion.** The sd of gentle inner-validation RMSE across draws is under 0.05 deg/s.
6. **If true.** Fix the loss to mirror the score and use many more turns. #814 does not specify the loss, so this is inside it. It must be fixed in advance from the score's definition, not chosen by which arm passes (repo rule).

## H4. The yaw target carries a clock shift that steering does not, and the model has one delay for three periods

1. **Claim.** The steering-to-target delay differs by about 70 to 100 ms between periods, partly as a calibration artefact, and one shared delay cannot follow it.
2. **Mechanism.**
   - Checked: `turn_score.py:60-65` reads the gyro at `t + lag` with the training median lag of each installation. Steering is read unshifted (`turns.py:72-77`). In `train(0)` the lags are -0.06 s (period A) and -0.02 s (B and C).
   - Checked: that median is set by the circuit mix. Sessions' own best lag is -0.06 s at Sodegaura and +0.04 to +0.06 s at Tsukuba and Fuji in period A (`M4-calibration.csv`, column `delay`, 20 ms grid).
   - Checked: apparent steering-to-target delay per session (least squares over shifts, samples with steering moving) averages 0.178 +/- 0.012 s (A), 0.149 +/- 0.008 s (B), 0.105 +/- 0.005 s (C) across dates. It does not follow the circuit pattern of the sessions' own lag (A: Sodegaura 0.189, Tsukuba 0.186), as expected if steering and gyro share the logger clock.
   - Checked: a 20 ms time error is worth 0.19 / 0.35 / 0.46 / 0.55 deg/s (gentle / medium / near limit / direction change) before it combines in quadrature. The formula has its own lag per period (43 / 68 / 20 ms); the model has one delay (`bicycle.py:243`).
   - Conjecture: about 40 ms of the A-to-B gap is the artefact; the B-to-C gap is a real change in the car.
3. **Prediction.** At saved parameters, the delay that minimizes training RMSE separately per period differs by at least 50 ms between A and C, and using per-period values lowers direction-change training RMSE in A and C by at least 3%.
4. **Test.** Simulation only, about 15 CPU-minutes: on development training turns at the saved stable parameters, scan the delay from 0.02 to 0.20 s in 20 ms steps and report RMSE by period and type. Then one fit per inner group with period A's steering delayed by a further 40 ms (which undoes the difference between the installation shifts), against the control.
5. **Kill criterion.** Per-period optimal delays agree within 20 ms, or the fit variant changes training loss by under 0.5%.
6. **If true.** Either a delay per installation or period (#814 says one value per car: owner's decision), or stop applying the GPS clock shift to the scored target (#813 and #816 define the reference: owner's decision). I do not predict that this moves the rear stiffness off its bound.

## H5. The gate cannot resolve gentle-turn differences smaller than about 0.15 deg/s, and half of the gentle error is common to both predictors

1. **Claim.** Verdicts that sit within 0.15 deg/s of the gentle limit, including the 0.058 miss, are inside the date-to-date scatter of the comparison.
2. **Mechanism.**
   - Checked on `held.csv` and `days.csv` (exploratory, no new scores): per-date (model minus formula) on gentle turns has an sd of 0.40 to 0.47 deg/s, so a standard error of 0.066 to 0.076 on 38 dates. Stable: +0.308 +/- 0.076. Equal arm: +0.094 +/- 0.066, bootstrap 95% interval -0.03 to +0.23. Gentle has a median of 25 turns per date and a minimum of 1.
   - Checked: model-against-model differences are far tighter (gentle sd 0.16, se 0.026), so variants can be ranked even when the pass line cannot be resolved.
   - Checked: after each session's own steering zero, a signed offset of 0.57 to 1.13 degrees (sd across sessions, by period) remains against the steady law; between dates 0.86 degrees. That is about 0.49 deg/s of yaw (sd), in both predictors alike.
   - Conjecture: the zero from straights is biased by road crown and by the 0.05 g straight definition.
3. **Prediction.** On inner validation the paired gentle sd per date is 0.35 to 0.5 deg/s, and two inner groups disagree on the side of the limit for any method within 0.15 deg/s of it.
4. **Test.** No extra runs: every experiment reports the per-date paired differences the Protocol asks for. One added table: per-session zero leftover against per-session signed yaw error of formula and model.
5. **Kill criterion.** Inner paired gentle sd under 0.2 deg/s.
6. **If true.** No change to the limit. The committee's own freeze rule should ask for the pooled inner-validation margin plus two standard errors to be inside +0.25 for each type. A better steering zero would be a #813 change: owner's decision.

## Fresh dates (inventory only, nothing scored)

- Checked in `M4-calibration.csv`: Inferno 86 sessions that passed calibration but are outside the three scored layouts (`turn_score.py:25`): Motegi on 2025-10-04 (3 sessions) and 2025-11-18 (1 session), all period B, with 1 gentle, 29 medium, 131 near-limit and 62 direction-change turns. One Fuji short-course session on 2025-08-09 shares a scored date.
- Checked there too: sessions the calibration rejected on unscored dates are Minami on 2025-04-20 (A, 2 sessions, layout not supported), Sodegaura on 2025-07-06 (B, no straight) and three "Generic testing" sessions on 2025-07-22 and 2025-07-23 (B, no layout).
- Checked by listing `/data/aim_data` (file names only): six dated folders follow 2026-11-14 (2026-11-20 to 2026-11-28); the files listed are KK-SII and KK-F-V2, and no file name there contains "inferno".
- So there is no fresh evidence for the gentle gate or for periods A and C. Motegi can only be a descriptive check for period B, kept sealed for the chair.

## What I would not spend time on

- Gyro scale by installation or session: 0.2% between B and C, 0.3% scatter.
- Bank, grade or speed-derivative noise as the reason for Sodegaura.
- "Period B is special": on training folds A is as bad.
- A shared steering ratio as a separate line of work: low-g estimates are 14.8 / 15.7 / 14.3, so B and C are about 9% apart and their intervals do not overlap, but the estimate is biased by the window selection. It is a variant inside H2's test (i), no more.
- The first half second and the zero-sideslip start: 5.4% of the excess per the diagnosis.
- Hunting for fresh dates to confirm the gentle gate: I found none.

## Nonblockers

- `turn_score.py:114-119` fits the formula's scale and lag per period; #813's text says only the extra steering is per period.
- `turns.py:89` selects windows on steering over 10 degrees, so steer-space fits (`turns.fit`, the balance number) are truncated on their dependent variable at low g.
- `bicycle.py:265` differentiates the residual with respect to delay by a 1e-6 s step through a piecewise-linear 25 Hz steering trace.
- The loader's yaw is calibrated on all of a fold's training dates, so inner-validation dates contribute to their own gyro scale and clock shift (a 0.3% effect).

## Protocol for experimenters

**Data.** Use only `loader.train(k)`. Parameters saved for outer fold k may be simulated only on `train(k)`: every other training set contains fold k's scored dates, and running on them makes a new held-out score.

**Reserved dates.** Outer folds 5 and 9 (11 dates covering A, B, C and all three circuits) are never fitted or scored by experimenters. Work on `df = train(5); df = df[df.fold != 9]`. This matters because inner validation over all folds would rebuild the held-out score on the same 38 dates. At confirmation the chair reads folds 5 and 9 separately from the other seven.

**Inner validation.** Three groups of the remaining outer folds: G1 = {0, 1, 6}, G2 = {2, 3}, G3 = {4, 8} (11, 9 and 7 dates, each with A, B and C). Fit on two groups, check on the third, for all three rotations. Refit the simple formula per period on the same two groups with `turns.fit`, as `turn_score._score` does.

**Control.** Every experiment runs the control (stable starts, tanh, published loss, draw seed 814) and the variant on identical groups, turns and starts. One change per variant.

**Before running, write at the top of `rN/exp-<id>.md`:** mechanism; one primary number with its predicted value or direction; the kill result; groups, seeds and control. Do not edit it afterwards. Anything else you look at is labelled exploratory.

**Report for control and variant, per inner rotation:**
- all eight starts: training loss, every parameter, evaluations used, optimizer status; whether the best three agree within 1%; the spread of each parameter over those three;
- any parameter within 0.5% of a bound;
- simulated turns with |sideways speed| over forward speed, on training and inner-validation turns, at the fit and with ratio and front grip changed by 10%, also split by speed drop over the window (0-10, 10-15, 15-20, over 20 m/s); any nonfinite value;
- steady bias: predicted minus measured yaw, aligned to turn direction, on samples over 0.5 s from both ends with steering rate under 20 deg/s; average within each date, then over dates, with its standard error, by type and period;
- inner-validation yaw RMSE per date and type for model and formula, then the mean over dates, and the per-date paired difference with its mean, sd and standard error, for model against formula and variant against control.

**Reading the result.** Dates are the unit. A variant differs from the control when the pooled paired difference exceeds two standard errors and has the same sign in at least two of three rotations. Against the limit, quote the margin plus two standard errors. Expected per-date sd: about 0.45 deg/s for model against formula on gentle turns, 0.16 to 0.39 for one model against another.

**Not allowed.** Held-out or chronological scores, raw sessions outside the loader, Motegi sessions, `chair_only/`, changing a term or a pairing because of what it does to a margin, more than the brief's CPU budget.

**Leave behind.** The patch as a working-copy diff saved beside the report, the script, seeds, and wall time. Scratch under the worktree's `workspace/`.
