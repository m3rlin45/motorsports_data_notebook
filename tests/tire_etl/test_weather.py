"""Tests for Open-Meteo client + caching."""

from __future__ import annotations

from datetime import date, timedelta
from pathlib import Path

import httpx
import pyarrow as pa
import pyarrow.parquet as pq
import pytest
import respx

from motorsports_data_notebook.tire_etl import weather


def _payload(start: date, end: date, temperature: float = 10.0, **nulls: bool) -> dict:
    """The archive's answer for ``start`` … ``end``: every hour, constant values."""
    times = []
    d = start
    while d <= end:
        times += [f"{d.isoformat()}T{h:02d}:00" for h in range(24)]
        d += timedelta(days=1)
    n = len(times)
    hourly: dict[str, list] = {"time": times}
    for var in weather._HOURLY_VARS:
        hourly[var] = [None if nulls.get(var) else 1.0] * n
    hourly["temperature_2m"] = [None if nulls.get("temperature_2m") else temperature] * n
    return {"hourly": hourly}


def _archive(temperature: float = 10.0, **nulls: bool):
    """A respx side effect answering each request for its own date range."""

    def answer(request: httpx.Request) -> httpx.Response:
        start = date.fromisoformat(request.url.params["start_date"])
        end = date.fromisoformat(request.url.params["end_date"])
        return httpx.Response(200, json=_payload(start, end, temperature, **nulls))

    return answer


def _ranges(route) -> list[tuple[str, str]]:
    return [
        (c.request.url.params["start_date"], c.request.url.params["end_date"]) for c in route.calls
    ]


def _cache(root: Path, track: str, year: int) -> pa.Table:
    return pq.read_table(root / "weather_hourly" / track / f"{year}.parquet")


def _fetch(root: Path, *days: date, track: str = "tsukuba_2000") -> dict[str, int] | None:
    return weather.fetch_for_track(track, list(days), dataset_root=root, pause_s=0.0)


def test_utc_days_cover_the_jst_day_and_the_two_before() -> None:
    # JST 2026-04-02 00:00 is 2026-04-01 15:00 UTC; JST 04-04 ends 04-04 15:00 UTC.
    assert weather.DAYS_BEFORE == 2
    want = {date(2026, 4, 1), date(2026, 4, 2), date(2026, 4, 3), date(2026, 4, 4)}
    assert weather.utc_days_for([date(2026, 4, 4)]) == want


@respx.mock
def test_fetch_for_track_writes_the_day_and_its_lead_in(tmp_path: Path) -> None:
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    counts = _fetch(tmp_path, date(2026, 4, 4))
    assert _ranges(route) == [("2026-04-01", "2026-04-04")]
    assert counts == dict(days=4, cached=0, requests=1, failed=0, added=96, filled=0, differing=0)
    tbl = _cache(tmp_path, "tsukuba_2000", 2026)
    assert tbl.schema == weather.SCHEMA
    ts = tbl.column("ts_utc").to_pylist()
    assert len(ts) == 96 and ts[0] == "2026-04-01T00:00" and ts[-1] == "2026-04-04T23:00"
    assert ts == sorted(ts)


@respx.mock
def test_complete_days_are_not_fetched_again(tmp_path: Path) -> None:
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    _fetch(tmp_path, date(2026, 4, 4))
    again = _fetch(tmp_path, date(2026, 4, 4))
    assert route.call_count == 1
    assert again is not None and again["cached"] == 4 and again["requests"] == 0


@respx.mock
def test_one_request_per_contiguous_run(tmp_path: Path) -> None:
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    # 04-04 and 04-06 overlap in their lead-ins; 04-20 is a run of its own.
    _fetch(tmp_path, date(2026, 4, 4), date(2026, 4, 6), date(2026, 4, 20))
    assert _ranges(route) == [("2026-04-01", "2026-04-06"), ("2026-04-17", "2026-04-20")]


@respx.mock
def test_a_track_day_after_a_hole_gets_its_lead_in(tmp_path: Path) -> None:
    """The cache's old holes: a later track day was fetched from 00:00 UTC
    of its own date, without the days before it."""
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    _fetch(tmp_path, date(2026, 4, 4))
    _fetch(tmp_path, date(2026, 4, 4), date(2026, 5, 10))
    assert _ranges(route)[-1] == ("2026-05-07", "2026-05-10")
    days = {t[:10] for t in _cache(tmp_path, "tsukuba_2000", 2026).column("ts_utc").to_pylist()}
    assert {"2026-05-07", "2026-05-08", "2026-05-09", "2026-05-10"} <= days


