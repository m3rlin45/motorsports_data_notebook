# Tire dataset

Derived telemetry + enrichment artifacts for tire warmup/pressure modeling.
All files here are **produced by the `tire_etl` pipeline** and checked in so
deltas show up in PR diffs.

## Layout

- `MANIFEST.jsonl` — line-per-session ledger. Canonical diff summary: git diff
  this file to see which sessions were added/changed in a commit.
- `schema_version.txt` — single integer bumped when the parquet schema changes.
- `sessions/YYYY-MM.parquet` — one row per extracted session (metadata + flags).
  `track_canonical` is resolved from the GPS trace against the circuit registry in
  `tire_etl/layouts.py`, not from the filename: the dash's track *variant* can be
  wrong ("Suzuka West" while lapping the full circuit, "Motegi East" on the full
  course) or absent ("Generic testing", "Race"). The reconciliation is recorded in
  `track_resolution` (`declared` / `gps` / `gps_override`), `layout_id`,
  `lap_source` (`logger` / `gps_resplit` when laps were rebuilt at the correct
  start/finish / `logger_unverified`), `beacon_gate`, `n_laps_logger`,
  `venue_meta`, `track_declared_canonical`, and (schema v5) `lap_length_m`, the
  median GPS path length per lap at the resolved start/finish: layouts that
  share every gate (Fuji GP vs Short) are separated by it, not by the dash
  variant name. Review with `just tire-track-audit`.
  (`n_tire_usable_laps` was dropped in schema v4; usability is a training-time
  decision.) `comment` (schema v6, extractor 0.13.0) is the RaceStudio
  "Long Comment" the driver typed for the file(s) — tire fitted, setup, race
  result; the per-day notes parse below reads it. Schema v7 (extractor
  0.14.0) adds `timebases` / `n_timebases` (the raw timebases the file
  carries, `name:rate:n`) and the **sensor verdict**: `accel_source`
  (`imu` / `imu_swapped` — the IMU's two horizontal channels exchanged in
  the file, read back exchanged by the loader / `imu_rotated` / `gps_channel` /
  `gps_position`) and `gyro_source` (`imu` /
  `gps_position`) with every regression number behind them
  (`kin_{imu,gps}_{lat,long,yaw}_{slope,corr,offset,coverage,std,cross,ok}`,
  `kin_ref_lap`, `kin_note`): the IMU is checked against GPS position + speed
  on the fastest full lap and the loaders use the chosen series
  (`tire_etl/kinematics.py`; review with `just tire-kinematics-audit`).
  Extractor 0.24.0 tests for a rotated mount after the raw and exchanged
  channels fail. A twisted axis or a slope failure with cross-correlation
  of at least 0.45 triggers a signed yaw fit to the centered horizontal
  accelerations on the IMU reference lap. A correction within ±60° that
  passes both axis checks is recorded as `kin_imu_rot_deg`, with the
  regression numbers in `kin_imu_rot_{lat,long}_{slope,corr,offset,coverage,std,cross,ok}`
  and in the file's kinematics metadata. `load_kinematics` rotates the
  logged accelerations at their native rate in each IMU window. Review
  proposed verdicts and angles outside the limit with
  `just tire-kinematics-audit --recheck`.
  Since extractor 0.21.0 every 20 s window of the run also has its own
  source, stored in the timeseries file's metadata (`kinematics.windows`,
  one code per window: `I` imu, `G` the GPS fallback named by
  `kin_gps_fallback`, `D` discard, `-` no GPS sample) and counted on the
  session row (`kin_win_imu`, `kin_win_gps`, `kin_win_discard`): the IMU
  where the session's IMU is sound and has live samples, the GPS where it
  has none or is frozen, nothing where the GPS has a spike over 3 g and no
  IMU is behind it. `kin_win_mismatch` counts the windows where a live IMU
  does not follow the GPS reference (more than three and the IMU is not
  trusted for the session); `kin_imu_ref_lap` is the lap the IMU was scored
  on when its stream had stopped before the fastest lap. `load_kinematics`
  hands out each window from its source, with NaN accelerations and
  `lat_source = "discard"` in a discarded one. Since extractor 0.22.0 the
  mark is also a column of the timeseries file: `discard`, a sparse boolean
  key column that is true on every row (of any timebase) whose session time
  falls in a discarded window and null everywhere else. The samples of a
  discarded window are stored like any other; `just tire-query "SELECT
  session_id, lap_num, count(*) FROM gps WHERE discard GROUP BY ALL"` lists
  them.
