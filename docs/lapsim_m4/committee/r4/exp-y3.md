# Y3: held-limit rule for slides (experimenter report, round 4)

## 1. Summary

- **Kill: not fired**, for A0 or A1, on seed 814 or on seeds 815 and 816 (sliding at most 36.0, gripping at most 12.44, hold in at most 1.46% of gripping turns).
- **Physics's prediction for A0: missed on the sliding row**: 35.9 (95% over dates 32.0 to 39.9); 35.5 and 36.0 on the other seeds; predicted 30 to 35. This is the band the sign-off calls a miss without a kill. Direction change (22.3) and all turns (16.1) are inside its ranges at their upper edge; the other rows hold.
- **A1 against the same prediction:** inside on seed 814, at 34.6 (30.7 to 38.6); just outside on 815 and 816 (35.3, 35.1).

| Check dates, seed 814 | All | Gentle | Medium | Near limit | Direction change | Gripping | Sliding | Runs 0.3 s or more | Hold in gripping turns |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| V1 | 17.2 | 11.4 | 11.2 | 12.9 | 24.7 | 12.4 | 40.4 | 55.9 | 0 |
| A0 (steering, speed, V1's state) | 16.1 | 11.4 | 11.2 | 12.8 | 22.3 | 12.4 | 35.9 | 47.8 | 78 of 7,280 (1.07%) |
| A1 (A0 plus throttle) | 15.9 | 11.4 | 11.2 | 12.8 | 21.8 | 12.3 | 34.6 | 46.6 | 91 (1.25%) |
| B (A1 plus steering 1 s ahead) | 15.0 | 11.3 | 11.2 | 12.8 | 19.4 | 12.4 | 30.3 | 39.9 | 76 (1.04%) |
| C (oracle, measured timing) | 14.5 | 11.3 | 11.1 | 12.8 | 18.4 | 12.4 | 26.8 | 36.3 | 0 |
| A0 minus V1 (95%, dates) | -1.07 (-1.52 to -0.66) | -0.03 | +0.00 | -0.06 | -2.40 | +0.02 (-0.02 to +0.06) | -4.53 (-6.20 to -2.93) | -8.03 | |
| A0, seeds 815 / 816 | 16.0 / 16.1 | 11.5 / 11.4 | 11.3 / 11.2 | 12.8 / 12.9 | 22.2 / 22.4 | 12.4 / 12.4 | 35.5 / 36.0 | 48.2 / 48.2 | 1.46% / 1.20% |
| A1, seeds 815 / 816 | 16.0 / 16.0 | 11.5 / 11.4 | 11.3 / 11.2 | 12.8 / 12.8 | 22.1 / 22.0 | 12.4 / 12.4 | 35.3 / 35.1 | 47.8 / 47.2 | 1.09% / 1.11% |

- **Answer to the question.** A held-limit rule recognised from causal inputs takes the sliding row from 40.4 to about 36 (A0) or 35 (A1), a third of the way to the oracle (4.5 of 13.6). All turns go from 17.2 to 16.1 (A0) and 15.9 to 16.0 (A1).
- **Cost on gripping turns:** the gripping row moves by +0.02 (-0.02 to +0.06) for A0 (+0.07 and +0.05 on the other seeds) and -0.02 for A1. The cost sits in unflagged direction changes: A0 +0.19 (+0.01 to +0.48), about the same on all three seeds; A1 +0.06 (-0.04 to +0.17).
- **Milestone 14 is not reached by any arm**, the oracle included (14.5).
- **The slate's test, "sliding below 35 without its kill":** A0 fails it on all three seeds. A1 passes on seed 814 and fails on 815 and 816; its mean over seeds is 35.0 and its interval over dates is 30.7 to 38.6. I read A1 as on the line, not below it.
- **What limits A0:** it recognises a slide when the opposite lock starts, not at onset. It hits 290 of 388 flagged turns (115 of the 136 long runs); its first held fix is 0.80 s after the measured onset (median). In row units: oracle 26.8; without A0's 98 missed turns 30.8; started at A0's first held fix 33.4; A0 itself 35.9 (holds that end early or break up).
- **Throttle (A1 minus A0):** sliding -1.29 (-2.20 to -0.54) on seed 814, -0.12 and -0.99 on the other seeds. Small and not stable across seeds.
- **Reading the steering 1 s ahead (B minus A1):** sliding -4.25 (-5.36 to -3.06), runs of 0.3 s or more -6.70, all turns -0.88. This is the larger lever, and it is the owner's question.
- **Validation's prediction holds** for A0 and A1: sliding not under 30, runs of 0.3 s or more not under 40.
- **The recogniser is a boosted-tree classifier on 32 or 38 causal features**, not a physical rule. Whether that is still the model is the owner's question; these arms are evidence, not candidates.

## 2. What was run

Everything is in `r4/y3/`. Header: `header_frozen.md`, sha256 `defa3cab...` (`header.sha256`), written before any check-date run.

- **Before the header:** plumbing and a causality test on 200 turns of rotation 1's fit frame (`debug_ids.txt`; `t01_debug.py`, `t02_debug_score.py`). After the first debug run I changed two settings, both then frozen in the header: the threshold grid was extended from 0.99 to 0.999, and the cap on holds in gripping fit turns went from 1.0% to 1.25%. Those 200 turns are check turns of rotations 2 and 3. The test recomputes the features and the state machine on inputs cut at a fix and compares the outputs up to that fix: 360 cuts, 0 differences for A0, A1 and B (B with the steering cut 1.0 s later).
- **Simulation** (`s01_sim.py`): V1's saved fits re-simulated on each rotation's fit and check frame, and on the check frames with ratio and front grip changed by 10%. No fit of the bicycle model. 7,668 turns, 27 dates, 388 flagged, 7,280 gripping.
- **Known answers** (`out/s02_oracle_814.txt`): V1's row reproduced (17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4; largest relative difference of a turn's squared error against the saved table 7e-16). Oracle reproduced: 26.8 / 18.4 / 14.5 to the end of the opposite lock, 29.5 / 19.7 / 15.1 to the peak.
- **Rules** (`s03_rule.py`, `out/s03_rule_814.txt`, `out/s06_selection_814.txt`): one recogniser per rotation and arm from the fit frame only (318,000 to 377,000 candidate fixes, 8,300 to 9,400 positive). Saved and hashed (`rules/814.sha256`) before scoring.
- **Scoring** (`s04_score.py`, `out/s04_score_814.txt`, per-turn table `out/score_814.pkl`): one pass over the three check frames.
- **Sensitivity** (`s05_sens.py`, `out/s05_sens_814.txt`) and **seeds 815, 816** for A0 and A1, which were not killed (`out/s04_score_815.txt`, `out/s04_score_816.txt`, `out/s07_summary.txt`).
- **Seeds:** V1's saved fits 814 (then 815, 816), learner seed the same, bootstrap seed 814 with 2,000 resamples of the 27 dates.
- **Wall time on 4 processes:** simulation 22 s per seed; rules 8 minutes for seed 814 (nine builds), 5 minutes each for 815 and 816; scoring under 2 minutes per seed.
- **To rerun:** from the worktree, `uv run --no-sync --with scikit-learn python <committee>/r4/y3/s04_score.py 814`.

