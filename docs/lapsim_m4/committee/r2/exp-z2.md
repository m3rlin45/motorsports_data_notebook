# Experiment Z2 (round 2): a rule for the rear axle

Experimenter m4-x5. Worktree m4-x5 at commit 81f33cfaea31; `harness.py` and `candidate.py` unedited; no code change, so no patch.
This header was written on 2026-12-25 before any run and is not edited afterwards (copy: `r2/z2/header-frozen.md`).

## 1. Header (frozen)

**Slate (copied, with the amendments that rule).** Under A (`h.options(p=0.5, q=0.5)`) with the score-matched loss, rotations 1 to 3,
draw `h.draw(fit_df, 40, seed)`, seed 814, `max_nfev` 200, tanh, brake split and inputs as shipped.
- (i) Rear grip fixed at 1.6, 1.8, 2.0, 2.2, 2.5 with rear stiffness fixed at 35 (amendment): margins by type, extremes at +-10%.
  Reference: the A-score fit with everything free (shipped bounds) on the same draw.
- (ii) Rear stiffness fixed at 20, 25, 30, 35, 45, 60, 90, 130 (front stiffness bound 150), two chained starts per point, the rest
  refitted, rear grip fixed at 2.0; repeated at 25, 35, 45, 90 with rear grip fitted. Lowest three points repeated at 2.5 ms. Each
  point also reports its pooled RMSE on the draw. Check margins by type at 25, 35, 45. Judged on the fit's own objective on the
  rear-grip-2.0 profile.
- (iii) Rear grip 2.0, rear stiffness fitted with all stiffness upper bounds at 150; seeds 814, 815, 816.
- Predictions. Numerics: (N1) check RMSE of every type differs by under 0.03 between rear grip 1.8 and 2.5; (N2) no extreme at +-10%
  from 2.0 up, some at 1.6; (N3) stiffness profile lowest between 25 and 60 and within 1.5% from 27 to 60. Validation: (V1) with rear
  grip 2.0 no extreme at the fit or +-10% in 3 of 3; (V2) margins within 0.03 between 1.8, 2.0 and 2.2; (V3) with rear grip 2.0 the
  objective is within 1% of the reference's and all four margins within 0.03 of the reference's; (V4) with bounds at 150 rear stiffness
  under 100 and under twice every front stiffness in 3 of 3. Physics: (P1) loss within 1.0% of the profile's lowest from 30 to 60 in
  every rotation; (P2) loss at 130 less than 1.5% below the loss at 35 in at least two rotations.
- Kills. (K1) any +-10% extreme with rear grip 2.0: numerics, on any frame in any rotation; validation, in two or more rotations;
  both readings reported. (K2) a margin moving more than 0.05 between 1.8 and 2.2. (K3) loss at 130 more than 1.5% below the loss at
  35 in two rotations. (K4) a free fit above 100 or above twice a front stiffness in two or more rotations.
- Decision rule (fixed by the chair): rear stiffness is fitted under a raised bound only if (ii)'s objective at 20 and at 130 is each
  at least 0.5% above the profile's lowest in every rotation and (iii) lands below 81 in every rotation and seed; otherwise it is 35.

**Mechanism under test.** Rear grip above the spin wall and rear stiffness over a wide range barely change the fit, so both can be
set by rule: rear grip 2.0 clears the +-10% checks, and the objective does not ask for a rigid rear. Primary numbers: +-10% extremes
at rear grip 2.0 (predicted 0); largest move of a margin between 1.8 and 2.2 (predicted under 0.03); objective at 130 against 35
(predicted less than 1.5% lower); fitted rear stiffness under bounds of 150 (predicted under 100 and under twice the front).