- `laps/YYYY-MM.parquet` — one row per lap (summary stats derived from
  timeseries), including the **out-lap** (`lap_type = "out"`, `lap_num = 0`:
  pit exit, or recording start, to the first start/finish crossing) and any
  in-lap (`lap_type = "in"`). Schema v4 (extractor 0.11.0): the table is
  **raw** — no TPMS masking, no usability flags. `lap_type`, `outlap_from_pit`
  (the out-lap began below pit-lane speed, i.e. from standstill — mid-track
  file starts are not pit exits), `moving_s` (rolling time above 5 km/h; an
  out-lap's `lap_time_s` and `on_track_s` include the grid / pit-lane wait),
  `speed_kmh_first`, and per-corner TPMS / surface summaries straight from the
  timeseries (`tpms_*_start` is the first finite sample of the lap, stale or
  not; `tpms_*_{corner}_first_valid_s` its lap-relative time). A new
  `stint_id` starts at every from-pit out-lap, not only after a ≥ 10 min gap.
  Cleaning happens when the model loads the data
  (`src/motorsports_data_notebook/tire_model/cleaning.py`): the stale-TPMS
  prefix is masked, the TPMS summaries are rebuilt from the masked streams
  (so an out-lap's start is the pit-exit reading the driver actually set),
  and `tire_usable` / `exclude_reason` are assigned. From schema v7 the
  dynamics columns (`lat_g_peak`, `long_g_peak_brake`, `heat_proxy*`) are
  computed from the session's **validated** accelerations (the sensor the
  verdict chose, at its native rate; since extractor 0.21.0 window by
  window, and NaN on a lap that holds a discarded window — an integral with
  a hole in it is not a lap's heat), and `speed_kmh_max` / the per-corner
  summaries from each channel's own samples. `just tire-clean-laps` writes that cleaned
  table to a parquet file for queries. Before v4 (schemas 1–3) the extractor
  masked and filtered, so the committed columns depended on the cleaning
  rules and any rule change meant a full re-extract.
- `timeseries/YYYY-MM/{session_id}.parquet` — per-sample telemetry for one session,
  the source of truth; the per-lap aggregates are rebuildable from it. The
  `session_id` (schema v9, extractor 0.16.0) is readable and sorts
  chronologically: `2026-10-24_122053_KK-F_tsukuba_a0370-0372` — the date,
  the logger's wall-clock start, the car, the canonical track and the run
  number(s) of the file(s) (`a0370-0372` is a three-file merged session). It
  keys every table and names the file; it changes when the session's
  identity changes (car tag, file grouping), not when a file is rewritten —
  the manifest's mtime / size check decides re-extraction, which replaces
  the rows under the same id. Schema v7
  stores every selected channel **verbatim at its native rate**: one row per raw
  sample, one row group per raw *timebase* (channels the logger sampled on one
  timecode array — `gps` 25 Hz with `gps_lat`/`gps_lon` (float64),
  `gps_alt_m`, `speed_ms` and the logger's `gps_lat_g`/`gps_long_g`/
  `gps_yaw_rate_dps`; `accel` 50 Hz — the KK-SII dash since 2026-03 logs it as pairs 2 ms
  apart on 50 Hz frames, 100 Hz in bursts — `lat_g`/`long_g`/`vert_g`; `gyro` `yaw_rate_dps`/`pitch_rate_dps`/`roll_rate_dps`; `tpms/<corner>`
  1.25 Hz; `surface/<corner>_ch1-4` and `_ch5-8` 10 Hz; `controls/...` with
  `throttle_pct`, `throttle_deg` (the ECU's throttle angle, the KK-F's only
  throttle signal before 2026-08-23), `brake_bar` and `steer_deg`; and, since
  extractor 0.23.0, `drivetrain/...` with `engine_rpm`, `gear` and
  `wheel_speed_{fl,fr,rl,rr}_kmh` for the cars that log them), named
  by the `timebase` and `family` columns; every channel column is null outside
  its timebase, and `t_session_s`, `lap_num`, `stint_id`, `sample_idx`,
  `t_lap_s` are per row. Each channel is stored at the narrowest float
  width that holds its samples exactly (schema v8, extractor 0.15.0):
  float16 where the AIM file logged float16 — the IMU, the gyro, the CAN
  brake / steer / throttle (libxrk widens them to float32, libxrk #115) —
  float32 for the analog inputs, the IR zones and the TPMS pressures,
  float64 for latitude / longitude; the parquet floats are byte-stream-split
  under zstd 9 (float16 PLAIN, DuckDB's limit) and read back as `FLOAT` in
  `just tire-query`. Nothing is resampled or aligned in the extractor —
  merging onto one clock happens at query time (`dataset.load_group`,
  `dataset.channel_series`, `kinematics.load_kinematics`, which puts speed and
  the verdict's lateral/longitudinal/yaw series on the chosen sensor's clock).
  The file's schema metadata carries the per-timebase summary (rows, rate
  over the covered time with dropouts over 1 s reported as `gap_s` /
  `n_gaps`, channels) and the sensor verdict. `just tire-query` exposes one DuckDB view per family (`gps`,
  `accel`, `gyro`, `tpms`, `surface`, `controls`, `drivetrain`) next to `timeseries`.
  The control and drivetrain channels are as logged, like every other: the
  KK-F's brake pressure and throttle percentage are recorded on change with a
  2 s heartbeat (hold the last value between samples), its brake pressure on
  the two 2026-05/07 data loggers is the ECU count (1.6 × the SW4's bar
  figure for the same count, with a few `-inf` samples per file), and its
  wheel-speed and steering channels are faulty for long stretches
  (`docs/tire_model.md` §1.0f).
  The loaders read this schema only (the file's `tire_etl.schema` metadata
  must say 9); a file from an earlier extractor is refused, not reinterpreted.
- `session_overrides.yaml` — human-curated corrections to the car a recording
  names. The KK-SII, the KK-F and the KK-F-V2 share one SW4 steering wheel,
  and the vehicle name on it has been left on the previous car: the file then
  says the wrong car in its name and metadata. One entry per file (`date`,
  `file` without extension, `car`, `reason`); the extractor
  (`tire_etl/overrides.py`) applies it before grouping, so the session id,
  the vehicle profile and `sessions.car` follow the corrected car and
  `sessions.car_declared` keeps what the file says
  (`WHERE car != car_declared` lists the corrected sessions). Editing the file
  re-extracts the affected recordings on the next `just tire-etl`. The file's
  header says how to recognise a mislabelled recording (its channel set is the
  other car's).
- `condition_overrides.yaml` — human-curated, the owner's word on a track
  day's condition (dry or wet: the model has two track states since
  2026-12-12) over the label the surface water balance over the circuit's
  hourly weather record gives (`tire_model/wetness.py` over
  `tire_model/weather_record.py`: AMeDAS where the station has the hour, the
  archive elsewhere; wet when the run's film reaches 0.98 mm, else dry; why in
  `docs/track_moisture.md`; #395, #448). One entry per
  track day (`track` as `sessions.track_canonical`, `date`, `condition`,
  `evidence`); it is read at training time, by the fit, the holdout and the lap
  simulation alike, never by the extractor, so editing it needs a retrain and
  no re-extract.
- `session_notes/YYYY-MM-DD.json` — one `claude -p` (Sonnet) call per track day
  over the day's run-notes `.txt` file(s) from the OneDrive notes folder and
  every logged session's `comment`; the model matches notes blocks to sessions
  and returns per-session cold pressures, tire compound, track condition, setup
  changes and incidents. Cached by prompt/model/input hash (`just tire-notes`
  re-parses only days whose inputs changed). `notes_matches.parquet` is rebuilt
  from these caches every run: one row per session the inputs said anything
  about (`source_file` / `note_session_index` / `match_confidence` when a notes
  block matched; the session's `comment` is carried along).
- `tire_compounds.yaml` — compound exceptions for sessions the notes / comment
  parse cannot label (plus the wheel-set map and the FJ cars' weather seeds, per raw car).
- `hot_pressure_targets.yaml` — team target hot pressure per (car, compound),
  bar; the calculators prefill each corner's target from it, copied into
  `tire_model.json` (`target_hot_pressure_by_car_compound`) by the model build.
- `weather_hourly/{track}/{YYYY}.parquet` — Open-Meteo Historical Weather Archive
  cache (temp, humidity, wind in km/h, precip, cloud cover, surface pressure)
  keyed by track+year (`tire_etl/weather.py`, `just tire-weather`). One row
  per UTC hour, `ts_utc` the hour's stamp (precipitation is the preceding
  hour's sum); `{YYYY}` is the UTC day's year. It holds, whole (24 rows, no
  null), the UTC days D − 3 … D of every track day D: the JST track day and
  the two JST days before it, the history the water balance needs, as in
  `weather_amedas_10min/`. Between track days it has holes (weeks, months);
  the balance restarts from a dry track after each (`tire_model/wetness.py`).
  Complete days are never fetched again; a cached hour is never changed
  except to fill a null. The model never reads it bare: it reads the circuit's
  hourly record built from it and `weather_amedas_10min/`
  (`tire_model/weather_record.load_weather_record`).
- `weather_amedas_10min/{amedas_no}/{YYYY}.parquet` — JMA AMeDAS 10-minute
  observations at the station nearest each circuit (`tire_etl/amedas.py`,
  `just tire-amedas`), for every track day and the two days before it. Keyed
  by station, not track: tsukuba_2000 → 下妻 Shimotsuma 40281 (20 m),
  sodegaura → 牛久 Ushiku 45291 (30 m), fuji → 御殿場 Gotemba 50136 (472 m),
  suzuka → 亀山 Kameyama 53091 (70 m), motegi → 常陸大宮 Hitachi-Omiya 40091
  (95 m); minami and marutai have no station. The registry in `amedas.py`
  also holds each circuit's approximate altitude above sea level.
  `{YYYY}` is the year of the JST day, so a day's 144 rows are in one file.
  One row per 10-minute interval: `ts_utc` (`%Y-%m-%dT%H:%M`, UTC, the END of
  the interval; the page's 00:10 JST is 15:10 UTC the day before, its 24:00
  is 15:00 UTC), then float32 `temperature_c`, `relative_humidity_pct`,
  `precipitation_mm` (sum over the interval), `wind_speed_ms` (10-minute
  mean), `wind_direction_deg` (16 points, the direction it blows from; 360
  is north, 0 is calm), `gust_speed_ms`, `gust_direction_deg`,
  `sunshine_min`, and `pressure_station_hpa` / `pressure_sea_hpa` (staffed
  stations only; null at these five). The values are as published on the
  10-minute pages (`etrn/view/10min_a1.php`, `10min_s1.php`): no
  interpolation, resampling or altitude correction (the consumer's, at
  training time; `amedas.temperature_at_altitude` is the lapse-rate step).
  JMA's quality marks: a value marked `)` (quasi-normal) or `]` (insufficient
  data) is kept, `×`, `///` (missing) and `#` (doubtful) are null, `--` in a
  precipitation cell is 0.0; sunshine is null at night. Hitachi-Omiya's
  humidity is missing on every 2025 day cached; Gotemba's sunshine is missing
  on 2025-10-12. A day with 144 rows is never fetched again; today's JST
  date is never fetched.
  Consumers read it with `amedas.load_track_observations(root, track)`.
  What reads it: the pressure model's `t_air_c` where it covers a session
  (`tire_model/warmup_table._attach_weather`; `docs/tire_model.md` §2.0), and
  the circuit's hourly weather record (`tire_model/weather_record.py`, §2.9),
  which puts the station's hourly rain (six rows), temperature (at the
  circuit's altitude), humidity and wind in place of the archive's wherever
  the cache has the hour. The record feeds the water balance and the
  condition label (the fit and `lapsim/geometry.session_conditions`) and
  the lap simulation's air (`lapsim/car.air_state`).
  出典：気象庁ホームページ (https://www.data.jma.go.jp/stats/etrn/).

## Updating (delta workflow)

The `/tire-model-update` skill (`.claude/skills/tire-model-update/SKILL.md`) walks
the full refresh — extract, track audit, notes, weather, retrain, validate, parity
fixture, commit. The core is:

```bash
just tire-refresh              # runs extract + notes + weather + AMeDAS
just tire-track-audit          # sessions whose track/laps were reconciled from GPS
just tire-build-warmup-table   # retrain
uv run scripts/regen_tire_predict_fixture.py
just tire-web-test             # check Python/web prediction parity
sl status                      # inspect diff
sl commit -m "tire dataset: extend through YYYY-MM-DD"
```

Idempotent: running `tire-refresh` with no new input files produces zero diff
(except `extracted_at` in `MANIFEST.jsonl` for re-extracted sessions).
