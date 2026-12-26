# Y7: what a learner on causal inputs removes from V1's error (round 4)

Header: `r4/y7/header_frozen.md`, sha256 900cbf43e415...c6a6a9 (`r4/y7/header.sha256`), written before any run on check dates.

## 1. Summary

- **Result.** A black-box map from the last 2 s of the inputs to V1's residual takes all turns from 17.2 to 10.8 with today's inputs
  (T0), 10.5 with throttle, brake and gear (T1), 9.5 with rpm (T2). Check dates of the three rotations, 7,668 turns, 27 dates.
- **Prediction: missed in every tier** (15.7 / 15.1 / 14.7 predicted). **Kill: not fired** (T2 minus V1: -7.6 [-9.4, -5.9]).

| % of turn rate | All | Gentle | Medium | Near limit | Dir. change | Gripping | Sliding | Runs 0.3 s+ | Runs 0.12-0.3 s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1, re-simulated | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 | 55.9 | 30.6 |
| T0 | 10.8 [10.1, 11.5] | 9.1 | 8.9 | 9.1 | 13.8 | 9.3 | 20.9 | 27.3 | 16.6 |
| T1 | 10.5 [9.8, 11.1] | 8.9 | 8.5 | 8.8 | 13.4 | 9.0 | 20.2 | 26.2 | 16.1 |
| T2 | 9.5 [9.0, 10.1] | 8.8 | 8.3 | 8.4 | 11.8 | 8.5 | 16.9 | 22.0 | 13.6 |
| T2, circuit never seen | 13.4 [12.2, 14.5] | 13.4 | 11.3 | 11.3 | 16.5 | 11.9 | 22.7 | 28.9 | 17.8 |

- **Reading as the header wrote it.** 14 and 12 are shown reachable with T0 by a predictor that may recognise the corner. T2 is at
  10 as a point value; its interval reaches 10.1. With the circuit never seen, T2's inputs give 13.4.
- **Limit 1: control 4 failed.** The box recovers 44.7% of a simulated slide; the frozen pass mark was 50%. The header then voids
  the sliding and run rows, and the all-turns reading rests on them. With flagged turns left at V1's error: 15.3 / 15.1 / 14.8.
  The voided rows are still measured scores on check dates; whether a control written for a miss voids a hit is the chair's call.
- **Limit 2: the gripping gain needs the circuit.** Held out by circuit it is -0.5 [-1.6, +0.7], against -3.9 with the circuit
  seen. The sliding gain does not need it: -17.7 against -23.5.
- **Tiers.** T0 to T1: all -0.35 [-0.46, -0.24], gripping -0.27, sliding -0.64, runs of 0.3 s or more -1.2. T1 to T2 (rpm alone):
  all -0.92 [-1.25, -0.59], gripping -0.56, sliding -3.3, runs of 0.3 s or more -4.2.
- **Where.** Flagged turns hold 57% of V1's squared error and two thirds of the removal, most of it in the second around the run's start.
- **Other controls.** Known change: 99.7% recovered (pass). Placebo: -0.12 [-0.20, -0.03] (pass).
- **Conclude.** On circuits it has seen, most of V1's error is a function of inputs V1 already has. A slide can be recognised from
  T0 inputs while it happens, probably from the driver's own correction: that serves the replay figure, not an open-loop simulator.
  The owner's input decision is worth 0.35 (pedals, gear) and 0.9 (rpm). The gripping gain is knowledge of the place.

## 2. What was run

