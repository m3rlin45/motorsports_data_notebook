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
