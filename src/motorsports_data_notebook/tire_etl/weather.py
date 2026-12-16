"""Open-Meteo Historical Weather Archive client with per-(track, year) cache.

Free API, no key required:
  https://archive-api.open-meteo.com/v1/archive

The cache is ``weather_hourly/<track>/<YYYY>.parquet``: one row per UTC hour
(``ts_utc``, ``%Y-%m-%dT%H:%M``, the hour's stamp; precipitation is the
preceding hour's sum), grouped by UTC day, ``YYYY`` the UTC day's year. For
every track day (a JST date, as ``sessions.date``) it holds the UTC days that
cover that JST day and the :data:`DAYS_BEFORE` JST days before it
(:func:`utc_days_for`): the surface water balance needs that history
(``tire_model/wetness.py``, ``LEAD_IN_HOURS``). A UTC day is complete with 24
hourly rows and no null value; complete days are never fetched again, the rest
are fetched one request per contiguous run of days. Rows already cached are kept as they are
(an archive that revises a recent day is logged, not followed), except a row
with a null value, which a fetched row with that value replaces.
"""

from __future__ import annotations

import logging
import time
from collections.abc import Iterable
from dataclasses import dataclass
from datetime import date as _date
from datetime import timedelta
from pathlib import Path

import httpx
import pandas as pd
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from .paths import default_dataset_root, weather_dir
from .tracks import get_track, known_canonicals

logger = logging.getLogger(__name__)

_API_URL = "https://archive-api.open-meteo.com/v1/archive"
_HOURLY_VARS = [
    "temperature_2m",
    "relative_humidity_2m",
    "surface_pressure",
    "wind_speed_10m",
    "wind_direction_10m",
    "precipitation",
    "cloud_cover",
]


@dataclass(frozen=True)
class WeatherRange:
    track_canonical: str
    start: _date
    end: _date


def _fetch_open_meteo(lat: float, lon: float, start: _date, end: _date) -> dict:
    params = {
        "latitude": f"{lat:.4f}",
        "longitude": f"{lon:.4f}",
        "start_date": start.isoformat(),
        "end_date": end.isoformat(),
        "hourly": ",".join(_HOURLY_VARS),
        "timezone": "UTC",
    }
    resp = httpx.get(_API_URL, params=params, timeout=60.0)
    resp.raise_for_status()
    payload = resp.json()
    assert isinstance(payload, dict)
    return payload


#: JST days of history the cache holds before every track day: the water
#: balance's lead-in (``tire_model.wetness.LEAD_IN_HOURS``).
DAYS_BEFORE = 2
SCHEMA = pa.schema([("ts_utc", pa.string())] + [(var, pa.float32()) for var in _HOURLY_VARS])
HOURS_PER_DAY = 24
REQUEST_PAUSE_S = 1.0  # between two requests to the archive


def _parse_response_to_table(payload: dict) -> pa.Table:
    hourly = payload.get("hourly", {})
    times = hourly.get("time", [])
    cols = {"ts_utc": pa.array(times, type=pa.string())}
    for var in _HOURLY_VARS:
        cols[var] = pa.array(hourly.get(var, [None] * len(times)), type=pa.float32())
    return pa.table(cols, schema=SCHEMA)


def utc_days_for(dates: Iterable[_date]) -> set[_date]:
    """The UTC days the cache holds for the track days ``dates`` (JST dates).

    JST day ``D`` runs from 15:00 UTC of ``D − 1`` to 15:00 UTC of ``D``, so
    ``D`` and the :data:`DAYS_BEFORE` JST days before it lie in the
    UTC days ``D − DAYS_BEFORE − 1`` … ``D``.
    """
    return {d - timedelta(days=k) for d in dates for k in range(DAYS_BEFORE + 2)}


