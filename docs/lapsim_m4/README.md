# Pick up M4 steering accuracy work

**Handed over on 2026-12-26 after a research committee's two cycles.** Start with this directory at the top of the
[PR stack](https://github.com/m3rlin45/motorsports_data_notebook/stack/1141).
The checkout includes the earlier PRs and the data. [#1137](https://github.com/m3rlin45/motorsports_data_notebook/issues/1137)
remains open before M5. The default still fails all four Inferno 86 checks.
No candidate has been frozen or validated on fresh dates, and no default has changed.

## Read these first

1. [M4-committee.md](M4-committee.md): where the work stands, the figure of merit, what was established, the dataset rules the
   owner ruled on, what is not authorised, and the open ideas with their issues.
2. [committee/](committee/README.md): the committee's record (memos, pre-registered reports, scripts, the harness).
3. The rest of this file: the state at the earlier pause, which the committee started from. Its recovery check has been done
   (`committee/baseline.md`): `scripts/resume_m4.py` replays cleanly, and neither unfinished arm was a candidate.

## The stack

| PR | What it adds |
|---|---|
| #1138 to #1140 | Calibration and turn labels, the two-wheel replay and its fit, the held-out score |
| #1150, #1151 | Opt-in experiments: stable starts, the fourth-power curve |
| #1152 | The earlier pause: saved fits, `scripts/resume_m4.py`, this directory |
| #1201 | The load law: `Tire.stiffness_power` and `grip_power`, opt-in; variant V1 uses 0.5 for both |
| #1202 | Measured classes: `check-turns --classes measured` labels slides and leaves them out of fitting, and a direction change needs a yaw reversal; the report gains a percentage-of-turn-rate column. Unit tests only, not run on telemetry |
| #1203 | The committee's record, `committee/` |
| #1204 | The handover: this file and `M4-committee.md` |

Nothing in the stack is merged. #1150 onward are drafts.

## What to do next

- **Decisions that are the owner's:** whether V1 gets its held-out read, and whether the measured classes become the default
  ([#1200](https://github.com/m3rlin45/motorsports_data_notebook/issues/1200)). Do not run `check-turns` with a new variant or
  new classes before that: it scores the held-out dates.
- **The next experiment the committee would run:** per-corner corrections of the track model on gripping turns
  ([#1197](https://github.com/m3rlin45/motorsports_data_notebook/issues/1197)).
- **Parked:** slides ([#1198](https://github.com/m3rlin45/motorsports_data_notebook/issues/1198)), the remaining class questions
  ([#1199](https://github.com/m3rlin45/motorsports_data_notebook/issues/1199)), review findings
  ([#1168](https://github.com/m3rlin45/motorsports_data_notebook/issues/1168)).

## The earlier pause: first action then (done by the committee)

The steps below are kept as written at the earlier pause, before the committee existed.

From the repository root with the tracked tire dataset, run

```sh
uv sync --extra app --extra tire-etl --extra tire-model
uv run --no-sync python scripts/resume_m4.py
```

The [script](../../scripts/resume_m4.py) rebuilds both arms from the
[checkpoint](M4-balanced.csv) without optimizing. All nine sample folds
and eight equal folds had been scored when work stopped during equal fold 4.
The script replays all folds so no partial results or local caches are needed.
It checks window identities and training selections and uses the archived
formula RMSEs (rounded to CSV precision). This recovery path has had static
and checkpoint checks only. Full replay remains to be verified.

* Check `workspace/lapsim/m4/held.csv` for 11,226 distinct windows per arm,
  38 dates and 2,260,393 fixes each. Errors are sums of squares. Check for
  nonfinite values before aggregation. Extreme flags use every 5 ms step.
* Compare `workspace/lapsim/m4/daily.csv` with [review.csv](review.csv).
  Verify the formula column first. Inspect paired dates, worst dates, means
  with each date left out, extreme counts and fixed perturbations.
* Have reviewers independently assess numerical convergence, vehicle
  physics and validation design. Sample fold 3 hit the evaluation budget
  at its best start and its three best losses disagreed by over 1%.
  No final sampling comparison, committee decision or second round exists.
  Record the decision on #1137. Freeze a candidate before chronology.
  Keep the thresholds fixed and leave default changes to the owner.

## Evidence at the earlier pause

[Original report](M4-report.md) · [Failure diagnosis and trace](M4-diagnosis.md)
· [Per-turn errors](M4-turn-diagnostics.csv) · [Paired dates](days.csv)
· [Stable fits](M4-refit.csv) · [Curve fits](M4-curve.csv)

These are pre-pause recorded-speed experiments on the same Inferno 86 dates.
The new CLI options package the methods. They have not been rerun for this
handoff. Pool squared yaw-rate errors over fixes within a date, take RMSE,
then average dates equally. Each type must be within 0.25°/s of the formula
or better. The overall row is descriptive.

| Type | Turns | Dates | Formula °/s | #1140 | Stable | Curve |
|---|---:|---:|---:|---:|---:|---:|
| Gentle | 1,150 | 38 | 1.141 | 2.782 | 1.450 | 1.292 |
| Medium | 3,439 | 38 | 2.036 | 3.566 | 2.080 | 2.036 |
| Near limit | 5,328 | 37 | 3.192 | 9.494 | 2.937 | 2.860 |
| Direction change | 1,309 | 37 | 6.427 | 11.471 | 5.616 | 5.555 |
| All | 11,226 | 38 | 3.951 | 9.086 | 3.576 | 3.503 |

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

Both unfinished arms use tanh and the stable grid. Shared rows preserve
the exact ordered draw of eight turns per setup and class, cycling through
shuffled date buckets without replacement (seed 814). Sample ranks by
pooled error. Equal minimizes mean RMSE across 12 groups using residuals
`e / sqrt(n * sqrt(mean(e²) + 1e-12))` within a group of n fixes.
For each fold and arm take the lowest training_loss of eight starts.
x0–x3 are ratio, delay in seconds, rear grip and stiffness. x4–x9 are
front grip and stiffness pairs for A, B and C.

## Chronological stress check after freeze

Earlier baseline runs were sealed. No scores were read or included here.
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
