"""JMA AMeDAS 10-minute observations with a per-(station, year) cache.

Source: 気象庁 過去の気象データ検索, the 10-minute pages
  https://www.data.jma.go.jp/stats/etrn/view/10min_a1.php  (AMeDAS stations)
  https://www.data.jma.go.jp/stats/etrn/view/10min_s1.php  (staffed stations)

出典：気象庁ホームページ (https://www.data.jma.go.jp/stats/etrn/). JMA's web
content may be reused with this attribution.

One page is one station and one JST calendar day: 144 rows stamped at the END
of each 10-minute interval, "00:10" ... "24:00" (24:00 is the next day's
00:00). The cache stores what the page says, at that step: no interpolation,
no resampling, no altitude correction. Those are the consumer's, at training
time (:func:`temperature_at_altitude` is the lapse-rate step, unapplied).

Like :mod:`.weather` this is enrichment, not the extractor: it reads only the
sessions table's ``(track_canonical, date)`` pairs.
"""

from __future__ import annotations

import logging
import re
import time
from collections import Counter
from dataclasses import dataclass, field
from datetime import date as _date
from datetime import datetime, timedelta, timezone
from html.parser import HTMLParser
from pathlib import Path
from typing import Iterable, TypeVar

import httpx
import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from .paths import amedas_dir, default_dataset_root, sessions_dir
from .tracks import get_track
from .weather import DAYS_BEFORE  # the same lead-in as the hourly archive's cache

logger = logging.getLogger(__name__)

_Temp = TypeVar("_Temp", float, np.ndarray)

PAGE_URL = "https://www.data.jma.go.jp/stats/etrn/view/10min_{kind}1.php"
SOURCE_LINE = "出典：気象庁ホームページ (https://www.data.jma.go.jp/stats/etrn/)"

# A plain browser User-Agent; nothing about the user or the project.
_USER_AGENT = (
    "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) "
    "Chrome/120.0 Safari/537.36"
)
_TIMEOUT_S = 30.0
_RETRIES = 2  # after the first attempt
REQUEST_PAUSE_S = 1.0  # between any two requests to JMA
_RETRY_PAUSE_FACTOR = 5.0  # a retry waits this many pauses

JST = timezone(timedelta(hours=9), "JST")  # JMA's clock; Japan keeps no DST
ROWS_PER_DAY = 144
LAPSE_RATE_K_PER_KM = 6.5
# A reading counts for an instant only within this of it (one on each side).
AIR_BRACKET_S = 1800.0
_STEP = timedelta(minutes=10)
_TS_FORMAT = "%Y-%m-%dT%H:%M"  # as weather_hourly's ts_utc

# Every station's file has every column; a station without an instrument (an
# AMeDAS station has no barometer, Hitachi-Omiya no hygrometer) has nulls.
SCHEMA = pa.schema(
    [
        ("ts_utc", pa.string()),  # END of the 10-minute interval, UTC
        ("temperature_c", pa.float32()),
        ("relative_humidity_pct", pa.float32()),
        ("precipitation_mm", pa.float32()),  # sum over the interval
        ("wind_speed_ms", pa.float32()),  # 10-minute mean
        ("wind_direction_deg", pa.float32()),  # from; 16 points; 360 north, 0 calm
        ("gust_speed_ms", pa.float32()),  # maximum instantaneous in the interval
        ("gust_direction_deg", pa.float32()),
        ("sunshine_min", pa.float32()),  # minutes of sunshine in the interval
        ("pressure_station_hpa", pa.float32()),  # staffed stations only
        ("pressure_sea_hpa", pa.float32()),  # staffed stations only
    ]
)
_VALUE_COLUMNS = SCHEMA.names[1:]
_DIRECTION_COLUMNS = {"wind_direction_deg", "gust_direction_deg"}

# 16-point compass as JMA writes it, to degrees from which the wind blows.
# North is 360 and calm (静穏) is 0, the meteorological convention, so that
# the column keeps what the page says.
_DIRECTIONS: dict[str, float] = {
    name: 22.5 * (i + 1)
    for i, name in enumerate(
        [
            "北北東",
            "北東",
            "東北東",
            "東",
            "東南東",
            "南東",
            "南南東",
            "南",
            "南南西",
            "南西",
            "西南西",
            "西",
            "西北西",
            "北西",
            "北北西",
            "北",
        ]
    )
}
_DIRECTIONS["静穏"] = 0.0


