# Round 2 memo: validation design and measurement (m4-validation)

## Summary for the chair

- **H1:** the brake split is killed (7.1% of extremes removed against my 80%). The description stands: spins are braking windows with a large speed drop.
- **H2:** a steady-state error, yes; both my tests failed, and low front grip is not spin avoidance.
- **H3:** partly met (gentle sd over 96-turn draws 0.079 against 0.10); small from 240 turns up.
- **H4:** confirmed, but worth about 0.03 deg/s.
- **H5:** confirmed (per-date sd 0.35 to 0.50).

No candidate is ready. The best arm, load exponents 0.5 ("A"), misses three "not a pass" items: rear stiffness on its bound in rotation 2, three check-turn extremes at front grip +10% in rotation 1, and a gentle margin plus two standard errors of +0.253.

Proposals, ranked:
1. Load law crossed with the score-matched loss on three rotations, plus the whole provisional candidate as a rehearsal of the freeze rule.
2. A rear-axle rule: rear grip fixed before the fit, stiffness bound raised, flatness check.
3. Only if 1 misses on gentle turns: a no-simulation test of whether the tanh curve is the limit.

The freeze rule has numeric thresholds and a two-stage held-out read.

Everything here is read from `r1/exp-x1.md` to `exp-x5.md` and `data/harness.py`. I ran nothing. "Margin" is model minus formula yaw RMSE per date, averaged over the 27 check dates of the three rotations; "se" is its standard error over dates. "A" is the arm with stiffness and grip proportional to load to the power 0.5.

## 1. Verdicts on my round-1 hypotheses

| Hypothesis | Verdict | Numbers |
|---|---|---|
| H1, description: spins are braking windows with a large speed drop | Confirmed | X1 at rear grip 1.5: 6 / 70 / 129 / 351 extremes in the 0-10 / 10-15 / 15-20 / over-20 m/s bins (3,973 / 802 / 450 / 449 turns). Every front-grip +10% extreme in X1 to X5 is a braking window losing over 15 m/s |
| H1, cause: the 65/35 split | **Killed. I was wrong** | Split by load removes 7.1% in windows losing over 15 m/s (480 to 446); I predicted 80%. Wall 1.92 to 1.86. The load law moves it to 1.38 with no extreme at 1.5 |
| H1: rear grip has no upper limit in the data | Confirmed under the shipped law | Profile still falling at 8 in all six runs (0.3 to 1.8% below 2.0) |
| H2: the gentle miss is a steady-state error | Confirmed as a description | Law-only fit leaves +0.30 / +0.71 / +0.66 deg/s gentle bias by rotation; the control's replay has +0.43 / +0.99 / +0.81 |
| H2: the family does not force it | **Killed as tested** | X3(a): no setup inside 0.3 (gentle) and 0.5 (near limit) together; front grips 1.14 to 1.30 against my 1.30 / 1.41 / 1.41. The fit was pooled, with gentle 7 to 12% of samples; that limits the kill, it does not rescue the claim |
| H2, conjecture: front grip is low to avoid spins | **Killed** | X3(c): leaving out 551 to 661 heavy-braking windows changes neither front grip nor gentle bias; X3(a) gets the same low front grips with no simulation |
| H3: gentle result within draw noise at 96 turns | Partly met | sd of gentle check RMSE 0.079 (95% interval 0.047 to 0.227) against 0.10 predicted and 0.05 to kill; ratio range 1.23. At 476 turns: 0.022 pooled, 0.013 score-matched |
| H3: loss flat along the ratio | Confirmed | X3(b): +0.2 to +1.3% loss from ratio 14 to 15.5 |
| H4: setups need different delays | Confirmed, small | Best delay A minus C 0.08 / 0.12 / 0.10 s. One delay per installation: A's training RMSE down 1.3 to 2.9%, check RMSE down 0.03 on two types, bounds and gentle unchanged. B and C differ as much as A and B |
| H5: gate resolution | Confirmed | Per-date sd of the gentle margin 0.41 / 0.50 / 0.35; se 0.073 to 0.087 on 27 dates |

Reports I read with care:
- **X4** is rotation 1 only, where the control's gentle margin is already +0.03 (against +0.41 and +0.37 in rotations 2 and 3). Its draws share 31% of turns and it ran under the shipped law. The portable number is score-matched minus control, -0.166 (se 0.055) on gentle, not the margin below the formula.
- **X2 and the others** pool three rotations whose fit dates overlap, so the three are not independent runs. Rotation 3 is the odd one in every report (near-tied second basins).
- **X1 stage 1** used parameters fitted under the shipped law; X2's slices at A's own fits agree with it (no extreme from 1.4 or 1.5 up). **X5(ii)** used two starts per profile point.
- The formula's own gentle RMSE differs by rotation (1.355 / 1.098 / 0.956), so per-rotation margins mostly reflect the formula. Use the 27-date pooled margin.

