# Cycle 2 after round 5: chair's record (2026-12-26)

**Target (owner's):** yaw-rate error at or below 10% of the measured turn rate over all Inferno 86 turns, slides included
(`cycle2.md`, `data/merit.py`). Development check dates only (27 dates, 7,668 turns). No held-out or chronological score exists.

## Outcome so far

**10% is not reached and is not shown reachable; neither are 12% and 14%. None is closed** (the closing rule can close nothing on
these dates, ruling 8). All three members rule the same way (`r5/final-m4-*.md`).

| Arm (seed 814; % of turn rate) | All | Gripping | Sliding | Circuit never seen, all | Status |
|---|---:|---:|---:|---:|---|
| Simple formula | 19.7 | 14.4 | 46.3 | | reference |
| V1 (cycle 1's variant) | 17.2 | 12.4 | 40.4 | not run (its saved fits include all three circuits) | reference |
| A0x: V1 + learned recogniser + hold with blended exit (W3) | 15.5 (14.0 to 16.9); 15.3, 15.6 on seeds 815, 816 | 12.4 | 33.6 | 19.3 | best arm that counts; replay, circuits seen |
| Bx: A0x reading the steering 1 s ahead (W3) | 14.1 (to 15.3) | 12.4 | 26.3 | | evidence only |
| Oracle hold with measured timing and blend (W3 Cx) | 14.1 | 12.4 | 24.0 | | not a model |
| Learned correction on today's inputs (Y7 T0) | 10.8 (10.1 to 11.5) as measured; 15.3 as counted | 9.3 | 20.9 (void) | 17.9 as measured, 19.8 as counted (W1 U0) | sliding rows void (ruling 5) |
| Learned correction with pedals, gear, rpm (Y7 T2) | 9.5 (9.0 to 10.1) as measured; 14.8 as counted | 8.5 | 16.9 (void) | 13.4 as measured in Y7 (rpm reference not repaired) | void; needs the owner's input ruling |

## What round 4 and round 5 established

1. **Slides.** 388 turns (5%) where measured yaw opposes the steering hold 57% of V1's squared error. Over all 388 the tail-out swing
   is 6.5 deg at the median and 35.5 at the 99% point; of the 136 with a run of 0.3 s or more, 98% swing more than 5 deg. Before it
   starts, a slide is not in the inputs in any tier (recall at 2% false alarms 8.1, 11.1 and 6.7 for T0, T1, T2; Y2). It can be
   recognised once the driver starts to unwind the wheel.
2. **The two-wheel model itself did not improve.** Rear side force cut by measured wheel slip (Y4), effort booked from the pedals
   and a rear stiffness that falls with force (Y5), lateral g as a second residual (Y6): all killed; the gripping row moved by 0.2 at most.
3. **A hold through a recognised slide helps in replay:** all turns 17.2 to 15.5 with a blended exit (W3). The recogniser has to be a
   learner (W2: three closed-form rules keep a tenth of the gain or never fire), it loses half its gain without bank and grade, and
   with the circuit unseen it is worse than V1 (false holds in Fuji's direction changes).
4. **A learned correction reaches the target only as memory of the corners:** 10.8 (9.5 with rpm) where the place has been seen; with
   the corner never seen it is worse than V1 by 4.0 on gripping turns (W1). Its gain in a slide sits after the driver starts to unwind.
5. **Floor on gripping turns: not established.** Y1's matched passes gave 6.1 (corrected) to 8.4 (uncorrected, still falling) on fixes
   where V1 itself is 9.2; in the figure's units that is 7.6 to 11.3 against V1's 12.4. Y1 failed its own corrector test, so this is
   a pilot, not a bracket.

## Chair's rulings in this round

- Truncation test (W1): V1's own outputs count, as ruling 6 was written ("no change up to the cut"); two members for, one against.
  W1 therefore reads on gripping rows only, and P0 (12.2, circuit seen) does not show 14. For any later run the test is on the arm's
  own output with a tolerance fixed in its header (validation).
- **Record integrity.** `r5/m4-numerics.md` was edited by its author after it was hashed (E1's release, prediction and kill; E2's
  prediction reworded from levels to differences). W2 kept the hashed text (`r5/w2/m4-numerics_as_first_read.md`) and judged RN
  under both versions: the kill fires in both. W1 reports every E2 verdict the same under either wording.
- The truncation ruling does not separate the two forms: on W1's version of the test the hold's output also moves through V1's
  integration grid (physics, validation). W3 passed A0x on the forms that set V1's outputs aside.
- Validation would freeze A0x only if the owner allows a learned recogniser that knows the place and a replay-only figure; its own
  condition for naming a hold arm (its E2) was killed.
- `r5/final-m4-validation.md` was revised by its author after the chair first read and hashed it; the later text governs and is
  hashed again below. Its changes: the hold ruling above; on W1's version of the cut test the hold's output moves in 175 of 300
  cuts and a decision flips in 3 of 290 cuts inside a hold; and a list of what travelled, uncounted.
- **What travelled to an unseen place, uncounted:** the learner's sliding row (-9 to -10 as measured; its all-turns difference from
  V1 is then +0.76 (-1.62 to +3.42), so "no better", not "worse", over all turns; gripping +3.4 is worse); N0's sliding gain at two
  circuits of three; Y7's rpm-tier run with the circuit unseen (13.4 as measured, rpm reference unrepaired). The failures are
  mostly at Fuji.
- No candidate is named. For A0x round 6 has nothing left to measure on development dates: W3 already scored three seeds, the
  gate, the +-10% rows and the circuit-unseen row. Only a learned correction would get new content from it.
- **Labels A0x carries.** It is V1 plus a hold, and round 3 ruled V1 "no candidate" (K4 fired); choosing A0x accepts that on record.
  Its exit blend is the longest value offered (0.32 s) in 9 of 9 fits, which the chair reads as a value at a bound under the
  charter's "not a pass" list. Its threshold grid top (0.999) and 1.25% cap are inherited from Y3, where they were set after a debug
  run on 200 turns that are check turns of rotations 2 and 3. Its hold rate in gripping turns is under 2% pooled on every seed
  (1.07, 1.26, 1.20%) and above 2% on rotation 2 of seed 816. Its recogniser is a learner that needs bank and grade.

## For the owner

1. **Which form, if any, goes to round 6.** (a) None: V1 (17.2) stays; no arm of this cycle beats it once the circuit is left out
   of the arm's own fitting (V1 itself was not refitted with a circuit left out). (b) A0x,
   V1 with a learned recogniser and a hold: 15.5, replay on circuits already driven. (c) A learned correction (Y7's T0): 10.8 as
   measured, replay on corners already driven, not a model of the car. All three members would freeze A0x if a hold form is wanted;
   two of three would freeze no learned correction.
2. **What the figure is for.** Every gain found reads the driver's recorded correction or knows the corner. That serves a replay
   figure; it says nothing for an open-loop lap simulator (M5).
3. **Inputs under #814:** pedals and gear buy 0 to 0.35; rpm 0.3 to 0.9 for a learner and nothing as a model term.
4. **Corrections by place** are where the gripping gain is (7.1 between corner seen and unseen). Whether a per-corner correction of
   the track model is allowed is the owner's question; no experiment has tried it as physics.
5. **Judging gripping and sliding rows separately** changes no number; it changes what is called met.
6. V1's held-out read and the chronological check remain unauthorised and unrun.
