"""Tests for the JMA AMeDAS 10-minute client, parser, cache and loader."""

from __future__ import annotations

import logging
import re
from datetime import date
from pathlib import Path
from urllib.parse import parse_qs, urlparse

import httpx
import numpy as np
import pyarrow as pa
import pyarrow.parquet as pq
import pytest
import respx

from motorsports_data_notebook.tire_etl import amedas

FIXTURES = Path(__file__).parent / "fixtures" / "amedas"
A1 = FIXTURES / "10min_a1_shimotsuma_2025-10-26.html"
S1 = FIXTURES / "10min_s1_tsu_2026-10-02.html"
TODAY = date(2026, 12, 11)


def _rows(tbl: pa.Table) -> dict[str, dict]:
    return {r["ts_utc"]: r for r in tbl.to_pylist()}


def _full_day_page(n_rows: int = amedas.ROWS_PER_DAY) -> str:
    """The a1 fixture's page with ``n_rows`` generated rows (00:10 onwards)."""
    html = A1.read_text(encoding="utf-8")
    first = html.index('<tr class="mtx" style="text-align:right;">')
    end = html.index("</table>", first)
    rows = []
    for i in range(1, n_rows + 1):
        hm = f"{i * 10 // 60:02d}:{i * 10 % 60:02d}"
        cells = [hm, "0.0", f"{10 + i / 100:.1f}", "70", "1.0", "北", "2.0", "北", ""]
        rows.append(
            '<tr class="mtx" style="text-align:right;">'
            + "".join(f"<td>{c}</td>" for c in cells)
            + "</tr>"
        )
    return html[:first] + "\n".join(rows) + "\n" + html[end:]


def _day_of(request: httpx.Request) -> date:
    q = parse_qs(urlparse(str(request.url)).query)
    return date(int(q["year"][0]), int(q["month"][0]), int(q["day"][0]))


def _a1_route() -> respx.Route:
    return respx.get(url__startswith=amedas.PAGE_URL.format(kind="a"))


# ---------------------------------------------------------------------------
# Parsing
# ---------------------------------------------------------------------------


