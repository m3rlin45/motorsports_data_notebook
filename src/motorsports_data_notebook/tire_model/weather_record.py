"""Use matching AMeDAS values per quantity and keep archive-only hours and fields. Precipitation sums
all six 10-minute rows in the preceding hour. Convert wind to km/h and adjust temperature to
circuit altitude.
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
    """Replace each archive quantity where the station has a value for that hour. Preserve the
    archive's rows, columns, order and dtypes.
    """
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
    ``weather_hourly/<track>/*.parquet`` and its station's cache), one frame with
    ``track_canonical`` first and the archive's columns after it.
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
