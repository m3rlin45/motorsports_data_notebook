"""The circuit's hourly weather record: AMeDAS where it measures, the archive elsewhere (#448)."""

from __future__ import annotations

import datetime as dt
import os

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq
import pytest

from motorsports_data_notebook.tire_etl import amedas
from motorsports_data_notebook.tire_etl.paths import amedas_dir, weather_dir
from motorsports_data_notebook.tire_model import weather_record as wr

DAY = "2026-02-25"
# Gotemba (472 m) to the Fuji circuit (570 m): 0.637 K colder at the circuit.
FUJI_LAPSE_K = 6.5 * (570.0 - 472.0) / 1000.0


def _archive(n: int = 6, **cols) -> pd.DataFrame:
    """``n`` archive hours of ``DAY`` from 00:00 UTC, float32 as the ETL writes them."""
    ts = pd.date_range(f"{DAY}T00:00", periods=n, freq="h", tz="UTC")
    base = {
        "ts_utc": [t.strftime("%Y-%m-%dT%H:%M") for t in ts],
        "temperature_2m": np.full(n, 12.0),
        "relative_humidity_2m": np.full(n, 90.0),
        "surface_pressure": np.full(n, 940.0),
        "wind_speed_10m": np.full(n, 7.2),
        "wind_direction_10m": np.full(n, 180.0),
        "precipitation": np.zeros(n),
        "cloud_cover": np.full(n, 100.0),
    }
    base.update({k: np.asarray(v, dtype=float) for k, v in cols.items()})
    out = pd.DataFrame(base)
    for c in out.columns[1:]:
        out[c] = out[c].astype(np.float32)
    return out


def _station(track: str, rows: dict[str, dict[str, float | None]]) -> amedas.TrackObservations:
    """``track``'s station with ``rows`` (``{"YYYY-MM-DDTHH:MM": {column: value}}``);
    every column a row does not name is null."""
    stamps = sorted(rows)
    cols: dict[str, pa.Array] = {"ts_utc": pa.array(stamps, pa.string())}
    for name in amedas.SCHEMA.names[1:]:
        cols[name] = pa.array([rows[t].get(name) for t in stamps], pa.float32())
    info = amedas.station_for_track(track)
    assert info is not None
    return amedas.TrackObservations(
        track, info.station, info.circuit_altitude_m, pa.table(cols, schema=amedas.SCHEMA)
    )


def _ten_minutes(start: str, end: str) -> list[str]:
    """The 10-minute stamps from ``start`` to ``end`` UTC, both included."""
    ts = pd.date_range(start, end, freq="10min", tz="UTC")
    return [t.strftime("%Y-%m-%dT%H:%M") for t in ts]


def _whole_day(**values: float) -> dict[str, dict[str, float | None]]:
    """Station rows covering every hour of :func:`_archive` (from 23:10 the day before)."""
    return {t: dict(values) for t in _ten_minutes("2026-02-24T23:10", f"{DAY}T05:00")}


