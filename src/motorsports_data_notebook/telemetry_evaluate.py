"""Capture M0 consumer results and replay paired scorecards from saved observations.

This file can also be executed directly from a later checkout while the Python
environment imports the pinned earlier checkout's real tire and lap consumers.
"""

from __future__ import annotations

import argparse
import json
import sys
from typing import TYPE_CHECKING, Any
from types import SimpleNamespace
import time
from pathlib import Path

import numpy as np
import pandas as pd
import pyarrow.parquet as pq

if TYPE_CHECKING or __package__:
    from .telemetry_evaluation import (
        Metric,
        Parameter,
        Run,
        compare_bundles,
        digest,
        observation_id,
        write_bundle,
    )
else:
    from telemetry_evaluation import (
        Metric,
        Parameter,
        Run,
        compare_bundles,
        digest,
        observation_id,
        write_bundle,
    )

CORNERS = ("fl", "fr", "rl", "rr")
LAYOUTS = ("fuji_gp", "tsukuba_2000", "sodegaura")
ATOL = 1e-8

PRESSURE_METRICS = {
    "hot_pressure": Metric(
        "hot gauge pressure",
        "bar",
        "tire_fit",
        "TPMS lap-end pressure",
        "observed",
        (
            "prior anchor pressure",
            "prior anchor temperature",
            "pace",
            "compound",
            "weather",
            "fold training data",
            "end speed (target correction)",
        ),
        "N flying laps after anchor",
        "standing strict calculator holdout",
        ATOL,
        "wall seconds for strict holdout",
        target_atol=ATOL,
        input_sources=("tpms_anchor", "gps", "weather", "training_observations"),
        target_sources=("tpms_lap_end",),
    ),
    "warmup_gas": Metric(
        "effective gas temperature",
        "degC",
        "tire_fit",
        "inferred lap-end gas temperature",
        "inferred",
        (
            "prior anchor pressure",
            "prior anchor temperature",
            "pace",
            "compound",
            "weather",
            "fold training data",
            "end speed (target correction)",
        ),
        "N flying laps after anchor",
        "standing strict calculator holdout",
        ATOL,
        "wall seconds for strict holdout",
        target_atol=ATOL,
        input_sources=("tpms_anchor", "gps", "weather", "training_observations"),
        target_sources=("tpms_lap_end", "tpms_anchor", "gps"),
    ),
}
MOTION_METRICS = {
    "speed": Metric(
        "speed on fixed reference path",
        "m/s",
        "conditional",
        "GPS speed at path node",
        "observed",
        ("recorded lap time", "pinned track", "pinned car model", "weather condition"),
        "complete lap",
        "reference fixed-time solver",
        ATOL,
        "wall seconds for lap capture",
        target_atol=ATOL,
        input_sources=("gps", "committed_track", "committed_car", "weather"),
        target_sources=("gps",),
    ),
    "heat": Metric(
        "lap-mean tire heat proxy",
        "g*m/s",
        "conditional",
        "logged motion heat proxy",
        "inferred",
        (
            "recorded lap time",
            "pinned track",
            "pinned car model",
            "pinned share fit",
            "weather condition",
        ),
        "complete lap",
        "reference fixed-time solver",
        ATOL,
        "wall seconds for lap capture",
        target_atol=ATOL,
        input_sources=("gps", "committed_track", "committed_car", "weather", "committed_share"),
        target_sources=("gps", "committed_track", "committed_share"),
    ),
}


def _finite(value: Any) -> float:
    return float(value) if pd.notna(value) and np.isfinite(float(value)) else float("nan")


def _status(target: float, prediction: float, reason: str = "") -> tuple[str, str]:
    if not np.isfinite(target):
        return "missing_target", reason or "no valid target"
    if not np.isfinite(prediction):
        return "failed", reason or "no finite prediction"
    return "scored", ""


