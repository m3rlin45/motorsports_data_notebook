"""The shared table of maneuver windows: coasts, pulls, shifts and braking (issue #799).

The rules are those of :mod:`.samples`. A session is first split into blocks that hold no gap and no
rejected fix, and each block is read alone, so that no window can cross one.
"""

from __future__ import annotations

import hashlib
import os
from collections.abc import Callable, Iterator
from dataclasses import fields, replace
from pathlib import Path

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq

from . import circuit as circ
from . import geometry as geo
from . import samples as smp
from .car import GEAR_TOL, SHIFT_GAP_S, complete_sets, gear_sets_by_day, with_gears
from .cli import default_tracks
from .gates import GateItem, GateReport, md_table

WINDOWS_VERSION = 3
KINDS = ("coast", "pull", "shift", "braking", "turn")
#: The shortest eligible window of any kind.
WINDOW_MIN_S = smp.ZONE_MIN_S
GEAR_MAX = 9
#: A "coast" the tyres push along harder than this is idle creep or a failed throttle channel.
DRIVEN_G = 0.05
SCHEMA = pa.schema(
    [
        ("window_id", pa.string()),
        ("session_id", pa.string()),
        ("car", pa.string()),
        ("layout_id", pa.string()),
        ("lap_num", pa.int32()),  # of the first fix
        ("kind", pa.string()),
        ("turn_type", pa.string()),
        ("source", pa.string()),  # the channel it was found in
        ("start_ms", pa.float64()),  # first and last fix, on the session clock
        ("end_ms", pa.float64()),
        ("reason", pa.string()),  # why it is excluded; null for an eligible window
    ]
)


def _take(sig: smp.Signals, part: slice) -> smp.Signals:
    """The signals over ``part`` of the session's fixes."""
    n = len(sig.geom)

    def _cut(obj: smp.Signals | geo.SessionGeometry) -> dict:
        per_fix = ((f.name, getattr(obj, f.name)) for f in fields(obj))
        return {k: v[part] for k, v in per_fix if isinstance(v, np.ndarray) and len(v) == n}

    return replace(sig, geom=replace(sig.geom, **_cut(sig.geom)), **_cut(sig))


def _blocks(sig: smp.Signals, *needs: np.ndarray) -> Iterator[smp.Signals]:
    """The stretches without a gap or a rejected fix where every series of ``needs`` has a value."""
    geom = sig.geom
    t = geom.t
    rejected = np.concatenate([geom.t_implausible, geom.t_discard])
    rejected = rejected[np.isfinite(rejected)]
    ok = np.isfinite(geom.speed) & ~np.isin(t, rejected)
    for series in needs:
        ok &= np.isfinite(series)
    cut = np.concatenate([[True], np.diff(geom.seg) != 0])
    after = np.searchsorted(t, rejected)
    cut[after[after < len(t)]] = True
    block = np.cumsum(cut)
    for first, last in smp.runs(ok):
        edges = first + 1 + np.flatnonzero(np.diff(block[first : last + 1]))
        for a, b in zip([first, *edges], [*edges, last + 1]):
            yield _take(sig, slice(int(a), int(b)))


Span = tuple[int, int, str | None]


def _long_enough(t: np.ndarray, first: int, last: int) -> bool:
    return bool(t[last] - t[first] >= WINDOW_MIN_S - 1e-6)


def _selected(
    sig: smp.Signals, active: np.ndarray, rules: list[tuple[str, np.ndarray]]
) -> Iterator[Span]:
    """Each run of ``active``: the parts of it that pass every rule, or the whole of it with the
    first rule that leaves no part long enough."""
    t = sig.geom.t
    for first, last in smp.runs(active & (sig.geom.speed >= smp.MIN_SPEED_MS)):
        left = np.ones(last - first + 1, bool)
        for reason, passes in rules:
            left &= passes[first : last + 1]
            parts = [(first + a, first + b) for a, b in smp.runs(left)]
            parts = [p for p in parts if _long_enough(t, *p)]
            if not parts:
                yield first, last, reason
                break
        else:
            yield from ((a, b, None) for a, b in parts)


def _motion(sig: smp.Signals) -> list[tuple[str, np.ndarray]]:
    grade = np.zeros(len(sig.geom)) if sig.grade is None else sig.grade
    return [
        ("no_acceleration", np.isfinite(sig.lat_g) & np.isfinite(sig.long_g)),
        ("off_circuit", np.isfinite(grade)),
    ]


def _coasts(sig: smp.Signals) -> Iterator[Span]:
    rules = [("short", smp.coast_held(sig)), *_motion(sig)]
    rules.append(("cornering", smp.in_straight_line(sig)))
    grade = np.zeros(len(sig.geom)) if sig.grade is None else sig.grade
    drive = circ.tire_long_g(sig.long_g, grade)
    for first, last, reason in _selected(sig, smp.coasting(sig), rules):
        if reason is None and np.median(drive[first : last + 1]) > DRIVEN_G:
            reason = "driven"
        yield first, last, reason


