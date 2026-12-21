# Using one telemetry release for tire and lap analysis
See the [M0 comparison and input versions](telemetry_results.md) for the
measured results and limits of the first release.

## Build and select a release

Start with the [inventory and release commands](telemetry_release.md#build-inspect-and-refresh).
Keep the archive JSON, releases and scorecards in private storage. Point
`STORE` at the directory containing the releases and set `RELEASE_ID` to
the ID printed by the build. Keep the same checkout and lockfile with the
release. Build from the current M0 checkout based on schema 6 and the
fully reconciled archive inventory. The release pins the current code,
package lock and dataset artifacts. The reader verifies the frozen data
and metadata on first use. Reproducing the historical release
requires its [own source and package pins](telemetry_evaluation.md#historical-five-arm-comparison).

~~~sh
uv sync --frozen --extra tire-model --extra tire-etl
export STORE="$PWD/workspace/m0/releases"
uv run python -m motorsports_data_notebook.tire_etl.release build \
    data/tire_dataset workspace/m0/archive.json "$STORE" > workspace/m0/build.json
export RELEASE_ID="$(jq -r .release_id workspace/m0/build.json)"
uv run python -m motorsports_data_notebook.tire_etl.release inspect "$STORE" "$RELEASE_ID"
uv run python -m motorsports_data_notebook.tire_model.lapsim.telemetry_windows \
    --releases-dir "$STORE" --release-id "$RELEASE_ID" \
    --output-dir "workspace/m0/$RELEASE_ID/windows" --workers 6
uv run python scripts/m0_telemetry_audit.py "$STORE/$RELEASE_ID/dataset" \
    "workspace/m0/$RELEASE_ID/targets.csv"
~~~

See [sensor evidence and calibration](telemetry_reader.md) and
[window eligibility and frozen splits](telemetry_windows.md). For a refresh,
compare the two private inventories before rebuilding. Inspect changed sources
and their dependent sessions and channels. Use a new output directory and
pass the previous release to `--standing-release-id` to use that release for
the standing calculator selector. Keep the old windows manifest with its
release and matching checkout for the original frozen tests. New dates can
enter a new evaluation only after its assignments are frozen. Reopen the old ID and its matching checkout for rollback.

## Trace a rejected reading

The KK-SII recording below covers Tsukuba 2000. At 861 s, native GPS sample
220 on lap 9 of stint 1 reports 4.60524 deg/s. The stored kinematics verdict
rejects the interval [860, 880) s. The elapsed time remains on the tire clock.
The lap replay cannot use that motion, and its value cannot contribute to
the tire heat integral. The front-left pressure of 1.66 bar remains a valid
sensor observation. Whether it can score a prediction depends on the
calculator's anchor and lap requirements.

~~~sh
uv run python - <<'PY'
import os
import json
from pathlib import Path
import numpy as np
from motorsports_data_notebook.tire_etl.release import open_release
from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader
from motorsports_data_notebook.tire_model import heat_frame, statespace
from motorsports_data_notebook.tire_model.lapsim import samples

release = open_release(Path(os.environ["STORE"]), os.environ["RELEASE_ID"])
reader = TelemetryReader(release)
root = release.dataset_root
sid = "2026-03-22_000020_KK-SII_tsukuba-2000_a0066"
source, = [s for s in release.sources if s.get("session_id") == sid
           and s.get("extraction_status") == "ok"]
print(source["source_id"], source["offset_ms"])
native = reader.native(sid, ["gps_yaw_rate_dps"], family="gps", start_s=861, end_s=862)
print(native.slice(0, 1).to_pylist())
t = native["t_session_s"].to_numpy()
for channel in ("gps_yaw_rate_dps", "tpms_press_fl_bar"):
    m = reader.aligned(sid, channel, t)
    print(channel, m.raw[0], m.value[0], m.valid[0], m.reason[0])
with heat_frame.using("tyres"):
    tire = statespace._session_timeseries(str(root), sid)
    lap_nums = [r["lap_num"] for r in json.loads((release.root / "laps.json").read_text())
                if r["session_id"] == sid and r["stint_id"] == 1]
    stint = tire.kin[tire.kin.lap_num.isin(lap_nums)]
    bins = statespace._bin_stint(tire, lap_nums, car="KK-SII")
    assert not bins["valid"].all()
    reject = stint[stint.t_session_s.between(861, 862, inclusive="left")]
    assert len(reject) and (reject.lat_source == "discard").all()
lap = samples.session_signals(root, sid, "tsukuba_2000")
on = (lap.geom.t >= 861) & (lap.geom.t < 862)
assert on.any() and np.isnan(lap.lat_g[on]).all()
assert lap.info["telemetry_signature"] == reader.signature
PY
~~~

Run the [paired evaluation](telemetry_evaluation.md#reproduce-the-comparison)
to connect this trace to eligibility and prediction changes. Filter the private
pair tables by `session`, `stint` and `lap`. The motion scorecard covers
conditional replay on committed tracks and cars. It supplies lap time to the
solver. The blocked-window comparisons describe observations from separate
dates and layouts and do not establish independent simulator accuracy.


## Comparison protocol

The current reference checkout is `1f0690f793a82dd25cc7c4b74b469298a3fd7618`,
the schema 6 calculator before the shared-reader migration. The M0 dataset
adds the calibration registry to the reference checkout's committed files.
The historical reference `9d3b14389c1714c5064db58f45794e281c05be86` belongs to the schema 5
five-arm evidence in [the results](telemetry_results.md). Reproduce that
comparison with its own [checkout and package versions](telemetry_evaluation.md#historical-five-arm-comparison).

Run the unmodified reference first, then the refined policy on the newly
pinned release. The earlier three-way comparison, including the migrated
compatibility reader, can be reproduced from [PR #915](https://github.com/m3rlin45/motorsports_data_notebook/pull/915).
Give each workflow its own empty workspace and the same elevation tiles.
Keep the standing holdout separate from blocked date and layout tests. Use the default calculator protocol (up to 20 folds, two sessions
per bucket, dry minimum 10 and wet minimum 3), tire-frame heat, shipping
rules and no leakage switches. Use two matched draws, with seeds 0 and 1,
and report each draw separately. Schema 6 scores the shipped calculator
in the single `served` arm. Unsupported cells retain explicit coverage
records. The pressure inventory records missing TPMS outside the holdout.
Compare the actual saved holdout options, including arms and fold settings,
within each calculator generation. See [calculator evaluation](calculator_evaluation.md)
for track, car, cleaning, compound and pressure refits.

For numerical equivalence of existing comparison bundles require identical
membership, target values, missingness, exclusions and anchors. Allow absolute differences of 1e-8 bar or °C for
predictions and absolute and relative tolerances of 1e-8 for heat and lap
replay. Compare by observation identity before computing grouped errors.
Count every missing or added row. Inspect differences by wheel, car, layout,
condition, pace, session and date. Investigate every decline under the
[programme rule](https://github.com/m3rlin45/motorsports_data_notebook/issues/787)
before accepting the refined policy. Keep the checked-in calculator,
model and track exports unchanged.
