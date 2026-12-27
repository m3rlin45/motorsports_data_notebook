# Round 2 memo: m4-physics

## Summary for the chair

- **H1 (load law drives the spins and the rear bounds): confirmed** in direction; three of my sizes were too strong in rotation 3.
- **H2 (rear grip is a feasibility wall, not the brake split): confirmed.** The split moves the wall 0.06; p = q = 0.5 moves it 0.54.
- **H3 (gentle excess is the ratio): wrong on the range, and incomplete.** The steady law fitted alone still over-responds by +0.3 to +0.7 deg/s.
- **H4 (one delay per gyro installation): killed.**

Proposals, ranked:
1. Rear-stiffness profile under p = q = 0.5, refitted: is a fixed value defensible?
2. The provisional candidate on three rotations: p = q = 0.5, rear stiffness 35, score-matched loss on 40 turns per cell.
3. The steady law refitted with the rear grip freed and with type-balanced weights (no simulation): decides the rear-grip rule.

**Candidate: not ready.** p = q = 0.5 as tested fails the charter's list three times: rear stiffness on its bound in rotation 2, three extremes at front grip +10% on rotation 1's check turns, and a gentle margin plus two standard errors of +0.253 (rotation 3 alone: +0.36). I ran nothing new this round.

## 1. Verdicts on my round-1 hypotheses

Rotations are R1 / R2 / R3. "A" is p = q = 0.5; "control" is the shipped law with the standard fit.

**H1, load-law coupling: confirmed in direction.**
- A lowers training loss by 2.69 / 3.03 / 1.41%, takes the rear grip off its bound (1.54 / 1.53 / 1.80) and removes the fit-frame extremes at front grip +10% (18 to 0). On check dates it is lower than the control in every type and every rotation (all turns -0.172 +/- 0.035).
- Wrong in size, each in R3: "at least 2% of loss" (1.41%); "bias in the -0.8 to -0.5 g bin within 1.5" (+1.77); "slice within 2% at rear grip 1.5" (+7.59% on the draw).
- Rear stiffness under A is 35.0 / 45.000 (bound) / 26.9: weakly held, as I warned, and a bound hit in R2. The fitted exponent (0.62 / 0.61 / 0.58) agrees with the direction, but that arm is not usable: rear grip 1.41 in R3 and 364 fit-frame extremes at front grip +10%.

**H2, rear grip is a feasibility wall: confirmed.**
- Wall (refined): control 1.92; split by load 1.86; smoothed effort 1.87; A 1.38. The split removes 6.3% of extremes at rear grip 1.5. My recorded limits (split at most 0.2, A at least 0.4) were met. Conceded as before: the split is a real secondary effect (43 to 48% fewer extremes at rear grip 1.6 to 1.7).
- Under the shipped law the loss keeps falling from rear grip 2.0 to 8 (0.5 to 1.8%), so the bound is where the fit is stopped, not where it wants to be.
- Under A the direction reverses and the rear grip is held weakly, close to the wall: X2's slices are lowest at 1.5 in R1 and R2 and rise only 1.1% and 0.5% by 2.0, and frame extremes begin at 1.4 (R1) and 1.3 (R2). Conjecture: in R1 the wall, not the yaw data, sets that minimum, which is why three check turns spin there at front grip +10%. In R2 the slice turns up at 1.4 (+0.4%) before any extreme.

**H3, gentle excess is the low-g steering gain: wrong on the number, incomplete on the mechanism.**
- My ratio range missed under both wordings: 15.87 / 15.74 / 15.66 in yaw space against 16.0 to 17.5, and 15.34 / 15.32 / 14.87 in steer space against 16.3 to 17.3. Direction met: holding a higher ratio costs more under the shipped law than under A (at 16.5: +5.2 / +5.2 / +3.4% against +1.7 / +3.4 / +2.7%). My sizes ("over 5%", "under 2%") were not met.
- The ratio is not the whole cause. At ratio 15.5 the gentle steady bias is still +0.18 / +0.76 / +0.61, and it reaches zero only near 18, where the understeer of setups A and B turns negative. The steady law fitted to steady samples alone leaves +0.30 / +0.71 / +0.66 on check dates and about +0.6 in-sample.