def _pulls(sig: smp.Signals) -> Iterator[Span]:
    rules = [("short", smp.full_held(sig)), *_motion(sig)]
    if np.isfinite(sig.gear).any():
        rules.append(("shift", _steady_gear(sig)))
    return _selected(sig, smp.full_throttle(sig), rules)


def _steady_gear(sig: smp.Signals) -> np.ndarray:
    """In a gear and clear of shifts: loggers read 0 or 100 while they cannot tell the gear, which on
    the Inferno 86 is about a second of every shift."""
    in_gear = (sig.gear >= 1) & (sig.gear <= GEAR_MAX)
    return np.asarray(smp.clear_of_shifts(sig) & in_gear)


def _shifts(sig: smp.Signals) -> Iterator[Span]:
    t, gear = sig.geom.t, sig.gear
    for first, last in smp.runs(~_steady_gear(sig)):
        if np.all(gear[first : last + 1] == gear[first]):
            continue  # the start or end of the block, or no gear all through it
        read = gear[first : last + 1]
        reason = None
        if first == 0 or last == len(gear) - 1:
            reason = "cut_off"
        elif np.min(sig.geom.speed[first : last + 1]) < smp.MIN_SPEED_MS:
            reason = "slow"
        elif gear[first] == gear[last]:
            reason = "same_gear"
        elif np.count_nonzero(np.diff(read[(read >= 1) & (read <= GEAR_MAX)])) > 1:
            reason = "several_shifts"
        elif t[last] - t[first] > SHIFT_GAP_S[1] + 2 * smp.SHIFT_CLEAR_S:
            reason = "long"
        yield first, last, reason


def _brakings(sig: smp.Signals) -> Iterator[Span]:
    for first, last in smp.brake_spans(sig):
        reason = None
        if first == 0 or last == len(sig.geom) - 1:
            reason = "cut_off"
        elif not _long_enough(sig.geom.t, first, last):
            reason = "short"
        else:
            usable = np.ones(last - first + 1, bool)
            for name, passes in _motion(sig):
                usable &= passes[first : last + 1]
                if reason is None and usable.sum() < 3:
                    reason = name
        yield first, last, reason


def day_gears(root: Path, cache_dir: Path | None) -> dict[str, dict[int, float]]:
    """KK-SII gear ratios in m/s per thousand rpm, completed across compatible days."""
    th = smp.car_tables(root, cache_dir=cache_dir, tracks_dir=default_tracks()).throttle
    if th.empty:
        return {}
    return complete_sets(gear_sets_by_day(with_gears(th[th["car"] == "KK-SII"])))[0]


def infer_gears(sig: smp.Signals, ratios: dict[int, float]) -> np.ndarray:
    """Stable gears on one continuous block, zero between them."""
    gear = np.zeros(len(sig.geom))
    ratio = sig.geom.speed * 1000 / np.where(sig.rpm > 0, sig.rpm, np.nan)
    for g, value in ratios.items():
        for a, b in smp.runs(np.abs(ratio / value - 1) <= GEAR_TOL):
            if sig.geom.t[b] - sig.geom.t[a] >= 0.3 - 1e-6:
                gear[a : b + 1] = g
    return gear


def _inferred_shifts(sig: smp.Signals) -> Iterator[Span]:
    fixes = np.flatnonzero(sig.gear)
    for i in np.flatnonzero(np.diff(sig.gear[fixes])):
        a, b = fixes[i : i + 2]
        if sig.geom.t[b] - sig.geom.t[a] <= 1.5 + 1e-6:
            yield a, b, None if sig.geom.speed[a : b + 1].min() >= smp.MIN_SPEED_MS else "slow"


def session_windows(
    sig: smp.Signals,
    session_id: str,
    car: str,
    layout_id: str,
    ratios: dict[int, float] | None = None,
) -> pa.Table:
    """The windows of one session (:data:`SCHEMA`), in time order."""
    throttle, brake = sig.info["throttle_channel"], sig.info["brake_channel"]
    whole = None
    if layout_id in geo.EXCLUDED_LAYOUTS:
        whole = "layout"
    elif not sig.geom.lag.scatter_deg <= geo.LAG_SCATTER_MAX_DEG:
        whole = "receiver"
    found: list[tuple[str, str, Callable, tuple[np.ndarray, ...]]] = []
    if throttle and brake:
        found.append(("coast", throttle, _coasts, (sig.throttle, sig.brake)))
    if throttle:
        pull_needs = (sig.throttle,) if ratios is None else (sig.throttle, sig.rpm)
        found.append(("pull", throttle, _pulls, pull_needs))
    if ratios is None:
        found.append(("shift", "gear", _shifts, (sig.gear,)))
    else:
        found.append(("shift", "inferred", _inferred_shifts, (sig.rpm,)))
    found.append(("braking", brake or "speed_ms", _brakings, (sig.brake if brake else sig.long_g,)))
    if "mu" in sig.info:
        from .turns import windows

        found.append(("turn", "steer_deg", windows, ()))
    rows = []
    for kind, source, read, needs in found:
        for block in ([sig] if kind == "turn" else _blocks(sig, *needs)):
            if ratios is not None and kind in ("pull", "shift"):
                block = replace(block, gear=infer_gears(block, ratios))
            t_ms = np.round(block.geom.t * 1000.0, 3)
            for first, last, reason in read(block):
                rows.append(
                    {
                        "window_id": f"{session_id}:{kind}:{t_ms[first]:.0f}",
                        "session_id": session_id,
                        "car": car,
                        "layout_id": layout_id,
                        "lap_num": int(block.geom.lap_num[first]),
                        "kind": kind,
                        "source": source,
                        "turn_type": reason if kind == "turn" else None,
                        "start_ms": float(t_ms[first]),
                        "end_ms": float(t_ms[last]),
                        "reason": whole or (None if kind == "turn" else reason),
                    }
                )
    rows.sort(key=lambda r: (r["start_ms"], KINDS.index(r["kind"])))
    return pa.Table.from_pylist(rows, schema=SCHEMA)


