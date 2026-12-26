# Y4: rear side force reduced by measured driven-wheel slip

Experimenter Y4 (m4-y4), round 4. Header `r4/y4/header_frozen.md` (sha256 e98f50a0..., hashed with `y4.py` before any scored run).
Numbers below are in `r4/y4/out_report.txt` (tables 1 to 8) and `r4/y4/out_posthoc.txt` (P1 to P4).

## 1. Summary

1. **Numerics's kill fires.** Y4-ii's sliding row is 41.1 (95% interval 36.4 to 46.1), above 36; against V1 on the same turns it is +0.7 (-0.2 to +1.9). The second limb does not fire on the point value: the gain on gripping fixes with positive slip over 2% is 0.954 (0.938 to 0.970; the interval includes 0.95), against V1's 0.944 on the same fixes, a rise of 0.010 (0.008 to 0.012).
2. **Numerics's prediction is missed in every row it expected to move.** Gentle and medium stay within 0.2, as predicted.

| | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Runs 0.3 s or more | Runs 0.12 to 0.3 s |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1 | 17.16 | 11.40 | 11.23 | 12.88 | 24.71 | 12.37 | 40.39 | 55.9 | 30.6 |
| Y4-i (ratios from fit dates) | 17.38 | 11.35 | 11.23 | 12.74 | 25.19 | 12.21 | 41.40 | 59.5 | 30.0 |
| Y4-ii (ratio per session) | 17.29 | 11.32 | 11.16 | 12.65 | 25.12 | 12.16 | 41.11 | 58.7 | 30.0 |
| Y4-ii minus V1 | +0.14 | -0.08 | -0.07 | -0.23 | +0.41 | -0.21 | +0.72 | +2.8 | -0.6 |
| its 95% interval | -0.14, +0.51 | -0.15, 0.00 | -0.10, -0.03 | -0.28, -0.18 | -0.11, +1.16 | -0.25, -0.17 | -0.16, +1.88 | +0.2, +6.7 | -0.8, -0.4 |
| Numerics predicted | 13.8 to 15.2 | within 0.2 | within 0.2 | | 19 to 21 | 11.5 to 12.0 | 28 to 33 | | |

3. **The result supports physics's view, by the rule fixed in the header:** its failure (a), "the rear is cut too little to saturate and sliding stays at 38 to 40" (41.1 here). Its failure (b) does not occur at the fit: no false alarm and no extreme on the 7,280 gripping turns.
4. **Why the rear is cut too little.** Live slip is over 5% in the second before the flagged run in 114 of the 136 long runs (no base rate here). The fit puts s0 at 0.106 to 0.117 (Y4-ii). Around the onset of a long run the smallest k is then 0.75 at the median, a rear grip of 1.5, which does not let go. Every Y4-ii start that ended with s0 under 0.09 (9 of 24) has a fit objective above V1's own (2.72 to 3.60 against 2.61 to 2.67).
5. **Where the cut is deep, the error grows (added after the results).** On the 23 sliding turns whose smallest k is under 0.55 (22 are long runs), V1 scores 70.0 and Y4-ii 77.6; 7 turns are worse by 20% or more and 1 is better. Six sliding turns pass 10 deg of simulated sideslip (largest 49 deg, one extreme); all six are worse than V1, by 1.2 to 2.2 times its squared error. That is "never slides or spins", inside the flagged turns.
6. **A small gain on gripping turns is real:** 12.37 to 12.16, and 30.6 to 30.0 on the short runs. The long runs get worse (55.9 to 58.7).
7. **Not a pass on the charter's list:** for Y4-ii one extreme at the fit (a sliding check turn) and 3 with front grip +10%; in rotation 2 only 2 of 8 starts are within 1% of the best. The gate is met in all four types. No value is at a bound.
8. **Calibration does not change the answer** (sliding 41.4 and 41.1). With ratios from fit dates the zero is off by more than 1% in 11 of the 72 check sessions (largest 5.5%).
9. **For the committee:** a multiplier on the rear's side force driven by measured slip, fitted by V1's procedure, does not take sliding below 36.

## 2. What was run

