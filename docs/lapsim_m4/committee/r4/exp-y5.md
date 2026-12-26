# Experiment Y5: gripping turns under power and braking (effort booking; a rear stiffness that falls with longitudinal force)

## 1. Summary

**Verdict: both kills fired on seed 814. Neither arm removes V1's under-rotation under power or under hard braking; no row of the
figure moves by more than 0.11. Y5 hands round 5 no surviving gripping arm.** Arm A+B and seeds 815 and 816 were not run, as the
header ruled. The three gates passed first (V1 reproduced exactly: 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4).

| Check dates, 27 dates, 7,668 turns (95% intervals; A's and B's levels: section 3.2) | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding |
|---|---:|---:|---:|---:|---:|---:|---:|
| V1 (re-simulated) | 17.16 (15.2 to 19.3) | 11.40 (10.2 to 12.9) | 11.23 (10.6 to 11.9) | 12.88 (11.9 to 14.0) | 24.71 (20.5 to 28.8) | 12.37 (11.5 to 13.2) | 40.39 (36.1 to 44.9) |
| A, effort booking (T1 inputs) | 17.19 | 11.41 | 11.24 | 12.92 | 24.74 | 12.41 | 40.43 |
| A minus V1 | +0.03 (-0.01 to +0.08) | +0.01 (-0.01 to +0.03) | +0.01 (-0.01 to +0.04) | +0.04 (-0.01 to +0.09) | +0.04 (-0.04 to +0.12) | +0.04 (+0.001 to +0.08) | +0.04 (-0.12 to +0.26) |
| B, rear stiffness falls with force (candidate arm) | 17.15 | 11.29 | 11.22 | 12.87 | 24.70 | 12.34 | 40.42 |
| B minus V1 | -0.01 (-0.03 to +0.01) | -0.11 (-0.20 to -0.03) | -0.01 (-0.05 to +0.04) | -0.01 (-0.04 to +0.03) | -0.01 (-0.04 to +0.02) | -0.02 (-0.04 to -0.001) | +0.03 (-0.001 to +0.06) |

- **A: kill fired on both clauses.** Gain under brake over 5 bar above 0.8 lateral g 0.935 (V1 0.935; needed 0.95). Gripping +0.04, the
  wrong way (needed -0.3). Numerics's near limit 12.3 and gripping 11.7 to 12.0 missed. Fitted bias 0.56 / 0.70 / 0.56 by rotation.
- **B: kill fired on the bias clause.** Bias at 0.9 to 1.1 lateral g above 0.25 g of acceleration -2.65 deg/s (V1 -2.85; needed within
  1.43). Gentle -0.11, medium -0.01 and no extreme: those clauses did not fire. Physics's gripping 11.9 to 12.2, near limit 12.4 to
  12.7 and all 16.8 to 17.1 missed. Fitted k 0.10 / 0.10 / 0.14 by rotation.
- **Both fits are clean:** 8 of 8 starts within 1%, nothing at a bound, no extreme or nonfinite output at the fit or at ratio and front
  grip +-10% on any frame, gate margins within 0.02 deg/s of V1's, no cliff. "Sliding unchanged" held. My predictions: section 3.1.

**What the committee should conclude.**
1. With V1's rear (grip 2.0, stiffness blind to force) it does not matter where the force is booked: A took a quarter of the
   deceleration off the brakes (14% to the rear, 10% to the body) and the fit took the freed front capacity back (front grip -0.9
   to -2.5%). T1 inputs bring nothing as used here; with a rear that responds (A+B) they are untested, the header barred that run.
2. In the one form tested, the fit wants the rear stiffness to fall only a little (k 0.10 to 0.14: times 0.94 in the kill cell;
   objective -0.15 to -0.27%). The bias under power shrinks by 7% while the over-rotation under braking beyond 0.6 g at low lateral g
   grows (+1.59 to +1.87, +1.67 to +2.22 deg/s). Reading, not tested: one k for drive and braking is held between the two.
3. The differences from V1 are the size of V1's own spread over seeds (0.004 to 0.010 deg/s by type, `r2/z3/seeds.csv`).

## 2. What was run

- **Header:** `r4/y5/header_frozen.md`, sha256 028fe22a... in `header.sha256`, written and hashed at 21:47 (file times), before
  any scored run. The time written inside it ("about 22:10") is wrong; the file was not edited afterwards.
