# Y3 frozen header: held-limit rule for slides

Written 2026-12-26 05:55 UTC, before any run on a check date. Until now this experiment has read only 200 turns of rotation 1's
fit frame (`debug_ids.txt`: 80 flagged, 60 unflagged direction changes, 60 other unflagged turns, drawn once with seed 814) and
the committee's memos. No scored number on check dates exists yet, including V1's row and the oracle.

## Mechanism (physics H1)

In a slide the car keeps turning at its limit rate while the driver unwinds the wheel and applies opposite lock. V1 follows the wheel.
A rule that recognises the slide and carries the limit turn rate instead removes that error. The open point is recognition from
causal inputs.

## What is run

No fit of the bicycle model. V1's saved fits (`r2/z3/eval/V1_r{k}_814.pkl`, `["xs"]`) are re-simulated with `data/harness.py` and
`data/candidate.py` (`c.A`) on each rotation's fit frame and check frame. Every arm is a rule on top of that simulation.

**The held rate.** At fix t the reference instant t_o is the fix in the trailing 3.0 s (75 fixes, t included) where V1's
|yaw rate x speed| is largest. The held rate is h(t) = V1's yaw at t_o x speed at t_o / speed at t (speeds floored at 8 m/s, as in
the oracle). t_o is the rule's "onset": the last time V1 was at its largest lateral acceleration.

**Candidate fixes.** |h| is at least 8 deg/s and h exceeds V1's yaw by at least 5 deg/s in the reference's direction. A hold can
only be applied at a candidate fix.

**Recogniser.** A gradient-boosted classifier (scikit-learn `HistGradientBoostingClassifier`, 300 trees, learning rate 0.05, 15
leaves, at least 100 fixes per leaf, L2 1.0, no early stopping) on the candidate fixes of the rotation's fit frame.
- Label 1: the held rate is closer to the measured yaw than V1's yaw at that fix, and the turn carries the measured flag
  (`counter_s` at or above 0.12 s). Otherwise 0. Weight: |difference of the two squared errors|, floored at 25 (deg/s)^2.
  Measured yaw and the flag are used for labels and weights on fit dates only.
