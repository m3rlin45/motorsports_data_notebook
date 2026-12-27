# Y6: lateral g as a second residual to place the rear axle (experimenter y6, round 4)

## 1. Summary

**Kill fired (K2, on all three seeds). Numerics's prediction missed on all four counts. The second residual does not place the rear.**

| Nine selected fits | Rear stiffness | max / min | Rear grip | max - min | Spins at front grip +10% |
|---|---:|---:|---:|---:|---:|
| Y6: yaw + path rate, rear free | 35.8 to 49.0 | 1.37 | 1.332 to 1.436 | 0.104 | 9 of 9 fits |
| Y6-0: same module, yaw only, rear free (control, fit side only) | 38.3 to 52.2 | 1.36 | 1.369 to 1.476 | 0.108 | 9 of 9 fits |
| Z3's V2 (grip 2.0) and V3 (stiffness 35), same draws | 41.8 to 85.5 | 2.04 | 1.398 to 1.534 | 0.136 | V3: yes |

| Check dates, seed 814 | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding |
|---|---:|---:|---:|---:|---:|---:|---:|
| V1 (re-simulated; levels' intervals in 3.2) | 17.16 | 11.40 | 11.23 | 12.88 | 24.71 | 12.37 | 40.39 |
| Y6 | 17.27 | 10.85 | 11.20 | 12.87 | 24.93 | 12.35 | 41.00 |
| Y6 - V1 [95%, dates] | +0.11 [-0.02, +0.27] | -0.55 [-0.78, -0.29] | -0.03 [-0.15, +0.09] | -0.01 [-0.20, +0.22] | +0.22 [+0.06, +0.39] | -0.02 [-0.18, +0.16] | +0.61 [+0.39, +0.82] |

- **K2 fired:** sliding +0.61 and direction change +0.22 on seed 814; +1.02 and +0.26 on 815; +1.03 and +0.27 on 816. **K1 not fired:** 1.37 against 1.5.
- **Prediction missed:** stiffness max / min 1.37 (1.15 asked), grip range 0.104 (0.1), gripping 12.35 (11.9 to 12.1), direction change 24.93 (about 24).
- **The control decides the reading.** On the same draws, yaw alone with both rear values free places the rear as tightly (1.36); the 42 to 86 scatter was measured with rear grip pinned at 2.0. The path part moves stiffness by -7% (median 40.9 against 43.9) and grip by -0.03.
- **It still spins.** No extreme at the fit. At front grip +10%, 426 to 616 of 7,280 gripping check turns are extreme and the sliding row goes from 41 to 163 to 211: a fit on a cliff. Rear grip is above the measured plateau (1.03) in every fit.
- **It does not follow slides or explain more sideslip.** The flag on simulated yaw hits 4 of 388 sliding turns (V1: 2 to 6). Sideslip share 0.145 to 0.151 (V1 0.147).
- **What the path part does change:** the steering delay, shorter by 0.014 to 0.019 s in all nine fits (mean 0.054 s against 0.070 s with yaw alone).
- **For the committee:** at this weight and these scales H2 is not an enabler: the rear it fits is the yaw-only free rear, on the same cliff. Gentle's -0.5 is in line with a free rear grip (V3: 11.1 against 11.4) and is not separated here. No bound hit; 8 of 8 starts within 1% in all nine fits.

## 2. What was run

Files: `r4/y6/report_out.txt` (every table), `fits.jsonl`, `eval/`, `run.log`, `header_frozen.md` (sha256 0c68c8d0...), `debug_out.txt`.

- **Module** `r4/y6/y6.py`: `h.fit`'s loop copied (it hardcodes the yaw residual) with a second residual; layout, bounds and starts from
  `candidate.pinned`. No tracked file changed (`sl status` is empty), so there is no patch; nothing in `data/` or r1 to r3 was edited.
- **Before the header** `debug.py`: 192 turns of rotation 1's fit frame. The module at weight zero gave `candidate.fit`'s values bit for bit;
  `lat_g` x g / speed equals the centred 0.5 s difference of the stored course to 1e-11 deg/s; 94% of fixes enter the second part.
- **Header** frozen and hashed before `y6_run.py` started; `sha256sum -c header.sha256` still passes.
- **Gate (a) passed:** V1's saved values through this evaluation give 17.16 / 11.40 / 11.23 / 12.88 / 24.71 / 12.37 / 40.39 (squared errors identical
  to Z3's table). Subset code on V1: runs of 0.3 s or more 55.9 (136 turns), direction changes without the flag 13.3, sliding pooled 42.9,
  sideslip share 0.147, gain 1.01. All as published.
- **Gate (b) passed:** weight zero, rear pinned at 2.0 / 35: objective 2.6119 on 8 of 8 starts, ratio 15.712 (rotation 1); rotations 2 and 3 give
  2.6701 and 2.6157 on 8 of 8. The selected values equal Z3's saved V1 values exactly (relative gap 0) in all three rotations.
- **Fits:** Y6 and Y6-0, rotations 1 to 3 by seeds 814 to 816, `h.draw(fit_df, 40, seed)` (468 or 476 turns; identical to Z3's draws), eight starts,
  200 evaluations: 144 start jobs plus 24 gate jobs, 4 processes. Every one of the 168 starts stopped on tolerance (status 2, 9 to 25 evaluations); none at the budget.
- **Y6-0 is not in the brief.** It was declared in the frozen header before any run, is fit-side only and was never scored on check dates, so it adds no
  scored arm to `r4/arms.md`. It is the same nine draws with the second part's weight at zero.
- **Evaluation:** check frames (3,170 / 1,975 / 2,523 turns; 11 / 9 / 7 dates; 7,668 turns on 27 dates together) and fit frames for Y6; fit frames only
  for Y6-0; check frames for V1 on seeds 814 to 816. Wall time 54 minutes for the run, about 1 minute each for debug and report.
- **Deviations from the header:** none in procedure. Added to the tables and not in the header: the largest simulated sideslip angle per turn
  (table 5), every start's values (`report_out.txt`), and the count of a simulated flag elsewhere in a missed window.

## 3. Tables

### 3.1 The nine fitted rears

Bounds: rear grip 0.6 to 2.0, stiffnesses 3 to 150. No selected fit and no start has a value at a bound. "Within 1%" counts starts within 1% of
the best objective. Objective = yaw part + 0.789 x path part (both the label-weighted RMSE, deg/s).

| Fit | Y6 grip | Y6 stiffness | Objective | Yaw part | Path part | Within 1% | Grip, 8 starts | Stiffness, 8 starts | Y6-0 grip | Y6-0 stiffness | Y6-0 yaw | Y6-0 path | Y6-0 stiffness, 8 starts | V2 stiffness | V3 grip |
|---|---:|---:|---:|---:|---:|---:|---|---|---:|---:|---:|---:|---|---:|---:|
| r1/814 | 1.436 | 35.8 | 4.6364 | 2.6036 | 2.5749 | 8 | 1.421-1.436 | 35.0-35.9 | 1.476 | 38.7 | 2.5942 | 2.6039 | 37.3-38.8 | 41.8 | 1.477 |
| r2/814 | 1.382 | 49.0 | 4.7555 | 2.6542 | 2.6617 | 8 | 1.382-1.382 | 48.7-49.0 | 1.400 | 51.7 | 2.6469 | 2.6830 | 51.5-51.9 | 85.5 | 1.436 |
| r3/814 | 1.332 | 39.5 | 4.6697 | 2.5945 | 2.6287 | 8 | 1.332-1.378 | 39.0-41.1 | 1.369 | 38.3 | 2.5896 | 2.6581 | 38.3-41.0 | 42.6 | 1.430 |
| r1/815 | 1.362 | 45.8 | 4.7193 | 2.6344 | 2.6409 | 8 | 1.362-1.363 | 45.3-45.8 | 1.393 | 47.1 | 2.6268 | 2.6651 | 46.2-47.1 | 51.8 | 1.437 |
| r2/815 | 1.391 | 38.4 | 4.9328 | 2.7672 | 2.7431 | 8 | 1.390-1.391 | 37.7-38.6 | 1.400 | 42.8 | 2.7602 | 2.7636 | 41.9-42.8 | 55.2 | 1.420 |
| r3/815 | 1.366 | 40.1 | 4.8647 | 2.7380 | 2.6938 | 8 | 1.366-1.415 | 40.1-45.9 | 1.428 | 50.9 | 2.7332 | 2.7148 | 41.0-50.9 | 65.3 | 1.518 |
| r1/816 | 1.357 | 47.0 | 4.7339 | 2.6690 | 2.6155 | 8 | 1.353-1.357 | 45.9-47.0 | 1.372 | 52.2 | 2.6625 | 2.6346 | 50.5-52.2 | 81.1 | 1.398 |
| r2/816 | 1.371 | 41.7 | 4.4373 | 2.4849 | 2.4730 | 8 | 1.369-1.380 | 41.0-41.9 | 1.383 | 43.9 | 2.4773 | 2.4954 | 43.7-44.8 | 70.9 | 1.418 |
| r3/816 | 1.364 | 40.9 | 4.9560 | 2.7754 | 2.7621 | 8 | 1.358-1.437 | 40.8-45.3 | 1.385 | 40.4 | 2.7680 | 2.7848 | 39.8-45.9 | 48.4 | 1.534 |

- **Y6:** stiffness 35.8 to 49.0, max / min 1.366, median 40.9; not every fit within 15% of the median (largest 20%). Grip 1.332 to 1.436, range 0.104.
  By seed, max / min: 1.37 / 1.19 / 1.15. By rotation: 1.31 / 1.28 / 1.04.
- **Y6-0:** stiffness 38.3 to 52.2, max / min 1.364, median 43.9 (largest 19% from the median). Grip 1.369 to 1.476, range 0.108.
  By seed: 1.35 / 1.19 / 1.29. By rotation: 1.35 / 1.21 / 1.33.
- **Y6 against Y6-0 on the same draw:** stiffness lower in 7 of 9, grip lower in 9 of 9 (by 0.009 to 0.062). On the fit draws the path part is 0.7 to
  1.1% lower and the yaw part 0.2 to 0.4% higher than with yaw alone. Against V1 (seed 814): yaw part -0.3 to -0.8%, path part -1.8 to -2.3%.
- **Starts.** All eight within 1% in every fit, but in rotation 3 they end in two places: seed 815 at (grip 1.366, stiffness 40.1, objective 4.8647)
  and (1.413, 45.8, 4.8709); seed 816 at (1.364, 40.9) and (1.43, 45.2); seed 814 at (1.333, 39.3) and (1.378, 41.0), objectives 0.13 to 0.50% apart.
  Over the eight starts of one fit stiffness ranges by up to 14% and grip by up to 0.079. Y6-0 has the same pattern (r3/815: 41.0 to 50.9).

### 3.2 Rows on check dates against V1 (same seed, same turns; bootstrap over dates, 2,000 resamples, 95%)

"Pooled" is 100 x sqrt(sum of squared error / sum of squared yaw) over the row's fixes.

```
seed 814
                          row  turns  dates    V1       V1 95%    Y6       Y6 95%  Y6 - V1       diff 95%  boot se  V1 pooled  Y6 pooled
                          all   7668     27 17.16 [15.1, 19.2] 17.27 [15.2, 19.4]    0.113 [-0.02, +0.27]    0.074       18.5       18.6
                       gentle    832     27 11.40 [10.2, 12.8] 10.85  [9.6, 12.4]   -0.545 [-0.78, -0.29]    0.128       12.7       12.4
                       medium   2356     27 11.23 [10.6, 11.9] 11.20 [10.6, 11.9]   -0.028 [-0.15, +0.09]    0.062       11.9       12.0
                   near limit   3556     26 12.88 [11.9, 14.1] 12.87 [11.8, 14.1]   -0.010 [-0.20, +0.22]    0.109       13.5       13.6
             direction change    924     26 24.71 [20.9, 29.0] 24.93 [21.0, 29.3]    0.218 [+0.06, +0.39]    0.084       27.3       27.5
                     gripping   7280     27 12.37 [11.5, 13.2] 12.35 [11.5, 13.2]   -0.021 [-0.18, +0.16]    0.088       12.9       12.9
                      sliding    388     26 40.39 [36.3, 45.1] 41.00 [37.0, 45.6]    0.610 [+0.39, +0.82]    0.114       42.9       43.4
           runs 0.3 s or more    136     23 55.87 [48.9, 63.4] 56.40 [49.5, 63.8]    0.526 [+0.18, +0.85]    0.175       55.1       55.5
           runs 0.12 to 0.3 s    252     25 30.56 [27.7, 34.0] 31.32 [28.6, 34.7]    0.757 [+0.58, +0.94]    0.095       30.9       31.6
    direction change, flagged    356     24 39.91 [35.4, 44.7] 40.47 [36.1, 45.1]    0.557 [+0.32, +0.79]    0.121       43.1       43.6
direction change, not flagged    568     26 13.26 [12.3, 14.3] 13.20 [12.3, 14.3]   -0.065 [-0.24, +0.11]    0.089       13.1       12.9

seed 815
                          row  turns  dates    V1       V1 95%    Y6       Y6 95%  Y6 - V1       diff 95%  boot se  V1 pooled  Y6 pooled
                          all   7668     27 17.17 [15.1, 19.2] 17.30 [15.3, 19.4]    0.132 [+0.00, +0.27]    0.068       18.5       18.6
                       gentle    832     27 11.51 [10.2, 13.0] 11.08  [9.8, 12.7]   -0.436 [-0.67, -0.18]    0.124       12.9       12.6
                       medium   2356     27 11.26 [10.6, 12.0] 11.23 [10.6, 12.0]   -0.036 [-0.16, +0.09]    0.060       11.9       12.0
                   near limit   3556     26 12.85 [11.9, 14.0] 12.82 [11.8, 14.1]   -0.034 [-0.22, +0.18]    0.104       13.5       13.5
             direction change    924     26 24.74 [20.9, 29.0] 25.00 [21.1, 29.3]    0.258 [+0.09, +0.45]    0.091       27.3       27.5
                     gripping   7280     27 12.37 [11.5, 13.2] 12.33 [11.5, 13.2]   -0.047 [-0.20, +0.12]    0.081       12.9       12.8
                      sliding    388     26 40.48 [36.4, 45.2] 41.49 [37.7, 45.9]    1.015 [+0.39, +1.98]    0.431       42.9       43.4
           runs 0.3 s or more    136     23 56.02 [49.0, 63.5] 58.37 [50.7, 65.9]    2.343 [+0.12, +6.32]    1.795       55.0       55.5
           runs 0.12 to 0.3 s    252     25 30.65 [27.8, 34.1] 31.39 [28.6, 34.8]    0.732 [+0.55, +0.94]    0.099       31.0       31.6
    direction change, flagged    356     24 39.99 [35.5, 44.7] 40.97 [36.9, 45.3]    0.981 [+0.30, +2.01]    0.466       43.1       43.6
direction change, not flagged    568     26 13.29 [12.4, 14.3] 13.23 [12.3, 14.3]   -0.060 [-0.21, +0.10]    0.080       13.1       12.9

seed 816
                          row  turns  dates    V1       V1 95%    Y6       Y6 95%  Y6 - V1       diff 95%  boot se  V1 pooled  Y6 pooled
                          all   7668     27 17.19 [15.1, 19.3] 17.34 [15.3, 19.4]    0.152 [+0.02, +0.32]    0.075       18.5       18.6
                       gentle    832     27 11.41 [10.1, 12.9] 10.89  [9.6, 12.4]   -0.528 [-0.78, -0.25]    0.135       12.7       12.5
                       medium   2356     27 11.23 [10.6, 12.0] 11.18 [10.5, 11.9]   -0.055 [-0.19, +0.08]    0.067       11.9       12.0
                   near limit   3556     26 12.88 [11.9, 14.1] 12.88 [11.8, 14.1]   -0.001 [-0.20, +0.26]    0.121       13.5       13.5
             direction change    924     26 24.76 [20.9, 29.0] 25.02 [21.2, 29.3]    0.269 [+0.11, +0.44]    0.085       27.4       27.6
                     gripping   7280     27 12.38 [11.5, 13.2] 12.35 [11.5, 13.2]   -0.029 [-0.19, +0.16]    0.089       12.9       12.9
                      sliding    388     26 40.48 [36.4, 45.2] 41.51 [37.7, 45.9]    1.029 [+0.45, +1.90]    0.385       42.9       43.4
           runs 0.3 s or more    136     23 56.04 [49.0, 63.4] 58.24 [50.7, 65.6]    2.200 [+0.17, +5.77]    1.619       55.2       55.6
           runs 0.12 to 0.3 s    252     25 30.64 [27.8, 34.1] 31.46 [28.7, 34.9]    0.813 [+0.64, +1.00]    0.093       31.0       31.7
    direction change, flagged    356     24 40.00 [35.5, 44.7] 40.99 [37.0, 45.3]    0.992 [+0.37, +1.92]    0.417       43.1       43.6
direction change, not flagged    568     26 13.30 [12.4, 14.3] 13.23 [12.3, 14.3]   -0.067 [-0.22, +0.10]    0.082       13.1       13.0

Y6 - V1 by seed and the mean of the seeds run:
                                 814    815    816  mean of seeds
all                            0.113  0.132  0.152          0.132
gentle                        -0.545 -0.436 -0.528         -0.503
medium                        -0.028 -0.036 -0.055         -0.040
near limit                    -0.010 -0.034 -0.001         -0.015
direction change               0.218  0.258  0.269          0.248
gripping                      -0.021 -0.047 -0.029         -0.032
sliding                        0.610  1.015  1.029          0.885
runs 0.3 s or more             0.526  2.343  2.200          1.689
runs 0.12 to 0.3 s             0.757  0.732  0.813          0.767
direction change, flagged      0.557  0.981  0.992          0.843
direction change, not flagged -0.065 -0.060 -0.067         -0.064
K2 on seed 814: worst of the seven rows sliding +0.610; rows above +0.2: ['direction change', 'sliding']; fired: True
K2 on seed 815: worst of the seven rows sliding +1.015; rows above +0.2: ['direction change', 'sliding']; fired: True
K2 on seed 816: worst of the seven rows sliding +1.029; rows above +0.2: ['direction change', 'sliding']; fired: True
K2 reading on the mean of seeds: worst sliding +0.885; rows above +0.2: ['direction change', 'sliding']
```

- The wide interval of the long-run row on seeds 815 and 816 (+0.1 to +6.3) is mostly one turn: a single long-run turn with 31.5 (815) and 28.8 deg
  (816) of simulated sideslip holds 48% and 45% of the squared error Y6 adds over the 136 turns. On seed 814 no turn holds more than 19% (`long_run_check.py`, run after
  the tables, reads `eval/` only).

### 3.3 Gate: model minus formula, per-date RMSE in deg/s, dates of the three rotations together (se in brackets); limit +0.25

| | Gentle | Medium | Near limit | Direction change | Direction change, flagged | Direction change, not flagged |
|---|---:|---:|---:|---:|---:|---:|
| Dates | 27 | 27 | 26 | 26 | 24 | 26 |
| Y6, seed 814 | -0.069 (0.049) | -0.203 (0.043) | -0.424 (0.036) | -0.776 (0.068) | -1.234 (0.103) | -0.571 (0.063) |
| Y6, seed 815 | -0.046 (0.054) | -0.198 (0.045) | -0.433 (0.043) | -0.759 (0.067) | -1.119 (0.110) | -0.565 (0.062) |
| Y6, seed 816 | -0.065 (0.050) | -0.206 (0.042) | -0.422 (0.045) | -0.754 (0.066) | -1.114 (0.103) | -0.564 (0.058) |
| V1, seed 814 | -0.014 (0.056) | -0.198 (0.046) | -0.422 (0.042) | -0.824 (0.066) | -1.363 (0.091) | -0.557 (0.062) |
| V1, seed 815 | -0.002 (0.061) | -0.192 (0.049) | -0.426 (0.043) | -0.816 (0.066) | -1.345 (0.090) | -0.552 (0.063) |
| V1, seed 816 | -0.012 (0.057) | -0.197 (0.046) | -0.421 (0.041) | -0.813 (0.064) | -1.343 (0.089) | -0.549 (0.060) |

All four types are inside the limit on every seed; the largest margin plus two se is gentle +0.062 (Y6, seed 815).

### 3.4 Simulated |sideways speed| > forward speed, and the cliff check

Turns counted over the three rotations (a fit-frame turn is counted once per rotation it is in). Nonfinite output at the fit: none (the harness records it at the fit only).

| | Frame | Group | Turns | At the fit | Ratio x0.9 | Ratio x1.1 | Front grip x0.9 | Front grip x1.1 |
|---|---|---|---:|---:|---:|---:|---:|---:|
| Y6, 814 | check | gripping | 7,280 | 0 | 0 | 0 | 0 | 616 |
| Y6, 814 | check | sliding | 388 | 0 | 1 | 0 | 0 | 84 |
| Y6, 814 | fit | gripping | 14,560 | 0 | 0 | 0 | 0 | 1,095 |
| Y6, 814 | fit | sliding | 776 | 0 | 0 | 0 | 0 | 159 |
| Y6, 815 | check | gripping | 7,280 | 0 | 0 | 0 | 0 | 426 |
| Y6, 815 | check | sliding | 388 | 0 | 1 | 0 | 0 | 61 |
| Y6, 815 | fit | gripping | 14,560 | 0 | 0 | 0 | 0 | 785 |
| Y6, 815 | fit | sliding | 776 | 0 | 0 | 0 | 0 | 111 |
| Y6, 816 | check | gripping | 7,280 | 0 | 0 | 0 | 0 | 463 |
| Y6, 816 | check | sliding | 388 | 0 | 0 | 0 | 0 | 68 |
| Y6, 816 | fit | gripping | 14,560 | 0 | 0 | 0 | 0 | 878 |
| Y6, 816 | fit | sliding | 776 | 0 | 0 | 0 | 0 | 132 |
| Y6-0, 814 / 815 / 816 | fit | gripping | 14,560 | 0 | 0 | 0 | 0 | 562 / 325 / 701 |
| Y6-0, 814 / 815 / 816 | fit | sliding | 776 | 0 | 0 | 0 | 0 | 94 / 50 / 101 |
| V1 (Z3's saved tables), each seed | check and fit | both | | 0 | 0 | 0 | 0 | 0 |

- **A free rear grip still spins at front grip +10%:** in 9 of 9 Y6 fits on gripping check turns (74 to 436 turns per fit), and in 9 of 9 Y6-0 fits on gripping fit-frame turns (7 to 382 per fit).
  The path part does not reduce it (fit frames: 785 to 1,095 gripping turns with it, 325 to 701 without).
- **Cliff (a sliding row moving by more than 3): yes, at front grip +10%.** Figure rows with the change, no refit:

| | Sliding at the fit | Ratio x0.9 | Ratio x1.1 | Front grip x0.9 | Front grip x1.1 | Gripping at front grip x1.1 |
|---|---:|---:|---:|---:|---:|---:|
| Y6, 814 | 41.0 | 43.5 | 41.6 | 41.1 | 210.9 | 113.1 |
| Y6, 815 | 41.5 | 44.2 | 41.8 | 41.3 | 163.0 | 97.0 |
| Y6, 816 | 41.5 | 42.0 | 41.9 | 41.3 | 204.7 | 118.6 |
| V1, each seed | 40.4 to 40.5 | 40.7 to 40.8 | 41.0 to 41.1 | 40.3 to 40.4 | 41.0 to 41.1 | 12.7 |

### 3.5 The frozen flag applied to the simulated yaw (check dates; 388 measured sliding turns, 136 with runs of 0.3 s or more, 7,280 gripping)

| | Hits | Misses | Hits among the 136 | False alarms | Onset error of hits, quartiles (s) | Simulated sideslip above 8 deg: gripping / sliding turns | Largest simulated sideslip, gripping / sliding (deg) |
|---|---:|---:|---:|---:|---|---|---|
| Y6, 814 | 4 | 384 | 1 | 0 | +0.27 / +0.38 / +0.42 | 7 / 2 | 24.4 / 8.8 |
| Y6, 815 | 4 | 384 | 2 | 0 | +0.30 / +0.42 / +0.45 | 5 / 1 | 19.5 / 31.5 |
| Y6, 816 | 4 | 384 | 2 | 0 | +0.30 / +0.42 / +0.45 | 2 / 1 | 24.3 / 28.8 |
| V1, 814 | 6 | 382 | 2 | 0 | 0.00 / +0.16 / +0.35 | 0 / 0 | 4.1 / 3.5 |
| V1, 815 | 5 | 383 | 2 | 0 | 0.00 / +0.32 / +0.44 | 0 / 0 | 4.1 / 3.3 |
| V1, 816 | 2 | 386 | 1 | 0 | +0.44 / +0.44 / +0.44 | 0 / 0 | 4.1 / 3.2 |

- In five of Y6's misses the simulated flag fires elsewhere in the window, more than 0.5 s from the measured run.
- At the fit Y6 already takes a few gripping turns to 20 deg and more of sideslip without crossing the extreme line (45 deg). V1 stays under 4.1 deg.

### 3.6 Sideslip rate and the path part (check dates)

(a) is numerics's definition (model sideslip rate = time gradient of the simulated sideslip angle at the fixes). (b) passes the model's path rate
through the 0.5 s difference, on the fixes of the second part. Share = 1 - sum((model - measured)^2) / sum(measured^2). Measured rms 2.20 deg/s on
gripping turns and 5.11 on sliding turns.

| Gripping turns | (a) share | (a) gain of measured on model | (a) correlation | (a) model rms, deg/s | (b) share | (b) gain | Path error, % of rms yaw | Yaw error on the same fixes, % |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| V1, 814 | 0.147 | 1.01 | 0.38 | 0.84 | 0.305 | 1.09 | 12.28 | 12.79 |
| Y6, 814 | 0.145 | 0.85 | 0.39 | 1.00 | 0.288 | 0.97 | 12.04 | 12.81 |
| V1, 815 | 0.145 | 1.01 | 0.38 | 0.84 | 0.302 | 1.09 | 12.24 | 12.79 |
| Y6, 815 | 0.149 | 0.88 | 0.39 | 0.97 | 0.293 | 1.00 | 12.01 | 12.75 |
| V1, 816 | 0.146 | 1.01 | 0.38 | 0.83 | 0.303 | 1.10 | 12.26 | 12.81 |
| Y6, 816 | 0.151 | 0.90 | 0.39 | 0.96 | 0.295 | 1.01 | 12.03 | 12.78 |

| Sliding turns | (a) share | (a) gain | (b) share | Path error, % | Yaw error on the same fixes, % |
|---|---:|---:|---:|---:|---:|
| V1, 814 / 815 / 816 | 0.163 / 0.162 / 0.162 | 1.31 / 1.30 / 1.31 | 0.315 / 0.311 / 0.312 | 39.48 / 39.43 / 39.48 | 42.33 / 42.34 / 42.39 |
| Y6, 814 / 815 / 816 | 0.166 / 0.162 / 0.166 | 1.14 / 1.12 / 1.16 | 0.286 / 0.280 / 0.284 | 39.41 / 39.40 / 39.50 | 42.89 / 42.91 / 42.98 |

- The model's sideslip rate still explains 15% of the measured one. The fit made it larger, not better correlated.
- On check dates the path part gains 0.24 points on gripping turns (12.28 to 12.04) and nothing on sliding turns.
- The path error and the yaw error on the same fixes are nearly the same number (2.46 and 2.61 deg/s on gripping turns for Y6): the second
  residual is mostly the first one again, which is why it adds little about the rear.

### 3.7 Other fitted values (selected fits)

| Fit | Delay, Y6 | Delay, Y6-0 | Delay, V1 | Ratio, Y6 | Ratio, Y6-0 | Ratio, V1 | Front grip A / B / C, Y6 | Front grip A / B / C, V1 |
|---|---:|---:|---:|---:|---:|---:|---|---|
| r1/814 | 0.043 | 0.062 | 0.065 | 15.626 | 15.684 | 15.712 | 1.247 / 1.242 / 1.329 | 1.335 / 1.314 / 1.437 |
| r2/814 | 0.059 | 0.074 | 0.071 | 15.289 | 15.324 | 15.304 | 1.133 / 1.205 / 1.293 | 1.209 / 1.277 / 1.406 |
| r3/814 | 0.059 | 0.074 | 0.080 | 15.436 | 15.422 | 15.409 | 1.165 / 1.221 / 1.261 | 1.265 / 1.292 / 1.405 |
| r1/815 | 0.045 | 0.060 | 0.060 | 15.479 | 15.505 | 15.511 | 1.198 / 1.223 / 1.280 | 1.309 / 1.321 / 1.403 |
| r2/815 | 0.056 | 0.072 | 0.073 | 15.404 | 15.424 | 15.423 | 1.175 / 1.205 / 1.288 | 1.246 / 1.266 / 1.384 |
| r3/815 | 0.064 | 0.083 | 0.079 | 15.477 | 15.434 | 15.384 | 1.172 / 1.189 / 1.291 | 1.260 / 1.251 / 1.404 |
| r1/816 | 0.048 | 0.064 | 0.062 | 15.508 | 15.545 | 15.541 | 1.220 / 1.208 / 1.275 | 1.344 / 1.294 / 1.394 |
| r2/816 | 0.057 | 0.072 | 0.073 | 15.452 | 15.502 | 15.452 | 1.152 / 1.222 / 1.289 | 1.235 / 1.294 / 1.385 |
| r3/816 | 0.057 | 0.071 | 0.076 | 15.507 | 15.510 | 15.508 | 1.149 / 1.188 / 1.293 | 1.221 / 1.251 / 1.430 |

- **Delay:** Y6 is 0.014 to 0.019 s shorter than Y6-0 in every fit (means 0.054 and 0.070 s; V1 0.071 s). Ratio is within 0.06 of Y6-0's and within 0.1 of V1's.
- **Front grips** fall by 0.06 to 0.14 against V1, with or without the path part (Y6-0's are within 0.04 of Y6's): that is the free rear grip.
- Front stiffnesses rise with the rear's (23.8 to 37.8 against V1's 22.7 to 30.6); all values are in `report_out.txt`, table 7.

### 3.8 Verdicts against the header

| Statement | Reading | Result |
|---|---|---|
| Numerics: rear stiffness within 15% | max / min at or below 1.15 over nine fits | 1.366: missed (also on the looser reading: 20% from the median) |
| Numerics: rear grip within 0.1 | max minus min at or below 0.1 | 0.104: missed, narrowly |
| Numerics: gripping 11.9 to 12.1 | seed 814 | 12.35: missed (difference from V1 -0.02 [-0.18, +0.16]) |
| Numerics: direction change about 24 | 23.7 to 24.3, seed 814 | 24.93: missed, and worse than V1 |
| K1: stiffness ranges by more than 1.5 times | max / min above 1.5 | 1.366: not fired |
| K2: any row worse than V1 by more than 0.2 | point difference, seed 814 | fired: sliding +0.61, direction change +0.22. Same on 815 (+1.02, +0.26) and 816 (+1.03, +0.27) |
| Mine: stiffness 20 to 45, max / min 1.15 to 1.4 | | range right (1.37); level wrong (up to 49.0) |
| Mine: grip 1.35 to 1.65, range 0.1 to 0.25, above 1.03 | | range right (0.104), above 1.03 right; one fit at 1.332 |
| Mine: spins at front grip +10% in at least five fits, none at the fit | | right (9 of 9; none at the fit) |
| Mine: gripping 12.3 to 12.6, direction change 24.5 to 25.0, sliding 40.0 to 41.0, all 17.1 to 17.5 | seed 814 | right (12.35, 24.93, 41.00, 17.27) |
| Mine: gentle 11.4 to 11.8, the worst row | | wrong: gentle improved to 10.85; the worst row is sliding |
| Mine: sideslip share 0.15 to 0.22 | | 0.145 to 0.151: no change |
| Mine: Y6-0 stiffness max / min above 1.5, grip 1.4 to 1.55 | | wrong: 1.364, and 1.369 to 1.476 |

## 4. Limits

- **Which part of a row's change is the second residual and which the free rear is not separated.** Y6-0 was declared fit-side only, so it has no
  check-date rows. V3 (free rear grip, stiffness 35, yaw only; `r4/m4-validation/v3_rows.txt`, seed 814) scored gentle 11.1, direction change 24.6
  and sliding 40.3 against V1's 11.4, 24.7 and 40.4. So part of gentle's gain is the free rear grip, and the worse sliding and direction-change rows
  are not what a free rear grip did there; the path part also shortens the delay by 0.016 s. That is an inference, not a measurement.
- **The two scales are published numbers, not measured for this residual.** s_path is the non-repeating level of gyro minus GPS path rate (7.3 and 7.8
  on two tolerances), not of a model's path residual. One weight (lambda = 1) was run; a heavier second part was not tried.
- **The second part is not independent of the first.** Path rate is yaw rate plus sideslip rate, so it mostly repeats the yaw residual; a residual on
  yaw minus path rate alone was not what the brief asked and was not run.
- **The 0.5 s difference** removes most of what a fast rear would show, and the first and last 0.25 s of every window (6% of fixes) are not in the
  second part. The simulation starts with zero sideslip, which the second part sees just after 0.25 s.
- **Rear shared by the setups.** A rear per setup was not fitted, so the per-setup reading of the amendment was not exercised.
- **Nine fits are not nine independent samples:** the rotations share dates and each seed redraws from the same frames. Start-to-start scatter inside
  one fit (up to 14% in stiffness) is a large part of the 1.37.
- **Development check dates only.** Three seeds; the sliding row's interval on seeds 815 and 816 is widened by single turns.
- Y6 is not a candidate arm and nothing here is a candidate result.

## 5. Nonblockers

- `uv run` prints "The `if-necessary-or-explicit` pre-release mode is deprecated" on every call in this worktree.
- The fitted steering delay is 0.016 s shorter as soon as the GPS path rate enters the loss (all nine fits); the cause was not looked for.