class TestMerge:
    def test_rain_is_the_six_rows_of_the_hour(self) -> None:
        rows = {t: {"precipitation_mm": 0.5} for t in _ten_minutes(f"{DAY}T02:10", f"{DAY}T03:00")}
        out = wr.merge_track_record(_archive(precipitation=[0.1] * 6), _station("fuji", rows))
        # 02:10 … 03:00 are the hour stamped 03:00; every other hour lacks rows.
        assert out["precipitation"].tolist() == pytest.approx([0.1, 0.1, 0.1, 3.0, 0.1, 0.1])

    @pytest.mark.parametrize("gap", ["missing", "null"])
    def test_an_hour_short_of_six_rows_is_the_archive(self, gap) -> None:
        stamps = _ten_minutes(f"{DAY}T02:10", f"{DAY}T03:00")
        rows: dict[str, dict[str, float | None]] = {t: {"precipitation_mm": 0.5} for t in stamps}
        if gap == "missing":
            del rows[stamps[2]]
        else:
            rows[stamps[2]] = {"precipitation_mm": None}
        out = wr.merge_track_record(_archive(precipitation=[0.1] * 6), _station("fuji", rows))
        assert out["precipitation"].tolist() == pytest.approx([0.1] * 6)

    def test_a_row_stamped_on_the_hour_belongs_to_that_hour(self) -> None:
        rows: dict[str, dict[str, float | None]] = {
            t: {"precipitation_mm": 0.0} for t in _ten_minutes(f"{DAY}T02:10", f"{DAY}T04:00")
        }
        rows[f"{DAY}T03:00"] = {"precipitation_mm": 1.0, "temperature_c": 5.0}
        rows[f"{DAY}T03:10"] = {"precipitation_mm": 0.0, "temperature_c": 8.0}
        out = wr.merge_track_record(_archive(), _station("fuji", rows))
        assert out["precipitation"].tolist() == pytest.approx([0, 0, 0, 1.0, 0, 0])
        # Only the rows stamped 03:00 (and nothing at 04:00) carry a temperature.
        want = [12.0, 12.0, 12.0, 5.0 - FUJI_LAPSE_K, 12.0, 12.0]
        assert out["temperature_2m"].tolist() == pytest.approx(want, abs=1e-5)

    def test_wind_is_converted_to_the_archives_km_per_h(self) -> None:
        rows = {f"{DAY}T01:00": {"wind_speed_ms": 2.5}}
        out = wr.merge_track_record(_archive(), _station("fuji", rows))
        assert wr.KMH_PER_MS == 3.6
        assert out["wind_speed_10m"].tolist() == pytest.approx([7.2, 9.0, 7.2, 7.2, 7.2, 7.2])

    def test_each_quantity_falls_back_on_its_own(self) -> None:
        rows = {
            f"{DAY}T01:00": {"temperature_c": 10.0},  # no hygrometer, no anemometer
            f"{DAY}T02:00": {"relative_humidity_pct": 55.0, "wind_speed_ms": 1.0},
        }
        out = wr.merge_track_record(_archive(), _station("fuji", rows))
        t = 10.0 - FUJI_LAPSE_K
        assert out["temperature_2m"].tolist() == pytest.approx([12, t, 12, 12, 12, 12], abs=1e-5)
        assert out["relative_humidity_2m"].tolist() == pytest.approx([90, 90, 55, 90, 90, 90])
        assert out["wind_speed_10m"].tolist() == pytest.approx([7.2, 7.2, 3.6, 7.2, 7.2, 7.2])
        assert out["precipitation"].tolist() == [0.0] * 6  # no hour has six gauge rows

    def test_the_rest_is_the_archive_in_its_shape(self) -> None:
        archive = _archive(cloud_cover=[10, 20, 30, 40, 50, 60])
        rows = _whole_day(
            temperature_c=3.0,
            relative_humidity_pct=40.0,
            precipitation_mm=0.0,
            wind_speed_ms=1.0,
            wind_direction_deg=90.0,
            pressure_station_hpa=1000.0,
            sunshine_min=10.0,
        )
        out = wr.merge_track_record(archive, _station("fuji", rows))
        assert list(out.columns) == list(archive.columns)
        assert out["ts_utc"].tolist() == archive["ts_utc"].tolist()
        assert (out.dtypes == archive.dtypes).all()
        for col in ("cloud_cover", "surface_pressure", "wind_direction_10m"):
            pd.testing.assert_series_equal(out[col], archive[col])
        assert out["relative_humidity_2m"].tolist() == [40.0] * 6
        # The archive itself is not touched.
        pd.testing.assert_frame_equal(archive, _archive(cloud_cover=[10, 20, 30, 40, 50, 60]))

    def test_hours_outside_the_cache_are_the_archive(self) -> None:
        archive = _archive(24, precipitation=np.linspace(0.0, 2.3, 24))
        rows = _whole_day(temperature_c=3.0, relative_humidity_pct=40.0, precipitation_mm=0.0)
        out = wr.merge_track_record(archive, _station("fuji", rows))
        pd.testing.assert_frame_equal(out.iloc[6:], archive.iloc[6:])
        assert len(out) == 24  # no station hour is added to the record

    def test_no_station_is_the_archive_bit_for_bit(self) -> None:
        archive = _archive()
        assert wr.merge_track_record(archive, None) is archive
        empty = _station("fuji", {})
        assert wr.merge_track_record(archive, empty) is archive


def _write_archive(root, track: str, frame: pd.DataFrame) -> None:
    d = weather_dir(root) / track
    d.mkdir(parents=True, exist_ok=True)
    pq.write_table(pa.Table.from_pandas(frame, preserve_index=False), d / "2026.parquet")


def _write_station(root, obs: amedas.TrackObservations) -> None:
    amedas.store_days(root, obs.station.amedas_no, [obs.table])


