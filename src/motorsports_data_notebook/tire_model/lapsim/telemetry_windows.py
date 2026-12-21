"""Versioned selections for both telemetry consumers and independent blocked folds.

Window eligibility is an index over shared measurements. Existing tire and lap
model feature and scoring rules are downstream of this index.
"""

from __future__ import annotations

import argparse
from collections import Counter, defaultdict
from concurrent.futures import ProcessPoolExecutor
import hashlib
import json
import multiprocessing
import os
from pathlib import Path
from typing import Any

import numpy as np

from ...tire_etl.telemetry import TelemetryReader

WINDOW_VERSION = 1
SPLIT_VERSION = 1
STEP_S = 0.2
CORNERS = ("fl", "fr", "rl", "rr")
PRESSURE = tuple(f"tpms_press_{c}_bar" for c in CORNERS)
TEMPERATURE = tuple(f"tpms_temp_{c}_c" for c in CORNERS)
MOTION = ("speed_ms", "lat_g", "long_g", "yaw_rate_dps")
CONTROLS = ("throttle_pct", "throttle_deg", "brake_bar", "gear", "pitch_rate_dps", "gps_alt_m")
CHANNELS = MOTION + PRESSURE + TEMPERATURE + CONTROLS
LAYOUTS = ("fuji_gp", "tsukuba_2000", "sodegaura")


