# Round 5 memo: m4-physics (vehicle dynamics and tires)

## Summary

1. Y7's report arrived while I was writing; I read it in full and it changes my rulings.
   **14: reachable. 12: reachable** (both if Y7's sliding rows stand). **10: not shown reachable.** None is closed (Y1: no plateau).
2. The arm is Y7's learner on today's inputs: 10.8 [10.1, 11.5]. It knows the circuits and reads the driver's correction.
   Its frozen header voids the sliding rows (control 4 failed). If the void stands: 15.3, and 14 and 12 are not shown reachable.
   That is the chair's call; I would let the rows stand as scores of a replay predictor.
3. 10: on today's inputs the interval stops at 10.1. With rpm it is 9.5 [9.0, 10.1]: an owner's ruling, and not clear of 10.
4. No two-wheel arm reaches 14: A0 16.1, B 15.0 (reads ahead), gyro-timed oracle 14.5. I propose no closing argument.
5. Physics reading: the slide gain comes from the driver's unwinding and opposite lock and survives an unseen circuit (75 to 80%).
   The gripping gain does not (-0.5 [-1.6, +0.7] unseen against -3.9).
6. My record: H1's size missed (35.9 against 30 to 35), H3's kill fired, and my gripping bounds (11.5 to 11.9) were not floors.
7. Experiments: (1) soft entry and blended exit for the hold, on Y3's recognisers; (2) the recogniser as a rule, no learner, no place.
8. Candidate: do not freeze one now. Two forms, chosen by one owner's ruling: V1 with a held-limit rule (16.1, reaches no
   milestone) or V1 with a learned correction (10.8, reaches 14 and 12, not a model).
9. Owner, all turns: learned correction -6.3; knowing the circuit about -3.9 of T2's -7.6; pedals and gear -0.35; rpm -0.9;
   reading ahead -0.9 on the hold rule; extremes inside slides nothing.

## 1. Rulings on the milestones (all turns)

| Milestone | Ruling | Arm | Qualifications |
|---|---|---|---|
| 14 | Reachable, if Y7's sliding rows stand | Y7 T0 (steering, speed, bank, grade): 10.8 [10.1, 11.5] | Corner-aware; a learner, not a model. If the void stands: not shown reachable (T0 15.3, T1 15.1, T2 14.8) |
| 12 | Reachable, if Y7's sliding rows stand | The same arm; its interval ends at 11.5 | The same, and it needs the circuit: unseen, T2 gives 13.4 [12.2, 14.5]. If the void stands: not shown reachable |
| 10 | Not shown reachable | Y7 T0 10.8, T1 10.5 [9.8, 11.1], T2 9.5 [9.0, 10.1] | T2 needs the owner's ruling on rpm and is not clear of 10 |

- Closed: none. The slate's amended rule needs a gripping plateau at or above 10.7 for 10 and plateaus in the flagged rows for 12.
  Y1 found no plateau in any row and no twins for long runs.
- "Reachable" is in the sense of the slate's amended ruling 1: an actual predictor on allowed inputs at or below the milestone on
  check dates. Y7's header words it "by a predictor that may recognise the corner from the input histories".
- **Control 4.** The frozen sentence (`r4/y7/header_frozen.md`): "A fail voids the sliding row and both run rows of every tier
  (numerics: 'If the box cannot follow a slide that the inputs do determine, its sliding row is void')." The box recovered 44.7%
  (mark 50%). As frozen the void has no condition: it is not limited to the case of a miss.
  - If the void stands, flagged turns stay at V1's error: T0 15.3 [13.3, 17.4], T1 15.1, T2 14.8 [12.8, 17.0]. Then 14 and 12
    are both "not shown reachable", and 10 is unchanged.
  - My view, from the physics. The planted slide is V1 at rear grip 1.35 minus V1. 619 turns go extreme and are left out. 314 of
    the 421 usable simulated slides are on turns where the car gripped, so the steering there holds no correction. A slide
    nobody catches is a different motion from one the driver catches, and the box follows real slides through the steering
    (its largest T0 feature is the largest steering rate of the last 0.48 s).
  - Against my view: on the 107 simulated slides that fall on measured sliding turns the recovery is lower, 37.7%. There the
    steering holds the driver's answer to the real slide, not to the simulated one; I cannot say more from the report.
  - So I read the fail as "the box is not a simulator of slides from their causes", which Y2 already said (recall before onset
    8 to 11%). The scores on real check turns are measured out of sample, and the placebo passed. I would let the rows stand
    as scores of a replay predictor and void the reading that the box understands slides. Setting a frozen rule aside after
    the result is the chair's decision, not mine.
