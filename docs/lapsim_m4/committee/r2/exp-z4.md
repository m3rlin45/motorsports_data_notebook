# Experiment Z4 (round 2): which load exponent has to change

## 1. Header (written 2026-12-25 before any run; frozen)

Experimenter x1 (worktree m4-x1, commit 81f33cfaea31), shared `data/harness.py` and `data/candidate.py` unedited. Budget 4 processes.

**Mechanism under test (numerics P3).** Both exponents matter: the grip exponent q sets the rear-grip wall, the stiffness exponent p sets the swing of balance with braking. So changing q alone, (p, q) = (1, 0.5), should keep A's wall but keep the shipped law's braking slope and fit worse.

**Predictions on record (copied from the slate; no amendment touches Z4).** Numerics: (1, 0.5) has a wall within 0.1 of A's, slope below -2, and check RMSE worse than A's by two se in at least two types; (0.6, 0.6) has every type within 0.03 of (0.5, 0.5).

**Kill (copied).** (1, 0.5) matches A within two se in all four types with slope above -1.5: then #814's stiffness sentence need not change.

**Primary number.** Per-date paired difference of check RMSE, (1, 0.5) minus (0.5, 0.5), by turn type, pooled over the 27 check dates, against two standard errors; with the slope of (1, 0.5).

**Arms.** `h.options(p, q)` with (p, q) = (1, 0.5), (0.5, 1), (0.6, 0.6), (0.5, 0.5). "A" and the reference everywhere is (0.5, 0.5) = `c.A`. Brake split, inputs, tanh and bounds as shipped.

**Stage 1, wall table (simulation only), exactly as X1's stage 1.** The 5,674 braking turns of `h.dev()`; one parameter set for every arm (the lowest-loss fold-5 "sample" row of `docs/lapsim_m4/M4-balanced.csv`, as the harness self-test loads it), only the rear grip changed, 1.2 to 2.0 in steps of 0.1. Extremes as count and share, by speed-drop bin (0-10, 10-15, 15-20, over 20 m/s); at the saved rear grip also front grip +10% on all development turns. Wall: lowest grid value whose extreme share is under 0.1% and stays under it at every higher grid value; refinement in steps of 0.01 inside the 0.1 interval below it, same rule; grid extended beyond 1.2 to 2.0 in steps of 0.1 only if the wall is outside. The shipped law (1, 1) is rerun beside the four arms as a check: it and (0.5, 0.5) must reproduce X1's columns (556 and 0 extremes at rear grip 1.5; walls 2.0 / 1.92 and 1.4 / 1.38).

**Stage 2, fits.** Z1's A-score fit with each pair: rotations 1, 2, 3 of the protocol, `sample = h.draw(fit_df, 40, 814)` (480 turns), `c.fit(sample, h.options(p, q), loss="score")`: all parameters free, shipped bounds, the 8 starts of `candidate.py` (ratio 12 / 16, rear grip 1.6 / 1.9, rear stiffness 25 / 40), max_nfev 200; each start run as its own process with `starts=[start]`, which is the same computation. Selected fit: lowest objective. Controls: rotation 1's (0.5, 0.5) fit must reproduce `candidate.py`'s reference (objective 2.5942, rear grip 1.476, 58 / 49 extremes at front grip +10% on the fit / check frame); round 1's standard fit on rotation 1 (`h.fit(h.draw(fit_df, 20, 814), h.SHIPPED)`) is run first and must give 3.335 with rear grip 2.000 and rear stiffness 45.000.
Order: rotation 1, then 2, then 3; inside a rotation (1, 0.5), (0.5, 0.5), (0.6, 0.6), (0.5, 1), because every prediction is a comparison with (0.5, 0.5). No new fit is started after 35 minutes of stage 2; whatever is dropped is listed.

