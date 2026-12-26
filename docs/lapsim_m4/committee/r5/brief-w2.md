# W2: the slide rule in closed form (6 workers; experimenter m4-w2, worktree m4-y4)

Read `r4/experimenter-brief.md` (common rules; use `r5/` paths and `r5/w2/` for scratch), `cycle2.md`, `r5/slate.md`, then
`r4/exp-y3.md` in full (the hold you build on; its code and saved simulations are in `r4/y3/`, read-only for you: import or copy,
do not edit) and the summaries of `r4/exp-y2.md` and `r4/exp-y7.md`.

**Question.** Can the recognition of a slide and the hold be written as a rule with a handful of fitted numbers, with no learner and
no bank, grade, position, time in window or setup period, and keep A0's gain?

**Governing texts (their wording governs; quote predictions and kills word for word in your header).**
- `r5/m4-numerics.md` section 5 "E1": the rule of at most six fitted numbers (trigger, value, release), its prediction, and its
  kill, which is judged paired against A0 on seeds 814 to 816. Arm name: **RN**.
- `r5/m4-physics.md` section 3 "E2", arm R: its rule of at most five thresholds with Y3's release, prediction and kill for "a rule
  is enough". Arm name: **RP**.
- `r5/m4-validation.md` section 4 "E2", arm R0: the flag's own test with V1's held rate in place of the gyro, one fitted length,
  with its prediction. Arm name: **R0**.

**Do.** No fit of the two-wheel model: V1's saved fits and Y3's saved simulations. Thresholds from each rotation's fit dates only.
Reproduce V1's row and Y3's A0 row on seed 814 first (known answers: 17.2 / ... / 40.4 and 16.1 / ... / 35.9). Then the three arms on
seed 814; seeds 815 and 816 for every arm (numerics's kill needs them for RN; run them for RP and R0 too unless its own kill fired).
Report per slate ruling 9: a circuit-unseen run, a truncation test, holds in gripping turns by rotation and pooled.

**Deliver.** Rows against V1 and against A0 (paired, bootstrap over dates) for RN, RP, R0; each author's prediction and kill as
fired or not; the fitted numbers by rotation and seed; what each rule misses that A0's trees catch. These are conditional candidate
arms (owner's rulings pending). Report `r5/exp-w2.md`.
