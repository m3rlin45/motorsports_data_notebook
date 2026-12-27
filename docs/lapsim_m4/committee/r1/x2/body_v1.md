
## 2. Verdicts

All 168 starts finished on tolerance (none on the 100-evaluation budget; the largest evaluation count was 77), none was rejected, and no simulation
output was nonfinite in any table. Gate: rotation 1's control gave 3.335 on all 8 starts, rear grip 2.000, rear stiffness 45.000.
Rotations are written r1 / r2 / r3. No patch: the harness expresses every arm.

| # | Prediction (by) | Verdict | Numbers, r1 / r2 / r3 |
|---|---|---|---|
| 1 | A: rear stiffness below 40 in every rotation (physics) | **not met** (2 of 3) | 35.01 / 45.00 (at the bound) / 26.85; control 45.00 in all |
| 2 | A: rear grip below 1.9 in every rotation (physics) | **met** | 1.541 / 1.527 / 1.803; control 2.000 in all |
| 3 | A: bias in the -0.8 to -0.5 g bin within 1.5 deg/s (physics) | **not met** (2 of 3) | fit frame, sample mean: +1.23 / +0.63 / +1.77 (control +3.42 / +3.19 / +3.82). Date means: +0.99 / +0.39 / +1.26 (se 0.35), which would pass. Check frame: +0.99 / +0.76 / +1.85 |
| 4 | A: training loss at least 2% below control (physics) | **not met** (2 of 3) | -2.69% / -3.03% / -1.41%; mean -2.38% |
| 5 | A: extremes at front grip +10% cut to a tenth or fewer (physics) | **met** on the fit frame | fit frame 18 (5 / 4 / 9) to 0. Check frame 14 (3 / 0 / 11) to 3 (3 / 0 / 0), which is not a tenth |
| 6 | A: slice loss within 2% of its best at rear grip 1.5 (physics) | **not met** (2 of 3) | fit draw: +0.00% / +0.00% / +7.59% above the best. Fit frame: 0.00% / 0.00% / +1.98% |
| 7 | S0: slope within 1 deg/s per g of zero (numerics) | **not met** (0 of 3) | raw effort +1.14 / +1.001 / -1.76; smoothed +1.76 / +1.57 / -1.72 (same verdict). r3's fit has 73 extreme turns on its fit frame |
| 8 | S0: rear stiffness below 45 (numerics) | **not met** (0 of 3) | 45.000 / 45.000 / 44.995, all at the bound |
| 9 | S0: ratio at least 15.5 (numerics) | **not met** (0 of 3) | 15.01 / 14.90 / 15.04 (control 14.01 / 14.12 / 14.62) |
| 10 | Arms with p = 1: slope stays below -2 (numerics) | **met** | control, raw -3.34 / -3.32 / -3.63; smoothed -3.17 / -3.16 / -3.51. C's exponent ended at 0.58 to 0.62, so C is not a p = 1 arm |

| Kill clause | Fired? | Numbers |
|---|---|---|
| 1. Under A and C, rear stiffness at 44.9 or more in two or more rotations | **not fired** as registered (both arms) | A: 1 rotation (r2). C: 2 rotations (r1, r2; r3 is 38.57). Read as "either arm", it fires on C |
| 2. Training loss not below control in two or more rotations | **not fired** | A below in 3 of 3 (above); C below in 3 of 3 (-2.90% / -3.25% / -1.68%) |
| 3. Front grip +10% extremes not at least halved | **not fired** for A; C fails it | fit frame: control 18, A 0, C 364 (0 / 0 / 364). Check frame: control 14, A 3, C 183 |
| 4. A's slice loss at rear grip 1.5 more than 2% above its best | **fired in r3 only** | fit draw +7.59% in r3 (4.178 against 3.883 at 1.8, no extreme turn); 0.00% in r1 and r2. On r3's whole fit frame +1.98% |

**Overall: a kill criterion fired.** Clause 4 fired for A in r3 only (the slate does not say how many rotations it needs; I registered
"per rotation"). Clauses 1 to 3 did not fire for A. C alone fails clause 3, and clause 1 if that is read as "either arm".

## 3. Results

