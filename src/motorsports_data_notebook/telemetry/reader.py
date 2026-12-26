"""Read the committed native telemetry and apply session-local corrections."""

from __future__ import annotations

from concurrent.futures import ThreadPoolExecutor
from copy import copy
from dataclasses import dataclass
from functools import lru_cache
import dis
import hashlib
import inspect
import json
import os
import sys
from pathlib import Path
import tempfile
from types import CodeType
from typing import TYPE_CHECKING, Any, Callable, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq
import yaml

from .. import profiles
from ..tire_etl.dataset import validate_timeseries_schema
from ..tire_etl.kinematics import KINEMATICS_COLUMNS, KinematicsVerdict
from ..tire_etl.paths import default_dataset_root
from . import pins, service, surveys
from .corrections import (
    DEFAULT,
    RAW,
    MOTION,
    MOTION_SOURCES,
    Corrections,
    CorrectionContext,
    array,
    assign_laps,
    best_motion,
    concat,
    samples_for,
)


@dataclass(frozen=True)
class Settings:
    threads: int = min(16, os.cpu_count() or 1)
    memory_mb: int = 2048
    temp_dir: Path | None = None

    def __post_init__(self):
        if self.threads < 1 or self.memory_mb < 1:
            raise ValueError("Telemetry settings must be positive")


def _select(table: pa.Table, name: str, values: Iterable[str]) -> pa.Table:
    return table.filter(pc.is_in(table[name], value_set=pa.array(list(values), type=pa.string())))


def _file_groups(path: Path, channels: set[str], family: str | None = None):
    """Read only timebases carrying requested channels; retain every native reading."""
    pf = pq.ParquetFile(path)
    validate_timeseries_schema(path, pf.schema_arrow, supplement=path.parent.name == "supplements")
    names = pf.schema_arrow.names
    meta = pf.schema_arrow.metadata or {}
    timebases = {row["timebase"]: row for row in json.loads(meta.get(b"tire_etl.timebases", b"[]"))}
    keys = [
        c for c in ("session_id", "timebase", "family", "sample_idx", "t_session_s") if c in names
    ]
    for i in range(pf.num_row_groups):
        if not pf.metadata.row_group(i).num_rows:
            continue
        tb = None
        stats = pf.metadata.row_group(i).column(names.index("timebase")).statistics
        if stats and stats.has_min_max and stats.min == stats.max:
            tb = timebases.get(stats.min)
        if tb and family and tb["family"] != family:
            continue
        wanted = channels.intersection(tb["channels"] if tb else names)
        if not wanted:
            continue
        table = pf.read_row_group(i, columns=[*keys, *sorted(wanted)], use_threads=False)
        if not tb:
            if family:
                table = table.filter(pc.equal(table["family"], family))
            wanted = {c for c in wanted if table[c].null_count < len(table)}
        if len(table):
            yield table, wanted


def _part(path: Path, sid: str, channels: set[str], motion: bool):
    parts, kin = [], []
    requested = channels | (set(KINEMATICS_COLUMNS) if motion else set())
    for table, wanted in _file_groups(path, requested):
        for name in sorted(channels.intersection(wanted)):
            series = table.select(["t_session_s", name]).filter(pc.is_valid(table[name]))
            t_ms = np.round(array(series, "t_session_s") * 1000, 9)
            parts.append(samples_for(sid, name, t_ms, series[name]))
        if motion and wanted.intersection(KINEMATICS_COLUMNS):
            cols = [c for c in KINEMATICS_COLUMNS if c in wanted]
            kin.append(table.select(["t_session_s", *cols]))
    return concat(parts), pa.concat_tables(kin, promote_options="permissive") if kin else None


@lru_cache(maxsize=32768)
def _digest(path: Path, stat: tuple[int, ...]) -> str:
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest()


def _file_digest(path: Path) -> str:
    if not path.exists():
        return "missing"
    st = path.stat()
    return _digest(path, (st.st_size, st.st_mtime_ns, st.st_ctime_ns, st.st_ino))


