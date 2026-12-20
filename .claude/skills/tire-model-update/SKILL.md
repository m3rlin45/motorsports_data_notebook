---
name: tire-model-update
description: Refresh the tire dataset from the AIM RaceStudio3 folder (new sessions, notes, weather), reconcile misidentified circuit variants, retrain the cold tire pressure model, validate, regenerate the parity fixture, and commit.
---

# Tire Model Update

End-to-end refresh of `data/tire_dataset/` and the fitted warmup model, ending in a
single Sapling commit. Use the project recipes, CLI and committed scripts.
Use `sl` for source control.

```
/tire-model-update [--aim-root PATH] [--notes-root PATH]
```

## 0. Preflight

From the checkout or linked worktree being refreshed, set these paths once
and use them in the commands below. The AIM root contains one `YYYY-MM-DD/`
folder per track day. The notes root contains the `Car Running Notes` `.txt`
files.

```bash
repo=$(sl root)
aim_root='/absolute/path/to/RaceStudio3/user/data'
notes_root='/absolute/path/to/Car Running Notes'

cd "$repo" && uv sync --extra app --extra tire-etl --extra tire-model
cd "$repo" && sl status && sl log -l 3 --template '{node|short} {desc|firstline}\n'
```

- The working copy must be clean apart from pending changes under
  `data/tire_dataset/` (a deliberately staged schema bump or dropped weather
  cache is fine and gets folded into this refresh's commit). Anything pending
  under `src/`, `tests/` or elsewhere: stop and report.
- Note the current `MANIFEST.jsonl` line count and the last `tire dataset:` commit
  date — the commit message needs the date range of what you add.

```bash
cd "$repo" && wc -l data/tire_dataset/MANIFEST.jsonl && ls "$aim_root" | tail -15
```

The strict standing holdout in step 5 reads the GSI elevation tiles from
`workspace/lapsim/gsi/` in this worktree. Copy an existing tile cache there
or fetch the tiles over the network with B2. Direct its track output to
a temporary directory.

```bash
cd "$repo" &&
    track_scratch=$(mktemp -d) &&
    uv run python -m motorsports_data_notebook.tire_model.lapsim.cli \
        --tracks-dir "$track_scratch" check-track-truth
```

Use the regular B2 recipe in step 5 when the refresh includes a track update.

## 1. Extract new sessions

```bash
cd "$repo" && {
    LOG="${TMPDIR:-/tmp}/tire-etl.log"
    uv run python -m motorsports_data_notebook.tire_etl.cli extract --aim-root "$aim_root" > "$LOG" 2>&1
    echo "exit=$?"
    grep -E "^extract:|re-split|layout split|wall-clock|pruned" "$LOG" | tail -40
}
```

The manifest identifies a recording by its absolute path, and the extract
checks its size and mtime. For an additive refresh from a mirror, expose the
recordings at the AIM path recorded in the manifest and append
`--since YYYY-MM-DD` with the first date to import. A different root can
add duplicate rows and a mirror can have different mtimes. See #670 for the
portability work needed for a full refresh from another machine.

(Use your session scratch directory for `LOG` if `/tmp` is not writable. A full
re-extract takes 15–25 minutes: either give the command a 30-minute timeout, or
run it in the background and read the log when the `extract:` line appears.
The CLI parses with libxrk's Rust backend (`LIBXRK_BACKEND=rust`, set in
`cli.main`): the Cython parser leaks ~30 MB per file (libxrk #111) and a full
run climbs past 14 GB with it; the Rust parser stays near 1.5 GB and its output
matches on every logger channel, timecode and lap. It prints `Bad bytes(...)`
lines for some files; those are parser diagnostics, not errors.)

Idempotent: only files that are new, changed, or extracted with an older
`EXTRACTOR_VERSION` are processed. After a loader/merge/registry code fix
*without* a version bump, nothing would be re-processed: use
the extraction command above with `--force` (everything) or
`--force --since YYYY-MM-DD`. After an extractor bump **every** session is
re-extracted (~360 files, 15–25 minutes): run the command with a 30-minute
timeout, or in the background and poll the `extracted=` counter in its log.
Output ends with
`extract: scanned=N skipped=N extracted=N errors=N pruned_sessions=N superseded_files=N`
(`superseded_files` counts manifest rows replaced because the same recording
now appears under another spelling or extension — a lowercase `.xrk` next to
the `.xrz` an earlier run extracted; the old spelling's session is pruned). The
exit code is 1 whenever *any* file errored (never hide it behind a pipe), and
that is normal: every file with no full lap is an error, and after a full
re-extract that is ~70 of ~390 files. List them and confirm each has
`n_laps = 0` — the message lives in the sessions table, not the manifest:

```bash
cd "$repo" && just tire-query "SELECT date, car, track, n_laps, error_msg FROM sessions WHERE status = 'error' AND date >= '<first new date>' ORDER BY date"
```

After an extractor bump run that query without the date filter (expect ~25
error sessions, all with `n_laps = 0`). An error with `n_laps > 0`, or a
message other than `no usable reference channel or no laps` / `no samples
inside any lap` / `tpms channels missing` (that one is `partial`, not an
error), is a real failure: stop and report it.

**Lap semantics:** `n_laps` counts *full* laps only. libxrk (≥ 0.13) types the
first and last lap of a recording as out/in and the loader drops them, so a
one-lap file (an out-lap only) is a benign `no laps` error, a single-file
session has one lap fewer than the dash shows, a merged restart pair loses
one per file, and a run recorded as many one-lap fragments keeps nothing.
The model never used those laps (the training-time filters exclude in-laps), but
`n_laps` in commit messages before 2026-10 predates this typing. The
`pruned_sessions=` counter at the end of the extract output is the number of
stale rows removed because merge grouping changed; non-zero is normal after
an extractor bump and means nothing by itself.

**What the extractor now does for you:** the track is resolved from the GPS
trace, not the filename. The AIM dash can be set to the wrong circuit *variant*
("Suzuka West" while running the full circuit, "Tsukuba_Bike" in a car session,
"Motegi East" on the full course) or to no track at all ("Generic testing",
"Race"). `tire_etl/layouts.py` holds the canonical circuit registry (per-venue
start/finish gates and the layouts that cross them); the extractor picks the
layout actually driven, coerces `track_canonical` to it, and when the logger's
lap beacon sat on the wrong line it re-splits laps at the correct start/finish.
Layouts that cross exactly the same gates (Fuji GP vs Short) are separated by
the measured GPS lap length against the registry's nominal `lap_length_m`, not
by the dash variant name — every "Fuji GP Sh" session so far lapped the 4.5 km
GP course (#209). Every session row records how it was resolved
(`track_resolution`, `lap_source`, `layout_id`, `beacon_gate`, `n_laps_logger`,
`lap_length_m`).

## 2. Audit the reconciliation

```bash
cd "$repo" && just tire-track-audit --since YYYY-MM-DD
```

After an extractor bump the run **without** `--since` is mandatory —
historical sessions may have been reconciled for the first time (expect roughly
60–65 rows: ~13 re-split, ~32 variant overrides of which 19 are "Fuji GP Sh"
sessions resolved to the GP course by lap length, ~8 GPS-supplied tracks, and
the four 2025-07-22..24 "Generic testing" road drives with laps and no venue
that make the command exit 1 every run; the exact counts drift by a few as
fragments gain or lose their single lap). Read every row. Expected and fine:

| `track_resolution` | `lap_source` | Meaning |
|---|---|---|
| `gps_override` | `gps_resplit` | Wrong dash variant; laps rebuilt at the real S/F. Check `n_laps` ≈ `n_laps_logger` (−1 per file is normal: the offset beacon loses a partial lap at each end; `n_laps_logger` sums all files of a merged session). `n_laps = 0` with `n_laps_logger ≥ 1` is a fragment whose only lap was split on the wrong line and was dropped on purpose. |
| `gps_override` | `logger` | Wrong variant *label* but the beacon already sat on the real S/F (e.g. "Motegi East" selected, main-line beacon; "Fuji GP Sh" with a 4.5 km `lap_length_m`, i.e. the GP course). Nothing to do. |
| `gps_override` or `declared` | `logger_unverified` with laps | Beacon not matched to any gate (no GPS fix at the lap starts) and no re-split possible; logger laps kept. Sanity-check lap times against the venue's normal. |
| `declared` | `gps_resplit` | Variant was right but the beacon was not on any gate (GPS gaps / odd beacon placement); laps rebuilt. Check lap times. |
| `gps` | `logger` | Filename/Venue had no track; GPS supplied it. |
| `declared` | `logger_unverified`, `n_laps = 0` | A no-lap file (out-lap only), possibly with a variant layout like `suzuka_west` / `motegi_east` from a single gate crossing. Harmless. |
| any | any, `track_canonical` null, `n_laps = 0` | Road drive or an unregistered venue with no laps. Harmless. |

Exit codes: 0 when every lapped session has a venue; 1 when a lapped session
has `track_canonical` null (see "Needs action").

Needs action:

- **`track_canonical` is null with `n_laps > 0`** (exit code 1): the car ran at a
  venue not in `layouts.VENUES`. Measure the start/finish point (median GPS
  position at the logger's lap starts — see the module docstring), add a `Venue`
  with gates + layouts to `src/motorsports_data_notebook/tire_etl/layouts.py`,
  add the name to `tire_etl/tracks.py` (weather coordinates + aliases), add a
  registry test in `tests/tire_etl/test_layouts.py`, then re-run
  the step 1 extraction with `--force --since YYYY-MM-DD`. Road drives
  (no laps) are fine to leave.
- **A re-split session whose lap times look wrong** (not ≈ the venue's normal lap
  time for that car): inspect with
  `just tire-query "SELECT lap_num, lap_time_s, is_outlap, is_inlap FROM laps WHERE session_id='<id>'"`.
  If the gate geometry is off, fix it in `layouts.py` and re-extract that date
  with `--force`.
- **A genuine new layout** (e.g. a real Suzuka West day): it will be classified
  as its own `layout_id` but pooled into the venue's `track_canonical`, matching
  the Fuji GP/Short and Motegi/East convention. Mention it in the summary; do not
  change the pooling in this skill.

**File comments.** Each `.xrk` carries the RaceStudio "Long Comment" the
driver typed (tire fitted, setup, race result); the extractor (≥ 0.13.0)
stores it as `sessions.comment` and step 3's per-day parse reads it next to
the run notes. After step 3, check that every tire named in a new session's
comment became a compound label (sidecar rows override):

```bash
cd "$repo" && just tire-query "SELECT s.date, s.car, s.n_laps, s.comment, m.tire_compound_fl, m.track_condition, m.note_session_index FROM sessions s LEFT JOIN read_parquet('data/tire_dataset/notes_matches.parquet') m USING (session_id) WHERE s.date >= '<first new date>' ORDER BY s.date, s.session_id"
```

A tire the model did not recognise: pin the session in
`data/tire_dataset/tire_compounds.yaml` with the comment as provenance, or
extend the prompt's compound list.

Also check merges. Files merge only when they share filename date/driver/car/
track/session-type, have consecutive run numbers, start within 5 minutes of
the previous file's end of recording, and resolve to the same GPS layout. A
group that newly merged or split versus the previous commit shows up as a
changed `session_id` in the manifest diff (step 5); spot-check one of each by
confirming the files' lap times look like one continuous run.

```bash
cd "$repo" && just tire-query "SELECT date, car, track_canonical, layout_id, lap_source, n_laps, status, len(xrk_paths) n_files FROM sessions WHERE date >= '<first new date>' ORDER BY date, session_id"
```

**Car labels.** The KK-SII, the KK-F and the KK-F-V2 share one SW4 wheel and
the vehicle name on it is changed by hand; a recording made before the name was
switched says the wrong car. Its channel set gives it away: the KK-SII logs
analog `F_BRK` / `Throttle` / `RPM` and no ECU stream, the KK-F / KK-F-V2 log
the ECU stream (`ENGRPM`, `TA`, `P_Brake_Actual`). After the extract, list the
new KK sessions and look for one with no `controls` timebase next to sessions
of the same day that have one:

```bash
cd "$repo" && just tire-query "SELECT session_id, car, car_declared, profile_name, timebases FROM sessions WHERE car LIKE 'KK-%' AND date >= '<first new date>' ORDER BY session_id"
```

A mislabelled recording goes into `data/tire_dataset/session_overrides.yaml`
(one entry per file: `date`, `file` without extension, `car`, `reason` with
the evidence), then repeat the step 1 extraction. It re-extracts the files
whose entry changed, under the corrected car's session id and profile. Say
which sessions were corrected in the summary and the commit message.

## 2b. Audit the sensor verdicts (schema ≥ 7)

```bash
cd "$repo" && just tire-kinematics-audit --since YYYY-MM-DD 2>&1 | tail -40
```

The extractor checks the IMU against GPS position and speed, using the
fastest full lap with live IMU samples. It records `accel_source` and
`gyro_source` on the session row. Acceleration verdicts include `imu`,
`imu_swapped`, `imu_rotated`, `gps_channel` and `gps_position`.
The audit prints the regression numbers behind each verdict and re-scores
the chosen series against the reference. The gate bands (§1.0d) are lateral
slope 0.9–1.1 and corr ≥ 0.9, longitudinal slope 0.85–1.15 and corr ≥ 0.85
on braking samples, and yaw slope 0.9–1.1. The audit exits 1 when a scored
session falls outside a band.

- Expect `imu` on most Inferno 86, EK9, RX8, SFJ and SW4 KK-F / KK-F-V2
  sessions. For `imu_rotated`, review `kin_imu_rot_deg` and the
  `kin_imu_rot_*` checks. Compare the angle across sessions of the same
  car and day. #247 identified candidates among EK9 sessions on
  2025-09-13/14 and Inferno 86 sessions on 2025-03-08/20.
- The two 2026-05/07 KK-F data loggers (profile `KK-F (data logger)`)
  use `gps_channel`, with lateral IMU slopes of 0.25–0.62×.
- Expect `imu_swapped` on the KK-SII since 2026-03-18. Its dash logs the
  two horizontal channels exchanged. `imu_lat` reads `twisted`, the
  `imu_swapped_*` checks pass and the loader exchanges the columns.
- Expect `gps_position` for yaw on the Inferno 86 since 2025-06-09 and
  on the SFJ, whose gyros read about 0.87× the reference.

The audit's `win_imu`, `win_gps` and `win_discard` columns count the
session's 20 s windows by source (extractor ≥ 0.21.0): a
sound IMU is used in every window it has live samples for, the GPS fallback where it has
none or is frozen, and a window is discarded when the GPS has a spike over 3 g with no IMU
behind it. The Feb–May 2026 KK-SII sessions whose IMU/gyro stream stops part-way through
the file show as `imu_swapped` with `win_imu` windows up to the stop and `win_gps` after
it. Expect well under 1 % of all windows discarded, almost all on sessions without an IMU;
`win_mismatch` above 3 (the IMU fails to follow GPS in that many windows) demotes the
session to GPS with note `imu_window_mismatch` and is worth a line in the summary. A new
session whose verdict is not explained by its numbers (an `imu` with slope
outside 0.9–1.1, a fallback whose IMU numbers look healthy) is worth a line in
the summary; `--recheck` recomputes the verdicts with the current thresholds
without re-extracting and marks what would change. Expect ~20 % of
sessions outside a band, all on the braking-only longitudinal regression
(slope 1.15–1.2 from pitch, corr 0.8–0.85 on the range-restricted subset);
the Inferno 86 (since 2025-06-09) and SFJ gyros read 0.85–0.88× and fall
back to position yaw by design. A *lateral* band failure or a new
accelerometer fallback is worth a line; lateral slopes of 0.92–0.97 on an
`imu` verdict are body roll, not a fault.

## 3. Notes and weather

Check that `notes_root` contains the full run notes. If they are unavailable,
skip notes enrichment and report it. Running it with missing notes can
replace or remove cached entries for earlier days (#670).

```bash
cd "$repo" && test -d "$notes_root" &&
    uv run python -m motorsports_data_notebook.tire_etl.cli enrich-notes --notes-root "$notes_root"
cd "$repo" && just tire-weather && just tire-amedas
```

Notes enrichment makes one `claude -p` (Sonnet) call per track day that has run
notes or a session comment: the day's `.txt` notes plus every logged session
with its RaceStudio comment go in, one record per session comes out (notes
block matched, cold pressures, tire compound, condition). Cached per day in
`session_notes/` (committed); only days whose notes, sessions or comments
changed re-parse. It prints `days= cached= parsed= errors= rows=`; a non-zero
`errors` is a day the model answered badly — re-run with `--force`, and if it
persists read the day's `session_notes/<date>.json` `input`. `tire-weather` fetches
Open-Meteo history for each new track day and the two days before it (UTC days
D − 3 … D), one request per run of missing days — network required; it prints
`weather: tracks= dates= days= cached= requests= failed= added= filled= differing=`.
If `failed` is above zero, retry once, otherwise report and continue (the model
falls back to track medians for missing weather, and the build logs sessions with
less than 48 h of weather history). `differing` above zero means the archive has
revised hours already cached; they are kept as cached; report it. The notes'
`track_condition` is the driver's word ("damp" included) and is not the model's
condition, which is dry or wet from the weather (`docs/track_moisture.md`).
`tire-amedas` fetches JMA's 10-minute pages (one request a second) for each new
track day and the two days before it, at the circuit's station; it prints
`fetched= incomplete= failed=`. A failed or incomplete day is a warning and is
fetched again on the next run; report it and continue.

## 4. Sensor audit

```bash
cd "$repo" && just tire-sensor-audit 2>&1 | tail -30
```

Lists (session, corner) TPMS channels that look stuck. The audit's own
threshold produces ~10 candidates with std 0.25–1.0 °C every run; those are
live sensors. Only add a row to `data/tire_dataset/sensor_blacklist.yaml`
when std < 0.1 °C over ≥ 10 laps while the other three corners vary normally;
otherwise leave the file alone (it has needed no entry so far) and list any
*new* candidate session in the summary.

## 5. Retrain and validate

For an ordinary data refresh at existing layouts, use the committed tracks.
When updating the track models, run B2 (`just tire-lapsim check-track-truth`)
and review `data/lapsim/tracks/` before exporting. B2 writes that directory
by default. See the [evaluation recipe](../../../docs/calculator_evaluation.md#changing-something-and-measuring-again)
for the track and car gates.

Run `just tire-lapsim export-entries` after the dataset, cars and tracks are
ready and before building the warmup table. The export writes the latest
simulated laps and their car models to `data/lapsim/exports/` and
`data/lapsim/cars/`. The warmup build places the existing export in
`tire_model.json`.

```bash
cd "$repo" && just tire-lapsim export-entries
```

After the export succeeds, retrain and validate.

```bash
cd "$repo" && LOG="${TMPDIR:-/tmp}/tire-build.log" && just tire-build-warmup-table 2>&1 | grep -v "^DEBUG" > "$LOG"; tail -25 "$LOG"; grep "t_air_c by source" "$LOG" | tail -1
cd "$repo" && just tire-predict-holdout --n-folds 5 2>&1 | tail -40
cd "$repo" && just tire-predict-holdout --n-folds 5 --inputs oracle 2>&1 | tail -40
cd "$repo" && just tire-predict-validate 2>&1 | tail -20
cd "$repo" && just tire-pace-check 2>&1 | tail -22
cd "$repo" && just tire-lapsim check-pressure-holdout --arms calculator served
```

The standing holdout compares the logged baseline and shipped rules on
strict folds. If it reports `StrictInputError` for a missing elevation tile,
check the tile cache from preflight in this worktree.

`tire-pace-check` is the within-session test of the target-lap-time model
(docs §2.10): observed vs simulated per-corner heat of each session's
fastest clean laps. Expect |bias_log| ≤ 0.01 and slope ≈ 1 on every corner;
a corner drifting past ±0.02 means the force shares changed how a faster
lap loads it — report it with the holdout numbers.

`t_air_c by source (sessions): amedas N, archive M, ...` is where each
session's air temperature came from. A session at a track with an AMeDAS
station whose day is not in `weather_amedas_10min/` falls back to the
Open-Meteo hour without any other message, and so does everything else the
model reads of that day's weather (the rain, humidity and wind of the water
balance and so the condition label, and the lap simulation's air): if
`archive` (or `median`)
is above zero, check that step 3's `tire-amedas` fetched the new days
(it never fetches today's JST date, so a day driven today falls back
until it is fetched the next day), run it again, and retrain. minami and
marutai have no station and always count as `archive`. Report the line.

**Out-laps and the cleaned table (dataset schema 4; native rates since
schema 7).** The committed laps table is raw: no TPMS masking and no
`tire_usable` column. The timeseries keeps every channel at its native rate
and the loaders merge at query time, so a fit reads 50 accelerometer samples
per rolling second where it used to read one or two. The model cleans
it on load (`tire_model/cleaning.py`: stale-TPMS prefix masked, per-lap TPMS
summaries rebuilt, usability flags). For queries that
need the cleaned view, materialise it first:
`just tire-clean-laps --out "$TMPDIR/laps_clean.parquet"` and
`read_parquet('<that path>')` in `just tire-query` (it carries date, car,
track_canonical, tire_usable and exclude_reason). After a refresh, sanity-check
the new sessions' out-laps there: `SELECT session_id, lap_num, outlap_from_pit,
moving_s, tpms_temp_fl_start, tpms_press_fl_start FROM read_parquet('<path>')
WHERE is_outlap AND tire_usable ORDER BY session_id DESC LIMIT 20` —
`outlap_from_pit` should be true for real pit exits (file starts mid-track are
not), `moving_s` a plausible pit-exit-to-line time for the track, and the
start pressure the cold pressure the driver set (a value 0.2+ bar above the
following lap's start is a stale wake-up reading the mask missed).

**Fit method and the before/after baseline.** Pass 1 is the per-second fit
on the pressure-implied gas temperature (`tire_model/statespace.py`, docs
§2.6a); the per-lap closed form was removed with schema v5, so there is no
`--fit-method` cross-check any more. The apples-to-apples comparison is the
same 5-fold holdout run on the committed dataset: export it with
`sl archive -r . -I 'data/tire_dataset/**' <scratch>` and run
`uv run python -m motorsports_data_notebook.tire_model.cli holdout --n-folds 5 --dataset-root <scratch>/data/tire_dataset`.
Quote both pooled and per-car hot-pressure MAEs. When a car's MAE moves by
more than ~0.01 bar (or ~1 °C) and that car got only a handful of new laps,
find the session: group the holdout frame's residuals by session and corner
(`validate._collect_holdout_frame` returns them) for both dataset roots and
look for one session carrying a large bias — a bad stint anchor (stale TPMS
wake-up reading, mid-track file start) looks like +30 to +50 °C on every
lap of one stint, and the fix belongs in the extractor, not the model.

**Rain buckets.** Wet τ/K are fitted per condition (dry, wet: no third
state since 2026-12-12) with
τ_rain ≤ τ_dry bounded inside the fit, and only when a (car, track) rain
bucket has ≥ 3 sessions; thinner buckets fall back to dry at prediction.
The holdout prints a per-condition table — quote the wet row alongside dry,
and say when a rain bucket newly crosses the 3-session threshold (its
predictions switch from dry-inherited to fitted).

The first holdout scores what the calculator would have told the driver
(bucket ⟨g²⟩ at the session's pace, N × lap time, typed-in start temperature);
the `--inputs oracle` run scores the thermal model with the lap's real g² and
clock. Quote the calculator numbers as the headline and the oracle numbers as
the ceiling; a growing gap between them means the inputs (pace curve,
typical lap time) are drifting, not the physics.

Record for the commit message: per-car hot-temp MAE from the 5-fold CV, the
notes-validation MAE in bar, and any bucket that moved from prior to fitted
(or back). Compare against the previous dataset commit message
(`sl log -r 'last(::. & desc("tire dataset:"))' --template '{desc}\n'`). A jump of more
than ~1 °C MAE on a car with lots of data is a red flag — look at which new
sessions dominate the new laps before committing. When the extractor version
changed, also diff the manifest (`sl cat -r . data/tire_dataset/MANIFEST.jsonl`
vs the working copy). `session_id` (`YYYY-MM-DD_HHMMSS_<car>_<track>_aNNNN[-NNNN]`) changes
whenever the car tag or the merge grouping changes, so compare by **file
group** with the committed revision:

```bash
cd "$repo" && just tire-manifest-diff  # vs the current commit
cd "$repo" &&
    base=$(sl log -r 'last(::. & desc("tire dataset:"))' --template '{node}') &&
    test -n "$base" && just tire-manifest-diff --base "$base"
```

Resolve the revset with Sapling first so the recipe receives a commit hash.
The diff prints added / removed / regrouped file groups and status / `n_laps`
changes inside identical groups. Explain every change for cars that got no new data — a
systematic shift there is an extractor/loader change, not new data, and belongs
in the commit message. Expect single-file groups to lose one lap and multi-file
groups one per file after the lap-typing harmonization; a group of one-lap
fragments can lose everything (four such 2025 groups exist).

## 6. Keep the calculator ports in sync

```bash
cd "$repo" && uv run scripts/regen_tire_predict_fixture.py
cd "$repo" && just tire-web-test 2>&1 | tail -5
cd "$repo" && uv run pytest tests/tire_etl tests/tire_model -q --no-cov 2>&1 | tail -3
cd "$repo" && just lint && just typecheck
```

`just lint` (black) and `just typecheck` (mypy) must pass; if you edited anything
under `src/` in step 2 or step 5, run `just format` first.

The fixture pins the C# and JS predictors to the Python model; it must be
regenerated every time `tire_model.json` changes. Parity tests compare against
the fixture and must pass unchanged. A few web/.NET tests assert *model facts*
(which compound runs cooler, whether a car's wet bucket is fitted or falls
back); when one of those fails, verify the new fact in
`data/tire_dataset/tire_model.json`, relax the assertion only to the invariant
that still holds, and call the behavior change out explicitly in the commit
message — it is a model change the reviewer must see, not a test bug.
If `dotnet` is available, also run
`cd "$repo/tire_pressure_calculator" && dotnet test Tests 2>&1 | tail -5`;
if it is not installed or takes more than a few minutes, skip it and say so.

## 7. Review the diff and commit

```bash
cd "$repo" && sl status && sl diff data/tire_dataset/MANIFEST.jsonl | grep '^[+-]{' | head -40
```

Expected changes: new `MANIFEST.jsonl` lines, new/updated monthly `sessions/` and
`laps/` partitions, new `timeseries/YYYY-MM/<id>.parquet` files, weather parquet
for touched (track, year), `data/lapsim/exports/` and `data/lapsim/cars/`,
`tire_model.json`, `warmup_table.parquet`, the parity fixture, and possibly
`session_notes/*.json`. Track files also change when this refresh updates B2.
Changes under `src/` come from step 2 and calculator test edits come from
step 6. Keep them in the same commit and describe them.

Count what you are adding with a query, not by hand (sessions, laps and
files per car and track — these are the commit message's first line):

```bash
cd "$repo" && just tire-query "SELECT car, track_canonical, count(*) sessions, sum(n_laps) laps, sum(len(xrk_paths)) files FROM sessions WHERE date >= '<first new date>' GROUP BY ALL ORDER BY 1, 2"
```

Calculator test files relaxed in step 6 belong in this commit too (they are
data-dependent assertions, not code); say so in the message.

New timeseries files are untracked and dropped weather caches show as missing
(`!`): `sl addremove data/tire_dataset data/lapsim` records these and any
added or removed lap-simulation files. Then commit on the current
draft (no version bump — versions are bumped only at release time):

```bash
cd "$repo" && sl addremove data/tire_dataset data/lapsim && sl commit -m "$(cat <<'EOF'
tire dataset: extend through YYYY-MM-DD

<N> new sessions (<car> <track> ...), <merged-file notes>, <notes/weather notes>.
<Variant reconciliation: which sessions were coerced / re-split and why.>
<Model effect: bucket lap counts, tau/K movements, 5-fold CV MAE per car, notes
validation MAE.> Parity fixture regenerated.
EOF
)"
```

Do not push or open a PR unless asked. Finish with a summary that stands alone:
sessions added (dates, cars, tracks), reconciliation rows and what they meant,
model metrics before/after, anything skipped or unresolved.
