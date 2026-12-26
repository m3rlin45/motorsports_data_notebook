warning: The `if-necessary-or-explicit` pre-release mode is deprecated and will be removed in a future release. Use `if-necessary` instead.
FITS
| Rotation, (p, q) | Objective | Starts within 1% | Parameters on a bound | Rear grip, stiffness | Ratio, delay (s) | Wall at the fit, grid / refined | Slope, fit frame (smoothed; check frame) | Extremes at front grip +10%, fit / check frame | Other extremes |
|---|---:|---|---|---|---|---|---|---:|---|
| 1, (1, 0.5) | 2.6528 | 8 of 8 | rear grip, rear stiffness | 1.995, 45.0 | 15.63, 0.081 | 1.6 / 1.51 | -2.72 (-2.54; -2.81) | 0 / 0 | none |
| 1, (0.5, 0.5) | 2.5942 | 8 of 8 | none | 1.476, 38.4 | 15.68, 0.062 | 1.4 / 1.39 | -1.02 (-0.76; -1.14) | 58 / 49 | none |
| 1, (0.6, 0.6) | 2.6001 | 8 of 8 | rear stiffness | 1.504, 45.0 | 15.63, 0.069 | 1.5 / 1.45 | -1.49 (-1.25; -1.61) | 72 / 65 | ratio -10% 1 / 0 |
| 1, (0.5, 1) | 2.6145 | 8 of 8 | rear grip, rear stiffness | 2.000, 45.0 | 15.63, 0.073 | 1.9 / 1.81 | -1.46 (-1.14; -1.75) | 4 / 6 | ratio -10% 1 / 0 |
| 2, (1, 0.5) | 2.7222 | 8 of 8 | rear grip, rear stiffness | 2.000, 45.0 | 15.26, 0.087 | 1.5 / 1.47 | -2.54 (-2.36; -2.16) | 0 / 0 | none |
| 2, (0.5, 0.5) | 2.6480 | 8 of 8 | rear stiffness | 1.407, 45.0 | 15.31, 0.071 | 1.4 / 1.35 | -0.62 (-0.33; -0.33) | 145 / 70 | none |
| 2, (0.6, 0.6) | 2.6625 | 8 of 8 | rear stiffness | 1.528, 45.0 | 15.27, 0.076 | 1.5 / 1.44 | -1.34 (-1.09; -1.01) | 12 / 2 | none |
| 3, (1, 0.5) | 2.6679 | 8 of 8 | rear stiffness | 1.564, 45.0 | 15.32, 0.094 | 1.5 / 1.41 | -2.70 (-2.56; -2.97) | 0 / 4 | none |
| 3, (0.5, 0.5) | 2.5896 | 8 of 8 | none | 1.369, 38.3 | 15.42, 0.074 | 1.4 / 1.33 | -1.04 (-0.82; -1.13) | 454 / 257 | ratio -10% 0 / 1 |
| 3, (0.6, 0.6) | 2.5964 | 8 of 8 | rear stiffness | 1.392, 45.0 | 15.39, 0.082 | 1.4 / 1.39 | -1.95 (-1.83; -1.96) | 368 / 196 | at the fit 0 / 2; ratio -10% 0 / 9 |

