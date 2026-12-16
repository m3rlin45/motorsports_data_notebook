"""The circuit's hourly weather record: the AMeDAS station where it measures, the archive elsewhere.

The model reads the weather of a circuit as one hourly record per track,
in the shape of the Open-Meteo archive the ETL caches
(``weather_hourly/<track>/<year>.parquet``: ``ts_utc`` hour stamps and the
same columns in the same units). Where the track's AMeDAS station
(:mod:`..tire_etl.amedas`) has the hour in its 10-minute cache, the record
holds the station's measurement; every other hour, every quantity the
station does not give for that hour, and every quantity no station
measures (``cloud_cover``, ``surface_pressure``, ``wind_direction_10m``)
are the archive's (#448).

Per archive hour ``ts`` of a track with a station, each quantity is
replaced on its own, and only where the station gives it:

- ``precipitation``: the sum of the six 10-minute rows stamped in
  ``(ts − 1 h, ts]`` (the archive's preceding-hour sum), only where all six
  rows are present and none is null;
- ``temperature_2m``: the row stamped ``ts``, carried from the station's
  altitude to the circuit's (:func:`..tire_etl.amedas.temperature_at_altitude`);
- ``relative_humidity_2m``: the row stamped ``ts``, as measured;
- ``wind_speed_10m``: the row stamped ``ts`` (the 10-minute mean ending at
  ``ts``), m/s converted to the archive's km/h (Open-Meteo's default unit;
  the ETL's request asks for no other).

The record's hours are the archive's: a station hour the archive does not
hold is not added, since its cloud cover and pressure would be missing. Both
caches hold every track day and the two JST days before it, so the record
has the history the water balance needs before every session.
A track without a station, or without rows in the cache, keeps the archive
unchanged.

:func:`load_weather_record` is the one way the model reads the hourly
weather: :func:`.warmup_table._load_weather` (the water balance, the
condition label and the start-hour weather of every lap) and
:func:`.lapsim.car.air_state` both read it.
"""

from __future__ import annotations

import logging
from collections.abc import Mapping
from pathlib import Path

import numpy as np
import pandas as pd
import pyarrow.parquet as pq

from ..tire_etl import amedas as _amedas
from ..tire_etl.paths import weather_dir

logger = logging.getLogger(__name__)

#: The archive's columns, as ``weather_hourly/`` holds them.
RECORD_COLUMNS = (
    "ts_utc",
    "temperature_2m",
    "relative_humidity_2m",
    "surface_pressure",
    "wind_speed_10m",
    "wind_direction_10m",
    "precipitation",
    "cloud_cover",
)
#: The record's quantities the station replaces, in the order it reports them.
STATION_QUANTITIES = (
    "precipitation",
    "temperature_2m",
    "relative_humidity_2m",
    "wind_speed_10m",
)
KMH_PER_MS = 3.6
_TS_FORMAT = "%Y-%m-%dT%H:%M"
_STEP = pd.Timedelta(minutes=10)
_ROWS_PER_HOUR = 6


def station_hours(archive: pd.DataFrame, obs: _amedas.TrackObservations) -> dict[str, np.ndarray]:
    """Per quantity of :data:`STATION_QUANTITIES`, the station's value for
    each row of ``archive`` in the record's unit, NaN where the station
    does not give it (see the module docstring)."""
    n = len(archive)
    if n == 0 or obs.table.num_rows == 0:
        return {q: np.full(n, np.nan) for q in STATION_QUANTITIES}
    ts = pd.DatetimeIndex(pd.to_datetime(archive["ts_utc"], format=_TS_FORMAT, utc=True))
    st = obs.table.to_pandas()
    st.index = pd.DatetimeIndex(pd.to_datetime(st["ts_utc"], format=_TS_FORMAT, utc=True))
    st = st[~st.index.duplicated(keep="first")]

    def at(column: str, offset: pd.Timedelta = pd.Timedelta(0)) -> np.ndarray:
        values: np.ndarray = st[column].reindex(ts - offset).to_numpy(dtype=float)
        return values

    rain = np.stack([at("precipitation_mm", k * _STEP) for k in range(_ROWS_PER_HOUR)])
    complete = np.isfinite(rain).all(axis=0)
    return {
        "precipitation": np.where(complete, rain.sum(axis=0), np.nan),
        "temperature_2m": _amedas.temperature_at_altitude(
            at("temperature_c"), obs.station_altitude_m, obs.circuit_altitude_m
        ),
        "relative_humidity_2m": at("relative_humidity_pct"),
        "wind_speed_10m": at("wind_speed_ms") * KMH_PER_MS,
    }


