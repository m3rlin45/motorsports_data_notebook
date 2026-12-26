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

## 2. Verdicts

Control check: rotation 1's control gives loss 3.335 on all 8 starts, rear grip 2.000, rear stiffness 45.000. Reproduced.
R1, R2, R3 are the protocol's rotations. "Draw" is the 240 fit turns, "fit frame" every turn of the two fit groups.

| Prediction or kill (source) | R1 | R2 | R3 | Verdict |
|---|---|---|---|---|
| (i) Scanned best delay, A minus C, at least 0.05 s (validation) | 0.08 s | 0.12 s | 0.10 s | **Met** (3 of 3; fit frame 0.06 / 0.10 / 0.12) |
| (i) A's training RMSE falls 3 to 5% with one delay per installation (physics) | 1.34% | 2.93% | 1.52% | **Not met** (0 of 3, smaller than predicted; fit frame 1.02 / 2.40 / 1.22%) |
| (i) Bound hits unchanged | same | same | same | **Met**: rear grip and rear stiffness at their upper bounds in both fits |
| (i) Gentle bias unchanged (two-delay minus control, check dates, deg/s) | -0.012 +/- 0.003 | -0.012 +/- 0.005 | -0.000 +/- 0.004 | **Not met by the frozen two-standard-error rule** (1 of 3; pooled -0.009 +/- 0.0025). The size is 0.01 deg/s on a bias of +0.43 / +0.99 / +0.81 |
| (i) Kill K1: delays within 0.02 s | scan 0.08, fit 0.040 | 0.12, 0.079 | 0.10, 0.063 | **Not fired** |
| (i) Kill K2: A improves under 1% | 1.34% | 2.93% | 1.52% | **Not fired** (fit frame in R1 is 1.02%) |
| (ii) Lowest loss between 55 and 110 (numerics) | at 130 | at 250 | at 200 | **Not met** (0 of 3) |
| (ii) Loss at 250 at least 0.5% above the minimum | +0.08% | 0.00% | +0.01% | **Not met** (0 of 3) |
| (ii) Kill: loss at 200 more than 2% below loss at 45 and still falling | -3.13%, rising (+0.06% to 250) | -4.20%, falling (-0.04% to 250) | -1.54%, rising (+0.01%) | **Fired in 1 of 3** (R2), so not "fired" by the frozen two-rotation rule |

No nonfinite output anywhere. Every fit stopped on its tolerance (status 2), none at the 100-evaluation budget.

## 3. Results

### 3.1 Control and two-delay fits (loss = pooled RMSE on the draw, deg/s; delays in s; stiffness per radian)

| Rot | Arm | Loss | Starts at that loss | Other starts | Ratio | Delay (A; B and C) | Rear grip, stiffness | Front grip / stiffness A, B, C |
|---|---|---:|---:|---|---:|---|---|---|
| R1 | control | 3.3350 | 8 of 8 | none | 14.006 | 0.107 | 2.000, 45.000 | 1.266/27.8, 1.183/32.6, 1.346/23.8 |
| R1 | two-delay | 3.3243 | 7 of 8 | 1 at 3.508 (ratio 15.4, rear grip 1.82) | 14.035 | 0.138; 0.098 | 2.000, 45.000 | 1.272/27.8, 1.184/32.7, 1.346/23.9 |
| R2 | control | 3.5221 | 6 of 8 | 2 at 5.964 (ratio 9.4, rear grip 1.25) | 14.116 | 0.113 | 2.000, 45.000 | 1.140/33.6, 1.128/33.3, 1.309/24.2 |
| R2 | two-delay | 3.4805 | 5 of 8 | 3 at 5.87 | 14.148 | 0.172; 0.093 | 2.000, 45.000 | 1.150/33.7, 1.128/33.3, 1.313/24.3 |
| R3 | control | 3.9388 | 2 of 8 | 6 at 3.9583 (rear grip 1.948, front grip C 1.45) | 14.624 | 0.125 | 2.000, 45.000 | 1.174/32.7, 1.213/33.8, 1.311/26.3 |
| R3 | two-delay | 3.9165 | 2 of 8 | 6 at 3.9286 (rear grip 1.933) | 14.647 | 0.175; 0.113 | 2.000, 45.000 | 1.177/32.9, 1.212/33.9, 1.313/26.3 |

