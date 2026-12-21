"""Summarize installed-sensor evidence and enumerate window target dependencies."""

from __future__ import annotations

import argparse
import csv
import json
from collections import Counter, defaultdict
from pathlib import Path

import numpy as np
import pyarrow.parquet as pq

from motorsports_data_notebook.tire_etl import dataset
from motorsports_data_notebook.tire_etl.aggregates import channel_series
from motorsports_data_notebook.tire_etl.kinematics import verdict_from_metadata, _gps_reference
from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader, offline_values


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("dataset", type=Path)
    parser.add_argument("windows", type=Path)
    args = parser.parse_args()
    reader = TelemetryReader(args.dataset, mode="refined")
    groups: Counter = Counter()
    overlap: Counter = Counter()
    tpms_gyro: Counter = Counter()
    fuji: Counter = Counter()
    evidence: dict = defaultdict(list)
    candidates: dict = {}
    args.windows.parent.mkdir(parents=True, exist_ok=True)
    with args.windows.open("w", newline="") as out:
        writer = csv.writer(out)
        writer.writerow(
            [
                "session_id",
                "layout",
                "car",
                "powertrain",
                "window_start_s",
                "window_end_s",
                "motion_source",
                "yaw_source",
                "raw_gyro_present",
                "raw_gyro_hz",
                "gps_yaw_hz",
                "input_dependencies",
                "selection_dependencies",
                "independent_yaw_score",
                "reference_needed",
            ]
        )
        for p in sorted((reader.root / "sessions").glob("*.parquet")):
            for row in pq.read_table(p).to_pylist():
                sid, layout, car = row["session_id"], row["layout_id"], row["car"]
                path = dataset.timeseries_path(reader.root, sid)
                if path is None:
                    continue
                meta = dataset.timeseries_metadata(path)
                verdict = verdict_from_metadata(meta["kinematics"])
                if not verdict:
                    continue
                rates = {c: tb["rate_hz"] for tb in meta["timebases"] for c in tb["channels"]}
                has_both = {"yaw_rate_dps", "gps_yaw_rate_dps"} <= rates.keys()
                groups[(car, layout, verdict.gyro_source)] += 1
                if has_both:
                    overlap[(car, layout)] += 1
                    if row["has_tpms"] and verdict.gyro_source == "imu":
                        tpms_gyro[(car, layout)] += 1
                engine = "original" if str(row["date"]) < "2026-06-01" else "replacement"
                if car != "Inferno 86":
                    engine = "unknown"
                elif layout == "fuji_gp":
                    fuji[(engine, verdict.gyro_source, bool(row["has_tpms"]))] += 1
                    e = row["kin_imu_yaw_slope"]
                    if e is not None and np.isfinite(e):
                        evidence[(engine, verdict.gyro_source)].append(float(e))
                if (
                    has_both
                    and layout in ("fuji_gp", "tsukuba_2000")
                    and car in ("Inferno 86", "KK-F", "KK-F-V2", "KK-SII")
                ):
                    candidates.setdefault((car, layout, engine, verdict.gyro_source), sid)
                # Independent heading doesn't exist in schema 9. Even raw
                # selected gyro was qualified using a GPS-derived target.
                for i, code in enumerate(verdict.windows):
                    t = (i + verdict.window_first) * verdict.window_s
                    yaw = verdict.gyro_source if code not in ("D", "-") else "unusable"
                    writer.writerow(
                        [
                            sid,
                            layout,
                            car,
                            engine,
                            t,
                            t + verdict.window_s,
                            code,
                            yaw,
                            "yaw_rate_dps" in rates,
                            rates.get("yaw_rate_dps"),
                            rates.get("gps_yaw_rate_dps"),
                            "imu" if yaw == "imu" else "gps" if yaw == "gps_position" else "",
                            "gps",
                            "no",
                            "independent heading at known reference point and calibrated clock",
                        ]
                    )

    timing = []
    for case, sid in sorted(candidates.items()):
        gps = reader.native(
            sid, ["gps_yaw_rate_dps", "gps_lat", "gps_lon", "speed_ms"], family="gps"
        )
        raw = reader.native(sid, ["yaw_rate_dps"], family="gyro")
        if gps is None or raw is None:
            continue
        reference = _gps_reference(gps, strict=True, intervals=reader.intervals(sid))
        if reference is None:
            continue
        t, v = reference["t"], reference["yaw"]
        u, w = channel_series(raw, "yaw_rate_dps", "t_session_s")
        # Uniformly thin the reference for the cross-correlation diagnostic.
        # Native rates and values remain unchanged.
        t, v = t[::5], v[::5]
        blocks = reader.intervals(sid)
        scores = []
        for delay in np.linspace(-0.25, 0.25, 51):
            shifted = offline_values(t + delay, u, w, intervals=blocks)
            ok = (
                np.isfinite(shifted)
                & np.isfinite(v)
                & (np.abs(v) > 5)
                & (np.abs(v) < 100)
                & (np.abs(shifted) < 100)
            )
            if ok.sum() >= 100:
                corr = np.corrcoef(v[ok], shifted[ok])[0, 1]
                slope = np.polyfit(v[ok], shifted[ok], 1)[0]
                scores.append((float(corr), float(delay), float(slope), int(ok.sum())))
        if scores:
            best = max(scores)
            zero = min(scores, key=lambda score: abs(score[1]))
            timing.append(
                dict(
                    case=list(case),
                    session=sid,
                    raw_correlation=zero[0],
                    raw_slope=zero[2],
                    aligned_correlation=best[0],
                    trial_delay_s=best[1],
                    aligned_slope=best[2],
                    matched=best[3],
                )
            )

    def rows(counts):
        return [list(k) + [n] for k, n in sorted(counts.items(), key=lambda kv: str(kv[0]))]

    print(
        json.dumps(
            {
                "release_id": reader.release_id,
                "version": reader.signature,
                "calibration_id": reader.calibration_id,
                "selected_yaw_counts": rows(groups),
                "native_gyro_gps_overlap": rows(overlap),
                "tpms_selected_gyro_gps_overlap": rows(tpms_gyro),
                "inferno_fuji": rows(fuji),
                "inferno_fuji_reference_lap_slope": [
                    list(k) + [len(x), min(x), max(x)] for k, x in sorted(evidence.items())
                ],
                "paired_rate_timing_diagnostics": timing,
            },
            indent=2,
        )
    )


if __name__ == "__main__":
    main()