def merge_track_record(
    archive: pd.DataFrame, obs: _amedas.TrackObservations | None
) -> pd.DataFrame:
    """One track's hourly record: ``archive`` (its ``weather_hourly`` rows)
    with the station's measurement in place of each quantity of
    :data:`STATION_QUANTITIES` the station gives for the hour (see the
    module docstring). Columns, rows, order and dtypes are the archive's;
    with no station (``obs`` None) or no station rows the archive is
    returned as it is."""
    if obs is None or obs.table.num_rows == 0 or archive.empty:
        return archive
    return _replaced(archive, station_hours(archive, obs))


def _replaced(archive: pd.DataFrame, station: Mapping[str, np.ndarray]) -> pd.DataFrame:
    """``archive`` with ``station``'s finite values in place of its own."""
    out = archive.copy()
    for col, value in station.items():
        hit = np.isfinite(value)
        if col not in out.columns:
            out[col] = np.full(len(out), np.nan, dtype=np.float32)
        old = out[col]
        out[col] = pd.Series(
            np.where(hit, value, old.to_numpy(dtype=float)), index=out.index
        ).astype(old.dtype)
    return out


def load_weather_record(
    root: Path, amedas: Mapping[str, _amedas.TrackObservations] | None = None
) -> pd.DataFrame:
    """Every track's hourly record (:func:`merge_track_record` of its
    ``weather_hourly/<track>/*.parquet`` and its station's cache), one frame
    with ``track_canonical`` first and the archive's columns after it.

    ``amedas`` is the stations' series by track (as
    :func:`.warmup_table._load_amedas` gives them); None reads them from
    the same ``root``. Empty, with :data:`RECORD_COLUMNS`, when there is no
    archive.
    """
    root = Path(root)
    wx_root = weather_dir(root)
    empty = pd.DataFrame(columns=["track_canonical", *RECORD_COLUMNS])
    if not wx_root.is_dir():
        return empty
    frames: list[pd.DataFrame] = []
    counts = dict.fromkeys(STATION_QUANTITIES, 0)
    n_station = 0
    for track_dir in sorted(wx_root.iterdir()):
        if not track_dir.is_dir():
            continue
        files = sorted(track_dir.glob("*.parquet"))
        if not files:
            continue
        archive = pd.concat([pq.read_table(f).to_pandas() for f in files], ignore_index=True)
        track = track_dir.name
        if amedas is not None:
            obs = amedas.get(track)
        else:
            obs = _amedas.load_track_observations(root, track)
        record = archive
        if obs is not None and obs.table.num_rows and len(archive):
            station = station_hours(archive, obs)
            n_station += len(archive)
            for col, value in station.items():
                counts[col] += int(np.isfinite(value).sum())
            record = _replaced(archive, station)
        record.insert(0, "track_canonical", track)
        frames.append(record)
    if not frames:
        return empty
    if n_station:
        logger.info(
            "weather record: hours from AMeDAS of %d at tracks with a station: %s",
            n_station,
            ", ".join(f"{q} {counts[q]}" for q in STATION_QUANTITIES),
        )
    return pd.concat(frames, ignore_index=True)


__all__ = [
    "KMH_PER_MS",
    "RECORD_COLUMNS",
    "STATION_QUANTITIES",
    "load_weather_record",
    "merge_track_record",
    "station_hours",
]
