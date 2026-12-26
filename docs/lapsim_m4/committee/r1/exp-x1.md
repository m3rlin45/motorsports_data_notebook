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

## Addendum from the chair (added under the frozen header on 2026-12-25 at 16:07 UTC; the header above is unchanged)

Copied from the last section of `r1/slate.md`, "Addendum (chair, before any result): corrections from m4-physics, received after launch":
"X1: physics gave no wall prediction in its memo. Its prediction now on record: (b) moves the wall by at most 0.2 and arm (A) by at least 0.4; it withdraws its 'the split is not the cause' wording if (b) moves the wall 0.3 or more."

Timing, for the record: the slate file was last changed at 15:27:59 UTC, before this experiment's first run (about 15:29 UTC). I had read the slate before that and saw the addendum only after every run had finished and sections 2 to 7 were written. No run, rule or number was changed because of it; it adds row 9 to the verdict table. Rows 6 and 7 are kept as the slate first gave them; the addendum says they were not physics's own wording.

## 2. Verdicts

Stage 1 is over the 5,674 braking turns of the 7,668 development turns (27 dates), at the saved fold-5 parameter set. "Refined" is the 0.01-step refinement declared in the header.

| # | Prediction | By | Verdict | Numbers |
|---|---|---|---|---|
| 1 | Wall drops at least 0.3 under (b) | numerics | **not met** | wall 2.0 to 1.9 on the grid (0.1); 1.92 to 1.86 refined (0.06) |
| 2 | No extreme at front grip +10% under (b) | numerics | **not met** | Stage 1: 9 of 7,668 turns (control 16). At (b)'s own standard fits: 2, 1, 0 on the fit frames and 0, 0, 6 on the check frames of rotations 1, 2, 3 (control 5, 4, 9 and 3, 0, 11) |
| 3 | Profile flat within 1.5% from the wall to 8 | numerics | **not met** (control, rotations 1 and 2) | (max - min) / min of training loss over rear grip 2.0, 2.5, 4, 8: control 1.66%, 1.78%, 0.49%; (b) 1.22%, 1.20%, 0.33%. The loss falls all the way to 8 in all six profiles |
| 4 | (b) removes at least 80% of extremes in windows with speed drop over 15 m/s at rear grip 1.5 | validation | **not met** | 480 to 446 of 899 turns: 7.1% (52 control extremes cured, 18 new ones) |
| 5 | (c) removes under 30% (same turns) | validation | **met** | 480 to 447: 6.9%; all braking turns 556 to 501: 9.9% |
| 6 | (b) and (b2) move the wall by less than 0.1 | physics | **met** refined; exactly 0.1 on the grid | refined 0.06 (b) and 0.05 (b2); on the grid both go from 2.0 to 1.9 (at 1.9: control 7 extremes, (b) 1; the limit is 5.67 turns) |
| 7 | Under (A) the wall is near 1.35 | physics | **met** | 1.38 refined, 1.4 on the grid (1 extreme at 1.4, 304 at 1.3) |
| 8 | If (A) moves the wall at least twice as far as (b), the load law ranks first | numerics, after objections | **condition met** | (A) moves it 0.54 refined (0.6 grid), (b) 0.06 (0.1): 9 times (6 times) as far |
| 9 | (b) moves the wall by at most 0.2 and (A) by at least 0.4; "the split is not the cause" is withdrawn if (b) moves it 0.3 or more | physics, chair's addendum | **met**; withdrawal not triggered | (b) moves it 0.1 on the grid, 0.06 refined; (A) 0.6 on the grid, 0.54 refined. (b) is under 0.3 at either resolution |

**Kill criterion: fired.** At rear grip 1.5, (b) removes 6.3% of the control's extremes over all braking turns (556 to 521; 60 cured, 25 new), under the 30% line. On the memo's subset (near-limit and direction-change braking turns, 4,189) it is 5.9% (539 to 507). By the slate's rule the brake split is killed as the mechanism.

**Required checks.** Rotation 1's control: loss 3.3350 on 8 of 8 starts, rear grip 2.000, rear stiffness 45.000. No nonfinite output in any simulation or fit. Header frozen before the first run (copy in `x1/header-frozen.md`). No tracked file changed, so there is no patch.

## 3. Results

**Stage 1.** Extremes among the 5,674 braking turns, count (share); one parameter set, only the rear grip changed.

