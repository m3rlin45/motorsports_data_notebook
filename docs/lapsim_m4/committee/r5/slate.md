# Round 5 slate (chair, 2026-12-26)

From `r5/m4-numerics.md`, `r5/m4-physics.md`, `r5/m4-validation.md`. Three experiments. The authors' own text governs each
experiment (sections named below); this file only assigns, merges and rules. `r4/experimenter-brief.md` applies with `r5/` paths.

## Where the committee stands after round 4

- **Milestones.** No member proposes to close one. With Y7's frozen reading applied as written (its slide control failed, so its
  sliding rows are void): 14, 12 and 10 are "not shown reachable" (best that stands: 14.5 oracle, 14.8 learner with flagged turns at
  V1's error). As measured, Y7's learner scores 10.8 (today's inputs), 10.5 (with pedals and gear), 9.5 (with rpm), and 13.4 with
  the circuit never seen (rpm tier).
- **Agreed.** Every physical term tried on the two-wheel model moved the gripping row by 0.2 at most (Y4, Y5, Y6). The only model
  arm with a paired gain and no kill is V1 with Y3's hold: all turns -1.07 (-1.52 to -0.66), 16.0 to 16.1 on three seeds.
- **Agreed.** The learner's gain on gripping turns needs the circuit to have been seen (-3.9 seen, -0.5 unseen); its gain on sliding
  turns mostly does not (75 to 80% kept), and probably comes from the driver's own correction in the steering.
- **No candidate is named this round** (all three).

## Chair's rulings

5. **Y7's void stands for Y7.** A reading frozen before a run is applied as written; Y7's sliding and run rows do not show any
   milestone reachable. They remain measured scores that any closing argument must survive (validation).
6. **For round 5, written before any round-5 number and disclosed as a rule made after seeing Y7:** a learner's flagged rows count,
   labelled "replay predictor, may read the driver's correction", only if all of these hold, for a hit and a miss alike: the
   truncation test passes with no change up to the cut; the placebo gains nothing; and numerics's kill in its E2 does not fire
   ("T0 removes more than 70% between onset and the unwinding fix. Then the box does not need the correction, the failed control is
   unexplained, and the void should stand"). Otherwise W1 reads on gripping rows only.
7. **Reading of a milestone (validation):** shown only if the upper end of the 95% interval of all turns is at or below it; a point
   value at or below it with an interval that reaches above reads "not clear".
8. **Closing rule, clarified (validation):** a plateau closes only for the windows it covers; uncovered windows enter at zero. On
   these dates the rule can therefore close nothing, and "unreachable" is not an available end state of this cycle.
9. **Every round-5 arm with a learned or fitted recognition part reports:** one run with the circuit unseen beside the main rows; a
   truncation test; holds in gripping turns by rotation as well as pooled; and for each void or kill clause whether it applies to a
   hit, a miss or both (validation).

## Experiments

| Id | Question | Governing text | Who | Workers |
|---|---|---|---|---:|
| W1 | The learner without the place, and where in the slide its gain sits | numerics E2 (all three steps, its prediction and kill); validation E1 (arms U0 and K0, the truncation test, its prediction and kill) | m4-y7 | 12 |
| W2 | The slide recogniser and hold as a closed-form rule, no learner, no place | numerics E1 (form, prediction, kill against A0 on three seeds); physics E2 arm R (its rule, prediction, kill); validation E2 arm R0 | new experimenter m4-w2 | 6 |
| W3 | The shape of the hold, and Y3's recogniser without the place | physics E1 (A0x, Bx, Cx; prediction, kill); physics E2 arm A0n and validation E2 arms N0 and N0 with the circuit unseen (predictions, kills) | m4-y3 | 6 |

Arms that are evidence only (owner's rulings pending): every learner arm (W1), every arm that reads ahead (Bx). W2's rules and
W3's A0x are conditional candidates (is a hold still the model; replay). Arm count goes in `r5/arms.md`.

## What round 6 will be (written now)

One named arm, frozen before it is scored on seeds 814 to 816, with the gate, the +-10% rows, the circuit-unseen row and the number
of arms run in the cycle beside it. Its form is the owner's choice between a model with a hold rule (about 16 today) and a model
with a learned correction (about 10.8 as measured, in replay, on circuits it has seen). The chair asks the owner at the end of round 5.