## 2. What the evidence now says

**(a) Spins and start dependence.**
- Established: a simulated spin needs a braking window with a large speed drop and a rear grip below a wall. The wall is set by the load law (1.92 shipped, 1.38 under A, at one common parameter set), not by the brake split, drag or noise in the inferred effort.
- Established: the starts that end elsewhere or run out of budget are the four that begin at rear grip 1.6, below the shipped wall (X1, X4). The evaluation budget changed no selected fit (11 of 11 in X4). Under A all 8 starts agree in all three rotations.
- Conjecture: why the car itself tolerates this (tire load sensitivity, driver correction). An exponent of 0.5 is an effective axle property, not a tire measurement.

**(b) Bounds.**
- Established, shipped law: rear grip sits at 2.0 in every fit because the loss has a cliff below and keeps falling slowly above. Rear stiffness sits at 45 because the loss falls another 1.5 to 4.2% out to 130 to 250 and is flat there. Neither is an estimate.
- Established, under A: rear grip is interior (1.54 / 1.53 / 1.80) and the loss rises 0.7 to 1.4% from 2.0 to 3.0. Rear stiffness is 35.0 / 45.0 (bound) / 26.9.
- Observed, not a law: a free, interior rear grip tends to land near the cliff edge of its own training turns, and then does not reliably survive front grip +10%. Extremes at +10%: A rotation 1 (rear grip 1.54) 3 on check turns; fitted exponent, rotation 3 (1.41) 364; A plus split, rotation 1 (1.50) 24; two-stage fit under A, rotation 3 (1.52) 14; shipped law in X5 rotation 3 at rear stiffness 130 to 250 (1.72 to 1.84) 13 to 41. Counter-cases: A rotation 2 (1.53) and rotation 3 (1.80) have none on either frame. The same rear grip gives both outcomes, so rear grip alone does not decide it: A's ridge point (rear grip 1.5, rear stiffness 25) has 31 / 6 / 234, which points to stiffness as well.
- Not known: whether rear stiffness settles under A with more turns, another loss or a wider bound.

**(c) Gentle turns.**
- Established: the over-response is in the steady law. Steady samples put the ratio at 15.7 to 15.9; replay fits choose 14.0 to 14.6. Gentle check RMSE is lowest at ratio 15.5 to 16, but the gentle steady bias only reaches zero near 18, so the ratio alone does not close it.
- Established: two changes lower the gentle margin. A: +0.245 to +0.107 (se 0.073). The score-matched loss: -0.166 against the control, at a cost of +0.13 near limit and +0.20 direction change (rotation 1, shipped law). Under A the gentle steady bias is still +0.42 / +0.75 / +0.35 for setups A / B / C.
- Ruled out as causes: heavy-braking windows, the brake split, timing (0.01 deg/s), and the draw from 240 turns up.
- Conjecture: the remainder is the tanh curve's shape, or something the two-wheel model lacks.

## 3. Round-2 proposals, ranked

### P1. Load law crossed with a loss that mirrors the score, as a rehearsal of the freeze rule
1. **Claim.** The load law and the loss correct different errors and their gains add, enough to bring gentle inside the freeze rule without losing the other three types.
2. **Mechanism.** Checked in the reports: A removes the braking trend and improves all four types (-0.11 to -0.21, same sign in 3 of 3). The score-matched loss moves the fit along the flat ratio direction (ratio 14.3 to 15.15) and improves gentle by 0.166. Conjecture: the second gain is smaller under A, whose free ratio is already 15.05.
3. **Prediction.** Under A with the score-matched loss, pooled over 27 check dates: gentle margin at most +0.06 (so at most +0.21 with two se); gentle lower than under A-pooled in 3 of 3 rotations by at least 0.04; near-limit and direction-change margins rise by under 0.15 against A-pooled and stay below zero by more than two se.
4. **Test.** All three rotations, `h.draw(fit_df, 40, 814)`, 8 stable starts, `max_nfev` 200. Arms: shipped-pooled (control on this draw), shipped-score-matched, A-pooled, A-score-matched. Score-matched loss exactly as X4 defined it (labels = date and kind, weight 1 / dates having that kind). A fifth arm is the whole provisional candidate of section 4: A, score-matched loss, rear grip fixed at 2.0, stiffness bounds at 150, starts as in P2; it is judged on every item of the freeze rule in section 5, with draw seeds 815 to 818 added in every rotation. Without it round 3 would see the combination for the first time with no round left. Harness: nothing to add. About 27 fits; X4's 28 took 52 minutes on 8 processes.
5. **Kill.** A-score-matched minus A-pooled on gentle is above -0.02; or near-limit or direction-change margin plus two se exceeds +0.25; or sd over seeds of any type's margin exceeds 0.035 deg/s.
6. **If true.** The loss and turn count become part of the candidate. #814 does not specify the loss; 96 turns and 36 evaluations are shipped values, so the owner confirms. In the four free-rear arms bounds and extremes are expected to fail still; the fifth arm and P2 are there for that.

