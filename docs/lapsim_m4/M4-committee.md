# M4 steering replay experiments for the Inferno 86

**V1 misses the 10% target in every non-slide class.** On 27 development
dates, direction changes need the largest reduction (4.57 percentage
points). Near-limit turns contribute the most time, about half of the
58,575 seconds without slides. Test whether correcting the track
model at individual corners can reduce both errors
([#1197](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197)).

## How far V1 is from 10%

Use the [duration-weighted yaw metric](measurement.md#yaw-rate-error)
on identical time intervals for both predictors. The formula comparison
uses the same pooled duration for RMSE in °/s, with a margin of +0.25°/s.

These scores use the [V1 refit](committee/r6/f4/f4_run.py) with seed 814
on 27 development dates. The 10% target applies to the first four rows.

| Class | Turns | Dates | V1 | Simple formula | Gap to 10% (percentage points) |
|---|---:|---:|---:|---:|---:|
| Gentle | 831 | 27 | 12.18% | 12.30% | 2.18 |
| Medium | 2,378 | 27 | 12.55% | 14.61% | 2.55 |
| Near limit | 3,636 | 26 | 14.35% | 16.99% | 4.35 |
| Direction change | 602 | 26 | 14.57% | 17.54% | 4.57 |
| Non-slide total | 7,447 | 27 | 14.04% | 16.61% | — |
| Slide | 221 | 24 | 48.74% | 54.58% | — |
| All | 7,668 | 27 | 18.68% | 21.55% | — |

Use recorded steering, gyro yaw rate and lateral acceleration for classification. A slide requires
steering beyond 30° opposite yaw faster than 5°/s for at least 0.2 s.
Report slides separately and include them in the all-turn row. For a
direction change, steering must exceed 30° both ways and yaw must exceed
5°/s each way for at least 0.2 s each. Classify other non-slide turns by
grip level. Keep every circuit, date and corner in the report.

## Reproduce V1

Use the [development scripts](committee/README.md) and the
[refit](committee/r6/f4/f4_run.py). Scale both axle stiffness and grip by
the square root of relative axle load (`Tire.stiffness_power` and
`grip_power` both 0.5). Fix rear grip at 2.0 and rear stiffness at 35/rad.
Fit steering ratio and delay per car and front grip and stiffness per
setup. Draw up to 40 turns per setup and class. Minimize the mean of the
four class mean daily RMSEs in °/s with eight starts and 200 evaluations per start.
See [candidate.py](committee/data/candidate.py) and [harness.py](committee/data/harness.py)
for the fit used outside `bicycle.fit`.

In the 15 development fits with slides included, all eight starts agreed. No fitted parameter hit a
bound and no simulation went extreme at the fit or at ±10% steering ratio
or front grip. Three of nine free fits exceeded twice the lowest front
stiffness, triggering the [rear stiffness rejection criterion](committee/r3/decision.md).
No candidate is frozen. The `check-turns --classes measured` option has
unit coverage only. Running it on telemetry would score reserved dates.

## Archived experiments using equal weight per date

The [daily results](committee/r6/f4/f4_score.txt) and the comparisons below
use date-averaged errors.

- In 279 [braking turns](README.md), simulated sideways speed exceeded
  forward speed. Scaling stiffness and grip with the square root of load reduced the
  rear grip needed to avoid spins from 1.92 to 1.38. This and the class-balanced
  loss reduced steady gentle-turn overresponse. Rear grip from 1.8 to 2.5 and
  rear stiffness from 30 to 130/rad fit similarly, so yaw alone poorly
  constrains those parameters. [Vehicle experiments](committee/r3/issue-1137-comment.md)
- Cutting rear force with wheel slip, estimating tire effort from pedal inputs,
  reducing rear stiffness with force and adding lateral acceleration to the
  fit failed to improve the two-wheel model. V1 scored similarly on training
  and unseen dates. [Wheel slip](committee/r4/exp-y4.md) · [Pedals and rear stiffness](committee/r4/exp-y5.md) · [Joint fit](committee/r4/exp-y6.md)
- Slide prediction detected only 7% to 11% before onset at a 2% false-alarm
  rate. Holding the prediction through recognized slides helped on familiar
  circuits. [Prediction](committee/r4/exp-y2.md) · [Recognition](committee/r5/exp-w2.md) · [Hold](committee/r5/exp-w3.md)
- A learned correction reduced error on familiar corners. On unseen corners
  it increased gripping-turn error by 4.0 percentage points relative to V1.
  [Correction](committee/r4/exp-y7.md) · [Transfer test](committee/r5/exp-w1.md)

These [all-turn experiments](committee/r5/decision.md) used V1 fitted with
slides included. The scores below apply to that fit.

| All turns | Familiar circuits | Unseen circuit |
|---|---:|---:|
| Simple formula | 19.7% | — |
| Stable starts, default law | 17.9% | — |
| V1 | 17.2% | — |
| V1 with slide hold | 15.5% | 19.3% |
| V1 with learned correction | 10.8% | 17.9% |

On the [38-date comparison](committee/baseline.md), the published default
errors imply 45.5%, compared with 18.5% for the equal arm and 19.8% for
the formula.

## Test a track correction

Write down the mechanism, expected improvement and rejection criterion
before scoring. Hash the experiment specification. Test one change against
V1 with three draw seeds on the same development splits. Report duration-weighted errors for every
class, slides, all turns, the formula comparison, the ±10% perturbations
and results when a circuit is left out. Check whether gains persist when
the corner is unseen. See the [experiment protocol](committee/charter.md)
and [transfer checks](committee/cycle2.md).

The 11 reserved dates (outer folds 5 and 9) appeared in earlier training
analyses. All 38 dates contributed to the original diagnosis and slide
analysis. Any comparison on them is exploratory. V1 has no reserved-date
or chronological score. Obtain approval for these runs and freeze a
candidate before [chronology](README.md#chronological-stress-check-after-freeze).
Fresh dates are needed to establish generalization.

## Related work

| Issue | Idea |
|---|---|
| [#1197](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197) | Per-corner corrections of the track model on gripping turns: test on unseen corners and circuits |
| [#1198](https://github.com/m3rlin45/motorsports_data_notebook/issues/1198) | Slides: what was learned, and what modelling them would need |
| [#1199](https://github.com/m3rlin45/motorsports_data_notebook/issues/1199) | Transient response through 103 brief counter-steers and linked corners |
| [#1200](https://github.com/m3rlin45/motorsports_data_notebook/issues/1200) | Reproduce V1 and test generalization on unseen dates |
| [#1168](https://github.com/m3rlin45/motorsports_data_notebook/issues/1168) | Non-blocking findings from the review of the replay and its checks |
