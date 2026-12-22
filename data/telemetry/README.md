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

Use `--aim-root` or the `AIM_ROOT` environment variable to select another
original-log directory. The command defaults to the dev container's
`/data/aim_data` mirror when available and the regular AIM data directory
otherwise.

## Reading a selection

Use the simulation hold policy for the controls. This returns an Arrow table
on a 20 Hz clock for each full KK-SII lap at Tsukuba 2000.

~~~python
from motorsports_data_notebook.telemetry import RAW, SIM, Telemetry, hash_fold

tel = Telemetry.open()
rec = tel.recordings.to_pandas()
ids = rec.query("car == 'KK-SII' and layout_id == 'tsukuba_2000'").session_id
car = tel.only(ids)
laps = car.laps.to_pandas().query("lap_type == 'full'")
channels = [
    "speed_ms", "brake_bar", "rear_brake_bar", "throttle_pct",
    "steer_deg", "engine_rpm", "long_g",
]
frame = car.using(SIM).frame(channels, laps, hz=20)
~~~

For native readings, use `car.samples(channels)` with the default corrections
or `car.using(RAW).samples(channels)` for the stored values. Each row carries
its session, channel, session time in milliseconds, value and last fix.
`car.in_laps(samples)` keeps readings inside current lap intervals and adds
lap, stint and time from the lap start. RAW refuses resampling.

Split on recording dates before fitting anything that learns across sessions.
Pass the restricted reader to the fit and include its fingerprint in cache keys.

~~~python
fold = hash_fold(rec.date, k=10, seed=0)
train = tel.only(rec.loc[fold != 3, "session_id"])
key = train.fingerprint()
~~~

`Settings(threads=..., memory_mb=..., temp_dir=...)` configures a reader.
The memory budget limits concurrent sessions based on a 128 MB working
estimate per session. The returned Arrow table must fit in memory.
