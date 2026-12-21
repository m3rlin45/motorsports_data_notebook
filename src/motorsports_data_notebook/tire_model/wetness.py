"""Integrate a surface-water balance over the hourly circuit record and classify sessions as dry or
wet. Restart from dry after gaps between track-day histories.
"""

from __future__ import annotations

import math
from collections.abc import Mapping
from pathlib import Path

import numpy as np
import pandas as pd

from .solar import solar_elevation_deg_array

SURFACE_STORAGE_MM = 1.0  # max water the surface texture holds; excess runs off
EVAP_COEFF_MM_PER_H_KPA = 0.109
WIND_FACTOR_PER_M_S = 0.54  # Penman's wind function: E ∝ (1 + 0.54·u₂[m/s]), u₂ at 2 m
WIND_10M_TO_2M = 4.87 / math.log(67.8 * 10.0 - 5.42)
SURFACE_SUN_EXCESS_C = 10.0  # surface over air in full sun, while the sun is up (T_road proxy)
#: The run's maximum film from which a session is wet (else dry): the store
#: (:data:`SURFACE_STORAGE_MM`) full or within 0.02 mm of it, which it is only
#: while rain falls or in the hours just after (docs/track_moisture.md).
WET_FILM_MM = 0.98
RUN_MARGIN_S = 600.0  # hours overlapping [start, end + margin] count as "during the run"
#: The history the weather caches hold before a track day (two JST days,
#: ``tire_etl.weather.DAYS_BEFORE``): long enough for the balance to have
#: forgotten whatever it started from. A session with less is logged.
LEAD_IN_HOURS = 48.0
_STEP = pd.Timedelta(hours=1)
_SUN_AT = pd.Timedelta(minutes=30)


def saturation_vapour_pressure_kpa(t_c: float) -> float:
    """Tetens formula over water."""
    return 0.6108 * math.exp(17.27 * t_c / (t_c + 237.3))


def evaporation_mm_per_h(
    t_air_c: float,
    rh_pct: float,
    wind_kmh: float,
    cloud_cover_pct: float | None,
    *,
    sun_up: bool,
    k_e: float = EVAP_COEFF_MM_PER_H_KPA,
    sun_excess_c: float = SURFACE_SUN_EXCESS_C,
) -> float:
    """Bulk evaporation from a wet track surface, mm per hour."""
    cloud = (
        100.0 if cloud_cover_pct is None or not np.isfinite(cloud_cover_pct) else cloud_cover_pct
    )
    cloud = min(100.0, max(0.0, cloud))
    rh = min(100.0, max(0.0, rh_pct if np.isfinite(rh_pct) else 70.0))
    wind_2m_ms = max(0.0, wind_kmh if np.isfinite(wind_kmh) else 0.0) / 3.6 * WIND_10M_TO_2M
    sun = sun_excess_c * (1.0 - cloud / 100.0) if sun_up else 0.0
    t_surface = t_air_c + sun
    vpd = max(
        saturation_vapour_pressure_kpa(t_surface)
        - rh / 100.0 * saturation_vapour_pressure_kpa(t_air_c),
        0.0,
    )
    return k_e * vpd * (1.0 + WIND_FACTOR_PER_M_S * wind_2m_ms)


def surface_water_series(
    weather: pd.DataFrame,
    *,
    lat_deg: float,
    lon_deg: float,
    storage_mm: float = SURFACE_STORAGE_MM,
    k_e: float = EVAP_COEFF_MM_PER_H_KPA,
) -> pd.Series:
    """Water film depth (mm) at the END of each hourly step, indexed by the step's timestamp (UTC)."""
    if weather.empty:
        return pd.Series(dtype=float)
    w = weather.copy()
    w["ts"] = pd.to_datetime(w["ts_utc"], format="%Y-%m-%dT%H:%M", utc=True)
    w = w.sort_values("ts").drop_duplicates("ts")
    ts = list(w["ts"])
    precip = w["precipitation"].to_numpy(dtype=float)
    t_air = w["temperature_2m"].to_numpy(dtype=float)
    rh = w["relative_humidity_2m"].to_numpy(dtype=float)
    wind = w["wind_speed_10m"].to_numpy(dtype=float)
    cloud = w["cloud_cover"].to_numpy(dtype=float)
    sun_up = solar_elevation_deg_array(pd.DatetimeIndex(ts) - _SUN_AT, lat_deg, lon_deg) > 0.0
    depth = 0.0
    depths = np.empty(len(ts))
    for i in range(len(ts)):
        if i and ts[i] - ts[i - 1] > _STEP:
            depth = 0.0  # a hole: nothing is known of the film across it
        p = float(precip[i]) if np.isfinite(precip[i]) else 0.0
        e = evaporation_mm_per_h(
            float(t_air[i]),
            float(rh[i]),
            float(wind[i]),
            float(cloud[i]) if np.isfinite(cloud[i]) else None,
            sun_up=bool(sun_up[i]),
            k_e=k_e,
        )
        depth = min(max(depth + p - e, 0.0), storage_mm)
        depths[i] = depth
    return pd.Series(depths, index=pd.DatetimeIndex(ts), dtype=float)


