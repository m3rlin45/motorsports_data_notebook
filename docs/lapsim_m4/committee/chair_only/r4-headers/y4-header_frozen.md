# Y4 frozen header: rear side force reduced by measured driven-wheel slip

Experimenter Y4 (m4-y4), round 4, commit 81f33cfaea31, 6 worker processes. Written before any scored run and not edited
afterwards; changes of plan go in `r4/exp-y4.md`. Briefs read: `cycle2.md`, `charter.md`, `r4/brief.md`, `r4/slate.md`,
`r4/experimenter-brief.md`, `r4/brief-y4.md`, the three `r4/kill-sign-*.md`, `r4/m4-numerics.md` (H1, section 4),
`r4/m4-physics.md` (section 3), `r4/m4-validation.md` (section 4).

## Done before this header (no merit number, no check date)

- `peek.py`: layout of the data files.
- `dbg_inputs.py` and `dbg_model.py` on one draw of 192 turns of rotation 1's fit frame (`h.draw(fit1, 16, 4)`): rpm, gear,
  speed and pedals around gear changes; the module against the harness with s0 = 1e9 (largest difference of the state arrays
  0.0 on 192 turns, both calibrations); one start run for 6 evaluations to see that s0 moves. Outputs `out_dbg_*.txt`.
- What that showed and this header fixes: the gear channel reads 0 for about 1 s around every shift (11% of fixes; no
  gear-to-gear step without a 0 between). At light throttle rpm / speed differs by setup period by up to 6% in a gear.

## Mechanism (numerics H1)

The replay infers drive force from recorded speed; spinning wheels do not accelerate the car, so the model sees no rear demand
when the rear tire is used up. Engine rpm and gear against speed give the slip. The rear's side force and cornering stiffness
are scaled by k = 1 / sqrt(1 + (slip / s0)^2), with one new fitted value s0, the same for all setup periods.

## Model and signal (module `r4/y4/y4.py`, frozen with this header)

- Scaling the rear's side-force limit and stiffness by the same k scales its side-force curve by k: the module multiplies the
  rear axle's side force by k. Nothing else differs from `data/harness.py` (the three jitted functions are copied with that one
  line; `harness.run` and `harness.prepare` are rebound in process; `data/` is not edited). The formula is used as the brief
  writes it: negative slip cuts the rear as much as positive slip.
- slip = (rpm / speed) / ratio(gear) - 1. A fix is live if gear >= 1, rpm > 1500, speed > 8 m/s, a ratio exists and the gear
  channel last changed 0.3 s ago or more. Any other fix takes the slip of the last live fix while that fix is at most 0.3 s
  old, then 0 (k = 1, which is V1). The gear is never inferred from rpm / speed. Slip is interpolated between fixes to the
  integration grid like speed and steering. Nothing reads ahead; a window starts with no memory of an earlier gear change.
- Calibration fixes ("light throttle"), chosen from inputs only: live as above, also 0.3 s before the next gear-channel change,
  throttle < 0.3, brake < 1 bar, |d speed / dt| < 0.15 g.
- **Calibration (i):** ratio = median rpm / speed per setup period and gear over the calibration fixes of the rotation's fit
  dates. Cells under 50 fixes: the gear's median over all fit dates; under 50 again: no ratio.
- **Calibration (ii):** ratio = median rpm / speed per session and gear over that session's own calibration fixes (all its
  development windows). Cells under 50 fixes: calibration (i)'s ratio times the session's median of rpm / speed over
  calibration (i)'s ratio (if the session has 50 such fixes, else times 1).

## Arms, fit, seeds

- **V1** re-simulated through the module with s0 = 1e9 from its saved fits (`r2/z3/eval/V1_r{k}_814.pkl`). Known answer, run
  first: per-turn squared errors equal the saved ones and the rows are 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4. If not,
  nothing else is run.
- **Y4-i** and **Y4-ii**: the model above with calibration (i) or (ii). Both use rpm and gear (tier T2), so both are evidence
  for the owner. **There is no named candidate arm.** The kill is judged on Y4-ii; Y4-i is reported beside it.
- Fit: V1's procedure. `h.draw(fit_df, 40, 814)`, options `c.A`, rear grip 2.0 and rear stiffness 35 pinned, score loss
  (`c.score_labels`), 200 evaluations, eight starts = `candidate.pinned`'s eight for V1 (ratio 12 / 16, delay 0.05 / 0.10,
  front grip 1.15 / 1.40) with s0 started at 0.04 or 0.12 by the parity of the three levels (each axis balanced against s0).
  Bounds of s0: 0.005 to 2.0. Selected fit: the start with the lowest objective. Rotations 1, 2, 3. Seed 814 only.
- Order: known answer; then the 48 starts (2 calibrations x 3 rotations x 8) on 6 processes; then one evaluation per fit on
  its check frame (simulated yaw and sideslip per fix; the four +-10% changes) and on its fit frame (extremes).

## Predictions and kill