**Rules fixed now for reading the results.**
- Wall prediction: judged on stage 1, |wall(1, 0.5) - wall(0.5, 0.5)| at most 0.1, on the 0.1 grid and on the refinement; if the two disagree both are stated. "Wall at the fit" (reported, per rotation and arm): the same rule with the arm's own fitted parameters and only the rear grip changed, on the 5,674 braking development turns (fit-frame turns alone in the full tables).
- Slope (deg/s per g), as X2 defined it: least-squares line of per-sample signed error (predicted minus measured yaw, aligned to turn direction) on unsmoothed longitudinal g `h.effort_of(turn) / g`, over steady samples (`h.steady_mask`) with |speed x measured yaw| above 0.3 g, on the fit frame at the arm's selected fit. Smoothed effort (0.5 s) and the check frame are reported beside it. "Below -2" is met only if it holds in every rotation run; "above -1.5" likewise; anything between is reported as mixed.
- Check RMSE by type: per-date RMSE on the rotation's check dates, arm minus (0.5, 0.5), pooled over the 27 check dates: mean, sd, standard error, and the sign per rotation. "Worse by two se": mean above +2 se. "Matches within two se": |mean| at most 2 se. "Within 0.03": |mean| at most 0.03 deg/s in each of the four types.
- Kill fires only if (1, 0.5) is within two se of (0.5, 0.5) in all four types and its slope is above -1.5 in every rotation.
- Also reported per fit (protocol): every start, starts within 1%, spread, stops at the budget, parameters within 0.5% of a bound, extremes at the fit and with ratio and front grip changed by 10% on fit and check frames and by speed drop, nonfinite values, steady bias by type with standard error, model minus formula on check dates.
Seed: draw 814 only. No held-out or chronological score, no fold 5 or 9 date, no tuning.

## Deviation from the header (written after the runs; the header above is unchanged)

Stage 2 was stopped and restarted once, 22 minutes in, after rotation 1 had finished. Fits took about 75 s per start, and the (0.5, 1) arm took 4 to 8 minutes per start from rear grip 1.6, so the 35-minute cut-off would have dropped rotation 3 for every arm. The restart left (0.5, 1) out of rotations 2 and 3 (it carries no prediction or kill) and let the other three arms run all three rotations; fit starts therefore continued until 38 minutes into stage 2, past the 35-minute cut-off. The decision was taken on run times and training objectives. When it was made, the log lines of two of rotation 1's evaluations had printed, for (0.5, 1) and (0.6, 0.6): wall at the fit (counted over all braking development turns, check dates included) and fit-frame slope. No check RMSE and no comparison between arms on check dates had been looked at. The four starts in flight at the restart were rerun. The chair was told at the time.

## 2. Verdicts

All four predictions are from numerics. Check RMSE differences are per-date paired differences, arm minus (0.5, 0.5), over the 27 check dates of the three rotations: mean (standard error), deg/s.

| # | Prediction | Verdict | Numbers |
|---|---|---|---|
| 1 | (1, 0.5) has a wall within 0.1 of A's | **met** | Stage 1: 1.5 against 1.4 on the grid (0.1); 1.45 against 1.38 refined (0.07). At the arms' own fits (reported, not the judged reading): refined 1.51 / 1.47 / 1.41 against 1.39 / 1.35 / 1.33 in rotations 1 / 2 / 3, a gap of 0.12 / 0.12 / 0.08; on the grid 1.6 / 1.5 / 1.5 against 1.4 / 1.4 / 1.4, a gap of 0.2 / 0.1 / 0.1. So at the fits the gap is over 0.1 in rotations 1 and 2 |
| 2 | (1, 0.5) has slope below -2 | **met** (3 of 3 rotations) | -2.72 / -2.54 / -2.70 deg/s per g; (0.5, 0.5) has -1.02 / -0.62 / -1.04. Smoothed effort -2.54 / -2.36 / -2.56; check frame -2.81 / -2.16 / -2.97 |
| 3 | (1, 0.5) check RMSE worse than A's by two se in at least two types | **met** (three types) | gentle +0.078 (0.015), medium +0.087 (0.017), near limit +0.084 (0.019), each positive in 3 of 3 rotations; direction change -0.016 (0.013) |
| 4 | (0.6, 0.6) has every type within 0.03 of (0.5, 0.5) | **not met** | gentle +0.014 (0.004), medium +0.018 (0.007), near limit +0.040 (0.021), direction change +0.308 (0.295). Rotations 1 and 2: every type within 0.03 (largest +0.029). Rotation 3: near limit +0.100, direction change +1.143, where the selected (0.6, 0.6) fit spins on two check turns |

**Kill criterion: not fired.** (1, 0.5) differs from (0.5, 0.5) by more than two standard errors in three of four types, and its slope is below -2, not above -1.5, in every rotation.

**Required checks.** Round 1's standard fit on rotation 1: 3.3350 on 8 of 8 starts, rear grip 2.000, rear stiffness 45.000. Rotation 1's (0.5, 0.5) score fit: objective 2.5942, rear grip 1.476, 58 / 49 extremes at front grip +10% on the fit / check frame, as `candidate.py`'s reference. Stage 1 reproduces X1's columns for (1, 1) and (0.5, 0.5). No nonfinite output anywhere. Header frozen before the first run (copy in `z4/header-frozen.md`). No tracked file changed, so there is no patch.