- **Scripts** (`r4/y7/`): `y7lib.py`, `sim.py` (V1's saved fits re-simulated on every development turn, plus the two control
  targets), `features.py` (258 features per fix), `learn.py` (one arm, one rotation), `score.py`, `per_date.py`, `void_rows.py`.
  Debugging before the header: `peek.py`, `peek2.py`, `out_peek.txt`, `out_score_debug.txt`, `work_debug/` (200 turns of
  rotation 1's fit frame).
- **Outputs:** `out_score.txt` (every table below), `out_per_date.txt`, `out_void_rows.txt`, `per_window.csv` (squared error per
  turn for V1 and every arm), `work/log_<arm>_r<k>.json` (capacity trials, feature gains), `work/pred_<arm>_r<k>.npy`
  (correction per check fix). `work/X_r*.npy` is scratch and can be deleted.
- **Arms, as in the header:** T0 (140 features), T1 (202), T2 (258), and the four controls. Learner: lightgbm, seed 814 only.
  No candidate arm, so no seeds 815 and 816. No tracked file changed in the worktree, so there is no patch.
- **Data:** development check dates of the three rotations: 7,668 turns, 27 dates, 1,550,950 fixes. Fit rows per rotation:
  469,097 / 568,727 / 516,948 (every second fix of the fit dates). Every window has rpm and gear.
- **V1 re-simulated:** 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4, as required. Largest difference to `chair_target_dc.pkl`'s
  `sse` over turns: 6e-11.
- **Time:** simulation and features 3 minutes; 21 learner jobs (7 arms x 3 rotations), four at a time, 80 minutes of wall time
  (4.5 hours of compute); scoring 2 minutes.

**Deviations from the header**

1. Two tables were added after the header: per-date paired differences (`per_date.py`; the common brief asks for them and the
   header's list left them out) and the all-turns figure with flagged turns left at V1's error (`void_rows.py`; written after
   control 4 failed, to show what its void rule leaves).
2. The learner jobs ran as 21 separate processes started one by one. A first attempt to start them as one detached batch was
   refused by the session's permission check and ran nothing. No effect on any number.
3. Nothing else: features, learner settings, capacity procedure, controls and readings are the header's.

## 3. Tables

### 3.1 Figure by row, with a 95% interval (bootstrap over dates, 2,000 resamples)

```
                                              V1                 T0                 T1                 T2            placebo               loco
all                            17.2 [15.2, 19.3]  10.8 [10.1, 11.5]   10.5 [9.8, 11.1]    9.5 [9.0, 10.1]  17.0 [15.1, 19.1]  13.4 [12.2, 14.5]
gentle                         11.4 [10.2, 12.9]    9.1 [8.0, 10.5]    8.9 [7.7, 10.3]    8.8 [7.7, 10.2]  12.0 [10.6, 13.6]  13.4 [10.7, 16.8]
medium                         11.2 [10.6, 11.9]     8.9 [8.2, 9.7]     8.5 [7.9, 9.2]     8.3 [7.7, 9.0]  11.2 [10.6, 12.0]  11.3 [10.2, 12.7]
near limit                     12.9 [11.9, 14.0]     9.1 [8.6, 9.8]     8.8 [8.3, 9.4]     8.4 [7.8, 9.1]  12.7 [11.7, 13.8]  11.3 [10.4, 12.3]
direction change               24.7 [20.5, 28.8]  13.8 [12.2, 15.4]  13.4 [11.8, 14.9]  11.8 [10.5, 13.0]  24.5 [20.3, 28.6]  16.5 [14.7, 18.2]
gripping                       12.4 [11.5, 13.2]     9.3 [8.8, 9.7]     9.0 [8.5, 9.5]     8.5 [8.0, 9.0]  12.3 [11.5, 13.1]  11.9 [10.9, 13.0]
sliding                        40.4 [36.1, 44.9]  20.9 [18.3, 23.9]  20.2 [17.8, 23.1]  16.9 [14.8, 19.3]  40.1 [35.8, 44.7]  22.7 [20.2, 25.5]
runs 0.3 s or more             55.9 [49.0, 63.0]  27.3 [22.1, 32.8]  26.2 [21.3, 31.6]  22.0 [17.8, 26.8]  55.6 [48.6, 62.8]  28.9 [23.6, 34.7]
runs 0.12 to 0.3 s             30.6 [27.8, 33.9]  16.6 [14.7, 19.3]  16.1 [14.2, 18.8]  13.6 [12.0, 15.5]  30.3 [27.5, 33.6]  17.8 [15.9, 19.8]
direction change, flagged      39.9 [35.4, 44.8]  20.0 [17.7, 22.9]  19.4 [17.2, 22.1]  16.4 [14.3, 18.7]  39.7 [35.1, 44.6]  22.6 [19.6, 25.8]
direction change, not flagged  13.3 [12.3, 14.2]    9.9 [9.2, 10.7]    9.7 [9.0, 10.5]     8.8 [8.2, 9.5]  13.1 [12.2, 14.0]  12.7 [11.4, 14.0]
```

"loco" is the arm held out by circuit (control 3). Direction changes "with flagged turns" is the direction-change row.

### 3.2 Turns, dates, fixes and the value pooled over fixes

```
                                turns  dates      fixes  pooled V1  pooled T0  pooled T1  pooled T2  pooled placebo  pooled loco
all                            7668.0   27.0  1550950.0       18.5       11.0       10.7        9.8            18.4         13.4
gentle                          832.0   27.0    94949.0       12.7        9.5        9.4        9.3            13.3         12.0
medium                         2356.0   27.0   365337.0       11.9        9.3        9.0        8.7            11.8         11.6
near limit                     3556.0   26.0   716938.0       13.5        9.3        9.0        8.5            13.4         11.0
direction change                924.0   26.0   373726.0       27.3       14.4       13.9       12.1            27.1         17.7
gripping                       7280.0   27.0  1423367.0       12.9        9.3        9.1        8.6            12.8         11.6
sliding                         388.0   26.0   127583.0       42.9       20.4       19.7       16.8            42.7         23.6
runs 0.3 s or more              136.0   23.0    50161.0       55.1       25.5       24.6       20.9            54.9         29.2
runs 0.12 to 0.3 s              252.0   25.0    77422.0       30.9       15.7       15.1       13.0            30.7         18.5
direction change, flagged       356.0   24.0   121096.0       43.1       20.5       19.7       16.8            42.9         23.7
direction change, not flagged   568.0   26.0   252630.0       13.1        9.8        9.6        8.7            12.9         13.5
```

### 3.3 Paired differences against V1 on the same turns (arm minus V1), bootstrap over dates

```
                                                    T0                       T1                       T2               placebo                     loco
all                               -6.34 [-7.95, -4.80]     -6.69 [-8.32, -5.10]     -7.61 [-9.38, -5.87]  -0.12 [-0.20, -0.03]     -3.75 [-5.56, -2.04]
gentle                            -2.29 [-3.14, -1.42]     -2.49 [-3.33, -1.63]     -2.58 [-3.45, -1.67]  +0.61 [+0.28, +0.96]     +2.00 [-0.34, +4.96]
medium                            -2.34 [-2.78, -1.81]     -2.71 [-3.11, -2.25]     -2.91 [-3.40, -2.34]  +0.01 [-0.13, +0.18]     +0.10 [-0.90, +1.38]
near limit                        -3.76 [-4.36, -3.16]     -4.05 [-4.69, -3.42]     -4.47 [-5.26, -3.66]  -0.16 [-0.28, -0.04]     -1.60 [-2.43, -0.72]
direction change                -10.90 [-13.59, -8.18]   -11.34 [-14.08, -8.52]   -12.93 [-15.93, -9.86]  -0.19 [-0.28, -0.09]    -8.24 [-11.31, -5.00]
gripping                          -3.08 [-3.77, -2.41]     -3.35 [-4.05, -2.66]     -3.91 [-4.68, -3.13]  -0.11 [-0.19, -0.01]     -0.47 [-1.58, +0.68]
sliding                        -19.53 [-22.20, -16.48]  -20.17 [-22.93, -17.10]  -23.49 [-26.53, -20.36]  -0.25 [-0.39, -0.12]  -17.71 [-21.13, -14.05]
runs 0.3 s or more             -28.54 [-32.35, -24.37]  -29.71 [-34.18, -25.06]  -33.86 [-39.51, -28.40]  -0.29 [-0.47, -0.10]  -26.92 [-32.94, -21.21]
runs 0.12 to 0.3 s             -13.94 [-15.95, -11.79]  -14.46 [-16.45, -12.34]  -16.95 [-18.92, -14.96]  -0.26 [-0.41, -0.13]   -12.73 [-15.73, -9.76]
direction change, flagged      -19.89 [-22.83, -16.74]  -20.48 [-23.46, -17.28]  -23.49 [-26.76, -20.08]  -0.26 [-0.40, -0.12]  -17.31 [-20.75, -13.56]
direction change, not flagged     -3.36 [-4.21, -2.39]     -3.61 [-4.48, -2.62]     -4.45 [-5.37, -3.46]  -0.14 [-0.24, -0.04]     -0.61 [-2.07, +0.99]
```

Per date, RMSE in deg/s (`harness.paired`; mean over dates, sd, dates, share of dates below zero, se), T0 and T2
(T1, placebo and held-out-by-circuit are in `out_per_date.txt`):

```
T0 minus V1
                     mean     sd  dates  below     se
gentle             -0.231  0.236   27.0  0.889  0.045
medium             -0.382  0.224   27.0  0.926  0.043
near limit         -0.802  0.327   26.0  1.000  0.064
direction change   -2.420  1.669   26.0  0.962  0.327
all                -1.264  0.854   27.0  1.000  0.164
gripping           -0.607  0.362   27.0  0.926  0.070
sliding            -4.376  1.851   26.0  1.000  0.363
runs 0.3 s or more -6.719  2.818   23.0  1.000  0.588
runs 0.12 to 0.3 s -3.104  1.263   25.0  1.000  0.253

T2 minus V1
                     mean     sd  dates  below     se
gentle             -0.261  0.244   27.0  0.889  0.047
medium             -0.475  0.260   27.0  0.963  0.050
near limit         -0.953  0.437   26.0  0.962  0.086
direction change   -2.870  1.871   26.0  1.000  0.367
all                -1.517  0.969   27.0  1.000  0.187
gripping           -0.770  0.411   27.0  0.963  0.079
sliding            -5.263  1.984   26.0  1.000  0.389
runs 0.3 s or more -7.969  3.938   23.0  1.000  0.821
runs 0.12 to 0.3 s -3.776  1.127   25.0  1.000  0.225
```

All turns by date, RMSE as % of that date's rms yaw rate. T0, T1 and T2 are below V1 on 27 of 27 dates, held out by circuit on
20 of 27, the placebo on 22 of 27:

```
              V1    T0    T1    T2  placebo  loco       circuit  turns  sliding turns
date                                                                                 
2025-03-08  17.5  11.0  10.7  10.6     17.5  13.6     sodegaura    375           12.0
2025-03-16  10.4   8.0   7.6   7.3     10.4   8.6     sodegaura    144            2.0
2025-03-20  10.1   8.4   8.2   8.2     10.2  10.4     sodegaura    229            1.0
2025-03-24  11.6   8.0   7.8   7.8     11.3  12.7     sodegaura    207            NaN
2025-03-29  11.8  11.1  10.6   9.2     11.7  11.3  tsukuba_2000    228            4.0
2025-04-06  14.1  10.1   9.6   9.7     14.0  17.1     sodegaura    148            1.0
2025-05-02  17.7  12.7  12.4  12.4     17.7  16.0     sodegaura    444           20.0
2025-05-19  13.3  11.5  11.4   9.8     14.0  15.7       fuji_gp    121            2.0
2025-05-24  28.7  13.9  13.5  12.3     28.6  16.8     sodegaura    450           34.0
2025-06-09  22.3  12.5  12.1  10.6     22.1  14.6     sodegaura    345           18.0
2025-07-07  23.3  11.6  11.1   9.5     23.2  15.9       fuji_gp    255           34.0
2025-07-24  16.2  11.0  10.5   9.4     16.2  12.0     sodegaura    545           11.0
2025-07-26   9.9   8.1   8.6   9.6      9.8   8.0  tsukuba_2000    293            2.0
2025-10-05  13.4   9.0   8.6   7.4     13.5   9.4     sodegaura    979            8.0
2025-10-25  22.7  11.7  10.8   8.9     22.6  11.8  tsukuba_2000    273           35.0
2025-10-26  10.7   6.8   6.5   6.0     10.6   9.5  tsukuba_2000    322            8.0
2025-11-01  21.8  11.2  10.4   8.8     21.8  15.0       fuji_gp    174           24.0
2025-12-14  24.7  11.9  11.2  10.7     24.7  14.9  tsukuba_2000    200           37.0
2026-01-05  25.9  14.7  14.6  13.0     25.8  20.2       fuji_gp    258           47.0
2026-01-11  12.7  10.5  10.2   8.2     12.5  16.4       fuji_gp    110            4.0
2026-01-12  22.8  13.2  12.8  11.0     22.5  14.1     sodegaura    351           26.0
2026-02-07  20.8  11.5  11.1   9.0     20.3  11.6     sodegaura    288           22.0
2026-04-06  14.5  10.4  10.1  10.6     14.7  18.3       fuji_gp     49            1.0
2026-08-08  12.0  11.8  11.3   9.7     11.8  14.9       fuji_gp    193            3.0
2026-08-15  16.8   9.8   9.9  10.2     16.3  11.0     sodegaura    410           17.0
2026-10-23  16.1  10.9  10.1   8.1     15.8   9.3  tsukuba_2000     69            5.0
2026-11-14  18.0  10.4  10.3   9.8     17.5  13.2     sodegaura    208           10.0

dates where the arm is below V1: {'T0': 27, 'T1': 27, 'T2': 27, 'placebo': 22, 'loco': 20} of 27
```

### 3.4 Gain between tiers (second minus first; negative means the second is better)

```
                                            T1 - T0               T2 - T1             loco - T2               T2 - T0
all                            -0.35 [-0.46, -0.24]  -0.92 [-1.25, -0.59]  +3.86 [+2.97, +4.74]  -1.27 [-1.67, -0.86]
gentle                         -0.20 [-0.44, +0.03]  -0.10 [-0.36, +0.15]  +4.58 [+2.29, +7.58]  -0.29 [-0.55, -0.04]
medium                         -0.37 [-0.58, -0.24]  -0.20 [-0.49, +0.15]  +3.01 [+2.08, +4.05]  -0.57 [-0.98, -0.16]
near limit                     -0.29 [-0.38, -0.18]  -0.41 [-0.67, -0.14]  +2.87 [+2.15, +3.58]  -0.71 [-1.01, -0.37]
direction change               -0.44 [-0.63, -0.26]  -1.59 [-2.13, -1.06]  +4.69 [+3.57, +5.78]  -2.03 [-2.68, -1.39]
gripping                       -0.27 [-0.35, -0.18]  -0.56 [-0.83, -0.27]  +3.44 [+2.59, +4.32]  -0.83 [-1.13, -0.49]
sliding                        -0.64 [-1.02, -0.25]  -3.32 [-4.26, -2.51]  +5.78 [+3.99, +7.56]  -3.96 [-5.03, -2.97]
runs 0.3 s or more             -1.17 [-2.26, -0.15]  -4.15 [-5.99, -2.26]  +6.93 [+4.65, +9.29]  -5.31 [-8.09, -2.82]
runs 0.12 to 0.3 s             -0.53 [-0.76, -0.27]  -2.49 [-3.65, -1.53]  +4.23 [+2.71, +5.78]  -3.02 [-4.20, -2.05]
direction change, flagged      -0.60 [-1.00, -0.22]  -3.01 [-3.76, -2.28]  +6.18 [+4.51, +7.83]  -3.60 [-4.57, -2.69]
direction change, not flagged  -0.25 [-0.40, -0.12]  -0.84 [-1.22, -0.45]  +3.84 [+2.85, +4.96]  -1.09 [-1.53, -0.68]
```

- "The pedals and gear add": not killed (T1 minus T0 on all turns excludes zero), and small.
- "rpm adds": not killed. Its gain is on flagged turns and direction changes; on gentle and medium turns the interval includes zero.
- Predicted gaps against measured. T0 to T1: gripping -0.3 against -0.27, sliding -1.5 against -0.64, runs of 0.3 s or more -3
  against -1.2. T1 to T2: gripping -0.1 against -0.56, sliding -1.5 against -3.3, runs of 0.3 s or more -3 against -4.2.

All turns by rotation:

```
            1     2     3
V1       17.2  17.9  16.1
T0       11.0  11.0  10.4
T1       10.6  10.6  10.1
T2        9.9   9.6   9.0
placebo  17.1  17.9  16.0
loco     13.6  13.8  12.7
```

### 3.5 Predictions against results

| Row | T0 predicted | T0 | T1 predicted | T1 | T2 predicted | T2 |
|---|---:|---:|---:|---:|---:|---:|
| All turns | 15.7 | 10.8 | 15.1 | 10.5 | 14.7 | 9.5 |
| Gentle | 10.9 | 9.1 | 10.7 | 8.9 | 10.6 | 8.8 |
| Medium | 10.6 | 8.9 | 10.4 | 8.5 | 10.3 | 8.3 |
| Near limit | 12.2 | 9.1 | 11.8 | 8.8 | 11.7 | 8.4 |
| Direction change | 22.4 | 13.8 | 21.5 | 13.4 | 20.8 | 11.8 |
| Gripping | 11.6 | 9.3 | 11.3 | 9.0 | 11.2 | 8.5 |
| Sliding | 36.0 | 20.9 | 34.5 | 20.2 | 33.0 | 16.9 |
| Runs of 0.3 s or more | 50 | 27.3 | 47 | 26.2 | 44 | 22.0 |
| Runs of 0.12 to 0.3 s | 28.5 | 16.6 | 28.0 | 16.1 | 27.5 | 13.6 |
| Direction change without the flag | 12.5 | 9.9 | 12.2 | 9.7 | 12.1 | 8.8 |

No tier is inside the header's tolerance (all turns within 0.7, gripping within 0.4, sliding within 3.0). Every row came out lower
than predicted. Controls: known change predicted 97% or more, got 99.7%; placebo predicted within 0.2 of V1, got -0.12; held out by
circuit predicted 16.0 or above with less than half of T2's gain kept, got 13.4 with 49% kept; slides predicted about 60%, got 44.7%.

### 3.6 Reading against the milestones (header's rule)

| Arm | All turns | At or below 14 | 12 | 10 | Gripping with sliding |
|---|---:|---|---|---|---|
| T0 | 10.8 [10.1, 11.5] | yes | yes | no | 9.3 with 20.9 |
| T1 | 10.5 [9.8, 11.1] | yes | yes | no | 9.0 with 20.2 |
| T2 | 9.5 [9.0, 10.1] | yes | yes | yes as a point value; the interval reaches 10.1 | 8.5 with 16.9 |
| T2, circuit never seen | 13.4 [12.2, 14.5] | yes as a point value; the interval reaches 14.5 | no | no | 11.9 with 22.7 |

- T0, T1 and T2 are "reachable by a predictor that may recognise the corner from the input histories". T1 and T2 also need the
  owner's ruling on inputs.
- These readings use the sliding rows, which control 4 voids under the header (3.7). If the void stands, what is left
  (`out_void_rows.txt`, flagged turns at V1's error):

```
T0: all 15.3 [13.3, 17.4], against V1 -1.92 [-2.32, -1.44]; direction change 23.5; gripping 9.3; sliding 40.4
T1: all 15.1 [13.1, 17.3], against V1 -2.08 [-2.50, -1.58]; direction change 23.5; gripping 9.0; sliding 40.4
T2: all 14.8 [12.8, 17.0], against V1 -2.37 [-2.82, -1.83]; direction change 23.2; gripping 8.5; sliding 40.4
loco: all 17.0 [15.1, 18.9], against V1 -0.16 [-0.90, +0.70]; direction change 25.0; gripping 11.9; sliding 40.4
```

### 3.7 Controls

| Control | Result | Header's reading |
|---|---|---|
| 1, known change (V1 at rear stiffness 25 minus V1; T0 features) | 99.7% of the squared difference recovered on check fixes (99.6 / 99.7 / 99.7 by rotation; gripping 99.8, sliding 98.5). Rms of the difference 3.07 deg/s, 0.17 left (94.3% of the rms) | Pass (mark: 90% of the squared difference). Gripping rows stand |
| 2, placebo (features of another window of the date, another lap, over 100 m away; T2 features) | All turns 17.0 [15.1, 19.1]; against V1 -0.12 [-0.20, -0.03]; gripping -0.11 [-0.19, -0.01]; sliding -0.25 [-0.39, -0.12]. No fallback in the partner draw | Pass (mark: above -0.2). The interval excludes zero: 0.1 of any gain does not come from the pass's own inputs |
| 3, held out by circuit (T2 features, T2's capacity) | All 13.4 [12.2, 14.5]; against V1 -3.75 [-5.56, -2.04]; against T2 +3.86 [+2.97, +4.74] | No pass or fail. Rows where it keeps less than half of T2's gain are corner-aware: see below |
| 4, slides (V1 at rear grip 1.35 minus V1; T0 features) | 44.7% of the squared difference recovered on the 421 usable turns with a simulated slide | **Fail** (mark: 50%). Voids the sliding row and both run rows of every tier |

**Control 3 by row** (gain against V1, T2 with the circuit seen, then with the circuit never seen):

| Row | T2 | Circuit never seen | Kept |
|---|---:|---:|---:|
| All turns | -7.61 | -3.75 [-5.56, -2.04] | 49% |
| Gentle | -2.58 | +2.00 [-0.34, +4.96] | none, worse than V1 |
| Medium | -2.91 | +0.10 [-0.90, +1.38] | none |
| Near limit | -4.47 | -1.60 [-2.43, -0.72] | 36% |
| Direction change | -12.93 | -8.24 [-11.31, -5.00] | 64% |
| Gripping | -3.91 | -0.47 [-1.58, +0.68] | 12% |
| Sliding | -23.49 | -17.71 [-21.13, -14.05] | 75% |
| Runs of 0.3 s or more | -33.86 | -26.92 [-32.94, -21.21] | 80% |
| Runs of 0.12 to 0.3 s | -16.95 | -12.73 [-15.73, -9.76] | 75% |
| Direction change without the flag | -4.45 | -0.61 [-2.07, +0.99] | 14% |

By the header's rule the gripping rows, gentle, medium, near limit, and all turns (at 49%) are corner-aware; the flagged rows are not.

| Circuit of the check dates | Turns | Dates | V1 | T2 | Circuit never seen | Fit dates left (rotation 1 / 2 / 3) |
|---|---:|---:|---:|---:|---:|---|
| fuji_gp | 1,160 | 7 | 17.8 | 9.9 | 16.6 | 11 / 14 / 15 |
| sodegaura | 5,123 | 14 | 17.4 | 9.7 | 13.0 | 8 / 9 / 9 |
| tsukuba_2000 | 1,385 | 6 | 15.9 | 8.7 | 10.7 | 13 / 13 / 16 |

**Control 4 in detail** (check dates, three rotations pooled):

| | |
|---|---|
| Check turns; 1.35 simulation nonfinite; extreme; usable | 7,668; 0; 619; 7,049 |
| Usable turns with a simulated slide (opposing run of 0.12 s or more, or sideslip over 8 deg) | 421: 107 on measured sliding turns, 314 on gripping turns |
| Extremes on measured sliding turns | 64 of 388 |
| Squared difference recovered: simulated-slide turns (the frozen reading) | 44.7% |
| ... those that are also measured sliding | 37.7% |
| ... all usable turns | 48.0% |
| ... usable turns without a simulated slide | 57.6% |
| Rms of the difference on simulated-slide turns; left | 8.77 deg/s; 6.52 deg/s |
| Frozen flag on the box's yaw against the flag on the simulated yaw | 35 hits, 50 misses, 7 false alarms; onset error of hits 0.00 s at all quartiles |

- Numerics's counts are reproduced: 171 of the sliding turns slide at 1.35 (107 usable plus 64 extreme), 869 gripping turns (314 plus 555).
- What the fail shows: this box does not integrate a slide from its causes. In the control the driver never reacts, because the
  real car did not slide there. On real flagged turns the same features remove 77% of the squared error. My reading, not a
  result: the difference is the driver's correction, which is in the steering trace of a real slide and absent from the control.

### 3.8 Capacity chosen on the inner split (fit dates only)

```
    arm  rotation  features  leaves  min_leaf  rounds  inner_removed_pct  fit_fixes  seconds  gain T0  gain T1  gain T2
     T0         1       140     255       200     390              60.12     469097    817.1     1.00     0.00     0.00
     T0         2       140      63       500     880              55.48     568727    750.5     1.00     0.00     0.00
     T0         3       140     255       200     682              60.97     516948    906.6     1.00     0.00     0.00
     T1         1       202     255       200     554              62.44     469097    962.4     0.86     0.14     0.00
     T1         2       202      63       500     998              56.63     568727   1109.7     0.82     0.18     0.00
     T1         3       202     255       200     775              62.95     516948   1100.9     0.82     0.18     0.00
     T2         1       258     255       200     638              68.22     469097   1529.3     0.56     0.08     0.36
     T2         2       258      63       500    1000              63.76     568727   1705.9     0.53     0.09     0.37
     T2         3       258     255       200     726              69.26     516948   1606.3     0.56     0.09     0.35
     c1         1       140     255       200    1000              99.61     469097    943.4     1.00     0.00     0.00
     c1         2       140     255       200     843              99.47     568727    996.5     1.00     0.00     0.00
     c1         3       140     255       200     963              99.56     516948   1017.1     1.00     0.00     0.00
     c4         1       140     255       200     166              48.23     372978    246.6     1.00     0.00     0.00
     c4         2       140     255       200      90              47.72     516131    245.4     1.00     0.00     0.00
     c4         3       140     255       200      66              37.01     468061    186.2     1.00     0.00     0.00
placebo         1       258      63       500      10               1.36     469097    110.2     0.73     0.08     0.19
placebo         2       258      15      2000      19               1.11     568727    147.2     0.76     0.08     0.16
placebo         3       258      15      2000      24               1.17     516948    124.3     0.75     0.10     0.15
```

- `inner_removed_pct`: squared error of the target removed on the two validation groups. `gain T0 / T1 / T2`: share of the split
  gain by tier of feature in the final fit.
- Largest split gains, rotation 1. T0: largest steering rate over the trailing 0.48 s (9%), steering x speed^2 (5%), steering x
  speed (4%). T2: slip 0.08 s ago (6%), slip 0.12 s ago (5%), steering x speed (4%). In T2 the rpm features take 35 to 37% of the gain.
- Three fits were chosen at 998 to 1000 rounds (T1 and T2 in rotation 2, control 1 in rotation 1): the cap of 1000 bounded them.

### 3.9 Where the removed error sits

Pooled squared error over check fixes. "V1 mean error" is V1 minus measured along the measured turn direction (negative: V1
turns less than the car). The full tables, with each bin's share of the removal, are in `out_score.txt`.

```
-- all fixes by flag (1550950 fixes; squared error removed overall: T0 64.4%, T1 66.5%, T2 72.2%)
          fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
group
gripping     91.8                43.4           2.6           -0.4             47.5             50.5             56.0
sliding       8.2                56.6           9.7           -3.1             77.3             78.9             84.7

-- gripping turns by time since the window start (1423367 fixes; squared error removed overall: T0 47.5%, T1 50.5%, T2 56.0%)
            fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
tau
0 to 0.5 s      6.6                 2.2           1.5           -0.3             38.3             39.9             42.4
0.5 to 1        6.6                 4.2           2.1           -0.7             42.8             44.9             49.5
1 to 2         12.3                10.4           2.3           -0.5             44.1             47.4             49.3
2 to 4         21.9                24.5           2.7           -0.2             46.0             48.5             52.4
4 to 8         31.7                36.9           2.8           -0.4             48.1             51.6             58.2
over 8         20.8                21.8           2.6           -0.3             51.7             54.5             62.3

-- sliding turns by time since the window start (127583 fixes; squared error removed overall: T0 77.3%, T1 78.9%, T2 84.7%)
            fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
tau
0 to 0.5 s      4.0                 0.2           1.9           -0.5             38.1             41.7             45.2
0.5 to 1        3.9                 0.4           2.9           -1.5             44.0             46.1             53.3
1 to 2          7.6                 2.1           5.1           -1.7             64.3             66.0             66.3
2 to 4         15.2                15.0           9.7           -3.3             78.8             80.7             85.3
4 to 8         27.1                43.5          12.4           -4.5             76.9             78.5             84.4
over 8         42.3                38.9           9.3           -2.8             78.4             79.6             86.2

-- sliding turns by time from the start of the flag's longest opposing run (127583 fixes; squared error removed overall: T0 77.3%, T1 78.9%, T2 84.7%)
             fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
rel
before -1 s     53.5                 9.6           4.1           -1.2             61.8             64.8             71.4
-1 to -0.5       3.9                 3.4           9.0           -5.2             75.9             78.5             85.6
-0.5 to 0        3.6                14.4          19.4          -16.4             79.4             81.8             90.6
0 to 0.5         3.9                43.2          32.4          -24.6             88.2             89.6             92.8
0.5 to 1         3.4                15.8          20.9           -7.6             77.7             77.8             84.7
1 to 2           6.1                 8.9          11.7           -3.2             51.0             50.6             59.6
after 2         25.4                 4.7           4.2           -1.0             52.5             57.2             65.8

-- runs of 0.3 s or more, same clock (50161 fixes; squared error removed overall: T0 78.7%, T1 80.0%, T2 85.6%)
             fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
rel
before -1 s     54.9                 6.6           4.5           -1.4             63.0             65.8             71.7
-1 to -0.5       3.5                 3.2          12.5           -7.8             81.7             84.3             89.8
-0.5 to 0        3.3                11.2          24.1          -20.5             81.1             83.7             92.6
0 to 0.5         3.5                42.0          44.9          -41.4             89.9             91.4             94.6
0.5 to 1         3.2                21.2          33.4          -18.0             79.8             79.8             86.1
1 to 2           5.6                11.9          18.9           -6.5             52.6             52.1             60.5
after 2         26.0                 3.8           5.0           -1.0             46.8             53.1             62.6

-- runs of 0.12 to 0.3 s, same clock (77422 fixes; squared error removed overall: T0 74.2%, T1 76.2%, T2 82.5%)
             fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
rel
before -1 s     52.6                16.5           3.8           -1.1             60.8             63.7             71.1
-1 to -0.5       4.2                 3.7           6.4           -3.8             64.1             66.6             77.2
-0.5 to 0        3.9                22.0          16.3          -14.2             77.4             79.7             88.3
0 to 0.5         4.2                45.8          22.8          -15.4             84.4             85.8             88.9
0.5 to 1         3.6                 3.3           6.5           -1.7             46.3             47.8             63.3
1 to 2           6.5                 1.9           3.7           -1.3             27.2             27.8             46.5
after 2         25.0                 6.8           3.6           -1.0             60.0             62.6             70.1

-- direction changes (373726 fixes; squared error removed overall: T0 72.3%, T1 74.0%, T2 80.5%)
                                     fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
elsewhere                               86.3                36.8           4.0           -0.7             61.0             63.2             69.8
within 0.5 s of a steering reversal     13.7                63.2          13.1           -5.5             78.9             80.3             86.7

-- direction changes without the flag (252630 fixes; squared error removed overall: T0 43.4%, T1 46.1%, T2 56.1%)
                                     fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
elsewhere                               89.7                69.2           2.5           -0.4             39.9             43.1             49.6
within 0.5 s of a steering reversal     10.3                30.8           5.0           -1.1             51.2             52.6             70.6

-- gripping turns by pedal state (1423367 fixes; squared error removed overall: T0 47.5%, T1 50.5%, T2 56.0%)
                                         fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
brake over 5 bar                            17.9                19.7           2.7           -0.4             42.3             46.9             49.2
coasting (throttle under 0.2, no brake)     25.3                16.8           2.1            0.1             36.6             42.5             43.5
other                                       25.7                33.5           2.9           -0.6             51.6             53.2             59.9
throttle over 0.6                           31.2                29.9           2.5           -0.6             52.6             54.2             63.2

-- gripping turns by steering rate (1423367 fixes; squared error removed overall: T0 47.5%, T1 50.5%, T2 56.0%)
                             fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
steering rate over 60 deg/s     13.6                33.5           4.0           -1.4             57.0             59.7             68.0
under 60 deg/s                  86.4                66.5           2.2           -0.2             42.8             45.8             50.0

-- gripping turns by type (1423367 fixes; squared error removed overall: T0 47.5%, T1 50.5%, T2 56.0%)
                  fixes %  V1 squared error %  V1 rms deg/s  V1 mean error  removed by T0 %  removed by T1 %  removed by T2 %
kind
direction change     17.7                22.6           2.9           -0.5             43.4             46.1             56.1
gentle                6.6                 1.8           1.3            0.4             40.5             40.9             43.2
medium               25.6                15.6           2.0           -0.2             37.8             41.9             44.9
near limit           50.0                60.1           2.8           -0.6             51.8             54.6             59.3
```

- Flagged turns: 8.2% of fixes, 56.6% of V1's squared error, 66 to 68% of what each tier removes.
- Inside flagged turns the removal is largest where V1's error is: 88 to 93% in the 0.5 s after the opposing run starts, 79 to 91%
  in the 0.5 s before it. From 1 to 2 s after the start it is 51 to 60%.
- rpm (T1 to T2) adds most in the 0.5 s before the run starts (81.8 to 90.6%), on gripping fixes at steering rates over 60 deg/s
  (59.7 to 68.0%) and at throttle over 0.6 (54.2 to 63.2%).
- Gripping turns: the removal is even over the window (38% in the first 0.5 s, 52% beyond 8 s, T0) and over pedal states
  (37 to 53%, T0). Control 3 says this part is tied to the circuit.

### 3.10 Diagnostics (not required of a learner)

Gate: arm minus formula, deg/s (`harness.paired`, mean over dates); limit +0.25. Every arm is inside it on every type.

```
                                 V1    T0    T1    T2  placebo  loco
kind                                                                
gentle                        -0.01 -0.25 -0.27 -0.27     0.05  0.19
medium                        -0.20 -0.58 -0.64 -0.67    -0.20 -0.18
near limit                    -0.42 -1.22 -1.29 -1.37    -0.46 -0.76
direction change              -0.82 -3.24 -3.34 -3.69    -0.87 -2.65
all                           -0.50 -1.76 -1.83 -2.02    -0.52 -1.25
direction change, not flagged -0.56 -1.27 -1.33 -1.51    -0.59 -0.69
```

Frozen flag applied to each arm's yaw against the measured flag (388 flagged turns, 136 with runs of 0.3 s or more, 7,280
gripping turns; hit = a run of 0.12 s or more starting within 0.5 s of the measured one):

```
          hits  misses  false_alarms  hits_long_runs  long_runs  onset_q25  onset_median  onset_q75
V1         6.0   382.0           0.0             2.0      136.0        0.0          0.16       0.35
T0       336.0    52.0          38.0           114.0      136.0        0.0          0.00       0.00
T1       338.0    50.0          30.0           117.0      136.0        0.0          0.00       0.00
T2       347.0    41.0          22.0           126.0      136.0        0.0          0.00       0.00
placebo    4.0   384.0           0.0             2.0      136.0        0.0          0.00       0.11
loco     311.0    77.0          43.0           118.0      136.0        0.0          0.00       0.00
```

- T0 hits 336 of 388 with 38 false alarms on 7,280 gripping turns; V1 hits 6.
- The onset error of hits is zero because the run starts when the steering passes 20 deg on the opposite side, which is an input.
  It is not evidence of timing.
- Not applicable to a learner and not reported: values at bounds, agreement of eight starts, simulated sideways speed.

## 4. Limits

- **Not a candidate and not a model.** Up to 1000 trees of up to 255 leaves on 140 to 258 features, added to V1's output. #814's
  physics checks were not run on it. It shows what the inputs hold, not how a two-wheel model would get it.
- **It reads the driver.** The steering trace of a slide contains the driver's correction, which is a response to the measured
  motion. A predictor that scores this way serves the replay figure. Nothing here says an open-loop simulator can do the same;
  control 4 points the other way.
- **Corner-aware.** All three circuits are in every fit frame, and bank, grade, speed and steering histories identify the place.
  The arm held out by circuit separates this only roughly: three circuits, and holding one out also removes 3 to 11 of the 16 to 20
  fit dates. It was run for T2 only, as the header fixed; there is no T0 number for an unseen circuit.
- **Control 4's mark was mine.** Numerics gave the control without a number; 50% is the header's. At 44.7% the verdict depends
  on that mark (40% would have passed), so the chair should read the number and not only the verdict. On the inner split the
  same box removed 37 to 48% over all usable turns.
- **One learner, one seed, 27 dates.** The intervals are over dates only. They do not include the learner's seed or the choice
  of learner. The same 27 development dates have served every round; nothing here is a held-out score.
- **T2's reading at 10** is 9.5 with an interval of [9.0, 10.1]. It is not clear of 10.
- **History is cut at the window start.** Fixes in the first 2 s of a window have shorter histories (the lags are missing there).
  The first yaw sample enters through V1's simulation only.
- **The rpm reference** (rpm over speed per gear) is a median over the rotation's fit dates, including the inner validation
  dates and, in control 3, the fit dates of the held-out circuit.
- **"Seen" means the circuit, not the date.** Every score is on dates the learner and V1 never saw; "most of V1's error" in the
  summary is 64.4% of the pooled squared error with T0 (72.2% with T2), and 47.5% with T2 when the circuit was never seen.

## 5. Nonblockers

- `dev_extra.pkl`'s `course` starts at -118.87 in the first window I opened, which is outside one turn of radians; I did not use it.
- The fix clock is not uniform (steps of 0.032 to 0.079 s among the 200 debug turns), while `merit.counter_run` counts 0.04 s per fix.
- `gear` is 0 on some fixes and `rpm` is 600 on some; the features take them as recorded.