- **By a two-wheel model: no milestone.** A0 16.1 (16.0 and 16.15 on the other seeds), A1 15.9 (16.0, 16.0), B 15.0, the
  gyro-timed oracle 14.5. Y4, Y5 and Y6 are within 0.15 of V1.
- Where the arms sit in the grid (V1's squared errors scaled by group through `merit.py`, `r5/m4-physics/e02_exit_and_grid.py`):

| Sliding row | Gripping needed for 14 | for 12 | for 10 | Gripping the arm has |
|---|---:|---:|---:|---:|
| A0 35.9 | 9.1 | 5.6 | none | 12.4 |
| B 30.3 | 10.9 | 8.0 | 4.5 | 12.4 |
| Oracle C 26.8 | 11.8 | 9.1 | 6.1 | 12.4 |
| Y7 T0 20.9 | 13.0 | 10.6 | 8.0 | 9.3 |
| Y7 T2 16.9 | 13.6 | 11.3 | 8.9 | 8.5 |

  The grid is V1's turns rescaled, not Y7's turns; at Y7's own two rows it gives 11.0 (T0) and 9.7 (T2) where Y7 measured 10.8
  and 9.5. It says what Y7's totals say: 12 is met by the slides and the gripping row together, and by neither alone.

## 2. No closing argument

- I had built one before Y7 arrived (`e01_hold_bounds.py`): no recognition until 0.32 s after onset, V1's error until then,
  perfect afterwards, the rest of a flagged turn as V1. It gave 10 only with gripping at or below 7.0, and 12 with 9.8.
- Y7 contradicts two of its assumptions, so I withdraw it. The clocks differ: my grid counts from the measured onset, Y7's bins
  from the start of the opposing run, which on Y3's medians is about 0.8 s later (oracle start -0.78 s, A0 +0.04 s). So my
  "0.32 s after onset" is near -0.5 s on Y7's clock for the median turn, and the comparison holds on the median only.
  - "Until recognised the error is V1's": Y7 T0 removes 76% of V1's squared error from -1 to -0.5 s and 62% earlier than -1 s.
    A correction can grow with the evidence; it does not wait for a recognition.
  - "The rest of a flagged turn stays as V1": the same 62% earlier than -1 s, and 51% from 1 s after the run starts.
- What is left for 10 is the gripping row. With sliding at 20.9 it needs 8.0 and with 16.9 it needs 8.9; Y7 has 9.3 (T0) and 8.5 (T2) with the circuit
  seen; Y1's bracket in grid units is 7.6 to 11.3. Nothing here closes 10 and nothing shows it on today's inputs.

## 3. Experiments for round 5

**E1. Soft entry and blended exit for the hold (follows Y3).**
- Mechanism. The driver starts to unwind the wheel before the opposite lock, and the car keeps turning: V1 follows the wheel and
  turns less than the car by 5 to 16 deg/s in the second before the opposing run (Y7 section 3.9). When the car is caught the
  tail comes back over a few tenths of a second. Y3's hold switches on at the first opposite-lock fix (median +0.04 s) and off in one fix.
- Where the error is (Y7's clock, share of the flagged turns' squared error under V1): the second before the run 17.8%, the first
  half second of it 43.2%, the next half second 15.8%, 1 to 2 s after 8.9%. A0 cannot touch the first of these.
- Evidence for the size.
  - Y3: oracle 26.8; without A0's 98 missed turns 30.8; started at A0's first held fix 33.4; A0 itself 35.9. Late start costs 2.6,
    holds that end early or break up 2.5.
  - Mine (`e03_blend_causal_start.py`; exit time from the gyro; blend length 0.2 to 0.32 s picked on the other two check groups):
    oracle 26.8 to 24.1; started at the first opposite-lock fix 29.7 to 27.1. All turns -0.45 in both.
  - Holding on until V1's yaw is back within 5 deg/s is worse than no blend (31.8 to 38.8). A better held value buys nothing at a
    causal start (fitted factor 1.0 on g over speed; `e01`).
- Arms, on Y3's saved simulation and recognisers. A0x: weight on the hold rises with the recogniser's score between two levels
  instead of switching at one; once above the upper level the hold is one piece; linear blend back to V1 at the exit. Levels,
  blend length and release band chosen on fit dates under Y3's cap. Bx: the same on arm B. Cx: the oracle with the blend
  (known answer at 0.2 s: sliding 24.0, all 14.08).
- Prediction, paired against V1, seed 814. A judgement between Y3's decomposition and my gyro-timed sizing; I could not size it at
  A0's own exits. A0x: sliding -5.5 to -8.0 (A0 -4.5), runs of 0.3 s or more -9.5 to -14, direction change -2.9 to -4.2,
  all -1.3 to -1.9, gripping within 0.1, gentle, medium and near limit within 0.1. Bx: sliding -11 to -13.5 (B -10.1), all -2.3 to -3.0.
- Kill: A0x minus A0 on the sliding row is not below -1.0; or gripping is worse than V1 by more than 0.1; or unflagged direction
  changes are worse than V1 by more than 0.3 (A0: +0.19).
- Cost: one experimenter, 4 workers, minutes if Y3's per-fix scores can be rebuilt from its saved rules; seeds 815 and 816 for
  A0x if not killed.

**E2. The recogniser as a rule, without a learner and without place.**
- Mechanism. What the learners read is physical and can be said in the model's own state: the wheel is being taken off, or put
  the other way, faster than the turn can follow while the model was just at its limit turn. Y7's three largest T0 features are
  the largest steering rate of the last 0.48 s, steering x speed squared and steering x speed. Rule: the held rate (V1's largest
  yaw x speed of the last 3 s, over the present speed) is above a level; the wheel's demand (steering x speed squared) is
  falling faster than a set rate or has changed sign; V1's yaw has fallen below the held rate by a margin; speed is not
  falling as it does into a next turn. At most five thresholds, set on fit dates under Y3's cap. No bank, grade or position.
- Evidence. My one-threshold version in round 4 fired in 91 to 96% of sliding and 1.9 to 2.4% of gripping turns and gained
  nothing (sliding 37.3 to 38.4, gripping 12.8 to 13.5): it could not tell an opposite lock from the next turn and had no exit.
  Y7 with the circuit never seen keeps 75 to 80% of its slide gain, so the place should not be what recognises a slide.
- Arms. R: the rule above with Y3's release (and E1's exit beside it if E1 has reported). A0n: Y3's A0 trees retrained without
  bank and grade.