- **Before the header (no score):** `peek.py` (brake, throttle and gear values on 200 turns of rotation 1's fit frame),
  `peek2.py` (layout of the saved V1 files; whether every development window has the driver channels: all 7,668 do),
  `neutral_check.py` (module against harness on the same 200 turns: identical arrays with both switches off).
- **Module:** `y5model.py`. It copies the harness's `_forces`, `_integrate`, `prepare` and `run`, adds one branch each for k and
  for the booking, and puts its `prepare` and `run` in place of the harness's in memory (`install()`), so `h.fit` and `h.evaluate`
  themselves do the fitting and the scoring. `data/` is untouched (its five hashed files still match `r4/hashes.sha256`); no
  tracked file changed; nothing committed.
- **Inputs.** B uses V1's inputs only. A adds brake pressure, throttle and gear at each fix, interpolated between fixes like the
  other inputs; no smoothing, nothing ahead of the next fix, nothing set by turn type, flag, session, circuit or position. The new
  value of each arm is one number for all setups.
- **Arms scored on check dates in this experiment:** two (A and B), beside V1's re-simulation. Named candidate arm: B.
- **Gates (`y5_run.py gates`, `gates.json`, `gate3_out.txt`):** (1) V1's saved values through the module on the three check
  frames: every column of the saved tables identical (largest difference 0.0), rows as above. (2) The module's fit with no new
  value, rotation 1: 2.6119 on 8 of 8 starts, ratio 15.712. (3) Table code on V1: bias -2.851 (physics -2.85), gains 0.941 and 0.921
  (numerics 0.94, 0.92), phases 0.95 / 0.94 / 1.01.
- **Arms (`y5_run.py fit A B --seeds 814`, `run_AB_814.log`, `fits.jsonl`, `eval/`):** seed 814, rotations 1 to 3, 40 turns per
  cell (476 / 476 / 468 turns on 16 / 18 / 20 dates), eight starts, 200 evaluations allowed (9 to 15 used, every start stopped on
  tolerance), six processes. Check frames 3,170 / 1,975 / 2,523 turns on 27 dates together; fit frames 4,498 / 5,693 / 5,145.
- **Tables:** `y5_report.py V1 A B` (`report_out_814.txt`, `rows_814.csv`, `gate_814.csv`, `fits_814.csv`, `extremes_814.csv`,
  `cuts_*.csv`, `bias_*.csv`, `kills_814.json`); `y5_values.py` (`values_out.txt`); `y5_md.py` formats them.
- **Wall time:** gates 2 minutes, fits and evaluations 11 minutes, tables 2 minutes.
- **Not run, by the header's rule:** arm A+B (needs both kills unfired); B on seeds 815 and 816 (needs B's kill unfired).

**Deviations from the header.**
- `y5_report.py` was corrected once after the header: a merge check rejected the fit-frame tables because a window sits in two
  fit frames. The correction was made while running gate 3 on V1 alone, before any arm was fitted.
- `y5_values.py` is not in the header: fitted values beside V1's, the shares of deceleration that A's rule moves, and B's stiffness
  scale by regime. It computes no score.
- V1's fit-frame extremes are read from the saved round-2 tables, not re-simulated; its check-frame tables are re-simulated.
- In `fits.jsonl` the gate's eight `V1/r1/814` records each carry the wall time of the whole gate fit, so that fit's summed
  seconds in `fits_814.csv` are eight times too large.

## 3. Tables

### 3.1 Predictions against results (seed 814; kills read on unrounded values, `kills_814.json`)

| | Predicted | Result | |
|---|---|---|---|
| A, numerics: near limit | 12.3 | 12.92 | missed |
| A, numerics: gripping | 11.7 to 12.0 | 12.41 | missed |
| A, numerics: sliding | unchanged (within 0.5) | +0.04 | held |
| A, kill (a): gain, brake over 5 bar, lateral g above 0.8 | fires below 0.95 | 0.9354 (V1 0.9346) | **fired** |
| A, kill (b): gripping gain over V1 | fires under 0.3 | -0.042 | **fired** |
| A, mine: all / gentle / medium | 17.0 to 17.2 / 11.25 to 11.55 / 11.05 to 11.35 | 17.19 / 11.41 / 11.24 | held |
| A, mine: near limit / gripping | 12.5 to 12.85 / 12.1 to 12.35 | 12.92 / 12.41 | missed |
| A, mine: direction change / sliding | 24.5 to 24.8 / 39.9 to 40.9 | 24.74 / 40.43 | held |
| A, mine: gain; bias | 0.95 to 0.97; 0.30 to 0.55, at the lower bound in one rotation | 0.935; 0.56 / 0.70 / 0.56, no bound | missed |
| A, mine: which clause fires | gripping, not the gain | both | half right |
| B, physics: all / near limit / gripping | 16.8 to 17.1 / 12.4 to 12.7 / 11.9 to 12.2 | 17.15 / 12.87 / 12.34 | missed |
| B, physics: sliding | unchanged (within 0.5) | +0.03 | held |
| B, kill (a): bias, lateral g 0.9 to 1.1, acceleration above 0.25 g | fires beyond 1.43 | -2.653 (V1 -2.851) | **fired** |
| B, kill (b): gentle or medium worse by 0.2 | | -0.109, -0.010 | not fired |
| B, kill (c): any extreme at front grip x 1.1, check or fit frame | | 0 | not fired |
| B, mine: all / medium / near limit / direction change / gripping / sliding | 17.0 to 17.3 / 11.05 to 11.35 / 12.6 to 12.9 / 24.5 to 24.9 / 12.15 to 12.4 / 39.9 to 40.9 | 17.15 / 11.22 / 12.87 / 24.70 / 12.34 / 40.42 | held |
| B, mine: gentle | 11.3 to 11.6 | 11.29 | missed (better) |
| B, mine: bias; k; extremes on a check frame | -2.5 to -1.5; 0.3 to 1.5; none | -2.65; 0.10 to 0.14; none | missed; missed; held |
| B, mine: which clause fires | the bias | the bias | right |