def _complete_days(table: pa.Table | None) -> set[str]:
    """``YYYY-MM-DD`` of every UTC day ``table`` holds whole: 24 hours, no null."""
    if table is None or len(table) == 0:
        return set()
    df = table.to_pandas()
    df = df[df[_HOURLY_VARS].notna().all(axis=1)].drop_duplicates("ts_utc")
    hours = df.groupby(df["ts_utc"].str[:10]).size()
    return set(hours.index[hours == HOURS_PER_DAY])


def _runs(days: Iterable[_date]) -> list[tuple[_date, _date]]:
    """``days`` as (first, last) runs of consecutive days, in order."""
    out: list[tuple[_date, _date]] = []
    for d in sorted(set(days)):
        if out and d == out[-1][1] + timedelta(days=1):
            out[-1] = (out[-1][0], d)
        else:
            out.append((d, d))
    return out


def _cache_path(dataset_root: Path, track_canonical: str, year: int) -> Path:
    return weather_dir(dataset_root) / track_canonical / f"{year}.parquet"


def _load_cache(path: Path) -> pa.Table | None:
    if not path.exists():
        return None
    return pq.read_table(path)


@dataclass
class _Merged:
    added: int = 0  # hours the cache did not have
    filled: int = 0  # cached hours with a null the fetch had a value for
    differing: int = 0  # cached hours the fetch gave other values for (kept as cached)
    max_abs_diff: dict[str, float] | None = None


def _merge_and_write(path: Path, existing: pa.Table | None, new: pa.Table) -> _Merged:
    """Write ``existing`` with the hours of ``new`` it lacks, and ``new``'s
    row in place of a cached row with a null that ``new`` has a value for.
    Every other cached row stays as it is; where ``new`` differs from it
    the difference is counted."""
    out = _Merged(max_abs_diff={})
    path.parent.mkdir(parents=True, exist_ok=True)
    fresh = new.cast(SCHEMA).to_pandas().drop_duplicates("ts_utc").set_index("ts_utc")
    if existing is None or len(existing) == 0:
        combined = fresh
        out.added = len(fresh)
    else:
        cached = existing.cast(SCHEMA).to_pandas().drop_duplicates("ts_utc").set_index("ts_utc")
        both = cached.index.intersection(fresh.index)
        old, got = cached.loc[both, _HOURLY_VARS], fresh.loc[both, _HOURLY_VARS]
        fill = (old.isna() & got.notna()).any(axis=1)
        diff = (old.notna() & got.notna() & (old != got)).any(axis=1) & ~fill
        out.filled, out.differing = int(fill.sum()), int(diff.sum())
        if out.differing:
            delta = (got[diff] - old[diff]).abs().max()
            out.max_abs_diff = {v: float(x) for v, x in delta.items() if x > 0}
        cached.loc[fill[fill].index] = fresh.loc[fill[fill].index]
        extra = fresh.loc[fresh.index.difference(cached.index)]
        out.added = len(extra)
        combined = pd.concat([cached, extra]) if len(extra) else cached
    combined = combined.sort_index().reset_index()
    table = pa.Table.from_pandas(combined[SCHEMA.names], schema=SCHEMA, preserve_index=False)
    tmp = path.with_suffix(".parquet.tmp")
    pq.write_table(table, tmp, compression="zstd", compression_level=3)
    tmp.replace(path)
    return out


