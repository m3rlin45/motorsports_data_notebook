# Telemetry windows and frozen validation splits (M0.4)

Select a content-addressed release from the M0 inventory and release workflow.
The window index reads `tire_etl.telemetry.TelemetryReader` and
uses the release's session, lap and stint identities. It covers every session
in that release, including circuits outside the first three M0 layouts.

~~~sh
uv run python -m motorsports_data_notebook.tire_model.lapsim.telemetry_windows \
  --releases-dir /path/to/releases --release-id RELEASE_ID \
  --standing-release-id BASELINE_RELEASE_ID \
  --output-dir workspace/lapsim/m0/windows --workers 4
~~~

Omit `--standing-release-id` to freeze the standing comparison on the input
release itself. For paired calculator evaluations, specify the same baseline
release in both runs. Give each evaluated release its own output directory.
The release and all listed file hashes are checked on open. Worker count does
not change the order of results. Rerun the command in a second output directory
and compare `manifest.json`; it identifies the release, the baseline release,
measurement and selection implementations and digest of every result. An existing
frozen directory is verified and reused when the inputs match; a changed input
requires a new directory.

## Timeline and consumer eligibility

`windows.jsonl` contains session, source, lap and stint keys and half-open
bounds on the logger's session clock. The raw `t_session_s - t_lap_s` recovers
a logger lap start; its reported lap duration supplies the end even when
measurements go missing. Clock overlaps and unlocatable laps are exposed in
the index and `coverage.json`. Missing measurements do not compress time.
Stints incorporate laps and intervening time in their bounds, with recording
gaps also represented explicitly. Restarts are point events with the native
source identity and release offset. A note that reports new tires is a
session-level observation with unknown exact time. The tire set, compound
and available note evidence are on the window. Out-laps, in-laps, stops
and laps outside the track-building pace mask remain in the same index.

The query uses a 0.2 s grid on each logger lap, offline shared motion
measurements (speed, lateral and longitudinal acceleration, yaw) and causal
pressure, temperature and control measurements. An interval is split when
either consumer's measurement eligibility or its maneuver label changes.
The shared reader provides each measurement's validity and rejection reason.
The window contains valid counts and reason and source breakdowns per channel.
`entry_state` is the calibrated reading on the first query, null if absent.
Use the session ID, query time and `TelemetryReader.aligned` to inspect the
raw value, sample identity, calibration and timing behind a reading. A
recording gap has no query measurements and explicit exclusions.

- `dynamics_eligible` requires all four shared motion readings on every query.
- `tire_eligible` requires all four corner pressures on every query. The
  temperature coverage is separately recorded. The pressure comparison,
  thermal-input preparation and anchor rules remain in the actual tire model.
- Reuse the intersection for tasks that need simultaneous complete pressure
  and motion. A motion-only interval is available to lap analysis even when
  pressure is absent. A tire-only interval remains available to the tire
  analysis when motion is absent. Neither consumer restores rejected samples.

These are measurement eligibility flags. They do not replace the fitting or
scoring eligibility, anchor, lap pace, replay and target independence tests
of the actual consumers. The index covers all conditions; dry is the starting
regime of the blocked diagnostic. Conditions use the existing weather and
owner overrides. `coverage.json` gives the four eligibility populations by
car, layout, powertrain, condition and maneuver, with reason counts and total
elapsed time. Its `examples` traces an out-lap, a no-TPMS motion interval and
a stint with both eligible and rejected pieces, when present.

### Maneuver index

Thresholds are fixed in physical units in `telemetry_windows.py` and are
independent of observed track pace and fitted car parameters. Motion windows
include steady turns (absolute lateral acceleration ≥0.35 g), reversal
shoulders (±0.25 g around a sign change), straight coasts (near-zero
acceleration, throttle closed and brake off), pulls (acceleration ≥0.15 g
and throttle ≥80%), pull candidates with unavailable throttle, braking
(acceleration ≤−0.3 g or brake >2 bar), gear changes, and crest candidates
(negative pitch rate or an observed GPS altitude rise followed by a fall).
The maneuver list uses precedence to index disjoint intervals. It retains
other motion, slow movement, stops and motion gaps. A candidate label still
needs the model's more specific signal, geometry and independent target
criteria, especially for crests and pulls. `WINDOW_VERSION` changes when
selection rules or thresholds change.

## Frozen splits

### Standing calculator comparison