**The rule in one paragraph.** At each fix the held rate is V1's yaw at the instant of its largest |yaw x speed| in the trailing 3 s, times that speed over the current speed. A fix is a candidate when the held rate is at least 8 deg/s and exceeds V1's yaw by at least 5 deg/s. A classifier scores candidate fixes; the hold starts when the score has been above a threshold for one or three fixes and the output is the held rate from that fix on. Release: V1's yaw comes back within 5 deg/s of the held rate, or the score falls under the lower threshold, or the reference instant changes. The output then returns to V1's simulated yaw at once, with no blending. Thresholds are chosen on fit dates from out-of-fold scores, with the hold allowed in at most 1.25% of the fit frame's gripping turns.

**Deviations from the header.**
1. `s03_rule.py` and `s04_score.py` got an `--arms=` option after the header, so that seeds 815 and 816 run A0 and A1 only. The first scoring run of those two seeds stopped at the line that prints the gap B minus A1 (there is no B on those seeds). I added a guard and reran the scoring. Their rules were already saved and hashed (`rules/815.sha256`, `rules/816.sha256`).
2. `y3lib.py`, `y3score.py`, `s01_sim.py` and `s05_sens.py` are byte-identical to the hashes in the header. No setting was changed after a check-date number was seen.
3. Added after the header for reporting only: `s06_selection.py`, `s07_summary.py`, `s08_tables.py`. The last prints two diagnostics the header does not name (false alarms by turn type; flagged turns better or worse than V1).
4. No tracked file was changed in the worktree (`sl status` is empty), so there is no patch beside this report.
5. Not applicable, as the header says: values at bounds and agreement of the eight starts. Nothing is fitted to the bicycle model. V1's own record (`r2/exp-z3.md`): no fitted value within 0.5% of a bound, 8 of 8 starts within 1% in every fit.