### 3.2 Rows against V1 (figure with its 95% interval; arm minus V1 with its interval; 2,000 resamples of the dates having the row)

| Row | Turns | Dates | V1 | A | A minus V1 | B | B minus V1 |
|---|---:|---:|---|---|---|---|---|
| All | 7668 | 27 | 17.16 (15.2 to 19.3) | 17.19 (15.2 to 19.3) | +0.03 (-0.01 to +0.08) | 17.15 (15.2 to 19.3) | -0.01 (-0.03 to +0.01) |
| Gentle | 832 | 27 | 11.40 (10.2 to 12.9) | 11.41 (10.2 to 12.9) | +0.01 (-0.01 to +0.03) | 11.29 (10.1 to 12.8) | -0.11 (-0.20 to -0.03) |
| Medium | 2356 | 27 | 11.23 (10.6 to 11.9) | 11.24 (10.6 to 12.0) | +0.01 (-0.01 to +0.04) | 11.22 (10.6 to 11.9) | -0.01 (-0.05 to +0.04) |
| Near limit | 3556 | 26 | 12.88 (11.9 to 14.0) | 12.92 (11.9 to 14.0) | +0.04 (-0.01 to +0.09) | 12.87 (11.9 to 14.0) | -0.01 (-0.04 to +0.03) |
| Direction change | 924 | 26 | 24.71 (20.5 to 28.8) | 24.74 (20.5 to 28.9) | +0.04 (-0.04 to +0.12) | 24.70 (20.5 to 28.8) | -0.01 (-0.04 to +0.02) |
| Gripping | 7280 | 27 | 12.37 (11.5 to 13.2) | 12.41 (11.6 to 13.2) | +0.04 (+0.001 to +0.08) | 12.34 (11.5 to 13.2) | -0.02 (-0.04 to -0.001) |
| Sliding | 388 | 26 | 40.39 (36.1 to 44.9) | 40.43 (36.0 to 45.0) | +0.04 (-0.12 to +0.26) | 40.42 (36.1 to 44.9) | +0.03 (-0.001 to +0.06) |
| Runs of 0.3 s or more | 136 | 23 | 55.87 (49.0 to 63.0) | 55.95 (48.8 to 63.4) | +0.08 (-0.32 to +0.54) | 55.91 (48.9 to 63.1) | +0.04 (-0.08 to +0.11) |
| Runs of 0.12 to 0.3 s | 252 | 25 | 30.56 (27.8 to 33.9) | 30.50 (27.7 to 33.9) | -0.06 (-0.20 to +0.02) | 30.58 (27.8 to 33.9) | +0.01 (-0.02 to +0.04) |
| Direction change, flagged | 356 | 24 | 39.91 (35.4 to 44.8) | 39.95 (35.3 to 45.0) | +0.04 (-0.14 to +0.27) | 39.95 (35.4 to 44.8) | +0.04 (+0.01 to +0.07) |
| Direction change, unflagged | 568 | 26 | 13.26 (12.3 to 14.2) | 13.31 (12.4 to 14.2) | +0.05 (+0.0003 to +0.09) | 13.21 (12.2 to 14.1) | -0.06 (-0.09 to -0.02) |

