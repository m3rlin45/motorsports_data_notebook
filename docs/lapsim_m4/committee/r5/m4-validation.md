# Round 5 memo: m4-validation

## Summary (15 lines)

1. All seven reports read, Y7 included (I saw its raw score table before its report arrived; the report says the same).
2. **Rulings, all turns: 14, 12 and 10 are each "not shown reachable". None is closed.** Rule used: a reading frozen before a run
   is applied as written. Y7's header voids its sliding rows because its control 4 failed; what is left is 15.3 / 15.1 / 14.8.
3. **The other reading, which is the chair's call:** by ruling 1 alone Y7's T0 learner (10.8 [10.1, 11.5], today's inputs) shows 14
   and 12 reachable, in replay, by a predictor that can know the place. With the circuit unseen (T2 inputs only) it is 13.4 [12.2, 14.5].
4. A voided row cannot show a milestone reachable, but it is still a measured score that a closing argument must survive. None
   survives it for 14 or 12, and the timing grid overcharges delay (`delay_grid.txt`). 10 on today's inputs stays open.
5. The closing rule cannot close anything on these dates if my clarification is adopted (twins cover 10% of gripping windows at the
   tightest rung that holds; uncovered windows enter at zero). "Unreachable" is then not an available end state of this cycle.
6. **My predictions.** H2's recall ranges missed high (8.1 and 11.1 against 15 to 30 and 30 to 50); its kill did not fire. "No
   candidate takes sliding under 30" holds for A0 and A1; Y7's voided row (T0: 20.9) says it is not a limit of the inputs. H3: undecided.
7. **Experiment 1:** the T0 learner with the circuit unseen and with the corner unseen. It tests 14 on today's inputs and prices the
   owner's place question; its flagged rows count only if the chair lifts control 4. **Experiment 2:** A0 under my rule 6.
8. **Candidate: do not name one now.** No arm is at a milestone (best 15.9 to 16.1) and A0 has not passed rule 6. Round 6: one frozen
   arm on three seeds, nothing else.

Scripts and outputs of my own checks are in `r5/m4-validation/` (saved V1 output and Y1's saved pair table only; nothing fitted,
nothing simulated, development dates only).

## 1. What I checked myself

- **`delay_grid.py`, `segment_grid.py`** (V1's saved per-fix output, Y2's onsets; reproduces 17.16 / 11.40 / 11.23 / 12.88 / 24.71 /
  12.37 / 40.39). Arithmetic with the measured yaw as an oracle: neither a reachable reading nor a floor.
  - V1's squared error in flagged turns: 12% before onset, 17% from onset to the opposite lock, 54% in the lock, 19% after it.
  - A flagged turn that keeps V1's error up to a recognition fix and has none after it, at V1's gripping level: all turns 12.5
    (recognised at onset), 12.8 (0.32 s later), 13.5 (when the opposite lock starts). Not knowing a slide in advance costs 0.3 to 1.0.
  - No error only between recognition and the end of the opposite lock, V1 elsewhere: 13.8, 14.0, 14.7 (sliding 22.3, 24.1, 28.3).
    Y3's oracle C is 14.5 (26.8) on that segment. Carried 0.48 s past the end of the lock: 13.0, 13.2, 13.9.
  - At gripping 9.0 and the lock start the second table gives 10.7 with sliding 20.6. Y7's T0 scored 10.8 with 9.3 and 20.9 (its
    sliding row is void for showing reachable; as a measured score it matches the arithmetic).