class TestParseDayPage:
    def test_a1_page(self) -> None:
        tbl = amedas.parse_day_page(A1.read_text(encoding="utf-8"), date(2025, 10, 26))
        assert tbl.schema == amedas.SCHEMA
        assert len(tbl) == 6
        r = _rows(tbl)["2025-10-25T15:10"]  # 00:10 JST
        assert r["precipitation_mm"] == 0.0
        assert r["temperature_c"] == pytest.approx(13.3)
        assert r["relative_humidity_pct"] == 98.0
        assert r["wind_speed_ms"] == pytest.approx(2.8)
        assert r["wind_direction_deg"] == 292.5  # 西北西
        assert r["gust_speed_ms"] == pytest.approx(4.7)
        assert r["sunshine_min"] is None  # blank at night
        assert r["pressure_station_hpa"] is None and r["pressure_sea_hpa"] is None

    def test_s1_page(self) -> None:
        tbl = amedas.parse_day_page(S1.read_text(encoding="utf-8"), date(2026, 10, 2))
        assert len(tbl) == 4
        r = _rows(tbl)["2026-10-01T15:10"]
        assert r["pressure_station_hpa"] == pytest.approx(1010.6)
        assert r["pressure_sea_hpa"] == pytest.approx(1012.7)
        assert r["precipitation_mm"] == 0.0  # "--" at a staffed station
        assert r["temperature_c"] == pytest.approx(22.5)
        assert r["relative_humidity_pct"] == 70.0
        assert r["wind_speed_ms"] == pytest.approx(3.3)
        assert r["wind_direction_deg"] == 270.0
        assert r["gust_speed_ms"] == pytest.approx(4.5)
        assert r["gust_direction_deg"] == 270.0

    def test_24_00_row_and_jst_to_utc(self) -> None:
        tbl = amedas.parse_day_page(A1.read_text(encoding="utf-8"), date(2025, 10, 26))
        ts = tbl.column("ts_utc").to_pylist()
        assert ts == sorted(ts)
        assert ts[0] == "2025-10-25T15:10"  # 00:10 JST on the 26th
        assert ts[-1] == "2025-10-26T15:00"  # 24:00 JST = 27th 00:00 JST
        assert {amedas.jst_day(t) for t in ts} == {date(2025, 10, 26)}
        assert _rows(tbl)["2025-10-26T15:00"]["temperature_c"] == pytest.approx(15.8)

    def test_quality_marks_a1(self) -> None:
        r = _rows(amedas.parse_day_page(A1.read_text(encoding="utf-8"), date(2025, 10, 26)))
        q = r["2025-10-25T17:30"]  # 02:30 JST: real ")" cells
        assert q["wind_speed_ms"] == pytest.approx(1.4)
        assert q["wind_direction_deg"] == 315.0
        assert q["gust_direction_deg"] == 337.5
        assert q["precipitation_mm"] == pytest.approx(0.5)
        noon = r["2025-10-26T03:00"]  # 12:00 JST
        assert noon["temperature_c"] == pytest.approx(18.2)  # "18.2 ]" kept
        assert noon["relative_humidity_pct"] is None  # "×"
        assert noon["wind_direction_deg"] == 0.0  # 静穏 (calm)
        assert noon["gust_direction_deg"] == 337.5
        assert noon["sunshine_min"] == 0.0
        after = r["2025-10-26T03:10"]
        assert after["temperature_c"] is None  # "///"
        assert after["relative_humidity_pct"] is None  # "#"
        assert after["sunshine_min"] == 7.0  # "7 ]"
        assert r["2025-10-26T15:00"]["gust_direction_deg"] == 360.0  # 北

    def test_quality_marks_s1(self) -> None:
        r = _rows(amedas.parse_day_page(S1.read_text(encoding="utf-8"), date(2026, 10, 2)))
        noon = r["2026-10-02T03:00"]
        assert noon["pressure_station_hpa"] == pytest.approx(1009.1)  # ")" kept
        assert noon["precipitation_mm"] == pytest.approx(0.5)
        assert noon["temperature_c"] is None  # "#"
        assert noon["sunshine_min"] is None  # "///"
        late = r["2026-10-02T08:10"]  # 17:10 JST
        assert late["wind_speed_ms"] is None and late["wind_direction_deg"] is None  # "×"
        assert late["gust_speed_ms"] == pytest.approx(11.7)  # "]" kept
        assert late["gust_direction_deg"] == 292.5
        assert late["sunshine_min"] == 7.0
        assert late["precipitation_mm"] == 0.0

    @pytest.mark.parametrize(
        ("text", "column", "expected"),
        [
            ("12.3", "temperature_c", 12.3),
            ("12.3 )", "temperature_c", 12.3),
            ("12.3 ]", "temperature_c", 12.3),
            ("12.3)", "temperature_c", 12.3),
            ("×", "temperature_c", None),
            ("///", "temperature_c", None),
            ("12.3 #", "temperature_c", None),
            ("#", "relative_humidity_pct", None),
            ("--", "precipitation_mm", 0.0),
            ("", "sunshine_min", None),
            ("北", "wind_direction_deg", 360.0),
            ("東 )", "gust_direction_deg", 90.0),
            ("静穏", "wind_direction_deg", 0.0),
        ],
    )
    def test_parse_cell(self, text: str, column: str, expected: float | None) -> None:
        got = amedas.parse_cell(text, column)
        assert got == (pytest.approx(expected) if expected is not None else None)

    @pytest.mark.parametrize(
        ("text", "column"), [("--", "temperature_c"), ("北x", "wind_direction_deg")]
    )
    def test_parse_cell_unknown(self, text: str, column: str) -> None:
        with pytest.raises(ValueError):
            amedas.parse_cell(text, column)

    def test_unknown_cell_is_null_with_warning(self, caplog: pytest.LogCaptureFixture) -> None:
        html = A1.read_text(encoding="utf-8").replace(">13.3<", ">?<", 1)
        with caplog.at_level(logging.WARNING):
            tbl = amedas.parse_day_page(html, date(2025, 10, 26))
        assert _rows(tbl)["2025-10-25T15:10"]["temperature_c"] is None
        assert "unrecognised" in caplog.text

    def test_columns_found_by_header_not_position(self) -> None:
        """Swap the a1 page's 気温 and 相対湿度 columns, header and cells alike."""
        html = A1.read_text(encoding="utf-8")
        html = html.replace("気温<br>(℃)", "TMP").replace("相対湿度<br>(％)", "気温<br>(℃)")
        html = html.replace("TMP", "相対湿度<br>(％)")

        def swap(m: re.Match[str]) -> str:
            cells = re.findall(r"<td[^>]*>.*?</td>", m.group(0))
            cells[2], cells[3] = cells[3], cells[2]
            return '<tr class="mtx" style="text-align:right;">' + "".join(cells) + "</tr>"

        html = re.sub(r'<tr class="mtx" style="text-align:right;">.*?</tr>', swap, html)
        r = _rows(amedas.parse_day_page(html, date(2025, 10, 26)))["2025-10-25T15:10"]
        assert r["temperature_c"] == pytest.approx(13.3)
        assert r["relative_humidity_pct"] == 98.0

    @pytest.mark.parametrize("bad", ["00:00", "24:10", "12:05", "noon"])
    def test_time_cell_outside_the_day(self, bad: str) -> None:
        html = A1.read_text(encoding="utf-8").replace(">00:10<", f">{bad}<", 1)
        with pytest.raises(amedas.AmedasParseError):
            amedas.parse_day_page(html, date(2025, 10, 26))

    def test_page_without_table(self) -> None:
        with pytest.raises(amedas.AmedasParseError):
            amedas.parse_day_page("<html><body><p>no data</p></body></html>", date(2026, 1, 1))

    def test_page_without_temperature(self) -> None:
        html = A1.read_text(encoding="utf-8").replace("気温", "気X")
        with pytest.raises(amedas.AmedasParseError):
            amedas.parse_day_page(html, date(2025, 10, 26))


