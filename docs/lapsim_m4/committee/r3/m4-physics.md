# Round 3: m4-physics

## Summary for the chair

1. **K4: FIRED.** Every text written before the runs reads all seeds, and three of nine free fits are above twice the lowest front stiffness, one in each rotation (2.16, 2.27, 2.008).
2. **Table:** item 6's last clause fails under my ruling; no other line disputed. One number in the Z5 summary is not like for like.
3. **Decision: NO CANDIDATE.** My ruling closes FREEZE, and I know no repair with a tested mechanism.
4. **Prediction, if a read of V1 is ever authorized:** +0.03 / -0.17 / -0.38 / -0.78 (gentle / medium / near limit / direction change).
5. **For the record:** V1 meets items 2 to 5, 7 and 8, and item 6 apart from its kill clause. The threshold that fired measures setup C's understeer, not a rigid rear. That is for the owner to weigh, not a reason to un-fire it.

## 1. K4: FIRED

- The question is whether the all-seeds reading is the kill as designed. The texts written before the runs all read all seeds:
  - the final slate gives Z2(iii) seeds 814 to 816 and words the kill "a free fit above 100 or above twice a front stiffness in two or more rotations";
  - Z2's header, frozen before any run, fixes "a rotation holds only if all three seeds hold";
  - the signed rule, clarification (c), written before any result was read, repeats the slate's wording and says the kill overrides "otherwise 35".
- Only the author's round-2 proposal had one fit per rotation. The slate replaced it, and I raised no objection to the kill in my objections or my signature. Choosing seed 814 alone now would be choosing, after the result, the one reading that passes, and I have a stake in V1. A threshold missed by 0.4% (2.008) is missed.
- **Physics for the record, not part of the ruling.** Derived, and checked against `r2/z2/tables/part_ii_profile.csv`: along the profile, rear over front for setup C equals 1 + rear stiffness x K / (57.3 x ratio), where K is setup C's understeer at the steering wheel.
  - K stays at 12.1 to 13.7 deg/g from rear 25 to 45 in all three rotations. The identity then gives 1.47 / 1.8 / 2.2 / 2.8 at 35 / 60 / 90 / 130, against Z2's 1.47 to 1.54 / 1.82 to 1.94 / 2.24 to 2.43 / 2.81 to 3.10.
  - So "above twice a front stiffness" means "rear stiffness above 65 to 74 per radian". That is tighter than the same kill's 100 and the rule's 81, and it is set by setup C's understeer.
  - The direct signs of a rigid rear are absent. K3 did not fire (+0.26 / -0.50 / +0.33% at 130 against 35). All nine free fits are interior and under 100. Near limit and direction change sit 0.42 and 0.82 below the formula.
  - I read the clause as a mis-specified threshold. That belongs in the record for the owner and a later cycle; it does not change what was written before the runs.

## 2. The table

Item 6's last clause ("Z2's rigid-rear kill has not fired") is answered by question 1 and fails under my ruling. No other line disputed. Notes:
- **Item 6, the rest.** Z2(ii) ran with the front-stiffness bound at 150 and V1's is 45. In the profile table the highest front stiffness is 36.8 at rear 45 and 22.5 at rear 25, so nothing is near V1's bounds and the verdicts carry over.
- **Item 8.** I read Z6 and its check output in full and agree. At constant speed on the flat the law is the shipped one, so the cases that test it are the ones that move load (speed swing, climb).
- **Z5 summary line.** "+0.56 to +0.27" compares pooled tanh with the balanced fourth-power curve. With balanced weights on both sides it is +0.46 to +0.27.
- **Rear stiffness 35** lies below all nine free fits (41.8 to 85.5) and below the profile's lowest points (45 / 90 / 45). It costs 0.02 / 0.52 / 0.04% of objective, and a stiffer rear would lower the gentle margin (-0.014 at 35, -0.027 at 45, -0.053 at 130). The pinned value does not flatter gentle turns.

## 3. Decision: NO CANDIDATE