**H4, one delay per gyro installation: killed.**
- Setup A's training RMSE falls 1.34 / 2.93 / 1.52%, not 3 to 5%. Check RMSE moves by 0.03 deg/s in two types. Met: bound hits unchanged, gentle bias moved 0.01 deg/s.
- B and C share an installation and their best delays differ by 0.06 s, as much as A and B. Best delay varies more by turn type (gentle 0.02 to 0.10 s, direction change 0.06 to 0.20 s) than by setup, so a clock offset per installation is not the explanation. Conjecture (the by-type scan is exploratory, with cells at the scan edges): the delay stands in for a lag that grows with severity. Extra delays are in #814's "Not here" in any case.

**Readings I do not trust as stated.**
- X2's pooled gentle margin for A (+0.107 +/- 0.073) hides the rotations: -0.140 / +0.212 / +0.361. R3 is over the limit by itself and A does not differ from the control there (-0.009 +/- 0.057).
- X4 is R1 only, and R1 is where gentle is already at parity (control minus formula +0.03, against +0.41 and +0.37). Its score-matched margins (0.00 to 0.04 with two standard errors) cannot be carried to R2 and R3. Its larger draws share 31% of turns, so spreads are understated. X3's profile table is a three-rotation mean: in R1 a ratio of 15.5 alone gives a gentle bias of +0.18, close to the score-matched fit's +0.11, so R1 cannot say whether the loss or the ratio is the lever.
- X3(a)'s fired kill covers the fit that was specified: rear held at 2.0 and 45, pooled weights. It does not show that the model family cannot meet both biases (the report says so too).

## 2. What the evidence now says

**(a) Spins and dependence on the start.**
- Established: the spins are heavy-braking windows in which the rear axle has lost load. Every extreme at front grip +10% is in a window with a speed drop over 15 m/s. The wall follows the load law (1.92 to 1.38), not the brake split, the drag or the smoothing of the effort.
- Established in R1 (X4, 11 draws): every start more than 1% above the best began at rear grip 1.6, below the wall, and the four from 1.9 always reach the selected fit; the evaluation budget changed no selected fit (36 against 200). Not general: in R3's control six of eight starts end in a second basin 0.5% higher. Under A all 8 starts agree in every rotation of X2.
- Established: the 1% agreement check can pass while fits differ. Those two basins of R3's control differ by 0.14 in front grip C; the two-stage fit under A in R3 has basins 0.13% apart with rear grip 1.52 and 1.72.
- Conjecture: what the exponent 0.5 stands for. Textbook tire load sensitivity is nearer arm B (0.7 and 0.9), which left both rear parameters on their bounds. The exponent is an effective value for whatever lets this car's rear survive braking that the model's rear cannot.