### P2. A rule for the rear axle that is fixed before the fit
1. **Claim.** A fit with a free rear grip does not reliably clear the front-grip +10% check (under A it fails in 1 of 3 rotations), because nothing in the loss keeps rear grip away from the spin cliff; a rear grip set by rule above the cliff clears it every time, and the result is flat in that constant.
2. **Mechanism.** Checked: the cases and counter-cases in section 2(b). Under A the loss slope above the cliff is small (2.0 costs +1.1 / +0.5 / +0.2% without a refit). Conjecture: with rear grip fixed above the cliff, rear stiffness becomes interior once its bound is out of the way.
3. **Prediction.** Under A with rear grip fixed at 2.0: no extreme at the fit or with ratio or front grip changed by 10%, on fit and check frames, in 3 of 3 rotations; training loss within 1% of A's; all four margins within 0.03 of A's, and within 0.03 of each other for rear grip 1.8, 2.0 and 2.2. With both stiffness bounds at 150: rear stiffness under 100 and under twice every setup's front stiffness in 3 of 3.
4. **Test.** Three rotations, standard fit under A (240 turns, pooled loss), so it can run beside P1. Arms through `expand`: rear grip fixed at 1.8, 2.0, 2.2; then at 2.0 with `upper` raised to 150 for the four stiffnesses. With rear grip fixed the stable grid has only four distinct starts; replace its rear-grip axis by delay 0.05 and 0.10 s to keep eight (#814 asks for at least eight). Harness: nothing to add. About 12 fits.
5. **Kill.** Any 10% extreme with rear grip at 2.0 in two or more rotations; or a margin moves by more than 0.05 between 1.8 and 2.2 (then the choice is a tuning knob); or rear stiffness ends above 100, or above twice a front stiffness, in two or more rotations (then there is no interior, non-rigid rear under this law, and no candidate).
6. **If true.** Rear grip is fixed, not fitted. That changes #814's settings table: owner's decision. The value is set by rule before any margin is seen (I propose 2.0, the shipped bound, as the only value with a history), and the flatness table is the evidence that it is not tuned.

### P3. Is the tanh curve the limit on gentle turns? (run only if P1 misses its gentle prediction)
1. **Claim.** With turn types weighted equally, the tanh steady law still cannot hold gentle and near-limit bias together, and the fourth-power curve can.
2. **Mechanism.** Checked: X3(a)'s pooled fit failed both bounds; before the pause the curve fits improved gentle on 37 of 38 dates (exploratory, held-out dates). Conjecture: the knee of tanh is too early and too sharp.
3. **Prediction.** Type-balanced yaw-space fit of the flat steady law on check dates: tanh brings gentle bias inside 0.3 in every setup but leaves near limit outside 0.5 in at least one setup in 2 of 3 rotations; the fourth-power curve is inside both.
4. **Test.** No simulation, minutes: X3's `a_steady.py` with equal weight per turn type and the curve's inverse `z = y / (1 - y^4)^(1/4)`. If it passes, one replay arm `h.options(0.5, 0.5, curve=True)` in round 3. Harness: nothing to add.
5. **Kill.** Balanced tanh meets both bounds (the loss is enough), or the curve fails them too (shape is not the cause).
6. **If true.** The curve becomes a candidate component. It is already an opt-in in `bicycle.py`, and #814 says only that force "levels off at its grip limit": inside the specification.

## 4. Candidate

**Not ready.** Checked against the charter's "not a pass" list on all development turns, no arm run so far clears it. Arm A is closest and misses three items (rear stiffness 45.0 in rotation 2; 3 check-frame extremes at front grip +10% in rotation 1; gentle margin +0.107 with se 0.073, so +0.253). The provisional definition that P1 and P2 would complete:

| Element | Provisional choice | #814 | Could it be read as tuning to pass the gate? |
|---|---|---|---|
| Load law | Exponent 0.5 for stiffness and grip, fixed, both axles | Outside ("stiffness grows in proportion to load"): owner's decision | No: 0.5 was set from the braking-trend mechanism before any development fit, all four types improve, and a fitted exponent lands at 0.58 to 0.62. It is not fitted because the fitted-exponent arm chose a cliff-edge fit |
| Input rule | Unchanged (65/35 split, no drag) | Inside | Not a change |
| Fitted | Ratio, delay, rear stiffness per car; front grip and stiffness per setup | Inside | Not a change |
| Rear grip | Constant 2.0 by rule (pending P2) | Outside (listed as fitted): owner's decision | Only if the value were picked by margin. Guard: flat within 0.03 from 1.8 to 2.2 |
| Bounds | Shipped, except stiffness upper bounds 150 (pending P2) | Not in #814; a shipped value changes: owner confirms | A bound that is not active cannot tune anything; report it |
| Fit | 40 turns per setup and type, seed 814; score-matched loss; 8 starts (stable grid with delay 0.05 / 0.10 s in place of the rear-grip axis); 200 evaluations (pending P1) | Loss not specified; turn count and budget are shipped values: owner confirms | **The weak point.** `held.csv` had already shown a balanced loss clearing gentle before the committee met, so this choice is not blind. Its only defence is that it is #816's score written as a loss, with equal type weights and no free weight, fixed before P1 runs |
| Delay | One per car | Inside | Not a change (a second delay is worth 0.03) |
| Selection | Lowest objective of the 8 starts; never by check dates | Inside | No |

Missing before a freeze: A and the score-matched loss have never been run together; no arm has an interior rear stiffness in all rotations; no arm with a free rear grip clears front grip +10% in all rotations.

## 5. Freeze rule

The margin rule is the one already on record (margin plus two standard errors). I am not changing it now that A sits at +0.253.

**Before anything is run.** The candidate is written to `r3/candidate.md` (every element of the table above, seeds included) with the patch to `bicycle.py` as a working-copy diff. Both are hashed and the hashes recorded.

**On development turns, three rotations, all of the following:**
1. **Bounds.** No fitted parameter within 0.5% of a bound in any selected fit.
2. **Extremes.** Zero turns with |sideways speed| above forward speed, on fit frame and check frame, at the fit and with ratio x0.9, ratio x1.1, front grip x0.9, front grip x1.1. Zero nonfinite values.
3. **Starts.** Best three within 1% in loss (charter). Also: among those three, ratio within 1%, grips within 0.05, stiffnesses within 10%, delay within 0.010 s; at least 4 of 8 starts within 1% of the best; no selected start stopped at the budget. (In round 1 the 1% rule passed with 2 of 8 starts in the best basin and front grip differing by 0.14.)
4. **Draws.** Five draw seeds per rotation: items 1 and 2 hold for every seed, and the sd over seeds of each type's margin is at most 0.035 deg/s. That is half the standard error of the gentle margin; a five-seed sd is loose, so this is a point rule, not a test.
5. **Rear not rigid.** Rear stiffness under twice every setup's front stiffness and under 100 per radian. (The shipped law runs to 130 to 250 when allowed; this is my checkable reading of the charter's line.)
6. **Margins.** For each of the four types, pooled over the 27 check dates: mean margin plus two se at most +0.25. Per-rotation margins are reported but not judged (about nine dates each).
7. **Physics.** With the patch applied, #814's checks pass under the candidate's force function (M3 match, mirror, forces add up, finite motion, no leak, force swap, all at their stated tolerances; the steady turn within 0.1% of the exact solution for the new law). The patched `bicycle.simulate` reproduces the harness's yaw on rotation 1's fit draw within 1e-9 deg/s.

