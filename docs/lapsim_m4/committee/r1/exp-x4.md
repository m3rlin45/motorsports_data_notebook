# Experiment X4: how much of a fit is the draw, the evaluation budget and the loss

## 1. Header (written before any run; frozen)

Experimenter x4, round 1, commit 81f33cfaea31, worktree m4-x4, 8 CPU cores. Written 2026-12-25 before any Python was run.

**Mechanism under test** (numerics H4, validation H3). The shipped fit uses 96 turns and 36 evaluations with pooled squared error.
A dozen turns carry most of that loss and gentle turns almost none, so the fitted values, and the gentle result in particular,
are claimed to be properties of the draw. More turns and a loss that mirrors the score are claimed to remove this.

**Predictions on record (copied from the slate).**
- Numerics: at 96 turns the ratio's range over draws is at least 1.0 and loss on other draws at least 10% above own-draw loss;
  at the larger size, at most 0.3 and 3%.
- Validation: sd of gentle check RMSE across 96-turn draws at least 0.10 deg/s; the score-matched loss on many turns at least halves it.

**Kill criteria (copied from the slate).** At 96 turns the ratio range is under 0.3 and the inflation under 3%; gentle sd under 0.05.
Read as two criteria: (K1, numerics) ratio range under 0.3 AND inflation under 3%; (K2, validation) gentle sd under 0.05 deg/s.

**Groups.** Rotation 1 only: fit on G2 = folds {2, 3} and G3 = {4, 8}, check on G1 = {0, 1, 6}, from `h.dev()` (development
training turns; outer folds 5 and 9 never touched). Formula refitted per setup on the fit groups with `h.formula_fit`.

**Arms** (all: shipped model `h.SHIPPED`, tanh, shipped bounds, the 8 stable starts, harness unchanged).
| Arm | Draw | Turns asked | max_nfev | Loss |
|---|---|---:|---:|---|
| control | `h.draw(fit_df, 20, 814)` | 240 | 100 | pooled |
| P96-200, P96-36 | `h.draw(fit_df, 8, seed)`, five seeds | 96 | 200, 36 | pooled |
| P480-200, P480-36 | `h.draw(fit_df, 40, seed)`, five seeds | 480 | 200, 36 | pooled |
| ship-200, ship-36 | `h.draw_shipped(fit_df, 814)` (per setup only), reference | 96 | 200, 36 | pooled |
| S480-200 | the same five 40-per-cell draws | 480 | 200 | score-matched |

