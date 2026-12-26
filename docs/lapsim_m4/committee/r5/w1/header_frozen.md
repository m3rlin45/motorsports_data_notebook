# W1 frozen header (round 5, experimenter m4-y7)

Written and hashed before any new check-date score. Governing texts: `r5/slate.md` rulings 5 to 9, `r5/brief-w1.md`,
`r5/m4-numerics.md` section 5 "E2", `r5/m4-validation.md` section 4 "E1", `r4/experimenter-brief.md`. Not edited after the hash;
changes of plan go in the report.

## 1. What I had seen when this was written

- All of Y7 (`r4/exp-y7.md`, `r4/y7/out_score.txt`), including its table of T0's removal on flagged turns by time relative to
  the start of the opposite lock: 61.8% more than 1 s before it, 75.9% from -1 to -0.5 s, 79.4% from -0.5 to 0 s, 88.2% in the
  0.5 s after it starts. Y2's timing: onset to the start of the lock, median 0.72 s. Numerics's `out_after.txt`.
  So I already know roughly what step 1 will show, and the 70% mark of numerics's kill is close to what T0 removes everywhere on
  flagged turns. My prediction in section 6 says so.
- Debugging before this header, on Y7's 200 debugging turns (rotation 1's fit frame; these are check turns of rotations 2 and 3)
  with debugging-size models: every script of section 2 was run for plumbing. The scores printed there are of models fitted on about
  100 turns and were not used for anything.
- The truncation test was run on those debugging turns (110 cuts, 80 windows, V1 of rotation 1). What it showed, and what I set
  from it: V1's outputs change at the cut fix in every cut (median 0.03, largest 0.17 deg/s of yaw rate), because the shipped effort
  is a centred difference of speed over one fix; before the cut fix they change in 42 of 100 cuts by at most 0.006 relative (0.004
  deg/s), because the integration grid is laid between the first and last fix of the window; every other column was exactly
  unchanged. The allowance of 0.02 in section 4 was chosen after seeing this.
- The places of section 2 were formed from the positions of all development fixes. No score was involved.
- No W1 arm has been fitted on real fit dates and no saved Y7 correction has been split by phase.

## 2. Arms (all evidence only; no candidate)