**The held-out read, in two stages.**
- Stage 1, inside the firewall: the chair fits the nine outer folds with the frozen procedure and checks items 1, 2 (training turns only), 3 and 5 on all nine. Any failure: no read, "no candidate", recorded on #1137.
- Before stage 2 the committee writes its predicted held-out margin per type (the development margins).
- Stage 2, once: per type on all 38 dates as #816 defines it: turns, dates, formula, candidate, margin, pass or fail against +0.25. Beside it: per-date paired se, dates better than the stable fit, margin with each date left out (lowest and highest), extremes at the fit and at the four 10% changes on held-out turns, nonfinite count.
- The same table for the 11 reserved dates (folds 5 and 9, never fitted or scored by experimenters) and the 27 development dates. The reserved dates are cleaner, not untouched: the round-1 memos worked on `train(0)`, which contains them, and the 0.5 exponent came from there. Stated in advance: 11 dates give a gentle se near 0.12, so the reserved table cannot confirm a pass on its own; a reserved margin more than two se above the development one is a warning to report.
- All 38 dates were used to diagnose the failure, so the read is exploratory and is labelled so. A failed read is recorded as failed. No retune and no second read of the same candidate.

**The chronological check, after the read, by the chair only.**
- Run exactly as the handoff README specifies, with the window-table hash checked before any score.
- Report per block (A 4 dates, B 6, C 2) and type: candidate, stable, formula, per-date values. No pass or fail, and no pooled standard error for C.
- Red flags declared now: any bound hit, extreme, nonfinite value or start disagreement in a block's fit; or the candidate worse than the stable fit against the formula in three or more of the four types over the 12 dates.
- These 12 dates were already in the exploratory comparison. Nothing in this check changes the candidate.