def digest(value: Any) -> str:
    return hashlib.sha256(
        json.dumps(value, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()
    ).hexdigest()


def identity(kind: str, *parts: Any) -> str:
    return f"{kind}:{digest(parts)}"


def _number(value: float) -> float | None:
    return float(value) if np.isfinite(value) else None


def _runs(labels: np.ndarray) -> list[tuple[int, int]]:
    if not len(labels):
        return []
    boundaries = np.flatnonzero(np.r_[True, labels[1:] != labels[:-1], True])
    return [(int(left), int(right)) for left, right in zip(boundaries[:-1], boundaries[1:])]


def lap_bounds(native, laps: list[dict]) -> tuple[list[dict], list[dict]]:
    """Recover the logger lap start from its two native clocks, at ms precision.

    Lap duration includes gaps. An interval without any native key has no
    absolute timestamp in schema 9 and is reported unresolved.
    """
    starts = {}
    if native is not None and len(native):
        numbers = native["lap_num"].to_numpy()
        clock = native["t_session_s"].to_numpy() - native["t_lap_s"].to_numpy()
        for lap in np.unique(numbers):
            t = clock[numbers == lap]
            starts[int(lap)] = round(float(np.median(t)), 3)
    known, unresolved = [], []
    for lap in sorted(laps, key=lambda row: row["lap_num"]):
        start = starts.get(lap["lap_num"])
        if start is None or lap["lap_time_s"] <= 0:
            unresolved.append({**lap, "reason": "no_native_lap_clock"})
            continue
        known.append({**lap, "start_s": start, "end_s": round(start + lap["lap_time_s"], 3)})
    known.sort(key=lambda row: (row["start_s"], row["lap_num"]))
    for i, lap in enumerate(known[:-1]):
        following = known[i + 1]
        if lap["end_s"] > following["start_s"]:
            # Distinguish a restart with an overlapping interval from floating
            # point noise. The prefix retains the observed wall-clock time.
            lap["logger_end_s"] = lap["end_s"]
            lap["end_s"] = following["start_s"]
            lap["clock_overlap"] = True
    unresolved.extend(
        {**lap, "reason": "fully_overlapping_lap_clock"}
        for lap in known
        if lap["end_s"] <= lap["start_s"]
    )
    return [lap for lap in known if lap["end_s"] > lap["start_s"]], unresolved


def _identity_tokens(records: dict, sources: list[dict]) -> dict[str, set[str]]:
    """Use the archive's decoded duplicates, native groups and camera digests.

    Unresolved companions also link their candidate sessions conservatively.
    """
    result = {
        sid: set(row.get("source_ids", [])) | set(row.get("duplicate_groups", []))
        for sid, row in records.items()
    }
    for source in sources:
        sids = set(source.get("candidate_session_ids", [])) | {source.get("session_id")}
        tokens = {
            f"{key}:{source[key]}"
            for key in (
                "source_id",
                "digest",
                "decoded_digest",
                "duplicate_group",
                "archive_group_key",
                "companion_csv_source_id",
            )
            if source.get(key)
        }
        if csv_id := source.get("companion_csv_source_id"):
            tokens.add(f"source_id:{csv_id}")
        for sid in sids & result.keys():
            result[sid].update(tokens)
    return result


def session_index(release, conditions: dict[str, str]) -> dict[str, dict]:
    tokens = _identity_tokens(release.session_records, release.sources)
    result = {}
    for sid, record in sorted(release.session_records.items()):
        config = record.get("config", {})
        engine = config.get("engine", {})
        engine_value = engine.get("value")
        result[sid] = {
            "session_id": sid,
            "session_key": record["session_key"],
            "source_ids": record.get("source_ids", []),
            "source_tokens": sorted(tokens[sid]),
            "date": record["date"],
            "car": record["car"] or "unknown",
            "layout_id": record["layout_id"],
            "powertrain": engine_value if engine_value is not None else "unknown",
            "powertrain_status": engine.get("status", "unknown"),
            "condition": conditions.get(sid) or "unknown",
            "tire_set": config.get("tire_set"),
            "tire_compound": config.get("tire_compound"),
            "tire_observations": config.get("tire_observations", []),
            "status": record.get("status", "unknown"),
            "has_tpms": record.get("has_tpms", False),
        }
    return result


def _entry(measured: dict, index: int) -> dict:
    return {name: _number(measured[name].value[index]) for name in CHANNELS}


def _maneuvers(measured: dict, t: np.ndarray, lap_no: np.ndarray) -> np.ndarray:
    """Fixed, absolute measurement thresholds, applied without track/pace priors."""
    speed = measured["speed_ms"].value
    lat = measured["lat_g"].value
    longitudinal = measured["long_g"].value
    throttle = measured["throttle_pct"].value
    brake = measured["brake_bar"].value
    gear = measured["gear"].value
    pitch = measured["pitch_rate_dps"].value
    motion = np.logical_and.reduce([measured[channel].valid for channel in MOTION])
    moving = motion & (speed >= 5.0)
    straight = np.abs(lat) <= 0.15
    labels = np.full(len(t), "other_moving", dtype="U24")
    labels[~motion] = "motion_gap"
    labels[motion & ~moving] = "slow"
    labels[measured["speed_ms"].valid & (speed <= 1.39)] = "stop"
    labels[moving & (np.abs(lat) >= 0.35)] = "steady_turn"
    labels[moving & straight & (np.abs(longitudinal) <= 0.1) & (throttle <= 5) & (brake <= 1)] = (
        "coast"
    )
    labels[moving & (longitudinal >= 0.15) & (throttle >= 80)] = "pull"
    labels[
        moving & (longitudinal >= 0.15) & ~np.isfinite(throttle) & (labels == "other_moving")
    ] = "pull_candidate"
    labels[moving & ((longitudinal <= -0.3) | (brake > 2))] = "braking"
    # Crest candidates require negative pitch rate at speed. This is an
    # observation label only, not a validation of road vertical curvature.
    labels[moving & (speed >= 15) & (pitch < -2) & (labels == "other_moving")] = "crest_candidate"
    if len(t) > 1:
        # Logger altitude supplies a grade-sign change without a learned track
        # line. Require one-second sides within the same lap.
        altitude = measured["gps_alt_m"].value
        if len(t) > 10:
            k = np.arange(5, len(t) - 5)
            rising = altitude[k] - altitude[k - 5] >= 0.3
            falling = altitude[k + 5] - altitude[k] <= -0.3
            continuous = (lap_no[k - 5] == lap_no[k + 5]) & (t[k + 5] - t[k - 5] <= 2.01)
            crest = k[rising & falling & continuous & moving[k] & (speed[k] >= 15)]
            labels[crest[labels[crest] == "other_moving"]] = "crest_candidate"
        same_lap = lap_no[1:] == lap_no[:-1]
        close = np.diff(t) <= STEP_S * 1.01
        shift = (
            same_lap
            & close
            & np.isfinite(gear[1:])
            & np.isfinite(gear[:-1])
            & (gear[1:] != gear[:-1])
        )
        reversal = same_lap & close & (lat[1:] * lat[:-1] < 0)
        # A turn reversal spans the zero crossing; both shoulders must have
        # measurable lateral acceleration within one second on this lap.
        for i in np.flatnonzero(reversal) + 1:
            a, b = max(0, i - 5), min(len(lat), i + 5)
            if (
                np.all(lap_no[a:b] == lap_no[i])
                and np.all(moving[a:b])
                and np.max(lat[a:b]) >= 0.25
                and np.min(lat[a:b]) <= -0.25
            ):
                labels[a:b] = "reversal"
        labels[np.flatnonzero(shift & moving[1:] & moving[:-1]) + 1] = "shift"
    # Single corrupt spikes cannot define a steady turn, stop, pull or coast.
    for a, b in _runs(labels):
        if b - a < 3 and labels[a] in (
            "steady_turn",
            "coast",
            "pull",
            "pull_candidate",
            "braking",
        ):
            labels[a:b] = "other_moving" if moving[a] else "slow"
    return labels


def _quality(measured: dict, a: int, b: int) -> dict:
    quality = {}
    for name, reading in measured.items():
        reasons = dict(sorted(Counter(reading.reason[a:b]).items()))
        sources = dict(sorted(Counter(str(src) for src in reading.source[a:b] if src).items()))
        quality[name] = {
            "valid": int(reading.valid[a:b].sum()),
            "reasons": reasons,
            "sources": sources,
        }
    return quality


def _window(base: dict, level: str, kind: str, start: float, end: float, **fields) -> dict:
    return {
        **base,
        "window_id": identity(
            "window",
            WINDOW_VERSION,
            base["session_key"],
            level,
            kind,
            start,
            end,
            fields.get("event_source_id"),
        ),
        "level": level,
        "kind": kind,
        "start_s": float(start),
        "end_s": float(end),
        "elapsed_s": round(end - start, 6),
        **fields,
    }


def _eligibility(quality: dict, n: int) -> dict:
    dynamics = n > 0 and all(quality[channel]["valid"] == n for channel in MOTION)
    pressure = n > 0 and all(quality[channel]["valid"] == n for channel in PRESSURE)

    def reasons(names):
        return sorted(
            {
                f"{name}:{reason}"
                for name in names
                for reason in quality[name]["reasons"]
                if reason not in ("", "valid", "ok", "substituted")
            }
        )

    return {
        "dynamics_eligible": dynamics,
        "tire_eligible": pressure,
        "dynamics_exclusions": [] if dynamics else reasons(MOTION) or ["no_measurements"],
        "tire_exclusions": [] if pressure else reasons(PRESSURE) or ["no_measurements"],
    }


def _context(row: dict) -> dict:
    return {k: v for k, v in row.items() if k != "source_tokens"}


def _session_windows(
    root: Path, row: dict, laps: list[dict], restarts: list[dict]
) -> tuple[list[dict], list[dict]]:
    reader = TelemetryReader(root, mode="refined")
    native = reader.native(row["session_id"], [])
    bounds, unresolved = lap_bounds(native, laps)
    base = _context(row)
    if not bounds:
        return [], [
            {
                "session_id": row["session_id"],
                "reason": "no_timeline",
                "status": row["status"],
                "laps": unresolved,
            }
        ]
    # Every cell represents its half-open interval to the next cell or the lap
    # end. Query at the start, retaining a short final cell and off-track time.
    clocks = [
        lap["start_s"]
        + np.arange(max(1, int(np.ceil((lap["end_s"] - lap["start_s"]) / STEP_S - 1e-8)))) * STEP_S
        for lap in bounds
    ]
    t = np.concatenate(clocks)
    lap_no = np.repeat([lap["lap_num"] for lap in bounds], [len(clock) for clock in clocks])
    stint = np.repeat([lap["stint_id"] for lap in bounds], [len(clock) for clock in clocks])
    measured = {
        channel: reader.aligned(
            row["session_id"],
            channel,
            t,
            mode="offline" if channel in MOTION else "causal",
            stint=stint,
        )
        for channel in CHANNELS
    }
    valid = np.logical_and.reduce([measured[channel].valid for channel in MOTION])
    pressure = np.logical_and.reduce([measured[channel].valid for channel in PRESSURE])
    labels = _maneuvers(measured, t, lap_no)
    output, by_stint = [], defaultdict(list)
    cursor = 0
    previous = None
    for lap, clock in zip(bounds, clocks):
        a, b = cursor, cursor + len(clock)
        cursor = b
        lap_base = {
            **base,
            "stint_id": lap["stint_id"],
            "stint_key": lap.get("stint_key"),
            "lap_num": lap["lap_num"],
            "lap_key": lap.get("lap_key"),
            "lap_type": lap["lap_type"],
            "outlap_from_pit": lap["outlap_from_pit"],
            "inlap": lap["is_inlap"],
        }
        quality = _quality(measured, a, b)
        info = {
            "entry_state": _entry(measured, a),
            "quality": quality,
            "n_grid": b - a,
            **_eligibility(quality, b - a),
        }
        if previous is not None and previous["end_s"] < lap["start_s"]:
            output.append(
                _window(
                    base,
                    "interval",
                    "recording_gap",
                    previous["end_s"],
                    lap["start_s"],
                    stint_id=previous["stint_id"],
                    stint_key=previous.get("stint_key"),
                    next_stint_id=lap["stint_id"],
                    lap_num=None,
                    n_grid=0,
                    entry_state=None,
                    quality={},
                    dynamics_eligible=False,
                    tire_eligible=False,
                    dynamics_exclusions=["unrecorded_interval"],
                    tire_exclusions=["unrecorded_interval"],
                )
            )
        output.append(
            _window(
                lap_base,
                "lap",
                lap["lap_type"],
                lap["start_s"],
                lap["end_s"],
                clock_overlap=lap.get("clock_overlap", False),
                logger_end_s=lap.get("logger_end_s", lap["end_s"]),
                **info,
            )
        )
        by_stint[lap["stint_id"]].append((lap, a, b))
        # Split on the actual shared validity outcome as well as maneuver. A
        # motion-only interval stays present, including on an out-lap.
        signature = np.char.add(
            np.char.add(labels[a:b], valid[a:b].astype(str)), pressure[a:b].astype(str)
        )
        for left, right in _runs(signature):
            i, j = a + left, a + right
            start = round(float(t[i]), 6)
            end = round(float(t[j]) if j < b else lap["end_s"], 6)
            quality = _quality(measured, i, j)
            values = measured["long_g"].value[i:j]
            longitudinal_mean = _number(np.mean(values)) if np.isfinite(values).all() else None
            output.append(
                _window(
                    lap_base,
                    "interval",
                    str(labels[i]),
                    start,
                    end,
                    n_grid=j - i,
                    entry_state=_entry(measured, i),
                    quality=quality,
                    longitudinal_mean_g=longitudinal_mean,
                    **_eligibility(quality, j - i),
                )
            )
        previous = lap
    for stint_id, pieces in sorted(by_stint.items()):
        first, a, _ = pieces[0]
        last, _, b = pieces[-1]
        quality = _quality(measured, a, b)
        start, end = first["start_s"], last["end_s"]
        gaps = round(end - start - sum(lap["end_s"] - lap["start_s"] for lap, _, _ in pieces), 6)
        info = _eligibility(quality, b - a)
        if gaps > 0:
            for consumer in ("dynamics", "tire"):
                info[f"{consumer}_eligible"] = False
                info[f"{consumer}_exclusions"].append("unrecorded_interval")
        output.append(
            _window(
                {
                    **base,
                    "stint_id": stint_id,
                    "stint_key": first.get("stint_key"),
                    "lap_num": None,
                },
                "stint",
                "stint",
                start,
                end,
                n_grid=b - a,
                entry_state=_entry(measured, a),
                quality=quality,
                unrecorded_s=gaps,
                **info,
            )
        )
    # Individual recording starts retain restart provenance as point events.
    for source in restarts:
        offset = source.get("offset_ms")
        if offset is None:
            unresolved.append({"reason": "unknown_restart_clock", "source_id": source["source_id"]})
            continue
        offset_s = offset / 1000
        containing = next(
            (lap for lap in bounds if lap["start_s"] <= offset_s < lap["end_s"]), None
        )
        output.append(
            _window(
                base,
                "event",
                "restart",
                offset_s,
                offset_s,
                event_source_id=source["source_id"],
                lap_num=containing["lap_num"] if containing else None,
                stint_id=containing["stint_id"] if containing else None,
                lap_key=containing.get("lap_key") if containing else None,
                stint_key=containing.get("stint_key") if containing else None,
                entry_state=None,
                quality={},
                n_grid=0,
                dynamics_eligible=False,
                tire_eligible=False,
                dynamics_exclusions=["point_event"],
                tire_exclusions=["point_event"],
            )
        )
    tire_notes = [
        note for note in row.get("tire_observations", []) if note.get("new_tires") is True
    ]
    if tire_notes:
        output.append(
            _window(
                base,
                "event",
                "tire_change_observation",
                bounds[0]["start_s"],
                bounds[-1]["end_s"],
                timing="session_only",
                tire_evidence=tire_notes,
                lap_num=None,
                stint_id=None,
                entry_state=None,
                quality={},
                n_grid=0,
                dynamics_eligible=False,
                tire_eligible=False,
                dynamics_exclusions=["time_unknown"],
                tire_exclusions=["time_unknown"],
            )
        )
    return output, [{"session_id": row["session_id"], **lap} for lap in unresolved]


def _cell(row: dict) -> tuple[str, str, str]:
    return row["car"], row["powertrain"], row["layout_id"]


def _cross_date_duplicates(sessions: dict) -> dict[str, list[str]]:
    dates = defaultdict(set)
    for row in sessions.values():
        for token in row["source_tokens"]:
            dates[token].add(row["date"])
    return {token: sorted(days) for token, days in sorted(dates.items()) if len(days) > 1}


def assert_independent(fold: dict, sessions: dict) -> None:
    """Ensure whole dates and shared source identities cannot straddle roles."""
    days: dict[str, str] = {}
    tokens: dict[str, str] = {}
    session_roles: dict[str, str] = {}
    for role in ("train", "development", "blind"):
        for sid in fold["roles"][role]:
            row = sessions[sid]
            if (row["date"] in fold["blind_dates"]) != (role == "blind"):
                raise ValueError(f"Prospective date has wrong membership: {sid}")
            if sid in session_roles:
                raise ValueError(f"Shared session {sid}")
            session_roles[sid] = role
            if days.setdefault(row["date"], role) != role:
                raise ValueError(f"Shared date {row['date']}")
            for token in row["source_tokens"]:
                if tokens.setdefault(token, role) != role:
                    raise ValueError(f"Cross-split duplicate {token}")
    if set(session_roles) & set(fold["roles"]["excluded"]):
        raise ValueError("Excluded session has another membership")
    if set(session_roles) | set(fold["roles"]["excluded"]) != set(sessions):
        raise ValueError("Fold does not account for every session")
    for key, role in (("fit_sessions", "train"), ("score_sessions", fold["scored_role"])):
        for sid in fold[key]:
            row = sessions[sid]
            if (
                session_roles.get(sid) != role
                or row["car"] != fold["car"]
                or row["powertrain"] != fold["powertrain"]
            ):
                raise ValueError(f"Wrong split or powertrain: {sid}")
            if role == "train" and row["layout_id"] not in fold["train_layouts"]:
                raise ValueError(f"Test layout leaked into fit: {sid}")
            if role != "train" and (
                row["layout_id"] != fold["test_layout"] or row["date"] not in fold["test_dates"]
            ):
                raise ValueError(f"Wrong scored layout: {sid}")
            if row["condition"] != "dry":
                raise ValueError(f"Non-dry observation selected for dry test: {sid}")
    if fold["kind"] == "prospective" and fold["fit_sessions"] and fold["score_sessions"]:
        if max(sessions[sid]["date"] for sid in fold["fit_sessions"]) >= min(
            sessions[sid]["date"] for sid in fold["score_sessions"]
        ):
            raise ValueError("Prospective fit contains future observations")


def blocked_splits(sessions: dict, release_id: str) -> dict:
    # Reserve the latest observed date (across all its regimes) in each
    # car/configuration/layout cell before assigning any other set. Dates
    # touched by a cross-date duplicate are quarantined in their entirety.
    collisions = _cross_date_duplicates(sessions)
    quarantined = {day for days in collisions.values() for day in days}
    all_dates = {r["date"] for r in sessions.values()} - quarantined
    cells = defaultdict(set)
    for row in sessions.values():
        if row["layout_id"] in LAYOUTS and row["date"] in all_dates:
            cells[_cell(row)].add(row["date"])
    future = {max(days) for days in cells.values()}
    historical = all_dates - future
    folds = []

    def make(kind, cell, test_dates, train_dates, train_layouts):
        car, engine, layout = cell
        roles: dict[str, list[str]] = {"train": [], "development": [], "blind": [], "excluded": []}
        scored_role = "blind" if kind == "prospective" else "development"
        fit, score = [], []
        for sid, row in sorted(sessions.items()):
            day = row["date"]
            if day in future:
                role = "blind"
            elif day in test_dates:
                role = "development"
            elif day in train_dates:
                role = "train"
            else:
                role = "excluded"
            roles[role].append(sid)
            if (
                row["car"] != car
                or row["powertrain"] != engine
                or row["condition"] != "dry"
                or row["status"] != "ok"
            ):
                continue
            if role == "train" and row["layout_id"] in train_layouts:
                fit.append(sid)
            elif role == scored_role and day in test_dates and row["layout_id"] == layout:
                score.append(sid)
        fold = {
            "kind": kind,
            "car": car,
            "powertrain": engine,
            "test_layout": layout,
            "train_layouts": list(train_layouts),
            "test_dates": sorted(test_dates),
            "blind_dates": sorted(future),
            "roles": roles,
            "scored_role": scored_role,
            "fit_sessions": fit,
            "score_sessions": score,
            "configuration_limit": "engine_history_unknown" if engine == "unknown" else None,
        }
        fold["fold_id"] = identity("fold", SPLIT_VERSION, release_id, fold)
        assert_independent(fold, sessions)
        folds.append(fold)

    for cell, days in sorted(cells.items()):
        for day in sorted(days & historical):
            make("date", cell, {day}, historical - {day}, (cell[2],))
        reserved = days & future
        make(
            "prospective", cell, reserved, {d for d in historical if d < min(reserved)}, (cell[2],)
        )

    transfers = {
        ("Inferno 86", "first engine"): LAYOUTS,
        ("Inferno 86", "second engine"): LAYOUTS,
        ("KK-SII", "unknown"): ("fuji_gp", "tsukuba_2000"),
        ("KK-F", "KK-F"): ("fuji_gp", "tsukuba_2000"),
        ("KK-F-V2", "KK-F-V2"): ("fuji_gp", "tsukuba_2000"),
    }
    for (car, engine), layouts in transfers.items():
        for layout in layouts:
            cell = (car, engine, layout)
            test_dates = cells.get(cell, set()) & historical
            # The target layout is absent from diagnostic fit data at every date.
            # Whole dates occupied by tests cannot contain a train session even
            # if another car or circuit participated in that day.
            make(
                "layout",
                cell,
                test_dates,
                historical - test_dates,
                [donor for donor in layouts if donor != layout],
            )
    return {
        "split_version": SPLIT_VERSION,
        "release_id": release_id,
        "prospective_dates": sorted(future),
        "quarantined_dates": sorted(quarantined),
        "duplicate_tokens": collisions,
        "session_index": sessions,
        "folds": folds,
    }


def standing_splits(release) -> dict:
    """Record the exact historical calculator population via its own selector."""
    from ...tire_etl.telemetry import MODE_ENV
    from ..validate import _pick_holdout_sessions
    from .pressure_gate import load_production

    previous = os.environ.get(MODE_ENV)
    os.environ[MODE_ENV] = "compatibility"
    try:
        prod = load_production(release.dataset_root)
        sessions = session_index(release, prod.conditions)
        folds = []
        for k in range(20):
            held = _pick_holdout_sessions(
                prod.sessions,
                prod.raw_laps,
                fold=k,
                n_per_bucket=2,
                min_bucket_size=10,
                rain_min_bucket_size=3,
                seed=0,
                session_condition=prod.conditions,
            )
            if not held:
                break
            train = sorted(prod.trained - set(held))
            test = sorted(held)
            train_tokens = {token for sid in train for token in sessions[sid]["source_tokens"]}
            test_tokens = {token for sid in test for token in sessions[sid]["source_tokens"]}
            train_days = {sessions[sid]["date"] for sid in train}
            test_days = {sessions[sid]["date"] for sid in test}
            folds.append(
                {
                    "fold_id": identity("standing", release.id, k, train, test),
                    "fold": k,
                    "train": train,
                    "test": test,
                    "shared_dates": sorted(train_days & test_days),
                    "shared_source_tokens": sorted(train_tokens & test_tokens),
                }
            )
    finally:
        if previous is None:
            os.environ.pop(MODE_ENV, None)
        else:
            os.environ[MODE_ENV] = previous
    return {
        "release_id": release.id,
        "split_version": SPLIT_VERSION,
        "selector": "validate._pick_holdout_sessions",
        "mode": "compatibility",
        "settings": {
            "max_folds": 20,
            "n_per_bucket": 2,
            "min_bucket_size": 10,
            "rain_min_bucket_size": 3,
            "seed": 0,
        },
        "session_index": sessions,
        "folds": folds,
        "limitations": "Session-level historical comparison, with same-date siblings and possible source aliases. Historical train membership records the pressure fit population, not a whole-date block. See #269.",
    }


def validate_windows(windows: list[dict]) -> None:
    """All elementary intervals are disjoint in each native session timeline."""
    ids = set()
    by_session = defaultdict(list)
    for row in windows:
        if row["window_id"] in ids:
            raise ValueError(f"Duplicate window {row['window_id']}")
        ids.add(row["window_id"])
        if row["level"] == "interval":
            by_session[row["session_id"]].append((row["start_s"], row["end_s"]))
    for sid, intervals in by_session.items():
        previous = -float("inf")
        for a, b in sorted(intervals):
            if b <= a or a < previous - 1e-6:
                raise ValueError(f"Overlapping or invalid elementary interval {sid}: {a}, {b}")
            previous = b


def fold_scores(
    folds: list[dict], observations: dict[str, list[dict]], sessions: dict
) -> list[dict]:
    """Compare observed maneuver distributions on independent data blocks.

    The train-date median is the reference for held-out distributions. Observed
    acceleration participates in maneuver selection, so these statistics provide
    no independent predictive validation credit.
    """
    results = []
    for fold in folds:
        train: dict[str, dict[str, list[float]]] = defaultdict(lambda: defaultdict(list))
        test: dict[str, dict[str, list[float]]] = defaultdict(lambda: defaultdict(list))
        for ids, side in ((fold["fit_sessions"], train), (fold["score_sessions"], test)):
            for sid in ids:
                for obs in observations.get(sid, []):
                    side[obs["kind"]][sessions[sid]["date"]].append(obs["longitudinal_mean_g"])
        for kind in (
            "steady_turn",
            "reversal",
            "coast",
            "pull",
            "pull_candidate",
            "shift",
            "braking",
            "crest_candidate",
        ):
            train_days = train[kind]
            test_days = test[kind]
            prediction = (
                float(np.median([np.median(values) for values in train_days.values()]))
                if len(train_days) >= 2
                else None
            )
            errors = (
                [np.asarray(values) - prediction for values in test_days.values()]
                if prediction is not None
                else []
            )
            bias = -float(np.mean([np.mean(values) for values in errors])) if errors else None
            mae = float(np.mean([np.mean(np.abs(values)) for values in errors])) if errors else None
            status = (
                "conditional_descriptive"
                if mae is not None
                else "insufficient_training_dates" if prediction is None else "no_test_observations"
            )
            # Unknown engine history cannot establish a matched powertrain
            # transfer even if a provisional same-car baseline can be fit.
            if fold["kind"] == "layout" and fold["powertrain"] == "unknown":
                status = "unverified_powertrain"
                prediction = bias = mae = None
            results.append(
                {
                    "fold_id": fold["fold_id"],
                    "fold_kind": fold["kind"],
                    "car": fold["car"],
                    "powertrain": fold["powertrain"],
                    "layout_id": fold["test_layout"],
                    "maneuver": kind,
                    "support": status,
                    "independent_target": False,
                    "train_dates": len(train_days),
                    "test_dates": len(test_days),
                    "train_windows": sum(map(len, train_days.values())),
                    "test_windows": sum(map(len, test_days.values())),
                    "training_median_g": prediction,
                    "descriptive_mae_g": mae,
                    "descriptive_bias_g": bias,
                }
            )
    return results


def _job(args):
    return _session_windows(*args)


def _file_hash(path: Path) -> str:
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def _json_write(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, sort_keys=True, allow_nan=False, indent=2) + "\n")


