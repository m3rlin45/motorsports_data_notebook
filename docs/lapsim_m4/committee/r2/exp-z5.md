# Experiment Z5: the steady law without simulation (experimenter x3)

## 1. Header (written 2026-12-25T17:00:08Z, before any run; frozen)

**Experiment.** Z5 of `r2/slate.md` (validation P3, physics P3); the slate's Amendments section has no entry for Z5. Worktree `m4-x3` at 81f33cfaea31, no code change, no simulation.
**Mechanism under test.** Round 1's pooled yaw-space fit of the steady law left gentle turns over-responding. Validation: the tanh curve cannot hold gentle and near-limit bias together even with turn types weighted equally, and the fourth-power curve can. Physics: the excess is the shape of the law when the rear grip (2.0) is far above the front grip, so a rear grip tied to the front or fitted removes it.

**Predictions on record (copied from the slate).**
- Validation: type-balanced tanh brings gentle bias inside 0.3 in every setup but leaves near limit outside 0.5 in at least one setup in 2 of 3 rotations; the fourth-power curve is inside both.
- Physics: with rear grip tied or free and pooled weights, gentle bias on check dates at least halves in setups A and B, near limit stays inside 0.5, and the law's RMSE falls at least 1%.

**Kill criteria (copied from the slate).** Validation: balanced tanh meets both bounds, or the curve fails them too. Physics: bias falls under 20% and RMSE under 0.5%.

**Groups, seeds, control.** Development turns `h.dev()`, rotations 1, 2, 3 of the protocol. Every fit uses all steady samples (`h.steady_mask`) of all fit-frame turns of all four types; biases are read on the rotation's check dates. No draw and no random number, so no seed. Control = round 1's X3(a) primary fit (pooled weights, rear grip 2.0, tanh), which must reproduce ratio 15.865 / 15.738 / 15.659 and law RMSE 2.5305 / 2.5194 / 2.5378 deg/s. The replay control (3.335) is not run: nothing here is simulated.

**Arms (12 per rotation).** Weights {pooled, balanced} x rear grip {2.0, tied, free} x curve {tanh, fourth power}. One change at a time from the control.