STARTS: at budget, statuses, nfev, nonfinite, spread within 1% (largest relative range and its parameter)
1 1,0.5 at budget 0 statuses 22222222 nfev 11 19 objective range 2.6528-2.6529 nonfinite 0 largest spread 0.014 rear_grip delay range 0.0001 ratio 0.0002
1 0.5,0.5 at budget 0 statuses 22222222 nfev 9 17 objective range 2.5942-2.5945 nonfinite 0 largest spread 0.080 rear_stiffness delay range 0.0026 ratio 0.0008
1 0.6,0.6 at budget 0 statuses 22222222 nfev 11 15 objective range 2.6001-2.6001 nonfinite 0 largest spread 0.003 rear_grip delay range 0.0003 ratio 0.0003
1 0.5,1 at budget 0 statuses 22222222 nfev 11 91 objective range 2.6145-2.6145 nonfinite 0 largest spread 0.001 front_stiffness_B delay range 0.0002 ratio 0.0003
2 1,0.5 at budget 0 statuses 22222222 nfev 11 16 objective range 2.7222-2.7222 nonfinite 0 largest spread 0.001 rear_grip delay range 0.0002 ratio 0.0002
2 0.5,0.5 at budget 0 statuses 22222222 nfev 9 19 objective range 2.6480-2.6480 nonfinite 0 largest spread 0.006 rear_grip delay range 0.0006 ratio 0.0005
2 0.6,0.6 at budget 0 statuses 22222222 nfev 12 13 objective range 2.6625-2.6625 nonfinite 0 largest spread 0.007 rear_grip delay range 0.0001 ratio 0.0003
3 1,0.5 at budget 0 statuses 22222222 nfev 10 16 objective range 2.6679-2.6705 nonfinite 0 largest spread 0.132 rear_grip delay range 0.0049 ratio 0.0031
3 0.5,0.5 at budget 0 statuses 22222222 nfev 14 19 objective range 2.5896-2.5969 nonfinite 0 largest spread 0.069 rear_stiffness delay range 0.0044 ratio 0.0006
3 0.6,0.6 at budget 0 statuses 22222222 nfev 19 27 objective range 2.5964-2.6078 nonfinite 0 largest spread 0.039 rear_grip delay range 0.0037 ratio 0.0004

rotations complete for the three predicted arms: [1, 2, 3] ; arms reported pooled: ['1,0.5', '0.5,0.5', '0.6,0.6']
check dates pooled: 27

CHECK RMSE
| Turn type | Formula | (0.5, 0.5) | (1, 0.5) | (0.6, 0.6) | (1, 0.5) minus (0.5, 0.5): mean (se), by rotation | (0.6, 0.6) minus (0.5, 0.5): mean (se), by rotation | (0.5, 0.5) minus formula: mean (se), plus 2 se |
|---|---:|---:|---:|---:|---|---|---|
| Gentle | 1.166 | 1.113 | 1.191 | 1.127 | +0.078 (0.015), t = +5.2; +0.062 / +0.096 / +0.081 | +0.014 (0.004), t = +3.4; +0.004 / +0.029 / +0.011 | -0.053 (0.050), +0.048 |
| Medium | 2.032 | 1.842 | 1.930 | 1.860 | +0.087 (0.017), t = +5.1; +0.090 / +0.043 / +0.141 | +0.018 (0.007), t = +2.7; +0.015 / +0.002 / +0.044 | -0.190 (0.047), -0.096 |
| Near limit | 3.168 | 2.720 | 2.804 | 2.760 | +0.084 (0.019), t = +4.4; +0.094 / +0.084 / +0.069 | +0.040 (0.021), t = +1.9; +0.019 / +0.016 / +0.100 | -0.447 (0.037), -0.372 |
| Direction change | 6.309 | 5.469 | 5.453 | 5.777 | -0.016 (0.013), t = -1.3; -0.018 / -0.029 / +0.002 | +0.308 (0.295), t = +1.0; +0.011 / -0.014 / +1.143 | -0.840 (0.070), -0.700 |
| All | 3.921 | 3.410 | 3.444 | 3.638 | +0.034 (0.011), t = +3.0; +0.036 / +0.026 / +0.040 | +0.227 (0.202), t = +1.1; +0.016 / +0.001 / +0.850 | -0.511 (0.031), -0.450 |

PAIRED DETAIL (arm minus (0.5,0.5), pooled): mean, sd, se, dates, share below zero
1,0.5
                    mean      sd  dates   below      se
kind                                                   
gentle            0.0782  0.0780     27  0.1111  0.0150
medium            0.0873  0.0887     27  0.1111  0.0171
near limit        0.0840  0.0976     26  0.3462  0.0191
direction change -0.0160  0.0643     26  0.6538  0.0126
all               0.0338  0.0594     27  0.3333  0.0114
0.6,0.6
                    mean      sd  dates   below      se
kind                                                   
gentle            0.0145  0.0220     27  0.2222  0.0042
medium            0.0181  0.0349     27  0.2963  0.0067
near limit        0.0399  0.1085     26  0.3462  0.0213
direction change  0.3079  1.5053     26  0.5769  0.2952
all               0.2274  1.0477     27  0.3704  0.2016

