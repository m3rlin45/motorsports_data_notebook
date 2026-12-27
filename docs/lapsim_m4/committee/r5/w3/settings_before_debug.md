# W3 settings, written before any run of this experiment

Written 2026-12-26 07:47 UTC. At this point W3 has run nothing but `o00_orient.py` (circuit names and counts, the type of a turn, the keys
of Y3's saved files). Everything below was set from the round-5 memos and from Y3's frozen header, not from a run. The debug run
that follows (Y3's 200 turns of rotation 1's fit frame, which are check turns of rotations 2 and 3) is pass/fail plumbing only.

## Inherited from Y3, unchanged
Reference window 3.0 s; held rate at least 8 deg/s; candidate gap 5 deg/s; speed floor 8 m/s; the 48 features and the arms'
columns; label and weight (floor 25); learner settings; five folds by date; Y3's grid of (th_on, th_off, n_on), 44 points;
cap: hold applied in at most 1.25% of the fit frame's gripping turns; gripping row not above V1's by more than 0.1; objective:
lowest all-turns figure on the fit frame from out-of-fold scores; ties to the higher th_on; if nothing beats V1 the arm never fires.

## New for A0x and Bx (the shape of the hold)
Y3's grid crossed with:
- ramp width d_in in {0, 0.2, 0.4}: lower level = th_on - d_in. Weight on the hold = (score - lower level) / d_in between the
  levels, once the score has been above the lower level for n_on consecutive candidate fixes; held value = the trailing reference's.
- one piece: once the score is above th_on (and the n_on condition holds) the hold is latched at weight 1 with the reference frozen.
  It ends when the score has been under th_off for n_off consecutive fixes, n_off in {1, 3, 6}; or V1's yaw is back within
  `band` of the held rate, band in {5, 10} deg/s; or the held rate is under 8 deg/s; or the trailing reference is no longer the frozen one.
- exit blend: k_b in {0, 3, 5, 8} fixes (0, 0.12, 0.2, 0.32 s). At the j-th fix after the last held fix the output is
  (1 - j / (k_b + 1)) x held rate (still scaled by speed) + the rest x V1's yaw, as in physics's `e03_blend_causal_start.py`.
- 44 x 3 x 3 x 2 x 4 = 3,168 points. d_in = 0, n_off = 1, band = 5, k_b = 0 is Y3's machine exactly, so A0's own point is in the grid.
- "Hold applied" in a turn: the output differs from V1's at any fix (ramp and blend tail included). The cap and every count use
  this; the count of turns with a latched hold is reported beside it.
- Selection: Y3's objective and Y3's two constraints, nothing added. Ties: higher th_on, then smaller d_in, n_off, band, k_b.

## Cx
Y3's oracle C (measured onset to the end of the opposite lock) with the same blend, k_b = 5 (0.2 s).

## N0 (= A0n)
Y3's A0 procedure exactly (hard switch, Y3's release, Y3's grid and cap), with feature columns 30 (bank) and 31 (grade) removed.

## Circuit unseen (N0; and A0x, Bx for slate ruling 9)
For each rotation and each of the three circuits: the recogniser and its operating point (and the shape, for A0x and Bx) are built
on the rotation's fit frame without that circuit's turns, and applied to the rotation's check turns of that circuit only.
V1's own fit is not redone: it has seen every circuit.

## Truncation test
300 draws of (check turn, cut fix c) on seed 814, 100 per rotation, numpy seed 814, c uniform from fix 5 to the last but one.
Form 1: V1's arrays as given, everything cut at c (arm B: steering kept to c + 25): outputs up to c must be exactly equal.
Form 2: V1 re-simulated on the turn cut after fix c + 1 (the shipped effort is a centred difference of speed over one fix):
outputs up to c must agree within 1e-6 deg/s and the held state must not change.
