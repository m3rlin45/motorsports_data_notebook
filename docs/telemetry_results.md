# M0 evidence for the shared telemetry reader

## Final M0 change

The current reader applies a single measurement policy to both native
datasets and pinned releases. Removing the compatibility path is part
of closing M0. Keep this change in draft until the measurement discrepancy
and the pressure and warmup regression below are resolved. Verify the
accepted refined results again after any fix, using the same folds,
scored cases and thresholds. Any exclusion needs a documented sensor,
timing or model-support reason independent of prediction error.

Use the [current release guide](telemetry.md) and the
[two-draw commands](telemetry_evaluation.md#reproduce-the-comparison).
The refined-only release is `release-56e4fb0dcb850d3adc70eb4e7560e225`.
The new freeze is
`selection:e8ae89edbc3e8d61e751b0d0715b38886cc345f78204230b8afaeb39ea40f468`.
Its window and coverage files match the refined outputs from the
preceding change byte for byte. All 16 standing folds, 86 blocked splits
and 688 descriptive scores agree. The standing selector now records
the refined policy. The version identifiers and selector description
reflect that change.

## Schema 6 comparison before removal

Reproduce the three runs below with the
[reader and guide from PR #915](https://github.com/m3rlin45/motorsports_data_notebook/blob/95b72988da33335bcf6ad109f391ceba7d8f33f1/docs/telemetry_evaluation.md#reproduce-the-comparison).
The unmodified reference is `1f0690f793a82dd25cc7c4b74b469298a3fd7618`.
It uses warm-up pace on out-laps, wet pace by raw car and exact simulated
entries for the requested track, car and condition. A missing cell has
no prediction. The strict holdout evaluates only the shipped `served`
arm. The [earlier five-arm results](#historical-schema-5-comparison)
describe the old calculator and its fallback behavior.

The reference run used the native dataset, followed by compatibility
and refined runs on the same new release. Each used a fresh workspace,
the same 16 elevation tiles, tire-frame heat and strict refits. Both
draws retained the previous session assignments. Each had 16 nonempty
folds out of 20 requested, covering 131 held-out sessions on 48 dates.
The two draws reuse the same dates. They measure sensitivity to the
choice of folds and cannot establish a noise floor.

### Release and selection

| Item | Schema 6 evaluation |
|---|---|
| Archive | `snapshot-610918ea21c05f139d0b7a79da8bd171` |
| Release | `release-fcdf84a1f218d9c38282c35204aae431` |
| Selection | `selection:a2384d24eed2cb6be1fc3ad753f41c3d0b7f047a2d372dfb5b3df9591c011f73` |

Compared with the historical refreshed release, the dataset changes
are confined to `tire_model.json` and `warmup_table.parquet`. The lockfile
and the evaluation code also changed. The calibration digest and all
release tables match. All 335 sessions, 399 stints, 3,756 laps and
102,123,992 sensor observations remain available in the inventory.
The 313,601 intervals and coverage report match byte for byte, including
86,651 motion-eligible intervals from the 76 partial sessions without
TPMS on the three target layouts. The 86 blocked splits, 16 standing
folds and 688 descriptive scores agree after removing release and fold
identifiers. These counts measure eligibility and support. They do not
establish independent maneuver prediction accuracy.

### Current paired results

**The refined reader still increases pressure and warmup MAE on both
draws.** Keep [#847](https://github.com/m3rlin45/motorsports_data_notebook/issues/847)
and [M0](https://github.com/m3rlin45/motorsports_data_notebook/issues/788)
open under the [regression rule](https://github.com/m3rlin45/motorsports_data_notebook/issues/787).
Removing the compatibility reader is the final change required to close
M0. Resolve the deterioration and verify that the final change reproduces
the accepted refined results before landing it.

Compatibility mode reproduced the native reference's strict report and
both observation files byte for byte. The 29,752 tire records include
two metrics on 7,304 wheel-lap candidates per draw plus 536 missing
pressure inventory rows. The 71,448 motion records include unsupported
laps and exclusions. No baseline data file changed.

The following comparisons use the schema 6 reference and refined reader.
All 131 sessions received a prediction in each draw. Pressure targets,
anchors, flying-lap counts, eligibility and reasons matched. Units are mbar.
Bias is prediction minus observation. P95 uses absolute residuals.

| Draw | Wheel-lap scores | MAE | MAE change | Bias | RMSE | P95 |
|---|---:|---:|---:|---:|---:|---:|
| 0 | 5,927 | 35.6805 → 35.7029 | +0.0224 | +3.542 → +3.513 | 46.306 → 46.338 | 93.223 → 93.328 |
| 1 | 5,912 | 36.6220 → 36.6690 | +0.0470 | +3.300 → +3.193 | 47.440 → 47.523 | 96.118 → 96.048 |

Weighting sessions equally, the MAE changes were +0.0028 and +0.0156
mbar, with date-clustered standard errors of 0.0116 and 0.0148 mbar.
The refined prediction was closer in 58 and 53 sessions respectively.
The positive bias shrank on both draws. The upper tail moved in opposite
directions across draws.

All 11,839 inferred warmup targets changed after refitting the
pressure-speed correction. Scoring the new predictions against the old
inferred temperatures still shows deterioration.

| Draw | Original MAE °C | Refined prediction, original target °C | Refined prediction, refitted target °C |
|---|---:|---:|---:|
| 0 | 4.30813 | 4.31031 | 4.31037 |
| 1 | 4.41627 | 4.42072 | 4.42071 |

Pressure MAE increased in all four disjoint pace bands on both draws.
The largest repeated cell increase was again the wet Inferno 86 rear
left at Tsukuba, +0.407 and +2.404 mbar on 82 rows across three dates.
The sparse fit described [below](#remaining-regression-investigation)
still loses one training lap, from 15 to 14, and its time constant still
moves from 132.553 to 128.671 s. On draw 1, fold 1, the 59 first-reading
predictions in this cell moved by −4.589 mbar on average. These rows
skip the simulated out-lap.

The pit-exit comparison also changed. Heat-input duration moved on 9,741
rows by between −0.549 and +3.911 s. Pit-exit MAE rose by 0.0079 and
0.0054 mbar. The repeated timestamps in the wet fit do not explain
every change. The held-out wet sample covers 20 sessions in four
previously supported combinations per draw. It cannot validate the 13
newly simulated wet combinations or wet prefill.

### Why the training heat is missing

The wet Tsukuba lap still contributes all four pressure and warmup
observations in both draws. It loses a training heat estimate. In a
13.5 s overlap, repeated GPS times break the course calculation into
339 segments. Lag-aligned speed is missing. The old path treated this
as standstill at 676 interior queries, assigning zero ground-frame
acceleration before bank and grade corrections while recorded speed
was 15–42 m/s. A heat integral using those zeros is unreliable regardless
of the pressure residual. The refined projection withholds heat when the missing
input lies inside the recorded interval.

Of 339 repeated pairs, 338 agree in every GPS measurement. The first
pair agrees on position and speed but disagrees on yaw and both
accelerations. The IMU clock is intact. The generic offline channel
lookup can return the last value at this tie, while the geometry path
rejects non-increasing times. Keep this discrepancy open under
[#797](https://github.com/m3rlin45/motorsports_data_notebook/issues/797)
and [#844](https://github.com/m3rlin45/motorsports_data_notebook/issues/844).
The evidence supports withholding the flawed integral. It does not
establish that all repeated observations are bad. Define any narrower
rule from native clock and sensor evidence before rerunning the same
holdouts. Keep the original observations, thresholds and failure counts.

### Conditional replay after the calculator update

The current reference and refined motion exports each reproduced their
respective historical counterparts byte for byte. The [replay results](#conditional-motion-replay)
therefore still apply. Both scored 2,286 laps, including 641 without
TPMS. The 39 laps with changed observations retained their predictions.
The simulation receives the measured lap time. It cannot establish blind
lap-time accuracy. Across all 3,756 indexed laps, clean eligibility and
reasons matched. The separate speed-profile selection gained one SFJ lap
at Fuji GP and lost none.

## Historical schema 5 comparison

The following sections refer to the earlier experiment at M0 revision
`749699db7a23828d3f836a197b591ef28a98617c`. Start from that revision
and use its [historical pins](telemetry_evaluation.md#historical-five-arm-comparison).
Keep these bundles separate from schema 6.

### Reproduction

Use the [release guide](telemetry.md), [archive reconciliation](telemetry_release.md),
[calibration audit](telemetry_reader.md), [window counts and transfer
results](telemetry_windows.md) and [paired evaluation commands](telemetry_evaluation.md).
The private inputs and per-observation traces stay outside the repository.
The calculator, vehicle models, track exports and native recordings were
held fixed. The pre-migration reference uses the unmodified checkout
`9d3b14389c1714c5064db58f45794e281c05be86` and its own environment.

| Pinned input or output | Identity |
|---|---|
| Read-only snapshot | `snapshot-610918ea21c05f139d0b7a79da8bd171` |
| Release contract / storage / extractor | 1 / 9 / 0.24.0 |
| libxrk / PyArrow / NumPy | 0.14.1 / 22.0.0 / 2.5.2 |
| Earlier release | `release-a5cac87825e3d187119b707e557e537b` |
| Refreshed release | `release-63d8b1f10ac1eac16c22deb3a721fcf5` |
| Calibration SHA-256 | `095bc2cf11130c68c137b4396355ffdeaa61359483b93aa502d4275e9d132328` |
| Refreshed selection | `selection:5c53d5ca22177bf4771d93224e1d314fd512aa4883f7b50e9b0d9954a5a23a15` |
| Window file SHA-256 | `7a8db788c65668b2f461828fd00477ecb087142fea9e3ae19e4776b7b47f76b6` |

The build pins the complete lockfile, including changes to test tooling
and package version. Reproduce this evaluation in a disposable worktree of
the M0 change using the package files at `4c60533e12d3` for the refreshed
release or `9d3b14389c17` for the earlier release. Use the same pinned
archive JSON. Later package versions produce a new ID even when the
measurements are identical.

~~~sh
# Only in the disposable evaluation copy, before running the release guide.
pin=4c60533e12d3
sl cat -r "$pin" -o '%p' pyproject.toml uv.lock
uv sync --frozen --extra tire-etl --extra tire-model
~~~

Both builds of each release agreed on identity and counts. Of the manifest
inputs, only the `uv.lock` digest changed on refresh. All 335 session
records, 3,756 laps, 399 stints, 3,769 streams and 102,123,992 observations
kept their previous content. The reader, lap index and pressure-fit keys
all changed, and opening the first release again recovered all three
original keys. The 313,601 intervals and the entire coverage file agree
byte for byte. Both split manifests and all 688 fold scores agree after
removing the release and fold IDs. The original freeze reproduced the
same selection manifest twice. Keep both versions privately with their
source and locked environments.

Use the following to populate the elevation cache once if needed. Retain
those exact tiles for the paired runs. Each workflow copies the tiles into
its own workspace and records their hashes.

~~~sh
uv run python - <<'PY'
from pathlib import Path
from motorsports_data_notebook.tire_model.lapsim import bank, dem, track

ground = dem.GsiDem(Path("workspace/m0/gsi"))
for path in sorted(Path("data/lapsim/tracks").glob("*.json")):
    bank.road_bank(track.TrackModel.load(path), ground)
PY
~~~

The run used 16 tiles. Retain both `run.json` and `observations.parquet`
for each scorecard, plus the exact strict holdout options, session
assignments, pressure fits and input digests in the run bundle.
The private fold identifiers join to sample rows. To reproduce a comparison
without fitting again, run `telemetry_evaluate compare` on the saved
bundles as described in the [evaluation guide](telemetry_evaluation.md).

### Sensor and heat checks

The [source survey](telemetry_release.md#first-archive-survey) accounts for
279 source rows, 232 grouped sessions, 76 partial sessions without TPMS
and one separate extraction failure across the three requested layouts.
The [calibration register](telemetry_reader.md#calibration-evidence-and-validation-targets)
has 21,906 verdict windows. None has an independent heading reference.
Only two of 27 Inferno 86 sessions at Fuji GP select the IMU for yaw. Both
are first-engine recordings without TPMS. All five second-engine sessions
use GPS-derived yaw. Timing alignment of representative recordings does
not resolve the scale difference. No scale was learned from those cases.

Run the heat check using the release and mode selected in the guide.

~~~sh
M0_TELEMETRY_MODE=refined just tire-lapsim \
    --dataset-root "$STORE/$RELEASE_ID/dataset" \
    --workspace "workspace/m0/$RELEASE_ID/heat" check-heat-chain
~~~

| D1 check | Flagged laps | Chain withheld heat on flagged laps | Production withheld heat on flagged laps |
|---|---:|---:|---:|
| [Original discrepancy](https://github.com/m3rlin45/motorsports_data_notebook/issues/748) | 28 | 12 | 26 |
| Refined before preserving native lap IDs | 145 | 145 | 143 |
| With native lap IDs | 145 | 145 | 145 |
| With bounded derived acceleration at native edges | 144 | 144 | 144 |
| Final, distinguishing samples outside the acquired clock | 35 | 35 | 35 |

The columns count flagged laps only. Original production also withheld
heat on one other lap. The strict flag includes intervals without a usable
derived input as well as stored hard rejects. It does not count sensor
verdicts alone. A rolling second could be assigned to the lap preceding
the rejected sample. The fit now preserves both identities, including a
rejection at low or missing speed. [Edge handling](telemetry_reader.md#hard-holes)
also distinguishes unknown speed from standstill. The bounded edge fix raised
common heat support from 1,757 to 1,788 laps.

One remaining error affected IMU readings preceding the first GPS speed or
following the last one, including at restarts. Those samples have no speed
or rolling time. Marking them as in-motion holes invalidated entire out-laps.
The final run preserves the missing values and records 1,059 such samples
on 112 laps. They contribute no heat. The bounds include removed GPS fixes
so a rejected measurement cannot shorten the interval to escape a veto.
There are 6,474 hard rejections on 15 laps and 453 other unavailable
samples on 20 laps. D1 passes all original thresholds with 1,866 of
2,003 laps in 196 stints returning heat from both paths. The largest
mean absolute log ratio is 0.0051 per lap and 0.0014 per stint, within
0.01 and 0.003 respectively.

### Compatibility

The standing comparison requested 20 folds and used the 16 nonempty
folds, with 131 held-out sessions, 1,538 laps and 5,927 wheel-lap scores
per arm. It refitted the strict calculator inputs, used tire-frame heat
and ran all five arms. Seed 0 and the original bucket settings were fixed.
The [comparison protocol](telemetry.md#comparison-protocol) distinguishes
this session holdout from whole dates and circuit transfer.

The original and compatibility exports agree byte for byte on all
73,576 pressure and warmup records and all 71,448 motion and heat records.
This includes excluded or unsupported rows. The strict holdout reports
also agree. This isolates the reader migration from changes to the handling
of discarded data. Keep the unpinned compatibility default and the shipped
calculator artifacts unchanged.

### Diagnosis during migration

The strict clock without any derived edge handling increased the standing
logged and served MAE from 35.500 and 35.618 mbar to 35.628 and 35.775.
In the next run the bounded derivative fix and finite-speed requirement
still vetoed unsupported outer samples. MAE reached 37.317 and 37.355 mbar.
The 2,341 Inferno pit-exit observations accounted for 98.7% and 97.9% of
the increases relative to the old checkout. All 52 scored Inferno pit-exit
sessions have IMU samples beginning 3–449 ms before first GPS speed.
That veto removed per-wheel heat in all 16 folds for dry Fuji and wet
Tsukuba. The median dry Fuji out-lap entry fell from 3.265 to 0.373.
In Sodegaura only a limited set of slow laps remained. The missing-support
fallback can substitute a squared-acceleration proxy for physical G·m/s.
[#912](https://github.com/m3rlin45/motorsports_data_notebook/issues/912)
tracks the pre-existing behavior separately. The correction above acts on
the first divergent input to the rolling calculation. No scored case,
threshold, model coefficient or shipped fallback rule was changed.

### Paired tire evaluation

**The refined policy has not passed the programme regression rule.**
The out-lap defect is fixed. All 32 fits across the two draws again have
per-wheel entries for those three Inferno cells. The median dry Fuji
entry is 3.265 G·m/s. A smaller increase in pressure and warmup error
persists on both draws. The paired comparison does not justify adopting
refined data for the shipped calculator.

Each row below compares the old checkout with the corrected reader.
Draw 0 is the standing test. Draw 1 changes only the seed. All five arms
answered for all 131 sessions across 48 dates in each draw. The two arms
of interest have exactly the same pressure observations, eligibility,
exclusion reasons, anchors and prediction horizons before and after.
For both the old and refined consumers, an independent clean standing
run reproduced all 73,576 records of the corresponding draw 0 exactly,
including every prediction. All pressure errors in this table are in bar. Bias is prediction minus
observed pressure. P95 uses absolute residuals.

| Draw | Entry | Rows | MAE before → after | Bias before → after | RMSE before → after | P95 before → after |
|---|---|---:|---:|---:|---:|---:|
| 0 | Logged | 5,927 | .035500 → .035537 | +.004107 → +.004213 | .046217 → .046272 | .092931 → .093107 |
| 0 | Served | 5,927 | .035618 → .035644 | +.004133 → +.004152 | .046283 → .046319 | .093171 → .093337 |
| 1 | Logged | 5,912 | .036450 → .036523 | +.003818 → +.003825 | .047379 → .047497 | .095973 → .096769 |
| 1 | Served | 5,912 | .036580 → .036641 | +.003786 → +.003728 | .047438 → .047537 | .096537 → .096610 |

Across draws, 11,839 rows per arm were scored and 2,769 were unscored
on both sides. Of these, 1,122 were incomplete flying laps, 744 in-lap
rows, 492 missing lap-end pressure, 280 too slow, 75 without a scoreable
lap, anchor or constants, 48 short out-lap and 8 short lap rows.
No lost rows, gains or new failures were hidden by the intersection.
The separate pressure inventory includes 536 missing wheel targets from
134 sessions outside the holdout.

For each date, average the paired change in absolute error first by
session, then across sessions. Across dates the mean ± standard error in
mbar is +0.026 ± 0.017 logged and +0.026 ± 0.015 served on draw 0,
+0.056 ± 0.034 and +0.048 ± 0.029 on draw 1. These are date-weighted.
The table weights wheel-lap observations equally. The same dates enter
both draws. A small change relative to the pressure step or the choice
of folds does not establish that the change is noise.

#### Standing pressure MAE by group

Changes are in mbar. Rows can appear in multiple sections of this table.
The pace groups here are disjoint, based on eligible source laps.
The FH report separately gives cumulative cutoffs on common scored laps.

| Group | Rows | Logged before → after | Served before → after |
|---|---:|---:|---:|
| Front left | 1,379 | 36.698 → 36.726 | 36.525 → 36.529 |
| Front right | 1,538 | 37.407 → 37.448 | 37.679 → 37.716 |
| Rear left | 1,488 | 37.137 → 37.213 | 37.064 → 37.113 |
| Rear right | 1,522 | 30.887 → 30.891 | 31.300 → 31.312 |
| Inferno 86 | 2,604 | 43.604 → 43.661 | 43.922 → 43.981 |
| KK-F | 1,132 | 30.476 → 30.378 | 30.971 → 30.911 |
| KK-SII | 2,191 | 28.464 → 28.547 | 28.150 → 28.181 |
| Fuji GP | 857 | 42.514 → 42.499 | 42.916 → 42.902 |
| Tsukuba 2000 | 3,210 | 30.246 → 30.292 | 30.218 → 30.250 |
| Sodegaura | 1,536 | 42.643 → 42.698 | 43.067 → 43.103 |
| Suzuka Full | 324 | 35.137 → 35.138 | 34.509 → 34.531 |
| Dry | 5,078 | 35.518 → 35.528 | 35.711 → 35.729 |
| Wet | 849 | 35.393 → 35.591 | 35.063 → 35.133 |
| Below P75 | 4,221 | 34.929 → 34.960 | 35.115 → 35.119 |
| P75 to P90 | 1,009 | 38.664 → 38.715 | 38.496 → 38.574 |
| P90 to P95 | 339 | 36.006 → 36.070 | 35.993 → 36.079 |
| P95 and above | 358 | 32.838 → 32.875 | 33.091 → 33.163 |

#### Warmup and target movement

The observed pressures agree. All 11,839 inferred gas-temperature
targets per arm move when the fold-specific pressure-speed correction is
refitted. Their mean absolute shifts are 0.00297 °C and 0.00303 °C for
draws 0 and 1. There are no unchanged-target pairs within the numerical
tolerance for this metric. The middle column below fixes each target at
its original value so that prediction movement can be distinguished
from target movement. This is inferred temperature error in °C.

| Draw | Entry | Original MAE | New prediction, original target | New prediction, refitted target |
|---|---|---:|---:|---:|
| 0 | Logged | 4.28475 | 4.28842 | 4.28853 |
| 0 | Served | 4.29898 | 4.30137 | 4.30150 |
| 1 | Logged | 4.39494 | 4.40205 | 4.40206 |
| 1 | Served | 4.41029 | 4.41630 | 4.41634 |

Selected horizons from the standing draw, using each fit's own inferred
target. The [aggregate export](telemetry_evaluation.md#repeated-draws-and-aggregate-tables)
includes every observed horizon, the fixed-target comparison, and
wheel, phase, pace, condition and car/layout cells including exclusions.

| Flying lap from anchor | Rows | Logged MAE °C | Served MAE °C |
|---|---:|---:|---:|
| 1 | 551 | 3.563 → 3.565 | 3.570 → 3.572 |
| 2 | 579 | 3.689 → 3.693 | 3.693 → 3.697 |
| 3 | 542 | 3.988 → 3.990 | 3.988 → 3.990 |
| 5 | 456 | 4.161 → 4.163 | 4.170 → 4.170 |
| 10 | 255 | 4.627 → 4.629 | 4.663 → 4.661 |
| 15 | 146 | 4.818 → 4.828 | 4.813 → 4.820 |
| 20 | 30 | 6.747 → 6.764 | 6.761 → 6.780 |

#### Remaining regression investigation

The two draws have 146,616 paired pressure, warmup and inventory records.
The attribution command verified the pressure/temperature factor identity
on all 11,839 joint rows in each of the logged and served arms. No anchor
or time horizon changed. All four standing pace bands have higher pressure
MAE in both arms. The largest repeated cell increase is the Inferno 86
rear left in wet Tsukuba sessions. Its 82 observations in each draw come
from only three dates. Logged MAE rose 0.336 and 2.686 mbar and served
MAE rose 0.405 and 2.405 mbar.

On draw 1, fold 1, 59 first-reading rear-left observations have a mean
served pressure shift of −4.596 mbar. The mean prediction moved −0.4064 °C
while the inferred target moved −0.00253 °C. The wet rear-left time
constant changed from 132.553 to 128.671 s and the RE-71RS heat coefficient
from 4.830 to 4.713. Its training support fell from 15 laps to 14.

The lost training contribution contains 339 repeated GPS timestamp pairs
over roughly 13.5 seconds during motion. Position and speed agree, but
one pair disagrees on yaw and lateral acceleration. The refined code
rejects the repeated clock and 680 affected IMU queries. These are interior
samples. There was no stored discard verdict or implausible position on
that lap. The geometry index currently combines rejected position fixes
and non-increasing times under `implausible_fix`. Inspect the clock and
native sample keys before interpreting that reason. The archive ambiguity
is retained under [#844](https://github.com/m3rlin45/motorsports_data_notebook/issues/844).

The fallback collapse seen during development no longer occurs. However,
the conflicting overlap has no independently established resolution, and
the contributions of all simultaneous changes to the smaller cell and
tail deteriorations are not fully separated. Two draws cannot establish
a noise floor for them. Keep [#847](https://github.com/m3rlin45/motorsports_data_notebook/issues/847)
and [#788](https://github.com/m3rlin45/motorsports_data_notebook/issues/788)
open. Retain the original observations and thresholds in any further test.

### Conditional motion replay

The reference solver receives the measured lap time. Its committed track
and car models can include these sessions. This comparison measures the
effect of changing observation processing at fixed model settings.
It cannot validate a blind lap time, a new vehicle model or GPS yaw
independently of GPS motion.

| Observation | Scored pairs | Changed observations | MAE before → after | Bias before → after | P95 absolute before → after |
|---|---:|---:|---:|---:|---:|
| Speed at 20 stations, m/s | 45,720 | 776 | 1.04701861 → 1.04701822 | +0.01673907 → +0.01673900 | 3.13892727 → 3.13889369 |
| Mean heat per wheel, G·m/s | 9,144 | 156 | 0.097465098 → 0.097465100 | −0.00964543 → −0.00964500 | 0.26058498 → 0.26058498 |

The solver returned identical predictions. On unchanged targets, the two
MAEs match to numerical precision at 1.048551 m/s (44,944 stations) and
0.096779 G·m/s (8,988 wheel observations). The changed targets span 39
laps, five KK-F laps at Fuji GP and 34 KK-SII laps at Tsukuba. The
native GPS tables agree. Removing rejected yaw from course integration
and splitting at discard boundaries changed the five session lag estimates
by −1.116 to +0.551 ms. Holding only lag at its original value under
refined segmentation recovered every previous station speed exactly
and previous heat to within 1.37 × 10⁻¹³ G·m/s. The largest actual changes
were 0.01391 m/s and 0.0002892 G·m/s. A stint split alone did not produce
the differences. No eligibility, reason or failure count changed.

Of 2,977 candidate lap records, 2,286 were scored, including 641 laps in
57 sessions without TPMS. There were 690 exclusions and one solver
failure, a dry Inferno 86 lap at Fuji GP with no finite prediction in
either run. Exclusions comprised 429 incomplete laps, 69 missing track
or vehicle models, 68 pace cuts, 52 slow laps, 30 unmatched intervals,
19 gaps, 13 discards, seven length failures, two implausible fixes and
one missing index. The archive inventory and conditional replay have
different coverage. SFJ, RX8 and 718 Cayman retain windows but have no
supported reference score. Per-car and layout counts are in the aggregate
export.

### Cost and scope

The two-draw, 32-fit run with 12 fold workers took 402 s in the reference
checkout and 720 s with the refined reader. Capturing pressure took 28 s
and 31 s. Conditional motion took 163 s and 391 s. Producing both comparisons
took another 71 s. These wall times include setup on the evaluation host.
They are single-run measurements. The additional processing time remains
a cost of the refined path.
