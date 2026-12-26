# Shared telemetry archive

The native-rate sample files under `../tire_dataset/timeseries/` retain their
original values. Each session has a file under `supplements/` with the
remaining samples of the registered legacy channels. Supplements use the same
native timebases and session clock in seconds, without lap and stint columns.

- `recordings.parquet` relates each original recording to its session. The
  recording ID is derived from the date directory and case-folded file stem,
  so it survives a change between XRK and XRZ.
- `laps.parquet` gives the half-open lap intervals in session milliseconds.
  Where two recorded lap intervals overlap, the later start defines the
  effective boundary, as in the legacy extractor.
- `verdicts.parquet` stores the legacy file partition, its motion verdict and
  the verdict on the supplemental samples. Both verdict fields contain JSON.
  The sessions without valid laps have a null partition and all their
  legacy-channel samples in the supplement.
- `catalog.parquet` lists every logged channel per recording. `channel` is
  the logger's actual channel name, `key` the profile key when available,
  `units` the logged units, and the rate, count and range are derived from
  the original recording. `interpolate` is the logger's policy, null when
  the channel metadata does not supply it.
- `channels.yaml` relates the published channel names to profile keys,
  units and interpolation policy.

When a new decode disagrees with stored samples, the import reports an error
for that session, retains its archive and manifest entry, and continues. The
command exits nonzero if any session failed. To accept a change to the base
readings or supplement, remove both files for that session if present.

- `../tire_dataset/timeseries/YYYY-MM/{session_id}.parquet`
- `supplements/{session_id}.parquet`

The error message names the paths. Then re-extract with `just tire-etl --force`
and any applicable date or car filter. For a mismatch in an added channel,
check the registry and the reported channel file instead.

Editing `laps.parquet` by hand changes lap times, stints and TPMS summaries on
read. `on_track_s`, `moving_s`, `speed_kmh_mean` and `heat_proxy*` still
come from the stored lap summaries keyed by lap number, so renumbering can
misassign them. Re-extraction restores the logger boundaries. Editing the
verdicts does not rebuild the heat proxies.

Reconcile an existing dataset with the original recordings:

~~~sh
uv run --extra tire-etl python -m motorsports_data_notebook.tire_etl.archive \
    --aim-root /path/to/aim/data --workers 8
~~~

The backfill verifies the committed sample clocks and values against the
recordings before writing the indexes. New imports through `just tire-etl`
also write the indexes and a supplement. Re-extracting an unchanged
recording preserves both sample files and validates their contents.

## Added channels

Register a channel in `channels.yaml` with its profile key (or literal logger
name) and logged units. If the logger name varies by vehicle, map the key in
the vehicle profiles. Then run, for example:

~~~sh
just telemetry-add rear_brake_bar
~~~

This uses the catalog to find recordings that contain the signal and stores
its native, recording-local millisecond clock and values in
`channels/<name>/<recording_id>.parquet`. The reader applies the recording's
session offset. The command validates the units against the log. Re-running
it verifies and preserves existing files, and new session imports include
all added channels automatically.

Use `--aim-root` to select the original-log directory. When this option is
omitted, the command uses `AIM_ROOT` if set, otherwise `DEFAULT_AIM_ROOT`.

## Reading a selection

Select laps in SQL and use the simulation hold policy for the controls. This
returns an Arrow table on a 20 Hz clock for each full KK-SII lap at Tsukuba 2000.

~~~python
from motorsports_data_notebook.telemetry import RAW, SIM, Telemetry, hash_fold

tel = Telemetry.open()
rec = tel.recordings.to_pandas()
laps = tel.sql("""
    SELECT session_id, lap_num
    FROM laps
    WHERE car = 'KK-SII' AND layout_id = 'tsukuba_2000' AND lap_type = 'full'
    ORDER BY session_id, lap_num
""")
channels = [
    "speed_ms", "brake_bar", "rear_brake_bar", "throttle_pct",
    "steer_deg", "engine_rpm", "long_g",
]
frame = tel.using(SIM).frame(channels, laps, hz=20)
car = tel.only(laps["session_id"].to_pylist())
~~~

`tel.sql(query, parameters)` runs one DuckDB `SELECT` over `recordings`, `laps`,
`verdicts` and `catalog`, and returns an Arrow table. It needs the `tire-etl` extra.
`laps` also carries its session's `car`, `vehicle`, `layout_id` and `date`. The query
sees only the reader's selected sessions and cannot open files. Use `only(session_ids)` before sample queries.
DuckDB reads the selected sessions when a query references a sample relation.
Metadata-only queries read no samples.