`standing_splits.json` calls the existing `validate._pick_holdout_sessions`
through `pressure_gate.load_production` with the refined reader. It records a
maximum of 20 time-sorted folds, two sessions per original track/car/condition
bucket, minimum ten dry or three wet sessions. It pins the pressure fit and
scored session populations and reports shared dates and source tokens.
The recipe is the historical session comparison from
[calculator evaluation](calculator_evaluation.md). Its same-day sibling and
short-session limitations are tracked independently in #269. This membership
is intended for paired regression evaluation under #847. For the original
compatibility selection use the previously frozen manifest and its release,
or reproduce the freeze using the implementation in [PR #915](https://github.com/m3rlin45/motorsports_data_notebook/pull/915).

### Date, prospective and layout tests

`blocked_splits.json` allocates whole dates across the archive. Its index ties
sessions to source IDs, decoded identity groups, archive recording group IDs,
associated camera content digests and candidate companion links. A duplicate
spanning dates quarantines all affected dates. A date containing wet and dry
sessions remains whole even though the diagnostic currently scores dry
observations only. Unassociated media is in the release inventory and is
outside the diagnostic observations.

- Reserve the latest date of every observed raw-car/powertrain/target-layout
  cell in a prospective pool. A prospective fold fits only earlier dates.
- Rotate each remaining date in an observed cell. Fit the same layout and
  matched configuration using other historical dates.
- Transfer each Inferno 86 engine separately across Fuji GP, Tsukuba 2000 and
  Sodegaura. Transfer each KK configuration separately between Fuji GP and
  Tsukuba 2000. The donor layout set excludes the target. Date reservations
  apply to transfer too. Every fold records the full date membership and its
  scoped fit and score session subsets. Date and transfer tests score development
sets while all reserved prospective dates stay blind. Prospective folds score
only their designated blind dates, using earlier training dates. The second engine is never lent to
  the first, and KK-F and KK-F-V2 are separate configurations. Unknown
  powertrain history is visible and cannot establish matched engine transfer.

`fold_scores.json` compares observed motion distributions on these real folds.
For each maneuver the median of training date medians of mean longitudinal
acceleration is the reference for held-out descriptive absolute and signed
differences in g with each test date weighted equally. Require at least two training dates, retain the sample and date
counts, and flag unsupported cells. This conditional diagnostic uses observed
maneuver labels and shared measurement validity. Acceleration participates
in maneuver selection (including coasting, pulling and braking), so the
conditional differences receive no predictive or independent validation credit. It makes no use of exported
car models, target track lines or learned pace, setup or alignment priors. It
measures the ability to transfer a simple maneuver-level statistic. Full
lap simulation and pressure comparisons require their own training-fold
refits and reconstruction of log-derived tracks, setup and heat inputs. Use
the existing `fold_tracks` and strict pressure holdout machinery for those
analyses. The shipped all-data exports are separate from these tests.

`SPLIT_VERSION` identifies the policy. The selection manifest pins the source
release, output digests and implementation. New sessions enter a new release
and produce a new selection. A previous release and selection can still be
loaded using their recorded identities.

~~~sh
uv run pytest -q tests/tire_model/lapsim/test_telemetry_windows.py
~~~

The tests exercise camera content aliases spanning dates, prospective
membership with mixed conditions, wrong-engine contamination, deterministic
membership, and overlapping windows. They also trace a checked-in KK-SII
session across pressure, motion and recording gaps with its native clocks
and shared reader.

## Observed support at the first freeze

The [release comparison](telemetry_results.md) identifies the inputs.
Across the whole archive there are 313,601 intervals, 113 events, 3,756
laps and 399 stints. The two failed extractions lack a timeline. The three
requested layouts have 249,855 intervals. Counts measure availability on
the common timeline before any model-specific pace, anchor or fit filter.

| Car | Layout | Both | Motion only | Tire only | Neither |
|---|---|---:|---:|---:|---:|
| 718 Cayman | Sodegaura | 0 | 147 | 0 | 5 |
| Inferno 86 | Fuji GP | 31,046 | 5,296 | 23 | 33 |
| Inferno 86 | Sodegaura | 44,423 | 56,441 | 35 | 211 |
| Inferno 86 | Tsukuba 2000 | 15,586 | 6,112 | 10 | 24 |
| KK-F | Fuji GP | 0 | 10,828 | 0 | 15 |
| KK-F | Tsukuba 2000 | 18,160 | 10,458 | 2 | 68 |
| KK-F-V2 | Fuji GP | 9,168 | 399 | 2 | 17 |
| KK-F-V2 | Tsukuba 2000 | 2,829 | 119 | 1 | 8 |
| KK-SII | Fuji GP | 1,749 | 5,163 | 4 | 15 |
| KK-SII | Tsukuba 2000 | 21,762 | 2,577 | 31 | 69 |
| RX8 | Sodegaura | 0 | 1,905 | 0 | 15 |
| SFJ | Fuji GP | 0 | 5,077 | 0 | 22 |
| **All** | | **144,723** | **104,522** | **108** | **502** |

Inspect `coverage.json` under `examples`. Motion-only window `07373672…`
retains 25.04–429.64 s with all four pressures missing. Out-lap window
`4b123bb4…` retains pressures at 363.8–365.8 s across a motion boundary.
Stint `b9eeb8fc…` keeps 22.902 s of elapsed time including the rejection
at `e2041d1f…` and retained interval `97af82b7…`. The two consumers have
separate exclusion lists. For example 11,685 of 27,386 braking windows
and 15,219 of 32,595 steady turns have motion alone. The `cells` array
gives all maneuvers by car, powertrain, layout and condition.

The 86 blocked folds reserve 14 distinct dates, with zero quarantined
dates. Each diagnostic cell represents one maneuver in one fold. Repeated
exposures across folds are correlated.

| Test | Folds | Supported cells | Insufficient training dates | Empty test | Unknown engine |
|---|---:|---:|---:|---:|---:|
| Within layout, whole date | 59 | 172 | 148 | 152 | 0 |
| Layout transfer | 12 | 28 | 31 | 21 | 16 |
| Later dates | 15 | 33 | 72 | 15 | 0 |

Each supported Inferno transfer has seven maneuvers. The ranges below
cover their descriptive mean absolute differences in longitudinal g.
No powertrain pooling or borrowing of a target layout's line was used.

| Held-out layout | Engine | Scored windows | Range in g |
|---|---|---:|---:|
| Fuji GP | First | 16,636 | 0.029–0.359 |
| Fuji GP | Second | 2,476 | 0.034–0.448 |
| Tsukuba 2000 | First | 4,864 | 0.024–0.376 |
| Sodegaura | First | 10,719 | 0.026–0.401 |

Second-engine Sodegaura has 8,111 test windows but insufficient donor
dates. Tsukuba lacks second-engine test exposure. The historical KK-F
and KK-F-V2 cells have no matched test and donor combination meeting the
support rule in either direction. KK-SII has unverified powertrain
history. These gaps preclude a supported KK transfer score.
