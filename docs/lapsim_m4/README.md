# M4 steering replay for the Inferno 86

**Reach 10% or less normalized daily yaw-rate error in each non-slide turn class**
at recorded speed. V1 scores 11.06% to 14.71% across the four classes on 27
development dates. It beats the simple formula in each class. The default
fails all four comparisons. [#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137)
remains open before M5.

- [Measurement](measurement.md) defines the classes and daily error. Compare each
  class against the simple formula with a margin of +0.25°/s. Report slides and all turns alongside the four classes.
- [Experiment results](M4-committee.md) give the class scores, V1 fit recipe
  and evidence for the next test. [Scripts and reports](committee/README.md)
  include the instructions for rebuilding the development data.
- [Test per-corner track corrections](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197)
  on gripping turns. Compare against V1 on the same dates and check whether
  improvements transfer to unseen corners and circuits.
- Keep new experiments on development dates. No candidate is frozen.
  Get owner approval before scoring V1 on reserved dates or running chronology
  ([#1200](https://github.com/m3rlin45/motorsports_data_notebook/issues/1200)).
  Running `check-turns` with a new variant or class selection scores reserved dates.

## Replay the saved fits

From the repository root with the tracked tire dataset, run

```sh
uv sync --extra app --extra tire-etl --extra tire-model
uv run --no-sync python scripts/resume_m4.py
```

The [script](../../scripts/resume_m4.py) rebuilds both arms from the
[checkpoint](M4-balanced.csv) without optimizing. The [completed replay](committee/baseline.md)
verified 144 fits across nine folds per arm. No partial results or local caches
are needed. The script checks window identities and training selections and
uses the archived formula RMSEs (rounded to CSV precision).

* Check `workspace/lapsim/m4/held.csv` for 11,226 distinct windows per arm,
  38 dates and 2,260,393 fixes each. Errors are sums of squares. Check for
  nonfinite values before aggregation. Extreme flags use every 5 ms step.
* Compare `workspace/lapsim/m4/daily.csv` with [review.csv](review.csv).
  Verify the formula column first. Inspect paired dates, worst dates, means
  with each date left out, extreme counts and fixed perturbations.

## Recorded-speed experiments on 38 dates

[Original report](M4-report.md) · [Failure diagnosis and trace](M4-diagnosis.md)
· [Per-turn errors](M4-turn-diagnostics.csv) · [Paired dates](days.csv)
· [Stable fits](M4-refit.csv) · [Curve fits](M4-curve.csv)

The [saved-fit replay](committee/baseline.md) and the original experiments
use the same 38 Inferno 86 dates. Pool squared yaw-rate errors over fixes
within a date, take RMSE, then average dates equally. Each class must be
within 0.25°/s of the formula or better. The overall row is descriptive.

| Type | Turns | Dates | Formula °/s | #1140 | Stable | Curve | Sample | Equal |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Gentle | 1,150 | 38 | 1.141 | 2.782 | 1.450 | 1.292 | 1.489 | 1.235 |
| Medium | 3,439 | 38 | 2.036 | 3.566 | 2.080 | 2.036 | 2.148 | 1.964 |
| Near limit | 5,328 | 37 | 3.192 | 9.494 | 2.937 | 2.860 | 3.024 | 3.022 |
| Direction change | 1,309 | 37 | 6.427 | 11.471 | 5.616 | 5.555 | 5.702 | 5.821 |
| All | 11,226 | 38 | 3.951 | 9.086 | 3.576 | 3.503 | 3.663 | 3.683 |

Sample missed the gentle limit. Equal met all four margins but reached the
rear stiffness bound in every fold. Increasing front grip by 10% produced
33 extreme simulations for equal and 41 for sample. The best start used
the full evaluation budget in sample fold 3 and equal fold 4. Sample's
three best losses disagreed by over 1% in fold 3.

In #1140, 279 turns with simulated sideways speed above forward speed
accounted for 80.74% of pooled squared error. All involved braking.
Stable starts removed these extremes but missed gentle by 0.058°/s.
The curve met all four margins and improved on stable on 34/38 dates
overall and 37/38 for gentle turns. Steady gentle overresponse persisted
(+1.122 to +0.792°/s). Both variants reached rear grip 2 and stiffness
45/rad bounds in every fold. Treat these as fit limits, not measurements.

The top three training errors agreed within 1% in 0/9 original folds and
9/9 for each variant. The curve had no nominal extremes but two with
10% higher front grip. Recorded speed imposed as forward speed can allow
unphysical total speed at large sideslip. Sideslip is unmeasured. Reuse
of dates for diagnosis limits generalization. The experiment table does
not establish pedal-driven or KK-SII accuracy.

In the paired CSVs, simple is the formula, control is stable and alt is
the named method. Suffixes flo/fhi and rlo/rhi change front grip and
steering ratio respectively by −/+10% without refitting.

## Reproduce the completed methods separately

```sh
just tire-lapsim maneuver-windows
just tire-lapsim check-turns --workers 10
just tire-lapsim check-turns --workers 10 --experiment stable
just tire-lapsim check-turns --workers 10 --experiment curve
```

The first check reproduces the original comparison. Each opt-in run
writes its own `workspace/lapsim/turn_fits_NAME.csv` and
`workspace/lapsim/reports/Turns_report__NAME.md`. See
[§2.12](../tire_model.md#steering-on-unseen-dates-792) for calibration.
Use hash_fold(date, k=10, seed=0), with fold 7 empty. Refit gyro calibration,
formula and tires on training dates only. Seed 814 selects 32 turns per
setup A/B/C. Stable tries the product of ratios 12/16, rear grip 1.6/1.9
and rear stiffness 25/40 per radian with 75 ms delay, front grip 1.283
and front stiffness 75% of rear. Curve keeps these starts and replaces
tanh(z) on both axles with z/(1+z⁴)^(1/4), where z is linear lateral
demand divided by remaining grip. Multiply by remaining grip, returning
zero when exhausted.

Sample and equal use tanh and the stable grid. Shared rows preserve
the exact ordered draw of eight turns per setup and class, cycling through
shuffled date buckets without replacement (seed 814). Sample ranks by
pooled error. Equal minimizes mean RMSE across 12 groups using residuals
`e / sqrt(n * sqrt(mean(e²) + 1e-12))` within a group of n fixes.
For each fold and arm take the lowest training_loss of eight starts.
x0–x3 are ratio, delay in seconds, rear grip and stiffness. x4–x9 are
front grip and stiffness pairs for A, B and C.

## Chronological stress check after freeze

Keep the sealed baseline scores out of selection.
Rebuild both stable and the frozen candidate from the checkout. These
12 dates already appeared in the exploratory comparison. Seek fresh
dates separately before making any claim of generalization.

| Setup | Last floor(n/3) dates | Earlier training dates | Held turns |
|---|---|---:|---:|
| A | 2025-05-05, 2025-05-17, 2025-05-19, 2025-05-24 | 9 | 1,325 |
| B | 2025-11-01, 2025-12-14, 2026-01-05, 2026-01-11, 2026-01-12, 2026-02-07 | 25 | 1,381 |
| C | 2026-10-23, 2026-11-14 | 36 | 277 |

1. Use `windows` in the recovery script. For each block retain dates
   through its end and set fold to 1 from its first date onward, 0 before.
   Call `turn_score._split(data, 1)` for training-only gyro calibration.
   Earlier held blocks enter later training. Check disjoint sessions.
2. Concatenate held rows A/B/C in original window order. Expect 2,983 turns
   and 619,212 fixes. The LF CSV with header `window_id,day,kind,period,samples`,
   ISO dates and no index has SHA256
   `c1f4f7204dc8ffa134d7370ece8bac5ddbe4f219abc49092152483b563608b8a`.
3. Follow `turn_score._score` with these splits. Refit the simple formula
   per setup and call `bicycle.fit` with stable and the frozen method.
   Split 96 training turns evenly over available setups (96, 48, 32 each
   respectively). Use recorded speed, identical initial yaw, steering,
   bank and grade. Never reuse the hash-fold formula errors for chronology.
4. Report all starts, agreement, bounds and the same paired diagnostics as
   above. Reject nonfinite output. Keep stress results separate from selection.
