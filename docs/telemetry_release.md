# Shared telemetry releases (M0)

The archive inventory and release tooling extend the existing [schema 9 tire
dataset](../data/tire_dataset/README.md). Both native and aligned readers can
select the same frozen copy of the sessions, laps and native streams. The
archive has additional channels and companion data. Their discovery never
makes them eligible for a tire fit or vehicle-dynamics score automatically.

## Build, inspect and refresh

Use a successful, read-only AiM snapshot of the entire archive. Prefer a mounted
immutable backup snapshot. The scan checks the successful backup marker, the
file listing and every file's size/mtime/inode before and after scanning. A
missing mirror, missing marker or changing file makes the scan fail. The
archive and release registers contain private paths, metadata and content
digests. Keep them in a private workspace. The command's printed summary is
aggregate-only.

```sh
uv sync --locked --extra tire-etl --extra tire-model
uv run python -m motorsports_data_notebook.tire_etl.inventory \
  "$AIM_SNAPSHOT" data/tire_dataset workspace/m0/archive.json --workers 8
uv run python -m motorsports_data_notebook.tire_etl.release build \
  data/tire_dataset workspace/m0/archive.json workspace/m0/releases
uv run python -m motorsports_data_notebook.tire_etl.release inspect \
  workspace/m0/releases "$RELEASE_ID"
```

For a large archive, scan and decode the native recordings before reading video
payloads by passing `--skip-media-digest` to `inventory`. Complete the pending
video SHA-256 digests against the same immutable snapshot with:

```sh
uv run python -m motorsports_data_notebook.tire_etl.inventory \
  "$AIM_SNAPSHOT" data/tire_dataset workspace/m0/archive-full.json \
  --complete-media-from workspace/m0/archive.json --workers 4
```

The release command requires all content digests by default. `--allow-staged`
allows an explicitly provisional release which declares the number of video
payloads left unpinned. Use the fully reconciled release for frozen analyses.

`release build` creates a content-addressed directory under the release store.
The manifest identifies the archive, old storage version, schema, runtime
versions, extractor, profiles, configuration/calibration files, release code,
and reader code. It pins every dataset and metadata file by digest. Identical
inputs produce identical release IDs and row counts. The original dataset and
mirror stay read-only. The existing tire model and warmup-table artifacts are
frozen with the dataset for baseline reproduction. Their contents are downstream
reference results and do not determine shared measurement validity. Releases contain private metadata and a copy of the
existing Parquet dataset, while the native recording bytes remain on their
pinned backup. For reproduction of the native archive checks retain the backup
itself as well as the inventory and its matching checkout.

To detect changes, scan a fresh snapshot into a new file, then compare the two
inventories:

```sh
uv run python -m motorsports_data_notebook.tire_etl.release compare \
  workspace/m0/archive-full.json workspace/m0/archive-next.json
```

The Python `inventory.compare_snapshots` API returns a private diff including
added, changed, missing and moved paths, replacement source identities,
ambiguous matches, affected session IDs and channels. Confirmation of a move
requires a unique digest in both snapshots. A new file version has a new
content identity. A move preserves its identity. A case collision is
ambiguous. Archive groups and duplicate digest groups identify related data
across extraction rows. #670 can migrate the legacy absolute-path manifest
using these reconciled portable identities.

Reconcile each new extraction before publishing. An old release is selected by
its exact release ID with `release.open_release(releases_dir, release_id)`,
which verifies the pinned dataset files and metadata. Cache keys include the
release ID in addition to the measurement and calibration. Old releases and
their caches retain their original inputs. A change of release or storage
contract requires a compatible reader or a rebuilt release. No existing native
Parquet schema migration is needed for M0 because the new keys and provenance
are companion tables.

## Contract

| File | Contents |
|---|---|
| `archive.json` | Source versions, native decode fingerprints, companion evidence, unmatched records, manifest path and decoded-sample reconciliation |
| `schema.json` | Physical column types, units, frames, missing values, time references, keys, quality fields and derivation policy |
| `sources.json` | Private per-file occurrence and content identity, decoder statistics and extraction joins |
| `sessions.json` | Legacy `session_id`, stable `session_key`, configuration, source content IDs, duplicate groups and coverage |
| `laps.json` | Lap/stint keys linked to the original session and lap number |
| `streams.json` | Native stream identities, original rate and channel metadata, sample counts and source links |
| `channel_matrix.json` | Per-source evidence by layout, car, installation and date, including channel availability and Parquet comparison |

`source_id` is based on a SHA-256 content digest and identifies the content
across copies. A decoded fingerprint is separately calculated from channel
names, units, native clocks and values, identifying alternative containers of
the same samples. File paths are private occurrences. Identifiers are scoped
to their key type. `session_key` is derived from the legacy session ID so all
existing session, lap and timeseries joins remain usable. If extraction changes
a grouping or a corrected session's ID, match through the constituent source
and duplicate group identities. Native streams use `(session_key, timebase)`.
At sample level, `(session_id, timebase, lap_num, sample_idx)` is unique even
when a logger repeats timestamps. Every sample must join a known lap and
stint. Release validation reads the native key columns to verify these joins.

