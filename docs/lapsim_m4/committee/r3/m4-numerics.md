# Round 3 decision: m4-numerics

## Summary for the chair

1. **K4: FIRED.** The all-seeds reading was fixed before any number existed, and I wrote nothing beforehand that reads it on one seed.
2. **The table:** no line disputed; two precision notes.
3. **Decision: NO CANDIDATE.** V1 passes every other item of the signed rule; no repair in the reports addresses what K4 measures.
4. **Prediction for V1, if it is ever read:** +0.04 / -0.23 / -0.39 / -0.75 (gentle / medium / near limit / direction change).
5. **For the record:** the rear is not shown to be rigid, and K4's "twice a front stiffness" clause is a poor test of it. The owner should have both facts.

## 1. K4: FIRED

- **Fixed before the runs.** Z2's frozen header says "a rotation holds only if all three seeds hold". The slate I reviewed already had seeds 814 to 816 beside the kill sentence, and my objections did not ask for a one-seed reading. The one-seed reading has one source: validation's original proposal, which had one fit per rotation.
- **My own record.** My round-2 kill for the same hazard was "a free fit at 81 or above" over seeds 814 to 816 (under a bound of 90). Two of the nine fits are at 81.1 and 85.5. I replaced it with "otherwise 35" in my objections, before any result. I cannot now call an any-seed reading foreign to the design.
- **Result.** Three of nine free fits are above twice the lowest front stiffness, one in each rotation (2.16, 2.27, 2.008).
- **My doubt about the kill, which is not a ground for NOT FIRED.** On the fixed-stiffness profile the fronts follow the rear (rear over lowest front 1.5 at 35, 1.9 at 60, 2.3 at 90), so "twice a front" is "rear stiffness above about 70": the first clause at a lower line. The objective does not ask for a rigid rear (130 against 35: +0.26 / -0.50 / +0.33%; K3 not fired; nothing above 100). No seed has two rotations above, six of nine fits are below (median 1.81), and one overshoot is 0.4%. The nine fits show a rear stiffness the data cannot place (41.8 to 85.5 for at most 0.52% of objective), not a pull. But a kill reread after its result is not a kill; the remedy is to record it and write a better one.

## 2. The table

No number disputed; I checked the lines against Z2 and Z3 (not the by-rotation gentle values at 25, which are in raw tables only).
- **Item 5** holds on the rule's seeds only. On five seeds the ratio range is 0.34 / 0.17 / 0.31, and my own prediction is missed there.
- **Item 7:** near limit and direction change pool 26 dates, not 27. The draws hold 476 / 476 / 468 turns, not 480.

## 3. Decision: NO CANDIDATE

- FREEZE is not open to me. V1 passes items 2, 3, 4, 5 (seeds 814 to 816), 7 and 8, and the pinned-branch checks at 25 and 45.
- REPAIR: none. K4 measures where free fits put the rear stiffness. V1 does not fit it, so no change to V1 moves K4; pinning differently or rereading the kill is not a repair. Placing the rear stiffness needs a second measured signal (hypothesis 1), which is a new measure and more than one run.

## 4. Prediction (V1, 38 held-out dates, model minus formula, deg/s)

| Type | Development | Prediction | Range |
|---|---:|---:|---|
| Gentle | -0.014 | +0.04 | -0.09 to +0.17 |
| Medium | -0.198 | -0.23 | -0.34 to -0.12 |
| Near limit | -0.422 | -0.39 | -0.49 to -0.29 |
| Direction change | -0.824 | -0.75 | -0.91 to -0.59 |

- Basis (my arithmetic): `baseline.md`'s held-out margins against development ones for three shipped-law pairs (stable and control, equal arm and shipped-score, sample arm and shipped-pooled) differ by +0.04 to +0.08 gentle, -0.07 to +0.01 medium, -0.01 to +0.09 near limit, +0.01 to +0.12 direction change. Different draws: indicative only.
- Surprise: a gentle margin above +0.17 (the pooled -0.014 hides -0.19 / +0.10 / +0.12 by rotation), or any extreme at the fit or at +-10% on held-out turns or in a fold's fit.

## 5. For the record

**Established on development turns.**
- The load law sets the spin wall: the grip exponent carries the wall (1.92 to 1.45), the stiffness exponent the braking slope (-2.5 to -2.7 with p = 1 against -0.6 to -1.0). #814's stiffness sentence has to change for this family (Z4).
- With the score-matched loss a free rear grip ends 0.04 to 0.09 above its own wall (three fits) and spins at front grip +10% in all twelve such fits (Z1, Z3). Fixed from 1.8 to 2.5 it never spins and no type moves by 0.03. With the rear pinned, 8 of 8 starts agree (ratio 0.06%): the start dependence is gone.
- The score-matched loss lowers gentle by 0.144 +- 0.025 under the new law and costs +0.10 on direction changes.

**My misses in round 2.** Gentle steady bias at most +0.35 (+0.06 / +0.64 / +0.55). "The gains add" (0.44 in rotation 1). (0.6, 0.6) within 0.03 of (0.5, 0.5) (it spins in rotation 3). Profile lowest between 25 and 60 (90 in rotation 2). Z4 compared exponents with the rear free, never under V1's pins.

**Unexplained.** The gentle steady bias of +0.55 to +0.64 in rotations 2 and 3 (setup B positive in every arm). The rear stiffness. Why steady data (1.30 to 1.39) and the free replay fit (1.37 to 1.48) both want a rear grip at the wall.

**Hypotheses for a later cycle.**
1. Yaw rate fixes only the difference of the axle compliances and one lag shared with the delay (delay rises 0.05 to 0.09 s along the profile); measured lateral g as a second residual would place the rear stiffness.
2. The level of the rear's braking demand is overstated (the 65/35 bias is a constant, not a measurement), so the model needs more rear grip than the car has. X1 tested the split by load (0.06 on the wall), not the level.
3. Setup B's gentle bias is a low-g steering effect (offset or compliance), not tire shape: the fourth-power curve leaves B at +0.43.

**Owner's decisions.**
- Whether K4's firing closes V1, or the owner authorises its single held-out read with the firing on record. The committee's rule says closed.
- The load law, both exponents; #814's four-wheel reason for the stiffness sentence must be measured again before M5.
- Rear grip 2.0 and rear stiffness 35 fixed instead of fitted; the loss; 40 turns per cell, 200 evaluations, the start grid.
- The patch as shipped code: the force-function tuple grows from four values to six, the powers are absent from `Tire`'s repr, and V1's fit procedure would have to move from `candidate.py` into `bicycle.fit`.
