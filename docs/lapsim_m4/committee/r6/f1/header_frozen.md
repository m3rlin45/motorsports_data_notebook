# F1: V1 fitted without sliding turns (chair's run, 2026-12-26)

Owner's question: instead of fitting to the dataset, use the slide finding to filter it.

**Arm.** V1 exactly as in `r2/z3/z3_run.py` (law A, score-form loss, rear grip 2.0, rear stiffness 35, 40 turns per cell, 8 starts),
seeds 814, 815, 816, rotations 1 to 3, with one change: turns whose frozen flag is true (`merit.windows().counter_s >= 0.12`) are
removed from each rotation's fit frame before the draw and before the simple formula's fit. The flag uses measured steering and yaw
only. Harness and candidate are imported unchanged (sha256 84236111..., baccfe2a...). Nothing else is varied; no threshold is searched.
**Scoring.** Every check turn of the rotation, slides included, so each row is comparable with the saved V1 of the same seed
(`r2/z3/eval/V1_r{k}_{seed}.pkl`). Rows: all, the four types as today, gripping, the four types without slides, sliding. Differences are
paired against V1 per seed, 95% by bootstrap over dates (2,000).
**Prediction (written before any fit).** Gripping row: within +-0.2 points of V1's 12.4, because V1 scores the same on its fit dates
as on check dates and slides are 5% of turns. Sliding row: worse than V1 by 0 to 1.
**Reading.** A gripping difference whose interval excludes zero on all three seeds counts as an effect of the filter. A gain under
0.2 is "no practical change". The gate (each type within +0.25 deg/s of the formula) is reported under both cuts.
**Not done.** No reserved or chronological date is read. No repo file changes. The filter is not tuned.