**Selected fits**, r1 / r2 / r3 (loss = pooled yaw RMSE in deg/s on the 240-turn fit draw; stiffness per radian). No front grip or front stiffness
is within 0.5% of a bound in any fit; they, every start and the spread over the best three starts are in `x2/summary_full.md` S1 and `x2/tables.md` T1.

| arm | loss | vs control | ratio | delay (s) | rear grip | rear stiffness | exponent | rear values within 0.5% of a bound | starts within 1% of best |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| control | 3.335 / 3.522 / 3.939 |  | 14.01 / 14.12 / 14.62 | 0.107 / 0.113 / 0.125 | 2.000 / 2.000 / 2.000 | 45.00 / 45.00 / 45.00 |  | both / both / both | 8/8, 6/8, 8/8 |
| A | 3.245 / 3.415 / 3.883 | -2.69% / -3.03% / -1.41% | 15.07 / 14.95 / 15.12 | 0.088 / 0.099 / 0.102 | 1.541 / 1.527 / 1.803 | 35.01 / 45.00 / 26.85 |  | none / stiffness / none | 8/8, 8/8, 8/8 |
| B | 3.250 / 3.426 / 3.889 | -2.53% / -2.73% / -1.27% | 14.76 / 14.66 / 14.93 | 0.103 / 0.108 / 0.122 | 2.000 / 2.000 / 1.994 | 45.00 / 45.00 / 45.00 |  | both / both / both | 8/8, 5/8, 8/8 |
| S0 | 3.299 / 3.454 / 3.903 | -1.09% / -1.94% / -0.91% | 15.01 / 14.90 / 15.04 | 0.090 / 0.095 / 0.105 | 1.758 / 1.951 / 1.574 | 45.00 / 45.00 / 45.00 |  | stiffness / stiffness / stiffness | 8/8, 7/8, 8/8 |
| C | 3.238 / 3.408 / 3.873 | -2.90% / -3.25% / -1.68% | 14.94 / 14.86 / 15.01 | 0.099 / 0.103 / 0.101 | 1.640 / 1.677 / 1.406 | 45.00 / 45.00 / 38.57 | 0.616 / 0.611 / 0.578 | stiffness / stiffness / none | 16/16, 15/16, 16/16 |
| D | 3.236 / 3.409 / 3.876 | -2.96% / -3.22% / -1.58% | 15.08 / 14.97 / 15.14 | 0.086 / 0.099 / 0.102 | 1.495 / 1.526 / 1.782 | 32.61 / 45.00 / 26.62 |  | none / stiffness / none | 8/8, 8/8, 8/8 |

- The published agreement check (best three within 1%) passes in all 18 fits, but near-tied second solutions exist in five of them:
  control r3 (+0.5% loss; front grip C 1.45 against 1.31), B r3 (+0.2%; rear grip 1.71 against 1.99), C r3 (the selected rear grip 1.406
  comes from 4 of 16 starts; ten others sit at rear grip 1.72 to 1.75, +0.26%), S0 r2 (one start +0.16% with rear stiffness 10.0 and
  delay 0.007 s) and S0 r3 (three starts +0.6% with rear stiffness 32.6 to 37.5 and rear grip 1.90 to 1.95).
- Under A and D rear stiffness is weakly held: starts within 1% of the best span 34.9 to 35.7 (A r1) and 26.6 to 27.2 (A r3), fits stop after
  6 to 16 evaluations, and the selected value differs by rotation (35.0, 45.0, 26.9). Ratio is 14.86 to 15.14 in every A, C, D and S0 fit.

**Extreme turns** (|sideways speed| above forward speed at any step), total over rotations (r1 / r2 / r3). Fit frames have 4,498 / 5,693 / 5,145
turns, check frames 3,170 / 1,975 / 2,523. Nothing is refitted for the 10% changes.

