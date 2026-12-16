"""Surface water balance: the expected track wetness at roll-out."""

from __future__ import annotations

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model import wetness as wx


def _hours(start: str, n: int, **cols) -> pd.DataFrame:
    ts = pd.date_range(start, periods=n, freq="h", tz="UTC")
    base = {
        "ts_utc": [t.strftime("%Y-%m-%dT%H:%M") for t in ts],
        "precipitation": np.zeros(n),
        "temperature_2m": np.full(n, 20.0),
        "relative_humidity_2m": np.full(n, 70.0),
        "wind_speed_10m": np.full(n, 5.0),
        "cloud_cover": np.full(n, 50.0),
    }
    for k, v in cols.items():
        base[k] = np.asarray(v, dtype=float)
    return pd.DataFrame(base)


#: Fuji's coordinates (tire_etl/tracks.py), where the tests' hours are read.
FUJI = {"lat_deg": 35.372, "lon_deg": 138.927}


def _balance(weather: pd.DataFrame, **kw) -> pd.Series:
    """:func:`wetness.surface_water_series` at Fuji."""
    return wx.surface_water_series(weather, **{**FUJI, **kw})


def test_evaporation_rises_with_heat_sun_and_wind_and_falls_with_humidity() -> None:
    def e(t, rh, wind, cloud, sun_up=True):
        return wx.evaporation_mm_per_h(t, rh, wind, cloud, sun_up=sun_up)

    cool_cloudy = e(10.0, 85.0, 5.0, 100.0)
    hot_sunny = e(38.0, 36.0, 10.0, 0.0)
    assert hot_sunny > 10 * cool_cloudy
    assert e(20.0, 60.0, 20.0, 50.0) > e(20.0, 60.0, 0.0, 50.0)
    assert e(20.0, 100.0, 0.0, 100.0) == pytest.approx(0.0)
    # A summer afternoon still dries a 0.6 mm shower well inside the hour: 2.0 mm/h
    # at Penman's coefficient and the 2 m wind (4.4 mm/h at the old 0.2 and 10 m wind).
    assert hot_sunny == pytest.approx(2.03, abs=0.01)


def test_the_constants_and_their_sources() -> None:
    assert wx.EVAP_COEFF_MM_PER_H_KPA == 0.109  # Penman 1948: 6.43 / 2.45 / 24 = 0.1094
    assert 6.43 / 2.45 / 24.0 == pytest.approx(wx.EVAP_COEFF_MM_PER_H_KPA, abs=0.001)
    assert wx.WIND_10M_TO_2M == pytest.approx(0.748, abs=1e-3)  # FAO-56 eq. 47, z = 10 m
    assert wx.WET_FILM_MM == 0.98  # two states: wet from here, dry below
    assert not hasattr(wx, "DAMP_FILM_MM")  # no third state
    assert wx.CONDITION_LABELS == ("dry", "wet")


def test_the_wind_factor_is_of_the_wind_at_2_m() -> None:
    still = wx.evaporation_mm_per_h(20.0, 50.0, 0.0, 100.0, sun_up=True)
    windy = wx.evaporation_mm_per_h(20.0, 50.0, 36.0, 100.0, sun_up=True)  # 10 m/s at 10 m
    assert windy / still == pytest.approx(1.0 + 0.54 * 10.0 * wx.WIND_10M_TO_2M)


def test_the_sun_term_is_zero_at_night_and_unchanged_by_day() -> None:
    day = wx.evaporation_mm_per_h(12.0, 97.0, 5.0, 0.0, sun_up=True)
    night = wx.evaporation_mm_per_h(12.0, 97.0, 5.0, 0.0, sun_up=False)
    overcast = wx.evaporation_mm_per_h(12.0, 97.0, 5.0, 100.0, sun_up=True)
    assert night == pytest.approx(overcast)  # no sun on the surface: T_surface = T_air
    assert day > 5 * night
    # The same clear hour, in daylight and at night: only the sun's elevation differs.
    noon = _hours("2026-02-25T03:00", 1, precipitation=[0.5], cloud_cover=[0.0])  # 12:00 JST
    midnight = noon.assign(ts_utc=["2026-02-25T15:00"])  # 00:00 JST
    d_noon = _balance(noon).iloc[0]
    d_midnight = _balance(midnight).iloc[0]
    e_day = wx.evaporation_mm_per_h(20.0, 70.0, 5.0, 0.0, sun_up=True)
    e_night = wx.evaporation_mm_per_h(20.0, 70.0, 5.0, 0.0, sun_up=False)
    assert d_noon == pytest.approx(max(0.5 - e_day, 0.0))
    assert d_midnight == pytest.approx(0.5 - e_night)
    assert d_midnight > d_noon