# ---------------------------------------------------------------------------
# Registry
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class Station:
    """One JMA station as the etrn pages address it."""

    amedas_no: str  # AMeDAS station number; the cache directory name
    name: str  # as the page's heading writes it
    name_en: str
    prec_no: int  # etrn prefecture/region number
    block_no: str  # etrn block number, zero-padded as JMA writes it
    kind: str  # "a": AMeDAS (10min_a1.php); "s": staffed (10min_s1.php)
    altitude_m: float  # station altitude above sea level


@dataclass(frozen=True)
class TrackStation:
    """The station that serves a circuit, and the circuit's altitude."""

    track_canonical: str
    station: Station
    circuit_altitude_m: float  # approximate, above sea level (not the GPS height)


STATIONS: dict[str, Station] = {
    s.amedas_no: s
    for s in (
        Station("40281", "下妻", "Shimotsuma", 40, "0322", "a", 20.0),
        Station("45291", "牛久", "Ushiku", 45, "1238", "a", 30.0),
        Station("50136", "御殿場", "Gotemba", 50, "0441", "a", 472.0),
        Station("53091", "亀山", "Kameyama", 53, "0503", "a", 70.0),
        Station("40091", "常陸大宮", "Hitachi-Omiya", 40, "1331", "a", 95.0),
    )
}

# track_canonical -> (nearest station's AMeDAS number, circuit altitude m).
# A track of tracks.py that is not here (minami, marutai) has no station.
_TRACK_STATIONS: dict[str, tuple[str, float]] = {
    "tsukuba_2000": ("40281", 24.0),
    "sodegaura": ("45291", 98.0),
    "fuji": ("50136", 570.0),
    "suzuka": ("53091", 45.0),
    "motegi": ("40091", 155.0),
}


def mapped_tracks() -> list[str]:
    """The tracks that have a station assigned."""
    return sorted(_TRACK_STATIONS)


def station_for_track(track_canonical: str) -> TrackStation | None:
    """The primary station of a circuit, or None where none is assigned."""
    entry = _TRACK_STATIONS.get(track_canonical)
    if entry is None:
        return None
    amedas_no, circuit_alt = entry
    return TrackStation(track_canonical, STATIONS[amedas_no], circuit_alt)


def page_url(station: Station, day: _date) -> str:
    """URL of the 10-minute page of ``station`` for the JST date ``day``."""
    return (
        PAGE_URL.format(kind=station.kind)
        + f"?prec_no={station.prec_no}&block_no={station.block_no}"
        + f"&year={day.year}&month={day.month}&day={day.day}&view="
    )


# ---------------------------------------------------------------------------
# Parsing
# ---------------------------------------------------------------------------


class AmedasParseError(ValueError):
    """The page holds no 10-minute table this parser can read."""


@dataclass
class _Cell:
    tag: str
    rowspan: int
    colspan: int
    parts: list[str] = field(default_factory=list)

    @property
    def text(self) -> str:
        return "".join(self.parts).strip()


@dataclass
class _Table:
    rows: list[list[_Cell]] = field(default_factory=list)
    row: list[_Cell] | None = None
    cell: _Cell | None = None

    def close_cell(self) -> None:
        if self.cell is not None and self.row is not None:
            self.row.append(self.cell)
        self.cell = None

    def close_row(self) -> None:
        self.close_cell()
        if self.row is not None:
            self.rows.append(self.row)
        self.row = None


class _TablesParser(HTMLParser):
    """Collects every table's rows of cells (nested tables apart)."""

    def __init__(self) -> None:
        super().__init__(convert_charrefs=True)
        self.tables: list[_Table] = []
        self._open: list[_Table] = []

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        if tag == "table":
            self._open.append(_Table())
            return
        if not self._open:
            return
        t = self._open[-1]
        if tag == "tr":
            t.close_row()
            t.row = []
        elif tag in ("td", "th"):
            t.close_cell()
            if t.row is None:
                t.row = []
            a = dict(attrs)
            t.cell = _Cell(tag, _span(a.get("rowspan")), _span(a.get("colspan")))

    def handle_endtag(self, tag: str) -> None:
        if not self._open:
            return
        t = self._open[-1]
        if tag == "table":
            t.close_row()
            self.tables.append(self._open.pop())
        elif tag == "tr":
            t.close_row()
        elif tag in ("td", "th"):
            t.close_cell()

    def handle_data(self, data: str) -> None:
        if self._open and self._open[-1].cell is not None:
            self._open[-1].cell.parts.append(data)