**Groups, seeds, control.** `h.dev()`; rotations 1, 2, 3; draw seed 814 (815, 816 only in iii). Control checks before anything is
read: rotation 1 with rear grip 2.0 and rear stiffness 35 must give objective 2.6119 on 8 of 8 starts and ratio 15.71; rotation 1's
reference must give 2.5942 with rear grip 1.476 (`candidate.py`'s self-test); round 1's standard fit on rotation 1 must give 3.335.
If the first fails I stop and report.

**Definitions fixed now.**
- Objective: the score-matched loss on the draw (`rmse` of `c.fit`). "Loss" in (ii) is this objective. Pooled RMSE on the draw beside it.
- Margin: per-date paired difference of check-date yaw RMSE, model minus the formula of `h.formula_fit(fit_df)`, by turn type. Margins
  and differences between arms are read pooled over the 27 check dates (mean, standard error), with the three rotation means beside
  them. "Within 0.03" and "more than 0.05" apply to the pooled mean difference of each type; per-rotation values are reported.
- Extremes: `h.evaluate` on the whole fit frame and the whole check frame, at the fit and with ratio and front grip changed by 10%.
  K1 is read on (i)'s fit at rear grip 2.0; the same counts for (iii)'s fits and (ii)'s points are listed separately.
- Starts. Reference, (i) at 2.0 and (iii): the 8 starts of `c.fit`. (i) at 1.6, 1.8, 2.2, 2.5: two starts, because 8 at every point
  does not fit the budget: (s1) the grid start that gave the best fit at 2.0, (s2) the best solution of the neighbouring point
  nearer 2.0. (ii), rear grip 2.0: (s1) the same grid start with front stiffness at 0.75 of the point's rear stiffness, (s2) the
  neighbouring point's solution nearer 35; at 35, s2 is (i)'s solution at 2.0. (ii), rear grip fitted: (s1) the rear-grip-2.0 solution
  of the same point with rear grip started at 1.9, (s2) the reference's solution. A point's result is the lower of its starts.
  2.5 ms repeats: the three points of the rear-grip-2.0 profile with the lowest objective, same starts as at 5 ms.
- (N3) "lowest between 25 and 60": the lowest grid value is 25, 30, 35, 45 or 60 in every rotation; "within 1.5% from 27 to 60":
  highest over lowest objective among 30, 35, 45, 60 under 1.015 in every rotation (27 is not on the slate's grid; also given with 25).
- (V4), (K4): a rotation holds only if all three seeds hold; seed 814 alone is also given.
- Order and stop rule (chair): controls and reference; (i); (iii); (ii) rear grip 2.0; (ii) rear grip fitted; 2.5 ms repeats.
  8 single-thread processes. No new fit is started after 45 minutes of driver time; fits not started are listed as not run.

---
(End of frozen header. Everything below was written after the runs.)

## 2. Verdicts

Controls reproduced: round 1's standard fit 3.335 on 8 of 8 starts; rotation 1 with rear grip 2.0 and rear stiffness 35 gives 2.6119 on
8 of 8 starts, ratio 15.712; rotation 1's reference 2.5942, rear grip 1.476 (58 / 49 extremes at front grip +10%, as the self-test).
Everything in Z2 was run. R1, R2, R3 are the rotations; "pooled" is over the 27 check dates; +- is one standard error.

**Kills in one line.** K1, K2 and K3 did not fire. K4 (a free fit above twice a front stiffness in two or more rotations) fired on
the frozen all-seeds reading: R1 seed 816 at 2.16 times, R2 seed 814 at 2.27, R3 seed 815 at 2.008. On seed 814 alone it holds in R2
only and does not fire. No free fit is above 100. Which reading counts is the committee's call; both are in the table.

| Item | Result | Verdict |
|---|---|---|
| N1 check RMSE within 0.03 between rear grip 1.8 and 2.5 | largest pooled move +0.026 +- 0.004 (near limit); largest in a rotation 0.029 | **Met** |
| N2 no +-10% extreme from 2.0 up, some at 1.6 | 0 at 2.0, 2.2, 2.5 (and 1.8); at 1.6 one turn (R1 check frame, front grip +10%) | **Met**, the second clause by one turn |
| N3 profile lowest between 25 and 60 | lowest at 45 / 90 / 45 (R2's 90 is 0.06% below 60) | **Not met** (2 of 3) |
| N3 within 1.5% from 27 to 60 | range over 30 to 60: 0.13 / 0.78 / 0.17% (with 25: 0.42 / 1.37 / 0.52%) | **Met** |
| V1 rear grip 2.0: no extreme at the fit or +-10% | 0 on fit and check frames in R1, R2, R3 | **Met** (3 of 3) |
| V2 margins within 0.03 between 1.8, 2.0, 2.2 | largest move +0.018 +- 0.003 (near limit) | **Met** |
| V3 objective within 1% of the reference | +0.68 / +0.83 / +1.01% | **Not met** (2 of 3; R3 by 0.01 point) |
| V3 margins within 0.03 of the reference | gentle +0.039 +- 0.008 (R1 +0.007, R2 +0.062, R3 +0.061); near limit +0.026, direction change +0.016, medium -0.008 | **Not met** (gentle) |
| V4 bounds 150: rear stiffness under 100 | highest of nine fits 85.5 | **Met** |
| V4 under twice every front stiffness | seed 814: 1.56 / 2.27 / 1.66 times the lowest front (setup C); over all seeds one fit above in each rotation (2.16, 2.27, 2.008) | **Not met** (seed 814: 2 of 3; all seeds: 0 of 3) |
| P1 loss within 1.0% of the lowest from 30 to 60 | worst 0.13 / 0.84 / 0.17% | **Met** |
| P2 loss at 130 less than 1.5% below the loss at 35 | +0.26 / -0.50 / +0.33% | **Met** (3 of 3) |
| K1 +-10% extreme with rear grip 2.0 | none in (i), nor in (iii)'s nine fits, (ii)'s 24 points or the 2.5 ms repeats | **Not fired** (both readings) |
| K2 a margin moving over 0.05 between 1.8 and 2.2 | largest 0.018 | **Not fired** |
| K3 loss at 130 over 1.5% below the loss at 35 | 0 of 3 rotations | **Not fired** |
| K4 a free fit above 100 | none | **Not fired** |
| K4 a free fit above twice a front stiffness in two or more rotations | seed 814: R2 only. All seeds (the frozen reading): R1 seed 816, R2 seed 814, R3 seed 815 | **Fired by the frozen all-seeds reading (3 of 3); not fired on seed 814 alone (1 of 3)** |

**Decision rule.** (ii) at 20 is +1.26 / +2.65 / +1.46% above the lowest (holds); at 130 it is +0.29 / +0.02 / +0.37% (fails, under
0.5% in every rotation); (iii) is not below 81 everywhere (81.1 in R1 seed 816, 85.5 in R2 seed 814). The rule gives: **rear stiffness is 35**.
The rule's 35 stands beside K4 and does not answer it: the slate attaches "no candidate from this family" to K4.

## 3. Results

### 3.1 Reference and (i): rear grip fixed, rear stiffness 35 (objective on the draw, deg/s; margins pooled, deg/s)

| Arm | Objective R1 / R2 / R3 | Above reference | Front grip +10% extremes, fit / check frame (R1; R2; R3) | Gentle | Medium | Near limit | Direction change |
|---|---|---|---|---:|---:|---:|---:|
| Reference (all free) | 2.5942 / 2.6480 / 2.5896 | | 58/49; 145/70; 454/257 | -0.053 | -0.190 | -0.448 | -0.840 |
| 1.6 | 2.5997 / 2.6603 / 2.6047 | 0.21 / 0.47 / 0.58% | 0/1; 0/0; 0/0 | -0.027 | -0.193 | -0.448 | -0.837 |
| 1.8 | 2.6072 / 2.6661 / 2.6114 | 0.50 / 0.68 / 0.84% | 0 | -0.019 | -0.196 | -0.433 | -0.831 |
| 2.0 | 2.6119 / 2.6701 / 2.6157 | 0.68 / 0.83 / 1.01% | 0 | -0.014 | -0.198 | -0.422 | -0.824 |
| 2.2 | 2.6150 / 2.6729 / 2.6185 | 0.80 / 0.94 / 1.12% | 0 | -0.010 | -0.199 | -0.415 | -0.821 |
| 2.5 | 2.6182 / 2.6758 / 2.6213 | 0.92 / 1.05 / 1.22% | 0 | -0.007 | -0.200 | -0.407 | -0.816 |

- Standard errors of the margins: gentle 0.050 to 0.057, medium 0.046, near limit 0.038 to 0.043, direction change 0.066 to 0.070.
  Gentle margin plus two standard errors: reference +0.048, rear grip 2.0 +0.098. At 2.0 by rotation: -0.192 / +0.100 / +0.121.
- Extremes at the fit, at ratio +-10% and at front grip -10%: 0 for every fixed-grip arm on both frames; the reference has 1 at ratio
  -10% (R3 check). No nonfinite value. Reference, R1, front grip +10% by speed drop (0-10, 10-15, 15-20, over 20 m/s): fit frame
  1, 6, 5, 46; check frame 7, 6, 1, 35.
- Reference fits: rear grip 1.476 / 1.407 / 1.369; rear stiffness 38.4 / 44.99 (the bound) / 38.3; 8 of 8 starts within 1%, none at
  the budget; over those starts rear stiffness ranges 35.8 to 38.8 in R1, and in R3 four starts end 0.28% higher (rear grip 1.40).
- Rear grip 2.0: ratio 15.71 / 15.30 / 15.41, delay 0.065 / 0.071 / 0.080 s, front grip 1.21 to 1.44, front stiffness 22.7 to 30.0;
  8 of 8 starts within 1% (equal to four decimals), every parameter within 0.5% over them, none at the budget, nothing at a bound.
  The two starts of each other arm agree to four decimals.
- Rear grip 2.0 minus reference, check RMSE per date, pooled: gentle +0.039 +- 0.008, medium -0.008 +- 0.003, near limit
  +0.026 +- 0.011, direction change +0.016 +- 0.011. From 1.8 to 2.5: gentle +0.012, near limit +0.026, direction change +0.014,
  medium -0.003; every step has the same sign in all three rotations.
- Gentle steady bias on check dates at 2.0 (mean over dates +- se): +0.06 +- 0.18 / +0.64 +- 0.15 / +0.55 +- 0.17 (reference -0.01 /
  +0.55 / +0.47). By setup: R1 A -0.22, B +0.27, C +0.39 (1 date); R2 A +0.87, B +0.66, C +0.26; R3 A +0.63 (1 date), B +0.80, C +0.03.

### 3.2 (iii): rear grip 2.0, rear stiffness fitted, all stiffness bounds 150 (stiffness per radian)

| Rot | Seed | Objective | Rear stiffness | Its range over the 8 starts | Front stiffness A, B, C | Rear over lowest front | Ratio |
|---|---|---:|---:|---|---|---:|---:|
| R1 | 814 | 2.6111 | 41.8 | 35.4 to 43.4 | 31.0, 34.3, 26.8 | 1.56 | 15.73 |
| R1 | 815 | 2.6524 | 51.8 | 51.4 to 51.8 | 35.6, 39.0, 30.0 | 1.73 | 15.55 |
| R1 | 816 | 2.6769 | 81.1 | 78.9 to 81.1 | 45.5, 53.3, 37.6 | 2.16 | 15.56 |
| R2 | 814 | 2.6562 | 85.5 | 84.5 to 85.5 | 57.3, 53.5, 37.6 | 2.27 | 15.32 |
| R2 | 815 | 2.7821 | 55.2 | 54.7 to 55.2 | 43.6, 42.7, 30.6 | 1.81 | 15.42 |
| R2 | 816 | 2.4932 | 70.9 | 70.3 to 70.9 | 52.8, 50.0, 35.6 | 1.99 | 15.51 |
| R3 | 814 | 2.6146 | 42.6 | 40.7 to 42.6 | 33.9, 34.4, 25.7 | 1.66 | 15.42 |
| R3 | 815 | 2.7416 | 65.3 | 64.7 to 65.3 | 46.2, 47.1, 32.5 | 2.008 | 15.44 |
| R3 | 816 | 2.7857 | 48.4 | 48.1 to 48.4 | 37.7, 38.4, 27.9 | 1.74 | 15.52 |

- All nine: 8 of 8 starts within 1% of the best (within 0.03%), none at the budget, no parameter at a bound, no extreme at the fit or
  at +-10% on either frame, no nonfinite value.
- Against rear stiffness 35 on seed 814 the objective is lower by 0.03 / 0.52 / 0.04%. Check RMSE, seed 814 minus fixed 35, pooled:
  gentle -0.025 +- 0.008, medium +0.008 +- 0.006, near limit +0.021 +- 0.010, direction change -0.019 +- 0.012, all turns -0.002 +- 0.007.
- Pooled margins for seeds 814 / 815 / 816: gentle -0.038 / -0.028 / -0.036, medium -0.190 / -0.188 / -0.185, near limit
  -0.400 / -0.404 / -0.388, direction change -0.844 / -0.835 / -0.835.

### 3.3 (ii): rear stiffness fixed, rear grip 2.0, front stiffness bound 150 (objective, change against the rotation's lowest)

| Rear stiffness | R1 | R2 | R3 | Pooled RMSE on the draw R1 / R2 / R3 | Gentle | Medium | Near limit | Direction change |
|---:|---|---|---|---|---:|---:|---:|---:|
| 20 | 2.6442 (+1.26%) | 2.7264 (+2.65%) | 2.6527 (+1.46%) | 3.6757 / 3.9783 / 3.8060 | +0.046 | -0.148 | -0.390 | -0.790 |
| 25 | 2.6221 (+0.42%) | 2.6942 (+1.43%) | 2.6281 (+0.52%) | 3.6708 / 3.9611 / 3.8021 | +0.014 | -0.180 | -0.418 | -0.805 |
| 30 | 2.6145 (+0.13%) | 2.6786 (+0.84%) | 2.6190 (+0.17%) | 3.6711 / 3.9519 / 3.8051 | -0.002 | -0.192 | -0.424 | -0.816 |
| 35 | 2.6119 (+0.02%) | 2.6701 (+0.52%) | 2.6157 (+0.04%) | 3.6733 / 3.9464 / 3.8099 | -0.014 | -0.198 | -0.421 | -0.824 |
| 45 | 2.6112 (lowest) | 2.6620 (+0.22%) | 2.6146 (lowest) | 3.6743 / 3.9389 / 3.8153 | -0.027 | -0.199 | -0.413 | -0.839 |
| 60 | 2.6125 (+0.05%) | 2.6578 (+0.06%) | 2.6161 (+0.06%) | 3.6769 / 3.9331 / 3.8182 | -0.036 | -0.194 | -0.398 | -0.850 |
| 90 | 2.6156 (+0.17%) | 2.6561 (lowest) | 2.6202 (+0.21%) | 3.6806 / 3.9294 / 3.8206 | -0.046 | -0.185 | -0.380 | -0.859 |
| 130 | 2.6187 (+0.29%) | 2.6567 (+0.02%) | 2.6244 (+0.37%) | 3.6838 / 3.9281 / 3.8234 | -0.053 | -0.176 | -0.367 | -0.862 |

- The last four columns are check margins pooled over 27 dates (se: gentle 0.049 to 0.062, medium 0.045 to 0.053, near limit 0.041 to
  0.049, direction change 0.066 to 0.073). Paired against 35: at 25 gentle +0.028 +- 0.007, medium +0.017 +- 0.006, near limit
  +0.004 +- 0.012, direction change +0.019 +- 0.011; at 45 gentle -0.013 +- 0.004, medium -0.002 +- 0.003, near limit +0.009 +- 0.007,
  direction change -0.015 +- 0.007. All turns: within 0.005 of 35 from 30 to 130.
- Both starts of every point agree within 0.00002, 2 to 10 evaluations, nothing at a bound, no extreme at the fit or +-10% on
  either frame at any of the 24 points, no nonfinite value.
- Pooled RMSE on the draw is lowest at 25 / 130 / 25 and moves by 0.35 / 0.84 / 0.56% between 25 and 130.
- 2.5 ms repeats of the three lowest points (R1 and R3: 35, 45, 60; R2: 60, 90, 130): every objective 0.0001 higher, same order.
- Rear grip fitted, at 25 / 35 / 45 / 90: objective R1 2.6123 / 2.5947 / 2.5957 / 2.6102, R2 2.6858 / 2.6559 / 2.6480 / 2.6509,
  R3 2.6156 / 2.5898 / 2.5973 / 2.6141; fitted rear grip 1.35 to 1.54. Front grip +10% extremes, fit / check frame: R1 52/51, 79/74,
  24/21, 0/0; R2 12/5, 94/60, 143/70, 1/0; R3 7/1, 692/364, 319/156, 6/0. In R3 at 35 the two starts differ by 0.36%.
- Every table in full: `r2/z2/analysis.txt` and `r2/z2/tables/`.

## 4. What this does and does not show

- Rear grip. Any fixed value from 1.8 to 2.5 removes every extreme at the fit and at +-10% on both frames in all three rotations,
  where the free reference has 58 to 454 at front grip +10%. Between those values no type moves by 0.03. The price of 2.0 against
  the free fit is 0.7 to 1.0% of objective and +0.04 on gentle check RMSE (+0.06 in R2 and R3), which is what V3 misses.
- Rear stiffness. With rear grip 2.0 the objective is within 0.85% of its lowest from 30 to 130 in every rotation and does not pull
  towards a rigid rear (130 is at most 0.51% below 35). It does not locate a value either: the profile's lowest is 45, 90,
  45, and free fits land between 42 and 86 depending on rotation and draw, three of nine above twice setup C's front stiffness
  (one by 0.4%). Along the profile gentle improves and near limit worsens as the rear stiffens; all turns together do not move.
- Kill K4. Read over all three seeds it fired in every rotation; read on seed 814 alone it did not (R2 only). The profile kill K3,
  which asks the same question of the fixed-stiffness fits, did not fire. This report does not choose between the readings.
- Not shown: anything on held-out dates; other draws for (i) and (ii); the rear-grip sweep at a rear stiffness other than 35;
  more than two starts at rear grip 1.6, 1.8, 2.2, 2.5 and on the profile.

## 5. Exploratory

- On the rear-grip-2.0 profile the front stiffnesses follow the rear: rear over lowest front is 1.47 to 1.54 at 35, 1.82 to 1.94 at
  60, 2.24 to 2.43 at 90, 2.81 to 3.10 at 130. "Twice a front stiffness" is therefore crossed at a rear stiffness between 60 and 90.
- The fitted delay rises with rear stiffness on the profile, from 0.046 to 0.060 s at 20 to 0.083 to 0.098 s at 130.

## 6. Nonblockers

- The 40-per-cell draws hold 476 / 476 / 468 turns, not 480: at least one cell has fewer than 40 turns in each fit frame.

## 7. Wall time and what was not run

- 40 minutes 24 seconds for all fits and tables on 8 single-thread processes, 2 minutes for the analysis. Nothing in Z2 was left
  out; the 45-minute stop rule was not reached. (i) at 1.6, 1.8, 2.2 and 2.5 used two starts, as the header says.
- This report is longer than the brief's 150 lines: the frozen header takes 59 and the verdict and protocol tables were not cut.
- Left in `r2/z2/`: `driver.py`, `analyze.py`, `driver.log`, `fits.jsonl` (every start), `raw/`, `analysis.txt`, `tables/`,
  `header-frozen.md`, `not_run.json` (empty).