def test_the_vector_elevation_is_the_scalar_one() -> None:
    from motorsports_data_notebook.tire_model.solar import (
        solar_elevation_deg,
        solar_elevation_deg_array,
    )

    ts = pd.date_range("2025-12-31T00:00", "2027-01-01T00:00", freq="37min", tz="UTC")
    got = solar_elevation_deg_array(ts, 35.372, 138.927)
    want = np.array([solar_elevation_deg(t.to_pydatetime(), 35.372, 138.927) for t in ts])
    np.testing.assert_allclose(got, want, rtol=0, atol=1e-9)
    naive = solar_elevation_deg_array(ts.tz_localize(None), 35.372, 138.927)
    np.testing.assert_array_equal(naive, got)


def test_a_caller_without_coordinates_fails() -> None:
    with pytest.raises(TypeError):
        wx.surface_water_series(_hours("2026-02-25T00:00", 3))  # type: ignore[call-arg]
    with pytest.raises(TypeError):
        wx.evaporation_mm_per_h(20.0, 70.0, 5.0, 0.0)  # type: ignore[call-arg]
    with pytest.raises(KeyError):
        wx.surface_water_by_track(_hours("2026-02-25T00:00", 3).assign(track_canonical="nowhere"))


def test_two_states_wet_from_the_threshold() -> None:
    assert wx.classify_wetness(wx.SURFACE_STORAGE_MM) == "wet"
    assert wx.classify_wetness(wx.WET_FILM_MM) == "wet"
    assert wx.classify_wetness(0.979) == "dry"  # the texture nearly full is still dry
    assert wx.classify_wetness(0.5) == "dry"  # the old wet threshold
    assert wx.classify_wetness(0.05) == "dry"  # where damp began
    assert wx.classify_wetness(0.0) == "dry"
    # A single 0.5 mm tip on a dry track, in the hour of the run: dry.
    tip = _hours(
        "2026-02-25T00:00",
        6,
        precipitation=[0, 0, 0, 0.5, 0, 0],
        temperature_2m=[8.0] * 6,
        relative_humidity_2m=[95.0] * 6,
        cloud_cover=[100.0] * 6,
    )
    f = wx.session_wetness(_balance(tip), pd.Timestamp("2026-02-25T02:30:00Z"), 1800)
    assert 0.4 < f["depth_run_max_mm"] < wx.WET_FILM_MM
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "dry"
    # Rain that fills the store in the hour of the run: wet.
    shower = tip.assign(precipitation=[0, 0, 0, 2.0, 0, 0])
    f = wx.session_wetness(_balance(shower), pd.Timestamp("2026-02-25T02:30:00Z"), 1800)
    assert f["depth_run_max_mm"] == pytest.approx(wx.SURFACE_STORAGE_MM)
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "wet"


def test_surface_water_caps_at_storage_and_forgets_rain_once_dry() -> None:
    w = _hours(
        "2025-07-01T00:00",
        8,
        precipitation=[20.0, 20.0, 0, 0, 0, 0, 0, 0],
        temperature_2m=[12.0] * 8,
        relative_humidity_2m=[95.0] * 8,
        cloud_cover=[100.0] * 8,
    )
    d = _balance(w)
    assert d.iloc[0] == pytest.approx(wx.SURFACE_STORAGE_MM)  # 20 mm does not pile up
    assert d.iloc[1] == pytest.approx(wx.SURFACE_STORAGE_MM)
    assert d.is_monotonic_decreasing
    assert d.iloc[-1] < d.iloc[1]
    # Dry it out completely, then a later state does not depend on the deluge.
    w2 = _hours(
        "2025-07-01T00:00",
        8,
        precipitation=[20.0, 0, 0, 0, 0, 0, 0, 0.3],
        temperature_2m=[35.0] * 8,
        relative_humidity_2m=[30.0] * 8,
        cloud_cover=[0.0] * 8,
    )
    d2 = _balance(w2)
    assert d2.iloc[3] == pytest.approx(0.0)
    assert d2.iloc[-1] == pytest.approx(0.0)  # 0.3 mm evaporates within the hour at 35 °C