def _stable(value):
    if isinstance(value, dict):
        return tuple((_stable(k), _stable(v)) for k, v in value.items())
    if isinstance(value, (set, frozenset)):
        return tuple(sorted(map(_stable, value), key=repr))
    if isinstance(value, (tuple, list)):
        return tuple(map(_stable, value))
    return value


@lru_cache(maxsize=512)
def _code_refs(code):
    path: tuple[str, ...] = ()
    refs = []
    for op in dis.get_instructions(code):
        if op.opname in ("LOAD_GLOBAL", "LOAD_DEREF"):
            path = (op.argval,)
        elif op.opname in ("LOAD_ATTR", "LOAD_METHOD") and path:
            path += (op.argval,)
        else:
            path = ()
        if path:
            refs.append(path)
    for const in code.co_consts:
        if isinstance(const, CodeType):
            refs.extend(_code_refs(const))
    return tuple(dict.fromkeys(refs))


_source: Callable[[Any], str] = lru_cache(maxsize=512)(inspect.getsource)


def _fix_code(fn, seen: set) -> list[str]:
    """Include project functions called by the fix, along with its own definition."""
    if fn in seen:
        return []
    seen.add(fn)
    code = getattr(fn, "__code__", None)
    if code is None:
        return [repr(fn)]
    try:
        source = _source(code)
    except (OSError, TypeError):
        source = repr((code.co_code, code.co_consts, code.co_names))
    out = [source, repr(fn.__defaults__), repr(fn.__kwdefaults__)]
    out.append(repr(_stable(getattr(fn, "channels", ()))))
    closure = dict(zip(code.co_freevars, (c.cell_contents for c in fn.__closure__ or ())))
    for root, *attrs in _code_refs(code):
        value = closure.get(root, fn.__globals__.get(root))
        for attr in attrs:
            value = getattr(value, attr, None) if inspect.ismodule(value) else None
        if inspect.isfunction(value) and (
            value.__module__.startswith("motorsports_data_notebook")
            or value.__module__ == fn.__module__
            or not any(
                Path(value.__code__.co_filename).is_relative_to(p)
                for p in (sys.prefix, sys.base_prefix)
            )
        ):
            out.extend(_fix_code(value, seen))
        elif isinstance(value, (int, str, float, tuple, dict, list, set, frozenset)):
            out.append(repr(_stable(value)))
        elif inspect.isclass(value) and value.__module__.startswith("motorsports_data_notebook"):
            out.append(_source(value))
    return out


if TYPE_CHECKING:
    from ..tire_model.lapsim.circuit import Circuit