Pooled value (100 x sqrt of summed squared error over summed squared yaw on the row's fixes), per-date RMSE difference against V1
on the same turns, and the figure by rotation (1 / 2 / 3):

| Row | Pooled V1 / A / B | A: RMSE difference per date, deg/s (se; dates below zero) | B: same | V1 by rotation | A by rotation | B by rotation |
|---|---|---|---|---|---|---|
| All | 18.51 / 18.58 / 18.51 | +0.006 (0.005; 33%) | -0.002 (0.002; 44%) | 17.22 / 17.92 / 16.13 | 17.27 / 17.96 / 16.12 | 17.19 / 17.93 / 16.13 |
| Gentle | 12.72 / 12.73 / 12.62 | +0.001 (0.001; 44%) | -0.011 (0.004; 67%) | 11.44 / 11.99 / 10.58 | 11.46 / 11.99 / 10.58 | 11.39 / 11.84 / 10.42 |
| Medium | 11.85 / 11.86 / 11.81 | +0.002 (0.002; 44%) | -0.002 (0.004; 63%) | 11.39 / 10.90 / 11.39 | 11.43 / 10.87 / 11.42 | 11.36 / 10.87 / 11.44 |
| Near limit | 13.53 / 13.62 / 13.52 | +0.009 (0.006; 31%) | -0.002 (0.004; 50%) | 13.38 / 12.78 / 12.17 | 13.43 / 12.84 / 12.17 | 13.35 / 12.79 / 12.17 |
| Direction change | 27.31 / 27.37 / 27.33 | +0.008 (0.009; 42%) | -0.002 (0.003; 42%) | 25.76 / 26.05 / 21.45 | 25.84 / 26.09 / 21.42 | 25.75 / 26.06 / 21.43 |
| Gripping | 12.90 / 12.96 / 12.87 | +0.008 (0.004; 26%) | -0.004 (0.002; 63%) | 12.62 / 12.22 / 12.16 | 12.67 / 12.27 / 12.17 | 12.58 / 12.21 / 12.14 |
| Sliding | 42.86 / 42.95 / 42.92 | +0.010 (0.021; 50%) | +0.007 (0.004; 19%) | 42.27 / 43.42 / 34.09 | 42.40 / 43.46 / 34.01 | 42.30 / 43.46 / 34.12 |
| Runs of 0.3 s or more | 55.10 / 55.28 / 55.18 | +0.018 (0.052; 39%) | +0.009 (0.013; 17%) | 61.56 / 54.29 / 50.12 | 61.76 / 54.34 / 50.08 | 61.53 / 54.36 / 50.23 |
| Runs of 0.12 to 0.3 s | 30.94 / 30.91 / 30.97 | -0.014 (0.013; 44%) | +0.003 (0.003; 36%) | 30.49 / 32.28 / 28.76 | 30.43 / 32.33 / 28.57 | 30.51 / 32.29 / 28.76 |
| Direction change, flagged | 43.08 / 43.17 / 43.14 | +0.008 (0.025; 50%) | +0.009 (0.004; 17%) | 42.97 / 41.47 / 34.16 | 43.13 / 41.46 / 34.08 | 43.01 / 41.53 / 34.19 |
| Direction change, unflagged | 13.08 / 13.12 / 13.03 | +0.010 (0.005; 27%) | -0.012 (0.004; 77%) | 14.11 / 12.72 / 12.59 | 14.14 / 12.82 / 12.61 | 14.03 / 12.71 / 12.51 |

### 3.3 The gate: per-date RMSE, model minus formula, deg/s (limit +0.25; formula refitted on each rotation's fit frame)

| Type | Dates | Formula, deg/s | V1 margin (se) | A margin (se) | B margin (se) | A by rotation | B by rotation |
|---|---:|---:|---|---|---|---|---|
| Gentle | 27 | 1.166 | -0.014 (0.056) | -0.013 (0.055) | -0.025 (0.054) | -0.19 / +0.10 / +0.12 | -0.20 / +0.08 / +0.10 |
| Medium | 27 | 2.032 | -0.198 (0.046) | -0.196 (0.047) | -0.199 (0.048) | -0.27 / -0.18 / -0.10 | -0.28 / -0.18 / -0.10 |
| Near limit | 26 | 3.168 | -0.422 (0.042) | -0.413 (0.041) | -0.424 (0.043) | -0.43 / -0.42 / -0.38 | -0.45 / -0.43 / -0.38 |
| Direction change | 26 | 6.309 | -0.824 (0.066) | -0.816 (0.067) | -0.826 (0.065) | -0.80 / -0.89 / -0.75 | -0.82 / -0.90 / -0.75 |
| Direction change, flagged | 24 | 10.554 | -1.363 (0.091) | -1.354 (0.096) | -1.353 (0.093) | -1.45 / -1.27 / -1.30 | -1.48 / -1.26 / -1.28 |
| Direction change, unflagged | 26 | 3.394 | -0.557 (0.062) | -0.547 (0.062) | -0.569 (0.063) | -0.57 / -0.63 / -0.42 | -0.59 / -0.65 / -0.44 |

V1's margins by rotation: gentle -0.19 / +0.10 / +0.12, medium -0.27 / -0.17 / -0.11, near limit -0.44 / -0.43 / -0.38,
direction change -0.82 / -0.90 / -0.74. Every type is within the limit in both arms, pooled and in each rotation.

### 3.4 Fits (selected start; stop status 2 is "stopped on tolerance")

| Fit | Objective | Evaluations | Stop | Starts within 1% | At budget | At bounds | Ratio | Delay, s | Front grip A / B / C | Front stiffness A / B / C | New value | New value over the eight starts | Largest relative range over starts within 1% |
|---|---:|---:|---:|---:|---:|---|---:|---:|---|---|---:|---|---:|
| V1/r1/814 | 2.6119 | 10 | 2 | 8 of 8 | 0 | none | 15.712 | 0.0645 | 1.335 / 1.314 / 1.437 | 27.13 / 29.72 / 23.80 |  |  | 0.4% |
| A/r1/814 | 2.6092 | 10 | 2 | 8 of 8 | 0 | none | 15.744 | 0.0666 | 1.310 / 1.282 / 1.413 | 27.19 / 29.86 / 23.83 | bias 0.559 | 0.558 to 0.561 | 0.5% |
| A/r2/814 | 2.6773 | 10 | 2 | 8 of 8 | 0 | none | 15.370 | 0.0712 | 1.199 / 1.264 / 1.394 | 30.18 / 29.11 / 23.21 | bias 0.695 | 0.691 to 0.707 | 2.4% |
| A/r3/814 | 2.6194 | 10 | 2 | 8 of 8 | 0 | none | 15.432 | 0.0816 | 1.242 / 1.271 / 1.380 | 29.03 / 29.47 / 22.80 | bias 0.562 | 0.561 to 0.572 | 2.1% |
| B/r1/814 | 2.6081 | 12 | 2 | 8 of 8 | 0 | none | 15.698 | 0.0629 | 1.340 / 1.315 / 1.437 | 26.60 / 29.11 / 23.37 | k 0.101 | 0.099 to 0.102 | 3.2% |
| B/r2/814 | 2.6660 | 10 | 2 | 8 of 8 | 0 | none | 15.268 | 0.0687 | 1.210 / 1.277 / 1.408 | 29.41 / 28.27 / 22.66 | k 0.104 | 0.103 to 0.106 | 2.7% |
| B/r3/814 | 2.6087 | 10 | 2 | 8 of 8 | 0 | none | 15.363 | 0.0772 | 1.264 / 1.296 / 1.409 | 28.19 / 28.49 / 22.14 | k 0.145 | 0.144 to 0.148 | 2.5% |

- V1's saved fits for comparison (`values_out.txt`): objective 2.6119 / 2.6701 / 2.6157. A: -0.10% / +0.27% / +0.14% against them;
  B: -0.15% / -0.15% / -0.27%. A's objective is worse than V1's in two of three rotations: its rule is not V1 at any bias.
- A's front grip against V1's, setups A / B / C: rotation 1 -1.9 / -2.5 / -1.6%; rotation 2 -0.9 / -1.0 / -0.9%; rotation 3
  -1.8 / -1.6 / -1.8%. B's front grip stays within 0.4% of V1's; its front stiffness is 1.8 to 3.2% lower.
- New values over rotations: bias 0.559, 0.695, 0.562 (range 0.14, a quarter of its size, against 0.003 to 0.016 over the starts
  of one fit); k 0.101, 0.104, 0.145 (range 0.044 against 0.003 to 0.004 over the starts of one fit).
- Starts: 8 of 8 within 1% of the best objective in all six fits; none at the evaluation budget; best three objectives equal to
  four decimals. No fitted value within 0.5% of a bound; k is not at its neutral bound (0.10 or more against a threshold of 0.01).

### 3.5 Extremes and nonfinite output (`h.evaluate`; simulated |sideways speed| > forward speed)

Zero in every cell for V1, A and B: at the fit and at ratio x 0.9, ratio x 1.1, front grip x 0.9 and front grip x 1.1; check
frames (7,280 gripping and 388 sliding turns) and fit frames (14,560 gripping and 776 sliding turn evaluations over the three
rotations). Nonfinite output: none. By rotation in `extremes_814.csv`.

Rows with ratio or front grip changed by 10% and no refit (check frames):

| Change | V1 all / gripping / sliding | A | B | Largest move of the sliding row |
|---|---|---|---|---|
| Ratio x 0.9 | 17.91 / 13.32 / 40.69 | 17.92 / 13.34 / 40.74 | 17.94 / 13.35 / 40.76 | +0.34 (B) |
| Ratio x 1.1 | 19.04 / 14.78 / 41.01 | 19.06 / 14.81 / 41.04 | 19.00 / 14.73 / 41.01 | +0.62 (V1) |
| Front grip x 0.9 | 17.89 / 13.48 / 40.30 | 17.92 / 13.52 / 40.38 | 17.88 / 13.46 / 40.34 | -0.08 (V1, B) |
| Front grip x 1.1 | 17.59 / 12.73 / 41.05 | 17.61 / 12.77 / 41.09 | 17.59 / 12.72 / 41.09 | +0.67 (B) |

No sliding row moves by more than 3: no fit on a cliff.

### 3.6 The frozen flag on the simulated yaw against the measured flag

| Arm | Sliding turns | Hit within 0.5 s | Miss, simulated run elsewhere | Miss, no simulated run | Hits among runs of 0.3 s or more | Gripping turns | False alarms | Onset error of hits, s (quartiles) |
|---|---:|---:|---:|---:|---|---:|---:|---|
| V1 | 388 | 6 | 0 | 382 | 2 of 136 | 7,280 | 0 | 0.00 / 0.16 / 0.35 |
| A | 388 | 7 | 0 | 381 | 3 of 136 | 7,280 | 0 | 0.00 / 0.32 / 0.40 |
| B | 388 | 5 | 0 | 383 | 2 of 136 | 7,280 | 0 | 0.00 / 0.00 / 0.32 |

Onset error is the simulated run's start minus the start of the turn's longest measured run. None of the three models slides.

### 3.7 Bias table as numerics's (`checks8.py`): gripping turns, 1,423,367 fixes

Share of each arm's own gripping squared error; % of rms yaw on the cut; gain = sum(model x gyro) / sum(gyro squared).
Gripping rms error: V1 2.556, A 2.569, B 2.551 deg/s.

| Phase | Fixes, % | Share of squared error V1 / A / B, % | % of rms yaw V1 / A / B | Gain V1 / A / B |
|---|---:|---|---|---|
| 1 brake over 5 bar | 17.9 | 19.7 / 20.2 / 20.6 | 14.9 / 15.2 / 15.2 | 0.951 / 0.952 / 0.957 |
| 2 light brake or decel | 8.0 | 9.4 / 9.2 / 9.5 | 12.2 / 12.2 / 12.3 | 0.956 / 0.967 / 0.953 |
| 3 coast | 20.4 | 11.3 / 11.1 / 11.0 | 9.4 / 9.3 / 9.2 | 1.008 / 1.010 / 1.004 |
| 4 part throttle | 22.6 | 29.9 / 29.8 / 29.6 | 12.2 / 12.2 / 12.1 | 0.972 / 0.968 / 0.972 |
| 5 throttle over 0.6 | 31.1 | 29.7 / 29.7 / 29.3 | 15.7 / 15.8 / 15.6 | 0.944 / 0.940 / 0.948 |

| Lateral g | Fixes, % | Share of squared error V1 / A / B, % | % of rms yaw V1 / A / B | Gain V1 / A / B |
|---|---:|---|---|---|
| (0.0, 0.4] | 14.1 | 6.6 / 6.8 / 7.2 | 24.0 / 24.4 / 24.9 | 1.066 / 1.067 / 1.071 |
| (0.4, 0.8] | 37.3 | 23.2 / 23.3 / 23.3 | 13.8 / 14.0 / 13.9 | 0.985 / 0.985 / 0.989 |
| (0.8, 1.1] | 35.5 | 47.7 / 47.4 / 46.9 | 12.6 / 12.6 / 12.5 | 0.964 / 0.963 / 0.965 |
| (1.1, 9.0] | 13.2 | 22.5 / 22.5 / 22.6 | 11.6 / 11.6 / 11.6 | 0.960 / 0.960 / 0.959 |

| Steering rate, deg/s | Wheel slip | Fixes, % | Share of squared error V1 / A / B, % | % of rms yaw V1 / A / B | Gain V1 / A / B |
|---|---|---:|---|---|---|
| steering rate over 60 | no slip value | 2.7 | 2.8 / 2.8 / 2.8 | 12.6 / 12.6 / 12.5 | 0.943 / 0.945 / 0.947 |
| steering rate over 60 | slip over 2% | 4.5 | 20.7 / 20.6 / 20.5 | 18.9 / 19.0 / 18.8 | 0.903 / 0.900 / 0.904 |
| steering rate over 60 | slip within 2% | 6.4 | 10.0 / 9.9 / 9.9 | 14.3 / 14.4 / 14.3 | 0.969 / 0.969 / 0.969 |
| under 60 | no slip value | 14.8 | 11.6 / 11.8 / 12.2 | 14.7 / 14.9 / 15.0 | 0.960 / 0.963 / 0.965 |
| under 60 | slip over 2% | 15.4 | 22.3 / 22.3 / 22.0 | 12.2 / 12.3 / 12.2 | 0.963 / 0.961 / 0.964 |
| under 60 | slip within 2% | 56.1 | 32.6 / 32.5 / 32.5 | 10.9 / 10.9 / 10.9 | 0.990 / 0.990 / 0.990 |

**A's kill cut** (brake over 5 bar and lateral g above 0.8; 102,635 fixes): gain V1 0.9346, A 0.9354, B 0.9378. By band, 0.8 to
1.1: 0.9412 / 0.9425 / 0.9452; above 1.1: 0.9207 / 0.9203 / 0.9223. Phase by lateral g:

| Phase | Lateral g | Fixes, % | Share of squared error V1 / A / B, % | % of rms yaw V1 / A / B | Gain V1 / A / B |
|---|---|---:|---|---|---|
| 1 brake over 5 bar | (0.0, 0.4] | 3.1 | 2.7 / 2.8 / 3.2 | 37.5 / 38.8 / 40.8 | 1.093 / 1.097 / 1.112 |
| 1 brake over 5 bar | (0.4, 0.8] | 7.6 | 6.7 / 7.0 / 7.2 | 17.8 / 18.3 / 18.5 | 0.989 / 0.992 / 1.002 |
| 1 brake over 5 bar | (0.8, 1.1] | 5.7 | 7.1 / 7.0 / 6.9 | 12.6 / 12.7 / 12.4 | 0.941 / 0.943 / 0.945 |
| 1 brake over 5 bar | (1.1, 9.0] | 1.5 | 3.3 / 3.3 / 3.2 | 12.5 / 12.6 / 12.4 | 0.921 / 0.920 / 0.922 |
| 2 light brake or decel | (0.0, 0.4] | 0.4 | 0.3 / 0.3 / 0.3 | 27.1 / 27.4 / 26.8 | 1.059 / 1.060 / 1.055 |
| 2 light brake or decel | (0.4, 0.8] | 1.9 | 1.3 / 1.3 / 1.2 | 14.4 / 14.5 / 14.2 | 0.987 / 0.991 / 0.983 |
| 2 light brake or decel | (0.8, 1.1] | 3.3 | 3.8 / 3.8 / 3.9 | 12.0 / 12.1 / 12.1 | 0.958 / 0.966 / 0.955 |
| 2 light brake or decel | (1.1, 9.0] | 2.4 | 4.0 / 3.9 / 4.1 | 11.6 / 11.4 / 11.7 | 0.946 / 0.962 / 0.944 |
| 3 coast | (0.0, 0.4] | 4.2 | 1.0 / 1.0 / 1.0 | 15.2 / 15.3 / 14.9 | 1.062 / 1.063 / 1.058 |
| 3 coast | (0.4, 0.8] | 7.6 | 3.0 / 2.9 / 2.9 | 9.4 / 9.4 / 9.2 | 1.013 / 1.013 / 1.008 |
| 3 coast | (0.8, 1.1] | 6.6 | 5.1 / 5.0 / 5.0 | 8.9 / 8.8 / 8.8 | 1.005 / 1.006 / 1.000 |
| 3 coast | (1.1, 9.0] | 2.0 | 2.2 / 2.2 / 2.2 | 9.3 / 9.3 / 9.3 | 1.001 / 1.004 / 0.998 |
| 4 part throttle | (0.0, 0.4] | 1.5 | 0.8 / 0.8 / 0.8 | 21.8 / 21.8 / 21.8 | 1.074 / 1.074 / 1.078 |
| 4 part throttle | (0.4, 0.8] | 5.6 | 4.4 / 4.4 / 4.4 | 13.3 / 13.2 / 13.1 | 0.975 / 0.973 / 0.977 |
| 4 part throttle | (0.8, 1.1] | 10.2 | 15.6 / 15.4 / 15.3 | 12.2 / 12.2 / 12.1 | 0.973 / 0.969 / 0.973 |
| 4 part throttle | (1.1, 9.0] | 5.3 | 9.1 / 9.2 / 9.2 | 11.4 / 11.5 / 11.4 | 0.968 / 0.963 / 0.967 |
| 5 throttle over 0.6 | (0.0, 0.4] | 4.8 | 1.9 / 1.9 / 1.9 | 24.2 / 24.3 / 24.6 | 1.051 / 1.051 / 1.063 |
| 5 throttle over 0.6 | (0.4, 0.8] | 14.6 | 7.8 / 7.7 / 7.7 | 15.1 / 15.1 / 14.9 | 0.963 / 0.962 / 0.971 |
| 5 throttle over 0.6 | (0.8, 1.1] | 9.7 | 16.1 / 16.1 / 15.8 | 16.2 / 16.3 / 16.1 | 0.927 / 0.923 / 0.930 |
| 5 throttle over 0.6 | (1.1, 9.0] | 2.0 | 3.9 / 3.9 / 3.8 | 13.5 / 13.7 / 13.5 | 0.943 / 0.937 / 0.943 |

### 3.8 Bias table as physics's (`d03_grip.py` table A): turn-signed mean error, deg/s, gripping turns

(model yaw minus gyro yaw) x sign of lateral g; negative means the model turns less than the car. Columns are longitudinal g
(GPS): hard braking on the left, acceleration on the right. **B's kill cell** is lateral g 0.9 to 1.1, longitudinal g above 0.25
(16,124 fixes, 1.1% of gripping fixes): V1 -2.851, A -2.962, B -2.653.

| Arm | Lateral g | (-2.0, -0.6] | (-0.6, -0.3] | (-0.3, -0.1] | (-0.1, 0.1] | (0.1, 0.25] | (0.25, 2.0] |
|---|---|---:|---:|---:|---:|---:|---:|
| V1 | (0.0, 0.3] | +1.59 | +0.74 | +0.45 | +0.61 | +0.63 | +0.54 |
| V1 | (0.3, 0.6] | +1.67 | +0.49 | +0.22 | +0.45 | +0.11 | -0.32 |
| V1 | (0.6, 0.9] | +0.95 | -0.45 | -0.32 | +0.11 | -0.55 | -1.64 |
| V1 | (0.9, 1.1] | -1.05 | -1.58 | -0.82 | -0.01 | -1.16 | -2.85 |
| V1 | (1.1, 2.0] | -3.52 | -2.78 | -1.21 | -0.50 | -1.35 | -2.64 |
| A | (0.0, 0.3] | +1.66 | +0.75 | +0.46 | +0.61 | +0.63 | +0.55 |
| A | (0.3, 0.6] | +1.86 | +0.52 | +0.24 | +0.45 | +0.10 | -0.32 |
| A | (0.6, 0.9] | +1.32 | -0.39 | -0.27 | +0.10 | -0.59 | -1.69 |
| A | (0.9, 1.1] | -0.62 | -1.51 | -0.69 | -0.06 | -1.29 | -2.96 |
| A | (1.1, 2.0] | -2.49 | -2.70 | -0.90 | -0.61 | -1.61 | -2.85 |
| B | (0.0, 0.3] | +1.87 | +0.80 | +0.44 | +0.58 | +0.67 | +0.63 |
| B | (0.3, 0.6] | +2.22 | +0.65 | +0.19 | +0.39 | +0.17 | -0.16 |
| B | (0.6, 0.9] | +1.59 | -0.25 | -0.38 | +0.01 | -0.49 | -1.43 |
| B | (0.9, 1.1] | -0.56 | -1.45 | -0.89 | -0.12 | -1.12 | -2.65 |
| B | (1.1, 2.0] | -2.91 | -2.71 | -1.28 | -0.60 | -1.32 | -2.46 |

Share of gripping fixes in each cell: `report_out_814.txt`, section 6b.

### 3.9 What the two rules do (descriptive, `values_out.txt`)

- **A's booking over the 7,668 development turns.** 58.5% of fixes are drive. Of the tires' deceleration after drag: 76.1% with the
  brake pressed (20.6% of fixes; split by the fitted bias), 13.8% as engine braking to the rear (9.6% of fixes), 10.1% to the body
  (11.2% of fixes: on throttle or gear 0 with no brake).
- **B's stiffness scale at the fitted k**, gripping check turns, mean by regime: 0.94 above 0.25 g of acceleration (rear force
  0.50 to 0.56 of rear load), 0.96 at 0.1 to 0.25 g, 0.98 near steady speed, 0.95 to 0.97 at 0.3 to 0.6 g of braking, 0.92 to 0.93
  beyond 0.6 g of braking (rear force 0.68 to 0.82 of rear load, because the fixed 35% rear brake share acts on an unloaded axle).