| Rear grip | (a) control | (b) split | (b2) split + drag | (c) smoothed | (A) p=q=0.5 | (D) A + split | (S0) p=0, q=1 |
|---|---:|---:|---:|---:|---:|---:|---:|
| 1.2 | 3,599 (63.4%) | 3,741 (65.9%) | 3,785 (66.7%) | 3,491 (61.5%) | 1,768 (31.2%) | 2,110 (37.2%) | 2,859 (50.4%) |
| 1.3 | 1,964 (34.6%) | 2,179 (38.4%) | 2,215 (39.0%) | 1,844 (32.5%) | 304 (5.4%) | 330 (5.8%) | 1,106 (19.5%) |
| 1.4 | 964 (17.0%) | 997 (17.6%) | 1,012 (17.8%) | 885 (15.6%) | 1 (0.02%) | 2 (0.04%) | 495 (8.7%) |
| 1.5 | 556 (9.8%) | 521 (9.2%) | 542 (9.6%) | 501 (8.8%) | 0 | 0 | 190 (3.3%) |
| 1.6 | 231 (4.1%) | 132 (2.3%) | 167 (2.9%) | 189 (3.3%) | 0 | 0 | 50 (0.9%) |
| 1.7 | 62 (1.09%) | 32 (0.56%) | 33 (0.58%) | 45 (0.79%) | 0 | 0 | 3 (0.05%) |
| 1.8 | 16 (0.28%) | 11 (0.19%) | 11 (0.19%) | 11 (0.19%) | 0 | 0 | 1 (0.02%) |
| 1.9 | 7 (0.12%) | 1 (0.02%) | 1 (0.02%) | 2 (0.04%) | 0 | 0 | 0 |
| 2.0 | 1 (0.02%) | 0 | 0 | 0 | 0 | 0 | 0 |
| Wall, grid / refined | 2.0 / 1.92 | 1.9 / 1.86 | 1.9 / 1.87 | 1.9 / 1.87 | 1.4 / 1.38 | 1.4 / 1.39 | 1.7 / 1.68 |
| Front grip +10% at rear grip 2.000 | 16 | 9 | 9 | 7 | 0 | 0 | 0 |
| At 1.5 by speed drop 0-10 / 10-15 / 15-20 / over 20 m/s | 6 / 70 / 129 / 351 | 9 / 66 / 102 / 344 | 9 / 71 / 113 / 349 | 2 / 52 / 106 / 341 | none | none | 0 / 9 / 32 / 149 |
| At 1.8 by speed drop | 0 / 0 / 3 / 13 | 0 / 0 / 1 / 10 | 0 / 0 / 1 / 10 | 0 / 0 / 1 / 10 | none | none | 0 / 0 / 0 / 1 |

The speed-drop bins hold 3,973 / 802 / 450 / 449 turns; every rear grip by bin is in `x1/stage1_tables.txt`. The refined walls of (a), (b), (b2), (c) rest on a handful of turns (control: 7 extremes at 1.91, 4 at 1.92; (b): 6 at 1.85, 5 at 1.86). All front-grip +10% extremes are braking turns with a speed drop over 15 m/s; none of the 1,994 non-braking turns is extreme in any arm.

**Stage 2, standard fits** (240 turns, 8 starts), control (a) against (b), per rotation. Loss is pooled yaw RMSE in deg/s.

| Rotation, arm | Best loss | Other starts | Top 3 within 1% | Rear grip, stiffness | Ratio, delay (s) | Front grip A / B / C | Extremes at front grip +10%, fit / check frame |
|---|---:|---|---|---|---|---|---:|
| 1 (a) | 3.3350 | all 8 equal | yes | 2.000, 45.00 | 14.01, 0.107 | 1.27 / 1.18 / 1.35 | 5 / 3 |
| 1 (b) | 3.3193 | 4 equal; 4 at 3.437 (rear grip 1.75) | yes | 2.000, 45.00 | 14.22, 0.109 | 1.26 / 1.19 / 1.33 | 2 / 0 |
| 2 (a) | 3.5221 | 6 equal; 2 at 5.964 (rear grip 1.25) | yes | 2.000, 45.00 | 14.12, 0.113 | 1.14 / 1.13 / 1.31 | 4 / 0 |
| 2 (b) | 3.4916 | 4 equal; 3 at 3.658 (rear grip 1.69); 1 at 4.027 (1.50) | yes | 2.000, 45.00 | 14.24, 0.114 | 1.14 / 1.18 / 1.30 | 1 / 0 |
| 3 (a) | 3.9388 | 2 equal; 6 at 3.958 (rear grip 1.95) | yes | 2.000, 45.00 | 14.62, 0.125 | 1.17 / 1.21 / 1.31 | 9 / 11 |
| 3 (b) | 3.9304 | 2 equal; 6 at 3.948 (rear grip 1.86) | yes | 2.000, 45.00 | 14.71, 0.126 | 1.17 / 1.20 / 1.31 | 0 / 6 |