def fetch_for_track(
    track_canonical: str,
    dates: Iterable[_date],
    *,
    dataset_root: Path | None = None,
    pause_s: float = REQUEST_PAUSE_S,
) -> dict[str, int] | None:
    """Fetch and cache the track's hourly archive for the track days ``dates``
    (JST dates) and the :data:`DAYS_BEFORE` days before each
    (:func:`utc_days_for`); see the module docstring.

    Returns the counts (``days`` wanted, ``cached`` already complete,
    ``requests``, ``failed`` requests, ``added`` / ``filled`` / ``differing``
    hours), or None for an unknown track.
    """
    if dataset_root is None:
        dataset_root = default_dataset_root()
    ti = get_track(track_canonical)
    if ti is None:
        logger.warning("unknown track %s — skipping weather fetch", track_canonical)
        return None
    want = utc_days_for(dates)
    counts = dict(days=len(want), cached=0, requests=0, failed=0, added=0, filled=0)
    counts["differing"] = 0
    if not want:
        return counts
    complete: set[str] = set()
    for year in sorted({d.year for d in want}):
        complete |= _complete_days(_load_cache(_cache_path(dataset_root, track_canonical, year)))
    missing = sorted(d for d in want if d.isoformat() not in complete)
    counts["cached"] = len(want) - len(missing)
    for first, last in _runs(missing):
        if counts["requests"] and pause_s > 0:
            time.sleep(pause_s)
        counts["requests"] += 1
        try:
            payload = _fetch_open_meteo(ti.lat, ti.lon, first, last)
        except httpx.HTTPError as e:
            counts["failed"] += 1
            logger.warning(
                "Open-Meteo fetch failed for %s %s..%s: %s", track_canonical, first, last, e
            )
            continue
        new_tbl = _parse_response_to_table(payload)
        years = pa.array([t[:4] for t in new_tbl.column("ts_utc").to_pylist()], pa.string())
        for year in sorted(set(years.to_pylist())):
            path = _cache_path(dataset_root, track_canonical, int(year))
            part = new_tbl.filter(pc.equal(years, year))
            got = _merge_and_write(path, _load_cache(path), part)
            counts["added"] += got.added
            counts["filled"] += got.filled
            counts["differing"] += got.differing
            if got.differing:
                logger.warning(
                    "weather: %s %s: %d cached hours differ from the archive now (kept as "
                    "cached; largest difference %s)",
                    track_canonical,
                    year,
                    got.differing,
                    got.max_abs_diff,
                )
        logger.info("weather: %s %s..%s -> %d rows", track_canonical, first, last, len(new_tbl))
    return counts


def run_enrich_weather(
    sessions: pa.Table | None = None,
    *,
    dataset_root: Path | None = None,
    pause_s: float = REQUEST_PAUSE_S,
) -> dict[str, int]:
    """Fetch weather for every (track_canonical, date) in ``sessions`` and
    the days before each (:func:`fetch_for_track`).

    If ``sessions`` is None, reads sessions from the dataset parquet partitions.
    Returns ``tracks``, ``dates`` (track days) and the summed counts of
    :func:`fetch_for_track`.
    """
    from .paths import sessions_dir

    if dataset_root is None:
        dataset_root = default_dataset_root()
    if sessions is None:
        sess_root = sessions_dir(dataset_root)
        if not sess_root.exists():
            return {"tracks": 0, "dates": 0}
        tables = []
        for p in sorted(sess_root.glob("*.parquet")):
            tables.append(pq.read_table(p))
        if not tables:
            return {"tracks": 0, "dates": 0}
        sessions = pa.concat_tables(tables, promote_options="default")

    totals = dict(tracks=0, dates=0, days=0, cached=0, requests=0, failed=0, added=0)
    totals |= dict(filled=0, differing=0)
    seen: dict[str, set[_date]] = {}
    for track_can, d in zip(
        sessions.column("track_canonical").to_pylist(),
        sessions.column("date").to_pylist(),
    ):
        if track_can is None or d is None:
            continue
        if track_can not in known_canonicals():
            continue
        seen.setdefault(track_can, set()).add(d)
    for track_canonical in sorted(seen):
        if totals["requests"] and pause_s > 0:
            time.sleep(pause_s)
        counts = fetch_for_track(
            track_canonical, seen[track_canonical], dataset_root=dataset_root, pause_s=pause_s
        )
        if counts is None:
            continue
        totals["tracks"] += 1
        totals["dates"] += len(seen[track_canonical])
        for k, v in counts.items():
            totals[k] += v
    return totals
