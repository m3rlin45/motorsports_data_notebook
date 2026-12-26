# Round 3: m4-validation

## Summary for the chair
- **Q1: FIRED.** The all-seeds reading is the only one written before the runs, and I let it stand twice.
- **Q2:** no number in the table is wrong; item 6's last clause fails by Q1; the other notes are additions.
- **Q3: NO CANDIDATE.** V1 held every other item of the signed rule. I know no repair with a mechanism of its own.
- **Q4 (only if a freeze is recorded against my ruling):** gentle +0.02, medium -0.20, near limit -0.42, direction change -0.82.
- **Q5:** V1's gentle result is an RMSE result; the steady over-response stays, and the data cannot place the rear axle.

## 1. K4: FIRED
- My design (r2 memo, P2): one fit per rotation on the standard draw, kill if rear stiffness ends "above 100, or above twice a front
  stiffness, in two or more rotations". On seed 814 alone that does not fire (rotation 2 only, 2.27).
- What was registered: the slate put (iii) on seeds 814 to 816 under the same kill text. I reviewed that draft and wrote that the
  rest of Z2 was correct. I asked that this kill override "otherwise 35"; clarification (c), adopted at my request, names no seed.
  The experimenter froze "a rotation holds only if all three seeds hold" before any run.
- So the only reading fixed before the data is the all-seeds one. It fires in three rotations (2.16, 2.27, 2.008); rotations 1 and 2
  suffice without the 0.4% case. NOT FIRED would need "judged on seed 814" or "each seed separately", and neither is in any text
  from before the runs. K3, the profile and the size of the excess were seen after the runs: not used here (section 5).

## 2. The table
No line has a wrong number (checked against exp-z1 to exp-z6 and `z2/analysis.txt`). Disputed or missing:
- **Item 6, pinned branch:** fails on its last clause (section 1). The other clauses hold; margin plus two se at 25 and 45: gentle
  at most +0.138 and +0.097, medium -0.074 and -0.093, near limit -0.320 and -0.315, direction change -0.659 and -0.693.
- **My Z2 prediction missed three clauses** (not in the brief): objective at rear grip 2.0 within 1% of the free fit (+1.01% in
  rotation 3); margins within 0.03 of the free fit's (gentle +0.039 +- 0.008); rear stiffness under twice every front stiffness in 3
  of 3 (2 of 3 on seed 814). The fixed rear grip has a measured price on gentle turns.
- **Z5:** 5 of 12 arms ran. My prediction was not met and my kill fired: neither type weights nor the fourth-power curve brings
  every setup inside both bias bounds.
- **Item 7:** correct. Gentle is - / + / + by rotation in every variant and seed; V1's gentle check RMSE is 1.163 / 1.198 / 1.076
  against the formula's 1.355 / 1.099 / 0.956, so rotation 1's dates carry the pooled result.
- **Item 1, if a freeze is recorded:** hash `data/candidate.py` and `data/harness.py` too. The scored fits come from them; Z6's
  patch leaves `bicycle.fit` on the shipped law.

## 3. Decision: NO CANDIDATE
- The signed rule says a fired rigid-rear kill means no candidate and overrides "otherwise 35".
- No REPAIR. Changing the kill's seed reading or threshold now would move a gate, and I know no model change that lets the data
  place the rear stiffness in one run.
- For #1137: V1 held items 2 to 5, 7 and 8 and the other clauses of item 6. What stopped it: three of nine free fits at 2.16, 2.27
  and 2.008 times the lowest front stiffness, none above 100.

## 4. Prediction (conditional on a freeze recorded against this ruling)
- Gentle +0.02 (-0.08, +0.12), medium -0.20 (-0.28, -0.12), near limit -0.42 (-0.49, -0.35), direction change -0.82 (-0.94, -0.71).
- Basis: development margins; the brackets are two se at 38 dates. Gentle carries an allowance of +0.03, not a measured offset: the
  published stable fit scored +0.31 held-out, the shipped law +0.25 to +0.27 on development dates.
- Surprise: a gentle margin above +0.15; or the 11 reserved dates above the 27 development dates by more than 0.21 on gentle (two se
  of that difference); or an extreme or bound in any stage-1 fold.

## 5. For the record
**Established (development turns).**
- The load law and the score-matched loss each lower gentle check RMSE (-0.178 and -0.214 against shipped-pooled); together -0.322.
- With the rear free the score loss pushes rear grip to 1.37 to 1.48 and gives 657 fit-frame extremes at front grip +10%. A fixed
  rear grip from 1.8 to 2.5 gives none, and no margin moves by 0.03.
- The objective does not place the rear stiffness (within 0.85% from 30 to 130; free fits 41.8 to 85.5 by draw) and does not pull it
  rigid (130 against 35: +0.26 / -0.50 / +0.33%).
- A fact about my kill, not a reason to unfire it: K4 read the location of a parameter the objective does not hold, and the front
  stiffnesses follow the rear (ratio 1.5 at 35, 2.3 at 90).
**Unexplained.**
- Gentle steady bias of +0.64 and +0.55 in rotations 2 and 3 under V1 (formula +0.17 and +0.09). Weights, curve and rear grip each
  leave it; setup B is positive in all 15 cells of Z5.
- Steady data prefer a rear grip of 1.30 to 1.39, at or under the wall (1.38): steady law and braking stability disagree.
**For a later cycle (not now).**
1. The gentle over-response is a low-g gain that varies with speed or setup, not a curve shape.
2. The braking model overstates the rear's demand (hard friction circle, fixed split under recorded speed).
3. A rule, not a hypothesis: judge "rigid rear" on the objective's profile, with the seed reading written by the kill's author.
**Owner's decisions.** Whether "no candidate" stands or V1 goes to a new cycle registered in advance. If V1 is ever shipped: both
load exponents (#814's stiffness sentence and the grip rule); rear grip and rear stiffness fixed, not fitted; the loss; the draw
(476 / 476 / 468 turns), 200 evaluations and the start grid; the powers recorded outside `Tire`'s repr (Z6).