class TestLoader:
    def test_every_track_merged_and_the_stationless_as_written(self, tmp_path) -> None:
        _write_archive(tmp_path, "fuji", _archive())
        _write_archive(tmp_path, "minami", _archive(cloud_cover=[5.0] * 6))
        _write_station(tmp_path, _station("fuji", _whole_day(temperature_c=3.0)))
        got = wr.load_weather_record(tmp_path)
        assert list(got.columns) == ["track_canonical", *wr.RECORD_COLUMNS]
        fuji = got[got["track_canonical"] == "fuji"]
        assert fuji["temperature_2m"].tolist() == pytest.approx([3.0 - FUJI_LAPSE_K] * 6)
        minami = got[got["track_canonical"] == "minami"].drop(columns="track_canonical")
        written = pq.read_table(weather_dir(tmp_path) / "minami" / "2026.parquet").to_pandas()
        pd.testing.assert_frame_equal(minami.reset_index(drop=True), written)

    def test_given_stations_are_used(self, tmp_path) -> None:
        _write_archive(tmp_path, "fuji", _archive())
        _write_station(tmp_path, _station("fuji", _whole_day(temperature_c=3.0)))
        assert wr.load_weather_record(tmp_path, {})["temperature_2m"].tolist() == [12.0] * 6

    def test_nothing_to_read(self, tmp_path) -> None:
        got = wr.load_weather_record(tmp_path)
        assert got.empty and list(got.columns) == ["track_canonical", *wr.RECORD_COLUMNS]


# ---------------------------------------------------------------------------
# The readers: the fit's weather, the lap-sim's label and air
# ---------------------------------------------------------------------------


def _laps(track: str = "fuji") -> pd.DataFrame:
    """One session from 03:30 UTC, 45 minutes on track."""
    return pd.DataFrame(
        {
            "session_id": ["s1", "s1"],
            "lap_num": [1, 2],
            "track_canonical": [track, track],
            "session_start_utc": [pd.Timestamp(f"{DAY}T03:30:00Z")] * 2,
            "date": [dt.date(2026, 2, 25)] * 2,
            "on_track_s": [1200.0, 1500.0],
        }
    )


def _attach(root, laps: pd.DataFrame) -> pd.DataFrame:
    from motorsports_data_notebook.tire_model.warmup_table import (
        _attach_weather,
        _load_amedas,
        _load_weather,
    )

    return _attach_weather(laps.copy(), _load_weather(root), None, _load_amedas(root))


def _lapsim_label(root, laps: pd.DataFrame) -> dict[str, str]:
    from motorsports_data_notebook.tire_model.lapsim import geometry as geo

    sessions = laps.drop_duplicates("session_id")[
        ["session_id", "track_canonical", "session_start_utc", "date"]
    ]
    return geo.session_conditions(root, sessions, laps).to_dict()


DRIZZLE = [0.0, 0.0, 0.15, 0.15, 0.0, 0.0]  # a few tenths of a mm at 03:30 in the archive: dry
SHOWER = [0.0, 0.0, 0.0, 1.5, 1.5, 0.0]  # the store full during the run in the archive: wet


