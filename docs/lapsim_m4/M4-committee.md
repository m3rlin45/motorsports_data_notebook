# M4 steering replay experiments for the Inferno 86

**V1 misses the 10% target in every non-slide class.** On 27 development
dates, direction changes need the largest reduction in normalized daily
yaw-rate error. Near-limit turns account for 58.7% of the non-slide squared
error at seed 814. Test whether correcting the track
model at individual corners can reduce both errors
([#1197](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197)).

## How far V1 is from 10%

Each date contributes equally. Divide the mean daily yaw-rate RMSE by the
mean daily RMS measured yaw rate on the same fixes and multiply by 100.
Also check that daily RMSE averaged across dates is at most the simple
formula's result plus 0.25°/s in each class. See the
[measurement procedure](measurement.md) and [recorded scores](committee/r6/f4/f4_score.txt).

| Turn class | Turns | V1, seeds 814–816 | Simple formula | Gap to 10% (percentage points) |
|---|---:|---:|---:|---:|
| Gentle | 831 | 11.06–11.18% | 11.32% | 1.06–1.18 |
| Medium | 2,378 | 11.53–11.64% | 13.03% | 1.53–1.64 |
| Near limit | 3,636 | 13.54–13.66% | 16.08% | 3.54–3.66 |
| Direction change | 602 | 14.57–14.71% | 17.75% | 4.57–4.71 |
| All without slides | 7,447 | 13.29–13.38% | 15.83% | — |
| Slides (seed 814) | 221 | 48.2% | 55.2% | — |
| All turns (seed 814) | 7,668 | 17.3% | 20.1% | — |

The formula and replay use identical turns. Use recorded steering, gyro
yaw rate and lateral acceleration for classification. A slide requires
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
four class scores in °/s with eight starts and 200 evaluations per start.
See [candidate.py](committee/data/candidate.py) and [harness.py](committee/data/harness.py)
for the fit used outside `bicycle.fit`.

In the 15 development fits with slides included, all eight starts agreed. No fitted parameter hit a
bound and no simulation went extreme at the fit or at ±10% steering ratio
or front grip. Three of nine free fits exceeded twice the lowest front
stiffness, triggering the [rear stiffness rejection criterion](committee/r3/decision.md).
No candidate is frozen. The `check-turns --classes measured` option has
unit coverage only. Running it on telemetry would score reserved dates.

## What improved replay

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
V1 with three draw seeds on the same development splits. Report every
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