- `crossings` returns full- and in-lap starts in session milliseconds.
- `samples` gives registered readings before corrections on their own clocks.
  `ord` breaks ties within a channel and session. Nonfinite readings keep their
  clock and have `invalid=true` and null `value`. Only single-recording sessions
  identify a recording and its relative clock unambiguously. Local archives
  and pins have no original payload columns or guaranteed absolute UTC.
- `lap_figures` and `corner_figures` run the tire ETL kernels on half-open
  intervals. Join them to `laps` using `(session_id, lap_num)`. Missing
  measurements and unavailable heat return null. A pin only includes the
  channels and dependencies that were frozen. A speed-only pin cannot supply
  tire readings. Local `stint_id` is a session number, separate from the
  service's `stint_uuid`.

Use `car.samples(channels)` for corrected readings. The default corrections
put speed, lateral and longitudinal acceleration, and yaw rate onto the
selected motion sensor's clock. Use `car.using(RAW).samples(channels)` for
the stored native readings. Each row carries its session, channel, session
time in milliseconds, value and last fix.
`car.in_laps(samples)` keeps readings inside current lap intervals and adds
lap, stint and time from the lap start. RAW refuses resampling.

- `car.using(RAW).native(session_id, family)` returns sparse native timebases
  for a channel family, with current lap labels and discard status.
- `car.alignment(session_id)` returns corrected motion together on its
  selected sensor clock, with motion sources and lap labels.
- `car.aligned(session_id, channels, t_session_s)` fills channels on a supplied
  session clock in seconds using the reader's interpolation and hold policy.

Split on recording dates before fitting anything that learns across sessions.
For custom analyses, restrict the reader and include its fingerprint in cache
keys. Pass held-out session IDs to `build_warmup_table` as `exclude_session_ids`
or to the lap-simulation fold builders. These fits manage data access internally.

~~~python
fold = hash_fold(rec.date, k=10, seed=0)
held_out = set(rec.loc[fold == 3, "session_id"])
train = tel.only(rec.loc[~rec.session_id.isin(held_out), "session_id"])
key = train.fingerprint()
~~~

`Settings(threads=..., memory_mb=..., temp_dir=...)` configures a reader.
The memory budget limits concurrent sessions based on a 128 MB working
estimate per session. The returned Arrow table must fit in memory.

## Querying a service selection

For a service selection, DuckDB executes the same local query interface.
The service receives fixed relation names and session keys. A query over
`samples_raw` or `samples` reads privately granted Parquet objects. The
reader obtains original sample files only for whole eligible recordings.
A restricted selection receives filtered shards. Use `only()` to narrow the
sessions before reading samples or freezing a fit. Metadata alone does not
download those files.

A signed object URL is a five-minute bearer credential. Do not print, share
or persist manifests. Reopen the selection after a failed download or
authorization change. The host remains responsible for the access controls
and retention of any local data it chooses to keep.

## Running a fit from a service selection

An authenticated caller supplies `post(payload)` yielding decompressed NDJSON lines
from `/api/telemetry`. Open a new reader when the authorized selection changes.
Select the training sessions before materializing the input. Each job gets a
private, empty directory. Keep the returned SHA-256 digest in the job record.

~~~python
train = Telemetry(post=post).only(training_ids).using(SIM)
digest = train.pin(job_directory, ["speed_ms", "brake_bar"])
offline = Telemetry.pinned(job_directory, digest, corrections=SIM)
frame = offline.frame(["speed_ms", "brake_bar"], offline.laps)
~~~

The job receives one `telemetry.arrow` file containing the selected sessions'
metadata, bindings, verdicts, vehicle settings and native samples including
correction dependencies. Opening verifies the digest before decoding and runs
SQL against the pinned tables locally. Reopening needs no credentials or local
sample archive. `offline.using(RAW).native(sid, "gps")` retains tied readings on
their own clocks. Use `offline.fingerprint()` in fit caches to include the
selection, saved input and correction code. Allocate a new job directory and
digest after a scope, input, channel or calibration change.

## Layouts, timing gates and the M1 survey