def _folds(prod, options: dict) -> list[tuple[int, int, list[str]]]:
    from motorsports_data_notebook.tire_model.validate import _pick_holdout_sessions
    from motorsports_data_notebook.tire_model.lapsim.pressure_gate import fastest_sessions

    specs = []
    if options["fastest"]:
        selected, _ = fastest_sessions(prod, options["fastest"], options["min_bucket_size"])
        return [(0, fold, sorted(ids)) for fold, (_, ids) in enumerate(selected)]
    for draw, (seed, n) in enumerate(options["draws"]):
        for fold in range(max(1, options["n_folds"])):
            ids = _pick_holdout_sessions(
                prod.sessions,
                prod.raw_laps,
                n_per_bucket=n,
                min_bucket_size=options["min_bucket_size"],
                fold=fold,
                session_condition=prod.conditions,
                seed=seed,
            )
            if not ids:
                break
            specs.append((draw, fold, sorted(ids)))
    return specs


def _pace_bands(prod) -> dict[tuple[str, int], str]:
    from motorsports_data_notebook.tire_model.lapsim.car_holdout import fast_laps

    laps = prod.raw_laps.loc[prod.raw_laps["tire_usable"]].copy()
    sessions = prod.sessions.set_index("session_id")
    laps["raw_car"] = laps["session_id"].map(sessions["car"])
    laps["layout"] = laps["session_id"].map(sessions["layout_id"])
    laps["condition"] = laps["session_id"].map(prod.conditions)
    laps = laps[np.isfinite(laps["lap_time_s"])].drop_duplicates(["session_id", "lap_num"])
    bands: dict[tuple[str, int], str] = {}
    for _, cell in laps.groupby(["raw_car", "layout", "condition"]):
        times = cell["lap_time_s"].to_numpy(float)
        label = np.full(len(cell), "below_P75", dtype=object)
        for level in (75, 90, 95):
            label[fast_laps(times, level)] = f"P{level}"
        bands.update(zip(zip(cell["session_id"], cell["lap_num"]), label))
    return bands