def session_wetness(
    depth_series: pd.Series,
    start_utc: pd.Timestamp,
    duration_s: float,
    *,
    margin_s: float = RUN_MARGIN_S,
) -> dict[str, float]:
    """Film depth at roll-out (linear within the hour) and its maximum over
    the hours that overlap the run. NaN when the series does not cover the
    session."""
    if depth_series.empty:
        return {"depth_start_mm": float("nan"), "depth_run_max_mm": float("nan")}
    start = pd.Timestamp(start_utc)
    if start.tzinfo is None:
        start = start.tz_localize("UTC")
    end = start + pd.Timedelta(seconds=float(duration_s) + margin_s)
    h0 = start.floor("h")
    h1 = h0 + pd.Timedelta(hours=1)
    if h0 not in depth_series.index or h1 not in depth_series.index:
        return {"depth_start_mm": float("nan"), "depth_run_max_mm": float("nan")}
    frac = (start - h0).total_seconds() / 3600.0
    d0, d1 = float(depth_series[h0]), float(depth_series[h1])
    depth_start = d0 + (d1 - d0) * frac
    run_hours = depth_series.loc[h1 : end.ceil("h")]
    depth_run_max = max(depth_start, float(run_hours.max()) if len(run_hours) else depth_start)
    return {"depth_start_mm": depth_start, "depth_run_max_mm": depth_run_max}


def history_hours(depth_series: pd.Series, start_utc: pd.Timestamp) -> float:
    """Hours of unbroken hourly series up to the hour containing ``start_utc`` (0 when the series
    starts in that hour; NaN when it does not hold that hour).
    """
    start = pd.Timestamp(start_utc)
    if start.tzinfo is None:
        start = start.tz_localize("UTC")
    h0 = start.floor("h")
    if depth_series.empty or h0 not in depth_series.index:
        return float("nan")
    idx = pd.DatetimeIndex(depth_series.index).sort_values()
    upto = idx[idx <= h0]
    steps = upto[1:] - upto[:-1]
    breaks = np.flatnonzero(steps > _STEP)
    first = upto[breaks[-1] + 1] if len(breaks) else upto[0]
    return float((h0 - first) / pd.Timedelta(hours=1))


def surface_water_by_track(weather: pd.DataFrame) -> dict[str, pd.Series]:
    """:func:`surface_water_series` of each track in ``weather`` (the
    hourly record with ``track_canonical``), at the circuit's coordinates
    from :func:`..tire_etl.tracks.get_track`: the ones its weather is
    fetched for. A track with no coordinates is an error."""
    from ..tire_etl.tracks import get_track

    out: dict[str, pd.Series] = {}
    if weather.empty:
        return out
    for track, grp in weather.groupby("track_canonical"):
        info = get_track(str(track))
        if info is None:
            raise KeyError(f"no coordinates for track {track!r} (tire_etl/tracks.py)")
        out[str(track)] = surface_water_series(grp, lat_deg=info.lat, lon_deg=info.lon)
    return out


def classify_wetness(depth_run_max_mm: float | None) -> str:
    """Map the run's maximum film depth to the track state: wet from
    :data:`WET_FILM_MM`, dry below; unknown without one."""
    if depth_run_max_mm is None:
        return "unknown"
    try:
        if not math.isfinite(depth_run_max_mm):
            return "unknown"
    except TypeError:
        return "unknown"
    return "wet" if depth_run_max_mm >= WET_FILM_MM else "dry"


CONDITION_OVERRIDES_FILE = "condition_overrides.yaml"
CONDITION_LABELS = ("dry", "wet")


def load_condition_overrides(dataset_root: Path) -> dict[tuple[str, str], str]:
    """``(track_canonical, local date YYYY-MM-DD) -> condition`` from the dataset's
    :data:`CONDITION_OVERRIDES_FILE`; empty without the file.
    """
    path = Path(dataset_root) / CONDITION_OVERRIDES_FILE
    if not path.exists():
        return {}
    import yaml

    doc = yaml.safe_load(path.read_text(encoding="utf-8")) or {}
    out: dict[tuple[str, str], str] = {}
    for i, entry in enumerate(doc.get("days") or []):
        if not isinstance(entry, dict):
            raise ValueError(f"{path}: days[{i}] is not a mapping")
        track = str(entry.get("track") or "").strip()
        day = str(entry.get("date") or "").strip()
        condition = str(entry.get("condition") or "").strip().lower()
        evidence = str(entry.get("evidence") or "").strip()
        if not track or not evidence:
            raise ValueError(f"{path}: days[{i}] needs a track and the evidence")
        try:
            day = pd.Timestamp(day).strftime("%Y-%m-%d")
        except ValueError as exc:
            raise ValueError(f"{path}: days[{i}] has no valid date ({day!r})") from exc
        if condition not in CONDITION_LABELS:
            raise ValueError(
                f"{path}: days[{i}] condition {condition!r} is not one of {CONDITION_LABELS}"
            )
        if (track, day) in out:
            raise ValueError(f"{path}: {track} {day} is listed twice")
        out[(track, day)] = condition
    return out


def apply_condition_overrides(
    frame: pd.DataFrame, overrides: Mapping[tuple[str, str], str] | None
) -> pd.DataFrame:
    """``frame`` with ``condition`` replaced on the overridden days."""
    if not overrides or frame.empty:
        return frame
    days = pd.to_datetime(frame["date"]).dt.strftime("%Y-%m-%d")
    keys = list(zip(frame["track_canonical"].astype(str), days))
    new = [overrides.get(k) for k in keys]
    hit = np.array([c is not None for c in new], dtype=bool)
    if not hit.any():
        return frame
    out = frame.copy()
    out["condition"] = np.where(hit, np.array(new, dtype=object), out["condition"].to_numpy())
    return out
