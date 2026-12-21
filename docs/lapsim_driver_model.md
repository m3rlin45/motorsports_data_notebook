# Lap simulation: a driver model

The driver sets the share of a fixed car limit used to meet a target
stint pace. See [tire model](tire_model.md) §2.12 C5–C9 for the review
and implementation, D1–D3 for solver and wet tests, and §2.7 for
calculator responses. This design follows #202, #205, #312 and #327.

The [original proposal and debate](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/lapsim_driver_model.md#L1-L141) predate the final
rulings. The lead revised the draft after voting. The members did not
vote again. Treat exploratory figures as in-sample unless explicitly
held out.

## Decisions and status

The owner made seven decisions on 2026-11-23.

| # | decision | clause | ruling | the committee's default |
|---|---|---|---|---|
| 1 | The uniform knob measured from the new limit now, or today's knob until a stint-level test for a direction has been run | 0, 3.3 | **accepted now**; a direction is added only if the test of clause 3.3 finds one | accept now |
| 2 | m: how rare a moment counts as the car's | 1.1 | **20**, with the levels at 10 and 50 reported beside it | 20 |
| 3 | A dry day's level (about 2 %): the day's grip, or the driver's | 1.7 | **the driver's**: it goes into the knob | the driver's |
| 4 | The driven-axle drive limit: the Inferno 86 only, or all three cars | 1.3 | **all three cars** | the Inferno 86 only |
| 5 | "Higher than has ever been attained": than any lap, or than the sum of the best segments | 1.8 | **any lap**; the sum of the best segments stays a diagnostic | any lap |
| 6 | A wet day's water level: solved from the target lap time, or a wetness input | 1.6 | **from the target lap time**, the driver held at their typical wet use | from the target lap time |
| 7 | A target outside the logged range of pace: answered and flagged, or refused | 3.4 | **answered and flagged** | flagged |

The fourth ruling includes formula cars despite confounding by the
simulation's higher trough speed. On 2026-11-24 the owner chose each
sensor's own peak for cornering and retained the P90 of straight stop
peaks for braking. The measured limits, re-read uses, max driver,
driven axle, tire-frame tables and braking diagnostic are built.
The solver now caps use. Dedicated wet terms did not qualify.
The scatter sampler and phase-specific control remain proposals.

## 0. What can be inferred

One driver's logs cannot distinguish unused grip from a weaker car
driven to its limit. Combine the car's best observed moments as a
working limit, subject to shared sensor error. Held braking was only
about 80% of the measured limit near typical pace. Using the full
braking limit masked phase errors even at the correct lap time.
Separate held level and shape from the braking envelope.

## 1. Car limits

1.1 For cornering use the expected best of m passes without replacement.
Read tire lateral divided by load from Doppler and corrected IMU,
each at its own peak. Account for independent noise. Aggregate across
grip-limited corners with ≥2m passes and report day-bootstrap uncertainty.
Label borrowed car levels where local observations are missing. A
shared line error or kerb survives averaging. A capped distribution
can need more correction than a bell-shaped one. Own peaks may read
1.1–2.7% high relative to measuring at the other sensor's peak.

1.2 Keep `mu_b` from straight-line peaks net of drag and grade.
Report best-of-m sustained braking alongside. That statistic gave a
lower limit. Keep measured braking shape.

1.3 Use the static rear share of available grip for drive (0.47
Inferno 86 and 0.58 formula cars). This ignores rearward weight
transfer. Seek independent evidence from wheel slip or held-out runs.

1.4 Saturated inputs constrain car terms. Full throttle near the grip
limit still falls 0.015–0.030 g short after cornering drag. Do not fit
a driver term to it. Keep power, drag and shift loss with the car.

1.5 No fitted speed axis. Downforce would require stated car inputs.

1.6 Wet cornering and braking may differ. Initial estimates compared
equal wet and dry pass counts with only one to four wet days per
cell. Solve effective use from time without a water input. Gate D2
uses logged same-day comparisons. Separate wet braking and wet-line
terms missed entry thresholds. Use dry tables at wet pace and extend
support to the slowest wet laps.

1.7 Put dry day variation (~2%) into driver use. Keep the day's
powertrain and air with the car. The phase error from that convention
was estimated at 0.4–0.8% of heat.

1.8 Compare the max driver with the best logged lap for each car and
layout in equal air and powertrain. Any faster logged lap challenges
the limit. Keep the expected best of m times per segment stitched
together as a diagnostic. Report margins for each new day.

1.9 Retain the car's own path for reading limits. Track-line curvature
changed the composite by at most 1.1% and left all ten margins positive.
See [original limits and sensitivity](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/lapsim_driver_model.md#L167-L245).

## 2. Driver

Read braking use and shape once per car against the limit (C7, C9).
Keep the driver's daily shift point. Lift before braking (0.14–0.32 s)
and brake build (0.34–0.44 s) were observed. Keep onset off pending
retest. Do not add a separate exit shortfall. The proposed scatter
model has corner events with related phases, plus lap and stint levels.
Observed within-corner/day spread was 2.4–3.8% by one reading, with
about 2% slow-side errors. Recover the tail before relying on it.

## 3. Pace control

3.1 Solve u = exp(−q) for the typical lap. Cap cornering at 1 and
braking at min(1, brake_use × u). At q = 0 driver habits still apply.
For negative q only braking rises, to full at q = ln(brake_use).
That end lap keeps the held shape. The max driver disables habits.
Report laps needing negative q.

3.2 With scatter the proposed corner use is min(1, exp(−q−ε)).
Currently solve the typical lap at ε = 0. Do not target expectation
until the sampler passes recovery.

3.3 Keep a uniform share across phases and corners. Test a proposed
direction through planted recovery, rejection of spurious directions
on uniform data and within-day stint contrasts (which can reject
only). Uniform use shifts braking points the logs hold fixed. The
Inferno's braking rises less with pace, formula braking more. Slow
corners have sharper minima in the logs.

3.4 Carry use across layouts. Flag extrapolation outside logged pace
or slower than supported wet pace. Report `no_solution` for targets
faster than the end lap. The calculator answers at the fastest knot.

## 4. Different ways to reach the same lap time

4.1 At Sodegaura, Inferno 86 laps at a fixed time show a continuum
of corner tradeoffs. Clustering finds no distinct styles. Release,
exit and straights each vary by 0.15–0.18 s, apex and stop by ~0.1 s.

4.2 Sample the scatter in §2 at the selected use. For a fixed time
solve only the lap level for each draw. Weight by the prior density
divided by lap-time sensitivity and report effective sample size.
Both solvers need scales per lap and node.

4.3 Use these draws for stint heat uncertainty and the max driver's
ledger of corner success and time by phase against the composite.
They change mean heat by under 0.3%. Keep them out of the gate.
A single draw scores 31/76 and averaging blurs the lap.

4.4 At fixed time the sampler captures only a third to half the
observed heat spread. Recover planted correlations and the tail
before reporting uncertainty.

## 5. Tests

- Reparameterizing limit and use should reproduce each lap at its
  time exactly for identical kernel inputs, within 1.5% if re-read.
  Check the baseline score, heat and carried pace separately.
- Bound all uses at 1. Test every later term against §2.12 C7 and
  planted recovery through the full pipeline at measured noise.
- Test limits with bell-shaped and capped peaks, slow-side errors
  and a shared sensor offset. Report stability with added days and
  compare bias with the stated range. Keep unseen-layout heat no
  worse and report max-driver margin every run.

## 6. Remaining design

The [staged plan](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/lapsim_driver_model.md#L332-L367) continues with per-node and per-lap
scales in both solvers, a validated sampler and heat uncertainty,
wet composites if supported, and the stint-level direction test.
Require evidence before adding radius, speed, day or onset terms.
The highest corner, P99 limit and E* selection gate were dropped.

## 7–9. Review and deciding tests

The [vote, test results and literature notes](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/docs/lapsim_driver_model.md#L368-L453) distinguish
data from expert judgment. Selection on lap time alone reproduced
apex slopes of 2.0–2.4% per 1% pace without a pace control. E* failed
to separate alternatives even when the uniform model generated the
data. The KK-SII lateral comparison was invalid because the plant
overstated scatter. Within-day slopes cannot settle whether driver
shortfalls vary by phase.
