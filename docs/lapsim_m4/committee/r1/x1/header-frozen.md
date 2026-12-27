# Experiment X1 (round 1): brake force bookkeeping in recorded-speed mode, and one wall table for every arm

## 1. Header (written 2026-12-25 before any run; frozen)

Experimenter x1. Code and data: commit 81f33cfaea31, worktree m4-x1, shared `data/harness.py` unedited. Budget 6 processes.

**Mechanism under test.** Recorded-speed mode turns every loss of speed into brake force and gives the rear a fixed 35% of it while
load moves forward; the claim (numerics H1, validation H1) is that this is what makes braking windows spin in simulation and puts the
rear-grip "wall" at the 2.0 bound. Physics H2 says the split is not the cause and the load law of the tires is.

**Predictions on record (copied from the slate).**
- Numerics (original): wall drops at least 0.3 under (b); no extreme at front grip +10%; profile flat within 1.5% from the wall to 8.
- Validation (original): (b) removes at least 80% of extremes in windows with a speed drop over 15 m/s at rear grip 1.5; (c) removes under 30%.
- Physics: (b) and (b2) move the wall by less than 0.1; under (A) the wall is near 1.35.
- Numerics (after objections): if (A) moves the wall at least twice as far as (b), the load law ranks first.

**Kill (copied).** Kill for the brake split as the mechanism: (b) removes under 30% of extremes at rear grip 1.5. The wall clause alone does not kill.

**Primary number.** Share of control extremes removed by (b) at rear grip 1.5 over all development braking turns (predicted 80% or more by
validation on the over-15 m/s windows; under 30% kills). Second: wall(a) minus wall(b) (0.3 or more against under 0.1).

**Stage 1 (simulation only).** Turns: all turns of `h.dev()` (train(5) without fold 9's dates) whose `braking` flag is true. One parameter
set for every arm: the lowest-loss fold-5 "sample" row of `docs/lapsim_m4/M4-balanced.csv` as the harness self-test loads it (ratio 14.988,
delay 0.1057 s, rear grip 2.000, rear stiffness 45.0), with only the rear grip changed. Arms as harness options:
(a) `options()`; (b) split=True; (b2) split=True, drag=h.CAR_DRAG; (c) `options()` with smooth=0.5; (A) p=q=0.5; (D) p=q=0.5, split=True;
(S0) p=0, q=1. Rear grip 1.2 to 2.0 in steps of 0.1. Per arm and rear grip: extremes (count, share of braking turns), by speed-drop bin
(0-10, 10-15, 15-20, over 20 m/s). At rear grip 2.000 also front grip +10% (all three setups), on braking turns and on all development turns.

**Rules fixed now for reading Stage 1.**
- Wall: lowest grid value whose extreme share is under 0.1% and stays under 0.1% at every higher grid value. If no value in 1.2..2.0
  qualifies the grid is extended upward in steps of 0.1 to 3.0; if 1.2 qualifies, downward to 0.8. Refinement: steps of 0.01 inside the
  0.1 interval below the grid wall, same rule. Wall verdicts are given on the 0.1 grid and on the refinement; if they disagree both are stated.
- "Removes x%": 1 - (extremes under the arm) / (extremes under (a)) on the same turns and rear grip (net count; the turn-by-turn overlap is
  also reported). The kill uses all braking turns; validation's 80% and 30% use braking turns with speed drop over 15 m/s. The memo's subset
  (near-limit and direction-change braking turns) is reported beside them.
- "Near 1.35": refined wall of (A) inside 1.25 to 1.45. "No extreme at front grip +10%": zero under (b) on all development turns in Stage 1;
  the Stage 2 counts at (b)'s fits are reported beside it.

**Stage 2 (fits).** Rotations 1, 2, 3 of the protocol (check groups G1 = folds 0, 1, 6; G2 = 2, 3; G3 = 4, 8), in that order; arms (a) and (b).
Sample: `h.draw(fit_df, 20, 814)` (240 turns). Control: the standard fit `h.fit(sample, h.SHIPPED)` (8 stable starts, tanh, pooled loss,
shipped bounds, max_nfev 100); rotation 1 must give loss 3.335, rear grip 2.000, rear stiffness 45.000. The same standard fit is run under (b).
Profile: rear grip fixed (through `expand`) at 1.2, 1.4, 1.6, 1.8, 2.0, 2.5, 4, 8, the other nine parameters refitted with shipped bounds and
max_nfev 100, two starts per point: (i) the stable-grid start that gave the arm's best standard fit; (ii) the previous point's solution,
walking outward from 2.0 (down to 1.2, up to 8), where 2.0's "previous" is the arm's standard-fit solution. The better start is kept.
Recorded: training loss (pooled RMSE on the 240), extremes on the whole fit frame and check frame, nominal and with ratio and front grip
changed by 10%. "Flat within 1.5%": (max - min) / min of training loss over the Stage 2 points at or above the arm's Stage 1 grid wall,
per arm and rotation; met only if every arm and rotation run is inside 1.5%. For the two standard fits the protocol's tables are reported.
Seeds: draw seed 814 only; nothing else is random. No held-out or chronological score, no fold 5 or 9 date, no tuning.
Time limit about 60 minutes; if it binds, rotations are dropped from the end and listed.
