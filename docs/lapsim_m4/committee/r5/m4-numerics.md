# Round 5 memo: m4-numerics (numerical methods and identification)

## Summary

1. **Rulings: 14, 12 and 10 are each "not shown reachable".** No milestone is closed, and none can be closed by the slate's rule any more.
2. **The rulings turn on one rule of mine.** Y7's learner measured 10.8 / 10.5 / 9.5 for all turns (T0 / T1 / T2), but its slide control failed
   (44.7% against a mark of 50%), and the reading fixed before the numbers voids its sliding rows. What is left is 15.3 / 15.1 / 14.8.
3. **If the chair lets a hit stand:** 14 and 12 are reachable by Y7's T0 arm (10.8, interval 10.1 to 11.5); 10 only as T2's point value (9.5, interval to 10.1).
4. **My doubt, as doubt:** I wrote that control to stop a miss being read as evidence. I think it should not void a measured hit. That is the chair's call.
5. **Disclosure:** the void protects my round-4 forecast (14 marginal, 12 not reached, 10 not expected). Y7's measured rows contradict that forecast.
6. **My three round-4 hypotheses were killed:** wheel slip cutting the rear (Y4), effort booking (Y5 A), lateral g as a second residual (Y6).
7. **Every Y7 figure carries three qualifiers:** it reads the driver's correction (replay only), its gripping gain needs the circuit to have been seen
   (-3.9 seen, -0.5 unseen), and it is a learner of up to 1,000 trees on one seed.
8. **No closing proposal.** A recognition-delay argument does not survive Y7: its voided sliding row is still a measured 20.9, below the measured yaw copied into Y3's oracle segment (22.3).
9. **Experiments:** (1) turn the slide part of the learner into a rule of at most six fitted numbers, judged paired against A0 on three seeds;
   (2) the measurement that settles the void and the place question: where in the slide Y7's gain sits, and T0 on a circuit never seen.
10. **Candidate: none now.** No arm is unconditional (Y5 B was killed). V1 with a hold depends on three owner's rulings: a learner as the rule, replay, place.
11. **For the owner, all turns:** pedals and gear -0.2 to -0.35; rpm -0.9 for a learner and +0.1 in the one model form tried; steering read ahead -0.9;
    a learner as the recognition rule -1.1 (Y3) to -6.3 (Y7, void as frozen); the place about -2.2 (T2 only, through gripping turns).

Checks marked "exploratory" are mine: read-only, all 27 development dates, nothing fitted; scripts and `out_*.txt` in `r5/m4-numerics/`.
I read the seven summaries, Y4 and Y7 in full, and the tables of the others that I cite. Y7 arrived while I was working; the rulings use it.

## 1. Rulings

| Milestone | Ruling (readings as frozen) | Best figure that stands | Y7 as measured | If the chair lifts the void |
|---|---|---|---|---|
| 14 | **Not shown reachable** | 14.5, Y3's oracle C (measured timing, not a model); 14.8, Y7 T2 with flagged turns at V1's error | 10.8 (T0); 13.4 (T2, circuit never seen, interval 12.2 to 14.5) | Reachable: Y7 T0 |
| 12 | **Not shown reachable** | the same | 10.8 (T0, 10.1 to 11.5) | Reachable: Y7 T0, with the circuit seen |
| 10 | **Not shown reachable** | the same | 9.5 (T2, 9.0 to 10.1); T0 and T1 are above 10 | Reachable as a point value only: Y7 T2, with rpm and the circuit seen |

- **Not closed, and the slate's rule can no longer close anything.** As amended, 10 closes at a gripping plateau of 10.7 and 12 cannot be closed by
  the gripping plateau alone. Y7's gripping row stands (control 1 passed: 99.7%): 9.3 (T0), 8.5 (T2), by a predictor that knows the place, as Y1's
  twins do. A plateau at 10.7 is therefore ruled out. Flagged rows have no plateau (no twins).
