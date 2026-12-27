# Final reading after round 5: m4-numerics
Read: the summaries of W1, W2 and W3, W1's truncation section (3.5) and the round-5 slate. No new check was run.

## 1. Milestones (ruling 7: shown only if the upper end of the 95% interval is at or below the line)
| Milestone | Ruling | Best figure that counts | Measured but not counted |
|---|---|---|---|
| 14 | **Not shown reachable** | A0x 15.5 (14.0 to 16.9); oracle Cx 14.1 (to 15.2); learner T0 with flagged turns at V1's error 15.3 (to 17.4) | P0 12.2 (11.3 to 13.1), circuit seen; Bx 14.1 (to 15.3), reads ahead |
| 12 | **Not shown reachable** | the same | Y7 T0 10.8 (10.1 to 11.5), void under ruling 5 |
| 10 | **Not shown reachable** | the same | Y7 T2 9.5 (9.0 to 10.1), void, and it needs rpm |
- None is closed (ruling 8: none can be on these dates). Without the place nothing is below V1: learner 17.9 and 18.2 as measured, hold 18.3 to 19.4.

## 2. The decision W1 leaves: do V1's own outputs count in the truncation test?
- **Recommendation: yes, they count, so the condition is not met and W1 reads on gripping rows only.**
- **Why.** Ruling 6 was written before the numbers: "passes with no change up to the cut". The learner reads V1's outputs as features, and its own
  correction before the cut moved by more than 0.1 deg/s in 30 to 50 of 402 cuts (largest 1.86). That is a change up to the cut.
- **What it is not.** It is not a leak of measured motion: no input column reads past the cut. The cause is two properties of V1's replay (the effort
  is a centred difference of speed; the time grid depends on the window's end). V1's yaw moves by 0.025 deg/s at the median; the trees amplify it.
- **What the decision changes.** One cell: with the outputs set aside, P0 (12.2, upper end 13.1) would show 14 as a "replay predictor" on circuits it
  has seen. Nothing changes for 12 or 10, or in W1's main finding.
- **Disclosure.** Counting them keeps 14 where my round-4 forecast put it. My E2 kill did not fire: the gain in a slide does sit after the driver
  starts to unwind (46.5% removed before, 85.8% after), so on the substance I have no case for the void.
- **For any later run:** build V1's features with a backward difference and a grid fixed at the window's start, then repeat the test. Do not waive it.

## 3. What I would freeze for round 6
- **Model with a hold: A0x** (V1, Y3's recogniser A0, exit blended over 0.32 s as the fit dates chose in 9 of 9 fits).
  - All turns 15.5 / 15.3 / 15.6 on three seeds; against V1 -1.64 (-2.34 to -0.98); gripping +0.02; gate met, no extreme, truncation passed.
  - Freeze it with three labels. Its recogniser is a learner (W2: no closed-form rule keeps the gain; my own rule RN was killed at -0.53).
    It needs bank and grade (half the gain goes without them). On an unseen circuit it is worse than V1 (+2.2; it fails at Fuji).
  - Its three seeds are already scored, so round 6 can confirm the frozen arm and add the slate's rows. It cannot be a fresh test.
- **Model with a learned correction: none.**
  - As counted it is no better than the hold: 15.3 (T0, flagged turns at V1's error) against A0x's 15.5.
  - What counts is its gripping gain (-3.1), and that is a memory of the corner: with the corner never seen it is worse than V1 by 4.0 on gripping turns.
  - Its flagged rows are void or uncounted, it has one seed, and #814's physics checks were never run on it.
  - If the owner still chooses this form, the arm is Y7's T0 as run (today's inputs, two rounds of controls), labelled "replay, circuits it has seen".
- **My round-5 predictions:** E1 killed (sliding -0.53 against -5.0 to -8.0). E2: (1) held on the point value, (2) missed (gripping +3.4), (3) held.

## 4. The one sentence for the owner
Every gain this cycle found comes from a predictor that has seen the same corners and reads the driver's own correction in the steering, not from a
better model of the car: on a circuit or corner it has not seen each such arm is worse than V1, so the choice is how much replay on known circuits
to accept (about 15.5 with a hold, 10.8 as measured with a learned correction), and 10% is not shown reachable in either form.