## 3. Tables (seed 814 unless said; check dates of the three rotations together)

### T1. Percent of turn rate (`merit.merit`)

| Row | Turns | Dates | V1 | A0 | A1 | B | C | C to peak |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 7668 | 27 | 17.2 | 16.1 | 15.9 | 15.0 | 14.5 | 15.1 |
| gentle | 832 | 27 | 11.4 | 11.4 | 11.4 | 11.3 | 11.3 | 11.3 |
| medium | 2356 | 27 | 11.2 | 11.2 | 11.2 | 11.2 | 11.1 | 11.1 |
| near limit | 3556 | 26 | 12.9 | 12.8 | 12.8 | 12.8 | 12.8 | 12.8 |
| direction change | 924 | 26 | 24.7 | 22.3 | 21.8 | 19.4 | 18.4 | 19.7 |
| gripping | 7280 | 27 | 12.4 | 12.4 | 12.3 | 12.4 | 12.4 | 12.4 |
| sliding | 388 | 26 | 40.4 | 35.9 | 34.6 | 30.3 | 26.8 | 29.5 |
| runs 0.3 s or more | 136 | 23 | 55.9 | 47.8 | 46.6 | 39.9 | 36.3 | 41.4 |
| runs 0.12 to 0.3 s | 252 | 25 | 30.6 | 28.8 | 27.2 | 24.3 | 21.3 | 22.8 |
| direction change, flagged | 356 | 24 | 39.9 | 35.0 | 33.6 | 29.1 | 26.9 | 29.7 |
| direction change, unflagged | 568 | 26 | 13.3 | 13.5 | 13.3 | 13.3 | 13.3 | 13.3 |

Pooled over fixes instead of dates:

| Row | V1 | A0 | A1 | B | C | C to peak |
|---|---:|---:|---:|---:|---:|---:|
| all | 18.5 | 17.1 | 16.9 | 15.9 | 15.4 | 16.0 |
| gentle | 12.7 | 12.6 | 12.6 | 12.5 | 12.2 | 12.3 |
| medium | 11.9 | 11.9 | 11.8 | 11.8 | 11.7 | 11.7 |
| near limit | 13.5 | 13.4 | 13.4 | 13.4 | 13.4 | 13.4 |
| direction change | 27.3 | 24.2 | 23.6 | 21.2 | 20.0 | 21.6 |
| gripping | 12.9 | 12.9 | 12.9 | 12.9 | 12.9 | 12.9 |
| sliding | 42.9 | 37.0 | 36.0 | 31.3 | 29.0 | 32.0 |
| runs 0.3 s or more | 55.1 | 46.1 | 45.0 | 39.4 | 35.3 | 39.8 |
| runs 0.12 to 0.3 s | 30.9 | 28.5 | 27.7 | 23.6 | 23.3 | 24.8 |
| direction change, flagged | 43.1 | 37.1 | 36.1 | 31.3 | 29.0 | 32.1 |
| direction change, unflagged | 13.1 | 13.2 | 13.1 | 13.2 | 13.1 | 13.1 |

### T2. Levels with 95% intervals, and paired differences against V1 (bootstrap over dates)

