# W3 header, frozen before any new check-date score

Experimenter m4-y3 (round 5, follow-up to Y3). Written 2026-12-26 07:57 UTC. Hash in `header.sha256`. Not edited afterwards: changes of
plan go in the report.

## 0. What has been run before this header

- `o00_orient.py`: circuit names and counts by rotation, the type of a turn, the keys of Y3's saved files. No simulation, no score.
- `settings_before_debug.md` (sha256 9d14e7cd...): the grids below, written before any run.
- `w01_debug.py`, `w01b_cut_probe.py`: plumbing on Y3's 200 debug turns of rotation 1's fit frame, with Y3's debug learners
  (`r4/y3/sim/debug.pkl`, `r4/y3/rules/debug_*.pkl`). Pass / fail only: nesting of the new machine in Y3's (88 points, 0 failures),
  the blend against physics's `e03` lines (0 failures), the grid evaluation against `merit.merit` (1e-14), subsetting by circuit,
  the build end to end, the truncation test (240 cuts per arm, 0 failures in forms 1 and 2).
- No check frame of any rotation has been opened by W3. No rule of this experiment has been built.
- Code at this point (sha256): `w3lib.py` 1768111a319d03ff, `y3lib.py` a3c0a21d3e54bc15, `y3score.py` 7d2fc651e9958c71, `w01_debug.py` 5f5cd6dedc06a20a.
  `y3lib.py` and `y3score.py` are byte copies of `r4/y3/` (same hashes as there); `r4/y3/` is read and never written.

## 1. Question

(a) Does the shape of the hold (soft entry, one-piece hold, blended exit) add to Y3's A0 what physics sized? (b) Does A0's
recogniser keep its gain without bank and grade, and on a circuit it has not seen?

## 2. Arms

All on V1's saved fits as re-simulated by Y3 (`r4/y3/sim/`, no fit of the two-wheel model), three rotations, check dates only.

| Arm | What it is | Seeds |
|---|---|---|
| **A0x** | Y3's A0 recogniser (saved learner), the shaped hold of section 3, shape chosen on fit dates | 814; 815 and 816 if its kill does not fire on 814 |
| **Bx** | the same on Y3's B recogniser (reads the steering 1 s ahead; evidence only) | 814 |
| **Cx** | Y3's oracle C (measured onset to the end of the opposite lock) with a 0.2 s exit blend (5 fixes) | 814 (815, 816 beside A0x) |
| **N0** (= A0n) | Y3's A0 procedure exactly (Y3's machine, grid, cap), learner retrained without columns 30 (bank) and 31 (grade) | 814, 815, 816 |
| **N0, circuit unseen** | N0 built, for each rotation and circuit, on the fit frame without that circuit; applied to that circuit's check turns | 814, 815, 816 |

Beside them, declared now (not arms; reference and ruling-9 rows): V1, Y3's A0 and B as saved (known answers), C;
**A0b** and **Bb** (Y3's saved operating point with a fixed 0.2 s exit blend and nothing else: what the blend does at the
recogniser's own exits, nothing selected); **A0, circuit unseen** and **A0x, circuit unseen**, **B / Bx, circuit unseen** (seed 814;
slate ruling 9's row for A0x and Bx, with the unshaped arm from the same learner beside it). Scored variants in total on seed
814: A0x, Bx, Cx, N0, N0 unseen, A0b, Bb, A0 unseen, A0x unseen, B unseen, Bx unseen (11), plus the reruns V1, A0, B, C.

## 3. The shaped hold (A0x, Bx)

Inputs per fix as in Y3: the recogniser's score p on candidate fixes (0 elsewhere), the trailing reference o (largest |yaw x
speed| of V1 in the last 3 s), the held rate h = V1's yaw at o x speed at o / speed now. Seven numbers:
(th_on, th_off, n_on) as in Y3, and d_in, n_off, band, k_b.

- **Soft entry.** Lower level lo = th_on - d_in. Once p has been above lo for n_on consecutive candidate fixes: if p is above th_on
  the hold latches; otherwise the output is w x h + (1 - w) x V1 with w = (p - lo) / d_in, h from the trailing reference.
- **One piece.** A latched hold has weight 1 and its reference frozen. It ends at the first fix where the trailing reference is no
  longer the frozen one, or |h| is under 8 deg/s, or V1's yaw is within `band` of h (towards the reference), or p has been under
  th_off for n_off consecutive fixes.
