# M4 steering replay • Held-out dates


**Failed the Inferno 86 accuracy check in all four turn types.**
The widest miss was near the limit, 9.494°/s against 3.192°/s.
The three best starts differed by more than 1% in training RMSE in
all nine populated Inferno folds and one of eight KK-SII folds (fold 1). A 10% reduction in front grip improved both cars'
held-out errors. The fits are unstable. Track the required follow-up
before completing M5 in [#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137).

Run from the repository root with the tire-model and tire-etl extras installed.

```sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.turns data/tire_dataset workspace/lapsim/reports/calibration.csv
just tire-lapsim maneuver-windows
just tire-lapsim check-turns --workers 10
```

The calibration report lists each session, including exclusions. Steering
zero is the session median above 12 m/s and below 0.05 g in magnitude.
Use steering only when its correlation with signed GPS turning rate
exceeds 0.85. Read the raw gyro even when the normal reader would
substitute GPS. Align it to GPS before measuring its scale. The yaw
sensor checks the shape and size of the response, with timing referenced
to GPS. The Inferno 86 has two gyro installations, split at June 2025,
and three steering setups, split again on 6 April 2026.

The calibration file covers 272 sessions. Of 86 Inferno 86 recordings
using GPS fallback, five had unsupported layouts, two lacked geometry,
one lacked a straight and one failed the steering check. Of the remaining
77, 76 passed the gyro check, with corrected slopes between 0.99 and 1.02.
The full-data yaw multipliers were 0.975 before June 2025 and 1.140
afterwards. These descriptive calibrations are recomputed within each
training split for scoring.

For balance, take the median excess steering per g over each turn's
steady samples (0.7–1.1 g, steering changing by less than 20°/s, at least
five samples). Report the mean and standard error across turns. This
excludes entry and exit. Flag a change from the previous session only
when it exceeds the median within-day standard deviation (2.23°/g for
the Inferno 86, 1.50°/g for KK-SII). The Inferno 86 median rose from
6.23 to 15.29°/g between the last two periods.

A turn starts above 10° of steering in either direction and 12 m/s.
Join gaps shorter than one second, require at least one second and
never bridge rejected samples or speeds below 8 m/s. Passing 30° both
ways makes a direction change. Otherwise classify by the 95th percentile
of absolute GPS lateral g divided by the fixed C9 limit. Gentle is below
50%, near limit starts at 80% and medium is between them.

For each `hash_fold(date, k=10, seed=0)`, hold out all cars on its dates.
Refit the gyro scale and alignment, steering formula, two-wheel model and
M3 controls on the other folds. Only the steering zero comes from the
scored session's straights. Compare with the steering law
`scale × curvature + extra × μ × atanh(lateral g / μ)` with one response
lag. Start both predictions at the measured yaw rate. The two-wheel
model starts with zero sideways speed and reports displacement and
heading relative to that pose. There is no measured sideslip check.

| Assumption | Inferno 86 | KK-SII |
|---|---:|---:|
| Wheelbase (m) | 2.57 | 2.20 |
| Static front share | 0.53 | 0.45 |
| CG height / wheelbase | 0.18 | 0.14 |
| Front brake share | 0.65 | 0.58 |

Use point masses at the axles for yaw inertia. Move load with longitudinal
acceleration. Each axle's stiffness is proportional to load and its
longitudinal force leaves the remaining grip for cornering. Rotate the
front force into the body frame, replacing M3's fitted corner drag.
Integrate in two stages at 5 ms. With recorded speed, estimate tire
demand from speed change and grade. With pedals, use M3's engine and
brake inputs and stop below 8 m/s. Both use the surveyed bank and grade
([survey credits](https://github.com/m3rlin45/motorsports_data_notebook/blob/d9a0c7e92a68/data/lapsim/README.md)).

Fit steering ratio, delay and rear tire coefficients per car, front
grip and stiffness per setup. The stiffnesses can trade off and should
not be interpreted as separate measurements. Use a deterministic sample
of up to 96 training turns, divided equally among setup periods, and
eight starting points per fold. See `workspace/lapsim/turn_fits.csv` for
the coefficients and the three lowest training errors.

Compute root mean square error over the fixes of each date, then average
dates equally. Use one error per turn for final heading, integrating the
yaw error over the turn. Compare lateral g to the accelerometer with
both series smoothed over 0.5 s. Braking means any brake-on sample.
The pedal row pairs the two yaw estimates only on turns that support
a complete M3 replay. As in M3, KK-SII gears are reconstructed from
speed and rpm. Its pedal score is conditional on those reconstructed
inputs. KK-F, including KK-F-V2, has no steering calibration to degrees
and a drifting zero, so it is unscored.

The Inferno 86 passes a turn type when its yaw RMSE on recorded speed
is at most 0.25°/s above the formula. All KK-SII results are descriptive.
The calibrated sample includes 12 Tsukuba dates with usable steering
and gyro signals. None from 21 September 2026 onwards qualified.

| Car | Recorded speed | Turns | Dates | Yaw (°/s) | Formula (°/s) | Result |
|---|---|---:|---:|---:|---:|---|
| Inferno 86 | direction change | 1309 | 37 | 11.471 | 6.427 | failed |
| Inferno 86 | gentle | 1150 | 38 | 2.782 | 1.141 | failed |
| Inferno 86 | medium | 3439 | 38 | 3.566 | 2.036 | failed |
| Inferno 86 | near limit | 5328 | 37 | 9.494 | 3.192 | failed |
| Inferno 86 | Fuji GP | 1884 | 11 | 6.483 | 3.790 | — |
| Inferno 86 | Sodegaura | 7645 | 20 | 11.474 | 4.067 | — |
| Inferno 86 | Tsukuba 2000 | 1697 | 7 | 6.352 | 3.871 | — |
| Inferno 86 | braking | 8301 | 38 | 9.588 | 4.154 | — |
| KK-SII | direction change | 67 | 11 | 14.119 | 15.243 | — |
| KK-SII | gentle | 51 | 8 | 2.665 | 3.480 | — |
| KK-SII | medium | 176 | 12 | 4.321 | 5.068 | — |
| KK-SII | near limit | 962 | 12 | 5.743 | 7.133 | — |
| KK-SII | Tsukuba 2000 | 1256 | 12 | 6.575 | 7.699 | — |
| KK-SII | braking | 818 | 12 | 7.170 | 8.511 | — |

| Car | Measure | Turns | Dates | RMSE | On recorded speed |
|---|---|---:|---:|---:|---:|
| Inferno 86 | Lateral acceleration (g) | 11192 | 38 | 0.244 | — |
| Inferno 86 | Final heading (°) | 11226 | 38 | 41.475 | — |
| Inferno 86 | Pedal replay yaw (°/s) | 6664 | 38 | 4.839 | 5.356 |
| Inferno 86 | Pedal replay speed (m/s) | 6664 | 38 | 1.485 | — |
| KK-SII | Lateral acceleration (g) | 1138 | 10 | 0.229 | — |
| KK-SII | Final heading (°) | 1256 | 12 | 19.709 | — |
| KK-SII | Pedal replay yaw (°/s) | 332 | 11 | 4.381 | 4.426 |
| KK-SII | Pedal replay speed (m/s) | 332 | 11 | 1.887 | — |

On the paired sample the pedal replay reduced yaw RMSE by 0.517°/s
for the Inferno 86 and 0.045°/s for KK-SII. The paired sample omits
4,562 and 924 turns respectively. It cannot establish that predicted
speed improves yaw across the full sample.

Change one fitted parameter at a time on the same turns, without
refitting. All entries below are mean daily yaw RMSE in °/s.

| car | turns | dates | fitted | Ratio −10% | Ratio +10% | Front grip −10% | Front grip +10% |
|---|---|---|---|---|---|---|---|
| Inferno 86 | 11226 | 38 | 9.086 | 9.948 (worse) | 8.662 (better) | 6.174 (better) | 26.783 (worse) |
| KK-SII | 1256 | 12 | 6.575 | 6.871 (worse) | 6.489 (better) | 6.327 (better) | 8.300 (worse) |

## Fit stability

Best three training errors in °/s. Agreement means the third error is within 1% of the best.

| car | fold | best | second | third | agree |
|---|---|---|---|---|---|
| Inferno 86 | 4 | 3.50896 | 3.52189 | 8.38017 | False |
| Inferno 86 | 2 | 7.20001 | 7.68592 | 7.78835 | False |
| Inferno 86 | 3 | 5.98162 | 6.21487 | 7.43265 | False |
| Inferno 86 | 6 | 6.99583 | 7.24024 | 7.68396 | False |
| Inferno 86 | 9 | 4.64447 | 6.20526 | 6.22859 | False |
| Inferno 86 | 5 | 7.70008 | 8.81692 | 9.56185 | False |
| Inferno 86 | 0 | 3.50642 | 3.77326 | 4.76653 | False |
| Inferno 86 | 1 | 5.44579 | 6.88127 | 7.13723 | False |
| Inferno 86 | 8 | 3.03508 | 3.82475 | 4.49248 | False |
| KK-SII | 8 | 5.56172 | 5.56172 | 5.56172 | True |
| KK-SII | 1 | 4.86797 | 4.868 | 5.03295 | False |
| KK-SII | 4 | 5.62448 | 5.62449 | 5.63824 | True |
| KK-SII | 2 | 6.29232 | 6.29232 | 6.29232 | True |
| KK-SII | 0 | 6.08872 | 6.08874 | 6.08875 | True |
| KK-SII | 7 | 5.91884 | 5.92259 | 5.93712 | True |
| KK-SII | 3 | 8.19309 | 8.19309 | 8.1931 | True |
| KK-SII | 5 | 6.29853 | 6.29854 | 6.32721 | True |

The [fit table](M4-fits.csv) lists the steering ratio, response delay in seconds, friction coefficients and load-normalized stiffnesses per radian. The [calibration table](M4-calibration.csv) lists session diagnostics.

## Regression checks

The M4 stack adds 782 Python lines. All 54 focused tests and the static checks passed.
The pressure holdout kept the same 5,927 session, lap and tire combinations in the same
folds as M3. The largest absolute prediction difference was 0.000 mbar and the MAE
remained 35.756568 mbar. Checksums for every committed lap export and the tire model
matched the originals. See the [three pull requests](https://github.com/m3rlin45/motorsports_data_notebook/stack/1141).
