# Round 3 decision (chair's record)

**Outcome: no candidate.** All three members ruled independently (`r3/m4-numerics.md`, `r3/m4-physics.md`, `r3/m4-validation.md`)
that Z2's rigid-rear kill K4 fired on the only reading written before the runs (all seeds: three of nine free fits at 2.16, 2.27
and 2.008 times the lowest front stiffness, one in each rotation; none above 100 per radian). The signed rule
(`r2/freeze-rule.md`, clarification c) says a fired rigid-rear kill means no candidate and overrides "otherwise 35".
No member proposed a repair that one run could test. Nothing was frozen, so the held-out read and the chronological check
were not made: no held-out or chronological score of any committee variant exists.

**What stands beside the decision.** V1 (`r3/candidate-draft.md`) met every other item of the signed rule on development turns:
items 2 to 5 (seeds 814 to 816), 7 and 8, and item 6 apart from the kill clause. All three members also record that the clause
that fired is a poor test of a rigid rear: along the fixed-stiffness profile the front stiffnesses follow the rear, so "twice a
front stiffness" is "rear stiffness above about 65 to 74 per radian"; the objective does not pull the rear rigid (130 against 35:
+0.26 / -0.50 / +0.33%; K3 not fired). None of them treats that as a ground to un-fire it.

**Predictions on file if the owner authorises a read of V1** (gentle / medium / near limit / direction change, model minus formula):
numerics +0.04 / -0.23 / -0.39 / -0.75 (its memo as last saved, 18:04 UTC); physics +0.03 / -0.17 / -0.38 / -0.78; validation +0.02 / -0.20 / -0.42 / -0.82.
A gentle margin above +0.15 to +0.17, or any extreme or bound in a fold's fit, would surprise all three.

**Owner's decisions.** (1) Whether "no candidate" stands, or V1 gets its single held-out read with K4's firing on record, or a new
cycle registered in advance. (2) If V1 is ever shipped: both load exponents (changes #814's stiffness sentence; the four-wheel
gap must be measured again for M5), rear grip 2.0 and rear stiffness 35 fixed instead of fitted, the score-matched loss, 40 turns
per cell, 200 evaluations, the start grid, and the fit procedure moved into `bicycle.fit`.

**State kept for a later read.** `r3/hashes.sha256` holds the hashes of the candidate draft, the patch, `data/candidate.py`,
`data/harness.py` and the signed rule as they stood at the decision. The chair's scripts for stage 1, stage 2 and the chronological
check are written and unrun (`chair_stage1.py`, `chair_stage2.py`, `chair_chrono.py`); the chronological blocks are built and their
turn table matches the handoff's hash (2,983 turns, 619,212 fixes).
