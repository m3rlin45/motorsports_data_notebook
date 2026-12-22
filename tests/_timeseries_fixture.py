from __future__ import annotations

from pathlib import Path
from datetime import date
import json

import numpy as np
import pandas as pd
import pyarrow as pa

from motorsports_data_notebook.tire_etl.archive import telemetry_root, write_indexes
from motorsports_data_notebook.tire_etl.dataset import (
    FAMILIES,
    build_timeseries_table,
    channel_family,
    timeseries_summary,
    write_timeseries,
)
from motorsports_data_notebook.tire_etl.kinematics import AxisCheck, KinematicsVerdict


def write_session_timeseries(
    root: Path,
    session_id: str,
    frame: pd.DataFrame | pa.Table,
    *,
    partition: str = "2026-01",
    accel_source: str = "imu",
    gyro_source: str = "none",
    windows: str = "",
    lap_times_s: dict[int, float] | None = None,
) -> Path:
    df = frame.to_pandas() if isinstance(frame, pa.Table) else frame.copy()
    df = df.reset_index(drop=True)
    n = len(df)
    lap = (
        df["lap_num"].to_numpy(dtype=np.int64)
        if "lap_num" in df.columns
        else np.ones(n, dtype=np.int64)
    )
    if "t_session_s" in df.columns:
        t_sess = df["t_session_s"].to_numpy(dtype=np.float64)
    else:
        # Stack the laps end to end on a session clock.
        t_lap = df["t_lap_s"].to_numpy(dtype=np.float64)
        t_sess = np.empty(n)
        offset = 0.0
        for ln in sorted(set(lap.tolist())):
            m = lap == ln
            t_sess[m] = t_lap[m] + offset
            offset += lap_times_s[ln] if lap_times_s else float(np.nanmax(t_lap[m])) + 1.0
    if "t_lap_s" in df.columns:
        t_lap_s = df["t_lap_s"].to_numpy(dtype=np.float64)
    else:
        t_lap_s = np.empty(n)
        for ln in set(lap.tolist()):
            m = lap == ln
            t_lap_s[m] = t_sess[m] - t_sess[m].min()
    stint = df["stint_id"].to_numpy(dtype=np.int64) if "stint_id" in df.columns else np.ones(n, int)
    order = np.lexsort((t_sess, lap))
    sample_idx = np.empty(n, dtype=np.int64)
    for ln in set(lap.tolist()):
        m = np.flatnonzero(lap[order] == ln)
        sample_idx[order[m]] = np.arange(len(m))
    keys = {
        "lap_num": pa.array(lap.astype(np.int16)),
        "stint_id": pa.array(stint.astype(np.int16)),
        "sample_idx": pa.array(sample_idx.astype(np.int32)),
        "t_session_s": pa.array(t_sess, type=pa.float64()),
        "t_lap_s": pa.array(t_lap_s.astype(np.float32)),
    }
    parts = []
    for fam in FAMILIES:
        cols = [c for c in df.columns if channel_family(c) == fam]
        if not cols:
            continue
        tbl = dict(keys)
        for c in cols:
            typ = pa.float64() if c in ("gps_lat", "gps_lon") else pa.float32()
            tbl[c] = pa.array(df[c].to_numpy(dtype=np.float64), type=typ)
        parts.append((fam, fam, pa.table(tbl)))
    table = build_timeseries_table(session_id, parts)
    out = root / "timeseries" / partition
    out.mkdir(parents=True, exist_ok=True)
    path = out / f"{session_id}.parquet"
    verdict = KinematicsVerdict(
        accel_source=accel_source,
        gyro_source=gyro_source,
        ref_lap=None,
        windows=windows,
        checks={"imu_lat": AxisCheck(candidate="imu", axis="lat", slope=1.0)},
    )
    write_timeseries(table, path, summary=timeseries_summary(table), kinematics=verdict.to_json())
    write_telemetry_fixture(root, session_id, table, verdict, partition, lap_times_s)
    return path


def write_telemetry_fixture(
    root: Path,
    session_id: str,
    table: pa.Table,
    verdict: KinematicsVerdict,
    partition: str,
    lap_times_s: dict[int, float] | None = None,
) -> None:
    """Index an existing synthetic native sample table with an empty supplement."""
    lap = table["lap_num"].to_numpy()
    t_sess = table["t_session_s"].to_numpy()
    t_lap_s = table["t_lap_s"].to_numpy()
    stint = table["stint_id"].to_numpy()
    archive = telemetry_root(root)
    arcs = []
    for num in sorted(set(lap.tolist())):
        m = lap == num
        start_ms = int(round((t_sess[m] - t_lap_s[m]).min() * 1000))
        end_ms = (
            start_ms + round(lap_times_s[num] * 1000)
            if lap_times_s
            else int(round(t_sess[m].max() * 1000)) + 1
        )
        arcs.append(
            dict(
                session_id=session_id,
                lap_num=int(num),
                stint_id=int(stint[m][0]),
                lap_type="out" if num == 0 else "full",
                start_ms=start_ms,
                end_ms=end_ms,
            )
        )
    write_indexes(
        archive,
        [
            dict(
                recordings=[
                    dict(
                        recording_id=session_id,
                        session_id=session_id,
                        offset_ms=0,
                        car="test",
                        vehicle="test",
                        layout_id=None,
                        date=date.fromisoformat(partition + "-01"),
                    )
                ],
                laps=arcs,
                verdicts=[
                    dict(
                        session_id=session_id,
                        partition=partition,
                        verdict=json.dumps(verdict.to_json()),
                        outside_windows="{}",
                    )
                ],
                catalog=[],
            )
        ],
    )
    write_timeseries(table.slice(0, 0), archive / "supplements" / f"{session_id}.parquet")


def empty_telemetry(root: Path) -> None:
    write_indexes(telemetry_root(root), [], replace_all=True)