class Telemetry:
    """A metadata snapshot with an immutable session selection.

    Pass an authenticated post(payload) yielding decoded NDJSON lines for
    /api/telemetry to use the service. A changed selection requires reopening.
    """

    def __init__(
        self,
        root: Path | str | None = None,
        *,
        corrections: Corrections = DEFAULT,
        settings: Settings | None = None,
        telemetry_root: Path | None = None,
        post: service.Post | pins.Snapshot | None = None,
    ):
        self.settings = settings or Settings()
        self.corrections = corrections
        self._pin = post if isinstance(post, pins.Snapshot) else None
        self._service = service.Selection(post) if callable(post) else self._pin
        if self._pin is not None:
            self.temp_dir = self.root = self.tire_root = self._pin.directory
        else:
            root = Path(root) if root is not None else default_dataset_root()
            self.tire_root, self.root = _roots(root, telemetry_root)
            self._temp = tempfile.TemporaryDirectory(
                prefix=f"telemetry-{os.getpid()}-", dir=self.settings.temp_dir
            )
            self.temp_dir = Path(self._temp.name)

        def read(name):
            if self._service is not None:
                return self._service.query(name)
            return pq.read_table(self.root / f"{name}.parquet")

        self._recordings, self._laps, self._verdicts, self._catalog = map(
            read, ("recordings", "laps", "verdicts", "catalog")
        )
        self._sessions = frozenset(self._recordings["session_id"].to_pylist())
        self._rows_cache: dict[tuple[int, str], pa.Table] = {}
        self.registry = (
            self._pin.info["registry"]
            if self._pin
            else yaml.safe_load(_metadata_paths(self.root)[4].read_text())
        )
        prof = {} if self._pin else profiles.load_profile_definitions()
        self._profiles = {**prof, **{p.name: p for p in prof.values()}}
        self._validate_laps()
        self._session_corrections = {
            sid: corrections.with_vehicle(self._vehicle_settings(sid)) for sid in self._sessions
        }

    def _validate_laps(self):
        for sid in self._sessions:
            laps = self._rows(self._laps, sid).sort_by("start_ms")
            start, end = array(laps, "start_ms"), array(laps, "end_ms")
            if np.any(end <= start) or np.any(start[1:] < end[:-1]):
                raise ValueError(f"Invalid or overlapping laps in {sid}")

    def _rows(self, table: pa.Table, sid: str) -> pa.Table:
        self._require(sid)
        key = (id(table), sid)
        if key not in self._rows_cache:
            self._rows_cache[key] = table.filter(pc.equal(table["session_id"], sid))
        return self._rows_cache[key]

    def _require(self, sid: str):
        if sid not in self._sessions:
            raise ValueError(f"Session {sid} is outside this Telemetry selection")

    def _profile(self, sid: str):
        vehicles = set(self._rows(self._recordings, sid)["vehicle"].to_pylist())
        if len(vehicles) != 1:
            raise ValueError(f"Multiple vehicles for {sid}: {vehicles}")
        return self._profiles.get(next(iter(vehicles)))

    def _vehicle_settings(self, sid: str) -> dict:
        if not self.corrections.use_vehicle_profile:
            return {}
        if self._pin is not None:
            return dict(self._pin.info["vehicles"][sid])
        profile = self._profile(sid)
        return profile.corrections if profile else {}

    def _catalog_matches(self, sid, name, rows):
        key = self.registry[name]["key"]
        profile = self._profile(sid)
        native = profile.channel_names.get(key, key) if profile else key
        return [
            row
            for row in rows
            if row["key"] in (key, name) or row["channel"] in (key, native, name)
        ]

    @classmethod
    def open(cls, root: Path | str | None = None) -> Telemetry:
        """Reuse the metadata snapshot while its inputs stay unchanged."""
        root = Path(root or default_dataset_root()).resolve()
        _, archive = _roots(root)
        return _open(root, tuple(_file_digest(p) for p in _metadata_paths(archive)))

    @property
    def recordings(self) -> pa.Table:
        return _select(self._recordings, "session_id", self._sessions)

    @property
    def laps(self) -> pa.Table:
        return _select(self._laps, "session_id", self._sessions)

    @property
    def verdicts(self) -> pa.Table:
        return _select(self._verdicts, "session_id", self._sessions)

    @property
    def catalog(self) -> pa.Table:
        return _select(self._catalog, "session_id", self._sessions)

    @property
    def circuits(self) -> pa.Table:
        """One row per authorized session and layout, including unsurveyed gates."""
        if self._service is not None:
            return _select(
                self._service.query("circuits", sorted(self._sessions)),
                "session_id",
                self._sessions,
            )
        return surveys.relation(self.recordings)

    def circuit(self, layout_id: str) -> Circuit | None:
        """Resolve the approved M1 version for this selection, or None if unsurveyed."""
        from ..tire_model.lapsim.circuit import read_circuit

        data = surveys.asset(layout_id, self.circuits, self._pin)
        return read_circuit(layout_id, data) if data else None

    def geometry_copy(self, layout_id: str, *, authorize):
        """Produce an independent operator handoff only with the caller's verified grant."""
        return surveys.handoff(self, layout_id, authorize)

    def report(self, name: str) -> pa.Table:
        """Read a fixed service report for the selected sessions."""
        if not isinstance(self._service, service.Selection) or name not in (
            "full_laps",
            "stints",
            "pit_events",
            "crossings",
            "setups",
            "measurements",
            "conditions",
            "lap_figures",
            "corner_figures",
        ):
            raise ValueError("Expected a named telemetry service report")
        ids = sorted(self._sessions)
        limit = 64 if name in ("lap_figures", "corner_figures") else 512
        return pa.concat_tables(
            [
                self._service.query(name, ids[i : i + limit])
                for i in range(0, max(1, len(ids)), limit)
            ]
        )

    def sql(self, query: str, parameters: Any = None) -> pa.Table:
        """Run one SELECT over this selection's recordings, laps, verdicts and catalog."""
        import duckdb

        if isinstance(self._service, service.Selection):
            self._service.query("recordings", sorted(self._sessions))
        config: dict[str, Any] = {
            "enable_external_access": False,
            "threads": self.settings.threads,
            "memory_limit": f"{self.settings.memory_mb}MB",
        }
        with duckdb.connect(config=config) as con:
            for name in ("recordings", "verdicts", "catalog"):
                con.register(name, getattr(self, name))
            if self._service is not None:
                con.register("laps", self.laps)
            else:
                con.register("lap_intervals", self.laps)
                con.execute(
                    "CREATE VIEW laps AS SELECT * FROM lap_intervals LEFT JOIN "
                    "(SELECT DISTINCT session_id, car, vehicle, layout_id, date FROM recordings) "
                    "USING (session_id)"
                )
            con.execute("SET lock_configuration = true")
            statements = con.extract_statements(query)
            if [s.type for s in statements] != [duckdb.StatementType.SELECT]:
                raise ValueError("sql() takes a single SELECT")
            return con.execute(statements[0], parameters).to_arrow_table()

    def only(self, sessions: Iterable[str]) -> Telemetry:
        ids = frozenset(sessions)
        for sid in ids:
            self._require(sid)
        other = copy(self)
        other._sessions = ids
        return other

    def using(self, corrections: Corrections) -> Telemetry:
        other = copy(self)
        other.corrections = corrections
        other._session_corrections = {
            sid: corrections.with_vehicle(other._vehicle_settings(sid)) for sid in self._sessions
        }
        return other

    def _paths(self, sid: str) -> tuple[Path | None, Path]:
        rows = self._rows(self._verdicts, sid).to_pylist()
        if len(rows) != 1:
            raise ValueError(f"Missing or duplicate verdict for {sid}")
        partition = rows[0]["partition"]
        path = self.tire_root / "timeseries" / partition / f"{sid}.parquet" if partition else None
        if path is not None and not path.is_file():
            raise FileNotFoundError(f"Missing base timeseries for {sid}: {path}")
        supplement = self.root / "supplements" / f"{sid}.parquet"
        if not supplement.is_file():
            raise FileNotFoundError(f"Missing supplement for {sid}: {supplement}")
        return path, supplement

    def _verdict(self, sid: str) -> tuple[dict, dict]:
        row = self._rows(self._verdicts, sid).to_pylist()[0]
        return json.loads(row["verdict"] or "{}"), json.loads(row["outside_windows"] or "{}")

    def _channels(self, channels: Iterable[str]) -> tuple[str, ...]:
        names = tuple(dict.fromkeys(channels))
        for name in names:
            entry = self.registry.get(name)
            if entry is None:
                raise ValueError(
                    f"Unregistered channel {name}; add it to channels.yaml and run just telemetry-add {name}"
                )
            if (
                self._service is None
                and not entry.get("family")
                and not (self.root / "channels" / name).is_dir()
            ):
                raise FileNotFoundError(
                    f"Channel {name} is not stored; run just telemetry-add {name}"
                )
        return names

    def _dependencies(self, sid, names):
        wanted = set(names)
        for fix in self._session_corrections[sid].fixes:
            wanted.update(self._channels(getattr(fix, "channels", ())))
        return wanted

    def _batch(self, sessions, names):
        if self._service is None or not sessions:
            return None
        wanted = self._wanted(sessions, names)
        return self._service.samples(sessions, wanted)

    def _wanted(self, sessions, names):
        wanted = set()
        for sid in sessions:
            channels = self._dependencies(sid, names)
            if best_motion in self._session_corrections[sid].fixes and channels.intersection(
                MOTION
            ):
                channels.update(KINEMATICS_COLUMNS)
            wanted.update(channels)
        return wanted

    def _local_parts(self, sid, wanted, motion, include_supplements):
        base, supplement = self._paths(sid)
        raw, base_kin = _part(base, sid, wanted, motion) if base is not None else (concat([]), None)
        outside, outside_kin = (
            _part(supplement, sid, wanted, motion) if include_supplements else (concat([]), None)
        )
        parts = [raw, outside]
        recordings = self._rows(self._recordings, sid)
        added = {name for name in wanted if not self.registry[name].get("family")}
        cat = self._rows(self._catalog, sid).to_pylist() if added else []
        for name in sorted(added):
            available = {r["recording_id"] for r in self._catalog_matches(sid, name, cat)}
            for rec in recordings.to_pylist():
                path = self.root / "channels" / name / f"{rec['recording_id']}.parquet"
                if not path.exists():
                    if rec["recording_id"] not in available:
                        continue
                    raise FileNotFoundError(
                        f"Channel {name} is not stored for {sid}; run just telemetry-add {name}"
                    )
                tbl = pq.read_table(path)
                unit = (tbl.schema.metadata or {}).get(b"units")
                expected = self.registry[name]["units"]
                if unit is not None and unit.decode() != expected:
                    raise ValueError(
                        f"{name}: registry units {expected!r}, logged units {unit.decode()!r}"
                    )
                t_ms = array(tbl, "t_ms") + rec["offset_ms"]
                parts.append(samples_for(sid, name, t_ms, tbl["value"]))
        return concat(parts), raw, base_kin, outside_kin

    def _samples(self, sid, names, include_supplements, batch=None):
        self._require(sid)
        corrections = self._session_corrections[sid]
        wanted = self._dependencies(sid, names)
        motion = best_motion in corrections.fixes and bool(wanted.intersection(MOTION))
        recordings = self._rows(self._recordings, sid)
        laps = self._rows(self._laps, sid)
        if self._service is None:
            samples, raw, base_kin, outside_kin = self._local_parts(
                sid, wanted, motion, include_supplements
            )
            verdict = self._verdict(sid)
        else:
            if batch is None:
                batch = self._batch([sid], names)
            raw, outside, base_kin, outside_kin = service.parts(
                sid, batch[sid], wanted, motion, laps, self.registry
            )
            samples = concat([raw, outside]) if include_supplements else raw
            verdict = service.verdicts(self._rows(self._verdicts, sid), base_kin, outside_kin, laps)
            if not include_supplements:
                outside_kin = None
        context = CorrectionContext(sid, laps, recordings, *verdict, raw, (base_kin, outside_kin))
        for fix in corrections.fixes:
            if fix is best_motion and not motion:
                continue
            samples = fix(samples, context)
        return _select(samples, "channel", names)

    def _map(self, fn, sessions):
        if len(sessions) <= 1:
            return [fn(sid) for sid in sessions]
        workers = max(1, min(self.settings.threads, self.settings.memory_mb // 128, len(sessions)))
        with ThreadPoolExecutor(max_workers=workers) as pool:
            return list(pool.map(fn, sessions))

    def samples(self, channels: Iterable[str], *, include_supplements: bool = True) -> pa.Table:
        names = self._channels(channels)
        sessions = sorted(self._sessions)
        batch = self._batch(sessions, names)
        return concat(
            self._map(lambda sid: self._samples(sid, names, include_supplements, batch), sessions)
        )

    def in_laps(self, samples: pa.Table) -> pa.Table:
        sessions = samples["session_id"]
        counts = {r["values"]: r["counts"] for r in pc.value_counts(sessions).to_pylist()}
        parts, offset = [], 0
        for sid in sessions.unique().to_pylist():
            rows = samples.slice(offset, counts[sid])
            offset += len(rows)
            # samples() has contiguous session blocks; reordered input may not.
            if not pc.all(pc.equal(rows["session_id"], sid), skip_nulls=False).as_py():
                rows = samples.filter(pc.equal(sessions, sid))
            parts.append(assign_laps(rows, self._rows(self._laps, sid), inside=True))
        return pa.concat_tables(parts) if parts else assign_laps(samples, self._laps.slice(0, 0))

    def native(
        self,
        session_id: str,
        family: str,
        channels: Iterable[str] | None = None,
        *,
        include_supplements: bool = True,
    ) -> pa.Table | None:
        """RAW-only sparse native timebases, with current lap labels and discard status."""
        if self.corrections != RAW:
            raise ValueError("native timebases require RAW corrections")
        sid = session_id
        if channels is None:
            channels = [k for k, v in self.registry.items() if v.get("family") == family]
        names = set(self._channels(channels))
        if self._service is not None:
            self._require(sid)
            names = {k for k in names if self.registry[k].get("family") == family}
            if not names:
                return None
            rows = self._rows(self._verdicts, sid)
            laps = self._rows(self._laps, sid)
            if len(rows) == 1 and rows["verdict"][0].as_py() is not None:
                blocks = self._batch([sid], names)[sid]
                verdicts = self._verdict(sid)
            else:
                blocks = self._batch([sid], names.union(KINEMATICS_COLUMNS))[sid]
                _, _, base, outside = service.parts(sid, blocks, set(), True, laps, self.registry)
                verdicts = service.verdicts(rows, base, outside, laps)
            return service.native(sid, blocks, names, family, laps, verdicts, include_supplements)
        paths = self._paths(sid)
        verdicts = self._verdict(sid)
        parts = []
        for path, verdict in zip(paths[: 2 if include_supplements else 1], verdicts):
            if path is None:
                continue
            for table, _ in _file_groups(path, names, family):
                t = array(table, "t_session_s")
                table = assign_laps(
                    table.append_column("t_ms", pa.array(np.round(t * 1000, 9))),
                    self._rows(self._laps, sid),
                )
                discard = KinematicsVerdict.from_json(verdict).window_codes(t) == b"D"
                parts.append(table.append_column("discard", pa.array(discard)))
        return pa.concat_tables(parts, promote_options="permissive") if parts else None

    def alignment(self, session_id: str, *, include_supplements: bool = True) -> pa.Table | None:
        """Corrected motion on its selected native sensor clock."""
        if best_motion not in self._session_corrections.get(session_id, RAW).fixes:
            self._require(session_id)
            raise ValueError("alignment requires best_motion")
        samples = self._samples(session_id, MOTION, include_supplements)
        cols: dict[str, Any] = {}
        for name, source in zip(MOTION, MOTION_SOURCES):
            channel = _select(samples, "channel", [name])
            t = array(channel, "t_ms")
            if not len(t):
                return None
            if "t_ms" in cols and not np.array_equal(cols["t_ms"], t):
                raise ValueError("Motion corrections changed the aligned clock")
            cols.update(t_ms=t, t_session_s=t / 1000)
            cols[name] = channel["value"].cast(pa.float32())
            if source:
                cols[source] = channel["fix"]
        return assign_laps(pa.table(cols).sort_by("t_ms"), self._rows(self._laps, session_id))

    def aligned(
        self,
        session_id: str,
        channels: Iterable[str],
        t_session_s: np.ndarray,
        *,
        in_laps: bool = False,
        min_samples: int = 0,
        finite_only: bool = False,
    ) -> pa.Table:
        """Fill named channels on the supplied session clock using this reader's correction policy."""
        if self.corrections == RAW:
            raise ValueError("RAW never interpolates; use samples()")
        self._require(session_id)
        names = self._channels(channels)
        samples = self._samples(session_id, names, True)
        if in_laps:
            samples = self.in_laps(samples)
        return pa.table(
            {
                "t_session_s": t_session_s,
                **self._fill_channels(
                    session_id, names, t_session_s, samples, min_samples, finite_only
                ),
            }
        )

    def _fill_channels(self, sid, names, t, samples, min_samples=0, finite_only=False):
        cat = self._rows(self._catalog, sid).to_pylist()
        cols = {}
        for name in names:
            series = _select(samples, "channel", [name]).sort_by("t_ms")
            matches = self._catalog_matches(sid, name, cat)
            policy = next(
                (r["interpolate"] for r in matches if r["interpolate"] is not None),
                self.registry[name].get("interpolate", True),
            )
            hold = self._session_corrections[sid].hold_seconds(name)
            clock, value = array(series, "t_ms") / 1000, array(series, "value")
            if finite_only:
                keep = np.isfinite(value)
                clock, value = clock[keep], value[keep]
            if len(clock) < min_samples:
                clock = clock[:0]
            cols[name] = _fill(t, clock, value, hold, policy)
        return cols

    def frame(self, channels: Iterable[str], laps, hz: float = 20) -> pa.Table:
        """Sample the selected laps onto an evenly spaced clock within each lap."""
        if self.corrections == RAW:
            raise ValueError("RAW never interpolates; use samples()")
        if not np.isfinite(hz) or hz <= 0:
            raise ValueError("hz must be positive")
        names = self._channels(channels)
        if not isinstance(laps, pa.Table):
            laps = pa.Table.from_pandas(laps)
        ids: dict[str, set[int]] = {}
        for row in laps.select(["session_id", "lap_num"]).to_pylist():
            self._require(row["session_id"])
            ids.setdefault(row["session_id"], set()).add(row["lap_num"])

        batch = self._batch(ids, names)
        raw = self.only(ids).using(RAW)

        def build(sid):
            available = self._rows(self._laps, sid)
            selected = [r for r in available.to_pylist() if r["lap_num"] in ids[sid]]
            if len(selected) != len(ids[sid]):
                raise ValueError(f"Unknown lap for {sid}")
            pieces = [np.arange(row["start_ms"], row["end_ms"], 1000 / hz) for row in selected]
            t = np.concatenate(pieces)
            cols = {"session_id": pa.repeat(pa.scalar(sid), len(t)), "t_ms": t}
            samples = self._samples(sid, names, True, batch)
            cols.update(self._fill_channels(sid, names, t / 1000, samples))
            if "speed_ms" in names and best_motion in self._session_corrections[sid].fixes:
                native = raw._samples(sid, ("speed_ms",), True, batch).sort_by("t_ms")
                clock = array(native, "t_ms") / 1000
                hold = self._session_corrections[sid].hold_seconds("speed_ms")
                support = _fill(t / 1000, clock, array(native, "value"), hold, True)
                cols["speed_ms"][~np.isfinite(support)] = np.nan
            return assign_laps(pa.table(cols), available)

        parts = self._map(build, sorted(ids))
        if not parts:
            cols = {
                "session_id": pa.array([], type=pa.string()),
                "t_ms": pa.array([], type=pa.float64()),
            }
            cols.update({name: pa.array([], type=pa.float64()) for name in names})
            return assign_laps(pa.table(cols), self._laps.slice(0, 0))
        return pa.concat_tables(parts)

    def pin(self, prefix: Path, channels: Iterable[str]) -> str:
        """Write this service selection once to an existing job directory. Return its digest."""
        return pins.write(self, prefix, self._channels(channels))

    @classmethod
    def pinned(cls, prefix: Path, digest: str, *, corrections: Corrections = DEFAULT) -> Telemetry:
        """Verify a job's digest before loading its offline metadata and native readings."""
        return cls(post=pins.Snapshot(prefix, digest), corrections=corrections)

    def fingerprint(self) -> str:
        digest = hashlib.sha256()
        for row in sorted(repr(_stable(r)) for r in self.circuits.to_pylist()):
            digest.update(row.encode())
        if self._service is not None:
            digest.update(str(self._service.revision).encode())
            digest.update(repr(_stable(self.registry)).encode())
            for table in (self.recordings, self.laps, self.catalog, self.verdicts):
                for row in sorted(repr(_stable(r)) for r in table.to_pylist()):
                    digest.update(row.encode())
            if self._pin is not None:
                digest.update(self._pin.digest.encode())
        else:
            self._archive_digest(digest)

        seen: set = set()
        for sid in sorted(self._sessions):
            corrections = self._session_corrections[sid]
            names = tuple(fn.__name__ for fn in corrections.fixes)
            digest.update(repr((sid, corrections.hold, names)).encode())
            for fix in corrections.fixes:
                for source in _fix_code(fix, seen):
                    digest.update(source.encode())
        return digest.hexdigest()

    def _archive_digest(self, digest):
        files = _metadata_paths(self.root)
        for sid in sorted(self._sessions):
            files.extend(p for p in self._paths(sid) if p is not None)
        recording_ids = set(self.recordings["recording_id"].to_pylist())
        files += [p for p in self.root.glob("channels/*/*.parquet") if p.stem in recording_ids]
        entries = {(f"{p.parent.name}/{p.name}", _file_digest(p)) for p in files}
        for name, token in sorted(entries):
            digest.update(f"{name}:{token}\n".encode())


def _roots(root: Path, archive: Path | None = None) -> tuple[Path, Path]:
    if (root / "recordings.parquet").exists():
        sibling = root.parent / "tire_dataset"
        return (sibling if sibling.is_dir() else root.parent), root
    return root, archive or (
        root.parent / "telemetry" if root.name == "tire_dataset" else root / "telemetry"
    )


def _metadata_paths(root: Path) -> list[Path]:
    registry = root / "channels.yaml"
    if not registry.exists():
        registry = default_dataset_root().parent / "telemetry" / "channels.yaml"
    return [root / f"{n}.parquet" for n in ("recordings", "laps", "verdicts", "catalog")] + [
        registry,
        *profiles._builtin_profiles_candidates(),
        profiles._get_user_profiles_path(),
    ]


@lru_cache(maxsize=8)
def _open(root: Path, signature: tuple[str, ...]) -> Telemetry:
    return Telemetry(root)


def _fill(
    t: np.ndarray, clock: np.ndarray, values: np.ndarray, hold: float | None, interpolate: bool
) -> np.ndarray:
    if not len(clock):
        return np.full(t.shape, np.nan)
    # Include invalid readings in the clock so an interpolation cannot bridge them.
    values = np.where(np.isfinite(values), values, np.nan)
    left = np.searchsorted(clock, t, side="right") - 1
    a = np.clip(left, 0, len(clock) - 1)
    age = t - clock[a]
    if hold is not None:
        return np.where((left >= 0) & (age <= hold), values[a], np.nan)
    b = np.minimum(a + 1, len(clock) - 1)
    width = clock[b] - clock[a]
    exact = age == 0
    good = (left >= 0) & (width > 0) & (width < 1) & (t <= clock[b]) & interpolate
    with np.errstate(invalid="ignore", divide="ignore"):
        val = values[a] + (values[b] - values[a]) * age / width
    return np.where(exact, values[a], np.where(good, val, np.nan))
