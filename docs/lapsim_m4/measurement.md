# M4 steering and yaw measurement

Run the lapsim `turns` module with the dataset root and output CSV path for
session calibration, turn counts and steady balance (degrees/g). The CSV
uses the session's own gyro alignment for diagnostic counts in the
`measured …` columns. The maneuver table retains the steering-based
`turn_type` so all folds share the same windows.

For prediction, hold out whole dates. Group training sessions by gyro
installation, count each session once and take the median slope and delay
separately. Pass these to `turns.measured_windows` for both sides of that
fold. A missing training installation leaves calibration unavailable.
Never use the diagnostic CSV's calibration or labels to score held dates.
Yaw rate is the raw gyro at position time plus delay, divided by slope.

## Fixed labels

Use the same window boundaries for both classifications. Steering beyond
10° at speeds above 12 m/s marks activity. Join gaps shorter than one
second within a continuous usable block and keep turns lasting at least
one second. Grip uses the 95th percentile of absolute lateral g divided
by the car's fixed friction coefficient. Gentle is below 0.5, medium is
0.5 to below 0.8 and near limit starts at 0.8.

The steering rule calls a turn a direction change if steering goes below
−30° and above +30°. Measured labels apply these rules in order.

1. A slide takes precedence when steering and yaw have opposite signs,
   with magnitudes above 30° and 5°/s together for at least 0.2 s.
2. A direction change also requires yaw above +5°/s and below −5°/s
   for at least 0.2 s each. Otherwise use the grip class.

A hold counts consecutive samples times the median sample interval.

## Yaw-rate error

For each car and group, pool squared prediction errors and squared
measured yaw rates over the same samples within each date. Divide each
sum by the date's sample count and take its square root. Give dates equal
weight. `turns.yaw_error_pct` returns 100 times mean daily RMSE divided by
mean daily measured RMS. Empty groups and zero denominators are undefined.

For Inferno 86 at recorded speed, target **at most 10% in each of the four
non-slide classes** on unseen dates. Show every class,
including slides, plus all turns and all turns without slides. Keep slide
errors visible. Exclude slides from both fits and the four-class comparison. Report counts
of turns and dates alongside each score.

The four non-slide classes are gentle, medium, near limit and direction
change. The existing Inferno 86 comparison requires all four to be present
and the candidate yaw RMSE in each to be at most the simple steering
formula's RMSE plus 0.25°/s. Report this comparison separately from the
10% target.
