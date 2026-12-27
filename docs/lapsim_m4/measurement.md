# M4 steering and yaw measurement

Run the lapsim `turns` module with the dataset root and output CSV path for
session calibration, turn counts and steady balance (degrees/g). The CSV
uses the session's own gyro alignment for diagnostic counts in the
`measured …` columns. The maneuver table retains the steering-based
`turn_type` so all folds share the same windows.

Center steering on the median reading on moving straights so a zero
offset cannot favor one direction. Compare the gyro with lateral
acceleration divided by speed to estimate clock delay and scale. This
reference approximates the course rate. During a skid the car can rotate
relative to its path, so use the aligned gyro to measure body rotation.

Hold out whole dates to keep laps from one day together. Group training
sessions by gyro installation, count each session once and take the median slope and delay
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

The percentile captures sustained demand while limiting the influence of
one noisy peak. Scaling by a fixed car coefficient makes the bands relative
to each car's capacity. Banking, surface conditions and setup can change
actual grip, so the bands describe demand and cannot establish tire saturation.

The steering rule calls a turn a direction change if steering goes below
−30° and above +30°. Measured labels apply these rules in order.

1. A slide takes precedence when steering and yaw have opposite signs,
   with magnitudes above 30° and 5°/s together for at least 0.2 s.
2. A direction change also requires yaw above +5°/s and below −5°/s
   for at least 0.2 s each. Otherwise use the grip class.

Using recorded signals keeps class membership independent of predictions.
A driver can steer both ways to catch a car still rotating one way. Requiring
a yaw reversal distinguishes that correction from a change in rotation.
Opposed steering and yaw suggest countersteering. Without direct tire slip
measurements, the slide label can also capture a quick correction or yaw lag.

The 30° threshold uses the same large steering excursion for both labels.
The 5°/s cutoff clears observed gyro scatter (99.9% within 2.2°/s).
Count consecutive samples times the median sample interval. The hold
duration is a judgment call. Five samples at 25 Hz reject brief crossings.
On 7,668 development turns, holds of 0.12, 0.20 and 0.32 s flagged 324,
221 and 111 turns respectively. Report the duration with the counts.

In 95% of the 221 flagged turns, the estimated sideslip swing exceeded
5°, compared with 9% of all turns. This estimate uses GPS course and
the same gyro, so it can corroborate the label but cannot validate it
independently. Error analysis motivated the check. The thresholds were
fixed from recorded signals before scoring this rule. See the
[measurement evidence](https://github.com/m3rlin45/motorsports_data_notebook/blob/29bae09febad485d2336da81c395243c8579dba8/docs/lapsim_m4/committee/r6/rule_frozen.md).

## Yaw-rate error

Compare predictions at recorded speed on identical windows and timestamps.
For each car and group, measure the error relative to the rotation recorded
over the same elapsed time. Squaring keeps left and right turns from
cancelling and gives larger errors more weight.

Within each continuous window, use `turns.squared_integral` on prediction
minus measured yaw rate and on measured yaw rate itself. Each interval
contributes its duration in seconds times the mean of the squared values
at its ends. This gives each second equal weight even when sampling varies.
Splitting a window at a shared fix preserves every interval exactly once.
Integrate windows separately to avoid counting gaps between turns.

Let E be the sum of the integrals of squared error, R the sum of the
integrals of squared measured yaw rate and T the total elapsed seconds.
The absolute RMSE is √(E / T) in °/s. The relative error from
`turns.yaw_error_pct` is **100 × √(E / R)**. Pooling before division
keeps the result defined through zero crossings. Empty groups, invalid
integrals and zero total measured rotation give an undefined percentage.

Show the percentage, elapsed time, turn count and date count for gentle,
medium, near limit, direction change and slide, plus all turns and all
turns without slides. The two totals show how much countersteering affects
the aggregate.
