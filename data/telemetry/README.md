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
