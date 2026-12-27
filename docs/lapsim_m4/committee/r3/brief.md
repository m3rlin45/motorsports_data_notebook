# Round 3 (last): decision brief for the committee

Reports: `r2/exp-z1.md` to `exp-z6.md` (their headers were snapshotted and hashed before any run). The signed rule is
`r2/freeze-rule.md`. This round you decide; you may run nothing. Write `r3/<your name>.md`, at most 70 lines, with the five
answers below in order, a "Summary for the chair" of five lines on top. Do not read the other members' round-3 files before yours
is written. No held-out or chronological number exists yet, and none is shown to you before the freeze decision.

## What round 2 found (chair's reading; dispute any line)

- **Z1.** Load law and score-matched loss both help gentle turns and partly add: A-score gentle margin -0.053 +- 0.050 (shipped
  pooled +0.269, shipped score +0.055, A pooled +0.091). With the rear free it is not a candidate: rear grip 1.37 to 1.48 and
  58 / 145 / 454 fit-frame extremes at front grip +10%.
- **Z2.** A fixed rear grip from 1.8 to 2.5 removes every extreme at the fit and at +-10% on both frames; no type moves by 0.03
  between those values (K2 not fired); cost of 2.0 against the free fit +0.7 to +1.0% of objective and +0.039 on gentle. Rear
  stiffness with rear grip 2.0: objective within 0.85% from 30 to 130, lowest at 45 / 90 / 45; at 130 it is +0.26 / -0.50 / +0.33%
  against 35 (K3 not fired). Free fits under bounds of 150 land at 41.8 to 85.5 over three rotations and three seeds, all below 100.
  The decision rule gives rear stiffness 35.
- **Z3.** V1 (rear grip 2.0, rear stiffness 35): no bound, no extreme in 15 fits, 8 of 8 starts agree (ratio 0.06%, others 0.9%),
  margins -0.014 +- 0.056 / -0.198 +- 0.046 / -0.422 +- 0.042 / -0.824 +- 0.066 (gentle by rotation -0.19 / +0.10 / +0.12); seeds
  814 to 816: ratio range 0.20 / 0.15 / 0.12, sd of gentle RMSE 0.012 / 0.026 / 0.013. Five seeds: ratio range 0.34 / 0.17 / 0.31.
  Gentle steady bias still +0.06 / +0.64 / +0.55 (numerics's prediction of at most +0.35 missed). V2 does not determine the rear
  stiffness. V3 spins at front grip +10% in every fit: not a pass.
- **Z4.** Both exponents matter: (1, 0.5) keeps the braking slope (-2.5 to -2.7), is worse by 0.08 on three types and puts rear
  values on bounds; the kill did not fire, so #814's stiffness sentence has to change for this candidate. (0.6, 0.6) is the same
  within 0.03 in two rotations and spins in the third.
- **Z5.** No steady-law arm brings every setup inside both bias bounds; the fourth-power curve halves the gentle steady bias
  (+0.56 to +0.27) but validation's kill ("the curve fails them too") fired; steady data prefer a rear grip of 1.30 to 1.39, at or
  below the replay's wall, by 0.2 to 0.4% of RMSE.
- **Z6.** The load law as an opt-in in `bicycle.py` (`r2/exp-z6.patch`): defaults bit-identical, every #814 check passes at
  (1, 1) and (0.5, 0.5), the patched `simulate` equals the harness exactly.

## V1 against the signed rule (chair's table)

| Item | V1 |
|---|---|
| 2 bounds | holds, 15 of 15 fits |
| 3 extremes, nonfinite | none, both frames, fit and +-10%, 15 fits |
| 4 starts | all on tolerance; best three and all eight inside every spread; 8 of 8 within 1%; no screen in the candidate |
| 5 draws (814 to 816) | ratio range 0.20 / 0.15 / 0.12; sd gentle RMSE 0.012 / 0.026 / 0.013; sd of pooled margins at most 0.010. Reported: five seeds give 0.34 / 0.17 / 0.31 |
| 6 pinned branch | at 25 and 45 (Z2 ii): nothing on a bound, no extreme on either frame, two starts equal to 0.00002; pooled gentle margin +0.014 and -0.027 (35: -0.014), by rotation -0.17 / +0.14 / +0.14 at 25; other types below zero. **"Z2's rigid-rear kill has not fired": question 1** |
| 7 margins | plus two se: +0.098 / -0.106 / -0.339 / -0.692; every rotation mean at most +0.25; near limit and direction change below the formula by over two se |
| 8 #814 checks | pass (Z6) |
| Variant rule | Z2(i) flat and no extreme at 2.0: rear grip fixed at 2.0. Profile at 130 under 0.5% above the lowest and (iii) not below 81 everywhere: rear stiffness 35. So V1 |

## Questions

1. **K4.** The slate's kill reads "a free fit above 100 or above twice a front stiffness in two or more rotations". Facts:
   validation's proposal ran one fit per rotation (seed 814); the chair's slate added seeds 815 and 816; the experimenter's frozen
   header fixed "a rotation holds only if all three seeds hold". Seed 814 alone: above twice the lowest front stiffness in rotation 2
   only (2.27). All seeds: one fit above in each rotation (2.16, 2.27, 2.008); none above 100. On the fixed-stiffness profile the
   front stiffnesses follow the rear (rear over lowest front 1.5 at 35, 1.9 at 60, 2.3 at 90), and K3, the same question asked of the
   objective, did not fire. The signed rule says a fired rigid-rear kill means no candidate and overrides "otherwise 35".
   Rule on it: FIRED or NOT FIRED, with your reason. How I will apply your answers: the kill is recorded as fired unless all three
   of you, its author included, independently rule that the all-seeds reading is not the kill as designed. A split means fired.
   Whatever you rule, the fact that three of nine free fits passed twice the front stiffness is recorded on the issue.
2. **The table.** Any line you dispute, with the number.
3. **Decision.** One of: FREEZE V1 as defined in `r3/candidate-draft.md`; NO CANDIDATE; REPAIR (one named change with a
   mechanism, its prediction and kill, to be run once with the whole rule rerun; there is no round after it).
   If you rule K4 fired, FREEZE is not available to you.
4. **Prediction.** Your predicted held-out margin per turn type for the frozen candidate (the rule's default is the development
   margin: -0.014 / -0.198 / -0.422 / -0.824), and one sentence on what result would surprise you.
5. **For the record.** What is established and what is still unexplained (the gentle steady bias of +0.55 to +0.64 in rotations
   2 and 3; the rear stiffness the data cannot place; the steady data's preference for a rear grip below the wall). At most three
   hypotheses for a later cycle, one line each, not to be run now. The owner's decisions the candidate needs, as you see them.