def pressure_rows(root: Path, rows_path: Path, sessions_path: Path):
    from importlib.util import find_spec

    from motorsports_data_notebook.tire_model.lapsim import pressure_gate
    from motorsports_data_notebook.tire_model.lapsim.car import powertrain_of

    table = pq.read_table(rows_path)
    notes_table = pq.read_table(sessions_path)
    # Old checkouts have no reader, and legacy mutable paths predate this
    # metadata. On a pinned release require the identity from the actual gate
    # run, rather than labelling potentially stale captures with today's reader.
    if (
        root.name == "dataset"
        and (root.parent / "manifest.json").exists()
        and find_spec("motorsports_data_notebook.tire_etl.telemetry") is not None
    ):
        if not hasattr(pressure_gate, "holdout_reader_metadata"):
            raise ValueError("the reader checkout lacks holdout telemetry metadata support")
        expected = pressure_gate.holdout_reader_metadata(root)
        for path, captured in ((rows_path, table), (sessions_path, notes_table)):
            metadata = (captured.schema.metadata or {}).get(b"holdout.telemetry")
            if metadata is None or json.loads(metadata) != expected:
                raise ValueError(f"stale or mismatched holdout telemetry in {path}; rerun the gate")
    options = json.loads(table.schema.metadata[b"holdout.options"])
    if options != json.loads(notes_table.schema.metadata[b"holdout.options"]):
        raise ValueError("pressure row and session holdout options differ")
    if options["leaks"]:
        raise ValueError("standing pressure comparison requires strict inputs")
    raw, notes = table.to_pandas(), notes_table.to_pandas()
    for frame in (raw, notes):
        if "draw" not in frame:
            frame["draw"] = 0
    prod = pressure_gate.load_production(root)
    specs = _folds(prod, options)
    eligible_sessions = {(d, f, s) for d, f, ids in specs for s in ids}
    for frame in (raw, notes):
        actual_sessions = set(zip(frame["draw"], frame["fold"], frame["session_id"]))
        if actual_sessions - eligible_sessions:
            raise ValueError("saved pressure rows are outside the selected holdout folds")
    sessions = prod.sessions.set_index("session_id")
    bands = _pace_bands(prod)
    actual: dict[tuple[int, int, str, int, str, str], Any] = {
        (int(r.draw), int(r.fold), str(r.session_id), int(r.lap_num), str(r.corner), str(r.arm)): r
        for r in raw.itertuples(index=False)
    }
    if len(actual) != len(raw):
        raise ValueError("duplicate standing pressure rows")
    by_note: dict[tuple[int, int, str], Any] = {
        (int(r.draw), int(r.fold), str(r.session_id)): r for r in notes.itertuples(index=False)
    }
    if len(by_note) != len(notes):
        raise ValueError("duplicate standing pressure session notes")
    if options["arms"] == ["served"] and "served_steps" not in options:
        # The served-only gate records whether the exact cell can be answered.
        # A selected session with no prepared flying laps need not have a note.
        if not {"served", "why"}.issubset(notes.columns):
            raise ValueError("missing served coverage in pressure session notes")
        for note in by_note.values():
            if (
                not isinstance(note.served, (bool, np.bool_))
                or not isinstance(note.why, str)
                or note.served == bool(note.why)
            ):
                raise ValueError("inconsistent served coverage in pressure session notes")
        if any(key[:3] not in by_note or not by_note[key[:3]].served for key in actual):
            raise ValueError("scored pressure rows lack an answered session note")
    candidates: dict[str, list[Any]] = {
        str(sid): list(grp.itertuples(index=False))
        for sid, grp in prod.raw_laps.groupby("session_id", sort=False)
    }
    arms = [*options["arms"], *(f"served:{s}" for s in options.get("served_steps", []))]
    rows = []
    for draw, fold, ids in specs:
        for sid in ids:
            sess = sessions.loc[sid]
            car, date = str(sess["car"]), str(sess["date"])[:10]
            condition = prod.conditions.get(sid, "unknown")
            note = by_note.get((draw, fold, sid))
            for lap in candidates.get(sid, []):
                lap_num = int(lap.lap_num)
                for corner in CORNERS:
                    for arm in arms:
                        result = actual.pop((draw, fold, sid, lap_num, corner, arm), None)
                        for metric, target_col, pred_col, raw_col in (
                            (
                                "hot_pressure",
                                "P_hot_obs_bar",
                                "P_hot_pred_bar",
                                f"tpms_press_{corner}_end",
                            ),
                            (
                                "warmup_gas",
                                "T_hot_obs_c",
                                "T_hot_pred_c",
                                f"tpms_temp_{corner}_end",
                            ),
                        ):
                            row = {
                                "metric": metric,
                                "arm": arm,
                                "observation_id": observation_id(draw, fold, sid, lap_num, corner),
                                "session": sid,
                                "date": date,
                                "car": car,
                                "layout": sess["layout_id"],
                                "configuration": powertrain_of(car, date),
                                "condition": condition,
                                "wheel": corner,
                                "lap": lap_num,
                                "stint": getattr(lap, "stint_id", ""),
                                "fold": fold,
                                "draw": draw,
                                "pace_band": bands.get((sid, lap_num), "unknown"),
                                "phase": getattr(result, "anchor_kind", ""),
                                "lap_from_start": getattr(result, "n_flying", ""),
                                "raw_observed": _finite(getattr(lap, raw_col, np.nan)),
                                "anchor_s": _finite(getattr(result, "t_anchor_s", np.nan)),
                                "anchor_pressure_bar": _finite(
                                    getattr(result, "P_anchor_bar", np.nan)
                                ),
                                "anchor_temperature_c": _finite(
                                    getattr(result, "t_start_c", np.nan)
                                ),
                                "heat_input": _finite(getattr(result, "g2_used", np.nan)),
                                "heat_duration_s": _finite(getattr(result, "t_used_s", np.nan)),
                                "raw_tpms_temperature_c": _finite(
                                    getattr(result, "T_tpms_obs_c", np.nan)
                                ),
                            }
                            if result is not None:
                                target = _finite(getattr(result, target_col))
                                prediction = _finite(getattr(result, pred_col))
                                status, reason = _status(target, prediction)
                            else:
                                # Keep the raw measurement in the export even when the scoring
                                # target cannot be constructed. Gas is an inferred target.
                                target = row["raw_observed"] if metric == "hot_pressure" else np.nan
                                prediction = np.nan
                                if not getattr(lap, "tire_usable", False):
                                    status = "excluded"
                                    reason = str(
                                        getattr(lap, "exclude_reason", "") or "lap not tire usable"
                                    )
                                elif not np.isfinite(row["raw_observed"]):
                                    status, reason = "missing_target", "no lap-end TPMS observation"
                                elif (
                                    note is not None
                                    and arm != "calculator"
                                    and getattr(note, "why", "")
                                ):
                                    status, reason = "failed", str(note.why)
                                elif getattr(lap, "lap_type", "full") != "full":
                                    status, reason = "excluded", "not a complete flying lap"
                                else:
                                    status, reason = (
                                        "failed",
                                        "no scored flying lap/anchor/constants",
                                    )
                            rows.append(
                                row
                                | {
                                    "target": target,
                                    "prediction": prediction,
                                    "status": status,
                                    "reason": reason,
                                }
                            )
    if actual:
        raise ValueError("saved pressure rows do not map to source lap identities")
    # A session without TPMS cannot enter the standing pressure cohort, but it
    # can supply motion. Keep this inventory in a separate arm so it cannot
    # dilute the held-out calculator's pressure availability or error.
    if "has_tpms" in sessions:
        for inventory_sid, sess in sessions[~sessions["has_tpms"]].iterrows():
            for corner in CORNERS:
                rows.append(
                    {
                        "metric": "hot_pressure",
                        "arm": "pressure_inventory",
                        "observation_id": observation_id(str(inventory_sid), corner, "session"),
                        "session": str(inventory_sid),
                        "date": str(sess["date"])[:10],
                        "car": str(sess["car"]),
                        "layout": sess["layout_id"],
                        "wheel": corner,
                        "condition": prod.conditions.get(str(inventory_sid), "unknown"),
                        "fold": "outside standing cohort",
                        "phase": "session inventory",
                        "target": np.nan,
                        "prediction": np.nan,
                        "status": "missing_target",
                        "reason": "session has no TPMS",
                    }
                )
    return pd.DataFrame(rows), {
        "holdout": options,
        "frozen_folds": [{"draw": d, "fold": f, "sessions": ids} for d, f, ids in specs],
    }