class TestReaders:
    def test_archive_rain_the_gauge_did_not_see_is_dry(self, tmp_path) -> None:
        _write_archive(tmp_path, "fuji", _archive(precipitation=SHOWER))
        before = _attach(tmp_path, _laps())
        assert set(before["condition"]) == {"wet"}
        _write_station(tmp_path, _station("fuji", _whole_day(precipitation_mm=0.0)))
        after = _attach(tmp_path, _laps())
        assert set(after["condition"]) == {"dry"}
        assert (after["track_wetness_run_max_mm"] == 0.0).all()
        assert _lapsim_label(tmp_path, _laps()) == {"s1": "dry"}

    def test_gauge_rain_the_archive_did_not_have_is_wet(self, tmp_path) -> None:
        _write_archive(tmp_path, "fuji", _archive())
        assert set(_attach(tmp_path, _laps())["condition"]) == {"dry"}
        rows = _whole_day(precipitation_mm=0.0)
        for t in _ten_minutes(f"{DAY}T03:10", f"{DAY}T04:00"):  # 3 mm in the hour of the run
            rows[t] = {"precipitation_mm": 0.5}
        _write_station(tmp_path, _station("fuji", rows))
        after = _attach(tmp_path, _laps())
        assert set(after["condition"]) == {"wet"}  # the film reaches WET_FILM_MM in the run
        assert _lapsim_label(tmp_path, _laps()) == {"s1": "wet"}

    def test_without_amedas_the_weather_is_the_archive(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_model.warmup_table import _load_weather

        archive = _archive(precipitation=SHOWER)
        _write_archive(tmp_path, "fuji", archive)
        got = _load_weather(tmp_path)
        cols = list(got.columns[1:])
        pd.testing.assert_frame_equal(got[cols], archive[cols])
        out = _attach(tmp_path, _laps())
        assert set(out["condition"]) == {"wet"}
        assert out["t_air_c"].tolist() == [12.0, 12.0]
        assert out["precipitation"].tolist() == pytest.approx([1.5, 1.5])

    def test_the_fit_and_the_lapsim_read_one_label(self, tmp_path) -> None:
        _write_archive(tmp_path, "fuji", _archive(precipitation=DRIZZLE))
        rows = _whole_day(precipitation_mm=0.0, relative_humidity_pct=99.0)
        for t in _ten_minutes(f"{DAY}T03:10", f"{DAY}T04:00"):  # 1.2 mm during the run: wet
            rows[t] = {"precipitation_mm": 0.2, "relative_humidity_pct": 99.0}
        _write_station(tmp_path, _station("fuji", rows))
        laps = pd.concat(
            [_laps(), _laps().assign(session_id="s2", track_canonical="minami")],
            ignore_index=True,
        )
        _write_archive(tmp_path, "minami", _archive(precipitation=DRIZZLE))
        fit = _attach(tmp_path, laps).drop_duplicates("session_id")
        assert _lapsim_label(tmp_path, laps) == dict(zip(fit["session_id"], fit["condition"]))
        # The gauge's shower makes Fuji wet; Minami, with no station, keeps the archive's dry.
        assert fit.set_index("session_id")["condition"].to_dict() == {"s1": "wet", "s2": "dry"}


class TestAirState:
    def _sessions(self) -> pd.DataFrame:
        return pd.DataFrame(
            {
                "session_id": ["a", "b"],
                "track_canonical": ["fuji", "fuji"],
                "session_start_utc": pd.to_datetime([f"{DAY}T01:10", f"{DAY}T03:05"], utc=True),
            }
        )

    def test_station_temperature_and_humidity_archive_pressure(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_model.lapsim import car as cm

        _write_archive(tmp_path, "fuji", _archive(surface_pressure=[940, 941, 942, 943, 944, 945]))
        rows = {
            f"{DAY}T01:00": {
                "temperature_c": 5.0,
                "relative_humidity_pct": 40.0,
                "pressure_station_hpa": 1000.0,  # never read: the station has no barometer
            },
            f"{DAY}T03:00": {"temperature_c": 6.0},  # no hygrometer that hour
        }
        _write_station(tmp_path, _station("fuji", rows))
        air = cm.air_state(tmp_path, self._sessions())
        a = cm.moist_air(np.float32(5.0 - FUJI_LAPSE_K), 941.0, 40.0)
        b = cm.moist_air(np.float32(6.0 - FUJI_LAPSE_K), 943.0, 90.0)
        for sid, want in (("a", a), ("b", b)):
            for k in ("rho", "cf", "t_c", "rh"):
                assert air.at[sid, k] == pytest.approx(want[k], rel=1e-6)

    def test_without_the_station_it_is_the_archive(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_model.lapsim import car as cm

        _write_archive(tmp_path, "fuji", _archive())
        air = cm.air_state(tmp_path, self._sessions())
        want = cm.moist_air(12.0, 940.0, 90.0)
        assert air.at["a", "rho"] == pytest.approx(want["rho"])
        assert air.at["a", "cf"] == pytest.approx(want["cf"])


class TestCacheKeys:
    def test_the_lap_index_follows_the_weather_record(self, tmp_path) -> None:
        from motorsports_data_notebook.tire_model.lapsim import geometry as geo
        from motorsports_data_notebook.tire_model.lapsim import samples as smp

        before = geo._index_signature(tmp_path)
        tables = smp._tables_signature(tmp_path, None, [])
        station = amedas_dir(tmp_path) / "50136"
        station.mkdir(parents=True)
        f = station / "2026.parquet"
        f.write_bytes(b"one")
        added = geo._index_signature(tmp_path)
        assert added != before
        assert smp._tables_signature(tmp_path, None, []) != tables  # the car tables follow
        f.write_bytes(b"other")
        os.utime(f, ns=(1, 1))
        assert geo._index_signature(tmp_path) not in (before, added)
        archived = geo._index_signature(tmp_path)
        _write_archive(tmp_path, "fuji", _archive())
        assert geo._index_signature(tmp_path) != archived

    def test_the_merge_code_keys_the_index_and_the_folds(self) -> None:
        from motorsports_data_notebook.tire_model.lapsim import geometry as geo
        from motorsports_data_notebook.tire_model.lapsim import pressure_gate as pg

        assert "weather_record.py" in geo._CONDITION_SOURCES
        assert "../tire_etl/amedas.py" in geo._CONDITION_SOURCES
        assert "weather_record.py" in pg._FIT_SOURCES