Learner, settings, seed 814, target, signing, fit rows (every second fix of the fit dates) and check rows (every fix of the
rotation's check dates) are Y7's, on Y7's saved feature table (`r4/y7/work`, read only). V1 is the saved round-2 fit. One thread
per fit, up to 12 fits at a time.

| Arm | Features | Fit rows | Capacity | Fits |
|---|---|---|---|---:|
| T0 | Y7's saved corrections, not fitted again | | | 0 |
| R0 | T0, rotation 1 only: this round's script must reproduce Y7's saved corrections | all fit dates | Y7's inner procedure | 1 |
| U0, circuit never seen | T0 (140) | fit dates at the other two circuits | Y7's T0 choice for the rotation | 9 |
| K0, corner never seen | T0 (140) | fit dates without the held-out group's places | Y7's T0 choice for the rotation | 9 |
| P0, no place inputs, circuit seen | T0 without bank (16 columns), grade (16), time in window, setup period: 106 | all fit dates | Y7's inner procedure | 3 |
| PU, P0 with the circuit never seen (ruling 9's run for P0) | 106 | fit dates at the other two circuits | P0's choice for the rotation | 9 |
| PL, placebo | T0 features of another window of the date (another lap, over 100 m away; Y7's draw) | all fit dates | Y7's inner procedure | 3 |

- **U0 serves both texts** (numerics step 2, validation's U0): run once, judged against both.
- **K0's places.** Position is used only here. At each circuit the positions of all development fixes are cut into 12 cells
  (k-means, seed 814). The cells are ordered by the angle of their centre about the circuit's centre and dealt 0, 1, 2, 0, 1, 2, ...
  into three groups, so neighbouring cells fall in different groups. For group g: the fit drops every fit-date fix that lies in a
  cell of g or within 30 m of a fix that does, at all three circuits; the model scores the check fixes that lie in g's cells. Every
  check fix is scored once. A turn that crosses cells gets each fix from the model that never saw that fix's place. Cells are 88 to
  541 m across; a group holds 25 to 40% of a circuit's fixes and its fit drops 36 to 56%.
- **Limits known now.** U0, K0 and PU take a capacity that was chosen with the held-out part in the inner split. K0's features at a
  check fix reach 2 s back, into road the model has seen. P0 keeps V1's own outputs, which are functions of bank, grade and the
  period's fit; they are V1, so they stay.
- **The rpm reference.** No circuit-unseen arm of W1 has an rpm input (U0 and PU are T0 columns; arms.md lists no T2 arm). The
  brief's requirement has no object here; Y7's limit on its own T2 circuit-unseen run stands unrepaired. I add no T2 arm.

## 3. Step 1: where in the slide T0's removal sits (numerics E2 step 1)

- Y7's saved T0 corrections on the 388 flagged check turns. Onset: `r4/y2/y2lib.onset` (measured sideslip, a label), as numerics
  and validation use it; start and end of the opposite lock: the frozen flag's longest run.
- **Unwinding fix:** the first fix at or after onset where the steering, signed in the turn's direction, is 10 deg or more below its
  highest value since onset. Sensitivity beside it: 10 deg below its value at onset.
- **Phases:** 0 before onset; 1 onset to the unwinding fix (not included); 2 unwinding fix to the start of the lock; 3 the lock;
  4 after it. A fix after the lock is phase 4 whatever else holds. If there is no unwinding fix by the end of the lock, phase 1
  runs to the end of the lock. Counts of such turns are reported.
- **Removal** of a phase: 1 - (sum of T0's squared error) / (sum of V1's squared error) over its fixes, pooled over turns, with a
  95% interval from a bootstrap over dates (2,000). Also by run length, by rotation, and the same table for U0, K0, P0, PU.
- Numerics's "between onset and the unwinding fix" is phase 1; "from there to the end of the lock" is phases 2 and 3 together.
  Phase 0, split at 1 s before onset, is reported beside them as the base rate.
- The prediction and the kill are read on the point value; the interval is quoted beside it, and if it reaches across the mark I
  say so.

## 4. Truncation test (validation E1; rulings 6 and 9)

- Check dates, 100 random fixes per rotation (300; uniform over check fixes that have a fix before and after), plus 34 per rotation
  inside slides (flagged check turns, a fix between 1 s before the lock and its end; my addition, 102 cuts). For each cut fix j:
  inputs cut, V1 of the rotation simulated again on the cut inputs, all 258 columns built again with Y7's builder, compared with
  the saved table at fixes 0 to j. A change is |new - saved| over 0.0001 x max(1, |saved|), or a value missing on one side only.
- **Reading A, as written:** every input ends at fix j. Pass: no change in any column, any tier, at any fix 0 to j, in any cut.
- **Reading B, the shipped effort excepted:** speed and the fix clock are known one fix further (j+1), every other input at j+1 is
  replaced by a wrong value. Pass: no change in any column other than V1's outputs; V1's outputs within 0.02 on the same scale;
  the sign of V1's yaw rate unchanged.
- Control: the whole window built again must equal the saved table.
- Beside both: how far V1's yaw rate and the learner's own correction (U0, K0, P0 models) move at the cut fix and before it.
- **I do not choose between A and B.** I expect A to fail at the cut fix through V1's outputs and B to pass. Ruling 6's first
  condition is reported under each reading, and the report's headline follows A (as written) unless the chair rules for B.

## 5. Rulings 6, 7 and 9 as I will apply them

- **Ruling 6.** Flagged rows count, labelled "replay predictor, may read the driver's correction", only if all three hold:
  1. truncation test: reported under A and under B (section 4);
  2. the placebo gains nothing: PL's difference against V1 on all turns is above -0.2, or its interval includes zero (Y7's frozen
     mark, word for word: "pass if the placebo's difference against V1 on all turns is above -0.2, or its interval includes zero").
     Its gripping and sliding rows are quoted beside it. Y7's own placebo (T2 features) was -0.12 [-0.20, -0.03], sliding -0.25;
  3. numerics's kill does not fire: phase 1 removal by Y7's T0 is 70% or less (section 3).
  If any fails, W1 reads on gripping rows only: sliding and run rows are printed as measured and labelled not counted, every
  prediction on them is "not judged", and all-turn figures are also given with flagged turns at V1's error.
- **Ruling 7.** For each arm, 14, 12 and 10 read from the all-turn row: "shown" only if the upper end of the 95% interval is at or
  below the milestone; "not clear" if the point value is at or below it and the interval reaches above; else "not shown". Given
  twice: flagged rows counted, and flagged turns at V1's error.
- **Ruling 9.** Circuit unseen beside the main rows: U0 beside T0 and K0, PU beside P0. Truncation test: section 4. "Holds in
  gripping turns": the learner has no hold; I report the frozen flag applied to each arm's yaw rate, false alarms on gripping
  turns by rotation and pooled. Hit or miss for each clause: section 7.

## 6. Predictions and kills

**Numerics (E2), word for word.** "Prediction, paired against V1. (1) T0 removes under half of V1's squared error between onset
and the unwinding fix, and over 80% from there to the end of the lock. (2) All turns -2.2 to -3.0 (to 14.2 to 15.0), sliding -13
to -16, gripping 0 to -0.5. (3) Gripping -0.9 to -2.1 (T0 with them: -3.1), sliding within 1.5 of T0's -19.5." "Kill for my
doubt in section 2: T0 removes more than 70% between onset and the unwinding fix. Then the box does not need the correction, the
failed control is unexplained, and the void should stand."

**Validation (E1), word for word.** "Prediction, paired against V1 on check dates: U0, circuit unseen: All -3.3 (-5.2 to -1.6),
Gripping -0.2 (-1.3 to +0.9), Sliding -16.5 (-20 to -13), Runs 0.3 s or more -25 (-31 to -19). K0, corner unseen: All -4.6 (-6.2
to -3.0), Gripping -0.8 (-1.6 to 0.0), Sliding -18 (-21 to -15), Runs 0.3 s or more -27 (-32 to -22)." (a table in the memo;
same numbers) "So I predict U0 at about 13.9 and K0 at about 12.6, with intervals reaching about 15.6 and 14.2: 14 "not clear" in
both, 12 not shown." "Kill of the mechanism: K0's gripping difference is stronger than -1.5, or its sliding difference weaker
than -12."

**Mine** (paired against V1; level in brackets):

| | All | Gripping | Sliding | Runs 0.3 s or more |
|---|---|---|---|---|
| U0 | -2.9 (14.3) | -0.3 (12.1) | -15 (25.5) | -24.5 |
| K0 | -4.2 (13.0) | -1.1 (11.3) | -17 (23.5) | -26 |
| P0 | -5.9 (11.3) | -2.5 (9.9) | -19.2 (21.2) | |
| PU | -2.8 (14.4) | -0.2 (12.2) | -14.5 (26) | |

- Step 1: T0 removes 74% (64 to 82) in phase 1 and 86% (82 to 90) in phases 2 and 3. Numerics's "under half" misses; its "over 80%"
  holds; its kill fires, with about two chances in three. Phase 0 is near 62%, so phase 1 stands only some 10 points above the
  base rate; for U0 I expect phase 0 near 30% and phase 1 near 60%.
- P0: gripping lands below numerics's range (a stronger gain than -2.1): steering and speed over 2 s, and V1's outputs, name the
  corner without bank and grade.
- Validation's kill does not fire; the gripping clause is the one at risk (K0 gripping at -1.1 against the mark -1.5).
- PL: -0.1 on all turns, passes the mark.
- Truncation: A fails, B passes.
- Ruling 6: condition 2 met, condition 1 as in section 4, condition 3 more likely not met. So I expect W1 to read on gripping rows.
- Ruling 7, flagged rows counted: U0 14 not shown or not clear; K0 14 not clear, 12 not shown; P0 14 shown, 12 not clear or shown,
  10 not shown. With flagged turns at V1's error: no milestone shown for any arm (all at 15 or above).

Predictions are judged on the point value rounded to 0.1 against the stated range, with the interval quoted.

## 7. Clauses: what each applies to

| Clause | If it fires | Applies to |
|---|---|---|
| V1 not reproduced (17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4), or R0 differs from Y7's saved T0 by over 0.000001 deg/s | stop; say so | both |
| Ruling 6, any of the three conditions | flagged rows not counted, for every W1 arm | hit and miss alike |
| Numerics's kill (phase 1 over 70%) | numerics's doubt is withdrawn; Y7's void stands; ruling 6 condition 3 fails | both |
| Validation's kill, gripping clause (K0 stronger than -1.5) | the mechanism "gripping gain is memory of corners" is killed | both; counted whatever ruling 6 gives |
| Validation's kill, sliding clause (K0 weaker than -12) | the mechanism "the sliding gain travels" is killed | both; "not judged" if ruling 6 fails |
| Placebo mark | ruling 6 condition 2 fails | both |
| Truncation, reading A or B | ruling 6 condition 1 under that reading | both |
| Capacity cap: a fit that stops at 1,000 rounds | reported, nothing voided | both |

A point value on the wrong side of a mark with an interval that reaches across it is reported as fired or not on the point value,
with "interval reaches across" beside it.

## 8. Tables the report will carry

1. V1 reproduced; R0 against Y7's saved T0.
2. Seven rows, runs of 0.3 s or more and of 0.12 to 0.3 s, direction changes with and without the flag: V1, T0, U0, K0, P0, PU,
   PL, with intervals; paired differences against V1; paired differences between arms (T0 minus K0 row by row: what the place
   ruling buys; T0 minus U0; K0 minus U0; P0 minus T0; PU minus P0).
3. Ruling 6's three conditions, met or not. Ruling 7's reading for 14, 12, 10, both ways.
4. By rotation, by circuit, per date; fit rows, dates and windows left in each U0 and K0 fit; capacity.
5. Step 1's phase table and its variants (section 3).
6. Truncation test (section 4).
7. Frozen flag on each arm's yaw rate by rotation.
8. Every prediction and kill of section 6: holds, misses, fires or not, or not judged.

Seeds: 814 only (learner, placebo draw, k-means, cuts 814 + rotation, bootstrap). Scores with `data/merit.py` only.