**Seeds.** Draw seeds 814, 815, 816, 817, 818 (814 is the control's seed). Starts: `h.stable_starts(3)`, identical in every arm.

**Control.** The standard fit of the slate, `h.fit(h.draw(fit_df, 20, 814), h.SHIPPED)`, run first. It must give loss 3.335,
rear grip 2.000 and rear stiffness 45.000; if it does not, nothing else is run.

**Score-matched loss.** `labels` = (date, kind) of each drawn turn, weight = 1 / (number of dates in the draw having that kind):
the objective is the mean over the four turn types of the mean over dates of RMSE. Budget max_nfev 200 (the slate does not give
one; 200 makes it one change from P480-200).

**Definitions fixed now (the slate leaves them open).**
- Selected fit of an arm and seed: the start with the lowest objective (`fits[0]`).
- Judged budget: max_nfev 200 is primary for every prediction and kill (numerics' own test names 200). max_nfev 36 is reported
  beside it, and the report says if any verdict would flip.
- Ratio range: largest minus smallest selected ratio over the five `h.draw` seeds. The shipped-style draw is reference only.
- Inflation: pooled RMSE of seed i's selected fit on seed j's draw, divided by its pooled RMSE on its own draw, minus 1; the
  primary number is the median over the 20 ordered pairs (i, j) of one size. Mean and range are also given.
- Gentle check RMSE: `h.daily(h.evaluate(check_df, ...)).loc["gentle", "sse"]`, the mean over check dates of gentle RMSE (deg/s).
  Gentle sd: standard deviation (n - 1) of that number over the five seeds.
- "At least halves": gentle sd of S480-200 is at most half the gentle sd of P96-200. The gentle sd of P480-200 is shown beside
  it so that the number of turns and the loss can be told apart.
- "Stops at budget": optimizer status 0.
- Draws of 40 per cell can be short and can share turns when a cell holds few turns; realized sizes and pairwise overlap are
  reported beside the verdicts.

**Primary number.** Gentle sd and ratio range of P96-200. Predicted: at least 0.10 deg/s and at least 1.0.

**Run order and stop rule.** Control; P96-200 and ship-200; P480-200; P96-36, ship-36, P480-36; S480-200. No new fit starts after
about 45 minutes of run time; anything not run is listed in section 7 as "not run", not as "not met".

**Not done.** No held-out or chronological score, no rotation 2 or 3, no change to the model, bounds or harness, no tuning.

---
(Everything below this line was written after the runs.)

## 2. Verdicts

Judged at max_nfev 200 (primary, as frozen). At max_nfev 36 every selected fit is the same (ratio within 0.002, check RMSE within 0.0001), so no verdict flips.

| # | Prediction | By | Number | Verdict |
|---|---|---|---|---|
| 1 | 96 turns: ratio range over draws at least 1.0 | numerics | 1.23 (13.72 to 14.95) | **met** |
| 2 | 96 turns: loss on other draws at least 10% above own-draw loss | numerics | median +1.5% (mean +3.6%, range -23% to +46%, 20 pairs) | **not met** |
| 3 | larger size: ratio range at most 0.3 | numerics | 0.40 (14.07 to 14.47) | **not met** |
| 4 | larger size: inflation at most 3% | numerics | median +0.8% (mean +0.8%, range -11% to +14%) | **met** |
| 5 | 96 turns: sd of gentle check RMSE across draws at least 0.10 deg/s | validation | 0.079 (1.478, 1.403, 1.414, 1.265, 1.359) | **not met** |
| 6 | score-matched loss on many turns at least halves it | validation | 0.013, which is 0.17 of 0.079 | **met** |

Kill criteria: **K1 not fired** (ratio range 1.23 is not under 0.3; its inflation half alone, 1.5%, is under 3%).
**K2 not fired** (gentle sd 0.079 is not under 0.05).

Read beside the verdicts:
- Five draws give a loose sd: the 95% interval for the true sd behind 0.079 (five normal values) is 0.047 to 0.227, which holds
  both the 0.10 of prediction 5 and the 0.05 of K2. Prediction 5 is "not met" on the point value only.
- Prediction 6 is mostly the number of turns: the pooled loss on the same draws already gives 0.022 (0.28 of 0.079).
- "Inflation" mostly measures how hard each draw is: own-draw loss runs from 3.30 to 4.36 over the 96-turn draws, 9 of the 20
  pairs are at +10% or more and 10 are negative. Against the other draw's own fit instead (exploratory), a foreign fit costs a
  median +1.1% at 96 turns (largest +17% and +10%, the fits of seeds 817 and 818 on seed 816's draw) and +0.4% at the larger
  size (largest +1.9%). Predictions 2 and 4 keep their verdicts on that reading.
- The larger draws hold 476 turns, not 480 (setup C has 36 gentle turns), and two seeds' draws share 150 of them on average (143
  to 154) because five of the twelve cells hold under 200 turns. Their spread understates independent draws, which helps
  predictions 4 and 6 (the 0.013 and 0.022 are understated the same way) and makes the miss of prediction 3 conservative. The 96-turn draws share 10 of 96 turns (7 to 12).

## 3. Results (rotation 1: fit frame 4,498 turns on 16 dates, check frame 3,170 turns on 11 dates)

Labels: P = pooled loss, S = score-matched loss; 96 or 480 = turns asked; -200 or -36 = max_nfev; ship = `h.draw_shipped`.
"Loss" is the fit's own objective on its own draw (deg/s). Check RMSE is the mean over the 11 check dates of per-date RMSE (deg/s).
Steady bias is predicted minus measured yaw on steady samples, averaged within each date and then over dates (deg/s).

**Control** (240 turns, max_nfev 100) reproduces the slate: all 8 starts at loss 3.335, stopped on tolerance after 12 to 51
evaluations; ratio 14.006, delay 107 ms, rear grip 2.000 and rear stiffness 45.000 (both at the upper bound), front grip 1.266 /
1.183 / 1.346 and front stiffness 27.8 / 32.6 / 23.8 (A / B / C); ratio spread over the best three 0.001. No extreme at the fit;
at front grip +10%, 3 on check turns and 5 on the fit frame; at ratio -10%, 1 on the fit frame. Check RMSE against the formula,
per-date paired difference (mean +/- se): gentle 1.386 / 1.355 (+0.031 +/- 0.124), medium 2.127 / 2.145 (-0.019 +/- 0.156), near
limit 3.024 / 3.378 (-0.354 +/- 0.153), direction change 5.529 / 6.503 (-0.974 +/- 0.159), all 3.476 / 3.942 (-0.466 +/- 0.078).
Steady bias on check dates, A / B / C (se about 0.2 to 0.5; C is one date): gentle +0.22 / +0.78 / -0.26, medium -0.41 / +0.54 /
-0.53, near limit -0.98 / -0.02 / +0.21, direction change -0.99 / -0.37 / -0.14.

**Arms** (five seeds each; sd over seeds in brackets). Every selected fit in every arm has rear grip 2.000 and rear stiffness
45.000 (upper bounds), no other parameter within 0.5% of a bound, stopped on tolerance, and its best three starts agree within 1%
(over those three, ratio spread at most 0.007 and no parameter spread above 0.09%). No nonfinite output anywhere. No extreme at any fit, at front grip -10% or at
ratio +/-10% (the control's one aside).

| Arm | Turns | Ratio min to max (range) | Delay ms | Loss min to max | Starts stopped at budget | Starts over 1% above best | Gentle | Medium | Near limit | Direction change | All | Gentle steady bias | Extremes at front grip +10%, check / fit frame, per seed |
|---|---:|---|---|---|---:|---:|---|---|---|---|---|---|---|
| control | 240 | 14.01 | 107 | 3.335 | 0 of 8 | 0 of 8 | 1.386 | 2.127 | 3.024 | 5.529 | 3.476 | +0.431 | 3 / 5 |
| P96-200 | 96 | 13.72 to 14.95 (1.23) | 95 to 132 | 3.30 to 4.36 | 0 of 40 | 8 of 40 | 1.384 (0.079) | 2.101 (0.038) | 3.043 (0.034) | 5.520 (0.056) | 3.480 (0.020) | +0.435 (0.152) | 0, 0, 0, 9, 11 / 4, 2, 4, 11, 13 |
| P96-36 | 96 | same | same | same | 14 of 40 | 13 of 40 | same | same | same | same | same | same | same |
| P480-200 | 476 | 14.07 to 14.47 (0.40) | 107 to 115 | 3.64 to 4.13 | 0 of 40 | 1 of 40 | 1.371 (0.022) | 2.083 (0.014) | 3.029 (0.035) | 5.518 (0.019) | 3.470 (0.023) | +0.457 (0.040) | 0, 3, 0, 0, 2 / 3, 3, 3, 2, 6 |
| P480-36 | 476 | same | same | same | 20 of 40 | 20 of 40 | same | same | same | same | same | same | same |
| S480-200 | 476 | 15.05 to 15.25 (0.19) | 74 to 80 | 2.70 to 2.79 (pooled 3.69 to 4.20) | 0 of 40 | 4 of 40 | 1.220 (0.013) | 2.026 (0.011) | 3.155 (0.010) | 5.733 (0.018) | 3.574 (0.011) | +0.106 (0.019) | 5, 6, 4, 2, 1 / 7, 5, 9, 5, 6 |
| ship-200 | 96 | 14.65 | 104 | 2.750 | 3 of 8 | 3 of 8 | 1.292 | 2.008 | 2.997 | 5.532 | 3.449 | +0.403 | 3 / 2 |
| ship-36 | 96 | same | same | same | 4 of 8 | 3 of 8 | same | same | same | same | same | same | same |
| formula | | | | | | | 1.355 | 2.145 | 3.378 | 6.503 | 3.942 | | |

The five type columns are check RMSE. "same": the selected fit equals the max_nfev 200 one (largest ratio difference 0.002,
largest check RMSE difference 0.0001). Every front-grip extreme is in a window whose speed drop is over 15 m/s (125 of the 139 in
the control and max_nfev 200 rows are over 20 m/s).

**Budget and starts.** Every start that stopped at the budget, and every start more than 1% above the best, is one of the four
starts with rear grip 1.6 (stable starts 0, 1, 4, 5); the four starting at 1.9 always reach the selected fit (within 30 evaluations
with the pooled loss, 51 with the score-matched loss).
With 200 evaluations no `h.draw` start stops at the budget (largest use: 81 pooled, 128 score-matched), but some rear-grip-1.6
starts end on tolerance in other basins with an interior rear grip: P96 seed 816 (4 starts, loss 6.37 to 6.42 against 4.12, rear
grip 1.13 to 1.16, ratio 9.2 to 10.2), P96 seed 818 (4 starts, 4.02 to 4.04 against 3.955, rear grip 1.61 to 1.65), P480 seed
818 (1 start, 4.59 against 4.03, rear grip 1.60), S480 seed 818 (4 starts, 3.114 against 2.759, rear grip 1.85), and ship-200
start 0 (2.774 against 2.750, rear grip 1.745, front grip A 1.38 against 1.25): the only other basin inside the 1% window, though
the best three still agree. Three more ship-200 starts were still moving at 200 evaluations. None of these was the best.

**P96-200 per seed.** Differences are per-date paired on the 11 check dates, mean +/- se, deg/s.

| Seed | Ratio | Delay ms | Loss | Gentle check RMSE | Gentle, model minus formula | Gentle, fit minus control | Gentle steady bias |
|---|---:|---:|---:|---:|---|---|---|
| 814 | 13.72 | 116 | 3.586 | 1.478 | +0.123 +/- 0.142 | +0.092 +/- 0.022 | +0.59 +/- 0.21 |
| 815 | 14.23 | 114 | 4.359 | 1.403 | +0.048 +/- 0.133 | +0.017 +/- 0.018 | +0.51 +/- 0.20 |
| 816 | 14.02 | 113 | 4.118 | 1.414 | +0.059 +/- 0.133 | +0.028 +/- 0.014 | +0.52 +/- 0.20 |
| 817 | 14.66 | 95 | 3.303 | 1.265 | -0.090 +/- 0.096 | -0.121 +/- 0.034 | +0.26 +/- 0.17 |
| 818 | 14.95 | 132 | 3.955 | 1.359 | +0.004 +/- 0.107 | -0.027 +/- 0.035 | +0.29 +/- 0.18 |

Ranges over seeds for the other arms: P480-200 gentle 1.345 to 1.397, minus formula -0.010 to +0.042 (se 0.12 to 0.13), minus control
-0.041 to +0.011 (se 0.004 to 0.027); S480-200 1.204 to 1.233, minus formula -0.151 to -0.122 (se 0.08), minus control -0.182 to -0.153.

**Score-matched against control**, per-date paired on check dates, mean over the five seeds of (mean +/- se): gentle -0.166 +/-
0.055, medium -0.101 +/- 0.061, near limit +0.132 +/- 0.057, direction change +0.204 +/- 0.049, all +0.098 +/- 0.032 deg/s. For
P480-200 the same means are within 0.05 of zero for every type. Gentle steady bias by setup on check dates, mean over seeds
(A / B / C): P96-200 +0.21 / +0.76 / -0.04; P480-200 +0.23 / +0.78 / +0.02; S480-200 -0.11 / +0.35 / -0.03.

## 4. What this does and does not show

- The draw matters at 96 turns, less than predicted for the gentle result: across five stratified draws the ratio moves by 1.23
  and gentle check RMSE by 0.21 (sd 0.079). Seeds 814 and 817 differ from the 240-turn control on gentle by +0.092 +/- 0.022 and
  -0.121 +/- 0.034: opposite signs, each over three standard errors.
- The evaluation budget changed no selected fit: 11 of 11 draws give the same fit at 36 and at 200 evaluations. At 36 a third to a
  half of the starts are unconverged, but they are the rear-grip-1.6 starts and none was the best.
- More turns shrink the spread (ratio range 0.40, gentle sd 0.022) but not to numerics' 0.3, even with draws that share 31% of turns.
- The score-matched loss gives the tightest fits (ratio range 0.19, gentle sd 0.013) and a different fit: ratio about 15.15 against
  14.29, delay about 78 ms against 111, gentle check RMSE lower by 0.15 than pooled on the same draws and gentle steady bias +0.11
  against +0.46, with near-limit and direction-change check RMSE higher by 0.13 and 0.21. That is a trade between turn types on one
  rotation; the protocol's rule for calling a variant different needs two of three rotations, which X4 does not have.
- Nothing here moves the rear axle off its bounds: 28 of 28 selected fits have rear grip 2.000 and rear stiffness 45.000.
- Not shown: rotations 2 and 3; larger draws that share no turns; more than five seeds; the shipped-style draw's own variation
  (one draw, reference only). No held-out or chronological score was computed.

## 5. Exploratory

- Validation's memo also predicted a ratio sd of at least 2.5% at 96 turns: 3.4% (P96-200), 1.0% (P480-200), 0.6% (S480-200).
- Gentle margin against the formula plus two standard errors on check dates (the limit is +0.25): control 0.28; P96-200 0.10 to
  0.41; P480-200 0.22 to 0.31; S480-200 0.00 to 0.04.

## 6. Nonblockers

- `h.draw(fit_df, 40, seed)` silently returns 476 turns in rotation 1 (setup C has 36 gentle turns); the slate's "480" is nominal.
- Rotation 1's check group has setup C on one date only, so per-setup steady bias for C has no standard error.

## 7. Wall time, files, what was not run

- Everything in the header was run: 28 fits including the control (224 starts), each selected fit evaluated on every draw, the
  check frame and the fit frame. Nothing was skipped at the deadline. No code change, so no patch; `sl status` in m4-x4 is clean.
- Driver wall time 52 minutes on 8 processes (2026-12-25), 6.1 core-hours of fitting; about 61 minutes from assignment to tables.
  The machine's load average was about 30 for most of the run, so seconds per fit are inflated.
- In `r1/x4/`: `x4_run.py` (driver), `x4_report.py` (tables), `run.log`, `starts.csv` (every start: loss, parameters, evaluations,
  status), `summary.csv` (one row per selected fit), `cross.csv` (each fit on every draw), `paired.csv`, `steady.csv`, `arms.csv`,
  `draws.json`, `eval/*.pkl` (per-turn tables), `report_out.txt` (printed tables, with per-date check RMSE of the control), three `x4_peek*.py` (extra printed numbers).