| Row | V1 | A0 | A1 | B | C |
|---|---:|---:|---:|---:|---:|
| all | 17.2 (15.2 to 19.2) | 16.1 (14.4 to 17.7) | 15.9 (14.2 to 17.5) | 15.0 (13.6 to 16.4) | 14.5 (13.3 to 15.8) |
| gentle | 11.4 (10.2 to 12.8) | 11.4 (10.1 to 12.8) | 11.4 (10.1 to 12.8) | 11.3 (10.1 to 12.8) | 11.3 (10.0 to 12.7) |
| medium | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.2 (10.6 to 11.9) | 11.1 (10.5 to 11.8) |
| near limit | 12.9 (11.9 to 14.0) | 12.8 (11.8 to 13.9) | 12.8 (11.8 to 13.9) | 12.8 (11.8 to 13.8) | 12.8 (11.8 to 13.9) |
| direction change | 24.7 (20.8 to 28.6) | 22.3 (19.0 to 25.5) | 21.8 (18.6 to 24.9) | 19.4 (16.9 to 21.9) | 18.4 (16.1 to 20.8) |
| gripping | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) | 12.3 (11.5 to 13.2) | 12.4 (11.6 to 13.2) | 12.4 (11.6 to 13.2) |
| sliding | 40.4 (36.0 to 45.0) | 35.9 (32.0 to 39.9) | 34.6 (30.7 to 38.6) | 30.3 (26.8 to 34.4) | 26.8 (23.7 to 30.5) |
| runs 0.3 s or more | 55.9 (48.6 to 63.3) | 47.8 (40.7 to 55.7) | 46.6 (39.6 to 54.4) | 39.9 (33.6 to 47.3) | 36.3 (29.7 to 44.1) |
| runs 0.12 to 0.3 s | 30.6 (27.6 to 34.0) | 28.8 (26.0 to 32.0) | 27.2 (24.4 to 30.7) | 24.3 (21.9 to 27.5) | 21.3 (19.2 to 23.3) |
| direction change, flagged | 39.9 (35.1 to 44.6) | 35.0 (31.2 to 39.2) | 33.6 (29.7 to 37.8) | 29.1 (25.7 to 33.1) | 26.9 (23.4 to 31.3) |
| direction change, unflagged | 13.3 (12.3 to 14.2) | 13.5 (12.4 to 14.6) | 13.3 (12.3 to 14.3) | 13.3 (12.4 to 14.3) | 13.3 (12.3 to 14.2) |

| Minus V1 | A0 | A1 | B | C |
|---|---:|---:|---:|---:|
| all | -1.07 (-1.52 to -0.66) | -1.28 (-1.80 to -0.82) | -2.16 (-2.92 to -1.42) | -2.63 (-3.53 to -1.73) |
| gentle | -0.03 (-0.10 to +0.00) | -0.03 (-0.09 to +0.00) | -0.05 (-0.14 to +0.00) | -0.13 (-0.35 to +0.00) |
| medium | +0.00 (+0.00 to +0.01) | -0.00 (-0.01 to +0.00) | -0.02 (-0.05 to -0.00) | -0.09 (-0.17 to -0.02) |
| near limit | -0.06 (-0.11 to -0.02) | -0.09 (-0.16 to -0.03) | -0.11 (-0.20 to -0.03) | -0.10 (-0.19 to -0.02) |
| direction change | -2.40 (-3.37 to -1.50) | -2.95 (-4.06 to -1.97) | -5.28 (-6.99 to -3.64) | -6.32 (-8.33 to -4.33) |
| gripping | +0.02 (-0.02 to +0.06) | -0.02 (-0.06 to +0.02) | +0.02 (-0.06 to +0.14) | +0.00 (-0.00 to +0.00) |
| sliding | -4.53 (-6.20 to -2.93) | -5.82 (-7.36 to -4.29) | -10.07 (-11.97 to -8.13) | -13.57 (-16.18 to -11.08) |
| runs 0.3 s or more | -8.03 (-10.59 to -5.66) | -9.28 (-11.98 to -6.71) | -15.98 (-18.97 to -13.16) | -19.57 (-23.32 to -16.16) |
| runs 0.12 to 0.3 s | -1.80 (-2.75 to -0.56) | -3.32 (-4.32 to -2.35) | -6.27 (-7.72 to -4.76) | -9.22 (-11.46 to -7.44) |
| direction change, flagged | -4.87 (-6.67 to -3.17) | -6.30 (-8.01 to -4.69) | -10.86 (-13.01 to -8.79) | -12.98 (-15.37 to -10.71) |
| direction change, unflagged | +0.19 (+0.01 to +0.48) | +0.06 (-0.04 to +0.17) | +0.06 (-0.09 to +0.25) | +0.00 (-0.00 to +0.00) |

The kill's line of 37 on the sliding row is a difference of -3.4 against V1. A0's interval (-6.20 to -2.93) does not exclude it; A1's (-7.36 to -4.29) does.

Gaps between arms, as evidence for the owner:

| Row | A1 minus A0 (throttle) | B minus A1 (steering 1 s ahead) |
|---|---:|---:|
| all | -0.22 (-0.36 to -0.10) | -0.88 (-1.24 to -0.52) |
| direction change | -0.56 (-0.90 to -0.26) | -2.33 (-3.26 to -1.48) |
| gripping | -0.04 (-0.07 to -0.02) | +0.04 (-0.02 to +0.13) |
| sliding | -1.29 (-2.20 to -0.54) | -4.25 (-5.36 to -3.06) |
| runs 0.3 s or more | -1.25 (-2.17 to -0.40) | -6.70 (-8.86 to -4.74) |
| runs 0.12 to 0.3 s | -1.52 (-3.07 to -0.41) | -2.94 (-4.46 to -1.09) |
| gentle, medium, near limit | within 0.03 | within 0.02 |

The throttle gap on the sliding row by seed: -1.29 (814), -0.12 (-0.58 to +0.34) (815), -0.99 (-1.84 to -0.28) (816). Throttle is present at every fix of every fit and check window, so the gap is not understated by missing data. Part of that spread is the operating point: the grid is coarse and the two arms land on different points in four of the nine rotation-seed pairs.

### T3. Gate: model minus formula, deg/s (limit +0.25)

| Arm | Gentle | Medium | Near limit | Direction change | Direction change, flagged | Direction change, unflagged |
|---|---:|---:|---:|---:|---:|---:|
| V1 | -0.01 | -0.20 | -0.42 | -0.82 | -1.36 | -0.56 |
| A0 | -0.02 | -0.20 | -0.43 | -1.36 | -2.48 | -0.52 |
| A1 | -0.02 | -0.20 | -0.44 | -1.48 | -2.81 | -0.54 |
| B | -0.02 | -0.20 | -0.45 | -2.00 | -3.86 | -0.54 |
| C | -0.03 | -0.21 | -0.44 | -2.23 | -4.35 | -0.56 |

Every arm meets the gate in every type. Seeds 815 and 816: A0 and A1 between -0.00 and -1.42, all types under the limit.

### T4a. The rule's firing against the measured flag

A hit is a hold applied within 0.5 s of the measured longest run. Times are quartiles in seconds.

| | A0 | A1 | B | C |
|---|---:|---:|---:|---:|
| Flagged turns | 388 | 388 | 388 | 388 |
| Hit | 290 | 295 | 368 | 388 |
| Miss | 98 | 93 | 20 | 0 |
| of the misses, a hold elsewhere in the turn | 14 | 11 | 5 | 0 |
| Hit, runs 0.3 s or more (of 136) | 115 | 117 | 132 | 136 |
| Hit, runs 0.12 to 0.3 s (of 252) | 175 | 178 | 236 | 252 |
| False alarm: gripping turns with a hold (of 7,280) | 78 (1.07%) | 91 (1.25%) | 76 (1.04%) | 0 |
| First held fix minus the run's first fix | -0.03 / +0.04 / +0.08 | -0.06 / 0.00 / +0.04 | -0.56 / -0.36 / -0.24 | -1.08 / -0.78 / -0.56 |
| First held fix minus the measured onset | +0.52 / +0.80 / +1.08 | +0.52 / +0.72 / +1.00 | +0.20 / +0.40 / +0.64 | 0 |
| the same, runs 0.3 s or more | +0.44 / +0.64 / +0.96 | +0.40 / +0.56 / +0.88 | +0.08 / +0.28 / +0.44 | 0 |

- A0's false alarms: 38 near-limit turns, 38 direction changes, 2 medium. 47 of the 78 have a measured opposite-lock run shorter than 0.12 s. The median false alarm holds for 3 fixes.
- Flagged turns better than V1 by 20% or more / worse by 25% or more: A0 169 / 8, A1 183 / 3, B 314 / 1, C 354 / 1.
- Hold applied at 0.18% (A0), 0.21% (A1), 0.52% (B) and 0.73% (C) of all fixes.

### T4b. The frozen flag applied to each arm's output yaw

A hit is a flagged run of the output within 0.5 s of the measured run.

| | V1 | A0 | A1 | B | C |
|---|---:|---:|---:|---:|---:|
| Hit (of 388) | 6 | 240 | 250 | 319 | 382 |
| Miss | 382 | 148 | 138 | 69 | 6 |
| Hit, runs 0.3 s or more (of 136) | 2 | 106 | 106 | 119 | 131 |
| False alarm on a gripping turn (of 7,280) | 0 | 13 (0.18%) | 12 (0.16%) | 23 (0.32%) | 0 |
| Start of the output's run minus the measured run's start, quartiles, s | 0.00 / +0.16 / +0.35 | 0.00 / 0.00 / +0.08 | 0 | 0 | 0 |

### T5. What limits the arms