- Best three agree within 1% in all six fits (third above best: 0.00% in R1 and R2; 0.49% control and 0.31% two-delay in R3, where the
  third start is in the other basin). Spread over the best three: under 0.005 in every parameter in R1 and R2; in R3's control
  ratio 0.11, rear grip 0.05, front grip C 0.14, front stiffness C 1.7. Evaluations used: 8 to 77.
- Within 0.5% of a bound: rear grip (2.0) and rear stiffness (45) in every selected fit of both arms; nothing else.
- Every start with all parameters: `x5/tables/starts_*.csv` and `x5/fits.jsonl`.

### 3.2 Delay scan at the control fit (best delay in s: grid value, parabola in brackets; no setup-level best at a scan edge)

| Rot | Control delay | A, draw | B, draw | C, draw | A, B, C on the fit frame | RMSE at best delay against control delay, draw (A, B, C) |
|---|---:|---|---|---|---|---|
| R1 | 0.107 | 0.14 (0.138) | 0.12 (0.126) | 0.06 (0.069) | 0.14, 0.12, 0.08 | -1.4%, -0.4%, -2.1% |
| R2 | 0.113 | 0.18 (0.172) | 0.12 (0.120) | 0.06 (0.065) | 0.18, 0.10, 0.08 | -2.9%, -0.1%, -4.3% |
| R3 | 0.125 | 0.18 (0.175) | 0.14 (0.137) | 0.08 (0.090) | 0.18, 0.12, 0.06 | -1.5%, -0.2%, -1.8% |

B and C share a gyro installation and their best delays differ by 0.06 s in every rotation on the draw (0.04, 0.02, 0.06 on the
fit frame); A and B differ by 0.02, 0.06, 0.04 s. RMSE by setup, type and delay: `x5/tables/scan_r*_draw.csv`, `scan_r*_fit_frame.csv`.

### 3.3 Training RMSE by setup, control to two-delay (draw, deg/s; fall in %, fit-frame fall in brackets)

| Rot | A | B | C | All |
|---|---|---|---|---|
| R1 | 2.450 to 2.417, 1.34% (1.02%) | 4.414 to 4.431, -0.38% (-0.20%) | 3.081 to 3.055, 0.85% (0.71%) | 3.335 to 3.324, 0.32% (0.06%) |
| R2 | 3.388 to 3.289, 2.93% (2.40%) | 4.443 to 4.466, -0.53% (-0.07%) | 2.652 to 2.580, 2.69% (1.53%) | 3.522 to 3.481, 1.18% (0.88%) |
| R3 | 3.645 to 3.590, 1.52% (1.22%) | 4.791 to 4.808, -0.36% (+0.05%) | 3.383 to 3.347, 1.06% (1.97%) | 3.939 to 3.916, 0.57% (0.49%) |

### 3.4 Extremes, steady bias and check dates for the two arms (control / two-delay)

- Extremes at the fit: 0 on the draw, the fit frame and the check turns, all rotations, both arms. Ratio +10% and front grip -10%: 0.
  Ratio -10%: 1 turn (R1 control, fit frame). Front grip +10%: fit frame 5/5, 4/3, 9/7; check turns 3/4, 0/0, 11/10 (R1, R2, R3).
  Every front-grip one is in a window whose speed drop exceeds 15 m/s (at most 1 per table in the 15-20 bin, the rest over 20).
- Gentle steady bias on check dates, mean over dates +/- standard error (deg/s, positive = turns too much), all setups:
  R1 +0.43 +/- 0.20 / +0.42, R2 +0.99 +/- 0.22 / +0.97, R3 +0.81 +/- 0.14 / +0.81. By setup (control): R1 A +0.22, B +0.78,
  C -0.26 (1 date); R2 A +1.40, B +1.07, C +0.19; R3 A +0.88 (1 date), B +0.91, C +0.57. For the other types the all-setup bias
  changes by under 0.04 and the per-setup bias by at most 0.07 (R2: near limit A +0.63 to +0.70, direction change C -0.48 to -0.42); the
  table by type and setup with the formula's bias is `x5/tables/steady_bias_r*.csv`.
- Check-date yaw RMSE (deg/s, dates averaged equally) as control / two-delay / formula, and paired differences per date pooled
  over the 27 check dates (26 for near limit and direction change), mean +/- standard error, signs of R1 R2 R3:

