# Y1 frozen header: the floor from repeat passes

Written before any scored run. Experimenter Y1, round 4. No model is fitted and there is no candidate arm.
Scripts: `r4/y1/y1lib.py`, `sim.py`, `pairs.py`, `analyse.py`. Changes of plan after this file is hashed go in the report.

## What was done before this header

Only what the common brief allows: the scripts were debugged end to end on 200 turns of rotation 1's fit frame (sodegaura,
setup B, three dates; `Y1_DEBUG=1`, outputs in `r4/y1/debug/`). Two look-up scripts (`look.py`, `look2.py`) read window lengths,
gaps, steering RMS, speeds, pedal and gear ranges and date counts: inputs and structure only, no yaw comparison.
The debugging run printed floor values for those 200 fit-frame turns (other date, steering and speed, rungs 15 and 20%: partner
over root two 9.0 to 10.8, corrected with V1 6.3 to 6.8, corrected with the formula 4.8 to 5.0, V1 on the same fixes 8.9 to 9.5).
My prediction below was written after seeing them and says so.

## Mechanism

Two passes of the same piece of track with the same input histories get the same prediction from any deterministic model driven
by those inputs with constants per setup period. Half the mean squared difference of their measured yaw rate is error no such model
can remove. With inputs only nearly equal, the difference also holds the car's response to the input mismatch, so the estimate
sits above the floor; the ladder of tolerances and the known-answer run (V1's simulated yaw in both passes, true floor zero) show
how much.

## Arms

None is a model. The estimator is run on:
- **Pools.** Main: partner on any other date. Beside it: partner on the same date (another window). The partner is always on the
  same circuit and in the same setup period as the reference (parameters per setup period stay, so a pass in another period is
  not the same input to the model). The partner-as-predictor column is read only on the sub-pool "other date, fit dates only"
  (partner on a fit date of the reference's rotation).
- **Tiers of matched inputs.** 1: steering and speed. 2: plus throttle and brake pressure. 3: plus gear and rpm.
- **Rungs.** 20, 15, 10, 7, 5%, cumulative (every pair within the tolerance). Disjoint bands (pairs whose tightest rung is that
  one) are reported beside them.

## Pairing (position and inputs only; yaw and the flag never select a pair)

1. Every reference window against every other window of the same circuit and setup period whose bounding box touches it.
2. The reference fixes are projected onto the partner's path (nearest point on its polyline). The overlap is the longest unbroken
   run of reference fixes within 3 m of that path and at least 6 m inside both ends of the partner's window, with the mapped
   position not running backwards. It must hold 38 fixes (1.5 s) and 60% of the reference window's fixes.
3. One alignment shift of the partner along its own path, -6 to +6 m in 0.5 m steps, chosen to minimise the steering mismatch
   over the overlap (inputs only; a model driven by time histories does not see a constant offset). The partner's signals are read
   at the mapped positions by linear interpolation (gear: nearest fix).
4. Mismatch over the whole overlap, RMS of the difference, as a share s of: steering, the reference turn's own steering RMS
   (whole window); speed, the mean speed over the overlap; throttle, full travel (1.0); brake, 50 bar; gear, share of fixes in a
   different gear; rpm, the mean rpm over the overlap.
5. A pair is within rung r in tier 1 if steering <= r and speed <= r/2; in tier 2 if also throttle <= r and brake <= r; in tier 3
   if also gear <= r and rpm <= r/2. Speed is held to half the share because lateral acceleration goes with speed squared: r/2 on
   speed is r on the tyres' working point, and on the same path the yaw rate moves one for one with speed.
6. Row and type come from the reference pass. A partner may be flagged or not.

## Estimator

- **Lead-in (forced reading).** Windows of a session are at least 1 s apart and the development files hold no samples between
  them, so the 1 s of lead-in cannot lie before the window. It is the first 25 fixes (1.00 s) of the overlap: matched, not scored.
  It also lets the model's start from the measured first yaw sample die away. Scored fixes are the rest of the overlap (13 or more).
  Sensitivity: every overlap fix scored.
- **Figure on a subset of fixes (forced deviation).** `merit.merit` takes whole windows only. `y1lib.figure` is the same formula
  (100 x mean over dates of RMSE / mean over dates of the RMS of the measured yaw) with squared error, fixes and measured yaw squared
  all summed over the scored fixes. It is checked against `merit.merit` on whole-window V1 (seven rows) in the run. The measured
  yaw RMS of the reference pass is the denominator everywhere, including the known-answer runs.
- **Weighting.** A reference window with K partners at a rung contributes each pair with weight 1/K, so every covered window counts
  once. Dates are the reference's dates.
- **Columns.** Partner's yaw as a predictor (P); P over root two (uncorrected floor F); V1 on the same fixes, with the reference's
  rotation parameters (its check-date prediction); known-answer bias B = the estimator with V1's simulated yaw in both passes (the
  partner simulated with the reference's rotation parameters), over root two; the same with the simple formula (fitted on the
  rotation's fit frame as `h.formula_fit` does); corrected floor = per date sqrt(max(MSE_P - MSE_known, 0) / 2), then the figure's
  date mean, with V1 and with the formula as corrector (dates clipped at zero are counted); "no corrector" is F.
  Side column, not used by the reading rule: residual transfer, half the mean square of (measured - V1) of the reference minus
  (measured - V1) of the partner. If the non-repeating part is independent of the mismatch, it and F are both upper estimates of the
  floor; the quadrature-corrected value has no guaranteed sign of error.
- **Intervals.** 5 to 95% over 2,000 resamples of the reference dates, `numpy.random.default_rng(814)`. Partner dates are not
  resampled.
- **Counts.** "Pairs" are distinct unordered pairs. A rung holds for a row with 200 pairs on 15 reference dates.
- **Coverage.** Share of the row's windows that are the reference of at least one pair, and share of its fixes scored. No all-turns
  figure unless the gripping and the sliding row both have 80% of their windows.

## Reading rule (validation's, applied unchanged)

"Unreachable: only if, within a type, the floor changes by under 0.3 over the two tightest rungs that still hold 200 pairs on 15
dates, corrected and uncorrected alike, and those plateaus put in the grid give all turns above the milestone. Reachable within
the rules: only by an actual predictor on allowed inputs at or below it on check dates. Otherwise open." "The gripping row is read
by the same rung rule. A row with no plateau enters the grid at zero error (`r4/m4-validation/zero_slide.txt`)." So 10% closes only
at a gripping plateau of 10.7 or more; the gripping plateau alone cannot close 12%.
"The partner predictor knows the corner, which the rules forbid: it counts as 'reachable by a corner-aware predictor', and only
with partners from the rotation's fit dates."

My readings where the text leaves a choice (stated now, not changed later):
- Rows read: gripping gentle, gripping medium, gripping near limit, unflagged direction changes, gripping. Main case: other date,
  tier 1, scored after the lead-in, with the shift.
- "Corrected" in the plateau test is the V1 corrector. "Uncorrected" is F. Rungs are the cumulative ones.
- The three "intercepts" of the 0.5 rule are F, the V1-corrected and the formula-corrected value at each of the two tightest rungs
  that hold (the extrapolation to zero mismatch is not carried). If they differ by more than 0.5 at either rung, "the test has
  failed for that row": the row has no plateau and enters the grid at zero error.
- A row with fewer than two rungs that hold is open.
- My addition: the value of a plateau is the smallest of the three values over its two rungs (it cannot overstate a floor among
  the values defined here).
- **Grid units.** The grid's gripping levels are whole-row values where V1 is 12.4. A floor measured on the covered, scored fixes
  is put in the grid as (V1's whole-row value for that row) x floor / (V1 on the same fixes); the raw value is reported beside it.
- Closure is read on point values; I also say whether the lower end of the interval clears the level.
- Runs of 0.3 s or more: the number of the 136 with a twin at each rung; "no floor available" unless the row holds at two rungs.

## Predictions

**Validation's (quoted; not mine).** "Validation predicts (other-date pairs, on the same fixes as the model): gentle 9 to 11,
medium 8.5 to 10, near limit 7.5 to 9.5, unflagged direction changes 8 to 10, gripping 8 to 10. Validation's kill: a gripping
plateau under 7 (then 9 is not excluded and 10 stays open), or over 11 (then gripping cannot help, and 12 needs sliding at about
16 to 19)."

**Mine (written after the 200-turn debugging run), other date, tier 1, at the tightest rung that holds, raw units
(percent of the measured turn rate on the scored fixes):**

| Row | Uncorrected F | Corrected with V1 | Tightest rung I expect to hold |
|---|---:|---:|---|
| Gripping gentle | 9.5 to 13 | 6.5 to 10 | 20% or none |
| Gripping medium | 9 to 11 | 6 to 8.5 | 15% |
| Gripping near limit | 8.5 to 10.5 | 6 to 8.5 | 15% or 10% |
| Unflagged direction changes | 9 to 11.5 | 5 to 8 | 20% or none |
| Gripping | 9 to 11 | 6 to 8.5 | 10% |

- Formula-corrected below V1-corrected by 0.5 to 2.5. Residual transfer for gripping 7 to 9. V1 on the same fixes 9.5 to 12.5.
- **Reading.** In every row with two rungs that hold, the three correctors differ by more than 0.5, so the test fails for that row;
  and F changes by more than 0.3 between those two rungs for gripping. No row is a plateau; every row is open; the gripping row
  enters the grid at zero; Y1 closes no milestone. In grid units the uncorrected gripping value is 11 to 14 and the corrected 8 to 11.
- Same date against other date: F for gripping lower by 0.5 to 2 at the same rung.
- Tiers, on the same reference windows, gripping, at the tightest rung where the higher tier holds: adding throttle and brake
  changes the corrected floor by between -0.6 and 0; adding gear and rpm by between -0.2 and +0.2 more.
  Reading fixed now: "lowers it" if the change is below -0.3 with its 5 to 95% interval below zero, corrected and uncorrected
  alike; "does not" if both intervals lie inside -0.3 to +0.3; otherwise "not resolved".
- Coverage: the sliding row under 80% of its windows at every rung, so no all-turns figure. Runs of 0.3 s or more: fewer than 14
  of the 136 have a twin at 20%, none at 10%: no floor available.

**Kill of my prediction:** any read row is a plateau under the rule; or the gripping value at the tightest rung that holds is
outside 8.5 to 11.5 uncorrected or outside 5.5 to 9 corrected with V1.
Validation's kill is read as written: it needs a gripping plateau. Without one, neither its prediction nor its kill is decided,
and the report gives the values beside its ranges for information.

## Seeds

No fit. V1: the saved seed-814 fits `r2/z3/eval/V1_r{k}_814.pkl` (`["xs"]`), re-simulated with `data/candidate.py`'s `A`.
Bootstrap seed 814. The order in which pairs are evaluated (rng 0) does not affect any number.

## Checks and tables the report will give

1. V1 re-simulated on check dates through `merit.merit`: must reproduce 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4; the replica
   against `merit.merit`; the seven rows plus runs of 0.3 s or more (136), runs of 0.12 to 0.3 s (252) and direction changes with
   and without flagged turns, each with turns, dates, the pooled value and its interval.
2. Main table, other date, tier 1: per rung and row (the seven rows where allowed, the two run rows, direction changes with and
   without flagged turns, gripping by type): pairs, windows, dates, coverage of windows and of fixes, P, F, known-answer bias and
   corrected floor with V1 and with the formula, residual transfer, V1 on the same fixes, each level with its interval, the pooled
   values, P minus V1 paired by date with its interval, dates clipped.
3. The reading-rule table per row, raw and in grid units; the same for the same-date pool and for tiers 2 and 3.
4. The sub-pool "other date, fit dates only" for the partner-as-predictor reading.
5. Disjoint bands. Which criterion drops pairs at each rung.
6. Tiers on the same reference windows: change of F and of the corrected floor from tier 1 to 2, 2 to 3 and 1 to 3, with intervals.
7. Sensitivities: every overlap fix scored (read rows); no alignment shift (gripping); any overlap of 1.5 s or more without the 60%
   rule (gripping).
8. The grid: what the reading means for 14, 12 and 10, and, labelled as conditional on values that are not plateaus, the all-turns
   figure and the sliding level each milestone would need with gripping at the measured values.

Model-arm checks of the common brief (gate, bounds, starts, extremes, confusion table) do not apply: there is no model arm.