def _span(v: str | None) -> int:
    try:
        return max(1, int(v)) if v else 1
    except ValueError:
        return 1


def _header_paths(rows: list[list[_Cell]]) -> list[tuple[str, ...]]:
    """Each column's header labels from top to bottom, spans expanded."""
    grid: dict[tuple[int, int], _Cell] = {}
    for r, row in enumerate(rows):
        c = 0
        for cell in row:
            while (r, c) in grid:
                c += 1
            for dr in range(cell.rowspan):
                for dc in range(cell.colspan):
                    grid[(r + dr, c + dc)] = cell
            c += cell.colspan
    n_cols = max((c for _, c in grid), default=-1) + 1
    paths = []
    for c in range(n_cols):
        labels: list[str] = []
        seen: list[_Cell] = []
        for r in range(len(rows)):
            above = grid.get((r, c))
            if above is not None and not any(above is s for s in seen):
                seen.append(above)
                labels.append(re.sub(r"\s+", "", above.text))
        paths.append(tuple(labels))
    return paths


def _column_keys(paths: list[tuple[str, ...]]) -> list[str | None]:
    """Name each column by its header text, never by its position.

    A direction column (leaf label 風向) belongs to the speed column before
    it: on an ``a1`` page both sit under 平均 / 最大瞬間, on an ``s1`` page
    the direction follows its speed at the same level.
    """
    keys: list[str | None] = []
    last_speed: str | None = None
    for path in paths:
        joined = "/".join(path)
        leaf = path[-1] if path else ""
        key: str | None = None
        if "時分" in joined:
            key = "time"
        elif "気圧" in joined and "現地" in joined:
            key = "pressure_station_hpa"
        elif "気圧" in joined and "海面" in joined:
            key = "pressure_sea_hpa"
        elif "降水量" in joined:
            key = "precipitation_mm"
        elif "気温" in joined:
            key = "temperature_c"
        elif "湿度" in joined:
            key = "relative_humidity_pct"
        elif "日照" in joined:
            key = "sunshine_min"
        elif "風" in joined:
            if leaf.startswith("風向"):
                if last_speed is None:
                    raise AmedasParseError(f"a 風向 column before any wind speed: {paths}")
                key = {
                    "wind_speed_ms": "wind_direction_deg",
                    "gust_speed_ms": "gust_direction_deg",
                }[last_speed]
            elif "平均" in joined:
                key = last_speed = "wind_speed_ms"
            elif "最大瞬間" in joined:
                key = last_speed = "gust_speed_ms"
        if key is not None and key in keys:
            raise AmedasParseError(f"two columns read as {key}: {paths}")
        keys.append(key)
    if "time" not in keys or "temperature_c" not in keys:
        raise AmedasParseError(f"no 時分 or 気温 column in header {paths}")
    return keys


def parse_cell(text: str, column: str) -> float | None:
    """One cell's value as the cache stores it.

    JMA's quality marks: a trailing ``)`` (quasi-normal) or ``]`` (insufficient
    data) keeps the value; ``×`` and ``///`` (missing) and ``#`` (doubtful) are
    null; ``--`` in a precipitation cell is no precipitation (0.0). A blank
    cell (sunshine at night) is null.

    Raises
    ------
    ValueError
        The cell is none of these.
    """
    s = text.strip()
    if not s:
        return None
    if "///" in s or "×" in s or "#" in s:
        return None
    if s == "--":
        if column == "precipitation_mm":
            return 0.0
        raise ValueError(f"'--' in {column}")
    s = s.rstrip(")]").strip()
    if column in _DIRECTION_COLUMNS:
        if s not in _DIRECTIONS:
            raise ValueError(f"direction {text!r}")
        return _DIRECTIONS[s]
    return float(s)


def _ts_utc(day: _date, hhmm: str) -> str:
    m = re.fullmatch(r"(\d{1,2}):(\d{2})", hhmm.strip())
    minutes = int(m.group(1)) * 60 + int(m.group(2)) if m else -1
    if not (10 <= minutes <= 1440 and minutes % 10 == 0):  # 00:10 ... 24:00
        raise AmedasParseError(f"time cell {hhmm!r}")
    end = datetime(day.year, day.month, day.day, tzinfo=JST) + timedelta(minutes=minutes)
    return end.astimezone(timezone.utc).strftime(_TS_FORMAT)