**(b) Parameters on bounds.**
- Established: under the shipped law, rear grip is the wall plus a loss that still falls above it (H2). Rear stiffness: under the shipped law the loss falls past 45 by 3.1 / 4.2 / 1.5% and is flat from 200 to 250 with no minimum; the step size is not the cause. The yaw loss does not hold rear stiffness (#814 says the same: "stiffness values are not measurements").
- Conjecture: this is H1 again. Stiffer axles shrink the swing of balance with braking, and the gain (1.5 to 4.2%) is the size of A's (1.4 to 3.0%). Untested: nobody ran the profile under A, and R2 hits the bound under A although its bias slope is already flat (-0.17).

**(c) Gentle turns over-respond.**
- Established, not the cause: timing (0.01 deg/s), heavy-braking windows in the fit pool (-0.022 +/- 0.022), the brake split, the number of turns alone (476 turns: bias +0.46), the budget.
- Established: the pooled loss barely locates the ratio (+0.2 to +1.3% from 14 to 15.5) and trades it against understeer at 2 to 2.5 deg/g per unit. A moves the free ratio from 14.0 to 14.6 up to 15.0 to 15.1 and gentle check RMSE by -0.138 +/- 0.034 pooled.
- Established: the error has a shape. Fit-frame steady bias of the control in R1 is +0.70 / +1.13 / +0.36 on gentle turns and -0.25 / -0.23 / -0.28 near the limit (setups A / B / C). The formula tilts the other way (-0.08 / +0.17 / +0.05 and +0.71 / +0.28 / +0.51). Under A in R1 the near-limit bias is about zero (-0.04 / -0.05 / +0.11) and gentle stays at +0.34 / +0.83 / +0.34.
- Established in R1 only: the score-matched loss cuts the gentle bias from +0.46 to +0.11 and gentle check RMSE by 0.166 +/- 0.055, and costs +0.13 near the limit and +0.20 in direction changes.
- Conjecture (proposal 3): with the rear grip far above the front grip the model's understeer grows too fast with lateral g, and a pooled fit splits the difference: too little understeer at low g, about right near the limit. Derived, not run: at 0.8 g, with front 1.2 and 35, rear 2.0 and 45, ratio 15.8, the law adds 3.3 deg of steering beyond its linear part; the formula's single shared curve adds 1.4 deg at 10 deg/g.

## 3. Round-2 proposals

All use `data/harness.py`, the protocol of `r1/m4-validation.md`, the three rotations and development turns only.

**P1. Rear stiffness under p = q = 0.5 has no usable minimum; fix it.**
- Claim: under A the yaw loss does not choose a rear stiffness between 30 and 60, so a fixed value loses nothing.
- Evidence: verified from reports: free fits 35.0 / 45.000 / 26.9, the two-stage fits 33.3 / 45.000 / 27.1, 8 of 8 starts each. Steady state holds only the difference 1/front - 1/rear. Conjecture: rear stiffness and the delay act as one lag.
- Prediction: with rear stiffness fixed at 20, 25, 30, 35, 45, 60, 90, 130 and the rest refitted under A, the loss stays within 1.0% of the profile's lowest from 30 to 60 in every rotation, and the loss at 130 is less than 1.5% below the loss at 35 in at least two rotations.
- Test: X5(ii)'s driver with `h.options(p=0.5, q=0.5)`; rear stiffness as a constant through `expand`; front stiffness bound 150; two starts per point; the lowest three repeated at 2.5 ms. About 30 minutes on 4 processes. Harness: nothing added.
- Kill: the loss at 130 is more than 1.5% below the loss at 35 in two rotations. Then the loss wants a rigid rear under this law too, no fixed value is defensible, and the answer is "no candidate".
- If true: rear stiffness is fixed at 35 in the candidate (owner's decision). The kill alone decides: if the prediction is missed without the kill firing, 35 stays and the miss is reported.

**P2. The provisional candidate of section 4 on all three rotations.**
- Claim: under A the gentle margin is a matter of fit weighting, and the score-matched loss on 40 turns per cell brings it inside the limit in every rotation.
- Evidence: verified from reports, R1 and shipped law only (section 2c). The combination with A is untested.
- Prediction: pooled gentle margin between -0.10 and +0.10 with R3 below +0.25; near limit and direction change stay more than two standard errors below the formula; rear grip off its bounds; 8 of 8 starts agree; ratio range over three draws (seeds 814, 815, 816) at most 0.3.
- Test: four arms, one change each: A with the standard fit (reference); plus rear stiffness 35; plus 40 per cell, pooled; plus the score-matched loss (the candidate, three seeds). `max_nfev` 200. Every clause of section 5 reported. Harness: additions listed in section 5.
- Kill: any clause of the freeze rule fails for the candidate arm, in any rotation where the clause is per rotation. Round 3 is the last, so there is no middle outcome: a failed clause means "no candidate", reported with the clause, the rotation and the size. A missed prediction with every clause met does not kill.
- If true: the candidate is frozen for round 3.

**P3. The gentle excess is the shape of the steady law when the rear cannot saturate.**
- Claim: as in the conjecture of section 2c.
- Evidence: verified from reports: the signs and sizes in section 2c; X3(a) held the rear at 2.0 and 45 by design. Conjecture: the mechanism.
- Prediction: X3(a) repeated with the rear grip (i) at 2.0, (ii) tied to each setup's front grip, (iii) one free value, each with pooled and with type-balanced weights. Under (ii) or (iii) with pooled weights the gentle bias on check dates at least halves in setups A and B (from +0.46 and +0.74), near limit stays inside 0.5, and the law's RMSE on fit samples falls by at least 1%.
- Test: `r1/x3/a_steady.py` with the rear grip as a parameter; no simulation; about 10 minutes. Harness: the steady-law inversion of `x3lib.flat_yaw` must handle a rear that saturates first (steering is then not monotone in lateral g).
- Kill: under (ii) and (iii) the bias falls by under 20% and the RMSE by under 0.5%. Then the shape is not the cause. If type-balanced weights alone halve the bias, weighting is the cause and P2's loss stands by itself.
- If true: the rear grip that the steady data want is below the wall (1.38 under A). The two-wheel replay then cannot have both, the candidate keeps a fitted rear grip and relies on the loss, and the conflict is recorded for the owner. If the law is indifferent between rear grip 1.5 and 2.0 (RMSE within 0.5%, gentle bias within 0.1), the fallback of section 4 is free.

## 4. Candidate: not ready; provisional definition

Missing: P1's profile, a rear-grip rule that keeps check turns free of extremes at front grip +10%, and the gentle margin in R2 and R3 with the new loss.

| Element | Definition | #814 | Could it read as tuning to a gate? |
|---|---|---|---|
| Load law | Stiffness and grip scale with (axle load / static load) to the power 0.5; all else as shipped (tanh, brake bias 0.65, no drag, 5 ms) | Stiffness "in proportion to the load" is in #814's text: owner's decision. The grip rule is not in the text, but it changes the shipped model: also the owner's decision | No: one round value named in round 1 before any run, judged on training loss, bounds and extremes. The fitted exponent (0.58 to 0.62) is not used. Cost to name: #814's reason was the four-wheel gap (0.17 against 0.01 deg/s), which must be measured again |
| Input rule | Recorded speed, effort inferred as shipped, no smoothing | Inside | Unchanged |
| Fitted | Ratio 3 to 30; one delay 0 to 0.3 s; rear grip 0.6 to 2.0; front grip 0.6 to 2.0 and front stiffness 3 to 45 per setup | Inside | Shipped bounds |
| Fixed | Rear stiffness 35 per radian, if P1 holds | #814 lists it as fitted: owner's decision | The value is the middle of A's three free fits, set before P1 runs; the freeze rule requires the same verdicts at 25 and 45 |
| Rear-grip fallback | Only if the fitted rear grip leaves extremes at front grip +10% and P3 finds the steady law indifferent: rear grip fixed at 1.8 (R3's free value; +0.6% and +0.3% of loss in R1 and R2 by X2's slices) | Owner's decision | It can: the value is chosen away from the wall. It is defensible only because the loss is flat there and the car did not spin; I would put it to the owner as such |
| Fit | `h.draw(turns, 40, 814)`; loss = mean over the four types of the mean over dates of RMSE; the 8 stable starts; `max_nfev` 200; lowest objective selected; the same procedure on `train(k)` for outer fold k | Not in #814's text; a change of the published fit's procedure, so the owner's call to ship | It can: gentle is the type that fails. It is not, because the loss is the charter's own score applied to training dates, validation named it in round 1, it is the most stable across draws (ratio range 0.19 against 0.40) and it costs the other types |

Not in the candidate: the brake split by load (no better than A, and 24 extremes at front grip +10% in R1), a second delay, a fitted exponent, a held ratio. Choosing a ratio because gentle check RMSE is lowest there would be tuning to the gate.

## 5. Freeze rule

The chair may read the held-out score once when all of this holds on development turns, for the three rotations and for the fit on all development turns:

1. **Written down first:** options, constants, bounds, starts, draw seed, loss, selection rule and the code state.
2. **Bounds:** no fitted parameter within 0.5% of a bound in any selected fit.
3. **Extremes and finiteness:** none at the fitted values or with the ratio or the front grip changed by 10% either way, on every fit-frame turn and every check turn; no nonfinite output. (A today: 0 on fit frames, 3 on R1's check turns.)
4. **Starts:** the best three within 1% of loss and within 3% in every fitted parameter; no start within 1% of the best with a parameter more than 3% away; the count of starts reaching the best is reported.
5. **Draws:** over three draw seeds, ratio range at most 0.3 and sd of gentle check RMSE at most 0.03 deg/s.
6. **#814's checks at the candidate's options**, not only at `h.SHIPPED`: match with M3 with no steering, mirror symmetry, forces add up and stay inside the limits, finite motion at full steering with full brake or throttle, no leak after the first sample, both hand-over swaps, step halving. The steady-turn exact solution is unchanged at constant speed on the flat (loads are static); it must be derived again for a steady turn under braking.
7. **Not the formula again:** rear stiffness at or below 45; near-limit and direction-change check RMSE below the formula by more than two standard errors; items 2 to 4 and 8 unchanged with rear stiffness 25 and 45.
8. **Inner-validation margins:** for each of the four types, model minus formula pooled over the 27 check dates plus two standard errors at most +0.25; the mean at most +0.25 in at least two rotations; no rotation whose mean minus two of its own standard errors is above +0.25; signs by rotation reported. The held-out folds are two of ten, so the single read is about as noisy as one rotation, not as the pooled table.
9. **The scored fits:** the chair's fits on `train(k)` must meet items 2 to 4 on their own training frames before the score is opened.

Harness additions for this: a runner for #814's checks at any options vector; parameter spread in `agreement`; extremes counted on check frames in the standard summary; the steady-law fit with a rear-grip parameter.

## Nonblockers

- `r1/m4-physics/samples_fold0.pkl` (516 MB, derived) can be deleted when the committee closes.