def motion_rows(root: Path, cache_dir: Path, tracks_dir: Path, cars_dir: Path):
    from motorsports_data_notebook.tire_model.lapsim import (
        car,
        car_gate,
        geometry,
        heat,
        heat_gate,
        holdout,
        pace_gate,
        samples,
        solver,
    )

    index = geometry.clean_lap_index(root, cache_dir=cache_dir)
    sessions = geometry.load_sessions(root)
    models = pace_gate.load_models(cars_dir)
    tracks = pace_gate.load_tracks(tracks_dir)
    shares = holdout.production_shares(root)
    heat_candidates = index[index["clean"] & index["layout_id"].isin(LAYOUTS)]
    measured = heat_gate.tyres_frame_lap_heat(
        root,
        heat_candidates,
        shares,
        tracks_dir=tracks_dir,
        cache_dir=cache_dir,
    )
    heat_by_lap: dict[tuple[str, int], list[Any]] = {
        (str(r.session_id), int(str(r.lap_num))): [getattr(r, f"t_{wheel}") for wheel in CORNERS]
        for r in measured.itertuples(index=False)
    }
    rows = []
    for sess in sessions[sessions["layout_id"].isin(LAYOUTS)].itertuples(index=False):
        sid, layout, raw_car = str(sess.session_id), str(sess.layout_id), str(sess.car)
        date = str(sess.date)[:10]
        family = car.family_of(raw_car)
        candidates = index[index["session_id"] == sid].copy()
        if candidates.empty:
            candidates = pd.DataFrame(
                [
                    {
                        "lap_num": -1,
                        "stint_id": "",
                        "clean": False,
                        "clean_reason": "no lap index",
                        "condition": "unknown",
                    }
                ]
            )
        condition = str(candidates["condition"].iloc[0])
        track, model = tracks.get(layout), models.get(family)
        clean = candidates[candidates["clean"]].copy()
        sig = samples.session_signals(root, sid, layout, clean) if not clean.empty else None
        batch, predicted_heat = None, {}
        speed_by_lap: dict[int, Any] = {}
        if sig is not None and track is not None:
            # Use the real sample selector, with clean-lap eligibility independent of
            # the track-building pace filter.
            clean["basis"] = condition
            tables = samples.tables_on(sig, sid, track, clean)
            speed_by_lap = {
                int(lap): v
                for lap, v in zip(tables["speed_laps"]["lap_num"].tolist(), tables["speed"])
            }
            if model is not None and condition in {"dry", "wet"} and speed_by_lap:
                profile = solver.Profile.from_track(track)
                drive = car_gate.Drive(model).car(raw_car, date, sid)
                selected = clean.set_index("lap_num").loc[list(speed_by_lap)]
                batch = solver.solve_laps(
                    profile, drive, selected["lap_time_s"].to_numpy(float), wet=condition == "wet"
                )
                share = shares.get(raw_car, shares.get(family))
                if share is not None:
                    for batch_i, lap_num in enumerate(selected.index):
                        if batch.ok[batch_i]:
                            sim = solver.lap_from_nodes(
                                profile, drive, batch.v_node_ms[batch_i], batch.u[batch_i]
                            )
                            predicted_heat[lap_num] = heat.sim_heat(sim, share)
        positions = {lap: i for i, lap in enumerate(speed_by_lap)}
        for lap_data in candidates.to_dict("records"):
            lap = SimpleNamespace(**{str(k): v for k, v in lap_data.items()})
            common = {
                "arm": "reference",
                "session": sid,
                "date": date,
                "car": raw_car,
                "layout": layout,
                "condition": condition,
                "configuration": car.powertrain_of(raw_car, date) if model else "unknown",
                "stint": lap.stint_id,
                "lap": lap.lap_num,
                "maneuver": "complete lap",
                "fold": "committed models (conditional)",
                "has_tpms": bool(sess.has_tpms),
            }
            reason = ""
            if not lap.clean:
                reason = str(lap.clean_reason)
            elif sig is None:
                reason = "no session signals"
            elif track is None or model is None:
                reason = "missing pinned track or vehicle model"
            elif condition not in {"wet", "dry"}:
                reason = "unknown weather condition"
            elif lap.lap_num not in speed_by_lap:
                reason = "insufficient valid speed fixes"
            i = positions.get(lap.lap_num)
            solved = batch is not None and i is not None and batch.ok[i]
            v = speed_by_lap.get(lap.lap_num)
            # Twenty fixed stations of the pinned track, evenly spaced along the path.
            # Targets use actual node indices and keep all candidate stations in both arms.
            for station in range(20):
                node = station * track.n // 20 if track is not None else 0
                target = float(v[node]) if v is not None else np.nan
                prediction = (
                    float(batch.v_node_ms[i, node]) if solved and batch is not None else np.nan
                )
                status, why = ("excluded", reason) if reason else _status(target, prediction)
                rows.append(
                    common
                    | {
                        "metric": "speed",
                        "observation_id": observation_id(sid, lap.lap_num, station),
                        "station": station,
                        "target": target,
                        "prediction": prediction,
                        "status": status,
                        "reason": why,
                    }
                )
            for j, wheel in enumerate(CORNERS):
                target = heat_by_lap.get((sid, int(lap.lap_num)), [np.nan] * 4)[j]
                prediction = predicted_heat.get(lap.lap_num, [np.nan] * 4)[j]
                status, why = ("excluded", reason) if reason else _status(target, prediction)
                rows.append(
                    common
                    | {
                        "metric": "heat",
                        "observation_id": observation_id(sid, lap.lap_num, wheel),
                        "wheel": wheel,
                        "target": target,
                        "prediction": prediction,
                        "status": status,
                        "reason": why,
                    }
                )
    return pd.DataFrame(rows)


