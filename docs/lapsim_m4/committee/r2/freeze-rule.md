# Freeze rule (one text, to be signed by the committee before any round-2 result is read)

The three round-2 memos each wrote a freeze rule. They agree in substance and differ in thresholds. The chair's proposal is the
union: where they differ, the strictest reading applies, so a candidate that passes this text passes each member's rule. Written
at 17:20 UTC on 2026-12-25, while the Z1 to Z5 report files held only their frozen headers (hashes in `chair_only/r2-headers/`).
Disclosure: the chair has seen one result, the self-test of `candidate.py` on rotation 1, seed 814 (V1: no extreme, nothing on a
bound, 8 of 8 starts agree, gentle margin -0.19; everything free: 58 and 49 extremes at front grip +10%).

All items are on development turns, three rotations, 40 turns per cell, and must all hold.

1. **Written first.** `r3/candidate.md` (every element, seeds included) and the patch to `bicycle.py` are written and hashed
   before the held-out read.
2. **Bounds.** No fitted parameter within 0.5% of a bound in any selected fit (every rotation, every seed).
3. **Extremes.** None, on the fit frame and on the check frame, at the fit and with ratio or front grip multiplied by 0.9 or 1.1,
   in every rotation and every seed. No nonfinite value. One extreme anywhere is "not a pass" (the charter governs; the
   "two or more rotations" reading in Z2 is reported only).
4. **Starts.** No selected start stopped at the budget. The best three agree within 1% in objective, 1% in ratio, 3% in every
   other parameter and 0.010 s in delay. No start within 1% of the best objective lies outside that spread. At least 4 of 8
   starts are within 1% of the best. If the candidate has a selection screen, it changes no choice.
5. **Draws.** Over seeds 814 to 816 in each rotation (five seeds are reported where run): items 2 to 4 hold for every seed; ratio
   range at most 0.3; sd of gentle check RMSE at most 0.03 deg/s; sd of each type's pooled margin at most 0.035 deg/s.
6. **Rear not rigid.** Rear stiffness, if fitted: below 81 per radian and below twice every setup's front stiffness, in every
   rotation and seed, and the Z2(ii) profile is not still falling at 130. If pinned at 35: items 2, 3, 4 and 7 give the same
   verdicts at 25 and at 45 (seed 814).
7. **Margins.** For each of the four types, model minus formula per date, pooled over the 27 check dates: mean plus two standard
   errors at most +0.25. Also: the mean is at most +0.25 in at least two of the three rotations, and no rotation has its mean minus
   two of its own standard errors above +0.25. Near-limit and direction-change pooled margins are below zero by more than two
   standard errors (not the formula again). Signs by rotation are reported.
8. **#814's checks at the candidate's options** (Z6): match with M3 at 1e-9 with no steering, mirror symmetry, forces add up and
   stay inside their limits, finite motion at full steering with full brake or throttle, no leak of measured motion, both
   hand-over swaps, steady turn within 0.1% of its exact solution, step halving. The patched `bicycle.simulate` reproduces the
   harness within 1e-9 deg/s.

**Which variant.** Decided by rules already on the slate, in this order, with no reference to margins among passing variants:
- Rear stiffness is fitted (V2's form, with the upper bound that Z2(iii) used) only if Z2(ii)'s objective at 20 and at 130 is each
  at least 0.5% above the profile's lowest in every rotation and Z2(iii) lands below 81 in every rotation and seed. Otherwise 35.
- Rear grip is fixed at 2.0 if Z2(i) is flat (no type moves more than 0.05 between 1.8 and 2.2) and no extreme occurs at 2.0.
  V3 (rear grip fitted) is the candidate only if the fixed-grip variant fails this text and V3 passes every item on every seed.
- If the chosen variant fails any item, there is no second choice by margin: round 3 either repairs the failing item by a
  change with a mechanism and reruns the whole rule, or records "no candidate".

**The held-out read** (validation's two stages, physics's item 9).
- Stage 1, no scores opened: the chair fits the nine outer folds with the frozen procedure and checks items 2, 3 (training turns
  only), 4 and 6 on all nine. Any failure: no read; "no candidate" is recorded.
- The committee's predicted held-out margin per type is the development margin of item 7, written before stage 2.
- Stage 2, once: per type on all 38 dates as the published score defines it, with the same table for the 11 reserved dates
  (folds 5 and 9) and the 27 development dates, per-date paired standard errors, extremes and nonfinite counts on held-out turns.
  Labelled exploratory (all 38 dates were used to diagnose the failure; the score-matched loss was not chosen blind). A failed
  read is recorded as failed. No retune and no second read of the same candidate.
- Then the chronological check as the handoff README specifies, by the chair only, descriptive, with validation's red flags.

## Clarifications adopted from the three signatures (written before any round-2 result was read; with these the rule is signed)

Signatures: `r2/freeze-sign-m4-numerics.md`, `freeze-sign-m4-physics.md`, `freeze-sign-m4-validation.md`. All three agree with
every threshold and accept the per-rotation clauses of item 7. Their points, all adopted:

- **Item 4.** The delay is judged by 0.010 s only, not also by 3%.
- **Item 5.** The sd of a type's margin is taken over seeds of the 27-date pooled margin (one value per seed).
- **Item 6, fitted branch.** "Not still falling at 130" means: the Z2(ii) objective at 130 is at least 0.5% above the profile's lowest.
- **Item 6, pinned branch.** Judged from Z2(ii)'s points at 25 and 45 (two chained starts each): items 2, 3 and 7 give the same
  verdicts as at 35, and the two starts agree within item 4's spreads. And Z2's rigid-rear kill has not fired.
- **Open cases of the variant rule.** (a) Z2(i) not flat: a fixed rear grip is a tuning knob and is not used; V3 is the candidate only
  if it passes every item on every seed, otherwise there is no candidate from round 2. (b) The fitted-stiffness variant is chosen
  by Z2's rule but fails item 4 or 6: 35 follows. (c) Z2's rigid-rear kill fires (objective at 130 more than 1.5% below the
  objective at 35 in two rotations, or a free fit above 100 or above twice a front stiffness in two or more rotations): no
  candidate; the kill overrides "otherwise 35".
- **Stage 1.** With rear stiffness pinned, the nine outer folds are not refitted at 25 and 45.