def parse_day_page(html: str, day: _date) -> pa.Table:
    """Parse one 10-minute page (``a1`` or ``s1``) into rows of :data:`SCHEMA`.

    Parameters
    ----------
    html
        The page as JMA serves it.
    day
        The page's JST calendar date (the request's year/month/day).

    Returns
    -------
    pa.Table
        One row per row of the page, ``ts_utc`` the END of the interval in
        UTC ("24:00" is the next day's 00:00 JST). Unrecognised cells are
        null, with one warning per page.

    Raises
    ------
    AmedasParseError
        No table with a 時分 and a 気温 column, or a malformed row.
    """
    p = _TablesParser()
    p.feed(html)
    p.close()
    table = next(
        (t for t in p.tables if t.rows and t.rows[0] and t.rows[0][0].text == "時分"), None
    )
    if table is None:
        raise AmedasParseError("no table headed 時分")
    header = [r for r in table.rows if all(c.tag == "th" for c in r)]
    body = [r for r in table.rows if r and all(c.tag == "td" for c in r)]
    keys = _column_keys(_header_paths(header))

    cols: dict[str, list[float | None]] = {k: [] for k in _VALUE_COLUMNS}
    ts: list[str] = []
    bad: Counter[str] = Counter()
    for row in body:
        if len(row) != len(keys):
            raise AmedasParseError(f"row of {len(row)} cells under {len(keys)} columns")
        values: dict[str, float | None] = {}
        for key, cell in zip(keys, row):
            if key == "time":
                ts.append(_ts_utc(day, cell.text))
            elif key is not None:
                try:
                    values[key] = parse_cell(cell.text, key)
                except ValueError:
                    bad[f"{key}={cell.text!r}"] += 1
                    values[key] = None
        for k in _VALUE_COLUMNS:
            cols[k].append(values.get(k))
    if bad:
        logger.warning("amedas %s: unrecognised cells set to null: %s", day, dict(bad))
    return pa.table(
        {"ts_utc": pa.array(ts, pa.string())}
        | {k: pa.array(v, pa.float32()) for k, v in cols.items()},
        schema=SCHEMA,
    )


# ---------------------------------------------------------------------------
# Cache
# ---------------------------------------------------------------------------


def _cache_path(dataset_root: Path, amedas_no: str, year: int) -> Path:
    return amedas_dir(dataset_root) / amedas_no / f"{year}.parquet"


def jst_day(ts_utc: str) -> _date:
    """The JST calendar day (the page) a row stamped ``ts_utc`` belongs to."""
    end = datetime.strptime(ts_utc, _TS_FORMAT).replace(tzinfo=timezone.utc)
    return (end.astimezone(JST) - _STEP).date()


def _rows_per_day(table: pa.Table | None) -> Counter[_date]:
    if table is None:
        return Counter()
    return Counter(jst_day(t) for t in table.column("ts_utc").to_pylist())


def _load_cache(path: Path) -> pa.Table | None:
    if not path.exists():
        return None
    return pq.read_table(path).cast(SCHEMA)


def store_days(dataset_root: Path, amedas_no: str, tables: Iterable[pa.Table]) -> int:
    """Merge parsed day tables into the station's cache files.

    A file holds the JST days of one calendar year, so a page's 144 rows are
    always in one file. A row of a new table replaces a cached row with the
    same ``ts_utc``; each file is written sorted, de-duplicated, zstd, via a
    tmp file.

    Returns
    -------
    int
        Rows written across files.
    """
    new = [t for t in tables if len(t)]
    if not new:
        return 0
    combined_new = pa.concat_tables([t.cast(SCHEMA) for t in new])
    years = pa.array([jst_day(t).year for t in combined_new.column("ts_utc").to_pylist()])
    n = 0
    for year in sorted(set(years.to_pylist())):
        part = combined_new.filter(pc.equal(years, year))
        path = _cache_path(dataset_root, amedas_no, year)
        _merge_and_write(path, _load_cache(path), part, amedas_no)
        n += len(part)
    return n