- Prediction, paired against V1, seed 814 (a judgement between my crude rule and A0). R: sliding -2.5 to -4.5, direction change
  -1.3 to -2.4, all -0.6 to -1.1, gripping within 0.1, gentle, medium and near limit within 0.1, unflagged direction changes up
  to +0.4. A0n: within 0.5 of A0 on the sliding row.
- Kill for "a rule is enough": R's sliding difference is not below -2.0, or gripping is worse than V1 by more than 0.1, or
  unflagged direction changes by more than 0.5. Kill for "the place is not doing the work": A0n loses more than 1.0 of A0's -4.5.
- Cost: one experimenter, 4 workers; R is minutes, A0n is Y3's build again (about 8 minutes per seed).

**Kept for round 6.** The candidate in the form the owner chooses, on seeds 814 to 816, with the gate, the +-10% rows and the arm
count. For the model form: recogniser and exit frozen from E1 and E2. For the learned form: T0 on three seeds and with the
circuit never seen (Y7 ran that control for T2 only).

**Not proposed.** H3 was killed as tested. A drive-only form is bounded by my regime map at about 0.3 on all turns and I do not
ask for a slot. I have no gripping experiment for a two-wheel model that could move a milestone: Y7 puts the gripping gain in the
place (near limit keeps -1.6 [-2.4, -0.7] with the circuit unseen; gentle and medium keep nothing).

## 4. The candidate

