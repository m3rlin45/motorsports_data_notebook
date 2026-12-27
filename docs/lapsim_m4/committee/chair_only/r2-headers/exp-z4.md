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