| arm | fit frame: at the fit | ratio x0.9 | ratio x1.1 | front grip x0.9 | front grip x1.1 | check frame: at the fit | front grip x1.1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| control | 0 (0 / 0 / 0) | 1 (1 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 18 (5 / 4 / 9) | 0 (0 / 0 / 0) | 14 (3 / 0 / 11) |
| A | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 3 (3 / 0 / 0) |
| B | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 1 (1 / 0 / 0) | 0 (0 / 0 / 0) | 1 (0 / 0 / 1) |
| S0 | 74 (1 / 0 / 73) | 94 (1 / 0 / 93) | 54 (1 / 0 / 53) | 0 (0 / 0 / 0) | 192 (18 / 0 / 174) | 14 (0 / 0 / 14) | 102 (31 / 1 / 70) |
| C | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 364 (0 / 0 / 364) | 1 (0 / 0 / 1) | 183 (0 / 0 / 183) |
| D | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 0 (0 / 0 / 0) | 24 (24 / 0 / 0) | 0 (0 / 0 / 0) | 26 (26 / 0 / 0) |

All fit draws are clean at the fit. By speed drop, the fit-frame extremes at front grip +10% are: control 15 of 18 in windows losing over 20 m/s;
S0 150 of 192; C 194 of 364, with 43 in windows losing under 10 m/s; D 20 of 24 (bins in `x2/summary_full.md`, S2).

**Bias against longitudinal g** on the fit frame (deg/s, positive = model turns too much). The seven bin columns are sample means averaged over
the three rotations; then the registered bin and the slopes per rotation. About 11,000 samples per rotation in the -0.8 to -0.5 bin, under 1,100 below -0.8.

| arm | below -0.8 | -0.8 to -0.5 | -0.5 to -0.3 | -0.3 to -0.1 | -0.1 to 0.1 | 0.1 to 0.3 | above 0.3 | -0.8 to -0.5 by rotation | same, date means (se) | slope, raw effort | slope, smoothed | slope, check frame, raw |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| control | +6.49 | +3.47 | +0.25 | +0.00 | +0.20 | -0.75 | -1.33 | +3.42 / +3.19 / +3.82 | +3.13 (0.37) / +2.71 (0.36) / +3.16 (0.40) | -3.34 / -3.32 / -3.63 | -3.17 / -3.16 / -3.51 | -3.56 / -2.71 / -3.81 |
| A | +0.72 | +1.21 | -0.62 | -0.20 | +0.47 | -0.12 | -0.81 | +1.23 / +0.63 / +1.77 | +0.99 (0.34) / +0.39 (0.34) / +1.26 (0.35) | -0.71 / -0.17 / -1.09 | -0.38 / +0.23 / -0.81 | -0.85 / +0.20 / -1.19 |
| B | +3.35 | +2.08 | -0.24 | -0.08 | +0.38 | -0.34 | -0.99 | +2.05 / +1.98 / +2.21 | +1.82 (0.38) / +1.63 (0.35) / +1.66 (0.38) | -1.78 / -1.89 / -1.80 | -1.45 / -1.61 / -1.47 | -1.96 / -1.43 / -1.88 |
| S0 | +6.18 | +1.01 | -1.25 | -0.45 | +0.49 | +0.11 | -0.32 | -0.34 / -0.33 / +3.70 | -0.33 (0.41) / -0.49 (0.34) / +1.76 (1.12) | +1.14 / +1.00 / -1.76 | +1.76 / +1.57 / -1.72 | +0.71 / +1.40 / -0.18 |
| C | +2.77 | +1.73 | -0.42 | -0.14 | +0.43 | -0.21 | -0.89 | +1.38 / +1.23 / +2.58 | +1.17 (0.35) / +0.95 (0.34) / +1.87 (0.46) | -0.93 / -0.94 / -1.85 | -0.55 / -0.59 / -1.71 | -1.10 / -0.54 / -1.93 |
| D | -1.37 | +1.18 | -0.45 | -0.11 | +0.45 | -0.16 | -0.84 | +1.36 / +0.50 / +1.68 | +1.13 (0.35) / +0.30 (0.33) / +1.21 (0.35) | -1.03 / -0.19 / -1.08 | -0.77 / +0.21 / -0.81 | -1.05 / +0.10 / -1.23 |
| formula | -0.81 | -0.52 | -1.09 | -0.08 | +0.82 | +0.45 | -1.14 | -0.63 / -0.51 / -0.42 | -0.58 (0.35) / -0.69 (0.36) / -0.77 (0.36) | +1.18 / +0.88 / +0.98 | +1.67 / +1.29 / +1.40 | +0.89 / +1.25 / +1.08 |

**Rear-grip slice** at the selected fit, no refit: pooled RMSE on the fit draw (extreme turns on the draw; on the whole fit frame).

| rear grip | control r1 | control r2 | control r3 | A r1 | A r2 | A r3 |
|---|---:|---:|---:|---:|---:|---:|
| 1.3 | 123.484 (66; 1109) | 88.355 (45; 916) | 63.680 (49; 1136) | 91.393 (32; 369) | 39.636 (15; 100) | 106.768 (51; 750) |
| 1.4 | 57.443 (31; 521) | 44.718 (22; 468) | 34.951 (29; 562) | 3.311 (0; 2) | 3.428 (0; 0) | 7.938 (3; 15) |
| 1.5 | 37.633 (16; 282) | 33.808 (12; 190) | 21.968 (19; 351) | 3.247 (0; 0) | 3.416 (0; 0) | 4.178 (0; 0) |
| 1.6 | 28.900 (9; 121) | 22.541 (7; 53) | 10.783 (6; 166) | 3.248 (0; 0) | 3.417 (0; 0) | 3.900 (0; 0) |
| 1.8 | 8.029 (4; 12) | 7.748 (4; 8) | 4.117 (0; 3) | 3.266 (0; 0) | 3.425 (0; 0) | 3.883 (0; 0) |
| 2.0 | 3.335 (0; 0) | 3.522 (0; 0) | 3.939 (0; 0) | 3.284 (0; 0) | 3.433 (0; 0) | 3.891 (0; 0) |
| 3.0 | 3.313 (0; 0) | 3.499 (0; 0) | 3.934 (0; 0) | 3.329 (0; 0) | 3.455 (0; 0) | 3.928 (0; 0) |

Control: from 2.0 to 3.0 the loss changes by -0.67% / -0.66% / -0.13%; the lowest rear grip with no extreme turn on the fit frame is 2.0 / 2.0 / 1.9.
A: 1.5 / 1.4 / 1.5, and the loss rises 0.7 to 1.4% from 2.0 to 3.0, with its lowest value at 1.5 / 1.5 / 1.8.

**Check frames**, yaw RMSE per date, paired differences pooled over the 27 check dates (each date is checked once): mean (standard error),
sign of the mean in r1, r2, r3, and in brackets mean plus two standard errors against the formula. 26 dates for the last two turn types.

| arm | pair | gentle | medium | near limit | direction change | all |
|---|---:|---:|---:|---:|---:|---:|
| control | minus formula | +0.245 (0.087) +++ [+0.42] | +0.112 (0.086) -++ [+0.29] | -0.245 (0.074) --- [-0.10] | -0.823 (0.112) --- [-0.60] | -0.357 (0.057) --- [-0.24] |
| A | minus formula | +0.107 (0.073) -++ [+0.25] | -0.071 (0.069) -++ [+0.07] | -0.452 (0.057) --- [-0.34] | -0.937 (0.085) --- [-0.77] | -0.529 (0.043) --- [-0.44] |
| A | minus control | -0.138 (0.034) --- | -0.184 (0.032) --- | -0.207 (0.043) --- | -0.114 (0.054) --- | -0.172 (0.035) --- |
| B | minus formula | +0.152 (0.078) -++ [+0.31] | -0.031 (0.072) -++ [+0.11] | -0.403 (0.060) --- [-0.28] | -0.933 (0.085) --- [-0.76] | -0.503 (0.043) --- [-0.42] |
| B | minus control | -0.093 (0.021) --- | -0.144 (0.024) --- | -0.158 (0.025) --- | -0.110 (0.056) --- | -0.146 (0.036) --- |
| S0 | minus formula | +0.133 (0.077) -++ [+0.29] | +0.142 (0.238) -++ [+0.62] | -0.095 (0.162) --+ [+0.23] | -0.188 (0.479) --+ [+0.77] | +0.159 (0.338) --+ [+0.84] |
| S0 | minus control | -0.113 (0.047) --- | +0.030 (0.216) --+ | +0.150 (0.152) --+ | +0.635 (0.413) +++ | +0.517 (0.307) --+ |
| C | minus formula | +0.084 (0.071) -++ [+0.23] | -0.061 (0.070) -++ [+0.08] | -0.432 (0.057) --- [-0.32] | -0.704 (0.260) --+ [-0.18] | -0.357 (0.165) --+ [-0.03] |
| C | minus control | -0.161 (0.024) --- | -0.173 (0.028) --- | -0.188 (0.037) --- | +0.119 (0.187) --+ | +0.000 (0.130) --+ |
| D | minus formula | +0.106 (0.073) -++ [+0.25] | -0.073 (0.069) -++ [+0.06] | -0.465 (0.057) --- [-0.35] | -0.946 (0.086) --- [-0.77] | -0.537 (0.043) --- [-0.45] |
| D | minus control | -0.140 (0.036) --+ | -0.186 (0.032) --- | -0.221 (0.042) --- | -0.123 (0.055) --- | -0.179 (0.036) --- |

A, B and D differ from the control by the protocol's rule (beyond two standard errors, same sign in at least two rotations) in every turn type
except B in direction change; C and S0 do so in gentle (C also medium and near limit) and are worse in direction change in r3
(C 5.57 and S0 7.22 against control 4.95 deg/s). Per-rotation and per-date tables: `x2/summary_full.md` S5, `x2/eval/per_date_check_*.csv`.

**Steady bias** on check dates (deg/s, mean over dates, setups A / B / C with 9 / 13 / 5 dates), gentle turns: control +0.69 / +0.91 / +0.25,
A +0.42 / +0.75 / +0.35, C +0.46 / +0.71 / +0.31, formula -0.11 / +0.02 / +0.16 (standard errors 0.05 to 0.36). Every type, setup, arm and
rotation: `x2/tables.md` T6 and `x2/summary_full.md` S6.

## 4. What this does and does not show

- A weaker load law lowers training loss in every rotation (A, C, D by 1.4 to 3.25%, B by 1.3 to 2.7%) and removes most of the trend of bias with
  braking (slope from about -3.4 to between -0.2 and -1.1 under A). Physics' magnitudes were too strong in one rotation each time (r3 for loss, bias and slice).
- With p = q = 0.5, rear grip leaves its bound in all three rotations and the fit frame is free of extreme turns down to rear grip 1.4 or 1.5,
  against 1.9 or 2.0 under the shipped law. Rear stiffness is not settled: one rotation at the bound, and the other two 8 units apart.
- p = 0.7, q = 0.9 (B) gains almost as much loss but keeps rear grip and rear stiffness on their bounds in all three rotations.
- Stiffness independent of load (S0) does not do what numerics predicted: rear stiffness stays at 45, the ratio stays near 15.0, and the
  slope is +1.0 to +1.1 in r1 and r2. In r3 it selects a fit with 73 extreme turns on its fit frame although its 240-turn draw has none.
- A fitted exponent (C) lands at 0.58 to 0.62 in the selected fits (0.55 to 0.62 over all 48 starts), but does not protect the fit: in r3
  the lowest-cost start has rear grip 1.406, at the edge of the cliff, with 364 extreme turns at front grip +10% and one at the fit on the check frame.
- The brake split on top of A (D) changes the loss by 0.3% or less and the fitted values little; in r1 it gives 24 extremes at front grip +10% where A has none.
- Not shown: anything about held-out or chronological dates; whether p or q alone carries the effect (only B and S0 separate them);
  how much of the r3 behaviour is the 240-turn draw (X4's question). Fit frames of different rotations share dates, so the three rotations are not independent.

## 5. Exploratory

- Fit-draw RMSE by turn type (`x2/summary_full.md` S7): under A gentle falls from 1.41 / 1.36 / 1.25 to 1.18 / 1.14 / 1.17; direction change moves by 1.5% or less.

## 6. Nonblockers

- `h.at_bounds` cannot flag a parameter near a lower bound of zero (its tolerance is relative), which matters only for a fitted exponent near 0.
- `uv run` in the worktree prints a deprecation warning about the `if-necessary-or-explicit` pre-release mode on every call.

## 7. Wall time and what was not run

Header 15:29 UTC, report 16:07 UTC. Gate 73 s; 168 single-start fits 1,358 s on 6 processes (the machine's load average was about 32);
evaluation 455 s on 6 processes. Everything in the slate's X2 was run. Scripts and raw outputs are in `r1/x2/`: `x2_fit.py`, `x2_eval.py`,
`x2_summary.py`, `x2_tables.py`, `x2_extra.py`, `fits/` (one JSON per start), `eval/` (per-turn tables, slices, per-date check RMSE),
`summary_full.md` (every start, per-rotation protocol tables), `tables.md`, logs. Draw seed 814, 20 per cell.
