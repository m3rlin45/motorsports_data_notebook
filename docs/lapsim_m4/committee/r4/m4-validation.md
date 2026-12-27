# Round 4 memo: m4-validation (validation design and measurement)

## Summary
- **14%: open; 136 turns decide it.** Turns with a run of 0.3 s or more are 3.2% of fixes and 40% of V1's squared error. Halving
  their error alone gives 14.7, quartering it 14.0; otherwise 14 needs about sliding 30 with gripping 11.
- **12%: needs the sliding row at about 19 to 23** with gripping at 11 to 10. Nothing measured yet says whether a long slide can be
  followed from the allowed inputs, and repeat passes cannot say: flagged passes have no close twins.
- **10%: not shown reachable; I expect it is not.** It needs gripping near 9 with sliding near 16. Gripping 9 is below the per-turn
  oracle (10.3); my repeat-pass pilot brackets 9 (7.3 to 8.5 extrapolated, 10.6 to 11.8 closest match) and is not yet a floor.
- **What decides:** whether a slide and its timing can be told from the inputs before it starts (H2), and the repeat-pass level of
  gripping turns by type (H3). H1: the rear grip alone is not the lever; V3, with its rear refitted to 1.43 to 1.48, already scores
  sliding 40.3.
- **The figure resolves differences, not levels:** se over dates 1.0 for the all row (sliding 2.3), 0.2 for a paired difference
  between two models (gripping 0.18, sliding 0.55). Kills belong on paired differences against V1.
- **The sliding row is not a slide row.** 252 of its 388 turns have runs under 0.3 s; one 0.04 s sample of yaw timing moves 33 turns
  across the split; ten of its 26 dates have five or fewer flagged turns. Ask for counts, the pooled value and a row for the long
  runs.
- **Direction change and sliding are nearly the same turns** (356 of 388): `turns.py` labels a countersteered slide a direction
  change. Direction changes without the flag score 13.3.
- **Leaks:** turn type (set from measured lateral g), the flag, track position, centred filters on steering, rpm with gear.
- **Ceiling test:** repeat passes of the same track, per type, on a ladder of tolerances, checked on V1's own output (true floor
  zero). Unreachable only on a plateau.

## 1. What the figure does (checks run this round; scripts and outputs in `r4/m4-validation/`)

Development windows only. V1's errors are the chair's saved check-date tables; no candidate was fitted and nothing was simulated.
The one learner I ran is a disclosed diagnostic (below).

| Row | V1 | se over dates | control minus V1 (se) | formula minus V1 (se) | one date left out |
|---|---:|---:|---:|---:|---|
| All | 17.2 | 1.04 | +0.72 (0.21) | +2.51 (0.15) | 16.7 to 17.5 |
| Gripping | 12.4 | 0.43 | +1.20 (0.18) | +1.99 (0.16) | 12.2 to 12.5 |
| Sliding | 40.4 | 2.28 | -0.69 (0.55) | +5.89 (0.37) | 39.4 to 41.2 |
| Direction change | 24.7 | 2.11 | +0.01 (0.31) | +3.71 (0.28) | 23.8 to 25.4 |

- **Date mix.** A date's all-turns figure runs from 9.9 to 28.7 and follows its share of sliding fixes (rank correlation 0.86).
  Seven dates are above 22 and twelve at or below 14.5. Pooled over fixes instead of dates the all row is 18.5.
- **Sliding row and dates.** Date mean 40.4, pooled 42.9, 44.0 on the 16 dates with more than five flagged turns. One date enters
  with a single turn of 112 fixes at 74%.
- **Flag threshold.** At 0.3 s: 136 turns, sliding 55.9, gripping 14.1, 74% with a swing above 8 deg. At 0.12 s (frozen): 388, 40.4,
  12.4, 36%. Yaw moved by one sample against the steering: 355 or 420 turns; by two: 311 or 435; thresholds at 15 deg and 6 deg/s or
  25 and 10: 463 or 333. Under those memberships sliding is 38.3 to 44.0 and gripping 12.1 to 12.7. Membership is fixed by measured
  signals, so it cannot move between arms; its meaning is loose.