def test_tsukuba_2025_07_26_scenario_is_dry() -> None:
    """0.6 mm in the hour BEFORE a 14:08 JST start on a 38 °C, clear day: the
    old start-hour rule said damp; the surface is dry by roll-out."""
    w = _hours(
        "2025-07-26T00:00",
        10,
        precipitation=[0, 0, 0, 0, 0, 0.6, 0, 0, 0, 0],
        temperature_2m=[32.5, 34.5, 36.0, 37.1, 38.3, 35.9, 35.7, 35.5, 34.2, 33.0],
        relative_humidity_2m=[58, 50, 44, 39, 36, 43, 42, 43, 46, 50],
        wind_speed_10m=[10.0] * 10,
        cloud_cover=[0, 0, 6, 12, 13, 72, 54, 34, 21, 24],
    )
    d = _balance(w)
    f = wx.session_wetness(d, pd.Timestamp("2025-07-26T05:08:14Z"), duration_s=55 * 60)
    assert f["depth_run_max_mm"] == pytest.approx(0.0, abs=1e-9)
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "dry"


def test_cool_steady_rain_is_wet_and_drizzle_is_dry() -> None:
    rain = _hours(
        "2026-02-25T00:00",
        6,
        precipitation=[0, 0, 1.5, 1.5, 1.5, 0],
        temperature_2m=[8.0] * 6,
        relative_humidity_2m=[95.0] * 6,
        cloud_cover=[100.0] * 6,
    )
    d = _balance(rain)
    f = wx.session_wetness(d, pd.Timestamp("2026-02-25T03:30:00Z"), duration_s=40 * 60)
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "wet"
    drizzle = _hours(
        "2026-02-25T00:00",
        6,
        precipitation=[0, 0, 0.15, 0.15, 0, 0],
        temperature_2m=[12.0] * 6,
        relative_humidity_2m=[90.0] * 6,
        cloud_cover=[100.0] * 6,
    )
    d2 = _balance(drizzle)
    f2 = wx.session_wetness(d2, pd.Timestamp("2026-02-25T03:30:00Z"), duration_s=40 * 60)
    assert 0.0 < f2["depth_run_max_mm"] < wx.WET_FILM_MM  # water in the texture
    assert wx.classify_wetness(f2["depth_run_max_mm"]) == "dry"


def test_session_outside_series_is_unknown() -> None:
    d = _balance(_hours("2026-01-01T00:00", 3))
    f = wx.session_wetness(d, pd.Timestamp("2026-03-01T00:00:00Z"), duration_s=1800)
    assert np.isnan(f["depth_run_max_mm"])
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "unknown"
    assert wx.classify_wetness(None) == "unknown"


def _carried_forward(weather: pd.DataFrame) -> np.ndarray:
    """The balance as it was before holes restarted it: one state through every
    row, the sun read one hour at a time with the scalar elevation."""
    from motorsports_data_notebook.tire_model.solar import solar_elevation_deg

    depth, out = 0.0, []
    for row in weather.itertuples(index=False):
        p = row.precipitation if np.isfinite(row.precipitation) else 0.0
        mid = pd.Timestamp(row.ts_utc, tz="UTC") - pd.Timedelta(minutes=30)
        sun_up = solar_elevation_deg(mid.to_pydatetime(), **FUJI) > 0.0
        e = wx.evaporation_mm_per_h(
            row.temperature_2m,
            row.relative_humidity_2m,
            row.wind_speed_10m,
            row.cloud_cover,
            sun_up=sun_up,
        )
        depth = min(max(depth + p - e, 0.0), wx.SURFACE_STORAGE_MM)
        out.append(depth)
    return np.array(out)


def test_a_gap_free_series_is_integrated_as_before() -> None:
    w = _hours(
        "2026-02-23T00:00",
        72,
        precipitation=np.tile([0, 0, 1.5, 0.4, 0, 0, 0, 0.1], 9),
        temperature_2m=np.linspace(4.0, 18.0, 72),
        relative_humidity_2m=np.linspace(99.0, 55.0, 72),
        cloud_cover=np.tile([100.0, 80.0, 20.0], 24),
    )
    d = _balance(w)
    assert np.array_equal(d.to_numpy(), _carried_forward(w))  # bit for bit