- Features, all signed by the reference's direction where they have a sign (names in `y3lib.NAMES`):
  - **A0 (tier T0 plus V1's state), columns 0 to 31:** the reference's lateral acceleration and age; V1's yaw now, its lowest value
    since t_o and its change over 0.12 s; the held rate and its gap to V1; steering now, 0.12, 0.24, 0.48 and 1.0 s ago, at t_o, its
    lowest value since t_o and highest in the trailing 3 s; how long the wheel has been beyond 20 deg opposite (current run, total
    since t_o) and how long since it was last on the reference's side; speed now, at t_o and its change over 0.48 s; V1's sideslip
    angle, front and rear lateral force and rear longitudinal force, now and at t_o; front lateral force at t_o over static front
    load x V1's front grip; bank and grade.
  - **A1, columns 0 to 37:** A0 plus throttle now, 0.24, 0.48 and 1.0 s ago, at t_o and its mean since t_o. Throttle only; brake
    pressure and gear are not read (the brief says "A0 plus throttle").
  - **B, columns 0 to 47:** A1 plus the recorded steering 0.12, 0.24, 0.36, 0.48, 0.72 and 1.0 s ahead, its lowest and highest
    value, the time until it is back on the reference's side, and the share of fixes beyond 20 deg opposite, all over the next 1.0 s.
    Only the steering is read ahead.
  - Never read: gyro, accelerometers, lateral g, course, position, lap, turn type, the flag, swing, session, circuit, time within
    the window. Backward differences only; nothing is smoothed.
- **State machine, forward in time.** The hold starts at the first fix where the score has been above th_on for n_on consecutive
  candidate fixes; t_o is frozen there and the output is h with that t_o. Outputs before that fix are never changed.
- **Release.** The hold ends at the first fix that (a) is no longer a candidate (V1's yaw has come back to within 5 deg/s of the
  held rate, or the held rate is under 8 deg/s), or (b) scores under th_off, or (c) whose trailing reference instant is no longer
  the frozen one (a larger |yaw x speed| has occurred, or t_o is more than 3.0 s old). **Return:** from that fix the output is V1's
  simulated yaw again, without blending; V1's simulation runs unchanged underneath the whole time.
- **Operating point, chosen on fit dates only.** Scores for the fit frame are out of fold (5 folds by date). From the grid th_on in
  {0.5, 0.6, 0.7, 0.8, 0.9, 0.95, 0.98, 0.99, 0.995, 0.998, 0.999}, th_off in {th_on, th_on - 0.2}, n_on in {1, 3}: the point with
  the lowest all-turns figure (`merit.merit` on the fit frame) among those where the hold is applied in at most 1.25% of the fit
  frame's gripping turns and the gripping row is not above V1's by more than 0.1. Ties go to the higher th_on. If no point
  qualifies or none beats V1, the arm never fires. The final classifier is then trained on every candidate fix of the fit frame.
  Each rotation's rule is saved and hashed (`rules/814.sha256`) before its check frame is scored.

**Arms.** A0, A1, B as above. **C, the oracle:** physics's `d10_hold.py` rule A with the measured onsets of
`r4/m4-physics/onsets.pkl`: V1's yaw at the measured onset x onset speed / speed, from onset to the end of the opposite lock
(the later of the swing's peak and the run's last fix). Its second known answer, onset to the peak only, is reported as "Cpk".
**The prediction and the kill apply to A0; A1 is reported beside it with the same kill.** No arm is an unconditional candidate.

## Known answers first (step 1)

1. V1 re-simulated on the three check frames gives 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4 at one decimal, and each turn's
   squared error equals the saved `["check"].sse` to 1e-9 relative.
2. The oracle gives sliding 26.8, direction change 18.4, all 14.5 (C) and 29.5, 19.7, 15.1 (Cpk), each within 0.1 (physics's
   table was built from single-precision copies).
If either fails I stop and repair the reproduction only (simulation, indexing of onsets); the rule is not touched, and the report says so.

## Predictions (check dates of the three rotations together; V1 in brackets)

| | Sliding [40.4] | Direction change [24.7] | All [17.2] | Gentle, medium, near limit | Gripping [12.4] |
|---|---|---|---|---|---|
| Physics, for A0 (read A1 against it too) | 30 to 35 | 20 to 22.5 | 15.1 to 16.1 | within 0.1 of V1 | not above 12.6 |
| Mine, A0 | 36.0 to 38.5 | 23.0 to 24.0 | 16.4 to 16.9 | within 0.1 of V1 | 12.35 to 12.5 |
| Mine, A1 | within 0.5 of A0 | within 0.3 of A0 | within 0.2 of A0 | within 0.1 of V1 | 12.35 to 12.5 |
| Mine, B | 32.0 to 35.5 | 21.0 to 22.8 | 15.6 to 16.3 | within 0.1 of V1 | 12.35 to 12.5 |
| C (known answer) | 26.8 | 18.4 | 14.5 | | 12.4 |

- Mine, other numbers: A0 applies a hold in 0.8 to 1.7% of the 7,280 gripping turns; it hits 45 to 65% of the 136 turns with runs
  of 0.3 s or more and under 35% of the 252 shorter ones; its first held fix is 0.5 to 0.9 s after the measured onset (median).
  Runs of 0.3 s or more: 55.9 to 48-53 for A0.
- So I expect A0 to miss physics's range, with about even odds that it stays above 37.
- Validation (a prediction, not a bound): "with inputs up to throttle and brake, no candidate takes the sliding row under 30 or the
  row for runs of 0.3 s or more under 40."
- Physics's later note (not replacing the quoted prediction): 31 to 37.

## Kill (physics, with the sign-off's reading)

A0 is killed if sliding stays above 37, or gripping is above 12.6, or the rule fires in more than 2% of unflagged turns.
"Sliding and gripping are the figure's rows on the check dates of the three rotations together. 'Unflagged turns' are the 7,280
gripping turns; the rule 'fires' in a turn if the hold is applied at any fix of it." "Sliding between 35 and 37 misses the
prediction and does not fire the kill." The same test is reported for A1.

## Seeds

V1's saved fits of seed 814; learner seed 814; bootstrap seed 814 (2,000 resamples of the 27 dates). If A0 or A1 is not killed on
seed 814, that arm is repeated on V1's saved fits of seeds 815 and 816 (learner seeds 815 and 816; no fit of the bicycle model).

## Tables I will report

- T1: all seven rows, runs of 0.3 s or more (136 turns), runs of 0.12 to 0.3 s (252), direction changes with and without flagged
  turns, for V1, A0, A1, B, C, Cpk: figure, turns, dates, pooled value.
- T2: levels with 95% intervals and paired differences against V1 (bootstrap over dates); the gaps A1 minus A0 and B minus A1.
- T3: the gate for V1, A0, A1 (and B, C): four types, model minus formula in deg/s, direction changes with and without flagged turns.
- T4a: the rule's firing against the measured flag. Hit: a hold applied at a fix within 0.5 s of the measured longest run
  (from 0.5 s before its first fix to 0.5 s after its last). Miss: a flagged turn without one. False alarm: a gripping turn with a
  hold at any fix. Onset time error of hits: first fix of that hold minus the run's first fix, and minus physics's measured onset.
- T4b: the frozen flag applied to each arm's output yaw against the measured flag (hit: its longest run within 0.5 s of the
  measured run; false alarm on a gripping turn; error of the run's start).
- T5: what limits A0, A1 and B: the oracle's gain split into captured, lost in missed turns, lost before the first hold (late),
  lost after the last hold, held outside the oracle's segment, and the cost on gripping turns; rows with gripping turns put back
  to V1, with the oracle on the arm's hit turns only, and with the oracle started at the arm's first held fix.
- T6: operating points and the out-of-fold fit-date tables they were chosen from; firing by rotation.
- T7: A0 and A1 with V1's ratio and front grip changed by 10% (rule unchanged): rows, simulated |sideways speed| > forward speed
  split by gripping and sliding, and whether the sliding row moves by more than 3.
- T8: seeds 815 and 816 for an arm that is not killed.
- Values at bounds and agreement of the eight starts: not applicable, nothing is fitted to the bicycle model; I quote V1's.

## Code at freezing (sha256)

```
a3c0a21d3e54bc1502a93d2b291c6b2c7a064a44f4d263475a10fbba3f968987  y3lib.py
7d2fc651e9958c71344488f17d669c1942128cc459e5174b4d592c33bbc3da9d  y3score.py
6c33e25e6b5fd713849269c23cd7f2b3fca7416b61cd19249a7ad03834d5bcab  s01_sim.py
0780bc48e494a3ac735fe4309b17fd6db500db416a8e5adb88c2ff62869cf0ba  s03_rule.py
e273f8e17440124c9ab0c8536cc87d7237a691c9dc4286cc172ec02edb52030e  s04_score.py
097faf713a856bc0e4bc557742bfb498d96b3d77580d94e7f5ac77b887c6c386  s05_sens.py
d457e44bfaebf87250ffe163e68ca32ad6a96416c70f5f2f0a6a042af41d6022  debug_ids.txt
```
Fixes to these files after this point are listed in the report with their reason. No setting above is changed after a check-date
number has been seen.