- **Arithmetic, not an arm** (`compose.py`; it splits turns by the measured flag): Y7 T0 on gripping turns with Y3's A0 on flagged turns gives 14.1; with A1 13.9;
  with the oracle C 12.3. I use these only to size experiment 1.

## 2. Control 4: what was fixed, and what I think now

**What was fixed before the numbers.** I reread the three texts; none limits the void to a miss.
- My round-4 memo, section 3, and the amended `r4/brief-y7.md`, which quotes it: "If the box cannot follow a slide that the inputs do determine,
  its sliding row is void."
- My sign-off of the brief: without that control the sliding row "cannot be read either way".
- Y7's frozen header (`r4/y7/header_frozen.md`, "Control 4 (slides), exact reading"): "A fail voids the sliding row and both run rows of every tier".
  The 50% mark is the experimenter's; 44.7% is not near it.

**So I rule by the letter,** as I did on K4 in round 3.

**My doubt.**
- The control asks whether the box can integrate a simulated slide from its causes. It cannot (44.7%).
- A real slide carries something the simulated one lacks: the driver's correction in the steering. Y7's largest T0 feature is the steering rate
  over the trailing 0.48 s. With the circuit never seen the box keeps 75% of its sliding gain (80% on runs of 0.3 s or more), so that gain is not the place.
- The placebo passed (-0.12), every feature is causal, and the rows are scores on check dates.
- I conclude that the failed control tells us how the box gets its sliding row. It does not show that the row is wrong.
- **This cuts one way only.** Even void, a measured 20.9 forbids any argument that the sliding row cannot go below about 22.

**What would settle it:** experiment 2 below.

## 3. What the reports change in my round-4 memo

| My round-4 statement | Result | Status |
|---|---|---|
| H1: measured wheel slip cuts the rear's side force; sliding to 28 to 33 | Y4: sliding 41.1, long runs worse by 2.8; gripping -0.21 | **Killed.** The integrating rear "never slides or spins", as physics said |
| Wheel slip over 5% before 87% of long runs | Y2: 45% against 13% on one definition; the 87 was my window | **Corrected.** Slip rises with the throttle before onset; it does not time a slide ahead |
| H2: lateral g as a second residual places the rear | Y6: yaw alone places it as tightly (1.36 against 1.37); spins at front grip +10% in 9 of 9 fits | **Killed** |
| H3: effort booked from the pedals; gripping to 11.7 to 12.0 | Y5 A: +0.04; the fit took the freed front capacity back | **Killed** |
| Timing grid: a slide model must be timed to about 0.13 s | Y7 T0: sliding 20.9 without timing anything ahead | **Superseded.** It sized a shifted copy of the truth, not a predictor |
| Floor on gripping turns about 6 | Y1: raw 6.1 corrected, 8.4 uncorrected; 7.6 to 11.3 in the grid's units. Y7 reaches 9.3 and 8.5 | Stands as a bracket; Y7 is inside it |
| "I do not expect 10%" | Y7 T2: 9.5 as measured | **Contradicted** as measured; protected only by the void |

**Lesson for my predictions.** All three were taken from shares of V1's error and all overshot. A refit takes back most of what a new term frees.
The predictions below are taken from per-turn arithmetic on saved arms and discounted.

## 4. What my checks add (exploratory)

**Where V1's error sits on the 388 flagged turns** (`after.py`; onset as Y2 and Y3 define it).