def test_a_hole_restarts_the_balance_dry() -> None:
    """Weeks between two stretches of the cache: the film of the first does
    not reach the second (it used to be carried across unchanged)."""
    soaked = _hours(
        "2026-01-01T00:00",
        4,
        precipitation=[3.0] * 4,
        temperature_2m=[5.0] * 4,
        relative_humidity_2m=[100.0] * 4,
        cloud_cover=[100.0] * 4,
    )
    later = _hours(
        "2026-02-25T00:00",
        6,
        temperature_2m=[5.0] * 6,
        relative_humidity_2m=[100.0] * 6,  # nothing evaporates: a carried film would stay
        cloud_cover=[100.0] * 6,
    )
    d = _balance(pd.concat([soaked, later], ignore_index=True))
    assert d.iloc[3] == pytest.approx(wx.SURFACE_STORAGE_MM)
    assert (d.iloc[4:] == 0.0).all()
    pd.testing.assert_series_equal(d.iloc[4:], _balance(later))
    f = wx.session_wetness(d, pd.Timestamp("2026-02-25T03:30:00Z"), duration_s=1800)
    assert wx.classify_wetness(f["depth_run_max_mm"]) == "dry"
    # One missing hour is a hole too; none is not.
    dry_after = soaked.assign(precipitation=[3.0, 3.0, 0.0, 0.0])
    one = dry_after.drop(index=2)
    assert _balance(dry_after).iloc[-1] == pytest.approx(wx.SURFACE_STORAGE_MM)
    assert _balance(one).iloc[-1] == 0.0


def test_history_hours_counts_back_to_the_last_hole() -> None:
    from motorsports_data_notebook.tire_etl.weather import DAYS_BEFORE

    assert wx.LEAD_IN_HOURS == 24 * DAYS_BEFORE
    d = _balance(pd.concat([_hours("2026-02-01T00:00", 5), _hours("2026-02-20T00:00", 60)]))
    assert wx.history_hours(d, pd.Timestamp("2026-02-01T04:59:00Z")) == 4.0
    assert wx.history_hours(d, pd.Timestamp("2026-02-20T00:10:00Z")) == 0.0
    assert wx.history_hours(d, pd.Timestamp("2026-02-22T03:30:00Z")) == 51.0
    assert np.isnan(wx.history_hours(d, pd.Timestamp("2026-02-10T00:00:00Z")))
    assert np.isnan(wx.history_hours(pd.Series(dtype=float), pd.Timestamp("2026-02-20")))


# ------------------------------------------------- the owner's word (#395)


def _rain_day() -> pd.DataFrame:
    """The steady rain of the test above: a wet track at 03:30 UTC."""
    return _hours(
        "2026-02-25T00:00",
        6,
        precipitation=[0, 0, 1.5, 1.5, 1.5, 0],
        temperature_2m=[8.0] * 6,
        relative_humidity_2m=[95.0] * 6,
        cloud_cover=[100.0] * 6,
    )


def _write_overrides(root, body: str) -> None:
    (root / wx.CONDITION_OVERRIDES_FILE).write_text(body, encoding="utf-8")


def test_overrides_missing_file_is_empty(tmp_path) -> None:
    assert wx.load_condition_overrides(tmp_path) == {}


def test_overrides_are_keyed_by_track_and_day(tmp_path) -> None:
    _write_overrides(
        tmp_path,
        "days:\n"
        "  - track: fuji\n    date: 2026-11-25\n    condition: Dry\n    evidence: the owner\n"
        "  - track: tsukuba_2000\n    date: '2026-02-25'\n    condition: wet\n    evidence: x\n",
    )
    assert wx.load_condition_overrides(tmp_path) == {
        ("fuji", "2026-11-25"): "dry",
        ("tsukuba_2000", "2026-02-25"): "wet",
    }


@pytest.mark.parametrize(
    "entry",
    [
        "  - track: fuji\n    date: 2026-11-25\n    condition: drizzly\n    evidence: x\n",
        # no third state since 2026-12-12
        "  - track: fuji\n    date: 2026-11-25\n    condition: damp\n    evidence: x\n",
        "  - track: fuji\n    date: 2026-11-25\n    condition: dry\n",
        "  - date: 2026-11-25\n    condition: dry\n    evidence: x\n",
        "  - track: fuji\n    date: someday\n    condition: dry\n    evidence: x\n",
        "  - track: fuji\n    condition: dry\n    evidence: x\n",
        "  - track: fuji\n    date: 2026-11-25\n    condition: dry\n    evidence: x\n" * 2,
    ],
)
def test_a_malformed_override_raises(tmp_path, entry: str) -> None:
    _write_overrides(tmp_path, "days:\n" + entry)
    with pytest.raises(ValueError):
        wx.load_condition_overrides(tmp_path)