| Type | R1 | R2 | R3 | Control minus formula | Two-delay minus control |
|---|---|---|---|---|---|
| Gentle | 1.386 / 1.388 / 1.355 | 1.508 / 1.503 / 1.098 | 1.326 / 1.298 / 0.956 | +0.245 +/- 0.087 (+++) | -0.008 +/- 0.011 (+--) |
| Medium | 2.127 / 2.102 / 2.145 | 2.054 / 2.034 / 1.939 | 2.289 / 2.241 / 1.973 | +0.113 +/- 0.086 (-++) | -0.029 +/- 0.012 (---) |
| Near limit | 3.024 / 2.990 / 3.378 | 2.859 / 2.850 / 3.041 | 2.838 / 2.802 / 2.983 | -0.245 +/- 0.074 (---) | -0.027 +/- 0.007 (---) |
| Direction change | 5.529 / 5.465 / 6.503 | 5.895 / 5.960 / 6.806 | 4.952 / 4.906 / 5.437 | -0.823 +/- 0.112 (---) | -0.020 +/- 0.020 (-+-) |
| All | 3.476 / 3.450 / 3.942 | 3.623 / 3.646 / 3.989 | 3.627 / 3.587 / 3.803 | -0.357 +/- 0.057 (---) | -0.013 +/- 0.009 (-+-) |

  By the protocol's rule the two-delay fit differs from the control on medium and near-limit turns (by 0.03 deg/s) and not on
  gentle, direction change or all turns. Gentle against the formula: margin plus two standard errors is +0.42 (control) and +0.41
  (two-delay). Per-rotation paired tables with sd and dates: `x5/analysis.txt`; per-date values: `x5/tables/check_per_date_r*.csv`.

### 3.5 Rear stiffness profile, shipped law, 5 ms (loss on the draw, deg/s; change against the point at 45)

| Rear stiffness | R1 | R2 | R3 | Front grip +10% extremes, fit frame / check (R1; R2; R3) | Check RMSE, all turns, minus control (pooled) |
|---:|---|---|---|---|---|
| 30 | 3.5413 (+6.19%) | 3.7306 (+5.92%) | 4.0739 (+3.43%) | 9/6; 2/0; 6/22 | +0.47 +/- 0.27 |
| 45 | 3.3350 | 3.5221 | 3.9388 | 5/3; 4/0; 9/11 | 0 |
| 60 | 3.2700 (-1.95%) | 3.4490 (-2.07%) | 3.9034 (-0.90%) | 3/1; 2/0; 4/3 | -0.11 +/- 0.04 |
| 90 | 3.2368 (-2.95%) | 3.4028 (-3.39%) | 3.8846 (-1.38%) | 1/0; 1/0; 3/1 | -0.15 +/- 0.04 |
| 130 | 3.2298 (-3.15%) | 3.3843 (-3.91%) | 3.8793 (-1.51%) | 1/0; 1/0; 13/4 | -0.15 +/- 0.04 |
| 200 | 3.2306 (-3.13%) | 3.3743 (-4.20%) | 3.8782 (-1.54%) | 1/0; 1/0; 39/8 | -0.12 +/- 0.06 |
| 250 | 3.2324 (-3.08%) | 3.3731 (-4.23%) | 3.8787 (-1.53%) | 1/0; 0/0; 41/9 | -0.11 +/- 0.06 |
| 2.5 ms refit at 130, 200, 250 | 3.2300, 3.2308, 3.2325 | 3.3845, 3.3745, 3.3733 | 3.8795, 3.8784, 3.8789 | | |

- The three lowest points are 130, 200 and 250 in every rotation. At 2.5 ms each loss is 0.0002 higher and the order is the same.
- The two starts of every point agree to four decimals (5 ms and 2.5 ms); 2 to 47 evaluations. The point at 45 equals the control.
- Along the profile the ratio rises (12.6 to 13.9 at 30; 14.0 to 14.6 at 45; 14.7 to 14.9 from 130 up) and the front stiffnesses
  follow the rear (at 250: A 62 to 88, B 78 to 82, C 48 to 50; largest value 87.5, none near the bound of 150).