Rows are `merit.merit` on the check dates of the three rotations together (7,668 turns, 27 dates).

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding |
|---|---:|---:|---:|---:|---:|---:|---:|
| V1 | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 |
| Numerics predicts | 13.8 to 15.2 | 11.2 to 11.6 | 11.0 to 11.4 | not stated | 19 to 21 | 11.5 to 12.0 | 28 to 33 |
| Y4 (mine), for Y4-ii | 16.7 to 17.3 | 11.2 to 11.6 | 11.0 to 11.4 | 12.5 to 13.0 | 23.5 to 24.9 | 12.0 to 12.5 | 37.5 to 40.5 |

- **Kill (numerics, as signed):** on Y4-ii, sliding above 36 after the fit; or the gain below 0.95 on gripping fixes with
  positive slip over 2%, check dates of the three rotations pooled, gain = sum of model yaw x gyro yaw over sum of gyro yaw
  squared. Either limb fires it. Sliding between 33 and 36 misses the prediction and does not fire the kill. The cut uses
  live fixes of gripping turns with calibration (ii)'s slip; V1's gain is computed on the same fixes (numerics: about 0.94).
- **Physics's rival (as signed):** "one of two failures and nothing between them: the rear is cut too little to saturate and
  sliding stays at 38 to 40 (its H4), or it is cut enough and there are false slides or spins on gripping turns (its section
  3)." Read here as: (a) sliding at 38 or above; or (b) at the fitted values the frozen flag fires on the simulated yaw of
  more than 73 gripping turns (1% of 7,280) beyond V1's count, or any gripping turn has |sideways speed| > forward speed.
- **Mine, before the run:** the fit will choose an s0 that trims the rear on driven gripping fixes and stops short of
  letting it go, because the score loss is carried by gripping turns and a rear that lets go spins. So: physics's failure (a).
  Sliding 37.5 to 40.5 (the kill's first limb fires); runs of 0.3 s or more within 2.5 of V1; the kill's gain rises from
  V1's to 0.95 to 0.98 (second limb does not fire); s0 between 0.06 and 0.30 in every rotation and calibration, not at a
  bound; hits on under 10% of the 388 sliding turns; false alarms on under 0.5% of gripping turns; no extreme on a gripping
  turn at the fit; Y4-i's sliding row within 1.0 of Y4-ii's. I make no prediction about the agreement of the starts.
- **Which view the result supports (rule fixed now):** numerics if Y4-ii's sliding is 36 or below, the gain is 0.95 or
  above and physics's (b) does not hold. Physics if (a) or (b) holds. Sliding above 36 and below 38 without (b): numerics's
  kill fires and physics's stated range is missed; reported as such.

## Tables I will report (Y4-i, Y4-ii and V1 side by side, same code)

1. The seven rows; runs of 0.3 s or more and of 0.12 to 0.3 s (`merit.windows().counter_s`) with turns, dates, the figure's
   form (`merit._one` on the subset) and the pooled value 100 x sqrt(sum sse / sum yaw^2); direction changes with and without
   flagged turns. Each level with a 95% interval, and the paired difference against V1 on the same turns with its interval:
   bootstrap over the 27 dates, 2,000 resamples, `np.random.default_rng(4)`, percentiles 2.5 and 97.5.
2. The gate: per-date RMSE of the model minus the simple formula's (formula refitted on each rotation's fit frame), deg/s,
   mean and standard error over check dates, four types, limit +0.25; direction changes with and without flagged turns.
3. Fits: s0 and every other value per rotation and calibration; the eight starts (objective, s0, evaluations, status); starts
   within 1% of the best; ranges over the best three (`candidate.spread`); values at bounds (`h.at_bounds`).
4. Extremes (|sideways speed| > forward speed) and nonfinite runs at the fit and with ratio and front grip x0.9 and x1.1,
   split by gripping and sliding, check frames and fit frames. The sliding row under each of the four changes; a move of
   more than 3 is reported as a fit on a cliff.
5. Confusion table: the frozen flag (|steering| > 20 deg, |yaw| > 8 deg/s, opposite signs, 0.12 s or more) on the simulated
   yaw at the fixes. Measured onset = first fix of the longest measured run. Sliding turn: hit if a simulated run of 0.12 s or
   more starts within 0.5 s of the measured onset (onset error = simulated minus measured start, nearest such run), else miss.
   Gripping turn with any simulated run of 0.12 s or more: false alarm. Also the largest simulated sideslip angle by group.
6. The kill's gain, with bands of slip (2 to 5%, 5 to 10%, over 10%) and the same for negative slip.
7. Slip itself: zero check per check session at the calibration fixes, both calibrations (median slip per session and per
   session and gear; its 5 to 95% scatter inside a session); share of live fixes overall and in the second before the measured
   onset of runs of 0.3 s or more; sources of the ratio (cell, fallback, none); how deep the cut goes (share of fixes with
   k under 0.9, 0.7 and 0.55, by gripping and sliding).
8. Sliding turns split by the largest live slip (calibration ii) in the second before the measured onset: over 5%, 5% or
   under, no live fix; the figure's form and the pooled value for each arm.

## Not done

No held-out or chronological score, nothing from `chair_only/`, no fold 5 or 9, no edit to `data/` or r1 to r3, no tracked
file changed, no commit. No other slip formula, no positive-only variant, no other seeds, no tuning of the rules above after
a scored run.