def test_apply_overrides_changes_only_the_listed_days() -> None:
    import datetime as dt

    frame = pd.DataFrame(
        {
            "session_id": ["a", "b", "c", "d"],
            "track_canonical": ["fuji", "fuji", "suzuka", "fuji"],
            "date": [dt.date(2026, 11, 25), dt.date(2026, 11, 25), dt.date(2026, 11, 25), None],
            "condition": ["wet", "dry", "wet", "unknown"],
        }
    )
    out = wx.apply_condition_overrides(frame, {("fuji", "2026-11-25"): "dry"})
    assert out["condition"].tolist() == ["dry", "dry", "wet", "unknown"]
    assert frame["condition"].tolist() == ["wet", "dry", "wet", "unknown"]
    assert wx.apply_condition_overrides(frame, {}) is frame
    assert wx.apply_condition_overrides(frame, None) is frame


def test_the_committed_overrides_load() -> None:
    from motorsports_data_notebook.tire_etl.paths import default_dataset_root

    overrides = wx.load_condition_overrides(default_dataset_root())
    assert overrides.get(("fuji", "2026-11-25")) == "dry"
    assert set(overrides.values()) <= set(wx.CONDITION_LABELS)


def _one_session_laps(track: str = "fuji") -> pd.DataFrame:
    import datetime as dt

    return pd.DataFrame(
        {
            "session_id": ["s1", "s1"],
            "lap_num": [1, 2],
            "track_canonical": [track, track],
            "session_start_utc": [pd.Timestamp("2026-02-25T03:30:00Z")] * 2,
            "date": [dt.date(2026, 2, 25)] * 2,
            "on_track_s": [1200.0, 1200.0],
        }
    )


def _weather_for(track: str = "fuji") -> pd.DataFrame:
    w = _rain_day()
    w["track_canonical"] = track
    return w


def test_fit_label_takes_the_override() -> None:
    from motorsports_data_notebook.tire_model.warmup_table import _attach_weather

    laps, weather = _one_session_laps(), _weather_for()
    assert set(_attach_weather(laps.copy(), weather, None, {})["condition"]) == {"wet"}
    out = _attach_weather(laps.copy(), weather, {("fuji", "2026-02-25"): "dry"}, {})
    assert set(out["condition"]) == {"dry"}
    # The film depths stay as computed.
    assert (out["track_wetness_run_max_mm"] >= wx.WET_FILM_MM).all()
    # Another track's override leaves it alone.
    other = _attach_weather(laps.copy(), weather, {("suzuka", "2026-02-25"): "dry"}, {})
    assert set(other["condition"]) == {"wet"}


def test_lapsim_label_takes_the_override(tmp_path) -> None:
    from motorsports_data_notebook.tire_etl.paths import weather_dir
    from motorsports_data_notebook.tire_model.lapsim import geometry as geo

    wdir = weather_dir(tmp_path) / "fuji"
    wdir.mkdir(parents=True)
    _rain_day().to_parquet(wdir / "2026.parquet")
    laps = _one_session_laps()
    sessions = laps.drop_duplicates("session_id")[
        ["session_id", "track_canonical", "session_start_utc", "date"]
    ]
    assert geo.session_conditions(tmp_path, sessions, laps).to_dict() == {"s1": "wet"}
    sig = geo._index_signature(tmp_path)
    _write_overrides(
        tmp_path,
        "days:\n  - track: fuji\n    date: 2026-02-25\n    condition: dry\n    evidence: x\n",
    )
    assert geo.session_conditions(tmp_path, sessions, laps).to_dict() == {"s1": "dry"}
    # The cached lap index (and the tables keyed on it) rekey on the file.
    assert geo._index_signature(tmp_path) != sig


# ------------------------------------------- history before a session (#448)


