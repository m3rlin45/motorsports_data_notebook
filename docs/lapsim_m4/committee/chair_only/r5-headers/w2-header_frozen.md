# W2 frozen header: the slide rule in closed form (arms RN, RP, R0)

Written 2026-12-26 08:08 UTC by experimenter m4-w2 (worktree m4-y4), before any run that reads a check frame or a whole fit frame.
Read so far: the committee's memos and reports, and the 200 debugging turns of rotation 1's fit frame that Y3 drew
(`debug_ids.txt`, a byte-identical copy of Y3's: 80 flagged, 60 unflagged direction changes, 60 other), through Y3's saved
debug simulation `r4/y3/sim/debug.pkl` and Y3's debug A0 rule. No number of mine exists on a check date. V1's row and A0's row
have not been re-made. `r4/y3/out/` has not been opened.

## Question (brief-w2)

"Can the recognition of a slide and the hold be written as a rule with a handful of fitted numbers, with no learner and no bank,
grade, position, time in window or setup period, and keep A0's gain?" Three rules, one per author. They are conditional
candidate arms (owner's rulings pending). No arm is named as the candidate.

## Mechanism

In a slide the car keeps turning while the driver takes the wheel off and applies opposite lock; V1 follows the wheel. Y3's A0
recognises this with a boosted-tree classifier and carries V1's limit turn rate instead. Each rule below replaces the
classifier by a few thresholds on steering, speed and V1's own simulated state. V1's simulation runs unchanged underneath.

## What is run (no fit of the two-wheel model)

V1's saved fits (`r2/z3/eval/V1_r{k}_{seed}.pkl`) as re-simulated by Y3 (`r4/y3/sim/{seed}_r{k}_{fit,check}.pkl`, read-only).
Code: `w2lib.py`, `w2score.py`, with byte-identical copies of Y3's `y3lib.py` and `y3score.py`.

**Common, all fixed (Y3's, not fitted).** Speeds floored at 8 m/s. At fix i the reference o(i) is the fix of the trailing 3.0 s
(75 fixes, i included, inside the fix's own window) where |V1's yaw x speed| is largest; s is the sign of V1's yaw there; the
held rate is h(i) = V1's yaw at o(i) x speed at o(i) / speed at i. "The turn's side" of the steering is s x steering > 0.
Every quantity at fix i reads fixes up to i only. No rule reads bank, grade, position, time in window, setup period, throttle,
the gyro or anything derived from measured motion.

### RN (numerics E1). Six fitted numbers
- **Trigger (n1, n2), in any state but a hold.** Y3's candidate fix (|h| at least 8 deg/s and s x (h - V1's yaw) at least
  5 deg/s; fixed), and |V1's lateral tire g| at o(i) at least **n1**, and the wheel unwound by at least **n2** deg within the
  trailing 0.48 s (highest s x steering of the last 12 fixes minus s x steering now), and the wheel still being unwound (see n5).
- **Value (n3, n4).** Output = held rate with the reference frozen at the trigger, times min(1 + **n3** x W / 100, **n4**).
  W = deg unwound, counted from the highest s x steering of the 0.48 s before the trigger to the steering now (floored at 0).
- **Release (n5, n6), from the steering only.** The hold ends at the first later fix where the wheel is no further from the
  turn than it was **n5** fixes before (s x steering now at or above its value n5 fixes ago). The same test, negated, is part of
  the trigger, so a hold can only start while the wheel is being taken off. Then for **n6** fixes the output is V1's yaw, except
  that it may not turn against the turn (zero instead). A new trigger may interrupt this phase.
  Fixed safety: the hold also ends when its frozen reference is more than 3.0 s old.
- "Active" in a turn = a hold fix or a clipped-phase fix at any fix of it.
- Grids (`w2lib.GRIDS`; 48,384 points): n1 in {1.25, 1.2, 1.15, 1.1, 1.0, 0.9, 0.8, 0.6} g; n2 in {150, 120, 100, 80, 60, 50, 40, 30, 20} deg;
  n3 in {0, 0.25, 0.5, 1.0}; n4 in {1.0, 1.15, 1.3, 1.5}; n5 in {1, 2, 3, 5, 8, 12} fixes; n6 in {0, 3, 5, 8, 12, 18, 25} fixes.

### RP (physics E2, arm R). Five fitted numbers
Y3's state machine (`y3lib._machine`) with the rule's truth in place of the classifier's score. The rule is true at fix i when all hold:
- |h| at least **p1** deg/s ("the held rate ... is above a level");
- s x steering x speed^2 has fallen over the last 0.12 s faster than **p2** x 625 per second (p2 is quoted as a steering rate in
  deg/s at 25 m/s), or s x steering is below zero ("falling faster than a set rate or has changed sign");
- s x (h - V1's yaw) at least **p3** deg/s ("V1's yaw has fallen below the held rate by a margin");
- speed now minus speed 0.48 s ago is at least -**p4** m/s ("speed is not falling as it does into a next turn").
The hold starts at the fix where the rule has been true for **p5** consecutive fixes (Y3's n_on); the reference is frozen there
and the output is the held rate. **Y3's release:** the hold ends at the first fix where the rule is not true (this covers Y3's
clause "V1's yaw comes back within [the margin] of the held rate" and stands in for "the score falls under the lower
threshold") or the trailing reference is no longer the frozen one. No blending. E1's exit is not run (W3 has not reported).
- Grids (6,048 points): p1 in {40, 32, 24, 20, 16, 12, 8}; p2 in {none (sign change only), 800, 400, 200, 100, 50};
  p3 in {40, 30, 20, 12, 8, 5}; p4 in {0, 0.25, 0.5, 1.0, 2.0, none (no speed test)}; p5 in {5, 3, 2, 1}.

### R0 (validation E2). One fitted number
The flag's own test with the held rate in place of the gyro: |steering| > 20 deg, |h| > 8 deg/s, opposite signs. The hold (output
h(i), trailing reference, nothing frozen) starts at the fix where that run has lasted the flag's 0.12 s (3 fixes; frozen in
`cycle2.md`) and lasts while the run lasts, for at most **L** fixes. L in {1, ..., 25} (0.04 to 1.0 s).
- **Reading, disclosed.** "One length fitted" could also mean the flag's 0.12 s itself (a minimum run length, the hold then
  lasting as long as the run). I take the maximum length because cycle2 freezes 0.12 s, and because validation's predicted hold
  rate (1.9 to 2.4% of gripping turns) is that of physics's crude rule "limited to opposite lock under 0.6 or 1.0 s". Physics
  applied that limit by reading ahead; a causal rule can only stop holding after L. The other reading is reported on fit
  dates only (a table by minimum length), never on check dates.

### Fitted numbers: from each rotation's fit frame only
For each seed and rotation, every grid point is evaluated on the whole fit frame (in sample; nothing is trained).
- **RN and RP: Y3's selection.** The point with the lowest all-turns figure among the points where the rule is active in at
  most 1.25% of the fit frame's gripping turns and the gripping row is not above V1's by more than 0.1.
- **R0:** the length with the lowest all-turns figure (validation names no cap and predicts a rate above Y3's).
- Ties go to the first point in the grid's listed order. If no point qualifies, or none is below V1's all-turns figure on the
  fit frame, the arm never fires in that rotation and its check rows there are V1's. That outcome is a result and is reported.
- The sweep uses its own per-date sums; the chosen point is re-scored with `merit.merit` and must agree.
- Each rotation's numbers are saved and hashed (`rules/<seed>.sha256`) before its check frame is read.

## Numerics's text exists in two versions (reported to the lead before this header; no answer yet)

`r5/hashes.sha256` (23:38:57) records `r5/m4-numerics.md` as b1c68fca...; the file on disk (23:39:27) is 7735ae8a.... A copy of the hashed
text is `m4-numerics_as_first_read.md` here. E1 differs in release, prediction and kill. Both are quoted below and both are judged.
- **One RN arm.** Trigger and value are the same in both texts. The release follows the text on disk ("left to the experimenter,
  from the steering only"), whose constraint cannot be met by the hashed wording: a hold kept "while the steering is on the
  opposite side" still outputs the held rate in the 0.2 s after the flagged run. The second half of the hashed release ("then
  the output may not turn against the turn for a set time") is n6. The hashed release as worded is not run.

## Known answers first

1. V1 on the three check frames of seed 814: 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4 at one decimal, each turn's squared
   error equal to the saved table to 1e-9 relative.
2. Y3's A0 on seed 814, from Y3's saved rules applied to Y3's saved simulations: 16.1 / 11.4 / 11.2 / 12.8 / 22.3 / 12.4 / 35.9
   at one decimal, each turn's squared error equal to Y3's saved per-turn table to 1e-9 relative.
If either fails I repair the reproduction only; no rule, grid or selection is touched, and the report says so.

## Predictions and kills, word for word

**Numerics E1, text matching hashes.sha256.**
> **Prediction, paired against V1, seed 814:** sliding -8 to -12 (to 28 to 32); runs of 0.3 s or more -14 to -20; direction change -4 to -6;
> all turns -1.9 to -2.5 (to 14.7 to 15.3); gripping within 0.1; gentle, medium and near limit within 0.1.
> **Kill, paired against A0 on seeds 814 to 816** (Y3 showed that level lines sit inside the noise): the mean gain over A0 on the sliding row is under 3.0;
> or the rule is active in more than 2% of gripping turns; or gripping is worse than V1 by 0.1; or unflagged direction changes are worse by 0.2.

**Numerics E1, text on disk.**
> release (two): left to the experimenter, from the steering only. The constraint is section 4: for the 0.2 s after the flagged run ends the car is
> at +4 deg/s with the steering still at -28 deg, so the output there may be neither the held rate nor V1's yaw (-19).
> **Prediction, paired against V1, seed 814:** sliding -5.0 to -8.0 (to 32.4 to 35.4; A0 is -4.5); runs of 0.3 s or more -9 to -13;
> direction change -2.5 to -4.0; all turns -1.2 to -1.7 (to 15.5 to 16.0); gripping, gentle, medium and near limit within 0.1.
> **Kill, paired against A0 on seeds 814 to 816** (Y3 showed that level lines sit inside the noise): the rule is worse than A0 on the sliding row by
> more than 0.5 on the mean of the seeds (then recognition needs the learner); or it is active in more than 2% of gripping turns; or gripping is
> worse than V1 by 0.1; or unflagged direction changes are worse by 0.2. **It earns a place in round 6** if it beats A0 by 1.5 or more.

**Physics E2, arm R (RP).**
> Prediction, paired against V1, seed 814 (a judgement between my crude rule and A0). R: sliding -2.5 to -4.5, direction change
> -1.3 to -2.4, all -0.6 to -1.1, gripping within 0.1, gentle, medium and near limit within 0.1, unflagged direction changes up
> to +0.4.
> Kill for "a rule is enough": R's sliding difference is not below -2.0, or gripping is worse than V1 by more than 0.1, or
> unflagged direction changes by more than 0.5.

**Validation E2, arm R0** (a prediction; its text gives R0 no kill).
> R0, a closed-form rule (the flag's own test with V1's held rate in place of the gyro, one length fitted on fit dates, no learner).
> Prediction, paired against V1 on seed 814: R0: All -0.6 (-1.0 to -0.2); Gripping 0.0 to +0.15; Sliding -2.5 (-4.0 to -1.0);
> Hold in gripping turns 1.9 to 2.4%.

(The last block joins validation's sentence and its table row for R0; the columns are All, Gripping, Sliding, Hold in gripping turns.)

### Readings fixed now
- Rows are `merit.merit`'s on the check dates of the three rotations together (7,668 turns; 7,280 gripping, 388 flagged). A paired
  difference is the arm's row minus the other arm's row on the same turns and the same seed's V1 fits. Predictions and kills are
  read on point values; every difference is also given with its 95% interval over dates (2,000 resamples, seed 814).
- A prediction is "met" in a row when the point value is inside the stated range ("within 0.1": |difference| at most 0.10).
- **Numerics's kill.** "Gain over A0 on the sliding row" = A0's sliding row minus RN's, averaged over seeds 814, 815, 816.
  "Active in more than 2% of gripping turns", "gripping worse than V1 by 0.1" (RN minus V1 above +0.10) and "unflagged
  direction changes worse by 0.2" (RN minus V1 above +0.20; against A0 is shown beside it) are each read on the mean of the
  three seeds; values by seed and by rotation are shown, and I say so if any single seed crosses a line the mean does not.
- **Physics's kill** is read on seed 814 (its prediction's seed). If it fires, RP is not run on seeds 815 and 816 (brief).
- **Hit or miss (slate ruling 9).** The first clause of each kill (numerics: gain over A0 under 3.0, or worse than A0 by more than
  0.5; physics: sliding difference not below -2.0) can only fire on a miss. The other clauses (activity in gripping turns,
  gripping row, unflagged direction changes) apply to a hit and a miss alike: a rule that met its sliding prediction and
  broke one of them is killed. No void clause exists in this experiment.
- A rule that never fires in every rotation scores V1's rows; its sliding difference is 0, so both of numerics's first
  clauses and physics's first clause fire.

### My own predictions (seed 814, paired against V1), from the 200 debugging turns only
On those turns no grid point of any rule was both under the cap and below V1; the turns are 40% flagged and 30% unflagged
direction changes, so I size loosely.
- R0: no length beats V1 on any fit frame; it never fires and its rows are V1's.
- RP: never fires in at least two rotations; sliding difference weaker than -1.0; physics's kill fires on its first clause.
- RN: active in under 1.25% of gripping turns and under 35% of flagged turns; sliding -0.3 to -2.5; all turns -0.05 to -0.6;
  gripping within 0.1; on the mean of the seeds it loses to A0 by 2.0 to 4.3 on the sliding row, so both versions of
  numerics's kill fire on their first clause.

## Seeds

V1's saved fits of seeds 814, 815, 816 (Y3's simulations of them). Nothing of mine is random except the bootstrap (seed 814) and
the draws of the truncation test (seed 814). RN and R0: all three seeds. RP: seed 814, then 815 and 816 unless physics's kill fired.
A0 on 815 and 816 is re-made from Y3's saved rules and checked against Y3's saved per-turn tables.

## Slate ruling 9

- **Circuit unseen (seed 814, every arm).** For each rotation and each circuit of its check dates, the numbers are selected by
  the same rule from the rotation's fit dates at the other circuits, and applied to the check turns at that circuit. Circuit is
  used only to make that split. V1's own fits are not refitted (they saw every circuit's fit dates): a limit.
- **Truncation test (seed 814, check dates, fitted numbers).** 102 turns (per rotation 14 flagged, 10 unflagged direction
  changes, 10 others), 3 cut fixes each, drawn with seed 814.
  (a) Y3's saved V1 arrays cut after fix c, the rule recomputed: output and state must be identical at every fix up to c.
  (b) The turn's inputs cut after c, V1 re-simulated with the frozen harness, the rule recomputed, compared up to fix c - 1.
  Allowances stated now, from the debugging turns: the shipped effort is a centred difference of speed over one fix, so fix c
  itself is left out; and the harness lays its integration grid over the window's whole duration, so with uneven fix spacing
  a cut window gets a slightly different grid (seen: up to 0.012 deg/s in V1's yaw before the cut; exactly 0 where the cut
  duration is a multiple of 0.005 s). Pass: V1's yaw within 0.02 deg/s, each rule's state identical and its output within
  0.02 deg/s. Any state difference is listed with its cause.
- **Holds in gripping turns** by rotation and pooled, every seed.

## Tables I will report

- T1: seven rows, runs of 0.3 s or more (136 turns), runs of 0.12 to 0.3 s (252), direction changes with and without flagged
  turns, for V1, A0, RN, RP, R0: figure, turns, dates, pooled value.
- T2: levels with 95% intervals; paired differences against V1 and against A0 (bootstrap over dates).
- T3: gate (four types, model minus formula in deg/s, limit +0.25; direction changes with and without flagged turns).
- T4a: each rule against the measured flag (hit: active within 0.5 s of the measured longest run; miss; false alarm on a
  gripping turn; first active fix minus the run's start and minus physics's measured onset). T4b: the frozen flag applied to
  each output yaw against the measured flag.
- T5: what each rule misses that A0's trees catch: flagged turns hit by both, by A0 only, by the rule only, by neither, with
  A0's gain on each group; rows with A0's error put on the turns only A0 hits; the rule's own tests at A0's first held fix on
  those turns; Y3's split of the oracle's gain for each rule.
- T6: the fitted numbers by rotation and seed, the fit-date figures they were chosen from, whether a number sits at a grid
  edge, activity by rotation and pooled. Fit-date diagnostics only (never scored on check dates): the lowest point without
  the cap, the cap at 2% and 5%, RN without its raise and without its clip, R0's other reading.
- T7: ratio and front grip +-10% with the rules unchanged (seed 814, Y3's saved simulations): rows, activity, simulated
  |sideways speed| > forward speed by gripping and sliding (V1's state: the rules do not alter it), sliding row moving by more
  than 3 or not.
- T8: seeds side by side; each author's prediction and kill as fired or not; the mean over seeds against A0 with its interval.
- T9: circuit unseen. T10: truncation.
- Not applicable: values at bounds and agreement of the eight starts (nothing is fitted to the two-wheel model; V1's record
  is in `r2/exp-z3.md`). Grid edges are reported in their place.

## What the debugging turns showed, and what I changed because of it (all before this header)

- Traces of five flagged and four unflagged direction changes (`d01_traces.py`), and a table of the 342 places where the wheel
  passes 20 deg opposite to the reference (`d04_events.py`): in 107 the measured yaw stayed with the reference. Opposite lock there
  lasts 0.32 s at the median against 1.76 s for the others; the wheel had been unwound by 75 deg in 0.48 s against 22.
- Sweeps on the 200 turns (`d03_debug_tables.py`; V1 all turns 25.2): R0 26.7 (1 fix) to 49.9 (25 fixes), its other reading 39.0
  to 57.3; RP's lowest point 25.6; RN's lowest 24.6. No point of any arm was under the cap and below V1.
- Changes made after seeing these:
  1. RN's release. First form: the hold ended when the wheel had come back by n5 deg from its lowest value or was back on the
     turn's side. Real changes of direction then held to the 3 s limit. Second form: a rate threshold. Final form: the n5-fix
     test above, which ends a hold when the wheel settles as well as when it comes back.
  2. RN re-triggered at the fix of its own release (the trailing 0.48 s still showed the unwinding). The "still being
     unwound" test was added to the trigger.
  3. R0's length: first coded as the minimum run length, then as the maximum hold length (reading above).
  4. Grids widened towards stricter values (RN n1 up to 1.25 and n2 up to 150; RP p1 and p3 up to 40, p4 down to 0).
- The 200 turns are check turns of rotations 2 and 3. Rotation 1's check dates are untouched by any of this.

## Code at freezing (sha256)

```
af06b5feaced93dbc6f5ab50670377448e47321186cfa365ab283e8cfed39ac4  w2lib.py
1ba3438d1217721c8bb54831e6a3990b0f06b1a821fb05189cd6c893bfc8d9ba  w2score.py
a3c0a21d3e54bc1502a93d2b291c6b2c7a064a44f4d263475a10fbba3f968987  y3lib.py
7d2fc651e9958c71344488f17d669c1942128cc459e5174b4d592c33bbc3da9d  y3score.py
65c921d7ea48b0b972558fb50934a305537e07c127ae800062015da92f26f5ad  s01_known.py
ef6757e2e4f6c49bc7a91f3e5eab8e4476e22c8d1513ecad50fbb055a263318c  s02_fit.py
284fcc2799a77596d01a614cfbabdcfca9607d09f05449c4e5744a2187ef6031  s03_score.py
7d6dfc1aac0842d24f04753d94824c0e2197f95235eba3413fc318a46953791a  s04_sens.py
0fc0b7ae121c31f9d669d25fc9115711c7168f00763b4b264929ee1187924946  s05_unseen.py
a328eae09765ec1c46792d1b7d823868caf11abd61a08f51fd82ceb4a5449cf1  s06_trunc.py
ac871ba481bb8ce17279e05690e34d8f1e7273da891eb584790dea5db86efa7b  s07_summary.py
d457e44bfaebf87250ffe163e68ca32ad6a96416c70f5f2f0a6a042af41d6022  debug_ids.txt
b1c68fcae2274c7628c5f05fd185c508befee11d7ac6b0ab0c697b0f21ea05d9  m4-numerics_as_first_read.md```
`y3lib.py`, `y3score.py` and `debug_ids.txt` equal Y3's files (hashes in `r4/y3/header_frozen.md`). Fixes to these files after this point are listed in
the report with their reason. No grid, constant, selection rule or reading above is changed after a fit-frame or check-date number has been seen.