def _signature(root: Path, layouts: list[str]) -> str:
    h = hashlib.sha256(
        f"windows-v{WINDOWS_VERSION}:{smp.TABLES_VERSION}:{geo._index_signature(root)}".encode()
    )
    for key in layouts:
        circuit = circ.load_circuit(key)
        h.update(circuit.fingerprint.encode() if circuit is not None else b"no survey")
    return h.hexdigest()


def maneuver_windows(root: Path, *, cache_dir: Path | None = None) -> pa.Table:
    """The windows of every session on a known layout, over all its laps."""
    root = Path(root)
    sessions = geo.load_sessions(root)
    sessions = sessions[(sessions["status"] != "error") & sessions["layout_id"].isin(geo.LAYOUTS)]
    signature = _signature(root, sorted(sessions["layout_id"].unique())).encode()
    path = Path(cache_dir) / "maneuver_windows.parquet" if cache_dir is not None else None
    if path is not None and path.exists():
        if (pq.read_schema(path).metadata or {}).get(b"lapsim.signature") == signature:
            return pq.read_table(path)
    gears = day_gears(root, cache_dir) if (sessions["car"] == "KK-SII").any() else {}
    parts = [SCHEMA.empty_table()]
    for row in sessions.sort_values("session_id").itertuples(index=False):
        sig = smp.session_signals(root, str(row.session_id), str(row.layout_id))
        if sig is not None:
            from . import turns

            if row.car in turns.MU:
                turns.read(root, row.session_id, sig, {"car": row.car})
            ratios = gears.get(str(row.date), {}) if row.car == "KK-SII" else None
            parts.append(
                session_windows(sig, str(row.session_id), str(row.car), str(row.layout_id), ratios)
            )
    table = pa.concat_tables(parts).combine_chunks()
    table = table.replace_schema_metadata({b"lapsim.signature": signature})
    if path is not None:
        path.parent.mkdir(parents=True, exist_ok=True)
        part = path.with_name(f"{path.name}.{os.getpid()}.part")
        pq.write_table(table, part)
        os.replace(part, path)
    return table


def window_counts(table: pa.Table, *by: str) -> pa.Table:
    """Eligible and excluded windows, and the sessions they come from, per group of ``by``."""
    excluded = pc.is_valid(table["reason"])
    flags = table.append_column("excluded", pc.cast(excluded, pa.int64()))
    flags = flags.append_column("eligible", pc.cast(pc.invert(excluded), pa.int64()))
    counts = flags.group_by(list(by)).aggregate(
        [("eligible", "sum"), ("excluded", "sum"), ("session_id", "count_distinct")]
    )
    counts = counts.select([*by, "eligible_sum", "excluded_sum", "session_id_count_distinct"])
    return counts.rename_columns([*by, "eligible", "excluded", "sessions"]).sort_by(
        [(name, "ascending") for name in by]
    )


def report_windows(root: Path, *, cache_dir: Path | None = None) -> GateReport:
    """Build the table, or read it from the cache, and count it."""
    table = maneuver_windows(root, cache_dir=cache_dir)
    rep = GateReport("C1W", "maneuver windows (`lapsim maneuver-windows`)")
    kinds = window_counts(table, "kind").to_pylist()
    rep.items.append(
        GateItem(
            "Windows by maneuver, layout and car",
            None,
            "; ".join(f"{k['kind']} {k['eligible']} eligible, {k['excluded']} not" for k in kinds),
            detail=md_table(
                window_counts(table, "kind", "turn_type", "layout_id", "car").to_pandas()
            ),
        )
    )
    why = table.filter(pc.is_valid(table["reason"]))
    rep.items.append(
        GateItem(
            "Why windows are excluded",
            None,
            f"{len(why)} of {len(table)}",
            detail=md_table(
                window_counts(why, "kind", "reason").drop_columns(["eligible"]).to_pandas()
            ),
        )
    )
    return rep
