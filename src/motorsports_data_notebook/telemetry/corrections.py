"""Session-local corrections and channel fill policy."""

from __future__ import annotations

from dataclasses import dataclass, field, replace
from fnmatch import fnmatchcase
from typing import Callable, Iterable

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc

from ..tire_etl.kinematics import KinematicsVerdict, session_kinematics

MOTION = ("speed_ms", "lat_g", "long_g", "yaw_rate_dps")
MOTION_SOURCES = (None, "lat_source", "long_source", "yaw_source")
SCHEMA = pa.schema(
    [
        ("session_id", pa.string()),
        ("channel", pa.string()),
        ("t_ms", pa.float64()),
        ("value", pa.float64()),
        ("fix", pa.string()),
    ]
)


def array(table: pa.Table, name: str) -> np.ndarray:
    return np.asarray(table[name].to_numpy(zero_copy_only=False))


def samples_for(sid: str, channel: str, t_ms, values, fix=None) -> pa.Table:
    n = len(t_ms)
    return pa.table(
        [
            pa.repeat(pa.scalar(sid), n),
            pa.repeat(pa.scalar(channel), n),
            pa.array(t_ms, type=pa.float64()),
            values.cast(pa.float64()),
            fix if fix is not None else pa.nulls(n, type=pa.string()),
        ],
        schema=SCHEMA,
    )


def concat(tables: Iterable[pa.Table]) -> pa.Table:
    return pa.concat_tables(list(tables)) if tables else pa.Table.from_batches([], schema=SCHEMA)


def assign_laps(table: pa.Table, laps: pa.Table, *, inside: bool = False) -> pa.Table:
    """Assign the half-open current lap intervals to one session's samples."""
    laps = laps.sort_by("start_ms")
    t = array(table, "t_ms")
    if len(laps):
        start, end = array(laps, "start_ms"), array(laps, "end_ms")
        i = np.searchsorted(start, t, side="right") - 1
        i = np.clip(i, 0, len(start) - 1)
        valid = (t >= start[i]) & (t < end[i])
        lap = pa.array(array(laps, "lap_num")[i], mask=~valid, type=pa.int32())
        stint = pa.array(array(laps, "stint_id")[i], mask=~valid, type=pa.int32())
        relative = pa.array((t - start[i]) / 1000, mask=~valid)
    else:
        lap = stint = pa.nulls(len(table), type=pa.int32())
        relative = pa.nulls(len(table), type=pa.float64())
    out = table.append_column("lap_num", lap)
    out = out.append_column("stint_id", stint)
    out = out.append_column("t_lap_s", relative)
    return out.filter(pc.is_valid(lap)) if inside else out


@dataclass
class CorrectionContext:
    session_id: str
    laps: pa.Table
    recordings: pa.Table
    verdict: dict
    outside_windows: dict
    base_samples: pa.Table
    motion: tuple[pa.Table | None, pa.Table | None]

    def in_laps(self, samples: pa.Table) -> pa.Table:
        return assign_laps(samples, self.laps, inside=True)


Fix = Callable[[pa.Table, CorrectionContext], pa.Table]


def best_motion(samples: pa.Table, context: CorrectionContext) -> pa.Table:
    """Apply the legacy motion selection independently to the two stored partitions."""
    parts = [samples.filter(pc.invert(pc.is_in(samples["channel"], value_set=pa.array(MOTION))))]
    for raw, verdict in zip(context.motion, (context.verdict, context.outside_windows)):
        if raw is None or not len(raw):
            continue
        kin = session_kinematics(raw, KinematicsVerdict.from_json(verdict))
        if kin is None:
            continue
        t = np.round(array(kin, "t_session_s") * 1000, 9)
        for name, source in zip(MOTION, MOTION_SOURCES):
            fix = kin[source] if source else pa.repeat("gps_channel", len(t))
            parts.append(samples_for(context.session_id, name, t, kin[name], fix))
    return concat(parts)


def infrared_range(samples: pa.Table, context: CorrectionContext) -> pa.Table:
    mask = pc.and_(
        pc.starts_with(samples["channel"], "surf_temp_"),
        pc.or_(pc.less_equal(samples["value"], -40), pc.greater_equal(samples["value"], 200)),
    )
    mask = pc.fill_null(mask, False)
    return samples.set_column(
        3, "value", pc.if_else(mask, pa.scalar(float("nan")), samples["value"])
    ).set_column(4, "fix", pc.if_else(mask, "infrared_range", samples["fix"]))


FIXES: dict[str, Fix] = {fn.__name__: fn for fn in (best_motion, infrared_range)}


@dataclass(frozen=True)
class Corrections:
    fixes: tuple[Fix, ...] = ()
    hold: dict[str, float] = field(default_factory=dict)
    use_vehicle_profile: bool = False
    _consumer_fixes: tuple[Fix, ...] = ()
    _consumer_hold: dict[str, float] = field(default_factory=dict)

    def __post_init__(self):
        object.__setattr__(self, "fixes", tuple(self.fixes))
        for pattern, seconds in (*self.hold.items(), *self._consumer_hold.items()):
            if (
                not isinstance(pattern, str)
                or not isinstance(seconds, (int, float))
                or not 0 <= seconds < np.inf
            ):
                raise ValueError(f"Invalid hold setting {pattern}: {seconds}")
        if not all(callable(fn) for fn in (*self.fixes, *self._consumer_fixes)):
            raise ValueError("Corrections.fixes must contain functions")

    def extend(
        self, *, fixes: Iterable[Fix] = (), hold: dict[str, float] | None = None
    ) -> Corrections:
        updated = dict(self._consumer_hold)
        for pattern, seconds in (hold or {}).items():
            updated.pop(pattern, None)
            updated[pattern] = seconds
        consumer_fixes = (*self._consumer_fixes, *fixes)
        return replace(self, _consumer_fixes=consumer_fixes, _consumer_hold=updated)

    def with_vehicle(self, settings: dict) -> Corrections:
        if not isinstance(settings, dict):
            raise ValueError("Vehicle corrections must be a mapping")
        unknown = settings.keys() - {"fixes", "hold"}
        if unknown:
            raise ValueError(f"Unknown vehicle correction settings: {unknown}")
        if not isinstance(settings.get("hold", {}), dict):
            raise ValueError("Vehicle correction hold must be a mapping")
        try:
            vehicle_fixes = tuple(FIXES[name] for name in settings.get("fixes", []))
        except KeyError as exc:
            raise ValueError(f"Unknown vehicle fix {exc.args[0]}") from exc
        hold: dict[str, float] = {}
        for mapping in (self.hold, settings.get("hold", {}), self._consumer_hold):
            for pattern, seconds in mapping.items():
                hold.pop(pattern, None)
                hold[pattern] = seconds
        return Corrections((*self.fixes, *vehicle_fixes, *self._consumer_fixes), hold)

    def hold_seconds(self, channel: str) -> float | None:
        for pattern, seconds in reversed(tuple(self.hold.items())):
            if fnmatchcase(channel, pattern):
                return seconds
        return None


RAW = Corrections()
DEFAULT = Corrections((best_motion, infrared_range), {"gear": 2.5, "tpms_*": 5}, True)
SIM = DEFAULT.extend(
    hold={"throttle_*": 2.5, "brake_bar": 2.5, "rear_brake_bar": 2.5, "engine_rpm": 2.5}
)
