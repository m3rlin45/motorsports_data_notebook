# Final reading after round 5: m4-physics (read: W1 to W3 summaries, W1 3.5 and 3.6, W3 limits, r5/slate.md; nothing run)

## 1. Milestones (all turns, ruling 7's reading; by ruling 8 none can be closed)
- **14: not shown reachable** under ruling 6 as frozen. Best that stands: A0x 15.5 (14.0 to 16.9); the learner with flagged turns
  at V1's error 15.3 (T0), 16.0 (P0). Evidence only: Bx 14.1 (upper end 15.3), oracle with blend 14.1 (15.2). With the
  exception I recommend in section 2: **reachable**, by P0 (12.2 [11.3, 13.1]), as a replay predictor on circuits it has seen.
- **12: not shown reachable**, either way. On today's inputs only Y7's T0 is under it (10.8 [10.1, 11.5]); ruling 5 keeps its void.
- **10: not shown reachable.** No arm on today's inputs has a point value at 10.
- Without the place nothing is shown: the learner is worse than V1 on gripping turns (+3.4, +4.0; all turns as measured +0.8
  [-1.6, +3.4]), and the hold with the circuit unseen is worse than V1 pooled (N0 18.3; A0x +2.2), through Fuji alone.
- My predictions: E1 hit, through the exit blend only (soft entry never chosen for A0). E2: my rule never fires; both its kills
  fired ("a rule is enough", "the place is not doing the work"). I withdraw my judgement that a hold could end near 13.5 to 14.

## 2. W1's decision: do V1's own outputs count in the truncation test
Recommendation: no. Except them, apply the same reading to every arm, and disclose it as a ruling made after the number.
- No column of the learner reads past the cut (0 of 402 cuts in the 92 other T0 columns, pedals, gear and rpm). Both failures are
  V1's simulation: the centred difference of speed, which the experimenter brief's amendment says "stays", and the integration
  grid laid over the window's length.
- The hold arms carry the same dependence. W3 reports it as form 3, "not a criterion" (A0x's output moves in 175 of 300 cuts;
  7 of 857 hold decisions change), and passes A0x on forms 1 and 2, which set both effects aside. One rule for both forms.
- Size: V1's yaw at the cut moves by 0.025 deg/s at the median, 0.27 at most. That cannot carry a sliding gain of 16.
- Against: ruling 5 applied a frozen reading as written; and the trees turn thousandths of a deg/s into steps of up to 1.86 deg/s.
- What it changes: only P0 at 14. Nothing for 12 or 10, for U0, K0 or PU, or for the owner's choice.

## 3. What I would freeze for round 6
- **Model with a hold: A0x**, as the fit dates chose it in 9 of 9 fits (Y3's A0 recogniser, no ramp, no latch, 0.32 s blend back
  to V1), without widening the blend grid. 15.5 / 15.3 / 15.6; -1.64 (-2.34 to -0.98) against V1; gate met, no extreme, no cliff.
  Name it for what it is: V1 with a learned recogniser and a hold. No closed-form rule keeps the gain (W2), the recogniser
  loses half without bank and grade, and at an unseen circuit it is worse than V1. It reaches no milestone.
- **Model with a learned correction: Y7's T0**, as Y7 defined it and W1 reproduced it exactly, on three learner seeds, U0 beside it.
  Its flagged rows count only if the chair puts them under ruling 6 in a new frozen header; today P0 is the only learner arm
  whose flagged rows can. Not P0 all the same: it costs 1.4 (12.2 against 10.8) and buys no reach (PU: gripping +2.2 unseen).
  From my seat it is not a model of the car: 7.1 of its gripping figure is the corner itself (K0 minus T0), and in a slide its
  gain sits after the driver starts to unwind (46.5% removed before the unwinding fix, 85.8% after).

## 4. The sentence for the owner
No physical term tried in this cycle moved a row of the two-wheel model by more than 0.2: every larger gain comes from recognising,
on circuits already driven, what the driver did (the opposite lock) or where the car is, so both forms are replay figures for known
circuits (15.5 with a hold, 10.8 as measured with a learned correction), neither keeps its gain at a circuit it has not seen (the
learner is worse than V1 on gripping turns, the hold fails at one circuit of three), and 10% is not shown reachable in either.