class TestHistory:
    """The weather must reach back ``LEAD_IN_HOURS`` before every session:
    the archive cache once started some track days at 00:00 UTC of the day
    itself, and the balance knew nothing of the night before."""

    def test_the_fetched_archive_holds_the_lead_in_of_every_session(self, tmp_path) -> None:
        import datetime as dt

        import httpx
        import pyarrow as pa
        import respx

        from motorsports_data_notebook.tire_etl import weather
        from motorsports_data_notebook.tire_model.warmup_table import _load_weather

        def answer(request: httpx.Request) -> httpx.Response:
            start = dt.date.fromisoformat(request.url.params["start_date"])
            end = dt.date.fromisoformat(request.url.params["end_date"])
            n = 24 * ((end - start).days + 1)
            ts = pd.date_range(str(start), periods=n, freq="h")
            hourly = {"time": [t.strftime("%Y-%m-%dT%H:%M") for t in ts]}
            hourly |= {v: [1.0] * n for v in weather._HOURLY_VARS}
            return httpx.Response(200, json={"hourly": hourly})

        # An early-morning JST session (23:50 UTC the day before) and a later
        # track day after a hole of weeks.
        starts = pd.to_datetime(["2026-04-03T23:50Z", "2026-05-10T05:00Z"], utc=True)
        days = [dt.date(2026, 4, 4), dt.date(2026, 5, 10)]
        with respx.mock:
            respx.get(weather._API_URL).mock(side_effect=answer)
            weather.run_enrich_weather(
                pa.table({"track_canonical": ["fuji", "fuji"], "date": days}),
                dataset_root=tmp_path,
                pause_s=0.0,
            )
        depth = wx.surface_water_by_track(_load_weather(tmp_path))["fuji"]
        for start in starts:
            assert wx.history_hours(depth, start) >= wx.LEAD_IN_HOURS
            hours = pd.date_range(
                start.floor("h") - pd.Timedelta(hours=48), start.floor("h"), freq="h"
            )
            assert hours.isin(depth.index).all()

    def test_a_session_short_of_history_is_logged(self, caplog) -> None:
        from motorsports_data_notebook.tire_model.warmup_table import _attach_weather

        laps = _one_session_laps()  # 03:30 UTC; the weather starts at 00:00 UTC
        with caplog.at_level("WARNING"):
            out = _attach_weather(laps.copy(), _weather_for(), None, {})
        assert set(out["condition"]) == {"wet"}  # still labelled, from a dry start
        assert "less than 48 h of hourly weather" in caplog.text and "s1" in caplog.text
        caplog.clear()
        long = _hours("2026-02-22T00:00", 4 * 24, temperature_2m=[8.0] * 96)
        long["track_canonical"] = "fuji"
        with caplog.at_level("WARNING"):
            _attach_weather(laps.copy(), long, None, {})
        assert "less than 48 h" not in caplog.text


# ---------------------------------------------------------------------------
# Air temperature: AMeDAS where it covers the session, else the archive (#448)
# ---------------------------------------------------------------------------


def _station_series(track: str, readings: dict[str, float | None]):
    """An AMeDAS series for ``track``'s station: ``{"HH:MM" (UTC, 2026-02-25): °C}``."""
    import pyarrow as pa

    from motorsports_data_notebook.tire_etl import amedas

    ts = [f"2026-02-25T{hm}" for hm in sorted(readings)]
    n = len(ts)
    cols = {"ts_utc": pa.array(ts, pa.string())}
    for name in amedas.SCHEMA.names[1:]:
        cols[name] = pa.nulls(n, pa.float32())
    cols["temperature_c"] = pa.array([readings[h] for h in sorted(readings)], pa.float32())
    ts_info = amedas.station_for_track(track)
    assert ts_info is not None
    return amedas.TrackObservations(
        track, ts_info.station, ts_info.circuit_altitude_m, pa.table(cols, schema=amedas.SCHEMA)
    )


def _session_at_fuji() -> pd.DataFrame:
    """One Fuji session from 03:30 UTC with 45 min on track: its middle is 03:52:30."""
    laps = _one_session_laps()
    laps["on_track_s"] = [1200.0, 1500.0]
    return laps