A file can carry a recorded channel absent from Parquet. The matrix labels
such varying channels as `omitted`, logger-recorded GPS derivatives as
`derived`, other usable extracted channels as `raw`, and constant/empty
signals as `unusable`. Native stats include source units, rate, finite count,
range, positive step between distinct observed values, gaps over one second,
non-increasing clocks and display-limit hits. A display-limit hit is a
clipping candidate. A minimum observed step is a diagnostic, not a calibrated
resolution. The matrix also compares finite and invalid samples on matching
session clocks against Parquet, preserving the known brake and steering
questions in #747. A 10 Hz steering stream and 5–10 Hz gear stream retain
100 ms and 100–200 ms native timing respectively even when aligned to 50 Hz
IMU samples. Camera CSVs are resampled exports and remain excluded from the
native baseline.

The configuration table retains the source car and corrected car, vehicle
profile and private installation identity. Powertrain periods come from
`lapsim.car.POWERTRAINS`, including the Inferno 86 change on 2026-06-01. Tire
compound observations use the existing curated session labels and note
matches. Individual tire-set IDs, gearing and undated setup history are
unknown where there is no evidence. Explicit setup observations are kept
with their original match confidence. Hourly weather joins the UTC hour
containing session start. A later configuration record never backfills an
earlier session. The optional `configuration_history.yaml` input can encode
additional documented gear, tire-set, setup and engine periods using a
`periods` list of mappings with `car`, `field`, `from`, `until`, `value` and
`source`. Lower bounds are inclusive, upper bounds exclusive, and incompatible
active values produce `conflict` rather than an arbitrary winner. The release
retains conflicting evidence. No inferred compound, gearing or setup is added
as a measured value. Shared logger profiles are resolved using vehicle and
logger together with explicit session overrides. #437 fields such as vehicle,
layout, session, stint, channel unit and recorded sample time have corresponding
fields here. Cloud ingestion and the existing absolute-path manifest migration
remain separate work.

## Archive reconciliation and recovery priorities

Four-shock and paired-brake candidates require finite and varying samples on
all constituent channels in at least one native file. The archive checks for
simultaneous samples at moving GPS instants using a maximum 200 ms preceding
sample age. It additionally measures candidate time with GPS deceleration
above 1 m/s². Those are coverage diagnostics. They do not establish a calibrated
travel, pressure, validity or independently scored maneuver. Reconcile with
#798 calibration and #799 window masks before use.

