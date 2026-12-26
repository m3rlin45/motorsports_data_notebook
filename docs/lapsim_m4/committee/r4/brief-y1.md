# Y1: the floor from repeat passes (4 workers)

**Question.** What part of the measured yaw rate does not repeat between two passes of the same piece of track with the same
inputs? Half the mean squared difference is error no model driven by those inputs can remove.

**Sources.** `r4/m4-validation.md` section 3 (the protocol to follow, steps 1 to 6, including the reading rule in step 5),
`r4/m4-physics.md` section 6 (correctors and input sets), `r4/m4-numerics.md` section 3 "Floor" and its replicate-lap table.
Their pilots: `r4/m4-validation/twins.py`, `r4/m4-physics/d05_matched.py`, `r4/m4-numerics/checks3.py` (read, do not reuse blindly).

**Do.**
1. Pairs chosen on position and inputs only, never on yaw; row and type from the reference pass; other-date pairs are the main
   case, same-date pairs beside them. Position (`x`, `y`) is used to pair passes only.
2. Match whole input histories over the overlap and 1 s of lead-in: steering and speed; then with throttle and brake; then with gear
   and rpm. Tolerance ladder as a share of the turn's own steering RMS: 20, 15, 10, 7, 5%.
3. Per type and for gripping, on the same fixes and in the figure's date mean: the partner's yaw as a predictor, that value over
   root two, and V1 on the same fixes.
4. Known answer: run the estimator with V1's simulated yaw in place of the measurement in both passes (true floor zero); report the
   floor with and without that bias removed in quadrature. Repeat the correction with the formula and with no corrector; if the
   three intercepts differ by more than 0.5 say the test failed.
5. Coverage per row; no all-turns figure where a row has under 80% of its windows; intervals by resampling dates.
6. Runs of 0.3 s or more: report how many have a twin at each rung; say "no floor available" if they do not.

**Header must state** your predicted gripping floor by type (other-date pairs) and apply validation's reading rule unchanged:
unreachable only on a plateau (change under 0.3 over the two tightest rungs that still hold 200 pairs on 15 dates, corrected and
uncorrected alike).

**Deliver.** Floor by type and for gripping, each as plateau or "open"; what that means for 14, 12 and 10 through the grid in
`r4/m4-validation/levels.txt`; whether adding throttle and brake, then gear and rpm, to the match lowers it (evidence for the
owner's input decision). No candidate arm.

## Amendments after the authors' wording sign-off (these override the text above)

- Item 3: "The partner predictor knows the corner, which the rules forbid: it counts as 'reachable by a corner-aware predictor', and
  only with partners from the rotation's fit dates."
- Item 4: "The corrected value has no guaranteed sign of error, because V1's sensitivity to mismatch is not the car's." The 0.5 rule
  ends "the test has failed for that row".
- **Reading rule, whole (validation step 5):** "Unreachable: only if, within a type, the floor changes by under 0.3 over the two
  tightest rungs that still hold 200 pairs on 15 dates, corrected and uncorrected alike, and those plateaus put in the grid give all
  turns above the milestone. Reachable within the rules: only by an actual predictor on allowed inputs at or below it on check dates.
  Otherwise open." "The gripping row is read by the same rung rule. A row with no plateau enters the grid at zero error
  (`r4/m4-validation/zero_slide.txt`)." So 10% closes only at a gripping plateau of 10.7 or more; the gripping plateau alone cannot
  close 12%.
- **Validation's prediction and kill (H3):** "Validation predicts (other-date pairs, on the same fixes as the model): gentle 9 to 11,
  medium 8.5 to 10, near limit 7.5 to 9.5, unflagged direction changes 8 to 10, gripping 8 to 10. Validation's kill: a gripping
  plateau under 7 (then 9 is not excluded and 10 stays open), or over 11 (then gripping cannot help, and 12 needs sliding at about
  16 to 19)."
- Physics's figure for flagged turns paired with flagged turns selects on the gyro's flag; it is not a floor.