## 3. Results

**Stage 1, wall table.** Extremes among the 5,674 braking development turns, count (share); one parameter set (the saved fold-5 fit), only the rear grip changed. Columns are (p, q): p is the stiffness exponent, q the grip exponent.

| Rear grip | (1, 1) shipped | (1, 0.5) | (0.5, 1) | (0.6, 0.6) | (0.5, 0.5) A |
|---|---:|---:|---:|---:|---:|
| 1.2 | 3,599 (63.4%) | 2,177 (38.4%) | 3,269 (57.6%) | 2,204 (38.8%) | 1,768 (31.2%) |
| 1.3 | 1,964 (34.6%) | 405 (7.1%) | 1,502 (26.5%) | 476 (8.4%) | 304 (5.4%) |
| 1.4 | 964 (17.0%) | 28 (0.49%) | 722 (12.7%) | 29 (0.51%) | 1 (0.02%) |
| 1.5 | 556 (9.8%) | 0 | 379 (6.7%) | 1 (0.02%) | 0 |
| 1.6 | 231 (4.1%) | 0 | 119 (2.1%) | 0 | 0 |
| 1.7 | 62 (1.1%) | 0 | 17 (0.30%) | 0 | 0 |
| 1.8 | 16 (0.28%) | 0 | 1 (0.02%) | 0 | 0 |
| 1.9 | 7 (0.12%) | 0 | 0 | 0 | 0 |
| 2.0 | 1 (0.02%) | 0 | 0 | 0 | 0 |
| Wall, grid / refined | 2.0 / 1.92 | 1.5 / 1.45 | 1.8 / 1.74 | 1.5 / 1.46 | 1.4 / 1.38 |
| Front grip +10% at rear grip 2.000, all 7,668 turns | 16 | 0 | 1 | 0 | 0 |
| At 1.4 by speed drop 0-10 / 10-15 / 15-20 / over 20 m/s | 73 / 210 / 256 / 425 | 0 / 0 / 4 / 24 | 20 / 133 / 185 / 384 | 0 / 6 / 4 / 19 | 0 / 0 / 0 / 1 |

The speed-drop bins hold 3,973 / 802 / 450 / 449 turns; every rear grip by bin and the 0.01 refinement counts are in `z4/stage1_tables.txt`. Changing the grip exponent alone moves the wall from 1.92 to 1.45; changing the stiffness exponent alone moves it to 1.74.

**Stage 2, selected fits** (score-matched loss on 480 turns, all parameters free, 8 starts). Objective in deg/s. Wall at the fit: the arm's own fitted parameters with only the rear grip changed, on the 5,674 braking development turns. Slope in deg/s per g on the fit frame (in brackets: smoothed effort; check frame).

| Rotation, (p, q) | Objective | Parameters on a bound | Rear grip, stiffness | Ratio, delay (s) | Wall at the fit, grid / refined | Slope | Extremes at front grip +10%, fit / check frame | Other extremes, fit / check frame |
|---|---:|---|---|---|---|---|---:|---|
| 1, (1, 0.5) | 2.6528 | rear grip, rear stiffness | 1.995, 45.0 | 15.63, 0.081 | 1.6 / 1.51 | -2.72 (-2.54; -2.81) | 0 / 0 | none |
| 1, (0.5, 0.5) | 2.5942 | none | 1.476, 38.4 | 15.68, 0.062 | 1.4 / 1.39 | -1.02 (-0.76; -1.14) | 58 / 49 | none |
| 1, (0.6, 0.6) | 2.6001 | rear stiffness | 1.504, 45.0 | 15.63, 0.069 | 1.5 / 1.45 | -1.49 (-1.25; -1.61) | 72 / 65 | ratio -10%: 1 / 0 |
| 1, (0.5, 1) | 2.6145 | rear grip, rear stiffness | 2.000, 45.0 | 15.63, 0.073 | 1.9 / 1.81 | -1.46 (-1.14; -1.75) | 4 / 6 | ratio -10%: 1 / 0 |
| 2, (1, 0.5) | 2.7222 | rear grip, rear stiffness | 2.000, 45.0 | 15.26, 0.087 | 1.5 / 1.47 | -2.54 (-2.36; -2.16) | 0 / 0 | none |
| 2, (0.5, 0.5) | 2.6480 | rear stiffness | 1.407, 45.0 | 15.31, 0.071 | 1.4 / 1.35 | -0.62 (-0.33; -0.33) | 145 / 70 | none |
| 2, (0.6, 0.6) | 2.6625 | rear stiffness | 1.528, 45.0 | 15.27, 0.076 | 1.5 / 1.44 | -1.34 (-1.09; -1.01) | 12 / 2 | none |
| 3, (1, 0.5) | 2.6679 | rear stiffness | 1.564, 45.0 | 15.32, 0.094 | 1.5 / 1.41 | -2.70 (-2.56; -2.97) | 0 / 4 | none |
| 3, (0.5, 0.5) | 2.5896 | none | 1.369, 38.3 | 15.42, 0.074 | 1.4 / 1.33 | -1.04 (-0.82; -1.13) | 454 / 257 | ratio -10%: 0 / 1 |
| 3, (0.6, 0.6) | 2.5964 | rear stiffness | 1.392, 45.0 | 15.39, 0.082 | 1.4 / 1.39 | -1.95 (-1.83; -1.96) | 368 / 196 | at the fit: 0 / 2; ratio -10%: 0 / 9 |