- **Rows do not add.** Use the grid (V1's squared error scaled by group, `levels.txt`):

| Gripping \ sliding | 40 | 30 | 25 | 20 | 15 | 10 |
|---|---:|---:|---:|---:|---:|---:|
| 12.4 | 17.2 | 15.1 | 14.1 | 13.3 | 12.6 | 12.1 |
| 11.0 | 16.2 | 14.0 | 13.1 | 12.2 | 11.5 | 10.9 |
| 10.0 | 15.6 | 13.3 | 12.3 | 11.4 | 10.6 | 10.0 |
| 9.0 | 15.0 | 12.6 | 11.6 | 10.6 | 9.8 | 9.1 |
| 8.5 | 14.7 | 12.3 | 11.2 | 10.2 | 9.4 | 8.7 |

- **Calibration is not the gap.** One time offset per session, chosen on its gripping turns: gripping 12.1 (chosen on odd turns,
  scored on even: 12.2 against 12.4). One gain per session: 11.8. Per turn (uses the answer): shift 11.8, gain 11.0, both 10.3.
- **The turn-by-turn gain is not in the input summaries I tried.** A boosted-tree learner of V1's per-turn best gain from summaries
  of steering, speed, bank and grade, held out by check group, moves gripping from 12.4 to 12.2; held out by circuit it is worse
  (12.9). Adding throttle and brake summaries changes nothing. This is a diagnostic on V1's saved output, not a candidate, and it
  found none; it does not show none exists.
- **GPS against gyro.** The path's turn rate from GPS lateral g and speed, scored as if it were a model, gives 11.0 on gripping
  turns and 22.3 on sliding turns. On gripping turns that is mostly two instruments disagreeing; on sliding turns the difference is
  the sideslip rate itself. It is not a ceiling; it matters for using lateral g as a second residual.
- **`mu`** in `dev_extra.pkl` is 1.283 on every window: it carries no date information.

## 2. Hypotheses, ranked

### H1. The rear grip alone is not what stops V1 following the slides
- **Mechanism.** In a slide the steering is the driver's reaction to the real car. Fed to a simulated car whose rear let go at
  another moment or by another amount, it steers that car the wrong way, and RMSE charges a slide 0.2 s out of phase more than no
  slide. Rival (the chair's closing sentence): V1's rear grip of 2.0 is what stops it following.
- **Evidence already saved (`v3_rows.py`).** Z3's V3 refitted the rear grip to 1.43 to 1.48, just above the wall (1.38). On check
  dates it scores sliding 40.3 against V1's 40.4 (difference -0.06, paired se 0.13), runs of 0.3 s or more 55.3 against 55.9 (-0.55,
  se 0.56) and gripping 12.3. With front grip +10% it has 176 extreme turns, 157 of them on gripping turns. A rear that can let go,
  refitted on yaw, neither follows the slides nor keeps its spins to them.
- **Prediction.** V3's saved fits re-simulated with rear grip 1.40, 1.35 and 1.30, nothing refitted: sliding is never lower than
  V1's by more than two paired se (about 1.1) with gripping no more than 0.2 worse. Below the wall gripping fails from braking
  spins, so the rows say little there; the confusion table carries the conclusion: the frozen flag applied to simulated yaw fires
  within 0.5 s of the measured run in fewer than half of the 136 long-run turns, and on more gripping turns than it hits.
- **Kill.** Some value gives sliding lower than V1's by more than two paired se with gripping no more than 0.2 worse; or over half
  of the long runs are hit and hits outnumber false alarms. Then the rear is the lever and a fit is worth its cost.
- **Cheapest experiment.** Simulation only: `r2/z3/eval/V3_r*_814.pkl` on the three check frames at three rear grips (the saved
  value must reproduce 17.1). About 23,000 simulations, minutes on 4 workers. No input from `dev_extra.pkl`; `swing` as a
  diagnostic.

### H2. Whether and when the car slides is only partly in the inputs
- **Mechanism, three rivals.** (a) Power: throttle sets it, so throttle as an input settles onset. (b) Grip state (tyres, track,
  kerbs): not in any input. (c) Entry: trail braking sets it. The chair's context table favours (a) but describes the second after
  the slide began.
- **Pilot (`onset.py`), not a bound.** For 386 flagged turns I took other passes of the same place whose steering, speed and
  throttle in the 1.5 s before the run were close. Within 10 deg, 1.5 m/s and 0.15 of throttle the other pass has a flagged run
  within 1 s of that place in 8% of 360 pairs (13% averaged per reference) against 4.4% (5.7%) for any pass; for runs of 0.3 s or
  more 16% (27%). Weaknesses: references are chosen for having slid; the two averages differ threefold; flagged passes are input
  outliers (median steering difference to another pass 26 deg, 24 pairs within 6 deg); the lead-in ends after the slide began.
- **Test and prediction.** Onset defined from measured sideslip rate (a diagnostic), lead-in ending 0.3 s before it. Positives:
  lead-ins of runs of 0.3 s or more. Negatives, fixed in advance: every pass of the same places with no flagged run within 1 s. A
  classifier held out by check group, in three input tiers. I predict recall at a 2% false-alarm rate of 15 to 30% with steering and
  speed, 30 to 50% with throttle and brake added.
- **Reading by rival.** A jump from tier 0 to tier 1 that comes from throttle favours (a), from brake (c); low recall in every tier
  favours (b); a jump only when rpm and gear are added means wheelspin can be measured but is not commanded, which is (b) for any
  model without them.
- **Prediction for candidates (a prediction, not a bound: the countersteer after onset is itself an allowed input).** With inputs up
  to throttle and brake, no candidate takes the sliding row under 30 or the row for runs of 0.3 s or more under 40.
- **Kill.** Recall of 70% or more at a 2% false-alarm rate with throttle and brake. Then onset is in the inputs and 12 is open.
- **Cheapest experiment.** As above (steering and speed; plus throttle and brake; plus rpm and gear). Needs `lat_g` (labels only),
  `x`, `y` (places only), `throttle`, `brake`, `rpm`, `gear`. Minutes; one experimenter. No bicycle model involved.

### H3. Gripping turns: room in near-limit turns and unflagged direction changes, little in gentle and medium
- **Mechanism.** What is left on gripping turns is mostly turn-to-turn gain that the inputs do not carry (section 1), on top of a
  model error that is larger where the tyres are worked hard.
- **Prediction.** The ceiling test of section 3, other-date pairs, on the same fixes as the model: gentle 9 to 11, medium 8.5 to 10,
  near limit 7.5 to 9.5, unflagged direction changes 8 to 10, gripping 8 to 10. A candidate's gripping gain shows in near limit
  (12.9 to 11.5 or lower) and unflagged direction changes (13.3 to 11.5 or lower); gentle and medium move by under 0.5.
- **Kill.** A gripping plateau under 7 (then 9 is not excluded and 10 stays open), or over 11 (then gripping cannot help, and 12
  needs sliding at about 16 to 19).
- **Cheapest experiment.** The ceiling test.

## 3. The ceiling test I would trust: repeat passes of the same piece of track

**Idea.** Two passes of the same place with the same steering, speed and pedals are the same input to any model. Half their mean
squared yaw difference is error no model driven by those inputs can remove.

**Pilot (`twins.py`), and why it is not yet a floor.** 43,271 pairs, chosen on position and input summaries only. Gripping, other
date: 11.8 at steering differences under 3 deg, 8.5 extrapolated to equal inputs (8.0 to 8.9 over dates); same date 10.6 and 7.3.
These straddle the 9 that milestone 10 needs. V1 already beats the binned value in most other-date bins (11.9 against 13.2 at 5 to 8
deg), so the bins measure input mismatch; the pooled extrapolation may be a slope between turn types; throttle and the lead-in were
not matched; and my columns were not on the same fixes or in the figure's date mean.

**How to run it.**
1. Pairs by projection onto the other pass's path (within 3 m), chosen on position and inputs only, never on yaw. Row and type come
   from the reference pass. Other-date pairs are the case that counts (the candidate has no per-date parameter); same-date pairs
   beside them.
2. Match the whole input history over the overlap and 1 s of lead-in: steering and speed, then throttle and brake as a second tier.
   Tolerance as a share of the turn's own steering RMS (20, 15, 10, 7, 5%), since 3 deg is a tenth of a gentle turn.
3. Per type, on the same fixes and in the figure's date mean: the partner's yaw as a predictor, that value over root two (the floor
   if both passes are equally noisy), and the model. The partner predictor knows the corner, which the rules forbid: it counts as
   "reachable by a corner-aware predictor", and only with partners from the rotation's fit dates.
4. Check on a known answer: run the estimator with V1's simulated yaw standing in for the measurement in both passes. Its true floor
   is zero; what comes out is mismatch bias at that rung. Report the floor with and without that bias removed in quadrature. The
   corrected value has no guaranteed sign of error, because V1's sensitivity to mismatch is not the car's.
5. Reading rule, fixed before the run. Unreachable: only if, within a type, the floor changes by under 0.3 over the two tightest
   rungs that still hold 200 pairs on 15 dates, corrected and uncorrected alike, and those plateaus put in the grid give all turns
   above the milestone. Reachable within the rules: only by an actual predictor on allowed inputs at or below it on check dates.
   Otherwise open.
6. Runs of 0.3 s or more have no twins (in the pilot most pairs with a flagged reference differ by over 20 deg of steering). The
   test says "no floor available" for them. A learner on causal inputs can give an upper bound there, with one arm held out by
   circuit so that it cannot recognise corners; it is never a floor.

**Direction of bias.** Uncorrected loose twins and any learner sit above the true floor: they can show a milestone reachable, never
unreachable.

**Cost.** One re-simulation of V1 on 7,668 turns for per-fix predictions, the pairing (5 minutes), one experimenter.

## 4. Rules for the slide experiments

1. Every table: the seven rows, plus runs of 0.3 s or more (136 turns) and 0.12 to 0.3 s (252), each with turns, dates and the
   pooled value.
2. Predictions and kills as paired differences against V1 on the same dates, bootstrap over dates. A level is quoted with its
   interval.
3. A confusion table: the frozen flag applied to simulated yaw against the measured flag (hit within 0.5 s, miss, false alarm on a
   gripping turn), and the onset time error of the hits.
4. Extremes at the fit and at +-10%, split by gripping and sliding. A sliding row that moves by more than 3 under ratio or front
   grip +-10% is a fit on a cliff: report it.
5. Causal inputs only: the prediction at time t uses inputs up to t. As shipped, the effort is a centred difference of speed over
   one fix and inputs are interpolated between fixes; that stays. Nothing wider: no centred smoothing of steering or pedals.
6. Nothing set from the measured motion of the pass being predicted: no parameter or switch by turn type, flag, swing, session or
   circuit, and no use of track position beyond the bank and grade the harness already supplies. Parameters per setup period stay
   (the periods are dates of setup changes). Type and flag may stratify the fit draw and weight the loss on fit dates.
7. The four-type gate is unchanged. Its direction-change row holds 356 of the 388 flagged turns: report it with and without them.
8. Three rounds on the same 27 dates: each experiment names its candidate arm in the frozen header. A milestone counts only for a
   named arm, on seeds 814 to 816, with the number of arms run in the cycle beside it. By arithmetic, not measurement: the best of
   ten independent arms at a paired se of 0.2 is about 0.3 better on the all row by chance.

**Leak list.** Never inputs (charter): gyro and `raw_yaw`, accelerometers, `lat_g` and its variants, `lat_tyre`, `course`. Add: `x`,
`y`, `lap` (path curvature is the answer), turn type, `counter_s`, `swing`, `group`. Clean: `mu`; window limits (steering and speed,
where the signals are valid). Judgement: `rpm` with `gear` (wheelspin, a response), `session_start`.

## 5. For the owner

1. **Inputs under #814.** Throttle and brake pressure are driver commands. Engine speed and gear, with road speed, measure
   driven-wheel slip, which is the car's response. I would put them to the owner as two separate questions, with H2's three tiers as
   the evidence.
2. **Extremes inside measured slides.** The frozen flag is a poor licence: two thirds of flagged turns have short runs and few of
   those show a large sideslip swing. If extremes are to be excused anywhere, the owner should see the runs of 0.3 s or more and the
   swing beside the flag; any new threshold is chosen on development dates only.
3. **What a met milestone means.** It would be a development-date result on a figure whose level moves by 1.0 with the choice of
   dates. `turns.py` keeps a session only if its steering correlates above 0.85 with the GPS turn rate, so sessions with much
   sliding may be under-represented; I did not count how many were dropped. Whether a held-out read follows is the owner's call; the
   11 reserved dates are not clean for the flag.
4. **Replay or simulator.** A model can score on slides by reading the driver's countersteer. That serves the replay figure; it may
   not serve an open-loop lap simulation. The owner should say which is wanted.

## Nonblockers
- `chair_sideslip.py`'s lead-in second starts after the slide began (the chair says so); H2's experiment replaces it.
- No scikit-learn in the project environment; I used `uv run --with scikit-learn` for one diagnostic, with no change to a tracked
  file.

## Files
`r4/m4-validation/`: `figure_rows.py`, `flag_leak.py`, `levels.py`, `twins.py`, `onset.py`, `gain_structure.py`, `v3_rows.py`, each
with its `.txt` output; `twins.pkl`, `onset.pkl`, `flag_leak.pkl` (derived, can be deleted when the cycle closes).