- **`intercept_pilot.py`** (Y1's pair table, an extrapolation to zero mismatch inside each reference window). It fails its known
  answer: V1 in both passes gives 1.5 to 3.2 where zero is the truth, and -3.6 to +5.5 by type. Its 8.7 to 9.3 in grid units is not
  a floor, and I ask no slot for it.

## 2. Rulings on the milestones (all turns)

**Rule.** A reading frozen before a run is applied as written, in either direction. I held my own kill K4 to that in round 3.
Y7's frozen header: "A fail voids the sliding row and both run rows of every tier." Control 4 failed (44.7% against 50%).

**What a voided row may still do.** It cannot show a milestone reachable. It remains a score measured on check dates: a closing
argument has to survive it, and it may size what is left. Every use below is marked.

| Milestone | Ruling | What stands under the rule | The other reading (ruling 1 without the void) |
|---|---|---|---|
| 14 | not shown reachable | Y7 with flagged turns at V1's error: 15.3 [13.3, 17.4] (T0), 15.1, 14.8 [12.8, 17.0] (T2). Best arm: A1 15.9, 16.0, 16.0; A0 16.1. Oracle C 14.5 | reachable: Y7 T0, 10.8 [10.1, 11.5] |
| 12 | not shown reachable | the same | reachable: Y7 T0, 10.8 [10.1, 11.5]; not with the circuit unseen (13.4 [12.2, 14.5], T2 inputs) |
| 10 | not shown reachable | the same | still not shown on today's inputs (T0 interval excludes 10; T1 10.5 [9.8, 11.1]). T2: 9.5 [9.0, 10.1], not clear of 10, and it needs the owner's ruling on rpm |

- **None is closed.** Y1 found no plateau, and the closing rule stands.
- **Labels that go with Y7's scores under either reading.** The learner reads the driver's correction, so it serves the replay
  figure only (Y7's own reading of control 4). It can know the place: with the circuit unseen T2's gripping gain keeps 12% and its
  sliding gain 75%. Whether that is within the rules is the owner's place question (my rule 6 allows bank and grade as supplied;
  it did not foresee a tree using their history as a corner's signature). Only T2 was run with the circuit unseen.
- **On the void (a post-data argument, labelled as one; I do not rule on it).** The control asks whether the box can build a slide
  from its causes. It cannot, and it follows measured slides anyway, from the steering. That bears on a simulator. It does not make
  the check-date scores wrong: the placebo passed (-0.12) and the features are causal by construction (checked on 20 debugging
  windows only). If the chair lifts the void, 14 and 12 become "reachable (Y7 T0)" with the labels above.
- **Which pre-written branch fires.** "Round 5 goes to the slides" fires on the letter through A1 on seed 814 (34.6); on seeds 815
  and 816 it is 35.3 and 35.1, and Y5 left no gripping arm to combine. "Goes to onset" has its first half (recall 11.1) and, for
  A0, its second. I read both as on the line. Neither foresaw a learner scoring 20.9 on the sliding row with today's inputs (voided row).

**Closing proposal asked for in the brief (Y2's delay, Y1's bracket, numerics's timing grid): it does not hold.**
1. For 14 and 12 any closing argument must say why a measured 10.8 on check dates (Y7 T0, voided rows included) is wrong. A failed
   control 4 does not say it is wrong, and I have no other reason.
2. The timing grid shifts the whole slide in time. A model that is blind for a while and right afterwards loses far less: at V1's
   gripping level the sliding row is 15.2 for 0.32 s of blindness, against 31 in the grid's 0.30 s column.
3. For 10 on today's inputs the argument would read: gripping cannot go under 9.2 and a slide is not known before the opposite
   lock, so all turns are about 10.0 or more (`delay_grid.txt`). Both legs are assumptions. A recognition time comes from
   learners, which never show unreachable. The gripping leg has no measurement: Y1 failed its own test, my pilot fails its known answer, and Y7's actual
   predictors are at 9.3 (T0) and 8.5 (T2), so the floor is at or under those.
4. The measurement that would settle it is a gripping floor for steering and speed with a passing known answer, at or above 9.2
   on the whole row. These 27 dates cannot give it (122 pairs at the 7% rung).

**A gap in the closing rule (Y1's nonblocker): a clarification for the chair to adopt or reject.** The rule is now the chair's
text, and it does not say how a floor measured on part of a row converts. My reading: a plateau closes only for the windows it
covers; uncovered windows enter at zero, like rows without a plateau; grid units are an estimate. If that is adopted, 10.5% of
gripping windows at the tightest rung that holds cannot close a milestone on these dates, whatever the plateau.

## 3. My round-4 predictions

- **H2 (onset only partly in the inputs).** Recall predicted 15 to 30% (T0) and 30 to 50% (T1); found 8.1 and 11.1. Kill (70%) not
  fired. Reading by rival: low in every tier, so grip state. What I inferred from it was wrong as a limit: Y7's T0 takes sliding to
  20.9 and long runs to 27.3 after the slide has begun (voided rows: a measured score, not a reachable reading). The prediction for
  candidates held (A0 35.9 and 47.8; A1 34.6 and 46.6). As sizing only: 15 points lie between the hold and that score.
- **H3 (gripping floor).** Undecided: no plateau. Its claim that gentle and medium have little room is wrong for a predictor that
  knows the place (both -2.3 in T0) and right with the circuit unseen (+2.0 and +0.1, T2 inputs).
- **H1 (rear grip alone is not the lever).** In line with Y4 and Y6 (a free rear spins at front grip +10% in 9 of 9 fits).

## 4. Experiments for round 5

**E1. Today's inputs without the place (one experimenter; Y7's code and saved features).**
- Mechanism under test: the learner's gripping gain is memory of corners; its sliding gain is the driver's correction and travels.
- Arms, T0 features, Y7's procedure: U0, circuit never seen; K0, corner never seen (each circuit's places dealt into three groups
  by position, used only to form the groups; for each group, fit on the fit dates without that group's places and score the check
  dates at those places). First a truncation test on check dates, all three tiers: features recomputed on inputs cut at 300 random
  fixes, V1 re-simulated on the cut inputs, must not change up to the cut. Y3 ran one on 360 cuts; Y2 found a look-ahead through
  missing values; Y7 checked 20 debugging windows at one cut each with V1's outputs held as given.
- **This depends on the chair's call on the void.** A header in which the flagged rows count on the truncation test and a placebo
  alone is my post-data argument written into a new header. If the chair keeps control 4, the same learner fails it again, E1's
  flagged rows are void too, and E1 reads on the gripping rows only (what the place buys there).
- Reading fixed in the header: a milestone is shown only if the upper end of the 95% interval of all turns is at or below it. A
  point value at or below it with an interval that reaches above reads "not clear".
- Prediction, paired against V1 on check dates:

| Arm | All | Gripping | Sliding | Runs 0.3 s or more |
|---|---|---|---|---|
| U0, circuit unseen | -3.3 (-5.2 to -1.6) | -0.2 (-1.3 to +0.9) | -16.5 (-20 to -13) | -25 (-31 to -19) |
| K0, corner unseen | -4.6 (-6.2 to -3.0) | -0.8 (-1.6 to 0.0) | -18 (-21 to -15) | -27 (-32 to -22) |

  So I predict U0 at about 13.9 and K0 at about 12.6, with intervals reaching about 15.6 and 14.2: 14 "not clear" in both, 12 not shown.
- Kill of the mechanism: K0's gripping difference is stronger than -1.5, or its sliding difference weaker than -12.
- Tests: 14 on today's inputs with the place unknown. Measures: what the owner's place ruling buys (T0 as run minus K0, row by row).
- Cost: about 20 learner fits, four at a time, 1.5 to 2 hours; no fit of the two-wheel model.

**E2. A0 under my rule 6 (one experimenter; Y3's code and saved simulations, no fit of the two-wheel model, under an hour).**
- Why: A0's recogniser reads bank, grade and speed, which can mark a corner, and no run with the circuit unseen exists.
- Arms, seeds 814 to 816: N0, A0 without bank and grade; N0 with the circuit unseen; R0, a closed-form rule (the flag's own test
  with V1's held rate in place of the gyro, one length fitted on fit dates, no learner).
- Prediction, paired against V1 on seed 814 (A0 as run: all -1.07, sliding -4.53, gripping +0.02):

| Arm | All | Gripping | Sliding | Hold in gripping turns |
|---|---|---|---|---|
| N0 | -1.0 (-1.4 to -0.6) | 0.0 (-0.05 to +0.05) | -4.2 (-5.5 to -3.0) | 1.0 to 1.5% |
| N0, circuit unseen | -0.7 (-1.1 to -0.3) | 0.0 to +0.1 | -3.0 (-4.5 to -1.5) | up to 3% |
| R0 | -0.6 (-1.0 to -0.2) | 0.0 to +0.15 | -2.5 (-4.0 to -1.0) | 1.9 to 2.4% |

- Kill of "A0 recognises the opposite lock, not the place": with the circuit unseen the sliding difference is weaker than -2.3
  (half of A0's), or the hold is in more than 2% of gripping turns pooled on any seed.
- If physics or numerics run a new slide arm this round, drop E2 and make its tables required for that arm instead.

**Rules I would add for every round-5 arm with a learned part.** One run with the circuit unseen beside the main rows. A truncation
test. Holds in gripping turns by rotation, not only pooled (A0 on rotation 2: 1.84, 2.49, 2.11% by seed, against 2%; the kill was
written pooled, at most 1.46%, and I do not re-read it). Each void or kill clause says whether it applies to a hit, a miss or both.

**For round 6.** One named arm frozen before the round, on seeds 814 to 816, with the number of arms run in the cycle beside it,
and its circuit-unseen row. No new mechanism. The held-out read, if the owner authorises it, belongs there and only there.

## 5. The candidate

- **Do not name one now.** No arm is at a milestone. "Target met" needs a named arm on three seeds with the arm count beside it
  (round 4: nine model or rule arms scored, and Y7's three tiers).
- **A0 is the arm I would carry** (V1 plus the hold; no new input): all -1.07 (-1.52 to -0.66), 16.0 to 16.1 on three seeds, gate
  met, no extremes, no cliff, kill not fired. That is five paired standard errors; the best of ten null arms gives 0.3.
- **What stands between A0 and a name:** rule 6 (E2); and its thresholds and the 1.25% cap were set after a debugging run on 200
  turns that are check turns of rotations 2 and 3, and its constants came from figures on all 27 dates, so the gain is somewhat
  flattered. Beside those, as sizing only: Y7's voided sliding row is -19.5 against the hold's -4.5 on the same inputs.
- **Not A1.** It needs the T1 ruling for -0.22, -0.01 and -0.16 on the three seeds.
- **Y3's question on window ends.** A window's start is clean: it is where steering passes 10 deg above 12 m/s, both inputs. Its
  end is knowledge of the next second and is not an input; A0 and A1 read lags only, so only B is touched, and B already reads ahead.
- **Depends on the owner:** whether a hold that replaces the equations' output is still the model; whether the recogniser may be a
  learner; whether the figure is for replay only (the hold fires on the driver's recorded correction).

## 6. For the owner: what each ruling buys on all turns

| Ruling | Buys | Evidence |
|---|---|---|
| T1 inputs (throttle, brake, gear) | 0 to 0.2; 0.35 if Y7's void is lifted | A1 minus A0 -0.22, -0.01, -0.16 by seed; Y5 A +0.03; Y1's floor -0.10; Y7 T1 minus T0 -0.16 with flagged turns at V1's error, -0.35 (-0.46 to -0.24) with its voided rows |
| T2 input (rpm) | about 0.3; 0.9 and the only reading near 10 if the void is lifted | Y7 T2 minus T1 -0.29 with flagged turns at V1's error, -0.92 (-1.25 to -0.59) with its voided rows; nothing as a model term (Y4 +0.14); nothing before onset (Y2) |
| Reading the steering 1 s ahead | 0.9 on the hold rule | B minus A1 -0.88 (-1.24 to -0.52). Replay only. As sizing: Y7's voided T0 row is at sliding 20.9 without it, against B's 30.3 |
| A recogniser that is a learner | 1.1 today | all of A0's gain; no closed-form rule has been scored (E2's R0) |
| A correction that is a learner | 1.9; up to 6.3 if the void is lifted | Y7 T0 -1.92 (-2.32 to -1.44) with flagged turns at V1's error; -6.34 (-7.95 to -4.80) with its voided rows |
| Corrections learned by place | most of the gripping gain | T2 inputs, circuit seen against unseen: gripping -3.9 against -0.5 (-1.6 to +0.7), which control 4 does not touch; all turns +3.86 (+2.97 to +4.74) with the voided rows |
| Extremes inside slides | nothing | hold arms and the learner leave the simulated state alone (0 extremes); every arm that let the rear go was killed |
| Judging gripping and sliding rows separately | no number moves | model arms: gripping 12.2 to 12.4, sliding 34.6 to 36.0 for the hold. Y7's gripping row, which the void does not touch: 9.3 where the place is known, 11.9 where it is not. It changes only what is called met |

## 7. Nonblockers

- Y7's rpm reference uses the fit dates of the held-out circuit in its circuit-unseen arm (its own limits section).
- The slate's "below 35" was written for one seed and is inside the row's interval (about 4 either way).

## Files (`r5/m4-validation/`)

`delay_grid.py`, `delay_grid.txt`; `segment_grid.py`, `segment_grid.txt`; `intercept_pilot.py`, `intercept_pilot.txt`;
`peek_pairs.py` (structure of Y1's pair table only).