@respx.mock
def test_cached_rows_are_kept_and_differences_counted(tmp_path: Path) -> None:
    respx.get(weather._API_URL).mock(side_effect=_archive(temperature=10.0))
    _fetch(tmp_path, date(2026, 4, 3))  # 03-31 … 04-03
    before = _cache(tmp_path, "tsukuba_2000", 2026)
    # Drop one hour of 04-01: that day is incomplete, so it is fetched again.
    keep = pa.array([t != "2026-04-01T05:00" for t in before.column("ts_utc").to_pylist()])
    pq.write_table(
        before.filter(keep), tmp_path / "weather_hourly" / "tsukuba_2000" / "2026.parquet"
    )
    respx.get(weather._API_URL).mock(side_effect=_archive(temperature=11.5))
    counts = _fetch(tmp_path, date(2026, 4, 4))  # wants 04-01 … 04-04
    assert counts is not None
    assert counts["cached"] == 2 and counts["requests"] == 2  # 04-01, then 04-04
    assert counts["added"] == 25 and counts["differing"] == 23 and counts["filled"] == 0
    after = _cache(tmp_path, "tsukuba_2000", 2026).to_pandas().set_index("ts_utc")
    assert after.loc["2026-04-01T04:00", "temperature_2m"] == 10.0  # kept as cached
    assert after.loc["2026-04-01T05:00", "temperature_2m"] == 11.5  # the hour that was missing
    assert after.loc["2026-04-04T00:00", "temperature_2m"] == 11.5
    assert len(after) == 5 * 24


@respx.mock
def test_null_hours_are_fetched_again_and_filled(tmp_path: Path) -> None:
    respx.get(weather._API_URL).mock(side_effect=_archive(precipitation=True))
    _fetch(tmp_path, date(2026, 4, 4))  # the archive had no rain yet for these days
    respx.get(weather._API_URL).mock(side_effect=_archive())
    counts = _fetch(tmp_path, date(2026, 4, 4))
    assert counts is not None and counts["cached"] == 0
    assert counts["filled"] == 96 and counts["added"] == 0 and counts["differing"] == 0
    rain = _cache(tmp_path, "tsukuba_2000", 2026).column("precipitation").to_pylist()
    assert rain == [1.0] * 96


@respx.mock
def test_days_go_to_the_file_of_their_utc_year(tmp_path: Path) -> None:
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    _fetch(tmp_path, date(2026, 1, 1))
    assert _ranges(route) == [("2025-12-29", "2026-01-01")]
    old = _cache(tmp_path, "tsukuba_2000", 2025).column("ts_utc").to_pylist()
    new = _cache(tmp_path, "tsukuba_2000", 2026).column("ts_utc").to_pylist()
    assert len(old) == 72 and all(t.startswith("2025-12-") for t in old)
    assert len(new) == 24 and all(t.startswith("2026-01-01") for t in new)
    again = _fetch(tmp_path, date(2026, 1, 1))
    assert again is not None and again["requests"] == 0


@respx.mock
def test_a_failed_request_is_counted_and_writes_nothing(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    respx.get(weather._API_URL).mock(return_value=httpx.Response(500))
    counts = _fetch(tmp_path, date(2026, 4, 4))
    assert counts is not None and counts["failed"] == 1 and counts["added"] == 0
    assert not (tmp_path / "weather_hourly" / "tsukuba_2000").exists()
    assert "Open-Meteo fetch failed" in caplog.text


@respx.mock
def test_unknown_track_skipped(tmp_path: Path) -> None:
    route = respx.get(weather._API_URL).mock(side_effect=_archive())
    assert _fetch(tmp_path, date(2026, 4, 4), track="nonexistent") is None
    assert route.call_count == 0
    assert not (tmp_path / "weather_hourly" / "nonexistent").exists()


@respx.mock
def test_run_enrich_weather_sums_the_tracks(tmp_path: Path) -> None:
    respx.get(weather._API_URL).mock(side_effect=_archive())
    sessions = pa.table(
        {
            "track_canonical": ["fuji", "fuji", "suzuka", None, "nowhere"],
            "date": [date(2026, 4, 4), date(2026, 4, 5), date(2026, 6, 1), date(2026, 1, 1), None],
        }
    )
    got = weather.run_enrich_weather(sessions, dataset_root=tmp_path, pause_s=0.0)
    assert got["tracks"] == 2 and got["dates"] == 3
    assert got["days"] == 5 + 4 and got["requests"] == 2 and got["added"] == 9 * 24