- Rear grip stays at 2.000 at every point in R1 and R2 (1.996 at 250 in R1). In R3 it leaves the bound from 90 up: 1.961, 1.840,
  1.746, 1.723, and there the front-grip +10% extremes grow (table). No other parameter is within 0.5% of a bound.
- Extremes at the fit: 0 on the fit frame at all 21 points; on check turns 5 at 30 and 1 each at 130, 200, 250 in R3, 0 elsewhere.
- Integrator: the slowest turn in any frame is 11.3 m/s; 250 / 40.8 = 6.1 m/s, so no turn is under the stability speed for the
  rear or the front at any point. No nonfinite value.
- Check dates (protocol tables, compact): the paired difference against the control is negative in all three rotations for every
  type at every point from 60 up; gentle, pooled: -0.08 +/- 0.01 at 60, -0.13 +/- 0.02 at 90, -0.16 +/- 0.03 at 130, -0.18 +/- 0.03
  at 250. Gentle steady bias at 45, 130, 250: R1 +0.43, +0.21, +0.18; R2 +0.99, +0.80, +0.74; R3 +0.81, +0.72, +0.69.
  All columns: `x5/tables/profile.csv`.

## 4. What this does and does not show

- Timing. The three setups do have different best delays (A 0.14 to 0.18 s, B 0.12 to 0.14, C 0.06 to 0.08), and a fit with one
  delay per installation separates A from B and C by 0.04 to 0.08 s. The gain is smaller than predicted: 1.3 to 2.9% for A, 0.3 to
  1.2% overall, and about 0.03 deg/s on medium and near-limit check turns. Grouping by installation does not cover the gap between
  B and C, which is as large as the gap between A and B. Bound hits, extremes and the gentle result do not move; the starts still
  split between basins (table 3.1; in R1 one two-delay start leaves the best basin where no control start did).
- Rear stiffness. Past the bound of 45 the loss falls by 1.5 to 4.2% and is flat within 0.1% from 200 to 250 (within 0.35% from 130). There is no minimum
  between 55 and 110 and no rise by 250; in R2 the loss is still falling at 250, by 0.04% per step. The step size is not the cause.
  Raising the rear stiffness does not free the rear grip in R1 and R2; in R3 it does, with more front-grip +10% extremes.
- Not shown: where a minimum lies above 250, or whether there is one; anything on held-out dates; other draws (seed 814 only);
  the profile under any other load law; more than two starts per profile point; how close the stiff end is to the simple formula.

## 5. Exploratory

- Best delay by turn type on the draw varies more than by setup: gentle 0.02 to 0.10 s, medium 0.02 to 0.12, near limit 0.06 to
  0.16, direction change 0.06 to 0.20 (several gentle and medium cells of B and C are at the 0.02 edge, A direction change in R3
  at the 0.20 edge). Under the two-delay fit
  A's gentle training RMSE gets worse by 4.0 / 6.0 / 8.9% on the draw (0.7 / 3.8 / 4.5% on the fit frame) while its
  direction-change RMSE falls by 1.7 / 4.2 / 2.3%.
- All 21 profile solutions re-evaluated at 2.5 ms without refitting: each loss rises by 0.0001 to 0.0002, same minimum.

## 6. Nonblockers

- R1 scan, fit frame: one setup-C direction-change window (1,043 samples, Tsukuba, 2026-10-23) turns extreme at delays of 0.16 s
  and above at the control's other parameters, and C's fit-frame curve has a kink at 0.12 s. Not in the draw. Not investigated.
- The agreement check passes in R2 and R3 although 2 of 8 control starts end in a basin 69% worse (R2) and only 2 of 8 reach
  the best basin (R3).

## 7. Wall time and what was not run

- 30 minutes for all fits and tables on 4 single-thread processes, 2 more for the analysis; about 40 minutes with the header.
- This report is longer than the brief's 150 lines: the frozen header takes 72 and the protocol's tables were not cut.
- Everything in the slate's X5 was run on all three rotations. Not run: more than two starts per profile point (see header).
- No code change, so no patch. Left in `r1/x5/`: `driver.py` (all runs), `analyze.py`, `extra.py`, `look_data.py`, `driver.log`,
  `fits.jsonl` (every start), `raw/` (every result), `analysis.txt` (every table), `tables/`, `header-frozen.md` (the header as
  first written).