- It follows from the ruling. A repair must move the failed item, which means placing the rear stiffness, and nothing in Z1 to Z6 tested a change that does.
- Z2's exploratory trend (fitted delay 0.046 to 0.060 s at rear 20, 0.083 to 0.098 s at 130) supports reading rear stiffness and delay as one lag. Separating them needs an independent measurement, not one more run.
- Restating the threshold so that V1 passes would be moving a gate (AGENTS.md). A repair aimed at the gentle steady bias would be new work.
- To record beside the decision: V1 as defined in `r3/candidate-draft.md` meets items 2 to 5, 7 and 8 of the signed rule on development turns, and item 6 apart from its kill clause. The only clause against it is K4 on the all-seeds reading.

## 4. Prediction (conditional: only if the owner authorizes a read of V1)

- Gentle +0.03, medium -0.17, near limit -0.38, direction change -0.78, against the default -0.014 / -0.198 / -0.422 / -0.824.
- Why above the default: the pooled gentle mean is carried by rotation 1 (-0.19 / +0.10 / +0.12), where the formula is weak on gentle turns (RMSE 1.355 against 1.099 and 0.956). The exponent and the loss were chosen on these dates, and the loss was not chosen blind.
- What would surprise me: a gentle margin above +0.15 on the 38 dates, a medium margin above zero, or any extreme on held-out turns. On the 11 reserved dates alone a gentle margin anywhere from -0.20 to +0.25 would not (standard error near 0.12).

## 5. For the record

**Established on development turns.**
- Both exponents matter. Wall 1.92 to 1.38; braking slope -3.3 to -3.6 down to -0.6 to -1.0; (1, 0.5) keeps the slope at -2.5 to -2.7 and is 0.08 worse on three types.
- The yaw loss does not place the rear axle. A free rear grip goes to the wall (1.37 to 1.48) and spins at front grip +10% in every fit; any fixed value from 1.8 to 2.5 gives the same margins within 0.03. Rear stiffness moves the objective by under 0.85% from 30 to 130.
- The score-matched loss lowers gentle check RMSE by 0.144 +/- 0.025 under the new law, in three of three rotations.

**Where I was wrong in round 2.**
- My Z5 prediction was not met in either arm, and its kill was at the edge. A rear grip tied to the front lowered the mean gentle bias by 49% (A) and 43% (B), but the law's RMSE rose 0.1 to 0.6% where I predicted a fall of 1%. A free rear grip gave 20% and 22%.
- So the rear-grip shape is part of the gentle excess, not its cause. V3, my variant, is not a pass, as I expected in my objections.

**Still unexplained.**
- The gentle steady bias (+0.64 and +0.55 in rotations 2 and 3). It is in the steady law without any replay, under every weighting, curve and rear grip tried, and setup B is positive in all 15 cells of Z5. The load law and the loss each removed part of it (replay bias +0.43 / +0.99 / +0.81 down to +0.06 / +0.64 / +0.55); none of the changes tried removes it.
- The rear stiffness (above), and the rear grip: the steady data prefer 1.30 to 1.39, and the replay needs 1.8 or more. Derived: with a grip exponent of 0.5, a rear grip of 2.0 is an effective coefficient of about 2.5 at the rear load of a 1 g stop. It is not a tire value.

**Hypotheses for a later cycle (not to be run now).**
1. The gentle excess is on-centre steering: less road-wheel angle per steering-wheel angle at small angles. Test: steady-law residual against steering angle at fixed lateral g.
2. The gentle excess is a per-session zero or yaw-scale leftover from #813. Test: gentle steady bias split by turn direction within each session.
3. The rear wall comes from the inferred effort: d(speed)/dt charges the tires with more braking than they carried in those windows (the split, drag and smoothing are already ruled out by X1). Test: pedal mode with recorded brake pressure on the same windows.

**Owner's decisions, as I see them.**
- The load law, both exponents: #814's stiffness sentence changes, the four-wheel gap (0.17 against 0.01 deg/s) must be measured again for M5, and a swapped-in force function receives six tire values instead of four.
- Rear grip and rear stiffness pinned instead of fitted (#814's settings table), with rear grip 2.0 understood as an effective value.
- The loss, 40 turns per cell, 200 evaluations and the start grid.
- Whether K4's twice-the-front clause was the right test, and whether V1 should be read although the committee did not freeze it.