| Priority | Recoverable measurement | Current extraction and required evidence | Use |
|---|---|---|---|
| 1 | Paired front/rear brake pressure | Front is in `brake_bar`, rear is omitted. Confirm units, zero, sign, sensor gain, installation scale, clock overlap and hydraulic piston/axle allocation. #747 tracks parser differences. Validate application/release against independent speed-change and pressure evidence. | Dynamics (#811, #819), tire heat allocation after evidence |
| 2 | Four shock-pot channels | Present on candidate source files but omitted from Parquet. Apply axle-specific pot calibration, motion ratio, unloaded reference and mounting sign. Validate with bench travel, spring/damper evidence and held-out axle/load maneuvers. | Dynamics (#826), tire loads when validated |
| 3 | Four wheel pickups | Stored when present. Retain original rates, inspect dropouts, clipping, sentinels and scale. Measure effective rolling radii and low-slip speed reference by configuration. | Dynamics (#818), thermal slip evidence after validation |
| 4 | TPMS, IR and motion channels | Native streams already extracted where available. Check age, restarts, clock discontinuities, sensor response and tire-set provenance independently of model fit. | Tire and dynamics (#821) |
| 5 | Steering, IMU, throttle and drivetrain | Native clocks already stored. Verify steering center, sign and finite range, IMU mounting and independent yaw, throttle angle versus percentage, engine and gear history. | Both (#796, #798) |
| 6 | Camera exports and setup records | Preserve as companion candidates, with metadata clock and route evidence. Confirm GPS route, vehicle, duplicated footage and cross-date matches before adding observations. Setup/tire records need dated identity and evidence. | Both after confirmation |

The archive grouping cross-check uses filename run adjacency, car overrides,
wall-clock gaps and GPS-detected layout. Overlap/restart candidates retain
their interval relationship and decoded fingerprints for fold isolation.
Alternate XRK/XRZ bytes and identical decoded samples are separate file
occurrences sharing a duplicate group. CSV and video joins by common stem or
metadata minute-clock overlap are candidates, and unverified camera-only GPS
laps remain excluded. Fuji Short remains a separate layout.

## First archive survey

The mounted hourly snapshot at 2026-12-21 02:00:10 UTC reports its successful
backup on 2026-12-20 at 18:12:47 UTC. The dataset at 9d3b143 contains the same
435 manifest rows and 335 grouped sessions as the issue's dd30747 baseline.
The native survey at this pin decoded all 435 XRK and all 435 XRZ recordings,
with 434 distinct decoded-content fingerprints and zero missing manifest
inputs. The inventory also retains 563 CSVs, 228 MP4s, and 60 RRK/BAK/DRK
companion occurrences. These additional files do not add sessions to the
extracted baseline. There are 433 successfully extracted source records and
two failed extractions (Sodegaura and Motegi Full).

| Layout | Manifest records | Session paths | Sessions | Partial, no TPMS | Extraction errors | Four shock candidates | Paired brake candidates |
|---|---:|---:|---:|---:|---:|---:|---:|
| Fuji GP | 75 | 75 | 67 | 17 | 0 | 36 | 10 |
| Tsukuba 2000 | 105 | 105 | 83 | 11 | 0 | 46 | 37 |
| Sodegaura | 99 | 98 | 82 | 48 | 1 | 24 | 0 |
| Three target layouts | 279 | 278 | 232 | 76 | 1 | 106 | 47 |

The one additional Sodegaura manifest record is a distinct byte payload with
an identical decoded fingerprint to another recording in its session. The
failed Sodegaura extraction is a separate record and has no native Parquet
stream. Altogether 77 target-layout sessions lack TPMS if the error row is
included. Elsewhere, 156 selected recordings represent 103 sessions, including
one Fuji Short session. Four sessions with unknown layouts remain inventoried.
The 162 sessions used by the three standard circuit builds are a downstream
selection from the 232 grouped target sessions.

| Car | Fuji GP | Tsukuba 2000 | Sodegaura |
|---|---:|---:|---:|
| Inferno 86 | 27 | 15 | 73 |
| KK-SII | 10 | 37 | 0 |
| KK-F | 8 | 28 | 0 |
| KK-F-V2 | 15 | 3 | 0 |
| SFJ | 7 | 0 | 0 |
| RX8 | 0 | 0 | 8 |
| 718 Cayman | 0 | 0 | 1 |

All shock/brake candidate counts reproduce the initial survey. The four shock
channels overlap moving GPS for approximately 41,501, 51,392 and 35,440 native
file seconds at Fuji, Tsukuba and Sodegaura, respectively. For paired brake
pressure, all 47 target-layout candidates are KK-SII sessions, with approximately
3,756 and 12,890 seconds of simultaneous moving/decelerating evidence at Fuji
and Tsukuba. These seconds are exposure before calibration, overlap
deduplication and maneuver eligibility.

The 27 Inferno 86 Fuji GP sessions include 22 first-engine and 5 second-engine
sessions. Twenty-five select GPS-position yaw, and the two first-engine
sessions with absent TPMS select raw IMU. Raw steering is 10 Hz in all 27,
while gear is 5 Hz in 25 and 10 Hz in two. Raw IMU acceleration and yaw are
50 Hz. Only an independently valid reference can score a yaw model.

The Parquet key validation covers all 335 sessions, 3,756 laps, 399 stints,
333 series files, 3,769 native streams and 102,123,992 samples. Configuration
joins resolve 331 hourly weather records and 82 setup-note observations.
The initial exact-clock comparison of raw and stored channels found 74 brake
and 114 steering sample pairs where both values are invalid. It found zero
native-finite/Parquet-invalid or Parquet-finite/native-invalid pairs for these
two channels on this revision. #747 recorded the same count of NaN differences
on an earlier parser/re-extraction attempt. The revised audit explicitly
excludes repeated-clock pairs whose source sample cannot be identified
uniquely in the original Parquet tables. The current inventory records their
ambiguity rather than attributing differences to sensor scale or parser.

### Full content verification

The complete snapshot `snapshot-610918ea21c05f139d0b7a79da8bd171`
covers 1,721 occurrences, 253,915,556,644 bytes and 1,699 distinct file
digests. Of the 851 companion files, 667 have candidate joins, one has an
ambiguous join and 183 remain unmatched. Timing metadata is available for
227 of the 228 videos. Camera exports suggest one Fuji GP and eight Tsukuba
intervals without native log coverage. They supply no extra scored laps.
The 336 source groups include the duplicate Sodegaura recording described
above. No decoded recording is attributed to two distinct evaluation dates.

Of 297,263,325 clock pairs, 32,446 have repeated, ambiguous timestamps.
Of the rest, 297,230,689 agree within tolerance with finite values and 188
are invalid on both sides. Two Fuji GP KK-F samples have a finite Parquet
value and invalid native value, one each in `gps_lat_g` and
`gps_yaw_rate_dps`. Keep those two parser discrepancies visible alongside
[#747](https://github.com/m3rlin45/motorsports_data_notebook/issues/747).
The baseline preserves the original Parquet values. Any re-extraction
requires a new comparison and release.