MODEL MINUS FORMULA pooled, per arm: mean (se) plus 2 se
1,0.5 gentle: +0.025 (0.060) +0.144 | medium: -0.102 (0.056) +0.009 | near limit: -0.363 (0.042) -0.279 | direction change: -0.856 (0.076) -0.704 | all: -0.477 (0.035) -0.407
0.5,0.5 gentle: -0.053 (0.050) +0.048 | medium: -0.190 (0.047) -0.096 | near limit: -0.447 (0.037) -0.372 | direction change: -0.840 (0.070) -0.700 | all: -0.511 (0.031) -0.450
0.6,0.6 gentle: -0.039 (0.053) +0.068 | medium: -0.172 (0.050) -0.071 | near limit: -0.408 (0.041) -0.325 | direction change: -0.532 (0.308) +0.085 | all: -0.284 (0.202) +0.120

PER ROTATION daily check RMSE (deg/s) by arm: gentle / medium / near limit / direction change / all
1 1,0.5 1.217 / 1.965 / 2.994 / 5.644 / 3.462 | formula 1.355 / 2.145 / 3.378 / 6.503 / 3.942
1 0.5,0.5 1.156 / 1.876 / 2.900 / 5.662 / 3.426 | formula 1.355 / 2.145 / 3.378 / 6.503 / 3.942
1 0.6,0.6 1.160 / 1.890 / 2.919 / 5.673 / 3.442 | formula 1.355 / 2.145 / 3.378 / 6.503 / 3.942
1 0.5,1 1.161 / 1.881 / 2.976 / 5.693 / 3.466 | formula 1.355 / 2.145 / 3.378 / 6.503 / 3.942
2 1,0.5 1.232 / 1.824 / 2.677 / 5.860 / 3.494 | formula 1.098 / 1.939 / 3.041 / 6.806 / 3.989
2 0.5,0.5 1.136 / 1.780 / 2.593 / 5.889 / 3.469 | formula 1.098 / 1.939 / 3.041 / 6.806 / 3.989
2 0.6,0.6 1.166 / 1.782 / 2.609 / 5.875 / 3.470 | formula 1.098 / 1.939 / 3.041 / 6.806 / 3.989
3 1,0.5 1.097 / 2.010 / 2.651 / 4.689 / 3.351 | formula 0.956 / 1.973 / 2.983 / 5.437 / 3.803
3 0.5,0.5 1.015 / 1.869 / 2.583 / 4.687 / 3.311 | formula 0.956 / 1.973 / 2.983 / 5.437 / 3.803
3 0.6,0.6 1.027 / 1.914 / 2.683 / 5.829 / 4.160 | formula 0.956 / 1.973 / 2.983 / 5.437 / 3.803

STEADY BIAS on check dates pooled (deg/s): mean (se) by kind
1,0.5 gentle: +0.38 (0.11) | medium: +0.12 (0.13) | near limit: -0.32 (0.16) | direction change: -0.44 (0.14)
0.5,0.5 gentle: +0.30 (0.11) | medium: +0.14 (0.14) | near limit: -0.28 (0.17) | direction change: -0.34 (0.14)
0.6,0.6 gentle: +0.32 (0.11) | medium: +0.13 (0.14) | near limit: -0.29 (0.17) | direction change: -0.39 (0.14)
formula gentle: +0.00 (0.11) | medium: +0.22 (0.16) | near limit: +0.15 (0.23) | direction change: +0.33 (0.18)