def _dataset_digests(root: Path) -> dict[str, str]:
    inputs = [
        p
        for p in root.glob("*")
        if p.is_file() and p.suffix in {".yaml", ".json", ".jsonl", ".parquet", ".txt"}
    ]
    # Glob the partition directories explicitly so linked release directories
    # are included even when pathlib's recursive glob does not follow symlinks.
    for pattern in (
        "sessions/*.parquet",
        "laps/*.parquet",
        "timeseries/*/*.parquet",
        "weather_hourly/*/*.parquet",
        "weather_amedas_10min/*/*.parquet",
        "session_notes/*.json",
    ):
        inputs.extend(root.glob(pattern))
    return {f"dataset/{p.relative_to(root)}": digest(p) for p in sorted(inputs)}


def _pressure_parameters(path: Path) -> list[Parameter]:
    """Register the fold artifacts the strict pressure gate wrote in its private cache."""
    parameters = []
    model = json.loads(path.read_text())
    for name, entries, value_key, error_key, count_key, unit in (
        (
            "K",
            model.get("K_buckets", []),
            "value_kelvin_per_g2",
            "stderr_kelvin_per_g2",
            "n_samples",
            "K/(g*m/s)",
        ),
        (
            "tau",
            model.get("tau_sec_by_car_corner_cond", []),
            "value_seconds",
            "stderr_seconds",
            "n_samples_used",
            "s",
        ),
    ):
        for entry in entries:
            key = entry.get("key", entry)
            configuration = "/".join(str(key.get(k, "?")) for k in ("car", "condition", "corner"))
            parameters.append(
                Parameter(
                    name,
                    unit,
                    entry[value_key],
                    path.name,
                    f"{entry.get(count_key, 0)} fitted observations",
                    str(entry.get(error_key, "unreported")),
                    configuration,
                    "assumed" if entry.get("from_prior", False) else "fitted",
                )
            )
    speed = model.get("energy_balance", {}).get("speed_pressure", {})
    for car, value in speed.get("kappa_by_car", {}).items():
        parameters.append(
            Parameter(
                "kappa",
                "s²/m²",
                value,
                path.name,
                "fold pressure fit",
                "not estimated in fit artifact",
                car,
                "fitted" if speed.get("fitted") else "assumed",
            )
        )
    return parameters