- Starts: in all ten fits every start stopped on the tolerance (status 2, 9 to 91 evaluations, none at the 200 budget) and 8 of 8 are within 1% of the best objective. In rotations 1 and 2 the starts agree within 0.02% in objective; (0.5, 0.5) in rotation 1 ranges 8% in rear stiffness (35.8 to 38.8) and 5 to 7% in the front stiffnesses, and every other parameter range is under 1.5%. In rotation 3 each arm has two endings: (1, 0.5) 2.6679 (rear grip 1.53 to 1.61) and 2.6705 (1.41); (0.5, 0.5) 2.5896 (rear grip 1.369, stiffness 38.3) and 2.5969 (1.401, 40.9); (0.6, 0.6) 2.5964 (rear grip 1.392, two starts) and 2.6078 (1.447, six starts). Every start: `z4/stage2_starts.csv`.
- Training objective against (0.5, 0.5): (1, 0.5) is 2.3%, 2.8% and 3.0% higher; (0.6, 0.6) 0.2%, 0.6% and 0.3% higher; (0.5, 1) 0.8% higher (rotation 1).
- Fitted rear grip minus the refined wall at the fit: (0.5, 0.5) 0.09 / 0.06 / 0.04; (0.6, 0.6) 0.05 / 0.09 / 0.00; (1, 0.5) 0.49 / 0.53 / 0.15. The fits whose rear grip ends just above their own wall are the ones with many extremes at front grip +10%; (1, 0.5) ends 0.15 to 0.53 above its own wall and has almost none. Of (0.5, 0.5)'s front-grip +10% extremes in rotation 1, 46 of 58 on the fit frame are in windows losing over 20 m/s.
- No extreme at the fit on any fit frame (4,498 / 5,693 / 5,145 turns); on check frames only the two of (0.6, 0.6) in rotation 3 (direction changes of setup C losing 23 and 26 m/s, on 2026-08-15 and 2026-10-23). Ratio +10% and front grip -10%: none anywhere.
- Bias in the -0.8 to -0.5 g bin of longitudinal effort (fit frame, deg/s, rotations 1 / 2 / 3): (1, 0.5) +2.65 / +2.23 / +2.72; (0.5, 0.5) +1.19 / +0.72 / +1.39; (0.6, 0.6) +1.60 / +1.29 / +2.46.

**Check dates** (inner validation): yaw RMSE per date averaged over the 27 dates, deg/s; then per-date paired differences as mean (standard error), with the mean of each rotation after the semicolon.

| Turn type | Formula | (0.5, 0.5) | (1, 0.5) | (0.6, 0.6) | (1, 0.5) minus (0.5, 0.5); rotations 1 / 2 / 3 | (0.6, 0.6) minus (0.5, 0.5); rotations 1 / 2 / 3 | (0.5, 0.5) minus formula, and plus 2 se |
|---|---:|---:|---:|---:|---|---|---|
| Gentle | 1.166 | 1.113 | 1.191 | 1.127 | +0.078 (0.015); +0.062 / +0.096 / +0.081 | +0.014 (0.004); +0.004 / +0.029 / +0.011 | -0.053 (0.050), +0.048 |
| Medium | 2.032 | 1.842 | 1.930 | 1.860 | +0.087 (0.017); +0.090 / +0.043 / +0.141 | +0.018 (0.007); +0.015 / +0.002 / +0.044 | -0.190 (0.047), -0.096 |
| Near limit | 3.168 | 2.720 | 2.804 | 2.760 | +0.084 (0.019); +0.094 / +0.084 / +0.069 | +0.040 (0.021); +0.019 / +0.016 / +0.100 | -0.447 (0.037), -0.372 |
| Direction change | 6.309 | 5.469 | 5.453 | 5.777 | -0.016 (0.013); -0.018 / -0.029 / +0.002 | +0.308 (0.295); +0.011 / -0.014 / +1.143 | -0.840 (0.070), -0.700 |
| All | 3.921 | 3.410 | 3.444 | 3.638 | +0.034 (0.011); +0.036 / +0.026 / +0.040 | +0.227 (0.202); +0.016 / +0.001 / +0.850 | -0.511 (0.031), -0.450 |