- **Blended exit.** At the j-th fix after the last latched fix, j = 1..k_b, the output is (1 - j/(k_b+1)) x h + j/(k_b+1) x V1,
  h still scaled by speed (physics's `e03_blend_causal_start.py` convention). A new entry during the blend sits on top of it.
- d_in = 0, n_off = 1, band = 5, k_b = 0 is Y3's machine exactly (tested: identical outputs on the debug turns).
- **Grid:** Y3's 44 points of (th_on, th_off, n_on) x d_in in {0, 0.2, 0.4} x n_off in {1, 3, 6} x band in {5, 10} deg/s x k_b in
  {0, 3, 5, 8} fixes = 3,168 points. Y3's own point is in it.
- **Selection, fit dates only:** out-of-fold scores rebuilt as Y3 made them (five folds by date, same learner and seed; the
  rebuilt scores must reproduce the selection table saved in Y3's rule to 1e-9 and Y3's point, reported pass / fail; if they do
  not, the arm is still run from the rebuilt scores and the report says so). Objective and constraints are Y3's, nothing added:
  lowest all-turns figure on the fit frame; hold applied in at most 1.25% of the fit frame's gripping turns; gripping row not above
  V1's by more than 0.1. Ties: higher th_on, then smaller d_in, n_off, band, k_b. If nothing beats V1 the arm never fires.
- **"Hold applied" in a turn:** the output differs from V1's at any fix (ramp and blend fixes count). The cap, the kills and
  every count use this; turns with a latched hold are counted beside it.
- My reading of physics's words: "two levels" = lo and th_on; "one piece" = the latch with n_off; "blend length" = k_b;
  "release band" = `band` together with th_off.

## 4. Circuit unseen

For each rotation and each of the three circuits (fuji_gp, sodegaura, tsukuba_2000): the learner, its out-of-fold scores, the
operating point (and the shape, for A0x and Bx) are built on the rotation's fit frame without that circuit's turns, with the same
procedure and cap, and applied to the rotation's check turns of that circuit only. The three parts make one table of 7,668 turns.
The circuit is used to form the split and never as an input. V1's own fit is not redone: it has seen every circuit, and so has
the trailing reference built from V1's yaw. Fit dates left per build are reported (the smallest is 8).

## 5. Truncation test (after this header, on check turns, seed 814; no score is read from it)

300 draws of (check turn, cut fix c), 100 per rotation, numpy seed 814, c uniform from fix 5 to the last but two. Arms: A0x, Bx,
N0 with their frozen rules. For each draw the output up to c from cut inputs against the full run:
- Form 1: V1's arrays as given, everything cut at c (Bx: steering kept to c + 25). Criterion: exactly equal, latched state equal.
- Form 2: V1 re-simulated on the turn's inputs cut after fix c + 2, on the full turn's integration grid. Criterion: within
  1e-6 deg/s and latched state equal.
- Form 3, reported, not a criterion: the same with the grid the harness lays on the cut turn.
- Why c + 2 and why two grids (found in the debug run, both are properties of V1 as shipped, not of the hold): V1's effort is a
  centred difference of the recorded speed and its 0.005 s grid is interpolated onto the fixes, so V1's state at fix c reads the
  speed up to fix c + 2; and the harness lays its grid from the first to the last time of the turn it is given, so its step
  (and V1's yaw, by up to about 0.1 deg/s on the debug turns) moves with the length of the window.
- A failure in form 1 or 2 voids that arm's rows. This applies to a hit and to a miss alike.

## 6. Settings, and whether any was chosen on check turns

- **Inherited from Y3 unchanged:** reference window 3.0 s, held rate at least 8 deg/s, candidate gap 5 deg/s, speed floor 8 m/s,
  the 48 features, label, weight floor 25, learner settings, five folds by date, the 44-point grid, the 1.25% cap, the 0.1
  gripping slack. Two of these were changed in Y3 after its debug run on the 200 turns (grid extended from 0.99 to 0.999; cap
  1.0% to 1.25%), and those turns lie on dates that are check dates of rotations 2 and 3. That stands as disclosed in
  `r4/exp-y3.md`; W3 inherits both and does not revisit them.
- **New in W3:** the values of d_in, n_off, band and k_b in the grid, Cx's 0.2 s, the tie rule, the definition of "hold applied",
  the circuit-unseen procedure, the truncation draws. All were written in `settings_before_debug.md` before any W3 run and are
  unchanged, with one exception: the truncation test's second form (c + 1 and the harness's own grid became c + 2 and the full
  turn's grid, with the first kept as form 3) was changed after the debug run showed V1 itself moves with the window's length.
  That is a test's design, not a setting of an arm.
- **No setting of W3 was chosen on check turns by me.** No value was tuned on the debug turns: the debug output was read as pass /
  fail. The grids are ranges, and the values inside them are chosen per rotation on fit dates. What the ranges owe to check
  dates: they were written knowing the round-4 and round-5 results on check dates that every member has read (A0's holds end
  early or break up; physics's 0.2 to 0.32 s blend, picked on check groups with gyro timing; 5 deg/s return band "worse than no
  blend" for the oracle). Cx's 0.2 s is physics's number. The same debug turns as Y3's were used, so the same caveat applies to
  the plumbing: they are check turns of rotations 2 and 3.

## 7. Known answers and checks, read before any arm's row

1. V1: 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4. C: sliding 26.8, direction change 18.4, all 14.5.
2. A0 and B from Y3's saved rules through the new machine at the nested point: squared error per turn equal to
   `r4/y3/out/score_814.pkl` (relative 1e-12) in all 7,668 turns; the same for A0 on 815 and 816. If not, A0x and Bx are void
   until explained (hit and miss alike).
3. Cx: sliding 24.0 and all 14.08 (tolerance 0.05 and 0.01). If not reproduced, A0x and Bx stand as measured and the comparison
   with physics's sizing is not made.
4. Out-of-fold scores reproduce Y3's saved selection tables (section 3).
5. Rules are saved and hashed (`rules/*.sha256`) before the scoring script runs. One scoring pass per seed.

## 8. The authors' predictions and kills, word for word, and my reading

**Physics E1 (A0x, Bx, Cx).**
> "Prediction, paired against V1, seed 814. A judgement between Y3's decomposition and my gyro-timed sizing; I could not size it at
> A0's own exits. A0x: sliding -5.5 to -8.0 (A0 -4.5), runs of 0.3 s or more -9.5 to -14, direction change -2.9 to -4.2,
> all -1.3 to -1.9, gripping within 0.1, gentle, medium and near limit within 0.1. Bx: sliding -11 to -13.5 (B -10.1), all -2.3 to -3.0."

> "Kill: A0x minus A0 on the sliding row is not below -1.0; or gripping is worse than V1 by more than 0.1; or unflagged direction
> changes are worse than V1 by more than 0.3 (A0: +0.19)."

Reading: seed 814, point values of the paired differences on the 27 check dates, intervals beside them. Prediction ranges are
judged by the point value. Kill clause 1: sliding(A0x) - sliding(A0 as rerun) is -1.0 or above. Clause 2: gripping(A0x) -
gripping(V1) above +0.1. Clause 3: the row "direction change, unflagged", A0x - V1, above +0.3. Any one fires. Clause 1 can
only fire on a miss (the prediction puts the difference at -1.0 or below); clauses 2 and 3 are cost clauses and apply to a hit
and a miss alike. Seeds 815 and 816 are run for A0x only if no clause fires on 814; the clauses are then shown per seed, the
kill being judged on 814 as written.

**Physics E2 (A0n).**
> "A0n: within 0.5 of A0 on the sliding row."

> "Kill for 'the place is not doing the work': A0n loses more than 1.0 of A0's -4.5."

Reading: seed 814. Prediction: |sliding(N0) - sliding(A0)| at most 0.5. Kill: sliding(N0) - sliding(A0) above +1.0. It applies
to a miss in that direction only; a better N0 misses the prediction without firing it. Seeds 815 and 816 shown beside.

**Validation E2 (N0; N0 with the circuit unseen).**
> "Prediction, paired against V1 on seed 814 (A0 as run: all -1.07, sliding -4.53, gripping +0.02):"
> "| N0 | -1.0 (-1.4 to -0.6) | 0.0 (-0.05 to +0.05) | -4.2 (-5.5 to -3.0) | 1.0 to 1.5% |"
> "| N0, circuit unseen | -0.7 (-1.1 to -0.3) | 0.0 to +0.1 | -3.0 (-4.5 to -1.5) | up to 3% |"
> (columns: Arm | All | Gripping | Sliding | Hold in gripping turns)

> "Kill of "A0 recognises the opposite lock, not the place": with the circuit unseen the sliding difference is weaker than -2.3
> (half of A0's), or the hold is in more than 2% of gripping turns pooled on any seed."

Reading: prediction on seed 814, point value inside the range. Kill clause 1: N0 circuit unseen, sliding difference against V1
on seed 814 above -2.3 (815 and 816 shown; I say so if either would read differently). Clause 2: N0 circuit unseen, hold applied
in more than 2% of the 7,280 gripping turns pooled over the three rotations, on any of seeds 814 to 816 (N0 with the circuit
seen shown beside; I say so if it would read differently). Clause 1 applies to a miss; clause 2 is a cost clause and applies to
a hit and a miss alike. By rotation the same counts are reported and not read as the kill (written pooled).

**Slate ruling 7.** A milestone (14, 12, 10) is shown by an arm only if the upper end of the 95% interval of its all-turns
figure is at or below it; a point value at or below with an interval above reads "not clear".

## 9. My own predictions (seed 814, paired against V1 unless said)

| Arm | All | Gripping | Sliding | Runs 0.3 s or more | Dir. change, unflagged | Hold applied, gripping turns |
|---|---|---|---|---|---|---|
| A0x | -1.4 (-1.8 to -1.1) | 0.0 to +0.08 | -6.0 (-7.5 to -4.8) | -10 (-13 to -8) | +0.25 (+0.10 to +0.45) | 0.9 to 1.6% |
| Bx | -2.5 (-2.9 to -2.2) | 0.0 to +0.08 | -11.5 (-13 to -10.3) | -17.5 (-20 to -15.5) | +0.2 (0.0 to +0.4) | 0.8 to 1.5% |
| N0 | -1.0 (-1.2 to -0.8) | -0.03 to +0.05 | -4.3 (-5.0 to -3.5) | -7.8 (-9 to -6.5) | +0.2 (+0.05 to +0.4) | 1.0 to 1.6% |
| N0, circuit unseen | -0.75 (-1.05 to -0.45) | 0.0 to +0.1 | -3.2 (-4.3 to -2.0) | -6 (-8 to -4) | +0.25 (+0.05 to +0.5) | 1.0 to 2.5% |
| A0x, circuit unseen | -1.0 (-1.5 to -0.6) | 0.0 to +0.12 | -4.3 (-6.0 to -2.8) | | | 1.0 to 2.5% |

- A0x minus A0 on the sliding row: -1.5 (-3.0 to -0.3). So I put physics's kill clause 1 at about one chance in three of
  firing, and clause 3 as the cost clause most at risk (longer holds and blends lengthen the false alarms too).
- A0b (blend alone at Y3's exits): sliding -0.8 (-1.6 to -0.2) against A0, less than half of the oracle's 2.8, because many of
  A0's holds end early inside the slide and not at its end.
- Cx reproduces 24.0 / 14.08. Truncation: no failure in forms 1 and 2; form 3 changes V1's yaw in most cuts.
- N0 minus A0, sliding: within 0.5 (I agree with physics). Validation's kill: clause 1 about one chance in five; clause 2 about
  one in three on some seed; some rotation above 2% likely.
- Milestones: no arm shows 14 (A0x at about 15.8, interval above 15).

**What I will conclude from what.**
- "The shape adds to the hold": A0x minus A0 on the sliding row, paired interval below zero on 814, same sign on 815 and 816, no
  cost clause fired. "It does not": physics's kill fires, or the interval of A0x minus A0 covers zero.
- "Bank and grade are not doing the work": physics's kill not fired and N0 minus A0 inside +-0.5 on sliding.
- "The recogniser travels to an unseen circuit": validation's kill not fired; and the share of N0's sliding gain kept.
- No void clause of my own beyond sections 5 and 7.

## 10. Order of work and what is reported

1. Rules on fit frames (`w02_build.py`; 6 workers), saved and hashed. 2. Scoring, seed 814 (`w03_score.py`): known answers
first, then every table. 3. Truncation test. 4. The +-10% rows for A0x, Bx, N0 and N0 unseen on Y3's saved perturbed
simulations (seed 814). 5. Seeds 815 and 816: N0, N0 unseen (always), A0x (if not killed), with A0, A0b, C, Cx beside.

Report `r5/exp-w3.md`: the seven rows plus runs of 0.3 s or more and 0.12 to 0.3 s and direction changes with and without
flagged turns, with turns, dates and pooled values; levels with 95% intervals; paired differences against V1, and A0x against
A0, N0 against A0, N0 unseen against N0 (bootstrap over dates, 2,000 resamples, seed 814); the gate (four types, model minus
formula, limit +0.25); confusion table; where the oracle's gain goes for A0 and A0x; the chosen shapes by rotation and seed;
hold applied in gripping turns by rotation and pooled for every learned arm and seed; the circuit-unseen rows by circuit with
the fit dates left; the truncation test; the +-10% rows with extremes split by gripping and sliding and the cliff rule (sliding
row moving more than 3); each prediction as hit or missed and each kill as fired or not; ruling 7's reading. Values at bounds
and the eight starts are V1's (no fit here) and are quoted from round 2.
