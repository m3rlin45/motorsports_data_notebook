# Round 4 slate (chair, 2026-12-26)

Merged from `r4/m4-numerics.md`, `r4/m4-physics.md`, `r4/m4-validation.md`. Seven experiments, one experimenter each, run in parallel.
Common rules: `r4/experimenter-brief.md`. Each experimenter freezes a header (prediction, kill, named candidate arm) before any scored run.

## Where the committee stands

- **Agreed.** Sliding turns decide the milestones. With them left at 40, gripping at its floor still gives 13.3 for all turns.
  10% needs gripping near 9 with sliding near 16; all three members expect it is out of reach; none has shown it.
- **Agreed, and settled without a slot.** No fixed rear grip follows the slides. V1's values with rear grip 1.6: nothing changes;
  1.45 or 1.4: false slides and spins first (two independent sweeps, no refit). V3, with rear grip fitted to 1.43 to 1.48, scores
  sliding 40.3. The chair's guess in the brief (rear grip 2.0 is what stops V1 following) is not supported.
- **Disputed: what starts a slide.** Numerics: driven-wheel slip (over 5% in the second before 87% of long runs, base 10%).
  Physics: wheelspin before about one long slide in five (8% slip before onset, 23% against a same-place base of 5%); most are the
  limit exceeded at part throttle with 4% more speed, held by the driver. Validation: open; test whether onset is in the inputs.
- **Disputed: how a model can follow one.** Numerics: drive the rear's loss of side force from measured wheel slip (sliding to 28 to 33).
  Physics: integrating through a saturated rear either never slides or spins; carry the limit turn rate through a recognised slide
  instead (oracle timing: sliding 26.8, all 14.5; with a real rule sliding 30 to 35).
- **Floor on gripping turns.** Three pilots: 5.5 to 6 (numerics, same day, same corner), 8.3 to 10.4 (physics, upper estimates),
  7.3 to 8.5 extrapolated (validation). Not yet a floor.

## Experiments

| Id | Question | Source | Workers |
|---|---|---|---:|
| Y1 | Floor: what part of the yaw rate does not repeat between passes with the same inputs, by type | validation 3, physics 6, numerics 3 | 4 |
| Y2 | Is the onset of a slide in the inputs, and in which tier of inputs | validation H2, numerics H1 step 1, physics H4 | 4 |
| Y3 | Held-limit rule: carry the limit turn rate through a recognised slide | physics H1 | 4 |
| Y4 | Rear side force reduced by measured driven-wheel slip | numerics H1 step 2 | 6 |
| Y5 | Gripping turns under power and braking: who carries the force, and a rear stiffness that falls with it | numerics H3, physics H3 | 6 |
| Y6 | Lateral g as a second residual to place the rear axle | numerics H2 | 4 |
| Y7 | Achievable: what a learner on causal inputs removes from V1's error, by tier of inputs | numerics 3 | 4 |

Input tiers, the same in Y2 and Y7: T0 steering, speed, bank, grade (what #814 allows today). T1 adds throttle, brake pressure
and gear (driver commands). T2 adds engine rpm (with gear and speed: driven-wheel slip, a response of the car).

## Chair's rulings

1. A learner or a loose-twin estimate can show a milestone reachable, never unreachable (validation 3). Numerics's readings that
   close a milestone from Y7 alone are not adopted; a milestone is closed only by Y1's plateau rule.
2. Validation's rules for slide experiments (its section 4, items 1 to 8) and its leak list apply to every model arm.
3. **Candidate arms.** Y5 arm B (no new input, two-wheel equations throughout) is the only unconditional candidate arm of this round.
   Conditional on an owner's ruling, and run as evidence until then: Y3 arm A0 (is a held-limit rule still the model), Y3 arm A1 and
   Y5 arm A (tier T1 inputs), Y4 (tier T2 inputs), Y3 arm B (reading the steering ahead). Arms run this round are counted in
   `r4/arms.md` (validation's rule 8).
4. Not run this round: the place map (physics H2; position is on the leak list, owner's question), left-right load transfer
   (numerics H4), a rear-grip sweep of V3 (validation H1; answered above).

## What the results decide (written before any run)

- **A milestone is closed only by Y1's plateau rule.** 10% closes if the gripping plateau is at or above 10 (then even slides timed
  to 0.08 s give 10.2 or more). 12% closes if it is at or above 11.5. Y1 gives no floor for long slides, so nothing else closes one.
- **Round 5 goes to the slides** if Y3 arm A0 or A1 takes sliding below 35 without its kill, or Y4 takes it below 36 without false
  slides: combine the surviving slide arm with Y5's surviving gripping arm into one candidate and fit it on seeds 814 to 816.
- **Round 5 goes to onset** if Y2's recall is under 50% in T1 and Y3's causal arms miss: the only open routes are then T2 (if Y2
  shows it carries onset) or the look-ahead arm, both owner's rulings.
- **Round 5 goes to gripping turns only** if every slide arm is killed: the cycle can then reach at most what the grid gives with
  sliding at 40 (13.3 with gripping at 6).
- **How the cycle can end.** "Target met": a named arm at or below 10 under the rules. "Unreachable": Y1's plateau closes it.
  "Not reached, and not shown reachable": no arm and no oracle within the rules reaches it and Y1 leaves it open. These three are
  reported as different outcomes.

## For the owner (asked once, at the end of the round, with the evidence)

Inputs under #814 (T1; T2). Reading the steering ahead of time. Corrections learned by place. Whether a held-limit rule is still
the model #1137 asks for. Extremes inside measured slides. Replay figure or open-loop simulator. What to do if 12 or 10 is below
the floor.

## Amendments after the authors' wording sign-off (`r4/kill-sign-*.md`; these override the text above)

- **Rear grip (physics).** "No rear grip value tried follows the slides (physics: 1.6, 1.4, 1.25, 1.15, 1.05 with V1's other values,
  front not refitted)."
- **Floor pilots.** Numerics 5.5 to 6 (same day, same corner). Physics "10.0 to 11.1 across dates, 8.3 to 9.5 on the same day
  (upper estimates)". Validation "7.3 to 8.5 extrapolated, 10.6 to 11.8 at the closest match".
- **Validation's prediction (not a bound):** "with inputs up to throttle and brake, no candidate takes the sliding row under 30 or
  the row for runs of 0.3 s or more under 40."
- **Ruling 1, replaced (validation):** "A learner or an uncorrected loose-twin estimate sits above the true floor and can never show
  a milestone unreachable (validation 3). Reachable within the rules is shown only by an actual predictor on allowed inputs at or
  below the milestone on check dates; the partner's yaw as a predictor counts as 'reachable by a corner-aware predictor', and only
  with partners from the rotation's fit dates."
- **Closing rule, replaced (validation's clarification, adopted by the chair):** "A milestone is closed only by Y1's plateau rule: the
  plateaus are put in the grid and every row without a plateau enters at zero error. 10% closes if the gripping plateau is at or
  above 10.7 (all turns are then 10.07 with every flagged turn at zero error). 12% is not closed by the gripping plateau alone (that
  would take 12.8, above V1's 12.4); it closes only if the flagged rows have plateaus of their own. Y1 gives no floor for long
  slides, so nothing else closes one."
- **"Target met"** includes validation's rule 8: a named arm, seeds 814 to 816, the number of arms run in the cycle beside it.
- Not tested this round, recorded at their authors' request: numerics's "The rear-grip wall under braking moves below 1.3" (Y5 arm A).