Share of the oracle's gain (squared error inside its segments, onset to the end of the opposite lock), percent:

| | A0 | A1 | B |
|---|---:|---:|---:|
| Captured while held | 44.3 | 49.6 | 76.5 |
| Held, but at another value than the oracle's (minus: better) | -1.2 | -1.8 | -3.7 |
| Lost in turns never hit | 15.2 | 13.7 | 2.9 |
| Lost in hit turns before the first hold (late) | 14.6 | 11.9 | 1.0 |
| Lost in hit turns after the last hold (early release) | 18.4 | 18.7 | 15.3 |
| Lost in hit turns between holds | 8.7 | 8.0 | 8.0 |
| Gained by holds outside the oracle's segment | 2.6 | 4.4 | 9.4 |
| Net gain on flagged turns | 46.9 | 54.0 | 85.9 |
| Gripping turns, net change of squared error (plus is a cost) | +0.1 | -0.7 | +0.3 |

The same in rows:

| | All | Direction change | Gripping | Sliding |
|---|---:|---:|---:|---:|
| A0 | 16.09 | 22.31 | 12.39 | 35.86 |
| A0, gripping turns put back to V1 | 16.08 | 22.28 | 12.37 | 35.86 |
| Oracle on A0's hit turns only | 15.06 | 19.99 | 12.37 | 30.77 |
| Oracle on A0's hit turns, from A0's first held fix | 15.49 | 21.08 | 12.37 | 33.40 |
| A1 | 15.87 | 21.76 | 12.35 | 34.57 |
| A1, gripping turns put back to V1 | 15.89 | 21.74 | 12.37 | 34.57 |
| Oracle on A1's hit turns only | 15.01 | 19.55 | 12.37 | 30.34 |
| Oracle on A1's hit turns, from A1's first held fix | 15.39 | 20.52 | 12.37 | 32.45 |
| B | 15.00 | 19.43 | 12.39 | 30.32 |
| Oracle on B's hit turns only | 14.63 | 18.57 | 12.37 | 28.53 |
| Oracle on B's hit turns, from B's first held fix | 14.67 | 18.72 | 12.37 | 28.84 |

