# Tire dataset

The checked-in dataset preserves the logger samples. Read
[the tire model](../../docs/tire_model.md) §1 for cleaning and validation.
Change training rules at load time and retrain. Change shared
interpretations in query loaders. Bump extractor version and re-extract
if the extractor output changes. Bump `schema_version.txt` for parquet
schema changes. Loaders require `tire_etl.schema` 9.

## Recordings and sessions

Review `sl diff data/tire_dataset/MANIFEST.jsonl` for additions and
replacements. File size and mtime trigger re-extraction. The session ID
keys every table and names the series, for example
`2026-10-24_122053_KK-F_tsukuba_a0370-0372` for a merged recording.
Car or grouping changes can change the ID. A rewrite alone keeps it.

`sessions/YYYY-MM.parquet` records metadata and flags. GPS gates resolve
`layout_id`, with median GPS `lap_length_m` distinguishing shared gates.
`track_canonical` pools variants. Inspect `track_resolution`,
`lap_source`, `beacon_gate`, `n_laps_logger`, `venue_meta` and
`track_declared_canonical` in reconciliation. `comment` holds the
RaceStudio Long Comment.

- `timebases` and `n_timebases` summarize sample clocks. `accel_source`,
  `gyro_source` and `kin_*` record the IMU and GPS checks against
  position and speed. Inspect `kin_ref_lap`, `kin_imu_ref_lap`,
  `kin_note`, regression metrics and `kin_imu_rot_deg` with
  `just tire-kinematics-audit --recheck`. Test normal axes, swapped,
  then rotation within ±60° with both axes passing. Correct on read.
- Metadata `kinematics.windows` stores one verdict per 20 s. I = live
  IMU, G = `kin_gps_fallback`, D = discard, dash = no GPS sample.
  See `kin_win_imu`, `kin_win_gps`, `kin_win_discard` and
  `kin_win_mismatch`. More than three mismatches disqualify that IMU.
  Mark `discard` true on every raw timebase in discarded windows and
  null elsewhere. Loaded accelerations are NaN in those windows.

## Laps and native series

`laps/YYYY-MM.parquet` holds raw summaries. Lap 0 (`out`) runs to the
first crossing. `outlap_from_pit` distinguishes a true pit exit from a
mid-track start. Each pit exit starts a new `stint_id`. Keep in-laps.
`moving_s` counts above 5 km/h while lap and on-track times can include
waiting. TPMS starts are first finite samples, possibly stale. Their
`*_first_valid_s` is lap-relative. Dynamics use validated windows.
`lat_g_peak`, `long_g_peak_brake` and `heat_proxy*` are NaN with a
discarded window. Use `just tire-clean-laps` for rebuilt TPMS summaries,
`tire_usable` and `exclude_reason`.

`timeseries/YYYY-MM/{session_id}.parquet` has one row per raw sample
and row group per timebase. Channels are null outside their timebase.
Keep `family`, `timebase`, `sample_idx`, `t_session_s`, `lap_num`,
`stint_id` and `t_lap_s`. Metadata lists channels, rates and gaps
over 1 s. Store exact float widths including float64 coordinates.
Read the samples through `Telemetry` in `motorsports_data_notebook.telemetry`.
[The telemetry archive](../telemetry/README.md) holds the rest of the native
samples, current lap and stint intervals, verdicts and channel catalog.

`Telemetry().using(RAW).samples(["speed_ms"])` reads every stored speed
reading. `Telemetry().in_laps(samples)` attaches current lap membership.
For corrected dynamics and sensor values use the default reader. Use
`tel.frame(channels, laps, hz=20)` to align channels onto one clock.

`just tire-query` exposes DuckDB views for `recordings`, `laps`, `verdicts`,
`catalog` and the legacy measured aggregates `sessions` and `lap_summaries`.
The catalog's `channel` is the logger's name and `key` is the profile key.
Supply published channel names in `--channels` to query `samples` and `lap_samples`.
Both views have `session_id`, `channel`, `t_ms`, `value` and `fix`. `lap_samples`
also has current lap and stint labels and lap time. The default reader applies
corrections. Motion channels use the selected motion sensor's clock and
rejected readings can be NaN.
Use `isfinite(value)` in aggregations to exclude non-finite readings.
Use `--raw` for logged values on their native clocks. `--session SESSION_ID`
restricts the reader before loading the samples (repeat for multiple sessions).
A SQL `WHERE` clause filters the samples after the reader has loaded them.

~~~sh
just tire-query "SELECT session_id, channel, n FROM catalog WHERE key = 'gps_speed'"
just tire-query "SELECT session_id, lap_num, avg(value) FROM lap_samples WHERE isfinite(value) GROUP BY ALL" --channels speed_ms
~~~

For KK-F control scale, held values and faulty wheel speed and steering see
§1.0f. See [storage details](https://github.com/m3rlin45/motorsports_data_notebook/blob/80a0027ffeb03bcaf8d30a15bedb6d76d616d465/data/tire_dataset/README.md#L93-L139).

## Corrections and enrichment

- Apply `session_overrides.yaml` by date and file stem before grouping.
  Record corrected car and reason. Preserve `car_declared`. Review
  `WHERE car != car_declared`. A change triggers affected recordings
  on the next `just tire-etl`. Check channels on the shared SW4.
- Only the owner's `condition_overrides.yaml` supersedes computed
  dry/wet labels. Include canonical track, date, condition and evidence.
  Retrain without extracting. Apply to fits, folds and lap simulation.
- `just tire-notes` parses each track day's notes and comments once
  with `claude -p`. Cache by prompt, model and input hash in
  `session_notes/YYYY-MM-DD.json`. Rebuild `notes_matches.parquet`
  with session data, source, note index and match confidence.
- `tire_compounds.yaml` holds exceptions, wheel sets and per-raw-car
  condition seeds. `hot_pressure_targets.yaml` supplies bar targets
  by car and compound for calculator prefills. Review confirmed broken
  sensors in `sensor_blacklist.yaml`.

## Weather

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

## Updating

See `/tire-model-update` for the full workflow. After changing the
dataset follow [calculator evaluation](../../docs/calculator_evaluation.md)
for holdouts and export order. Review changes before committing.

~~~sh
just tire-refresh
just tire-track-audit
just tire-kinematics-audit
just tire-lapsim export-entries
just tire-build-warmup-table
uv run scripts/regen_tire_predict_fixture.py
just tire-web-test
sl status
~~~

Without new inputs the refresh should leave no diff except
`extracted_at` on re-extracted sessions.