- Do not freeze a candidate this round. Name the two forms and ask the owner which one #1137 wants.
- **Model form: V1 with a held-limit rule on today's inputs** (Y3 A0).
  - All turns 16.1 (16.0, 16.15); -1.07 against V1 (-1.52 to -0.66); gripping +0.02; the gate met; no extreme at the fit or at
    +-10%, because the hold does not touch the simulated state.
  - It reaches no milestone. My judgement of its range after E1 and E2: 15 to 16. Where it could end without the place is also
    a judgement, about 13.5 to 14: perfect inside the slide with the rest as V1 and gripping at 12.4 gives 13.8 (an assumption
    section 2 withdraws as a bound), and Y7 with rpm and an unseen circuit has 13.4.
  - A0 as run should not be frozen: its recogniser is a boosted-tree learner whose threshold differs by rotation and seed, its
    hold rate on rotation 2's check dates is about twice the fit dates', and bank and grade are among its inputs.
  - Depends on: a held-limit rule is still the model; the recogniser may be a learner (unless E2's rule survives); bank and grade
    may feed it (unless A0n holds).
- **Learned form: V1 plus Y7's correction on today's inputs.** 10.8 [10.1, 11.5]; 14 and 12 met, 10 not.
  - One learner, one seed; #814's physics checks not run on it; it meets the gate; it flags 38 gripping turns as slides.
  - Depends on: a learned correction counts as the model; it may know the circuit (without that the gripping gain goes); the
    figure is a replay figure (it reads the driver, and control 4 says it is no simulator); the chair's call on control 4.
- My recommendation, as the physics seat and as a judgement: the model form is the candidate #1137 describes and the only one a
  physics check can be run on; report the learned form beside it as what the inputs hold. Neither meets 10 on today's inputs.
- A1 and B are not candidates. A1's gain over A0 is -0.22 on seed 814, and -0.01 and -0.16 on the others. B is the
  evidence for the reading-ahead question.

## 5. For the owner: what each ruling buys (all turns, check dates, seed 814, 95% over dates)

| Ruling | Buys | Source |
|---|---|---|
| A learned correction counts as the model (today's inputs, circuits seen) | -6.34 [-7.95, -4.80]: 17.2 to 10.8. Meets 14 and 12. | Y7 T0 |
| It may know the circuit | With rpm: 9.5 seen, 13.4 never seen (+3.86 [+2.97, +4.74]). Gripping keeps 12% of its gain unseen, sliding 75%. Holding a circuit out also removes 4 to 12 fit dates. | Y7 control 3 |
| A held-limit rule counts as the model, its recogniser a learner | -1.07 (-1.52 to -0.66): 17.2 to 16.1. Meets nothing. | Y3 A0 |
| The recogniser may be a learner | All of that -1.07 today; my crude physical rule gained nothing. E2 would measure it. | Y3; round 4 |
| T1 inputs (throttle, brake, gear) | Learner -0.35 [-0.46, -0.24]. Hold rule -0.22 (-0.36 to -0.10), not stable over seeds. Two-wheel term +0.03. Floor -0.10. | Y7, Y3 A1, Y5 A, Y1 |
| T2 input (rpm) | Learner -0.92 [-1.25, -0.59], sliding -3.3; the only arm at 10 as a point value (9.5 [9.0, 10.1]). As a two-wheel term +0.14 (-0.14 to +0.51). | Y7, Y4 |
| Reading the steering 1 s ahead | Hold rule -0.88 (-1.24 to -0.52): 15.0. Not measured for the learner. | Y3 B |
| Extremes inside measured slides | Nothing today. The hold and the learner do not simulate the slide, so they have none; the arms that did slide (Y4, Y6) lost on the figure. | Y3, Y4, Y6, Y7 |
| Judging gripping and sliding rows separately | Changes the target, not the model. Gripping: two-wheel arms 12.4; learner 9.3 [8.8, 9.7] (under 10 with the circuit seen), 8.5 with rpm. Sliding: 35.9 (A0), 30.3 (B), 20.9 (learner), 16.9 (with rpm); nothing near 14. | all |

## 6. My predictions against the results, and what I ran

- H1 (Y3 A0): sliding 35.9, predicted 30 to 35: missed, kill not fired. The other rows held at their upper edge. The note I
  recorded before the run (31 to 37) contains A0 and A1.
- H3 (Y5 B): kill fired. Gripping -0.02 where I predicted -0.2 to -0.5. The mechanism as I stated it is not what makes V1 turn
  less than the car under power.
- H4 (Y2): my kill did not fire, but no tier times a slide before onset, so wheelspin as a trigger has no use in a model here.
- Y4: failure (a) as I stated it for the sign-off (rear cut too little; sliding 41.1).
- Gripping bounds in my round-4 memo (place map 11.6, regime map 11.9, both 11.5): Y7 reaches 9.3 with the circuit seen. They
  were bounds of simple maps and I should not have read them as near a floor. That the gain is tied to the place agrees.
- The 13.8 of my best gyro-timed oracle (limit rate as held value, 0.2 s blend; `e04_oracle_best.py`) is not used in any ruling:
  it takes start, end and direction from the gyro and is the best of about thirty variants.
- Ran this round, read-only on development data, nothing fitted to the bicycle model, one process: `r5/m4-physics/e01_hold_bounds.py`
  to `e04_oracle_best.py`, on `r4/m4-physics/samples.pkl` and `onsets.pkl`. Coefficients and blend lengths came from the other
  two check groups; they are diagnostics on check dates, not scores of arms.
- Limits. Every figure of mine in sections 1 to 3 uses the gyro for onset, end of run and direction. I read Y3, Y5 and Y7 in
  full and the summaries of Y1, Y2, Y4 and Y6. The brief's Y7 headline had not been added when I saved; I used the report.
