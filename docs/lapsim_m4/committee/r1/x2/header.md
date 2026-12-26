# Experiment X2 (round 1): load law of the two tires

## 1. Header (written 2026-12-25T15:29:08Z, before any run; frozen)

Experimenter x2. Worktree `m4-x2` at commit 81f33cfaea31. No model code is changed: every arm is a harness option.

**Mechanism under test** (physics H1 and H2, numerics H2). Stiffness and grip proportional to axle load, with full geometric load
transfer, make the simulated car over-rotate under braking and under-rotate under power; the fit answers with stiff axles and a
rear grip pushed to its bound. A weaker load law (exponents p for stiffness and q for grip below 1) should remove that.

**Arms** (from the slate, unchanged). control p = q = 1; (A) p = q = 0.5; (B) p = 0.7, q = 0.9; (S0) p = 0, q = 1;
(C) one shared exponent p = q fitted in [0, 1], started at 0.5 and at 1; (D) arm A plus brake force split by current axle load.

**Predictions on record** (copied from the slate).
> Physics: under A, rear stiffness below 40 and rear grip below 1.9 in every rotation; bias in the -0.8 to -0.5 g
> bin within 1.5 deg/s; training loss at least 2% below control; extremes at front grip +10% cut to a tenth or fewer; slice loss within
> 2% of its best at rear grip 1.5. Numerics: under S0 the slope of bias against effort is within 1 deg/s per g of zero, rear stiffness
> below 45 and ratio at least 15.5; in arms with p = 1 the slope stays below -2.

**Kill criteria** (copied from the slate).
> Kill: under A and C rear stiffness is at 44.9 or more in two or more rotations; or training loss is not below control in two or
> more rotations; or the +10% front-grip extremes are not at least halved; or A's slice loss at rear grip 1.5 is more than 2% above
> its best. (Rear grip sitting on its bound does not kill by itself: all three members expect a flat loss above the wall.)

**Primary number.** Arm A's fitted rear stiffness per rotation (predicted below 40; control expected at the bound 45).

**Groups, seeds, control.** Development turns `h.dev()` (outer folds 5 and 9 excluded). Rotations 1, 2, 3 of the protocol: check
groups G1 = {0, 1, 6}, G2 = {2, 3}, G3 = {4, 8}; fit on the other two. Fit turns: `h.draw(fit_df, 20, 814)` (240 turns), the same
draw for every arm of a rotation. Control: the standard fit `h.fit(draw, h.SHIPPED)`: 8 stable starts, tanh, pooled squared error,
shipped bounds, `max_nfev` 100. Gate: rotation 1's control must give loss 3.335, rear grip 2.000, rear stiffness 45.000; if it does
not, nothing else is run. Each start is run as its own `h.fit(..., starts=[one start], workers=1)` call, 6 at a time.
Arm C: parameters are the standard ten plus the exponent e (bounds 0 and 1), `expand` returns `h.options(e, e)`; 16 starts = the 8
stable starts with e = 0.5 and with e = 1; agreement of starts is taken over all 16. The simple formula is refitted per rotation
with `h.formula_fit(fit_df)`.

**Definitions fixed now, where the slate leaves a choice.** "Selected fit" = the start with the lowest cost.
- *Fit draw*: the 240 fit turns. *Fit frame*: all development turns on the rotation's fit dates. *Check frame*: all turns on its check dates.
- *Training loss*: pooled yaw-rate RMSE (deg/s) of the selected fit on the fit draw. "Below control" and "2% below" are judged per
  rotation; I also give the mean over rotations. The physics prediction counts as met only if it holds in all three rotations.
- *Extremes at front grip +10%*: turns with |sideways speed| above forward speed at any step, front grip of every setup times 1.1,
  nothing refitted, counted on the fit frame (verdict) and on the check frame (reported). Verdict on the total over the three
  rotations, per-rotation counts shown. If the control's total is below 10 the ratio clauses are "not testable", not met or failed.
- *Bias against longitudinal g*: predicted minus measured yaw, signed to the turn direction, on steady samples (over 0.5 s from both
  ends, steering rate under 20 deg/s) with |speed x measured yaw| above 0.3 g. Longitudinal g is `h.effort_of(turn, 0.5) / g` (0.5 s
  centred running mean, as in the physics memo's table). Bins as in the slate. Turns: the fit frame (verdict; the physics threshold
  came from a whole training set) and the check frame (reported). Value per bin: mean over all samples of the rotation (verdict, the
  way the 1.5 deg/s threshold was derived), plus the mean over dates of per-date means with its standard error (dates with at least
  20 samples in the bin). "Within 1.5 deg/s" must hold in all three rotations.
- *Slope* (deg/s per g): least-squares line of the same per-sample signed error on longitudinal g over those samples (lateral g above
  0.3, no upper cap, as the slate says). Primary: unsmoothed effort `h.effort_of(turn) / g`, as numerics computed the number its
  prediction refers to. Secondary, reported beside it: the 0.5 s smoothed effort. Fit frame for the verdict, check frame reported.
  If primary and secondary give different verdicts I say so. "Arms with p = 1" = the control (and C only if its exponent ends
  within 0.5% of 1). Each numerics clause must hold in all three rotations.
- *Rear-grip slice* (control and A): rear grip 1.2 to 3.0 in steps of 0.1, other parameters at the selected fit, no refit; pooled
  RMSE on the fit draw (verdict) and on the fit frame (reported), with extremes. "Best" = lowest value on that grid, per rotation.
  Prediction and kill clause 4 must hold or fire per rotation; I report each rotation.
- *At a bound*: within 0.5% of it (`h.at_bounds`). A value at the bound does not count as "below" it.
- *Kill clause 1* is read as: both A and C have rear stiffness at 44.9 or more in two or more rotations (the physics memo's
  "A and C both"). Clauses 2 and 3 are evaluated for A and for C separately and both are shown; the kill is called on A, the arm
  the predictions are about, and C is reported beside it.
- Protocol tables (starts, bound hits, extremes at the fit and with ratio and front grip at 0.9 and 1.1 by speed-drop bin, steady
  bias by type and setup as date means with standard errors, check RMSE per date and type, paired differences model against formula
  and arm against control) are produced for every arm and rotation; full versions go to `r1/x2/`, the report carries summaries.
- Any nonfinite simulation output is rejected and reported. Order of work if time runs out: the slate's arm order, rotation 1 first.

---