BIAS BY LONGITUDINAL G, fit frame, bin -0.8 to -0.5 and below -0.8, per rotation
1 1,0.5 below -0.8: +2.21 -0.8 to -0.5: +2.65 slope raw -2.722 smooth -2.536 check raw -2.807 check smooth -2.661
1 0.5,0.5 below -0.8: +0.51 -0.8 to -0.5: +1.19 slope raw -1.020 smooth -0.764 check raw -1.142 check smooth -0.928
1 0.6,0.6 below -0.8: +1.55 -0.8 to -0.5: +1.60 slope raw -1.486 smooth -1.249 check raw -1.614 check smooth -1.420
1 0.5,1 below -0.8: +2.23 -0.8 to -0.5: +1.42 slope raw -1.458 smooth -1.141 check raw -1.754 check smooth -1.526
2 1,0.5 below -0.8: +2.49 -0.8 to -0.5: +2.23 slope raw -2.543 smooth -2.357 check raw -2.160 check smooth -1.859
2 0.5,0.5 below -0.8: +0.55 -0.8 to -0.5: +0.72 slope raw -0.624 smooth -0.330 check raw -0.331 check smooth +0.067
2 0.6,0.6 below -0.8: +1.87 -0.8 to -0.5: +1.29 slope raw -1.339 smooth -1.094 check raw -1.006 check smooth -0.656
3 1,0.5 below -0.8: +1.58 -0.8 to -0.5: +2.72 slope raw -2.695 smooth -2.559 check raw -2.970 check smooth -2.907
3 0.5,0.5 below -0.8: +0.65 -0.8 to -0.5: +1.39 slope raw -1.042 smooth -0.817 check raw -1.127 check smooth -0.937
3 0.6,0.6 below -0.8: +5.68 -0.8 to -0.5: +2.46 slope raw -1.949 smooth -1.828 check raw -1.964 check smooth -1.861

WALL AT THE FIT: all braking development turns (grid, refined); fit-frame braking turns (grid, refined); counts by rear grip
1 1,0.5 (1.6, 1.51) (1.6, 1.52) 1.5:6 1.51:5 1.52:3 1.53:1 1.54:1 1.55:0 1.56:0 1.57:0 1.58:0 1.59:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
1 0.5,0.5 (1.4, 1.39) (1.4, 1.39) 1.3:568 1.38:13 1.39:3 1.4:2 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
1 0.6,0.6 (1.5, 1.45) (1.5, 1.45) 1.4:24 1.44:7 1.45:2 1.46:1 1.47:1 1.48:0 1.49:0 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
1 0.5,1 (1.9, 1.81) (1.8, 1.79) 1.7:80 1.78:20 1.79:12 1.8:11 1.81:5 1.82:3 1.83:2 1.84:2 1.85:1 1.86:1 1.87:1 1.88:1 1.89:1 1.9:1 2.0:0
2 1,0.5 (1.5, 1.47) (1.5, 1.48) 1.4:52 1.46:9 1.47:5 1.48:4 1.49:1 1.5:1 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
2 0.5,0.5 (1.4, 1.35) (1.4, 1.34) 1.3:112 1.33:17 1.34:6 1.35:1 1.36:0 1.37:0 1.38:0 1.39:0 1.4:0 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
2 0.6,0.6 (1.5, 1.44) (1.5, 1.44) 1.4:16 1.43:6 1.44:2 1.45:1 1.46:1 1.47:0 1.48:0 1.49:0 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
3 1,0.5 (1.5, 1.41) (1.4, 1.37) 1.3:299 1.36:35 1.37:28 1.38:18 1.39:11 1.4:9 1.41:5 1.42:4 1.43:1 1.44:1 1.45:0 1.46:0 1.47:0 1.48:0 1.49:0 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
3 0.5,0.5 (1.4, 1.33) (1.4, 1.33) 1.3:75 1.32:13 1.33:4 1.34:1 1.35:0 1.36:0 1.37:0 1.38:0 1.39:0 1.4:0 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0
3 0.6,0.6 (1.4, 1.39) (1.4, 1.37) 1.3:302 1.36:21 1.37:8 1.38:6 1.39:2 1.4:1 1.5:0 1.6:0 1.7:0 1.8:0 1.9:0 2.0:0

TRAINING OBJECTIVE relative to (0.5,0.5), percent
1 1,0.5 2.6528 +2.26%
1 0.5,0.5 2.5942 +0.00%
1 0.6,0.6 2.6001 +0.23%
1 0.5,1 2.6145 +0.78%
2 1,0.5 2.7222 +2.80%
2 0.5,0.5 2.6480 +0.00%
2 0.6,0.6 2.6625 +0.55%
3 1,0.5 2.6679 +3.02%
3 0.5,0.5 2.5896 +0.00%
3 0.6,0.6 2.5964 +0.26%