def _dedupe_last(table: pa.Table) -> pa.Table:
    """Keep the last row of each ``ts_utc``."""
    ts = table.column("ts_utc").to_pylist()
    last = {t: i for i, t in enumerate(ts)}
    return table.take(pa.array(sorted(last.values()), pa.int64()))


def _merge_and_write(path: Path, existing: pa.Table | None, new: pa.Table, amedas_no: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    parts = [new] if existing is None else [existing, new]
    combined = _dedupe_last(pa.concat_tables(parts))
    combined = combined.take(pc.sort_indices(combined, sort_keys=[("ts_utc", "ascending")]))
    combined = combined.replace_schema_metadata(
        {"amedas.station": amedas_no, "amedas.source": SOURCE_LINE}
    )
    tmp = path.with_suffix(".parquet.tmp")
    pq.write_table(combined, tmp, compression="zstd", compression_level=3)
    tmp.replace(path)


# ---------------------------------------------------------------------------
# Fetching
# ---------------------------------------------------------------------------


class _Throttle:
    """Keeps at least a pause between any two requests of this process."""

    def __init__(self) -> None:
        self._last: float | None = None

    def wait(self, pause_s: float) -> None:
        if self._last is not None and pause_s > 0:
            left = self._last + pause_s - time.monotonic()
            if left > 0:
                time.sleep(left)
        self._last = time.monotonic()


_throttle = _Throttle()


def _new_client() -> httpx.Client:
    return httpx.Client(headers={"User-Agent": _USER_AGENT}, timeout=_TIMEOUT_S)


def _fetch_page(client: httpx.Client, url: str, pause_s: float) -> str | None:
    """GET a page with retries; None (and a warning) when every attempt fails."""
    err: Exception | None = None
    for attempt in range(1 + _RETRIES):
        _throttle.wait(pause_s * (_RETRY_PAUSE_FACTOR if attempt else 1.0))
        try:
            resp = client.get(url)
            resp.raise_for_status()
            return resp.content.decode("utf-8")
        except (httpx.HTTPError, UnicodeDecodeError) as e:
            err = e
    logger.warning("amedas: %s failed after %d attempts: %s", url, 1 + _RETRIES, err)
    return None


def jst_today() -> _date:
    return datetime.now(JST).date()


def fetch_station_days(
    station: Station,
    days: Iterable[_date],
    *,
    dataset_root: Path | None = None,
    client: httpx.Client | None = None,
    today: _date | None = None,
    pause_s: float = REQUEST_PAUSE_S,
) -> dict[str, int]:
    """Fetch and cache the station's pages for ``days`` not yet complete.

    A day with 144 cached rows is never requested again; today's and later
    JST dates are never requested. Requests are sequential, ``pause_s`` apart.
    A page that fails or does not parse is a warning and is left for the next
    run.

    Returns
    -------
    dict[str, int]
        ``days`` asked for, ``cached`` (complete already), ``skipped`` (today
        or later), ``fetched``, ``incomplete`` (fetched, under 144 rows) and
        ``failed``.
    """
    if dataset_root is None:
        dataset_root = default_dataset_root()
    if today is None:
        today = jst_today()
    wanted = sorted(set(days))
    counts = dict(days=len(wanted), cached=0, skipped=0, fetched=0, incomplete=0, failed=0)
    rows: dict[int, Counter[_date]] = {}
    to_fetch: list[_date] = []
    for d in wanted:
        if d.year not in rows:
            rows[d.year] = _rows_per_day(
                _load_cache(_cache_path(dataset_root, station.amedas_no, d.year))
            )
        if rows[d.year][d] >= ROWS_PER_DAY:
            counts["cached"] += 1
        elif d >= today:
            counts["skipped"] += 1
        else:
            to_fetch.append(d)
    if not to_fetch:
        return counts

    own_client = client is None
    http = _new_client() if client is None else client
    tables: list[pa.Table] = []
    try:
        for d in to_fetch:
            url = page_url(station, d)
            html = _fetch_page(http, url, pause_s)
            if html is None:
                counts["failed"] += 1
                continue
            try:
                tbl = parse_day_page(html, d)
            except AmedasParseError as e:
                logger.warning("amedas: %s %s: page not read: %s", station.name_en, d, e)
                counts["failed"] += 1
                continue
            if len(tbl) < ROWS_PER_DAY:
                logger.warning(
                    "amedas: %s %s: %d rows of %d", station.name_en, d, len(tbl), ROWS_PER_DAY
                )
                counts["incomplete"] += 1
            counts["fetched"] += 1
            tables.append(tbl)
    finally:
        if own_client:
            http.close()
        # Write what arrived even if a later request raised.
        n = store_days(dataset_root, station.amedas_no, tables)
    logger.info(
        "amedas: %s (%s) %d pages -> %d rows", station.name_en, station.amedas_no, len(tables), n
    )
    return counts


def fetch_for_track(
    track_canonical: str,
    dates: Iterable[_date],
    *,
    dataset_root: Path | None = None,
    client: httpx.Client | None = None,
    today: _date | None = None,
    pause_s: float = REQUEST_PAUSE_S,
) -> dict[str, int] | None:
    """Fetch and cache the track's station for ``dates`` and the two days before each.

    Returns None (with a log line) for a track that is unknown or has no
    station assigned.
    """
    if get_track(track_canonical) is None:
        logger.warning("unknown track %s — skipping AMeDAS fetch", track_canonical)
        return None
    ts = station_for_track(track_canonical)
    if ts is None:
        logger.info("no AMeDAS station assigned to %s — skipping", track_canonical)
        return None
    days = {d - timedelta(days=k) for d in dates for k in range(DAYS_BEFORE + 1)}
    return fetch_station_days(
        ts.station, days, dataset_root=dataset_root, client=client, today=today, pause_s=pause_s
    )


def _session_track_dates(dataset_root: Path) -> pa.Table | None:
    files = sorted(sessions_dir(dataset_root).glob("*.parquet"))
    if not files:
        return None
    cols = ["track_canonical", "date"]
    return pa.concat_tables([pq.read_table(f, columns=cols) for f in files])


def run_enrich_amedas(
    sessions: pa.Table | None = None,
    *,
    dataset_root: Path | None = None,
    client: httpx.Client | None = None,
    today: _date | None = None,
    pause_s: float = REQUEST_PAUSE_S,
) -> dict[str, int]:
    """Fetch AMeDAS pages for every (track_canonical, date) in ``sessions``.

    If ``sessions`` is None, reads them from the dataset's sessions partitions.
    Returns the summed counts of :func:`fetch_station_days` plus ``tracks``
    (with a station) and ``unmapped`` (known or unknown tracks without one).
    """
    if dataset_root is None:
        dataset_root = default_dataset_root()
    if sessions is None:
        sessions = _session_track_dates(dataset_root)
    totals = dict(tracks=0, unmapped=0, days=0, cached=0, skipped=0, fetched=0)
    totals |= dict(incomplete=0, failed=0)
    if sessions is None:
        return totals
    by_track: dict[str, set[_date]] = {}
    for tr, d in zip(
        sessions.column("track_canonical").to_pylist(), sessions.column("date").to_pylist()
    ):
        if tr is not None and d is not None:
            by_track.setdefault(tr, set()).add(d)

    own_client = client is None
    http = _new_client() if client is None else client
    try:
        for tr in sorted(by_track):
            counts = fetch_for_track(
                tr,
                by_track[tr],
                dataset_root=dataset_root,
                client=http,
                today=today,
                pause_s=pause_s,
            )
            if counts is None:
                totals["unmapped"] += 1
                continue
            totals["tracks"] += 1
            for k, v in counts.items():
                totals[k] += v
    finally:
        if own_client:
            http.close()
    return totals


# ---------------------------------------------------------------------------
# Loading (for consumers)
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class TrackObservations:
    """A circuit's primary-station series with both altitudes."""

    track_canonical: str
    station: Station
    circuit_altitude_m: float
    table: pa.Table  # SCHEMA, sorted by ts_utc

    @property
    def station_altitude_m(self) -> float:
        return self.station.altitude_m


def load_station_observations(dataset_root: Path, amedas_no: str) -> pa.Table:
    """Every cached row of one station, sorted by ``ts_utc`` (empty if none)."""
    files = sorted((amedas_dir(dataset_root) / amedas_no).glob("*.parquet"))
    if not files:
        return SCHEMA.empty_table()
    tbl = pa.concat_tables([pq.read_table(f).cast(SCHEMA) for f in files])
    return tbl.take(pc.sort_indices(tbl, sort_keys=[("ts_utc", "ascending")]))


def load_track_observations(dataset_root: Path, track_canonical: str) -> TrackObservations | None:
    """The track's primary station's 10-minute series, as cached.

    Returns None for a track with no station assigned. Values are as the
    pages publish them: ``ts_utc`` is the END of each interval, temperatures
    are at the station's altitude (see :func:`temperature_at_altitude`).
    """
    ts = station_for_track(track_canonical)
    if ts is None:
        return None
    return TrackObservations(
        track_canonical=track_canonical,
        station=ts.station,
        circuit_altitude_m=ts.circuit_altitude_m,
        table=load_station_observations(dataset_root, ts.station.amedas_no),
    )


def utc_timestamps(table: pa.Table) -> pa.Array:
    """``ts_utc`` as a ``timestamp[s, tz=UTC]`` array (interval ends)."""
    return pc.assume_timezone(
        pc.strptime(table.column("ts_utc"), format=_TS_FORMAT, unit="s"), "UTC"
    ).combine_chunks()


def temperature_at_altitude(
    temp_c: _Temp,
    from_altitude_m: float,
    to_altitude_m: float,
    lapse_k_per_km: float = LAPSE_RATE_K_PER_KM,
) -> _Temp:
    """Carry an air temperature from one altitude to another at a fixed lapse rate.

    ``temp_c − lapse · (to − from) / 1000``; works element-wise on numpy arrays.
    Not applied by the loader: the consumer decides when to use it.
    """
    return temp_c - lapse_k_per_km * (to_altitude_m - from_altitude_m) / 1000.0


def interpolate_bracketed(
    times_s: np.ndarray,
    values: np.ndarray,
    at_s: np.ndarray,
    max_gap_s: float = AIR_BRACKET_S,
) -> np.ndarray:
    """Linear interpolation of an instantaneous series, only where it is bracketed.

    Parameters
    ----------
    times_s
        Reading times, seconds on any common clock, ascending.
    values
        Readings; NaN is no reading.
    at_s
        Instants to read the series at.
    max_gap_s
        An instant is read only where a reading at or before it and one at or
        after it both lie within this of it; elsewhere the result is NaN.

    Returns
    -------
    np.ndarray
        float64, one value per instant: the straight line between the two
        nearest readings (the reading itself on a stamp).
    """
    t_all = np.asarray(times_s, dtype=float)
    v_all = np.asarray(values, dtype=float)
    at = np.asarray(at_s, dtype=float)
    out = np.full(at.shape, np.nan)
    ok = np.isfinite(t_all) & np.isfinite(v_all)
    t, v = t_all[ok], v_all[ok]
    if len(t) == 0:
        return out
    lo = np.searchsorted(t, at, side="right") - 1  # last reading at or before
    hi = np.searchsorted(t, at, side="left")  # first reading at or after
    lo_c = np.clip(lo, 0, len(t) - 1)
    hi_c = np.clip(hi, 0, len(t) - 1)
    with np.errstate(invalid="ignore"):
        valid = (
            np.isfinite(at)
            & (lo >= 0)
            & (hi < len(t))
            & (at - t[lo_c] <= max_gap_s)
            & (t[hi_c] - at <= max_gap_s)
        )
    span = t[hi_c] - t[lo_c]
    w = np.divide(at - t[lo_c], span, out=np.zeros_like(at), where=span > 0)
    value = v[lo_c] + w * (v[hi_c] - v[lo_c])
    out[valid] = value[valid]
    return out


def circuit_air_temperature(
    obs: TrackObservations, at_s: np.ndarray, max_gap_s: float = AIR_BRACKET_S
) -> np.ndarray:
    """The station's air temperature at each instant, carried to the circuit's altitude.

    :func:`interpolate_bracketed` over the station's ``temperature_c`` (a
    10-minute row's temperature is the reading at its stamp), then
    :func:`temperature_at_altitude` from the station's altitude to the
    circuit's. ``at_s`` is seconds since the Unix epoch, UTC; NaN where the
    readings do not bracket the instant.
    """
    tbl = obs.table
    if len(tbl) == 0:
        return np.full(np.shape(at_s), np.nan)
    times = utc_timestamps(tbl).cast(pa.int64()).to_numpy(zero_copy_only=False)
    temps = tbl.column("temperature_c").to_numpy().astype(float)
    t_station = interpolate_bracketed(times.astype(float), temps, np.asarray(at_s), max_gap_s)
    return temperature_at_altitude(t_station, obs.station_altitude_m, obs.circuit_altitude_m)
