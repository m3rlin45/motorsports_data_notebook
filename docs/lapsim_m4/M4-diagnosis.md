# Why M4 missed the Inferno 86 yaw target

[Published M4](https://github.com/m3rlin45/motorsports_data_notebook/pull/1140) · [Accuracy follow-up](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137) · 11,226 turns · 38 unseen dates · 2,260,393 samples

## What failed

Changing only the optimizer starts cut the error to **3.576°/s**, eliminated all 279 extreme replays and passed three of four targets. The remaining gentle-turn miss is a persistent excess steering response.

The published two-wheel model averaged **9.086°/s** of daily yaw-rate RMSE versus **3.951°/s** for the simple steering formula. The largest errors come from simulated spins during braking. A separate, smaller error persists through ordinary turns. This is an offline diagnosis of the recorded-speed comparison. No PR, scoring threshold, or production setting changed.

A diagnostic flag marks any turn in which simulated sideways speed exceeds forward speed in magnitude at a logged fix (absolute sideslip over 45°). This is a model state. The car has no sideslip measurement.

| Turn type | Flagged / total | Published M4 | Formula | Unflagged M4 | Unflagged formula |
|---|---:|---:|---:|---:|---:|
| Gentle | 0 / 1,150 | 2.782 | 1.141 | 2.782 | 1.141 |
| Medium | 3 / 3,439 | 3.566 | 2.036 | 3.445 | 2.035 |
| Near limit | 216 / 5,328 | 9.494 | 3.192 | 5.303 | 3.160 |
| Direction change | 60 / 1,309 | 11.471 | 6.427 | 7.722 | 6.189 |
| All | 279 / 11,226 | 9.086 | 3.951 | 5.603 | 3.843 |

At the first crossing of 10° of simulated rear slip, all 279 flagged turns showed braking demand and less than 0.001 g of unused rear lateral capacity. The median crossing time was 3.35 s after entry, followed by a median first yaw error above 30°/s at 3.44 s and a median first sideslip above 45° at 4.44 s.

All yaw errors are in °/s. The last two columns are a diagnostic comparison on the same remaining turns. The official score includes every flagged turn. All 279 flagged turns involved braking, 260 were at Sodegaura, and they spanned 17 dates. Even the 2,925 turns without braking averaged 3.593 against 1.962°/s.

These 279 turns contribute **80.74% of total squared error** and **71.01% of the gap in mean daily RMSE**. The latter uses the published date weighting. For each turn, divide the difference in squared-error sums by the day's sample count times the sum of both daily RMSEs. Sum over flagged turns and divide by 38. This partitions the observed gap without changing any denominator.

## Inside the largest miss

![Measured and simulated yaw, and the rear force shortfall](M4-trace.png)

On 24 May 2025 at Sodegaura, session a0435, the 10.439 s turn starts at 1,008.554 s. At +1.25 s, inferred braking of 0.67 g raises the simulated front load share from 53% to 65%. Balancing the front force would require rear lateral force equal to 63.5% of vehicle weight. Only 45.7% remains after braking. The simulated car is already turning at 49°/s against 10.9°/s measured.

At +2 s, simulated sideways speed is 38.5 m/s while forward speed is 37.1 m/s. Recorded-speed replay resets forward speed to the full measured speed at every integration stage. The sideways equation still contains the yaw-rate times forward-speed term, while the reciprocal longitudinal effect cannot reduce the imposed forward speed. This approximation breaks down at large slip. Simulated sideways speed eventually reaches 637 m/s. Peak simulated yaw reaches 308°/s against 35.5°/s measured. Reducing the step from 5 to 1 ms changes the predicted trace by at most 0.021°/s.

A less extreme example is the median flagged turn by yaw RMSE, Sodegaura on 28 April 2025, session a0323 at 1,444.759 s. Rear slip reaches 25° by +4 s, sideways speed exceeds forward speed at +4.52 s, and the integrated heading error reaches 360°. The measured gyro peaks at 42°/s against a simulated 115°/s.

## Controlled checks

The same fitted tires, steering, held-out dates and initial states were used throughout. Each row changes one assumption. Removing physical effects is a diagnostic experiment only.

| Change | Mean daily yaw RMSE (°/s) |
|---|---:|
| Published replay | 9.086 |
| Rescore the same predictions using session-specific gyro scale and timing | 9.129 |
| Smooth inferred longitudinal effort over 0.5 s | 8.153 |
| Remove longitudinal load transfer | 13.118 |
| Remove grip sharing while retaining brake and drive forces | 13.283 |

The session-specific gyro check uses held-out information only to diagnose the reference signal. It cannot be used as a scored estimator. Smoothing helps on 32 of 38 dates but misses every target. Removing load transfer helps some dates and hurts others. For example, near-limit error on 24 May falls from 54.49 to 4.43°/s but on 14 November 2026 it rises from 21.64 to 48.45°/s. There is no general case for disabling it.

## Training experiment

The nine populated folds reproduced their published training losses on exactly the same 96 turns per fold, 32 per setup. The original eight starting points in every fold all produced at least one extreme simulated turn. Across 6,912 repeated training evaluations, 2,795 exceeded 45° of absolute sideslip at initialization. The median starting RMSE was 107.12°/s.

For the comparison, only the eight initial parameter vectors changed. The grid combined steering ratios 12 and 16, rear grip 1.6 and 1.9, and rear stiffness 25 and 40 per radian. Delay started at 75 ms, front grip at the existing 1.283 reference, and front stiffness at 75% of rear stiffness. All parameters remained free within the original bounds. Extreme initial evaluations fell to 136 of 6,912 and median starting RMSE to 6.35°/s. Selection used training error alone.

In the 36 matched pairs of new starts, changing only the starting rear grip from 1.6 to 1.9 reduced extreme training evaluations from 135 to one. All 36 higher-grip starts converged within 1% of the best loss in their fold, compared with 11 of 36 lower-grip starts. This isolates a sensitivity to initialization.

The three best training errors now agree within 1% in all nine folds, up from zero. Across the held-out turns, the refit eliminated every extreme replay and improved 35 of 38 dates. In the example above, yaw RMSE fell from 175.39 to 4.47°/s. The aggregate result is below the formula's error, but the acceptance check applies separately to each type.

| Turn type | Formula (°/s) | Limit (°/s) | Published (°/s) | Refit (°/s) | Refit result |
|---|---:|---:|---:|---:|---|
| Gentle | 1.141 | 1.391 | 2.782 | 1.450 | Miss by 0.058 |
| Medium | 2.036 | 2.286 | 3.566 | 2.080 | Pass |
| Near limit | 3.192 | 3.442 | 9.494 | 2.937 | Pass |
| Direction change | 6.427 | 6.677 | 11.471 | 5.616 | Pass |
| All | 3.951 | — | 9.086 | 3.576 | Descriptive |

Differences use unrounded scores. All nine selected fits landed at the upper bounds for rear grip (2.0) and stiffness (45 per radian). The optimizer has found a repeatable way to stabilize the simulated rear. These data do not establish those numbers as measurements. The same 38 dates were used to diagnose the original failure, so this experiment is exploratory even though no held-out turn entered its fold's training or start selection.

## What remains

The gentle-turn gap is largest in setup B (June 2025 through 5 April 2026). Its refit averages 1.532°/s versus 1.072 for the formula. The corresponding A and C scores are 1.517 versus 1.289 and 1.115 versus 1.046. Increasing the fitted steering ratio by 10% improves gentle turns to 1.168 but worsens overall error from 3.576 to 3.733. This sensitivity is a clue to steering response, not a reason to set a new ratio from the scored rows.

The refit turns too strongly on gentle bends. Align each yaw error to the sign of measured yaw, so positive means excessive response. The mean across 123,848 fixes is +0.967°/s for the refit and −0.014°/s for the formula. The refit's mean is positive on 37 of 38 dates. For the 81,370 samples more than half a second from both ends with steering changing by less than 20°/s, the bias is +1.122°/s. These steady samples account for 84% of the excess pooled squared error. The first half second accounts for just 5.4%.

The next experiment should use the improved starts as a control, estimate the small-angle steering response from steady training turns, then check the nonlinear fit against the unchanged four limits. Compare the low-slip response and the high-slip stability separately. Keep the current scoring rows, explicitly detect implausible simulated motion and test a recorded-speed formulation that respects total speed. Verify the result on fresh dates before treating the fitted parameters as reliable.

## Evidence files

- [Turn-by-turn scores](M4-turn-diagnostics.csv) include stable window IDs, date folds and both versions of the extreme-motion flag. Reconstruct a daily RMSE by weighting each turn's squared RMSE by its sample count, dividing by the day's total sample count and taking the square root. Average those daily values equally.
- [All 72 diagnostic fits](M4-refit.csv) include the starting grid, selected rows and resulting coefficients. Setup letters follow the M4 calibration periods.
- [Example time series](M4-example.csv) contains measured and simulated yaw in degrees per second, body velocities in m/s, slip angles in degrees and forces normalized by vehicle weight. Time starts at turn entry.