| Phase | Fixes | Share of sliding squared error | V1 minus gyro, deg/s, in the turn's direction |
|---|---:|---:|---:|
| Before onset | 55% | 12% | -0.4 |
| Onset to the end of the opposite lock (Y3's oracle segment) | 9% | 69% | -20.2 |
| The 0.2 s after the lock | 1.5% | 10% | -22.8 (V1 at -18.6, the car at +4.2, steering still at -28 deg) |
| Later | 35% | 9% | -0.4 |

- **The release is worth about 2 on the sliding row** (`release.py`, `release2.py`). For 0.2 s after the lock V1 turns against the turn because it follows the
  counter-steer. Clipping its yaw at zero there takes Y3's oracle C from 26.8 to 24.0 (all turns 14.5 to 14.1) and A0 from 35.9 to 33.9
  (16.1 to 15.7; an upper estimate for A0, whose holds do not end exactly at the lock). The flagged run ends because the measured yaw
  falls under 8 deg/s while the steering is still opposite, so a causal release can key on the steering.
- **The held value costs 4.5 on the sliding row.** The measured yaw in C's own segment gives 22.3; C, which holds V1's limit rate, gives 26.8.
- **What A0 loses, in sliding-row units.** Y3's split of its 9.0 to the oracle: missed turns 3.9, late start 2.6, early release and broken holds 2.5.
  Beyond the oracle, from the two bullets above: the held value 4.5 and the 0.2 s after the lock about 2.
- **Twins pilot, not resolved** (`twins.py`, `twins2.py`, `twins3.py`). Other passes of the same place whose steering and speed match a long run's up to
  0.32 s past onset slide in 5 to 7% of cases, against a base of 5.1%; the counts collapse at tight tolerances. Sliding passes are 3.2% faster than
  the gripping passes of their place (78% are faster), and 0.3% faster once the lead-in is matched. I draw no conclusion on onset from it.
- **Superseded:** the perfect-follower grids in `out_twins.txt` (T1) and `out_after.txt` (A6). They copy the measured yaw and show what is needed, not what is reachable.

## 5. Experiments for round 5

### E1. The slide part of the learner as a rule (model arm, evidence until the owner rules)
- **Mechanism.** In a slide the driver unwinds the steering while the car keeps rotating. The unwinding is in the inputs; Y7's box reads it and A0 waits for
  the opposite lock (first hold 0.64 s after onset on long runs).
- **Form.** At most six fitted numbers, no classifier, and no bank, grade, time in window or setup period in the rule:
  - trigger (two numbers): V1's lateral tire g near its limit, and the steering unwound by more than a threshold within the trailing 0.48 s;
  - value (two): Y3's held rate, raised with the amount of steering unwound, with a cap;
  - release (two): left to the experimenter, from the steering only. The constraint is section 4: for the 0.2 s after the flagged run ends the car is
    at +4 deg/s with the steering still at -28 deg, so the output there may be neither the held rate nor V1's yaw (-19).
  - Thresholds from fit dates only, as Y3 chose its operating point.
- **Sizing, at A0's level of recognition** (per-turn arithmetic, upper estimates): release about 2.0 on the sliding row; held value about 1.4 (4.5 at
  oracle timing, of which A0 holds 44%). An earlier start is worth up to 2.6, but a two-number trigger probably starts no earlier than A0.
- **Prediction, paired against V1, seed 814:** sliding -5.0 to -8.0 (to 32.4 to 35.4; A0 is -4.5); runs of 0.3 s or more -9 to -13;
  direction change -2.5 to -4.0; all turns -1.2 to -1.7 (to 15.5 to 16.0); gripping, gentle, medium and near limit within 0.1.
- **Kill, paired against A0 on seeds 814 to 816** (Y3 showed that level lines sit inside the noise): the rule is worse than A0 on the sliding row by
  more than 0.5 on the mean of the seeds (then recognition needs the learner); or it is active in more than 2% of gripping turns; or gripping is
  worse than V1 by 0.1; or unflagged direction changes are worse by 0.2. **It earns a place in round 6** if it beats A0 by 1.5 or more.