def _motion_parameters(cars_dir: Path) -> list[Parameter]:
    parameters = []
    for path in sorted(cars_dir.glob("*.json")):
        model = json.loads(path.read_text())
        if "car" not in model:
            continue
        cfg = str(model["car"])
        support = json.dumps(model.get("meta", {}).get("fitted_from", {}), sort_keys=True)
        parameters.append(
            Parameter(
                "mass",
                "kg",
                model["mass_kg"],
                path.name,
                "published car facts",
                "not recorded in artifact",
                cfg,
                "assumed" if model["mass_kg"] else "unresolved",
            )
        )
        for key, unit in (("mu_y", "1"), ("mu_b", "1"), ("onset_s", "s")):
            value = model.get("grip", {}).get(key)
            parameters.append(
                Parameter(
                    key,
                    unit,
                    value,
                    path.name,
                    support,
                    "not recorded in artifact",
                    cfg,
                    "fitted" if value is not None else "unresolved",
                )
            )
        value = model.get("power", {}).get("c_drag")
        parameters.append(
            Parameter(
                "c_drag",
                "1/m",
                value,
                path.name,
                support,
                "not recorded in artifact",
                cfg,
                "fitted" if value is not None else "unresolved",
            )
        )
    return parameters


def _reader_provenance(args) -> tuple[dict, dict]:
    # Record the consuming reader's own identity as well as the externally pinned
    # baseline ID. The old source revision has no telemetry package.
    digests = {}
    provenance = {}
    from importlib import import_module
    from importlib.util import find_spec

    if find_spec("motorsports_data_notebook.tire_etl.telemetry") is None:
        if not args.release_id.startswith("legacy-"):
            # A workflow may run the old consumer on a physical release
            # verified in the newer checkout. Verify the declared identity here
            # too, as the old consumer cannot import the release verifier.
            manifest = args.dataset.parent / "manifest.json"
            if (
                args.reader_mode != "legacy"
                or args.dataset.name != "dataset"
                or args.dataset.parent.name != args.release_id
                or not manifest.is_file()
                or json.loads(manifest.read_text())["release_id"] != args.release_id
            ):
                raise ValueError(
                    "the pinned consumer has no telemetry reader for the requested release"
                )
        provenance["reader_mode"] = "legacy"
    else:
        telemetry = import_module("motorsports_data_notebook.tire_etl.telemetry")
        reader = telemetry.TelemetryReader(args.dataset)
        if reader.mode != "refined":
            raise ValueError(
                "this evaluator requires the refined reader; "
                "use the historical checkout to capture other modes"
            )
        if args.release_id != reader.release_id:
            raise ValueError(
                f"expected release {args.release_id}, reader selected {reader.release_id}"
            )
        digests["reader_signature"] = reader.signature
        if args.calibration_id != reader.calibration_id:
            raise ValueError(
                f"expected calibration {args.calibration_id}, reader selected {reader.calibration_id}"
            )
        provenance["reader_mode"] = reader.mode
    if args.reader_mode is not None and provenance["reader_mode"] != args.reader_mode:
        raise ValueError(
            f"expected reader mode {args.reader_mode}, selected {provenance['reader_mode']}"
        )
    return provenance, digests