def build_windows(release, standing_release, output: Path, *, workers: int = 1) -> dict:
    from .geometry import load_sessions, load_laps, session_conditions

    reader = TelemetryReader(release, mode="refined")
    source_dir = Path(__file__).parent
    pin = {
        "release_id": release.id,
        "standing_release_id": standing_release.id,
        "windows_version": WINDOW_VERSION,
        "split_version": SPLIT_VERSION,
        "telemetry_signature": reader.signature,
        "grid_step_s": STEP_S,
        "selection_code_sha256": _file_hash(Path(__file__)),
        "selection_dependencies": {
            name: _file_hash(source_dir / name)
            for name in (
                "geometry.py",
                "pressure_gate.py",
                "../validate.py",
                "../cleaning.py",
                "../warmup_table.py",
                "../wetness.py",
                "../weather_record.py",
            )
        },
        "input_release_files": release.manifest["release_files"],
        "standing_input_release_files": standing_release.manifest["release_files"],
    }
    manifest_path = output / "manifest.json"
    if manifest_path.exists():
        existing = json.loads(manifest_path.read_text())
        if any(existing.get(key) != value for key, value in pin.items()):
            raise ValueError("Selection is frozen to other inputs; use a new output directory")
        expected = existing.pop("selection_id")
        if expected != identity("selection", existing):
            raise ValueError("Selection manifest identity mismatch")
        for name, expected_hash in existing["outputs"].items():
            if _file_hash(output / name) != expected_hash:
                raise ValueError(f"Frozen selection output changed: {name}")
        return {**existing, "selection_id": expected}
    sessions_raw = load_sessions(release.dataset_root)
    laps_raw = load_laps(release.dataset_root)
    conditions = {
        str(sid): str(condition)
        for sid, condition in session_conditions(
            release.dataset_root, sessions_raw, laps_raw
        ).items()
    }
    sessions = session_index(release, conditions)
    laps = defaultdict(list)
    lap_keys = {
        (row["session_id"], row["lap_num"]): row
        for row in json.loads((release.root / "laps.json").read_text())
    }
    for row in reader.laps(
        columns=[
            "session_id",
            "lap_num",
            "stint_id",
            "lap_type",
            "lap_time_s",
            "outlap_from_pit",
            "is_inlap",
        ],
    ).to_pylist():
        keys = lap_keys[(row["session_id"], row["lap_num"])]
        laps[row["session_id"]].append(
            {**row, "lap_key": keys["lap_key"], "stint_key": keys["stint_key"]}
        )
    sources = defaultdict(list)
    for source in release.sources:
        if source.get("included_input") and source.get("role") == "native":
            sources[source.get("session_id")].append(source)
    jobs = []
    for sid, row in sessions.items():
        native_sources = sorted(
            sources[sid], key=lambda source: (source.get("offset_ms") or 0, source["source_id"])
        )
        jobs.append((release.dataset_root, row, laps[sid], native_sources[1:]))
    output.mkdir(parents=True, exist_ok=True)
    coverage: dict[tuple[str, str, str, str, str], Counter[str]] = defaultdict(Counter)
    observations = defaultdict(list)
    unresolved = []
    examples = {}
    totals: Counter[str] = Counter()
    pool = (
        ProcessPoolExecutor(max_workers=workers, mp_context=multiprocessing.get_context("spawn"))
        if workers > 1
        else None
    )
    results = map(_job, jobs) if pool is None else pool.map(_job, jobs)
    try:
        with (output / "windows.jsonl").open("w") as stream:
            for windows, missing in results:
                unresolved.extend(missing)
                validate_windows(windows)
                intervals_by_stint = defaultdict(list)
                for row in windows:
                    if row["level"] == "interval":
                        intervals_by_stint[row.get("stint_id")].append(row)
                if "stint_across_gap" not in examples:
                    for row in windows:
                        if row["level"] != "stint":
                            continue
                        spans = intervals_by_stint[row["stint_id"]]
                        good = next(
                            (w for w in spans if w["dynamics_eligible"] and w["tire_eligible"]),
                            None,
                        )
                        rejected = next(
                            (
                                w
                                for w in spans
                                if not w["dynamics_eligible"] or not w["tire_eligible"]
                            ),
                            None,
                        )
                        if good and rejected:
                            examples["stint_across_gap"] = {
                                "stint_window": row["window_id"],
                                "session_id": row["session_id"],
                                "stint_id": row["stint_id"],
                                "elapsed_s": row["elapsed_s"],
                                "retained_window": good["window_id"],
                                "rejected_window": rejected["window_id"],
                                "dynamics_exclusions": rejected["dynamics_exclusions"],
                                "tire_exclusions": rejected["tire_exclusions"],
                            }
                            break
                for row in windows:
                    stream.write(
                        json.dumps(row, allow_nan=False, sort_keys=True, separators=(",", ":"))
                        + "\n"
                    )
                    totals[row["level"]] += 1
                    if row["level"] != "interval":
                        continue
                    key = (
                        row["car"],
                        row["layout_id"] or "unknown",
                        row["powertrain"],
                        row["condition"],
                        row["kind"],
                    )
                    cell = coverage[key]
                    cell["windows"] += 1
                    cell["elapsed_ms"] += round(row["elapsed_s"] * 1000)
                    dynamics, tire = row["dynamics_eligible"], row["tire_eligible"]
                    cell["eligible_dynamics"] += int(dynamics)
                    cell["eligible_tire"] += int(tire)
                    cell["both"] += int(dynamics and tire)
                    cell["motion_only"] += int(dynamics and not tire)
                    cell["tire_only"] += int(tire and not dynamics)
                    cell["neither"] += int(not dynamics and not tire)
                    for code in row["dynamics_exclusions"]:
                        cell[f"dynamics_excluded:{code}"] += 1
                    for code in row["tire_exclusions"]:
                        cell[f"tire_excluded:{code}"] += 1
                    if dynamics and row.get("longitudinal_mean_g") is not None:
                        observations[row["session_id"]].append(
                            {"kind": row["kind"], "longitudinal_mean_g": row["longitudinal_mean_g"]}
                        )
                        if not tire and not row["has_tpms"]:
                            examples.setdefault(
                                "motion_only",
                                {
                                    k: row[k]
                                    for k in (
                                        "window_id",
                                        "session_id",
                                        "stint_id",
                                        "start_s",
                                        "end_s",
                                        "dynamics_exclusions",
                                        "tire_exclusions",
                                    )
                                },
                            )
                    if tire and row.get("lap_type") == "out":
                        examples.setdefault(
                            "tire_outlap",
                            {
                                k: row[k]
                                for k in (
                                    "window_id",
                                    "session_id",
                                    "stint_id",
                                    "start_s",
                                    "end_s",
                                    "dynamics_exclusions",
                                    "tire_exclusions",
                                )
                            },
                        )
    finally:
        if pool is not None:
            pool.shutdown(cancel_futures=True)
    blocked = blocked_splits(sessions, release.id)
    _json_write(output / "blocked_splits.json", blocked)
    _json_write(output / "standing_splits.json", standing_splits(standing_release))
    _json_write(output / "fold_scores.json", fold_scores(blocked["folds"], observations, sessions))
    coverage_rows = [
        {
            **dict(zip(("car", "layout_id", "powertrain", "condition", "maneuver"), key)),
            **dict(cell),
        }
        for key, cell in sorted(coverage.items())
    ]
    by_car_layout: dict[tuple[str, str], Counter[str]] = defaultdict(Counter)
    for row in sessions.values():
        by_car_layout[(row["car"], row["layout_id"] or "unknown")]["sessions"] += 1
    for (car, layout, _, _, _), counts in coverage.items():
        by_car_layout[(car, layout)].update(counts)
    _json_write(
        output / "coverage.json",
        {
            "counts_by_level": dict(totals),
            "cells": coverage_rows,
            "by_car_layout": [
                {"car": key[0], "layout_id": key[1], **dict(counts)}
                for key, counts in sorted(by_car_layout.items())
            ],
            "examples": examples,
            "unresolved": unresolved,
        },
    )
    manifest = {
        **pin,
        "outputs": {
            name: _file_hash(output / name)
            for name in (
                "windows.jsonl",
                "blocked_splits.json",
                "standing_splits.json",
                "fold_scores.json",
                "coverage.json",
            )
        },
    }
    manifest["selection_id"] = identity("selection", manifest)
    _json_write(output / "manifest.json", manifest)
    return manifest


def main() -> None:
    from ...tire_etl.release import open_release

    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--releases-dir", type=Path, required=True)
    parser.add_argument("--release-id", required=True)
    parser.add_argument(
        "--standing-release-id", help="Pinned release with baseline standing fold membership"
    )
    parser.add_argument("--output-dir", type=Path, required=True)
    parser.add_argument("--workers", type=int, default=1)
    args = parser.parse_args()
    if args.workers < 1:
        parser.error("--workers must be at least one")
    release = open_release(args.releases_dir, args.release_id)
    standing = (
        release
        if not args.standing_release_id or args.standing_release_id == release.id
        else open_release(args.releases_dir, args.standing_release_id)
    )
    manifest = build_windows(release, standing, args.output_dir, workers=args.workers)
    print(json.dumps(manifest, indent=2))


if __name__ == "__main__":
    main()
