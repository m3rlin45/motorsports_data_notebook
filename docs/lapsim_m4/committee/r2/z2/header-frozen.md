# Experiment Z2 (round 2): a rule for the rear axle

Experimenter m4-x5. Worktree m4-x5 at commit 81f33cfaea31; `harness.py` and `candidate.py` unedited; no code change, so no patch.
This header was written on 2026-12-25 before any run and is not edited afterwards (copy: `r2/z2/header-frozen.md`).

## 1. Header (frozen)

**Slate (copied, with the amendments that rule).** Under A (`h.options(p=0.5, q=0.5)`) with the score-matched loss, rotations 1 to 3,
draw `h.draw(fit_df, 40, seed)`, seed 814, `max_nfev` 200, tanh, brake split and inputs as shipped.
- (i) Rear grip fixed at 1.6, 1.8, 2.0, 2.2, 2.5 with rear stiffness fixed at 35 (amendment): margins by type, extremes at +-10%.
  Reference: the A-score fit with everything free (shipped bounds) on the same draw.
- (ii) Rear stiffness fixed at 20, 25, 30, 35, 45, 60, 90, 130 (front stiffness bound 150), two chained starts per point, the rest
  refitted, rear grip fixed at 2.0; repeated at 25, 35, 45, 90 with rear grip fitted. Lowest three points repeated at 2.5 ms. Each
  point also reports its pooled RMSE on the draw. Check margins by type at 25, 35, 45. Judged on the fit's own objective on the
  rear-grip-2.0 profile.
- (iii) Rear grip 2.0, rear stiffness fitted with all stiffness upper bounds at 150; seeds 814, 815, 816.
- Predictions. Numerics: (N1) check RMSE of every type differs by under 0.03 between rear grip 1.8 and 2.5; (N2) no extreme at +-10%
  from 2.0 up, some at 1.6; (N3) stiffness profile lowest between 25 and 60 and within 1.5% from 27 to 60. Validation: (V1) with rear
  grip 2.0 no extreme at the fit or +-10% in 3 of 3; (V2) margins within 0.03 between 1.8, 2.0 and 2.2; (V3) with rear grip 2.0 the
  objective is within 1% of the reference's and all four margins within 0.03 of the reference's; (V4) with bounds at 150 rear stiffness
  under 100 and under twice every front stiffness in 3 of 3. Physics: (P1) loss within 1.0% of the profile's lowest from 30 to 60 in
  every rotation; (P2) loss at 130 less than 1.5% below the loss at 35 in at least two rotations.
- Kills. (K1) any +-10% extreme with rear grip 2.0: numerics, on any frame in any rotation; validation, in two or more rotations;
  both readings reported. (K2) a margin moving more than 0.05 between 1.8 and 2.2. (K3) loss at 130 more than 1.5% below the loss at
  35 in two rotations. (K4) a free fit above 100 or above twice a front stiffness in two or more rotations.
- Decision rule (fixed by the chair): rear stiffness is fitted under a raised bound only if (ii)'s objective at 20 and at 130 is each
  at least 0.5% above the profile's lowest in every rotation and (iii) lands below 81 in every rotation and seed; otherwise it is 35.

**Mechanism under test.** Rear grip above the spin wall and rear stiffness over a wide range barely change the fit, so both can be
set by rule: rear grip 2.0 clears the +-10% checks, and the objective does not ask for a rigid rear. Primary numbers: +-10% extremes
at rear grip 2.0 (predicted 0); largest move of a margin between 1.8 and 2.2 (predicted under 0.03); objective at 130 against 35
(predicted less than 1.5% lower); fitted rear stiffness under bounds of 150 (predicted under 100 and under twice the front).

**Groups, seeds, control.** `h.dev()`; rotations 1, 2, 3; draw seed 814 (815, 816 only in iii). Control checks before anything is
read: rotation 1 with rear grip 2.0 and rear stiffness 35 must give objective 2.6119 on 8 of 8 starts and ratio 15.71; rotation 1's
reference must give 2.5942 with rear grip 1.476 (`candidate.py`'s self-test); round 1's standard fit on rotation 1 must give 3.335.
If the first fails I stop and report.

**Definitions fixed now.**
- Objective: the score-matched loss on the draw (`rmse` of `c.fit`). "Loss" in (ii) is this objective. Pooled RMSE on the draw beside it.
- Margin: per-date paired difference of check-date yaw RMSE, model minus the formula of `h.formula_fit(fit_df)`, by turn type. Margins
  and differences between arms are read pooled over the 27 check dates (mean, standard error), with the three rotation means beside
  them. "Within 0.03" and "more than 0.05" apply to the pooled mean difference of each type; per-rotation values are reported.
- Extremes: `h.evaluate` on the whole fit frame and the whole check frame, at the fit and with ratio and front grip changed by 10%.
  K1 is read on (i)'s fit at rear grip 2.0; the same counts for (iii)'s fits and (ii)'s points are listed separately.
- Starts. Reference, (i) at 2.0 and (iii): the 8 starts of `c.fit`. (i) at 1.6, 1.8, 2.2, 2.5: two starts, because 8 at every point
  does not fit the budget: (s1) the grid start that gave the best fit at 2.0, (s2) the best solution of the neighbouring point
  nearer 2.0. (ii), rear grip 2.0: (s1) the same grid start with front stiffness at 0.75 of the point's rear stiffness, (s2) the
  neighbouring point's solution nearer 35; at 35, s2 is (i)'s solution at 2.0. (ii), rear grip fitted: (s1) the rear-grip-2.0 solution
  of the same point with rear grip started at 1.9, (s2) the reference's solution. A point's result is the lower of its starts.
  2.5 ms repeats: the three points of the rear-grip-2.0 profile with the lowest objective, same starts as at 5 ms.
- (N3) "lowest between 25 and 60": the lowest grid value is 25, 30, 35, 45 or 60 in every rotation; "within 1.5% from 27 to 60":
  highest over lowest objective among 30, 35, 45, 60 under 1.015 in every rotation (27 is not on the slate's grid; also given with 25).
- (V4), (K4): a rotation holds only if all three seeds hold; seed 814 alone is also given.
- Order and stop rule (chair): controls and reference; (i); (iii); (ii) rear grip 2.0; (ii) rear grip fitted; 2.5 ms repeats.
  8 single-thread processes. No new fit is started after 45 minutes of driver time; fits not started are listed as not run.

---
(End of frozen header. Everything below was written after the runs.)