**Operational definitions, fixed now.**
- *Law.* steer = ratio * 57.3 * [L*r/u + sf - sr], with axle slip s = (mu/c) * atanh(g/mu) for tanh and s = (mu/c) * y / (1 - y^4)^(1/4), y = g/mu, for the fourth-power curve (the inverse of `harness._axle`'s curve); g = u*r/G. Flat road, no braking, steering not delayed, as in X3(a). Under p = q = 0.5 the law is the same (static loads).
- *Inversion.* The predicted yaw is the steady state reached by raising the steering from zero: the solution on the branch where steering rises with lateral g. If the measured steering is beyond the law's maximum (the peak when the rear saturates first, otherwise the grip limit), the prediction is the lateral g at that maximum. The share of such "capped" samples is reported per arm.
- *Free parameters.* One ratio; front grip and front stiffness per setup; rear stiffness held at 45 in every arm, as in X3(a). Rear grip: 2.0; or equal to each setup's front grip ("tied"); or one fitted value for all setups ("free", bounds 0.6 to 2.0). Other bounds shipped (ratio 3 to 30, front grip 0.6 to 2.0, front stiffness 3 to 45).
- *Weights.* Pooled: every steady sample equal. Balanced: the objective is the sum over the four turn types of that type's mean squared yaw error (sample weight 1 / samples of its type, counted over all setups).
- *Starts.* X3(a)'s four (ratio 13 or 16, front 1.283 / 30 or 1.6 / 20); the free arm runs them with rear grip 1.9 and with 1.2 (8 starts). Lowest objective selected.
- *Numbers.* "Law RMSE" = pooled yaw RMSE on fit-frame steady samples, deg/s. *Steady bias* = predicted minus measured yaw aligned to turn direction, averaged within a date, then over the check dates, with its standard error, by turn type and setup. "Inside 0.3 / 0.5" means the absolute bias is at most that. K = 57.3 * ratio * (1/cf - 1/45).
- *Reading validation.* Both clauses are judged at rear grip 2.0 with balanced weights (its test changed only the weights and the curve). "Meets both bounds" = gentle inside 0.3 and near limit inside 0.5 in every setup. "The curve fails them too" = some setup misses one of the two bounds.
- *Reading physics.* Reference = the control. Each of the two arms (pooled tanh, rear grip tied; pooled tanh, rear grip free) is read separately; the prediction is met if one of them meets all three clauses (absolute gentle bias in A and in B at most half the control's; near limit inside 0.5 in every setup; law RMSE at least 1% below the control's). An arm satisfies the kill condition when its absolute gentle bias falls by under 20% in both A and B and its law RMSE by under 0.5%; the kill fires when both arms satisfy it. Physics' side question (do balanced weights alone halve the bias?) is reported from the balanced tanh arm at rear grip 2.0.
- *Rule over rotations*, as in round 1: a threshold statement holds when it holds for the mean over the three rotations and in at least two of the three; a statement about every setup must hold for each setup. Where a prediction names its own count ("in 2 of 3 rotations") that count is used. Per-rotation numbers are always shown.
- Protocol items that need a simulation (extremes, perturbations of 10%, replay RMSE against the formula) do not apply. Reported instead: every start, parameters within 0.5% of a bound, capped samples, nonfinite values.
- Budget: 2 single-threaded processes, about 30 minutes. Order: control; validation's two arms; physics' two arms; the other seven. Full tables in `r2/z5/`.

*(End of frozen header.)*

## 2. Verdicts

Only 5 of the 12 arms were run (section 7); they are the control and the four arms the predictions and kills are judged on. Biases are on check dates, deg/s, rotation 1 / 2 / 3, then the mean. Standard errors over dates are 0.08 to 0.38 (gentle) and 0.15 to 0.67 (near limit); C in rotation 1 and A in rotation 3 rest on one date.

| Prediction | By | Verdict | Numbers |
|---|---|---|---|
| Type-balanced tanh brings gentle bias inside 0.3 in every setup | validation | **not met** (no setup) | A -0.11 / +0.59 / +0.53, mean +0.34; B +0.32 / +0.69 / +0.87, mean +0.63; C +0.89 / +0.34 / +0.13, mean +0.45 |
| ... but leaves near limit outside 0.5 in at least one setup in 2 of 3 rotations | validation | this clause **holds**; the prediction as a whole is **not met** | outside in rotation 1 (A -1.44) and rotation 3 (A -0.68, C -0.54); none in rotation 2 (A +0.40, B -0.46, C -0.21) |
| The fourth-power curve (balanced, rear grip 2.0) is inside both bounds | validation | **not met** | gentle A -0.23 / +0.45 / +0.41, mean +0.21; B +0.12 / +0.52 / +0.66, mean +0.43; C +0.58 / +0.06 / -0.05, mean +0.20. Near limit A -1.39 / +0.41 / -0.69, mean -0.56; B -0.49 / -0.47 / -0.36; C -0.09 / -0.23 / -0.56 |
| Rear grip tied or free, pooled: gentle bias at least halves in A and B | physics | **not met** in either arm | control A -0.00 / +0.74 / +0.63 (mean +0.46), B +0.48 / +0.83 / +0.91 (mean +0.74). Tied: A -0.21 / +0.48 / +0.42 (mean +0.23, -49%; mean absolute bias 0.46 to 0.37, -19.5%), B +0.14 / +0.54 / +0.59 (mean +0.42, -43%). Free: A -0.11 / +0.64 / +0.56 (mean +0.36, -19.9%; mean absolute bias -4.9%), B +0.28 / +0.69 / +0.76 (mean +0.58, -22%). A's two readings differ because its control bias in rotation 1 is -0.00 and both arms push it negative; the tied arm shifts all six A and B cells by -0.20 to -0.34 |
| ... near limit stays inside 0.5 | physics | **not met** (A), as in the control | A: control -1.32 / +0.44 / -0.61, tied -1.31 / +0.42 / -0.69, free -1.31 / +0.43 / -0.62. B and C inside in both arms (means -0.40 and -0.24 tied; -0.35 and -0.20 free) |
| ... the law's RMSE falls at least 1% | physics | **not met** | tied: +0.07 / +0.62 / +0.58% (it rises); free: -0.37 / -0.22 / -0.16% |

| Kill criterion | Fired? | Numbers |
|---|---|---|
| Validation: balanced tanh meets both bounds | **no** | gentle is outside 0.3 in every setup by the rule; no rotation has every setup inside both bounds |
| Validation: the curve fails them too | **fired** | with the fourth-power curve B's gentle bias is outside 0.3 in rotations 2 and 3 (mean +0.43) and A's near limit is outside 0.5 in rotations 1 and 3 (mean -0.56); no rotation has every setup inside both bounds |
| Physics: bias falls under 20% and RMSE under 0.5%, in both arms | **no** | RMSE moves by under 0.5% in both arms, but the tied arm lowers B's mean gentle bias by 43% (A: 49% on the signed mean, 19.5% on the mean absolute bias), and the condition needs both setups. The free arm is at the edge: A is under 20% (19.9% signed, 4.9% absolute), B is 22% on the mean and under 20% in rotations 2 and 3 |

Physics' side question: balanced weights alone (tanh, rear grip 2.0) lower the mean gentle bias by 26% in A (+0.46 to +0.34) and 16% in B (+0.74 to +0.63). They do not halve it.

## 3. Results

**Control.** The pooled tanh fit with rear grip 2.0 reproduces round 1: ratio 15.865 / 15.738 / 15.659, law RMSE 2.5305 / 2.5194 / 2.5378.

**Fitted values and fit quality** (rotation 1 / 2 / 3). "Law RMSE" is pooled over fit-frame steady samples (419k / 510k / 488k); "balanced RMSE" is the square root of the mean over turn types of the type's mean squared error on the same samples. K = understeer at the steering wheel, deg/g.

| Arm (weights, rear grip, curve) | Ratio | Front grip A | Front grip B | Front grip C | Rear grip | K A / B / C (mean) | Law RMSE | Balanced RMSE |
|---|---|---|---|---|---|---|---|---|
| pooled, 2.0, tanh (control) | 15.87 / 15.74 / 15.66 | 1.22 / 1.14 / 1.15 | 1.23 / 1.22 / 1.23 | 1.26 / 1.27 / 1.30 | 2.0 | 4.1 / 3.6 / 10.5 | 2.530 / 2.519 / 2.538 | 2.375 / 2.413 / 2.444 |
| balanced, 2.0, tanh | 16.09 / 16.03 / 15.72 | 1.22 / 1.14 / 1.16 | 1.24 / 1.24 / 1.23 | 1.26 / 1.28 / 1.30 | 2.0 | 4.1 / 3.6 / 10.5 | 2.535 / 2.524 / 2.540 | 2.370 / 2.408 / 2.442 |
| balanced, 2.0, fourth power | 15.96 / 15.90 / 15.62 | 1.16 / 1.11 / 1.11 | 1.20 / 1.20 / 1.20 | 1.21 / 1.23 / 1.24 | 2.0 | 6.3 / 5.8 / 13.1 | 2.525 / 2.519 / 2.537 | 2.359 / 2.398 / 2.434 |
| pooled, tied, tanh | 15.65 / 15.49 / 15.44 | 1.12 / 1.06 / 1.06 | 1.15 / 1.15 / 1.16 | 1.17 / 1.19 / 1.21 | = front | 7.0 / 6.5 / 12.6 | 2.532 / 2.535 / 2.552 | 2.368 / 2.413 / 2.445 |
| pooled, free, tanh | 15.81 / 15.70 / 15.64 | 1.16 / 1.12 / 1.12 | 1.19 / 1.20 / 1.21 | 1.21 / 1.23 / 1.26 | 1.30 / 1.36 / 1.39 | 5.2 / 4.9 / 11.7 | 2.521 / 2.514 / 2.534 | 2.362 / 2.401 / 2.436 |

On check-date steady samples the law RMSE changes against the control by +0.5 / -0.2 / +0.0% (balanced tanh), +0.4 / -0.4 / -0.4% (balanced fourth power), +1.1 / +0.0 / +0.3% (tied) and +0.0 / -0.3 / -0.4% (free).

**Steady bias on check dates, mean over the three rotations** (deg/s; per-rotation values and standard errors in `r2/z5/out_summary.txt` and `out_verdicts.txt`). The last two columns are the same law's bias on the fit frames (all setups).

| Arm | Gentle A / B / C | Gentle, all setups | Near limit A / B / C | Near limit, all | Medium, all | Direction change, all | Fit-frame gentle | Fit-frame near limit |
|---|---|---|---|---|---|---|---|---|
| pooled, 2.0, tanh (control) | +0.46 / +0.74 / +0.51 | +0.56 | -0.49 / -0.33 / -0.17 | -0.41 | +0.38 | -0.25 | +0.57 | -0.40 |
| balanced, 2.0, tanh | +0.34 / +0.63 / +0.45 | +0.46 | -0.57 / -0.42 / -0.25 | -0.50 | +0.27 | -0.34 | +0.46 | -0.49 |
| balanced, 2.0, fourth power | +0.21 / +0.43 / +0.20 | +0.27 | -0.56 / -0.44 / -0.29 | -0.51 | +0.23 | -0.35 | +0.28 | -0.50 |
| pooled, tied, tanh | +0.23 / +0.42 / +0.28 | +0.29 | -0.53 / -0.40 / -0.24 | -0.46 | +0.24 | -0.30 | +0.30 | -0.45 |
| pooled, free, tanh | +0.36 / +0.58 / +0.37 | +0.42 | -0.50 / -0.35 / -0.20 | -0.43 | +0.34 | -0.27 | +0.44 | -0.42 |

**Starts, bounds, capped samples, finiteness.**
- Rear grip 2.0 and tied arms: 4 of 4 starts reach the same point (parameters equal to four digits) in every rotation.
- Free arm: 8 of 8 starts in rotations 1 and 2 and 7 of 8 in rotation 3 reach the same point. The eighth (ratio 13, front 1.283 / 30, rear grip 1.2) stopped at the cap of 60 evaluations with an objective 6% higher, at a point where the rear grip equals the front grip of B (1.136). The rear-grip start (1.9 or 1.2) does not matter otherwise.
- No parameter is within 0.5% of a bound in any selected fit. The free rear grip (1.30 to 1.39) is interior and 0.09 to 0.14 above the highest front grip.
- Capped samples (steering beyond the law's maximum): under 0.002% in every arm except tied, where they are 0.29 / 0.37 / 0.19% of fit samples and 0.82 / 0.37 / 0.19% of near-limit check samples. In the selected free fits the rear grip is above every front grip, so the front still saturates first; the rear-first branch of the inversion was exercised by the starts at rear grip 1.2 and by the self-check.
- No nonfinite prediction in any arm. The inversion's self-check (`selfcheck.py`: rear grip below the front grip, both curves) returns the rising-branch solution within 0.005 deg/s, including for steering that the falling branch would also satisfy, and the peak's yaw for steering beyond the peak.

## 4. What this does and does not show

- Equal weight per turn type does not fix the steady law: the gentle bias falls by about a fifth (+0.56 to +0.46 over all setups) and the near-limit bias grows by the same 0.1. The ratio moves up by 0.06 to 0.29.
- The fourth-power curve halves the gentle bias over all setups (+0.56 to +0.27, with balanced weights) at no cost near the limit beyond the weights' own (-0.50 to -0.51) and with a law RMSE equal to or below the control's. It does not bring every setup inside 0.3: B stays at +0.43, positive in all three rotations.
- A rear grip tied to the front grip lowers the gentle bias as much as the curve does (+0.29) but fits slightly worse than the control (law RMSE +0.1 to +0.6%). A free rear grip settles at 1.30 to 1.39, fits 0.2 to 0.4% better and removes a fifth to a quarter of the gentle bias.
- So the steady data prefer a rear grip of about 1.3 to 1.4 over 2.0, but only by 0.2 to 0.4% of RMSE, and neither rear-grip arm reaches physics' sizes.
- The near-limit miss is setup A's and is the same in every arm (-1.3 / +0.4 / -0.6 to -0.7 by rotation; standard errors 0.4 to 0.6 in rotations 1 and 2, one date in rotation 3). It changes sign between rotations and rests on eight dates in all, so it reads as date-to-date scatter, not as something a curve or a rear grip moves.
- Every arm keeps the front grips at 1.06 to 1.30, the ratio at 15.4 to 16.1, and the in-sample gentle bias positive (arm means +0.28 to +0.57).
- Not shown: the combinations (the curve with a tied or free rear grip, pooled or balanced; balanced weights with a tied or free rear grip; the curve with pooled weights). Seven arms were not run.
- Not shown: anything about the replay. No arm was simulated, the rear stiffness was held at 45 throughout, and the law has no braking; the free rear grip of 1.30 to 1.39 is at or below the replay's wall under p = q = 0.5 (1.38), which this experiment does not test.
- The per-setup thresholds are at the size of the standard errors over dates, so single cells are not resolved; the verdicts rest on the pattern over rotations.

## 5. Exploratory

- Gentle bias in setup B is positive in all 15 arm-by-rotation cells (+0.12 to +0.91) and is the largest of the three setups in every arm's mean.
- The fits that lower the gentle bias do it with more understeer at the same ratio: K rises from 4.1 / 3.6 / 10.5 (control) to 6.3 / 5.8 / 13.1 (curve) and 7.0 / 6.5 / 12.6 (tied), and front grip falls by 0.02 to 0.10.

## 6. Nonblockers

- `scipy.optimize.least_squares` with its default evaluation limit ran one start of the free-rear-grip fit for over 7 minutes without ending; where the rear grip crosses a front grip the law's grip limit has a kink.
- `uv run` prints a deprecation warning for the `if-necessary-or-explicit` pre-release mode on every call.

## 7. Wall time and what was not run

- Header written 17:00 UTC; last run finished 17:42 UTC: 42 minutes, against the chair's aim of 30 and the brief's 45. Two single-threaded processes throughout.
- What happened: the first run (`z5.py`, no cap on optimizer evaluations) finished four arms in 11.5 minutes and then stalled on one start of the pooled, free, tanh arm. I stopped it 30.7 minutes after it started, before any result had been read, and reran that arm with `z5_more.py`: the same fit and starts, each start saved as it ends, and a cap of 60 evaluations per start (10.5 minutes). The cap is not in the frozen header; one start hit it (section 3).
- **Not run** (time): pooled / 2.0 / fourth power; pooled / tied / fourth power; pooled / free / fourth power; balanced / tied / tanh; balanced / free / tanh; balanced / tied / fourth power; balanced / free / fourth power. No prediction or kill on record depends on them. At the measured rate (3 minutes per arm, 10 for a free-rear-grip arm) they need about 40 minutes on two processes.
- No tracked file changed; no patch. `harness.py` and `candidate.py` were not edited or used beyond `h.dev`, `h.rotation`, `h.steady_mask`.
- Scripts and outputs in `r2/z5/`: `z5.py` (`out_z5.txt`, `out/z5_starts.pkl`), `z5_more.py` (`out_z5_more.txt`, `out/z5_starts_more.pkl`), `summarize.py` (`out_summary.txt`: every start and every bias table; `out/z5.pkl`), `verdicts.py` (`out_verdicts.txt`), `selfcheck.py` (`out_selfcheck.txt`). `steady_arrays` and `bias_table` are imported from `r1/x3/x3lib.py`.