def _run(args, metrics, settings, runtime, extra_digests, parameters, reader_provenance):
    provenance, reader_digests = reader_provenance
    digests = _dataset_digests(args.dataset) | extra_digests | reader_digests
    digests["evaluation_source"] = digest(Path(__file__))
    digests["scorecard_source"] = digest(Path(__file__).with_name("telemetry_evaluation.py"))
    return Run(
        args.release_id,
        args.calibration_id,
        args.model_revision,
        args.selection_version,
        args.split,
        settings,
        digests,
        args.command_record or " ".join(sys.argv),
        runtime,
        metrics,
        parameters=tuple(parameters)
        + (
            Parameter(
                "comparison numerical tolerance",
                "metric units",
                ATOL,
                "#847 numerical equivalence protocol",
                "all paired scored rows",
                "absolute and relative tolerance for heat/speed",
                "fixed by comparison protocol",
                "assumed",
            ),
        ),
        provenance=provenance,
    )


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    subs = parser.add_subparsers(dest="command", required=True)
    for name in ("capture-pressure", "capture-motion"):
        c = subs.add_parser(name)
        for flag in ("dataset", "output"):
            c.add_argument(f"--{flag}", type=Path, required=True)
        for flag in ("release-id", "calibration-id", "model-revision", "selection-version"):
            c.add_argument(f"--{flag}", required=True)
        c.add_argument("--command-record")
        c.add_argument("--runtime-s", type=float)
        c.add_argument("--reader-mode", choices=("legacy", "refined"))
    p = subs.choices["capture-pressure"]
    p.add_argument("--rows", type=Path, required=True)
    p.add_argument("--sessions", type=Path, required=True)
    p.add_argument("--gsi-dir", type=Path)
    p.set_defaults(split="standing calculator holdout")
    m = subs.choices["capture-motion"]
    for flag in ("cache-dir", "tracks-dir", "cars-dir"):
        m.add_argument(f"--{flag}", type=Path, required=True)
    m.set_defaults(split="conditional replay (committed models)")
    c = subs.add_parser("compare")
    for flag in ("before", "after", "output"):
        c.add_argument(f"--{flag}", type=Path, required=True)
    c.add_argument(
        "--compatibility",
        action="store_true",
        help="Require numerical equivalence of saved bundles",
    )
    args = parser.parse_args()
    if args.command == "compare":
        report = compare_bundles(args.before, args.after, args.output)
        if args.compatibility:
            pair = pq.read_table(args.output / "pairs.parquet").to_pandas()
            bad = (pair["status_before"] != pair["status_after"]) | (
                pair["reason_before"].fillna("") != pair["reason_after"].fillna("")
            )
            for dim in (
                "car",
                "date",
                "layout",
                "configuration",
                "condition",
                "wheel",
                "stint",
                "lap_from_start",
                "phase",
                "pace_band",
                "fold",
                "draw",
            ):
                bad |= pair[f"{dim}_before"].fillna("") != pair[f"{dim}_after"].fillna("")
            for column in (
                "target",
                "prediction",
                "raw_observed",
                "anchor_s",
                "anchor_pressure_bar",
                "anchor_temperature_c",
                "heat_input",
                "heat_duration_s",
                "raw_tpms_temperature_c",
            ):
                if f"{column}_before" not in pair:
                    continue
                relative = np.where(pair["metric"].isin(MOTION_METRICS), ATOL, 0.0)
                bad |= ~np.isclose(
                    pair[f"{column}_before"],
                    pair[f"{column}_after"],
                    atol=ATOL,
                    rtol=relative,
                    equal_nan=True,
                )
            first = report["before"]["input_digests"]
            second = report["after"]["input_digests"]
            changed_inputs = sorted(
                name
                for name, value in first.items()
                if name.startswith("dataset/") and second.get(name) != value
            )
            print(
                f"Compatibility: {int(bad.sum())} of {len(pair)} observations changed; "
                f"{len(changed_inputs)} baseline data files changed"
            )
            if changed_inputs:
                print("Changed inputs: " + ", ".join(changed_inputs))
            return int(bad.any() or bool(changed_inputs))
        print(f"{report['rows_before']} before, {report['rows_after']} after")
        return 0
    reader_provenance = _reader_provenance(args)
    started = time.monotonic()
    if args.command == "capture-pressure":
        if args.runtime_s is None:
            parser.error("capture-pressure requires --runtime-s from the strict holdout run")
        rows, settings = pressure_rows(args.dataset, args.rows, args.sessions)
        extras = {
            "strict_holdout_rows": digest(args.rows),
            "strict_session_notes": digest(args.sessions),
        }
        metrics = PRESSURE_METRICS
        fits = sorted((args.rows.parent.parent / "pressure_folds").glob("*.json"))
        parameters = [parameter for fit in fits for parameter in _pressure_parameters(fit)]
        extras.update({f"pressure_folds/{fit.name}": digest(fit) for fit in fits})
        if args.gsi_dir is not None:
            extras.update(
                {
                    f"gsi/{p.relative_to(args.gsi_dir).as_posix()}": digest(p)
                    for p in sorted(args.gsi_dir.rglob("*"))
                    if p.is_file()
                }
            )
    else:
        rows = motion_rows(args.dataset, args.cache_dir, args.tracks_dir, args.cars_dir)
        extras = {
            f"{label}/{p.name}": digest(p)
            for label, folder in (("cars", args.cars_dir), ("tracks", args.tracks_dir))
            for p in sorted(folder.glob("*.json"))
        }
        settings = {
            "layouts": list(LAYOUTS),
            "stations": 20,
            "clean_lap_selector": True,
            "model_inputs": extras,
        }
        metrics = MOTION_METRICS
        parameters = _motion_parameters(args.cars_dir)
    run = _run(
        args,
        metrics,
        settings,
        args.runtime_s if args.runtime_s is not None else time.monotonic() - started,
        extras,
        parameters,
        reader_provenance,
    )
    write_bundle(args.output, run, rows)
    print(f"{len(rows)} observations in {args.output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