- Bounds: rear grip and rear stiffness are within 0.5% of their upper bounds in all six selected fits; no other parameter is.
- Every start stopped on the tolerance (status 2), none at the 100-evaluation budget; 8 to 93 evaluations. Starts that end elsewhere all began at rear grip 1.6. Spread over the best three: under 0.002 in ratio and 0.008 in any stiffness in rotations 1 and 2; in rotation 3 the third-best is the other basin (ratio 0.11 / 0.03, rear grip 0.05 / 0.14, front grip C 0.14 / 0.09 for a / b). Every start with all its parameters: `x1/stage2_starts.csv`.
- Extremes at the fit: none in any of the six, on fit frames (4,498 / 5,693 / 5,145 turns) or check frames (3,170 / 1,975 / 2,523), so every speed-drop bin is zero. Ratio -10%: 1 turn (control, rotation 1, fit frame). Ratio +10% and front grip -10%: none.

Check dates (inner validation): yaw RMSE per date averaged over dates, deg/s, and per-date paired differences as mean (standard error) over the 27 dates.

| Turn type | Control, rot. 1 / 2 / 3 | (b), rot. 1 / 2 / 3 | Formula, rot. 1 / 2 / 3 | Control minus formula | (b) minus formula | (b) minus control | Its sign by rotation |
|---|---|---|---|---|---|---|---|
| Gentle | 1.386 / 1.508 / 1.326 | 1.366 / 1.459 / 1.340 | 1.355 / 1.098 / 0.956 | +0.245 (0.087) | +0.224 (0.083) | -0.021 (0.009) | - - + |
| Medium | 2.127 / 2.054 / 2.289 | 2.102 / 2.040 / 2.246 | 2.145 / 1.939 / 1.973 | +0.112 (0.086) | +0.086 (0.082) | -0.026 (0.009) | - - - |
| Near limit | 3.024 / 2.859 / 2.838 | 2.988 / 2.813 / 2.788 | 3.378 / 3.041 / 2.983 | -0.245 (0.074) | -0.287 (0.069) | -0.043 (0.012) | - - - |
| Direction change | 5.529 / 5.895 / 4.952 | 5.513 / 5.879 / 4.732 | 6.503 / 6.806 / 5.437 | -0.823 (0.112) | -0.894 (0.093) | -0.071 (0.049) | - - - |
| All | 3.476 / 3.623 / 3.627 | 3.449 / 3.597 / 3.457 | 3.942 / 3.989 / 3.803 | -0.357 (0.057) | -0.421 (0.048) | -0.064 (0.032) | - - - |

- Per-date sd of model minus formula on gentle turns: 0.41, 0.50, 0.35 (rotations 1 to 3). Of (b) minus control: 0.02 to 0.07, except direction change in rotation 3 (0.47), where one date (2026-10-23) moves by -1.27. By the protocol's rule (b) differs from the control on gentle, medium and near-limit turns (by 0.02 to 0.04 deg/s), not on direction change or all turns. Gentle against the limit: margin plus two standard errors is +0.42 (control), +0.39 (b), limit +0.25.
- Steady bias on check dates (predicted minus measured, per date then over the 26 or 27 dates, deg/s, standard error in brackets), control then (b): gentle +0.71 (0.12), +0.68 (0.12); medium +0.26 (0.14), +0.27 (0.13); near limit -0.32 (0.15), -0.26 (0.15); direction change -0.49 (0.14), -0.42 (0.13). Gentle by setup, control / (b) / formula: A +0.69 / +0.64 / -0.11, B +0.91 / +0.86 / +0.02, C +0.25 / +0.29 / +0.16. Per rotation and setup: `x1/stage2_tables.txt`.

**Stage 2, profile**: rear grip fixed, the other nine parameters refitted. Each cell: training loss on the 240 turns (deg/s); extremes at that fit on the fit frame / check frame; the same with front grip +10%.