## 4. Limits

- **One form per arm.** B was tested as 1 / (1 + k x |force| / load), drive and braking alike, shared by the setups. A drive-only
  form, a different curve, or a larger k held fixed were not run; the reading that one k is held between power and braking comes
  from the bias table, not from a test. A was tested with one off-throttle threshold (0.05), one drag constant and no engine
  braking while the brake is pressed.
- **A can act only through the front axle.** V1's rear has grip 2.0 and a stiffness that ignores force, so force booked to the
  rear changes nothing there. A+B, where engine braking would soften the rear, was not run because both kills fired.
- **Seed 814 only**, as ruled. V1's spread over five seeds (`r2/z3/seeds.csv`, sd of the per-date RMSE margin over the 27 dates) is 0.009 /
  0.004 / 0.006 / 0.010 deg/s for gentle / medium / near limit / direction change. The arms' per-date RMSE differences from V1 are
  +0.001 / +0.002 / +0.009 / +0.008 (A) and -0.011 / -0.002 / -0.002 / -0.002 (B): about one such sd or less, at most 1.5 (A, near limit).
- **Intervals** resample dates and treat the three rotations' check dates as one sample of 27; the fitted values differ by rotation.
  The differences against V1 are paired on the same turns, which is why their intervals are narrow beside those of the levels.
- **B's kill cell is small** (1.1% of gripping fixes). The neighbouring cells tell the same story (table 3.8).
- **Diagnostics use measured signals** (`lat_g`, `long_g`, rpm, gear, the gyro's flag) as labels only; none enters a model.
  Wheel slip has no value on 17.6% of gripping fixes (gear changes, low speed or rpm).
- The fits used 40 turns per cell from each rotation's fit dates; nothing was tuned on check dates, and no held-out or
  chronological score was computed.

## 5. Nonblockers

- `h.at_bounds` uses a relative tolerance, so it cannot report a value sitting at a lower bound of zero; `y5model.bounds_hit` adds its own check for k.
- The brake channel reads exactly zero or above about 1 bar (nothing between) on the 200 turns looked at; "pressure above zero" therefore has a dead band of about 1 bar.
- Gear reads 0 on 13.6% of the fixes of those 200 turns; arm A books deceleration there to the body.
