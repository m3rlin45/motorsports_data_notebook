# Experiment X5 (round 1): two cheap profiles, timing and rear stiffness

Experimenter x5. Worktree m4-x5 at commit 81f33cfaea31, harness `committee/data/harness.py` unedited, no code change (both arms
are expressed through `expand`, so there is no patch). This header was written on 2026-12-25 before any run and is not edited afterwards.

## 1. Header (frozen)

### Slate text (copied)
- (i) Timing, from numerics H5, validation H4 and physics H4. At the rotation's control fit: delay scanned from 0.02 to 0.20 s in
  steps of 0.02, RMSE by setup and type on fit turns. Then a fit with one delay per gyro installation (A; B and C together) through
  `expand`, against the control. Predictions: per-setup best delays differ by at least 0.05 s between A and C; A's training RMSE falls
  3 to 5%; bound hits and gentle bias unchanged. Kill: delays within 0.02 s, or A improves under 1%.
- (ii) Rear stiffness, from numerics H2. Rear stiffness fixed at 30, 45, 60, 90, 130, 200, 250 (front stiffness bound raised to 150),
  the rest refitted, under the shipped law; repeat the three best points with a 2.5 ms step. Prediction: minimum between 55 and 110,
  higher again by 250 by at least 0.5%. Kill: loss at 200 more than 2% below the loss at 45 and still falling.
  Mind the integrator: at 5 ms it is unstable for a rear stiffer than about 40.8 times speed (326 per radian at 8 m/s).

### Mechanisms under test
- (i) The gyro is shifted to the GPS clock per installation (A; B and C share one) and the steering is not, so one shared model
  delay is a compromise that mistimes setup A. Primary number: fall of setup A's training RMSE with one delay per installation,
  predicted 3 to 5% (physics); second number: scanned best delay of A minus C, predicted at least 0.05 s (validation).
- (ii) With stiffness proportional to load the model's balance swings with braking and power, and the fit raises both stiffnesses
  until the rear one hits its bound of 45. Primary number: rear stiffness at the profile's lowest training loss, predicted
  between 55 and 110 (numerics), with the loss at 250 at least 0.5% above that minimum.

### Groups, seeds, control
- Data: `h.dev()` (train(5) without fold 9's dates). Rotations 1, 2, 3 of the protocol (check groups {0,1,6}, {2,3}, {4,8}); all
  three are run for both parts. Fit turns: `h.draw(fit_df, 20, 814)`, 20 turns per setup and type (240 turns). Draw seed 814 only.
- Control: the slate's standard fit, `h.fit(draw, h.SHIPPED)`: 8 stable starts, tanh, pooled squared error, shipped bounds,
  `max_nfev` 100, 5 ms step. Rotation 1 must give loss 3.335, rear grip 2.000, rear stiffness 45.000; if not, I stop and report.
- Simple formula for the check tables: `h.formula_fit(fit_df)` per rotation.

### Definitions fixed now
- "Loss", "training RMSE": pooled yaw-rate RMSE in deg/s over all samples of the named turns of the 240-turn draw (the fit's own
  objective). Setup A's training RMSE is over the draw's 80 setup-A turns. Percent changes are of RMSE. The same numbers over the
  whole fit frame of the rotation (every turn of the two fit groups) are given alongside, labelled "fit frame"; verdicts use the draw.
- Scan: every parameter at the control's best start except the delay, set to 0.02, 0.04, ..., 0.20 s for all setups. "Best delay"
  of a setup (or setup and type) is the grid value with the lowest pooled RMSE; a best value at 0.02 or 0.20 is reported as "at scan
  edge" and the scan is not extended. A three-point parabola through the grid minimum is reported next to it, for information only.
- Two-delay arm: theta = [ratio, delay A, delay B and C, rear grip, rear stiffness, front grip and stiffness per setup]; the same 8
  stable starts with 0.075 s in both delays; both delays bounded 0 to 0.3 s; everything else as the control. One change.
- (i) verdicts per rotation. "Delays differ by at least 0.05 s": scanned best delay of A minus that of C is 0.05 s or more.
  "A falls 3 to 5%": 1 - (A's training RMSE in the two-delay fit / in the control) is between 3.0% and 5.0%; a fall above 5% is
  reported as "not met, larger than predicted". "Bound hits unchanged": the same parameters lie within 0.5% of a bound in the
  two fits. "Gentle bias unchanged": the per-date paired difference (two-delay minus control) of the gentle steady bias on check
  dates is inside two standard errors in that rotation; the pooled difference over the three rotations is also read by the
  protocol's rule (beyond two standard errors and same sign in at least two rotations means changed).
- (i) kill, read both ways and reported separately: (K1) scanned best delays of A and C within 0.02 s of each other, or fitted
  delays of the two installations within 0.02 s; (K2) A's training RMSE improves by under 1%.
- (ii) arm: rear stiffness is not a parameter but a constant; theta = [ratio, delay, rear grip, front grip and stiffness per
  setup]; front stiffness upper bound 150, all other bounds shipped. The slate does not say how many starts per point; 8 starts at
  21 points do not fit 4 cores in an hour, so I use the two starts the slate gives X1 and X3 profiles: (s1) the stable-grid start
  that produced the control's best fit, and (s2) the solution of the neighbouring grid point nearer 45 (chain 45 to 60, 90, 130,
  200, 250 and 45 to 30; at 45, s2 is the control's best solution). The point at 45 is not the control (front bound differs); both
  are reported. A point's loss is the lower of its two starts.
- (ii) repeat: per rotation the three grid values with the lowest 5 ms loss, refitted with `step=0.0025` from the same two starts
  as their 5 ms fits. Also every 5 ms solution re-evaluated at 2.5 ms without refitting, labelled exploratory.
- (ii) verdicts per rotation. "Minimum between 55 and 110": the lowest-loss grid value is 60 or 90. "Higher again by 250 by at
  least 0.5%": loss at 250 is at least 1.005 times the profile's lowest loss. Kill: loss at 200 is below 0.98 times the loss at 45,
  and the loss at 250 is below the loss at 200.
- Integrator: for each point I report how many fit turns and check turns have a speed below (rear stiffness / 40.8) m/s, and any
  nonfinite or extreme output; nonfinite output is rejected and reported.
- Across rotations: a prediction is "met" only if it holds in all three rotations; otherwise "not met" with the count. A kill
  "fired" if it holds in two or more rotations; one rotation is reported as "fired in 1 of 3".
- Run order and stop rule: controls; scans; two-delay fits; 5 ms profile; 2.5 ms repeats; tables. Budget 4 processes, about 60
  minutes of wall time; if time runs out I stop in that order and list what was not run.
- Protocol tables (starts, bound hits, extremes with 10% changes by speed drop, steady bias averaged within date then over dates,
  per-date paired differences on check dates) are produced for the control and the two-delay fit in every rotation, and in
  compact form for the profile; full tables are in `r1/x5/`.

---
(End of frozen header. Everything below was written after the runs.)
