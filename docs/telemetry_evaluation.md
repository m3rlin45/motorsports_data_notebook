# Shared telemetry scorecards (#800 and #847)

The evaluation bundle contains a versioned JSON run manifest and
`observations.parquet`. The manifest records release and calibration IDs, model
revision, evaluation mode, metric definitions, frozen selection settings,
input file digests, commands, parameter evidence and elapsed wall time.
The comparison writes `pairs.parquet` and `report.json`. Replay the comparison
from these bundles without evaluating a model again.

## Evaluation definitions

Use one observation per metric, arm and stable observation ID. For calculator
evaluation this is the draw, fold, session, lap and wheel. For conditional
motion it is the session, lap and station on the pinned track or the session,
lap and wheel for heat. A session's legacy ID is stable on the pinned M0
archive. A change to grouping or source identity requires an explicit identity
mapping before comparing it with this baseline.

For full-stint thermal experiments (#794), use session, stint, wheel, phase
and native observation ID, with the clock horizon declared on each metric.
For ride experiments (#795), use installation, section, wheel, sensor instant
and stint. Use distinct metric definitions for observed IR temperature,
TPMS temperature, pressure, inferred thermal states, suspension travel,
vertical velocity, roll, ride reference and software parity. Separate
calculator, whole-date, circuit transfer, reconstruction and forward replay
by split and metric mode. The scorecard supports these identities and modes.
M0 runs the existing calculator and conditional fixed-time reference solver.

A metric declares its quantity, unit, target, input signals and sources,
horizon, mode, prior comparator, tolerance and runtime cost measure. An
independent metric must identify its target sources separately. For example,
GPS speed and GPS-derived yaw share upstream GPS observations. Their
agreement cannot be credited as independent validation. Scoring a supplied
target is rejected even for conditional scores. Timing in fixed-time replay
is an input. M0 scores its speed and heat outcomes at that time, and reports
fit/model availability. It makes no blind lap-time prediction.

The warmup reference is an inferred effective gas temperature computed by
the existing pressure fit. It shares evidence with the pressure target.
The observed TPMS temperature is retained in the export separately from this
inferred target. The standing holdout uses the existing pit-exit or first
valid reading anchor, N flying laps, 25th percentile pace and fitted
fold-specific constants. The schema 6 calculator scores the exact simulated
cell under the shipping rules in the `served` arm. Sessions without a served
cell remain in coverage with their reasons. A separate `pressure_inventory`
arm counts missing pressure targets outside the holdout. Pressure is gauge
pressure in bar at lap end.
Warmup temperature is in degrees Celsius and its horizon is the number of
flying laps from the anchor. The fixed-time motion reference uses committed
car and track assets, 20 evenly spaced track nodes per complete selected lap,
and condition-specific simulation. Heat uses the existing logged and
simulated lap-mean tire heat calculations in G·m/s.

## Predeclared compatibility and regression rules

- Require identical row membership, fold membership, measurement validity,
  exclusions, anchor kind, and candidate strata in the compatibility run.
- Pressure and warmup targets and predictions must agree within an absolute
  tolerance of 1e-8 bar or degrees Celsius. Motion and heat require relative
  and absolute tolerances of 1e-8 in the recorded units. Compare anchor and
  heat inputs, and check missingness explicitly. These are numerical
  compatibility tolerances and the scorecard also reports any positive
  error increase.
- In the refined release, count target changes separately from prediction
  changes. Compare bias, MAE, RMSE and absolute P95 error on common rows with
  equivalent targets, and show complete coverage and failure counts from
  both runs. Keep each lost or added observation and its reason in the pair
  report. A pooled MAE is insufficient. Retain wheel, raw car, layout,
  condition, pace band, lap from start, maneuver, configuration, complete
  cells, session and date strata. Report session-weighted differences
  aggregated by independent date and the date-level standard error.
  Fewer than three dates are flagged as sparse; a single date has no
  between-date standard error.
- Use the same standing folds and random draw settings. Differing fold
  assignments or saved holdout options cause the comparison to fail.
  The options include the arm list, so the schema 5 and schema 6 pressure
  scorecards are incompatible. Pace strata are calculated over the source
  eligible laps within raw car, layout and condition.
  Repeated draws can be compared separately by draw. Use the strict
  standing calculator procedure and its repeated-draw noise floor to
  investigate changes. Transfer tests need their own declared split.
- Any deterioration needs investigation under #787. The report records
  candidate declines and positive error changes without classifying a
  deterioration as measurement noise or a regression automatically. A
  changed target, threshold, exclusion, or label must be examined before
  declaring the migration equivalent.

## Reproduce the comparison

Use the pre-migration schema 6 checkout
`1f0690f793a82dd25cc7c4b74b469298a3fd7618` and its own native dataset for
the reference runs. Build a fresh M0 release using the
[release guide](telemetry.md#build-and-select-a-release). Both migrated
workflows read that exact release. Run each workflow in a fresh output
directory with the same offline GSI tiles. The current comparison uses
two matching draws of the strict holdout. From the migrated checkout:

~~~sh
uv run --extra tire-model --extra tire-etl python scripts/m0_consumers.py \
  --checkout /path/to/pinned-1f0690f793a8 \
  --dataset /path/to/pinned-1f0690f793a8/data/tire_dataset \
  --release-id legacy-1f0690f793a8 --mode legacy \
  --gsi-dir /path/to/gsi --draws 2 --output /path/to/previous

uv run --extra tire-model --extra tire-etl python scripts/m0_consumers.py \
  --dataset "$STORE/$RELEASE_ID/dataset" --release-id "$RELEASE_ID" \
  --mode compatibility --gsi-dir /path/to/gsi --draws 2 \
  --output /path/to/compatibility --before /path/to/previous

uv run --extra tire-model --extra tire-etl python scripts/m0_consumers.py \
  --dataset "$STORE/$RELEASE_ID/dataset" --release-id "$RELEASE_ID" \
  --mode refined --gsi-dir /path/to/gsi --draws 2 \
  --output /path/to/refined --before /path/to/previous
~~~

The command verifies the release, copies the GSI cache, runs the strict
standing pressure holdout, captures pressure and motion, and optionally
compares both with an earlier arm. The legacy path checks its native
dataset against the selected checkout revision. Legacy code can also be
run against an explicitly verified physical release using its actual
release ID. `--checkout` selects the consumer's own uv environment and
model assets. `--workers` controls fold parallelism and `--n-folds`
can select fewer folds for a smoke run, with a matching selection in all
comparison arms. Defaults are 12 workers and the standing 20 folds.

Each output contains `workflow.json` with the mode, revision, release,
GSI input digests, exact commands, working directories and runtimes.
The `workspace/` directory holds isolated caches, fold fits and gate
reports. `pressure/` and `motion/` hold the scorecards. With `--before`,
both comparison directories are generated and compatibility returns
nonzero if either comparison fails. Use a separate output directory to
repeat a run or select the previous release again.

### Historical five-arm comparison

The historical schema 5 evidence in [the results](telemetry_results.md) uses
reference checkout `9d3b14389c1714c5064db58f45794e281c05be86` and the M0
implementation at `749699db7a23828d3f836a197b591ef28a98617c`. Use that M0
checkout's evaluator and guide to reproduce the original comparison.
The session, lap and native Parquet files and extraction manifest of that
reference match both `dd30747` and `32cb799`. Changes to the dataset guide
and calculator prefill targets between those revisions left the pressure
observations and yaw verdicts identical.
In a disposable checkout at that M0 revision, restore its package pins
before rebuilding the historical release from the retained archive JSON.

~~~sh
pin=4c60533e12d3
sl cat -r "$pin" -o '%p' pyproject.toml uv.lock
uv sync --frozen --extra tire-etl --extra tire-model
~~~

The refreshed historical release uses the pin above. The earlier historical
release uses `pin=9d3b14389c17`. Use the reference
checkout's native dataset with `--release-id legacy-9d3b143 --mode legacy`
and the matching historical release for compatibility and refined. Keep
the original fold and draw options and GSI tiles. The historical gates recorded
five arms (`calculator`, `table`, `direct`, `direct_setup`, `served`) and
optional served steps. Retain those settings and labels in the original bundles.
The schema 6 `served` arm uses its own shipping rules and lookup. The scorecard
requires comparable options and definitions throughout each three-workflow
comparison.

### Individual gate and capture commands

Run from the pinned consumer checkout with its own environment and isolated
workspace. The example below uses migrated compatibility mode. Do the
strict holdout first as described in
[calculator evaluation](calculator_evaluation.md). In particular, the local
GSI tile cache must have the tiles needed by strict fold track rebuilding.
Save the elapsed time and complete command with the bundle.

~~~sh
uv sync --frozen --extra tire-model --extra tire-etl
export M0_TELEMETRY_MODE=compatibility
dataset="$STORE/$RELEASE_ID/dataset"
work="$PWD/workspace/m0/$RELEASE_ID/manual-compatibility"
mkdir -p "$work"
cp -a /path/to/gsi "$work/gsi"
holdout_started=$SECONDS
just tire-lapsim --dataset-root "$dataset" --workspace "$work" \
  --tracks-dir data/lapsim/tracks check-pressure-holdout --draws 2
holdout_runtime=$((SECONDS - holdout_started))
~~~

Use the selection version consistently across arms. The old source has no
shared reader, so identify that baseline with the pinned legacy source and
calibration version, such as `legacy-1f0690f793a8` and `legacy-0.24.0`. On the
migrated source, obtain the release and calibration IDs from the reader.
Use `M0_TELEMETRY_MODE=compatibility` or `M0_TELEMETRY_MODE=refined` as
declared for that run. The captured provenance records the reader identity
and checks the requested release and calibration against it.

~~~sh
calibration_id="$(uv run python - "$dataset" <<'PY'
import sys
from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader
print(TelemetryReader(sys.argv[1]).calibration_id)
PY
)"
rows=("$work"/cache/pressure_rows/holdout_rows*.parquet)
sessions="${rows[0]/holdout_rows/holdout_sessions}"
uv run python -m motorsports_data_notebook.telemetry_evaluate capture-pressure \
  --dataset "$dataset" --rows "${rows[0]}" --sessions "$sessions" \
  --gsi-dir "$work/gsi" --output "$work/pressure" \
  --release-id "$RELEASE_ID" --calibration-id "$calibration_id" \
  --reader-mode "$M0_TELEMETRY_MODE" \
  --model-revision "$(sl log -r . -T '{node}')" \
  --selection-version m0-pressure-v1 --runtime-s "$holdout_runtime" \
  --command-record "just tire-lapsim --dataset-root $dataset --workspace $work --tracks-dir data/lapsim/tracks check-pressure-holdout --draws 2"

uv run python -m motorsports_data_notebook.telemetry_evaluate capture-motion \
  --dataset "$dataset" --cache-dir "$work/cache" \
  --tracks-dir data/lapsim/tracks --cars-dir data/lapsim/cars \
  --output "$work/motion" \
  --release-id "$RELEASE_ID" --calibration-id "$calibration_id" \
  --reader-mode "$M0_TELEMETRY_MODE" \
  --model-revision "$(sl log -r . -T '{node}')" \
  --selection-version m0-motion-v1
~~~

If using a separate pre-migration checkout lacking the evaluation module,
invoke the later checkout's
`src/motorsports_data_notebook/telemetry_evaluate.py` by absolute path
instead of `-m motorsports_data_notebook.telemetry_evaluate` from the old
checkout's own uv environment with `--reader-mode legacy`. The capture
imports the old checkout's consumers. The same evaluator implementation
then reads each workflow's bundles.

Pass the pressure gate's exact tagged rows and notes files for runs with
alternate options. The gate stores its options in metadata, and the
capture verifies fold/session assignments against the pinned dataset.
On a pinned release, the gate also stores the actual reader's release,
calibration, mode and signature in both files. The capture rejects missing
or differing reader metadata and requires a fresh holdout. These values
are separate from the frozen holdout options so the comparison can accept
the intended changes in release and mode.
The captured strict gate rows already include real warmup fitting and
held-out pressure evaluation through `validate._score_fold_laps`. The
capture retains raw laps in each frozen session including rows which
cannot be scored, and retains the adjacent cache's fit artifact digests
and K, tau and pressure-speed fit parameter register. Use a clean
per-run cache for this provenance.

For conditional motion, the capture reads the actual geometry index and
session signals, exercises `samples.tables_on`, and drives the pinned
solver through `solver.solve_laps`. All cars at Fuji GP, Tsukuba 2000 and
Sodegaura are included in coverage. Unknown configuration, missing
geometry, excluded laps and unsupported models remain explicit. Motion
does not require TPMS. A separate pressure inventory arm records sessions
with no TPMS as missing targets, outside the standing pressure cohort. Motion support uses the existing clean-lap
criteria, independent of the pace filter for track building.

The output includes measured or fitted parameters where those artifacts
supply evidence and their recorded uncertainties. Unknown uncertainties
remain unresolved in the register. The motion model register describes
committed car artifacts, which can include fit evidence from these
sessions. That comparison is conditional; strict blind motion training
and controls-driven full-stint replay belong to later work items.

Compare the corresponding captures with:

~~~sh
uv run python -m motorsports_data_notebook.telemetry_evaluate compare \
  --before /path/to/previous/pressure --after /path/to/compatibility/pressure \
  --output workspace/evaluation/pressure_compatibility --compatibility
uv run python -m motorsports_data_notebook.telemetry_evaluate compare \
  --before /path/to/previous/pressure --after /path/to/refined/pressure \
  --output workspace/evaluation/pressure_refined
~~~

Repeat those commands for the motion bundles. Compatibility returns
nonzero if any per-observation input, target, prediction, status or reason
changes outside the predeclared tolerances, or if the captured baseline
data file digests change. The refined report preserves
row-level differences and the original run manifests for investigation.
Changed model revisions and releases are expected inputs to a comparison,
but schema, metric definitions, fold membership and evaluation settings
must agree.

### Diagnose pressure and warmup changes

Use the saved pressure comparison when an inferred gas target changes or a
tire prediction deteriorates. The command reads the saved pairs and
replays diagnostic calculations.

~~~sh
uv run python scripts/m0_pressure_attribution.py \
  --pairs /path/to/pressure_refined/pairs.parquet \
  --output /path/to/new_attribution
~~~

On the same identities scored in both runs, `summary.json` reports the
old prediction error, the new prediction error against the old target,
and the new prediction error against the new target. Their MAE differences
quantify the contribution of prediction movement and target movement
in that order. The aggregates cover the arm, lap from start, wheel and
anchor phase, as well as car/layout/condition/wheel cells and pace bands.
Coverage counts include status transitions on the entire paired inventory.
Session and date counts flag sparse groups.
Input changes include the validation rows' `g2_used` (`heat_input`) and
`t_used_s` (`heat_duration_s`), as well as anchor and horizon changes.
Groups use the baseline labels, falling back to the new labels for added rows.

For rows with both metrics scored on both sides, derive the combined
anchor/speed factor F in bar/K from (P + 1)/(T + 273.15). The predicted
and observed estimates of F must agree within 1e-12 bar/K. On that
support, the pressure change is F_old·(T_new − T_old) +
(T_new + 273.15)·(F_new − F_old), evaluated separately for predictions
and inferred targets. The anchor ratio and the inferred speed factor
are also reported where the anchor pressure and temperature are valid.
The decomposition is algebraic evidence for tracing changes. Use
individual-correction comparisons to establish their causes and the
`joint_common`, `factor_supported` and `factor_inconsistent` counts to
see the support and identity failures.

The aggregate summary excludes private identifiers and raw exclusion text.
Keep `row_diagnostics.parquet` local. It retains session, wheel, arm,
chronological lap, phase, both sides' inputs and statuses, and contributions
for tracing the first divergence. Investigate the results using #787's
regression rule and the original paired scorecard.

Run the scorecard tests with:

~~~sh
uv run pytest tests/test_telemetry_evaluation.py tests/test_m0_pressure_attribution.py
~~~

The tests include a synthetic real-consumer motion case without TPMS,
tire validation row capture, wheel and circuit regressions that cancel
in a pooled mean, cooldown and missing-interval cases, suspension corner
scale and contact failures, incompatible definitions, upstream target
leakage, self-comparison and perturbed reference solver cases.

### Repeated draws and aggregate tables

The commands above use `--draws 2` on all three workflows. This runs
`check-pressure-holdout --draws 2` with the single schema 6 `served` arm.
Draw 0 reproduces the standing membership and draw 1 changes the random
seed only. Use the `draw` groups in each pressure comparison's private
`report.json` and compare each draw separately. Their shared sessions and
dates prevent treating the combined rows as twice the independent evidence.
Two draws test sensitivity to the allocation of folds. A precise noise floor
requires the many-draw [calculator evaluation](calculator_evaluation.md#the-noise-floor-many-draws-of-the-folds).

To export the paired tables without the private observation keys and
run paths, run the following on an arm containing both comparisons.

~~~sh
uv run python scripts/m0_public_tables.py --arm /path/to/refined \
    --output /path/to/new_tables/pooled
~~~

The command pools both pressure draws. It includes the pressure inventory
and the motion comparison once. For separate draw tables, use the same
public aggregation functions on the draw-specific saved pressure pairs.
The inventory has no draw assignment and remains in the pooled tables.

~~~sh
uv run python - <<'PY'
from pathlib import Path
import pyarrow.parquet as pq
from scripts.m0_public_tables import COLUMNS, tables

arm = Path("/path/to/refined")
pairs = pq.read_table(
    arm / "pressure_comparison/pairs.parquet", columns=[*COLUMNS, "draw"]
).to_pandas()
for draw in ("0", "1"):
    # The inventory has no draw. A nullable numeric column may have been
    # serialized to labels such as "0.0" when the inventory was appended.
    selected = pairs[pairs["draw"].isin([draw, f"{draw}.0"])]
    if selected.empty:
        raise ValueError(f"Missing holdout draw {draw}")
    output = Path("/path/to/new_tables") / f"draw_{draw}"
    output.mkdir(parents=True, exist_ok=False)
    for filename, frame in tables(selected, "pressure").items():
        frame.to_csv(output / filename, index=False)
PY
~~~

`joint_*` uses all observations scored on both sides. `common_*` further
requires matching targets within the scorecard tolerance. For inferred
warmup temperature, `fixed_target_*` uses the original target throughout.
Read the direction of error changes together with the counts of changed
targets, gained and lost support, failures and date-level uncertainty.
The pressure inventory reports missing targets outside the holdout.
The normal workflow without `--draws` remains the standing comparison.