- **Cost.** No fit of the two-wheel model (V1's saved fits, as Y3). About 2 hours, 4 workers, one experimenter.

### E2. Where Y7's gain sits, and T0 on a circuit never seen (measurement; no model, no candidate)
- **Question.** Does the box see a slide from its causes or from the driver's correction, and does its gripping gain come through bank and grade?
- **Do.**
  1. From Y7's saved per-fix corrections: T0's removal on flagged turns split at onset, at the first fix where the steering has unwound by 10 deg, at the
     start of the opposite lock and at its end. No new fit.
  2. T0 held out by circuit (Y7 ran this for T2 only).
  3. T0 without bank, grade, time in window and setup period, circuit seen.
- **Prediction, paired against V1.** (1) T0 removes under half of V1's squared error between onset and the unwinding fix, and over 80% from there to the
  end of the lock. (2) All turns -2.2 to -3.0 (to 14.2 to 15.0), sliding -13 to -16, gripping 0 to -0.5. (3) Gripping -0.9 to -2.1 (T0 with them:
  -3.1), sliding within 1.5 of T0's -19.5.
- **Kill for my doubt in section 2:** T0 removes more than 70% between onset and the unwinding fix. Then the box does not need the correction, the
  failed control is unexplained, and the void should stand.
- **What it decides.** If (1) holds, I would ask the chair to let Y7's sliding rows stand as replay evidence. (2) says whether 14 is within reach of today's
  inputs without the place. (3) says whether bank and grade, which #814 allows today, are how the place gets in.
- **Cost.** Step 1 minutes; steps 2 and 3 up to 12 learner fits of Y7's T0 size, about 1.5 hours on 4 workers. One experimenter.

**For round 6 I would keep:** seeds 815 and 816, the gate, the +-10% checks and the hold rate by rotation on whatever rule survives E1; a freeze rule signed
before any of it is scored; no new mechanism. I propose no gripping experiment: three physical terms moved the gripping row by 0.2 at most, and
Y7 says the learnable part there is knowledge of the place.

## 6. The candidate

- **Do not name one now.** Y5 B was the round's only unconditional candidate arm and its kill fired.
- **The only line with a paired gain and no kill is V1 with Y3's hold:** A0 minus V1 on all turns -1.07 (-1.52 to -0.66), 16.0 to 16.1 on three seeds,
  gate met, gripping row unchanged. The hold adds no extreme by construction: V1's state is untouched and V1 has none.
- **It depends on three owner's rulings:**
  1. **A learner as the recognition rule.** A0's recogniser is a boosted-tree classifier. E1 would remove this dependence.
  2. **Replay.** Every causal hold, and Y7's box, fires on the driver's own correction. That serves the replay figure and says nothing for a simulator.
  3. **Place.** A0's classifier reads bank, grade and speed, which can identify corners. Y3 did not run it without them.
- **Also open:** whether an output that switches from the integrated yaw to a held value is still the model #1137 asks for.
- **If E1 survives its kill,** name V1 with that rule in round 6 and freeze it before its seeds are scored.

## 7. For the owner: what each ruling buys (all turns unless said; paired differences as reported)

| Ruling | What it buys | Source |
|---|---|---|
| Throttle, brake, gear as inputs (T1) | -0.35 (-0.46 to -0.24) for a learner; -0.22 in the hold's recogniser, not stable over seeds; +0.03 as effort booking | Y7; Y3 A1 minus A0; Y5 A |
| Engine rpm as an input (T2) | -0.92 (-1.25 to -0.59) for a learner, of which gripping -0.56 stands and sliding -3.3 is void; +0.14 in the one model form tried (gripping -0.21) | Y7; Y4 |
| Reading the steering 1 s ahead | -0.88 (-1.24 to -0.52); sliding -4.25 | Y3 B minus A1 |
| A recognition rule that is a learner | -1.07 as Y3's hold; -6.3 as Y7's T0 box as measured, -1.9 with its sliding rows void | Y3 A0; Y7 |
| Corrections learned by place (not on the brief's list) | -2.4 with the circuit seen against -0.2 never seen (T2, flagged turns at V1's error) | Y7 control 3 |
| Extremes inside measured slides | Nothing today: no arm that needs the ruling survived (Y4 killed, Y6 spins); the hold carries none | Y3, Y4, Y6 |
| Gripping and sliding rows judged separately | Gripping: 9.3 / 9.0 / 8.5 for a place-aware learner against V1's 12.4; best model arm 12.2. Sliding: no causal arm that stands is below 34.6; 30.3 with the steering read ahead | Y7; Y4; Y3 |

## Nonblockers
- Y7's header gave my slide control a pass mark (50%) that I had not set; the result is not close enough for the mark to matter.