`circuits` has one row per selected `(session_id, layout_id)`. `gates` is
ordered JSON with timing gate names and latitude and longitude in degrees,
start/finish first. A registered layout such as `fuji_short` keeps its gate
when `surveyed` is false. Unregistered layouts have null gates. Lap timing
and raw GPS clocks still work. `tel.circuit(layout_id)` returns `None` for
an unsurveyed layout in the selection. A different or damaged version fails
the digest check.

For a surveyed layout, `ver` is M1 and `fingerprint` is the SHA-256 of its
numeric survey file. `stations`, `ds_m` (map metres), `length_m` (reference
line metres) and `scale` (ground/map) describe its grid. Keep `provenance`
and `licence` with derived assets. The reviewed index in
[cloud/Service/M1.json](../../cloud/Service/M1.json) uses the gates in
`tire_etl.layouts` and the credits on the first line of the corresponding
[survey tables](../lapsim/survey/README.md).

~~~python
circuit = tel.circuit(layout_id)
if circuit is not None:
    from motorsports_data_notebook.tire_model.lapsim.circuit import at, to_circuit
    s, d, angle = to_circuit(circuit, lat, lon, course_rad)
    road = at(circuit, s, d, angle)
~~~

Keep the original GPS fixes and course in logged order. Course disambiguates
the two roads at Suzuka's crossing. `at` and `along` use the existing M1
surface, bank, grade, vertical curvature and legal limits. A job's pin carries
its survey arrays and provenance, so later runs reuse the same surface with
no checkout or network. Learn the driven line from the training fold only.

For a local operator handoff, the trusted job host supplies
`metadata, npz = tel.geometry_copy(layout_id, authorize=verify_grant)`.
The verifier must confirm a current explicit team grant for that layout and
source fingerprint. Record the decision separately. Store the public credit,
licence and both source and output digests with the independent geometry copy.
Only the four M1 arrays enter the file. The operator copy survives deletion
of the originating team. This helper prepares the copy in memory. The host
owns grant verification, persistence and publication.

## Rehearse team 1 migration and recovery (#437 E6, #435)

Use a frozen, authorized copy of the original date directories. Keep the
crosswalk in private job storage. The command requires the source tree and
the parser dependencies. The optional second pass reads and compares the
archived native clocks, values, supplements, added channels and indexes
using the existing backfill tolerances. It never fills gaps in the archive.

~~~sh
expected=b9c04afc33333c892094c907b8bdbf175ef2a3a152334afc13ebabd1db691e64
uv run --extra tire-etl python -m motorsports_data_notebook.tire_etl.inventory \
  "$ORIGINALS" --expect "$expected" --out "$JOB/inputs.json"
uv run --extra tire-etl python -m motorsports_data_notebook.tire_etl.inventory \
  "$ORIGINALS" --expect "$expected" --replay
~~~

The digest pins M0 at `997c35789dfd`: 899 archive, calibration, correction and
notes inputs under `data/telemetry` and `data/tire_dataset`. The later tyre
model and warmup table are derived outputs. Keep them separate. Each source
key retains both upload digests (435 XRK, 435 XRZ), manifest status, M0
recording, session, effective profile and clock shift. The extra manifest
entry resolves to the same recording by D3 clock/value fingerprint, despite
a byte change. The 434 recordings cover 335 timelines, 99 nonzero offsets,
333 timelines with laps and 3,756 intervals. The catalog counts 38,784
channels and 1,009,086,695 readings. Investigate every drift before import.

1. In isolation, restore the ledger, recordings, assignments, profile revisions,
   signed-off corrections and reasons, M1 surveys, input pins and parser/query
   versions. Keep traffic, imports and fits stopped. Replay confirmed deletions
   and revocations through the recovery point. Incomplete coverage keeps access
   closed. Exclude purged originals from each replay and reject stale attempts.
2. Recreate the empty team datasets, permissions and caches through the managed
   provisioning path. Feed surviving originals through normal upload and
   import jobs. Join the private source hashes to the returned upload and
   recording keys. Resolve aliases against the observed parser fingerprints.
   Retain each legacy offset and the reason for a different approved origin.
3. Verify one known recording's sample counts and native clocks, intervals
   and motion decisions. Compare the README selection, timestamp and null
   masks and all seven values. Repeat deletion, surviving-copy, scoped-member
   and second-team isolation checks. Record elapsed time, recovery point,
   missing inputs, billed bytes, incremental cost and cleanup before reopening.