- Per-date sd of (1, 0.5) minus (0.5, 0.5): 0.06 to 0.10. Model minus formula, mean plus two standard errors: (1, 0.5) gentle +0.144, medium +0.009, near limit -0.279, direction change -0.704; (0.6, 0.6) gentle +0.068, medium -0.071, near limit -0.325, direction change +0.085.
- (0.5, 1), rotation 1 only (11 dates), minus (0.5, 0.5): gentle +0.005 (0.013), medium +0.006 (0.010), near limit +0.076 (0.030), direction change +0.031 (0.030).
- Steady bias on check dates (predicted minus measured, per date then over dates, deg/s), gentle / medium / near limit / direction change: (0.5, 0.5) +0.30 (0.11) / +0.14 (0.14) / -0.28 (0.17) / -0.34 (0.14); (1, 0.5) +0.38 (0.11) / +0.12 (0.13) / -0.32 (0.16) / -0.44 (0.14); (0.6, 0.6) +0.32 / +0.13 / -0.29 / -0.39; formula +0.00 / +0.22 / +0.15 / +0.33. Per rotation, setup and date: `z4/stage2_tables.txt`, `z4/stage2_check_per_date.csv`.

## 4. What this does and does not show

- Both exponents carry something. The grip exponent sets most of the wall: (1, 0.5) has A's wall within 0.1 at a common parameter set, and (0.5, 1) keeps most of the shipped wall (1.74 against 1.92). The stiffness exponent sets the braking slope: with p = 1 and q = 0.5 it is -2.5 to -2.7, against -0.6 to -1.0 under A (X2 found -3.3 to -3.6 for the shipped law with the pooled loss).
- Keeping stiffness proportional to load costs accuracy: (1, 0.5) is 0.08 deg/s worse than A on gentle, medium and near-limit check turns in every rotation, 2 to 3% worse in training objective, and its rear stiffness is on the bound in every rotation and its rear grip in two.
- (0.6, 0.6) is within 0.03 of (0.5, 0.5) on every type in rotations 1 and 2 but not in rotation 3, where its selected fit ends at its own wall and spins on two check turns. Its rear stiffness is on the 45 bound in all three rotations, and its slope is 0.5 to 0.9 lower than A's.
- Not shown: (0.5, 1) was fitted on rotation 1 only, so nothing here ranks it on check dates. All fits have rear grip and rear stiffness free; how these arms compare once the rear is pinned (Z2, Z3) is not tested. One seed (814). Nothing here is a held-out or chronological score.

## 5. Exploratory

- (0.6, 0.6) minus (0.5, 0.5) without the two dates that carry the spins (2026-10-23, where direction change is 11.90 against 4.22, and 2026-08-15): direction change +0.002, near limit +0.023 over the other 24 dates; the medians over all dates are -0.003 and +0.022.

## 6. Nonblockers

- None new. (`h.steady_bias` pooling over dates and the `uv` deprecation warning were listed in round 1.)

## 7. Wall time and what was not run

Stage 1: 171 s. Stage 2: 1,324 s before the restart and 1,201 s after it, on 4 processes; about 47 minutes from the frozen header to the last table and about 50 from the assignment to this report, against the 45-minute aim. Not run: the (0.5, 1) fit on rotations 2 and 3 (16 starts, 2 evaluations); `uv run --no-sync python /home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/r2/z4/stage2.py 60` from the m4-x1 worktree resumes exactly that, about 20 to 25 minutes on 4 processes. In `r2/z4/`: `stage1.py`, `stage1_tables.py` and `.txt`, `stage1_flags.pkl`, `stage2.py`, `stage2/` (one pickle per start and per evaluated fit), `stage2_tables.py` and `.txt`, `report_tables.py` and `.md`, `stage2_*.csv`, logs of both stage 2 runs. Seed: draw 814 only.