| Rear grip | Rot. 1 (a) | Rot. 1 (b) | Rot. 2 (a) | Rot. 2 (b) | Rot. 3 (a) | Rot. 3 (b) |
|---|---|---|---|---|---|---|
| 1.2 | 13.572; 59/60; 341/253 | 9.661; 122/151; 783/639 | 8.560; 131/13; 436/92 | 8.132; 215/61; 599/204 | 6.254; 42/43; 369/175 | 5.241; 27/22; 406/269 |
| 1.4 | 6.240; 59/70; 223/235 | 3.771; 14/40; 299/179 | 4.185; 17/1; 194/50 | 4.033; 51/44; 374/118 | 4.566; 1/22; 243/113 | 4.310; 0/25; 318/166 |
| 1.6 | 3.638; 28/46; 76/100 | 3.483; 19/47; 136/106 | 3.772; 12/0; 68/4 | 3.644; 0/0; 138/52 | 4.095; 1/22; 116/65 | 4.012; 0/19; 209/94 |
| 1.8 | 3.410; 3/0; 29/32 | 3.361; 1/0; 26/26 | 3.596; 1/0; 12/0 | 3.529; 0/0; 14/5 | 3.974; 0/15; 55/41 | 3.950; 0/11; 46/32 |
| 2.0 | 3.335; 0/0; 5/3 | 3.319; 0/0; 2/0 | 3.522; 0/0; 4/0 | 3.492; 0/0; 1/0 | 3.939; 0/0; 9/11 | 3.930; 0/0; 0/6 |
| 2.5 | 3.297; none | 3.294; none | 3.482; none | 3.467; none | 3.925; none | 3.922; none |
| 4 | 3.284; none | 3.283; none | 3.465; none | 3.454; none | 3.921; none | 3.919; none |
| 8 | 3.281; none | 3.279; none | 3.460; none | 3.450; none | 3.920; none | 3.917; none |

- At 2.0 the control's profile point returns the standard fit. Rear stiffness is at its 45.0 bound at every point from 1.4 up. From 2.0 to 8 the ratio rises by 0.1 to 0.7 and the front grips by 0.02 to 0.09.
- From 1.6 up every fit stopped on the tolerance and the two starts agree to four digits, except rotation 2 (a) at 1.8 (4.377 from the grid start, 3.596 continued), rotation 1 (a) at 1.6 (3.660, 3.638) and rotation 3 at 1.8 (grid start better: 3.974 against 3.988 for (a), 3.950 against 3.959 for (b)). At 1.2 and 1.4, nine of the 24 fits stopped at the 100-evaluation budget, so those two rows are upper bounds.
- The 240 fitted turns themselves have no extreme from 1.4 up, except rotation 1 (a) (from 1.6 up), while the fit or check frames still have some at 1.8 in five of the six profiles (not rotation 2 (b)). Parameters and whole-frame losses for every point: `x1/stage2_profile.csv`.

## 4. What this does and does not show

- At one common parameter set the split by axle load barely changes how many braking turns spin at rear grip 1.5 (6%) and moves the wall by 0.06 to 0.1. Drag adds nothing to it and smoothing the effort does as little. Halving the load exponents moves the wall by 0.54 to 0.6 and leaves no extreme at 1.5 or with front grip +10%; adding the split to that (D) changes nothing.
- Refitting does not rescue the split: under (b) rear grip and rear stiffness are on their bounds in all three rotations, the loss still falls from 2.0 to 8 (by 0.3 to 1.2%; control 0.5 to 1.8%), and starts from rear grip 1.6 still end in a worse minimum in rotations 1 and 2.
- The split is not without effect: it cuts the control's extremes by 43 to 48% at rear grip 1.6 to 1.7 and by about half or more with front grip +10%, lowers training loss by 0.2 to 0.9%, and lowers check RMSE by 0.02 to 0.04 deg/s on three of four turn types. Gentle steady bias and the gentle margin do not move.
- Not shown: Stage 1 uses parameters fitted under the shipped law, and no fit was run for (A), (D) or (S0), so their walls at their own fits are untested here. No profile rises again by 8, so nothing here gives rear grip an upper limit under either arm. Nothing here is a held-out or chronological score.

## 5. Exploratory

- (b)'s removal of the control's extremes depends on the rear grip: it has more extremes than the control at 1.2 to 1.4 (4%, 11%, 3% more), then removes 6% at 1.5, 43% at 1.6 (231 to 132), 48% at 1.7 (62 to 32), 31% at 1.8 (16 to 11). (S0) removes 66% at 1.5 (556 to 190).

## 6. Nonblockers

- `h.steady_bias` pools samples over dates; the protocol asks for per-date averages with a standard error (computed in `x1/stage2_tables.py` instead).
- Rotation 1's check group has one date of setup C and rotation 3's one date of setup A, so per-setup standard errors there do not exist.
- `uv run` warns that the pre-release mode `if-necessary-or-explicit` is deprecated.

## 7. Wall time and what was not run

Stage 1: 133 s. Stage 2: 1,736 s (48 standard-fit starts, 96 profile fits, 54 evaluations), both on 6 processes; about 35 minutes from the frozen header to the last table. Everything on the slate ran. In `r1/x1/`: `stage1.py`, `stage1_tables.py`, `stage1_flags.pkl` (per-turn flags), `stage1_tables.txt`, `stage2.py`, `stage2_tables.py`, `stage2/` (one pickle per fit and evaluation), `stage2_tables.txt`, `stage2_*.csv`, logs. Seed: draw 814 only.