- **Module** `r4/y4/y4.py`: copies of `harness._axle`, `_forces`, `_integrate` with one changed line (rear side force times k); `harness.run` and `harness.prepare` rebound in process so `harness.fit` runs it. No file under `data/` and no tracked file was changed (`sl status` is empty), so there is no patch.
- **Before the header** (no merit number): `peek.py`; `dbg_inputs.py` and `dbg_model.py` on 192 turns of rotation 1's fit frame (`h.draw(fit1, 16, 4)`). See the first deviation for what else they read.
- **Known answer** (`y4_run.py`, first step): V1's saved fits through the module with s0 = 1e9 on the three check frames, both calibrations. Largest difference from the saved per-turn squared errors 0.0 (also for the four +-10% columns); rows 17.16 / 11.40 / 11.23 / 12.88 / 24.71 / 12.37 / 40.39.
- **Fits:** 2 calibrations x 3 rotations x 8 starts, seed 814, `h.draw(fit_df, 40, 814)` (476, 476, 468 turns), score loss, rear grip 2.0 and rear stiffness 35 pinned, 200 evaluations allowed (none reached it), 6 processes. Results in `fits.jsonl`, log in `run.log`.
- **Evaluations:** the selected start of each fit on its check frame (3,170 / 1,975 / 2,523 turns on 11 / 9 / 7 dates; 7,668 turns, 27 dates together) and on its fit frame (extremes). Files `eval/*.pkl`.
- **Tables:** `y4_report.py` (header's tables 1 to 8), `y4_posthoc.py` (P1, P2).
- **Wall time:** known answer 111 s; fits and evaluations 1,946 s in total; a start took 40 to 519 s.

**Deviations from the header.**
- **Wider than 200 turns before the header, inputs only.** The header says the debugging ran on 192 turns. The simulation, the comparison with the harness and the smoke fit did. But `peek.py` counted gear values over all 7,668 development windows, and `dbg_model.py` built rotation 1's slip tables, which read rpm, gear, speed and pedals of every development window (check dates included) and printed the calibration cells. No yaw, flag, simulation or score of a turn outside the 192 was read.
- `y4_posthoc.py` was written after the results: turns by depth of cut (P1), V1's fit objective beside Y4's (P2), an interval for the kill's gain (P3). It reads saved outputs only.
- V1's fit frames were not re-simulated; its row in table 4 is read from the saved round-2 evaluations (P4).
- For a row that not every date has, the bootstrap averages over the resampled dates that have it.
- Calibration (ii)'s zero check is zero by construction (same fixes); the scatter inside a session and gear is the informative figure.

**My own prediction (header).** Held: all 17.29 (16.7 to 17.3), gentle, medium, near limit 12.65, gripping 12.16, gain 0.954, s0 inside 0.06 to 0.30 and not at a bound, hits under 10%, no false alarm, no gripping extreme, the two calibrations within 1.0 on sliding. Missed: sliding 41.11 (I said at most 40.5), direction change 25.12 (at most 24.9), long runs +2.8 (I said within 2.5). I expected no harm on slides; there is some.

## 3. Tables

### Table 1. Rows, check dates of the three rotations (figure's form; 95% interval from 2,000 resamples of the 27 dates)

| Row | Turns | Dates | V1 | Y4-i | Y4-ii | Y4-i minus V1 | Y4-ii minus V1 | Pooled V1 / i / ii |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| All | 7,668 | 27 | 17.16 (15.1 to 19.2) | 17.38 (15.2 to 19.5) | 17.29 (15.1 to 19.4) | +0.22 (-0.10 to +0.65) | +0.14 (-0.14 to +0.51) | 18.5 / 18.7 / 18.7 |
| Gentle | 832 | 27 | 11.40 (10.2 to 12.8) | 11.35 (10.1 to 12.8) | 11.32 (10.1 to 12.8) | -0.05 (-0.11 to +0.01) | -0.08 (-0.15 to +0.00) | 12.7 / 12.6 / 12.6 |
| Medium | 2,356 | 27 | 11.23 (10.6 to 11.9) | 11.23 (10.6 to 11.9) | 11.16 (10.5 to 11.8) | +0.01 (-0.07 to +0.13) | -0.07 (-0.10 to -0.03) | 11.8 / 11.8 / 11.8 |
| Near limit | 3,556 | 26 | 12.88 (11.8 to 14.1) | 12.74 (11.8 to 13.9) | 12.65 (11.6 to 13.8) | -0.13 (-0.26 to +0.03) | -0.23 (-0.28 to -0.18) | 13.5 / 13.3 / 13.3 |
| Direction change | 924 | 26 | 24.71 (20.6 to 28.8) | 25.19 (20.8 to 29.6) | 25.12 (20.7 to 29.6) | +0.48 (-0.08 to +1.24) | +0.41 (-0.11 to +1.16) | 27.3 / 28.0 / 28.0 |
| Gripping | 7,280 | 27 | 12.37 (11.5 to 13.2) | 12.21 (11.4 to 13.0) | 12.16 (11.3 to 13.0) | -0.15 (-0.24 to -0.05) | -0.21 (-0.25 to -0.17) | 12.9 / 12.7 / 12.7 |
| Sliding | 388 | 26 | 40.39 (36.1 to 45.0) | 41.40 (36.7 to 46.4) | 41.11 (36.4 to 46.1) | +1.02 (+0.01 to +2.39) | +0.72 (-0.16 to +1.88) | 42.9 / 44.3 / 44.2 |
| Runs of 0.3 s or more | 136 | 23 | 55.87 (48.8 to 63.4) | 59.50 (50.1 to 70.4) | 58.66 (49.8 to 68.4) | +3.62 (+0.37 to +8.74) | +2.78 (+0.15 to +6.66) | 55.1 / 58.1 / 57.9 |
| Runs of 0.12 to 0.3 s | 252 | 25 | 30.56 (27.6 to 34.2) | 30.04 (27.1 to 33.7) | 29.96 (27.0 to 33.7) | -0.53 (-0.75 to -0.33) | -0.60 (-0.82 to -0.39) | 30.9 / 30.4 / 30.4 |
| Direction change, unflagged | 568 | 26 | 13.26 (12.3 to 14.2) | 12.99 (12.0 to 13.9) | 13.00 (12.0 to 13.9) | -0.27 (-0.39 to -0.16) | -0.26 (-0.35 to -0.18) | 13.1 / 12.8 / 12.8 |
| Direction change, flagged | 356 | 24 | 39.91 (35.5 to 44.7) | 40.99 (36.2 to 46.1) | 40.69 (35.9 to 45.9) | +1.08 (+0.00 to +2.50) | +0.78 (-0.18 to +2.02) | 43.1 / 44.6 / 44.5 |

"Pooled" is 100 x sqrt(sum of squared error / sum of squared yaw) over the row's turns. Differences are arm minus V1 on the same turns and dates.

Per rotation, all / gripping / sliding: V1 17.22 / 12.62 / 42.27, 17.92 / 12.22 / 43.42, 16.13 / 12.16 / 34.09. Y4-i 17.18 / 12.41 / 42.51, 18.29 / 12.15 / 44.67, 16.59 / 11.97 / 35.86. Y4-ii 17.16 / 12.41 / 42.37, 18.22 / 11.99 / 44.65, 16.37 / 11.99 / 35.03.

### Table 2. Gate: per-date RMSE of the model minus the formula's, deg/s (mean, standard error); limit +0.25

| | Gentle | Medium | Near limit | Direction change | Direction change, unflagged | Direction change, flagged |
|---|---:|---:|---:|---:|---:|---:|
| V1 | -0.014 (0.056) | -0.198 (0.046) | -0.422 (0.042) | -0.824 (0.066) | -0.557 (0.062) | -1.363 (0.091) |
| Y4-i | -0.019 (0.054) | -0.197 (0.047) | -0.450 (0.048) | -0.717 (0.087) | -0.615 (0.068) | -1.115 (0.165) |
| Y4-ii | -0.021 (0.054) | -0.209 (0.047) | -0.470 (0.043) | -0.733 (0.085) | -0.613 (0.066) | -1.184 (0.151) |

Dates: 27, 27, 26, 26, 26, 24. Every row is within the limit for every arm.

### Table 3. Fits (seed 814)

| Fit | s0 | Ratio | Delay, s | Objective (V1's) | Starts within 1% | Best three: range of objective, of s0 | s0 over the eight starts |
|---|---:|---:|---:|---:|---:|---:|---:|
| Y4-ii r1 | 0.1133 | 15.756 | 0.0638 | 2.5554 (2.6119) | 4 of 8 | 0.01%, 1.8% | 0.059 to 0.153 |
| Y4-ii r2 | 0.1058 | 15.363 | 0.0706 | 2.5992 (2.6701) | 2 of 8 | 2.45%, 31.5% | 0.056 to 0.144 |
| Y4-ii r3 | 0.1172 | 15.442 | 0.0798 | 2.6063 (2.6157) | 4 of 8 | 0.00%, 0.8% | 0.052 to 0.118 |
| Y4-i r1 | 0.1339 | 15.763 | 0.0641 | 2.5584 (2.6119) | 6 of 8 | 0.01%, 2.3% | 0.065 to 0.137 |
| Y4-i r2 | 0.1196 | 15.366 | 0.0700 | 2.5980 (2.6701) | 2 of 8 | 2.55%, 32.9% | 0.051 to 0.164 |
| Y4-i r3 | 0.1125 | 15.462 | 0.0797 | 2.6014 (2.6157) | 4 of 8 | 0.00%, 0.5% | 0.049 to 0.113 |

- No fitted value of a selected fit is at a bound. Every selected start stopped on tolerance; no start reached 200 evaluations. One unselected start (Y4-i r3) ended with a front stiffness at its bound.
- Ratio and delay are within 0.07 and 0.001 s of V1's; front grips within 0.06 and front stiffnesses within 0.4 of V1's.
- Starts from s0 = 0.12 end at s0 0.106 to 0.164. Starts from s0 = 0.04 either reach the same place (4 of 24) or stop at s0 0.049 to 0.101 with an objective of 2.72 to 6.04. In rotations 2 and 3, 4 of 8 starts of each arm end above V1's own objective; in rotation 1, 2 of 8.
- The gain in the fit objective over V1 is 2.2%, 2.7% and 0.4% (Y4-ii).

### Table 4. Extremes (|sideways speed| > forward speed), gripping / sliding turns; no run is nonfinite

| | At the fit | Ratio x0.9 | Ratio x1.1 | Front grip x0.9 | Front grip x1.1 |
|---|---:|---:|---:|---:|---:|
| V1, check frames | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 |
| V1, fit frames (saved, round 2) | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 |
| Y4-i, check frames | 0 / 1 | 0 / 2 | 0 / 1 | 0 / 0 | 0 / 5 |
| Y4-i, fit frames | 0 / 1 | 0 / 1 | 0 / 1 | 0 / 0 | 0 / 7 |
| Y4-ii, check frames | 0 / 1 | 0 / 1 | 0 / 1 | 0 / 0 | 0 / 3 |
| Y4-ii, fit frames | 0 / 2 | 0 / 2 | 0 / 1 | 0 / 0 | 0 / 6 |

Fit frames of the three rotations hold 15,336 turns (14,560 gripping, 776 sliding; a date is in two of them).

Sliding row under each change:

| | At the fit | Ratio x0.9 | Ratio x1.1 | Front grip x0.9 | Front grip x1.1 |
|---|---:|---:|---:|---:|---:|
| V1 | 40.39 | 40.69 | 41.01 | 40.30 | 41.05 |
| Y4-i | 41.40 | 41.85 | 41.86 | 40.61 | 44.36 |
| Y4-ii | 41.11 | 41.60 | 41.56 | 40.61 | 42.48 |

No move is above 3. Y4-i with front grip +10% moves by 2.96.

### Table 5. Confusion: the frozen flag on the simulated yaw against the measured flag

| | Hit (of 388) | Miss | Hits in long runs (of 136) | Hits in short runs (of 252) | False alarm (of 7,280 gripping) | Onset error of hits, s (quartiles) | Within 0.12 s |
|---|---:|---:|---:|---:|---:|---|---:|
| V1 | 6 | 382 | 2 | 4 | 0 | 0.00 / 0.16 / 0.35 | 3 of 6 |
| Y4-i | 15 | 373 | 10 | 5 | 0 | 0.00 / 0.00 / 0.16 | 11 of 15 |
| Y4-ii | 15 | 373 | 9 | 6 | 0 | 0.00 / 0.00 / 0.16 | 11 of 15 |

Largest simulated sideslip angle per turn (deg): gripping, median / 99% / largest: V1 1.05 / 2.56 / 4.1; Y4-i 1.07 / 2.59 / 5.9; Y4-ii 1.07 / 2.59 / 4.4. Sliding: V1 1.53 / 2.99 / 3.5; Y4-i 1.62 / 26.5 / 52.9; Y4-ii 1.63 / 13.3 / 49.2. Sliding turns above 5 deg: V1 0, Y4-i 15, Y4-ii 11; above 10 deg: 0, 6, 6. Gripping turns above 5 deg: 0, 3, 0.

### Table 6. The kill's gain: gripping turns, live fixes, calibration (ii)'s slip

| Slip | Fixes | Share | V1 gain | Y4-i gain | Y4-ii gain | V1 % | Y4-ii % |
|---|---:|---:|---:|---:|---:|---:|---:|
| Over +2% (the kill's cut) | 185,325 | 13.0% | 0.944 | 0.953 | 0.954 | 14.9 | 14.3 |
| +2 to +5% | 168,932 | 11.9% | 0.951 | 0.956 | 0.957 | 13.9 | 13.5 |
| +5 to +10% | 15,915 | 1.1% | 0.904 | 0.933 | 0.935 | 20.0 | 18.6 |
| Over +10% | 478 | 0.03% | 0.817 | 0.959 | 0.939 | 30.9 | 28.9 |
| Within 2% | 917,629 | 64.5% | 0.987 | 0.985 | 0.984 | 11.6 | 11.5 |
| Beyond -2% | 105,253 | 7.4% | 0.950 | 0.955 | 0.959 | 13.3 | 12.8 |
| Beyond -5% | 4,302 | 0.3% | 0.921 | 0.942 | 0.958 | 16.8 | 15.4 |
| Not live (held or zero) | 215,160 | 15.1% | 0.953 | 0.950 | 0.950 | 13.7 | 13.8 |

V1's bands (0.951, 0.904, 0.817) are close to numerics's table G5 (0.95, 0.90, 0.83), here with the causal signal. "%" is error over yaw on those fixes.

The kill's cut with a bootstrap over the 27 dates (P3, added after the results; 2,000 resamples, same generator): V1 0.944 (0.928 to 0.960), Y4-i 0.953 (0.938 to 0.967), Y4-ii 0.954 (0.938 to 0.970). Y4-ii minus V1 +0.010 (+0.008 to +0.012); Y4-i minus V1 +0.009 (+0.005 to +0.013). Y4-ii is below 0.95 in 32% of resamples and on 15 of the 27 dates taken singly (V1: 18).

### Table 7. The slip signal (check sessions)

| | Calibration (i) | Calibration (ii) |
|---|---:|---:|
| Check sessions with 50 calibration fixes or more | 72 of 72 | 72 of 72 |
| Median slip per session at calibration fixes: 5% / median / 95% | -1.2% / 0.0% / +1.1% | 0 by construction |
| Smallest and largest | -1.7%, +5.5% | 0 |
| Sessions beyond 1% / beyond 2% | 11 / 1 | 0 / 0 |
| Session-and-gear cells beyond 1% / beyond 2% | 41 / 10 of 209 | 0 / 0 of 211 |
| Scatter inside a session and gear (5 to 95%), median over cells | 4.3% | 4.3% |
| Ratio from its own cell / fallback / none (fixes in a gear) | 99.85% / 0.01% / 0.14% | 99.78% / 0.19% / 0.04% |
| Live share of check fixes | 84.8% | 84.9% |

- The gear channel reads 0 on 11.5% of check fixes.
- Second before the measured onset (calibration ii). Long runs (136): 98% of fixes live, every turn has a live fix; largest live slip over 5% in 114 (84%), over 10% in 55 (40%), median 8.3%. Short runs (252): 94% live, 246 turns with a live fix; over 5% in 143 (57%), over 10% in 31 (12%), median 5.5%.
- How deep the cut goes (Y4-ii; Y4-i is alike). Gripping: k under 0.9 on 1.1% of fixes, under 0.7 on 0.01%; 43 turns dip under 0.7, none under 0.55. Sliding: 6.3% and 0.74% of fixes; 77 turns dip under 0.7 and 23 under 0.55.

### Table 8. Sliding turns by the largest live slip (calibration ii) in the second before the measured onset

| | Turns | Dates | Long runs among them | V1 | Y4-i | Y4-ii | Pooled V1 / i / ii |
|---|---:|---:|---:|---:|---:|---:|---:|
| Over 5% | 257 | 25 | 114 | 42.0 | 43.3 | 42.9 | 45.5 / 47.3 / 47.2 |
| 5% or under | 125 | 21 | 22 | 35.1 | 34.7 | 34.6 | 34.1 / 33.9 / 33.9 |
| No live fix | 6 | 5 | 0 | 36.4 | 36.2 | 36.3 | 40.7 / 40.3 / 40.4 |

The turns the hypothesis is about (slip over 5% before the run) are the ones that get worse.

### P1 (added after the results). Y4-ii by the smallest k in the turn

| Group, smallest k | Turns | Long runs | V1 | Y4-ii | Better by 20% | Worse by 20% |
|---|---:|---:|---:|---:|---:|---:|
| Sliding, under 0.55 | 23 | 22 | 70.0 | 77.6 | 1 | 7 |
| Sliding, 0.55 to 0.7 | 54 | 35 | 44.0 | 44.1 | 1 | 1 |
| Sliding, 0.7 to 0.9 | 221 | 68 | 38.6 | 38.1 | 0 | 0 |
| Sliding, 0.9 or more | 90 | 11 | 35.8 | 35.6 | 0 | 0 |
| Gripping, 0.55 to 0.7 | 43 | | 18.0 | 17.5 | 3 | 12 |
| Gripping, 0.7 to 0.9 | 1,663 | | 13.0 | 12.7 | 13 | 24 |
| Gripping, 0.9 or more | 5,574 | | 11.8 | 11.6 | 2 | 9 |

- "Better" and "worse" count turns whose squared error falls or rises by 20% or more against V1.
- The six sliding turns above 10 deg of simulated sideslip carry 13.3% of Y4-ii's sliding squared error (8.2% of V1's). Without them the sliding row is 39.12 for V1 and 38.89 for Y4-ii (382 turns).
- Long runs, smallest k from 1 s before to 0.5 s after the measured onset: quartiles 0.63 / 0.75 / 0.85; under 0.7 in 54 and under 0.55 in 17 of 136.

## 4. Limits

- One seed and one fit draw per rotation. Y4 is evidence for the owner, not a candidate; no other seed was run.
- Only the selected fits were scored on check dates. What a deeper cut (s0 near 0.05) does to gripping turns on check dates was not evaluated; the evidence for "it costs more than it gains" is the fit objective of the starts that ended there, and the 23 deeply cut sliding turns.
- The formula was run as the brief writes it: negative slip cuts the rear like positive slip, and rear grip stays pinned at 2.0, so the rear lets go only when k falls to about 0.55. Neither choice was varied.
- The slip signal is noisy against the fitted s0: 4.3% of scatter inside a session and gear at light throttle, s0 near 0.11.
- The gear channel reads 0 for about 1 s around every shift. There the slip is held for 0.3 s and then set to 0. This is not what limits the sliding row: the signal is live in 98% of fixes before the long runs.
- A window starts with no memory of an earlier gear change. The last three fixes before a shift carry a small negative slip, which the hold keeps for 0.3 s.
- The relative timing of the rpm and speed channels was not examined.
- Hits, and the slip "before onset" in tables 7 and 8, are timed against the start of the flagged run, not a redefined onset, and there is no base rate from gripping passes. Whether slip leads a slide is Y2's question, not answered here.
- Calibration (ii) uses a session's fixes from the whole session; whether that is allowed is the owner's question.
- Half of the starts end in a worse minimum, so "selected fit" means the best of eight, and in rotation 2 only two starts found it.
- P1 to P3 were chosen after seeing the results.

## 5. Nonblockers

- Every `uv run` in the worktree prints "The `if-necessary-or-explicit` pre-release mode is deprecated".