class TestAirTemperature:
    def _attach(self, laps, amedas_obs, weather=None):
        from motorsports_data_notebook.tire_model.warmup_table import _attach_weather

        return _attach_weather(
            laps.copy(), _weather_for() if weather is None else weather, None, amedas_obs
        )

    def test_amedas_at_the_middle_with_the_lapse_rate(self) -> None:
        from motorsports_data_notebook.tire_etl import amedas

        obs = _station_series("fuji", {"03:40": 9.0, "03:50": 10.0, "04:00": 11.0})
        out = self._attach(_session_at_fuji(), {"fuji": obs})
        # 10.25 °C at Gotemba (472 m) is 0.637 K warmer than at the circuit (570 m).
        expected = 10.25 - 6.5 * (570.0 - 472.0) / 1000.0
        assert obs.station_altitude_m == 472.0 and obs.circuit_altitude_m == 570.0
        assert out["t_air_c"].to_numpy() == pytest.approx([expected] * 2, abs=1e-5)
        assert set(out["t_air_source"]) == {"amedas"}
        assert expected == pytest.approx(amedas.temperature_at_altitude(10.25, 472.0, 570.0))
        # Nothing else of the weather moves.
        base = self._attach(_session_at_fuji(), {})
        cols = ["cloud_cover", "precipitation", "track_wetness_run_max_mm", "condition"]
        pd.testing.assert_frame_equal(out[cols], base[cols])

    def test_without_amedas_it_is_the_archive_start_hour(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_model.warmup_table import _load_amedas

        assert _load_amedas(tmp_path) == {}  # no weather_amedas_10min/ directory
        out = self._attach(_session_at_fuji(), _load_amedas(tmp_path))
        assert out["t_air_c"].tolist() == [8.0, 8.0]
        assert set(out["t_air_source"]) == {"archive"}

    def test_a_track_without_a_station_keeps_the_archive(self) -> None:
        laps = _session_at_fuji()
        laps["track_canonical"] = "minami"
        obs = _station_series("fuji", {"03:50": 10.0, "04:00": 11.0})
        out = self._attach(laps, {"fuji": obs}, weather=_weather_for("minami"))
        assert out["t_air_c"].tolist() == [8.0, 8.0]
        assert set(out["t_air_source"]) == {"archive"}

    @pytest.mark.parametrize(
        "readings",
        [
            {"03:20": 9.0, "04:30": 11.0},  # 32.5 min before the middle: too far
            {"03:30": 9.0, "04:30": 11.0},  # 37.5 min after: too far
            {"03:40": 9.0, "03:50": 10.0},  # nothing after the middle
            {"03:20": 9.0, "03:50": None, "04:00": None, "04:30": 11.0},  # a null stretch
        ],
    )
    def test_a_gap_falls_back_to_the_archive(self, readings) -> None:
        out = self._attach(_session_at_fuji(), {"fuji": _station_series("fuji", readings)})
        assert out["t_air_c"].tolist() == [8.0, 8.0]
        assert set(out["t_air_source"]) == {"archive"}

    def test_thirty_minutes_each_side_still_covers(self) -> None:
        obs = _station_series("fuji", {"03:22": 9.0, "04:22": 11.0})  # 30.5 / 29.5 min
        assert set(self._attach(_session_at_fuji(), {"fuji": obs})["t_air_source"]) == {"archive"}
        obs = _station_series("fuji", {"03:23": 9.0, "04:22": 11.0})  # 29.5 / 29.5 min
        assert set(self._attach(_session_at_fuji(), {"fuji": obs})["t_air_source"]) == {"amedas"}

    def test_median_and_none_sources(self) -> None:
        laps = _session_at_fuji()
        late = laps.assign(
            session_id="s2", session_start_utc=pd.Timestamp("2026-02-25T09:00:00Z")
        )  # outside the archive's six hours: the track median
        out = self._attach(pd.concat([laps, late], ignore_index=True), {})
        got = out.drop_duplicates("session_id").set_index("session_id")
        assert got.loc["s1", "t_air_source"] == "archive"
        assert got.loc["s2", "t_air_source"] == "median" and got.loc["s2", "t_air_c"] == 8.0
        # A session with no archive at all and no station has nothing.
        empty = self._attach(_session_at_fuji(), {}, weather=_weather_for().iloc[0:0])
        assert set(empty["t_air_source"]) == {"none"} and empty["t_air_c"].isna().all()

    def test_amedas_is_a_required_argument(self) -> None:
        from motorsports_data_notebook.tire_model.warmup_table import _attach_weather

        with pytest.raises(TypeError):
            _attach_weather(_session_at_fuji(), _weather_for(), None)  # type: ignore[call-arg]

    def test_load_amedas_reads_the_cache(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_etl import amedas
        from motorsports_data_notebook.tire_model.warmup_table import _load_amedas

        amedas.store_days(tmp_path, "50136", [_station_series("fuji", {"03:50": 10.0}).table])
        got = _load_amedas(tmp_path)
        assert list(got) == ["fuji"] and len(got["fuji"].table) == 1