# ---------------------------------------------------------------------------
# Registry
# ---------------------------------------------------------------------------


def test_station_for_track_and_url() -> None:
    ts = amedas.station_for_track("fuji")
    assert ts is not None
    assert ts.station.amedas_no == "50136" and ts.station.altitude_m == 472.0
    assert ts.circuit_altitude_m == 570.0
    assert amedas.station_for_track("minami") is None
    assert amedas.page_url(ts.station, date(2026, 4, 4)) == (
        "https://www.data.jma.go.jp/stats/etrn/view/10min_a1.php"
        "?prec_no=50&block_no=0441&year=2026&month=4&day=4&view="
    )


# ---------------------------------------------------------------------------
# Fetching and the cache
# ---------------------------------------------------------------------------


@respx.mock
def test_fetch_writes_cache_and_skips_covered_days(tmp_path: Path) -> None:
    route = _a1_route().mock(return_value=httpx.Response(200, text=_full_day_page()))
    counts = amedas.fetch_for_track(
        "tsukuba_2000", [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=0
    )
    assert route.call_count == 3
    assert counts is not None and counts["fetched"] == 3 and counts["failed"] == 0

    out = tmp_path / "weather_amedas_10min" / "40281" / "2026.parquet"
    tbl = pq.read_table(out)
    assert tbl.schema.remove_metadata() == amedas.SCHEMA
    assert tbl.schema.metadata[b"amedas.station"] == b"40281"
    assert len(tbl) == 3 * 144
    ts = tbl.column("ts_utc").to_pylist()
    assert ts == sorted(ts) and len(set(ts)) == len(ts)
    assert ts[0] == "2026-04-01T15:10" and ts[-1] == "2026-04-04T15:00"

    again = amedas.fetch_for_track(
        "tsukuba_2000", [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=0
    )
    assert route.call_count == 3  # all three days complete: nothing requested
    assert again is not None and again["cached"] == 3


@respx.mock
def test_two_days_before_and_year_boundary(tmp_path: Path) -> None:
    route = _a1_route().mock(return_value=httpx.Response(200, text=_full_day_page()))
    amedas.fetch_for_track(
        "tsukuba_2000", [date(2026, 1, 1)], dataset_root=tmp_path, today=TODAY, pause_s=0
    )
    asked = sorted(_day_of(c.request) for c in route.calls)
    assert asked == [date(2025, 12, 30), date(2025, 12, 31), date(2026, 1, 1)]
    st = tmp_path / "weather_amedas_10min" / "40281"
    assert len(pq.read_table(st / "2025.parquet")) == 2 * 144
    jan1 = pq.read_table(st / "2026.parquet").column("ts_utc").to_pylist()
    assert len(jan1) == 144
    assert jan1[0] == "2025-12-31T15:10"  # the JST day's file, not the UTC year's


@respx.mock
def test_today_and_future_not_requested(tmp_path: Path) -> None:
    route = _a1_route().mock(return_value=httpx.Response(200, text=_full_day_page()))
    counts = amedas.fetch_for_track(
        "tsukuba_2000", [date(2026, 12, 12)], dataset_root=tmp_path, today=TODAY, pause_s=0
    )
    assert [_day_of(c.request) for c in route.calls] == [date(2026, 12, 10)]
    assert counts is not None and counts["skipped"] == 2


@respx.mock
def test_incomplete_day_is_stored_and_fetched_again(tmp_path: Path) -> None:
    route = _a1_route().mock(return_value=httpx.Response(200, text=_full_day_page(100)))
    st = amedas.STATIONS["40281"]
    counts = amedas.fetch_station_days(
        st, [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=0
    )
    assert counts["incomplete"] == 1
    route.mock(return_value=httpx.Response(200, text=_full_day_page()))
    amedas.fetch_station_days(st, [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=0)
    assert route.call_count == 2
    tbl = amedas.load_station_observations(tmp_path, "40281")
    assert len(tbl) == 144


def test_refetched_rows_replace_cached_ones(tmp_path: Path) -> None:
    day = date(2025, 10, 26)
    old = amedas.parse_day_page(A1.read_text(encoding="utf-8"), day)
    html = A1.read_text(encoding="utf-8").replace(">13.3<", ">14.0<", 1)
    amedas.store_days(tmp_path, "40281", [old])
    amedas.store_days(tmp_path, "40281", [amedas.parse_day_page(html, day)])
    tbl = amedas.load_station_observations(tmp_path, "40281")
    assert len(tbl) == 6
    assert _rows(tbl)["2025-10-25T15:10"]["temperature_c"] == pytest.approx(14.0)


@respx.mock
def test_unknown_and_unmapped_track(tmp_path: Path, caplog: pytest.LogCaptureFixture) -> None:
    route = respx.get(url__startswith="https://www.data.jma.go.jp/").mock(
        return_value=httpx.Response(200, text=_full_day_page())
    )
    with caplog.at_level(logging.INFO):
        assert (
            amedas.fetch_for_track("nonexistent", [date(2026, 4, 4)], dataset_root=tmp_path) is None
        )
        assert amedas.fetch_for_track("minami", [date(2026, 4, 4)], dataset_root=tmp_path) is None
    assert route.call_count == 0
    assert not (tmp_path / "weather_amedas_10min").exists()
    assert "unknown track nonexistent" in caplog.text
    assert "no AMeDAS station assigned to minami" in caplog.text


@respx.mock
def test_failed_request_warns_and_continues(
    tmp_path: Path, caplog: pytest.LogCaptureFixture
) -> None:
    def respond(request: httpx.Request) -> httpx.Response:
        if _day_of(request) == date(2026, 4, 3):
            return httpx.Response(502)
        return httpx.Response(200, text=_full_day_page())

    route = _a1_route().mock(side_effect=respond)
    with caplog.at_level(logging.WARNING):
        counts = amedas.fetch_for_track(
            "tsukuba_2000", [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=0
        )
    assert counts is not None and counts["failed"] == 1 and counts["fetched"] == 2
    assert route.call_count == 2 + 3  # the failing day: first attempt and two retries
    assert "failed after 3 attempts" in caplog.text
    days = {
        amedas.jst_day(t)
        for t in amedas.load_station_observations(tmp_path, "40281")["ts_utc"].to_pylist()
    }
    assert days == {date(2026, 4, 2), date(2026, 4, 4)}


@respx.mock
def test_unreadable_page_warns(tmp_path: Path, caplog: pytest.LogCaptureFixture) -> None:
    _a1_route().mock(return_value=httpx.Response(200, text="<html>メンテナンス中</html>"))
    with caplog.at_level(logging.WARNING):
        counts = amedas.fetch_station_days(
            amedas.STATIONS["40281"],
            [date(2026, 4, 4)],
            dataset_root=tmp_path,
            today=TODAY,
            pause_s=0,
        )
    assert counts["failed"] == 1
    assert "page not read" in caplog.text


@respx.mock
def test_run_enrich_amedas(tmp_path: Path) -> None:
    route = respx.get(url__startswith="https://www.data.jma.go.jp/").mock(
        return_value=httpx.Response(200, text=_full_day_page())
    )
    sessions = pa.table(
        {
            "track_canonical": ["tsukuba_2000", "tsukuba_2000", "fuji", "minami", None],
            "date": [date(2026, 4, 4), date(2026, 4, 5), date(2026, 4, 4), date(2026, 4, 4), None],
        }
    )
    counts = amedas.run_enrich_amedas(sessions, dataset_root=tmp_path, today=TODAY, pause_s=0)
    assert counts["tracks"] == 2 and counts["unmapped"] == 1
    assert counts["days"] == 4 + 3 and counts["fetched"] == 7
    assert route.call_count == 7
    assert (tmp_path / "weather_amedas_10min" / "50136" / "2026.parquet").exists()


# ---------------------------------------------------------------------------
# Loading
# ---------------------------------------------------------------------------


def test_load_track_observations(tmp_path: Path) -> None:
    amedas.store_days(
        tmp_path,
        "50136",
        [amedas.parse_day_page(A1.read_text(encoding="utf-8"), date(2025, 10, 26))],
    )
    obs = amedas.load_track_observations(tmp_path, "fuji")
    assert obs is not None
    assert obs.station.name_en == "Gotemba"
    assert obs.station_altitude_m == 472.0 and obs.circuit_altitude_m == 570.0
    assert len(obs.table) == 6 and obs.table.schema == amedas.SCHEMA

    empty = amedas.load_track_observations(tmp_path, "suzuka")
    assert empty is not None and len(empty.table) == 0
    assert amedas.load_track_observations(tmp_path, "minami") is None

    ts = amedas.utc_timestamps(obs.table)
    assert ts.type == pa.timestamp("s", tz="UTC")
    assert ts[0].as_py().isoformat() == "2025-10-25T15:10:00+00:00"


def test_temperature_at_altitude() -> None:
    assert amedas.temperature_at_altitude(10.0, 472.0, 570.0) == pytest.approx(10.0 - 0.637)
    assert amedas.temperature_at_altitude(10.0, 70.0, 45.0) == pytest.approx(10.1625)
    assert amedas.temperature_at_altitude(10.0, 0.0, 1000.0, lapse_k_per_km=5.0) == 5.0


@respx.mock
def test_requests_are_paused_and_plain(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    slept: list[float] = []
    monkeypatch.setattr(amedas.time, "sleep", slept.append)
    monkeypatch.setattr(amedas, "_throttle", amedas._Throttle())
    route = _a1_route().mock(return_value=httpx.Response(200, text=_full_day_page()))
    amedas.fetch_for_track(
        "tsukuba_2000", [date(2026, 4, 4)], dataset_root=tmp_path, today=TODAY, pause_s=1.0
    )
    assert route.call_count == 3
    assert len(slept) == 2 and all(0.5 < s <= 1.0 for s in slept)  # between requests
    ua = route.calls[0].request.headers["User-Agent"]
    assert ua.startswith("Mozilla/5.0") and "@" not in ua


class TestInterpolateBracketed:
    T = np.array([0.0, 600.0, 1200.0, 1800.0])
    V = np.array([10.0, 11.0, np.nan, 13.0])

    def test_between_and_on_stamps(self) -> None:
        got = amedas.interpolate_bracketed(self.T, self.V, np.array([0.0, 300.0, 600.0]))
        assert got.tolist() == pytest.approx([10.0, 10.5, 11.0])

    def test_nulls_are_skipped_and_the_bracket_is_per_side(self) -> None:
        # 1500 s: the readings either side are 600 s (11) and 1800 s (13), 900 / 300 s away.
        got = amedas.interpolate_bracketed(self.T, self.V, np.array([1500.0]))
        assert got[0] == pytest.approx(11.0 + 2.0 * 900.0 / 1200.0)
        tight = amedas.interpolate_bracketed(self.T, self.V, np.array([1500.0]), max_gap_s=600.0)
        assert np.isnan(tight[0])  # the reading before is 900 s away

    def test_outside_or_unbracketed_is_nan(self) -> None:
        got = amedas.interpolate_bracketed(
            self.T, self.V, np.array([-1.0, 1801.0, np.nan]), max_gap_s=1800.0
        )
        assert np.isnan(got).all()
        exact = amedas.interpolate_bracketed(
            np.array([0.0, 3600.0]), np.array([1.0, 3.0]), np.array([1800.0]), max_gap_s=1800.0
        )
        assert exact[0] == pytest.approx(2.0)  # 30 min each side is still covered
        assert np.isnan(amedas.interpolate_bracketed(np.array([]), np.array([]), np.array([5.0])))[
            0
        ]

    def test_circuit_air_temperature(self, tmp_path: Path) -> None:
        amedas.store_days(
            tmp_path,
            "50136",
            [amedas.parse_day_page(A1.read_text(encoding="utf-8"), date(2025, 10, 26))],
        )
        obs = amedas.load_track_observations(tmp_path, "fuji")
        assert obs is not None
        stamp = amedas.utc_timestamps(obs.table)[0].as_py().timestamp()  # 13.3 °C
        got = amedas.circuit_air_temperature(obs, np.array([stamp, stamp + 3600.0 * 5]))
        assert got[0] == pytest.approx(13.3 - 6.5 * (570.0 - 472.0) / 1000.0, abs=1e-5)
        assert np.isnan(got[1])  # the trimmed page has no readings around 20:10 UTC
        empty = amedas.load_track_observations(tmp_path, "suzuka")
        assert empty is not None
        assert np.isnan(amedas.circuit_air_temperature(empty, np.array([stamp]))).all()