- For A0 the 9.0 points between the oracle and the arm on the sliding row split into: missed turns 3.9, late start 2.6, early release and broken holds 2.5.
- False alarms cost almost nothing in the figure: 0.02 on the gripping row and 0.01 on all turns for A0. Their weight is in the kill's count, not in the error.
- B closes the late start (1.0% of the oracle's gain lost) and most of the misses. What B still loses is early release and broken holds.

### T6. Operating points (chosen on fit dates, out of fold) and firing on check dates

| Rotation | Arm | th_on / th_off / fixes | Fit dates: all (V1) | Fit dates: sliding (V1) | Fit dates: hold in gripping turns | Check: hold in gripping turns | Check: hold in flagged turns |
|---|---|---|---:|---:|---:|---:|---:|
| 1 | A0 | 0.7 / 0.5 / 3 | 16.12 (17.11) | 35.32 (39.61) | 1.01% | 0.86% | 74.7% |
| 1 | A1 | 0.8 / 0.6 / 1 | 15.87 | 34.31 | 1.22% | 1.23% | 75.9% |
| 1 | B | 0.6 / 0.4 / 1 | 14.80 | 29.52 | 1.03% | 0.83% | 97.5% |
| 2 | A0 | 0.8 / 0.6 / 1 | 15.47 (16.37) | 33.18 (38.52) | 1.07% | 1.84% | 87.6% |
| 2 | A1 | 0.8 / 0.6 / 1 | 15.36 | 33.29 | 1.05% | 1.79% | 87.6% |
| 2 | B | 0.6 / 0.4 / 1 | 14.39 | 27.61 | 1.18% | 1.90% | 97.7% |
| 3 | A0 | 0.7 / 0.5 / 3 | 16.20 (17.06) | 38.07 (42.09) | 0.99% | 0.74% | 72.3% |
| 3 | A1 | 0.7 / 0.5 / 3 | 16.11 | 37.85 | 1.03% | 0.87% | 72.3% |
| 3 | B | 0.7 / 0.5 / 1 | 15.04 | 32.55 | 0.99% | 0.66% | 92.1% |

- On rotation 2's check dates the hold is applied in about twice the share of gripping turns that its fit dates gave (1.8 to 1.9% against 1.1 to 1.2%). On seeds 815 and 816, A0 on rotation 2 is at 2.49% and 2.11%. The kill reads the three rotations together (1.07%, 1.46%, 1.20%).
- Fit dates only, out of fold, not a check-date score: the loosest grid point (0.5 / 0.3 / 1) gives A0 a sliding row of 32.8 / 31.5 / 35.5 by rotation, with the hold in 5.0 / 4.1 / 4.3% of gripping turns and the gripping row within 0.1 of V1's. So the 1.25% cap costs A0 1.7 to 2.6 on the sliding row of the fit dates. For B the cap costs 0.2 to 0.7.

### T7. V1's ratio and front grip changed by 10%, rule unchanged

| | Arm | All | Gripping | Sliding | Hold in gripping turns | Hold in flagged turns |
|---|---|---:|---:|---:|---:|---:|
| As fitted | V1 | 17.16 | 12.37 | 40.39 | | |
| | A0 | 16.09 | 12.39 | 35.86 | 1.07% | 78.4% |
| | A1 | 15.87 | 12.35 | 34.57 | 1.25% | 78.9% |
| Ratio x 0.9 | V1 | 17.91 | 13.32 | 40.69 | | |
| | A0 | 16.88 | 13.37 | 36.33 | 1.09% | 77.8% |
| | A1 | 16.64 | 13.33 | 34.97 | 1.26% | 77.1% |
| Ratio x 1.1 | V1 | 19.04 | 14.78 | 41.01 | | |
| | A0 | 18.09 | 14.79 | 36.79 | 0.95% | 76.3% |
| | A1 | 17.90 | 14.76 | 35.58 | 1.14% | 78.1% |
| Front grip x 0.9 | V1 | 17.89 | 13.48 | 40.30 | | |
| | A0 | 16.82 | 13.52 | 35.68 | 1.51% | 81.4% |
| | A1 | 16.69 | 13.48 | 34.56 | 1.35% | 80.2% |
| Front grip x 1.1 | V1 | 17.59 | 12.73 | 41.05 | | |
| | A0 | 16.86 | 12.76 | 37.79 | 0.54% | 60.8% |
| | A1 | 16.56 | 12.74 | 36.45 | 0.80% | 67.3% |

- Largest move of the sliding row: A0 +1.93, A1 +1.88 (front grip +10%; V1 itself moves +0.66). Under 3: not a fit on a cliff by the brief's rule.
- Simulated |sideways speed| > forward speed: 0 gripping and 0 sliding turns at the fit and at all four changes. The rule does not alter the simulated state, so these are V1's counts; they equal the saved table's.

### T8. Seeds

| Seed | Arm | All | Direction change | Gripping | Sliding | Sliding minus V1 (95%) | Runs 0.3 s or more | Hold in gripping turns | Kill |
|---|---|---:|---:|---:|---:|---:|---:|---:|---|
| 814 | A0 | 16.09 | 22.31 | 12.39 | 35.86 | -4.53 (-6.20 to -2.93) | 47.84 | 78 (1.07%) | no |
| 815 | A0 | 16.04 | 22.16 | 12.44 | 35.46 | -5.01 (-6.43 to -3.68) | 48.19 | 106 (1.46%) | no |
| 816 | A0 | 16.15 | 22.40 | 12.43 | 36.04 | -4.44 (-6.11 to -2.84) | 48.17 | 87 (1.20%) | no |
| 814 | A1 | 15.87 | 21.76 | 12.35 | 34.57 | -5.82 (-7.36 to -4.29) | 46.59 | 91 (1.25%) | no |
| 815 | A1 | 16.03 | 22.10 | 12.36 | 35.34 | -5.14 (-6.70 to -3.66) | 47.76 | 79 (1.09%) | no |
| 816 | A1 | 15.99 | 22.03 | 12.37 | 35.05 | -5.43 (-7.00 to -3.88) | 47.21 | 81 (1.11%) | no |

Mean over seeds: A0 all 16.09, sliding 35.79; A1 all 15.96, sliding 34.99. Gentle, medium and near limit stay within 0.1 of V1 on every seed.

### Predictions against results (seed 814)

| | Sliding | Direction change | All | Gentle, medium, near limit | Gripping |
|---|---|---|---|---|---|
| Physics, A0 | 30 to 35: **missed** (35.9) | 20 to 22.5: met (22.3) | 15.1 to 16.1: met (16.09) | within 0.1: met | not above 12.6: met (12.39) |
| Physics, read on A1 | met (34.6) | met (21.8) | met (15.9) | met | met (12.35) |
| Mine, A0 | 36.0 to 38.5: missed low (35.9) | 23.0 to 24.0: missed low (22.3) | 16.4 to 16.9: missed low (16.1) | met | 12.35 to 12.5: met |
| Mine, A1 | within 0.5 of A0: missed (-1.29) | within 0.3: missed (-0.56) | within 0.2: missed (-0.22) | met | met |
| Mine, B | 32.0 to 35.5: missed low (30.3) | 21.0 to 22.8: missed low (19.4) | 15.6 to 16.3: missed low (15.0) | met | met |

- My other numbers: hold in 0.8 to 1.7% of gripping turns, met (1.07%). First held fix 0.5 to 0.9 s after the measured onset, met (0.80). Hit rate of long runs 45 to 65%, wrong (85%). Hit rate of short runs under 35%, wrong (69%). Runs of 0.3 s or more 48 to 53, missed low by 0.2 (47.8). I expected about even odds of the kill; it did not fire.
- Physics's later note (31 to 37) contains A0 and A1 on all three seeds.
- Validation, "no candidate takes the sliding row under 30 or the row for runs of 0.3 s or more under 40" with inputs up to throttle and brake: holds for A0 (35.9, 47.8) and A1 (34.6, 46.6). B reads ahead and is outside that statement (30.3, 39.9).

## 4. Limits

- **Not a physical rule.** The recogniser is a boosted-tree classifier, one per rotation, and its thresholds differ between rotations and seeds. It shows what causal inputs can recognise, not what a model term would do.
- **Evidence arms.** Four arms were scored here (A0, A1, B, C), A0 and A1 on three seeds. None is a candidate without an owner's ruling.
- **The line of 35 is inside the noise.** The sliding row's interval over dates is about 4 wide each way, the paired difference about 1.6 each way, and the seeds move A1 by 0.8.
- **False-alarm rate does not transfer evenly.** Rotation 2's check dates run at about twice the fit-date rate (T6). The pooled rate stayed under 2% on all three seeds, with 1.46% the highest.
- **The 1.25% cap is my choice**, made before the header to leave margin under the kill's 2%. On fit dates a looser cap buys 1.7 to 2.6 on the sliding row (T6). I did not score a looser point on check dates.
- **"False alarm" is loose.** 47 of A0's 78 are turns with an opposite-lock run shorter than 0.12 s, which the frozen flag calls gripping.
- **The hold starts at the opposite lock.** The 0.8 s before it holds 15% of the oracle's gain in hit turns. Nothing in A0's or A1's inputs gave an earlier start at this false-alarm rate.
- **The release is abrupt.** The output jumps back to V1's yaw with no blending, and holds break up (8 to 9% of the oracle's gain lost between holds). I did not try a blend.
- **The held rate is V1's own largest lateral acceleration of the last 3 s**, which sits below the measured rate in a slide (physics: 27 against 35 deg/s at onset).
- **Design choices drew on the memos.** The 3 s window, the 8 and 5 deg/s limits and the feature list were set with physics's figures in mind, and those were measured on all 27 dates. Thresholds and classifiers were fitted on fit dates only.
- **Bank, grade and speed are classifier inputs.** They are tier T0, but a tree can use them to recognise corners, and physics found that ten places hold half the long slides. Corrections learned by place are an owner's question. I did not run the arms without them.
- **Window ends.** Lagged features are missing in a window's first second, and B's look-ahead features in its last second, so the classifier can tell where a window starts or ends. Validation's list classes window limits as clean; I did not test it.
- **A1 reads throttle only**, as the brief says; brake pressure and gear were not used.
- **Replay, not simulation.** Every causal arm fires on the driver's own opposite lock in the recorded steering. That serves the replay figure; it says nothing about an open-loop lap simulation.
- **Derived files.** `r4/y3/sim/` (1.8 GB) can be deleted when the cycle closes; `s01_sim.py` rebuilds it in under two minutes.

## 5. Nonblockers

- `dev_extra.pkl` throttle reaches 1.21 in some windows; `cycle2.md` says 0 to 1.
- `uv run` prints "The `if-necessary-or-explicit` pre-release mode is deprecated" on every call in this worktree.
- `out/s03_rule_81*.txt` shows thresholds to two decimals, so 0.995, 0.998 and 0.999 all read 1.00 there; `out/s06_selection_81*.txt` has three decimals.
