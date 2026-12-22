"""Tests for the training-side cleaning: stale-TPMS masking, rebuilt
per-lap TPMS aggregates and the lap usability
filters. The dataset on disk is raw; these rules run when the model loads it."""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pandas as pd
import pyarrow as pa
import pyarrow.parquet as pq
import pyarrow.compute as pc
import pytest

from motorsports_data_notebook.tire_etl.aggregates import compute_corner_aggregates
from motorsports_data_notebook.telemetry import CorrectionContext, RAW, Telemetry
from motorsports_data_notebook.telemetry.corrections import concat, samples_for
from tests._timeseries_fixture import write_session_timeseries
from motorsports_data_notebook.tire_model.cleaning import (
    DRIFT_MIN_SCREENED,
    TPMS_PRESSURE_STEP_BAR,
    FilterConfig,
    _stale_prefix_len,
    apply_filters,
    clean_laps,
    drifting_tpms,
    gas_drift_screen,
    load_tpms_timeseries,
    mask_corner_sessions,
    held_at_wakeup,
    held_at_stint_start,
)


def _correct_wide(ts: pa.Table, *fixes) -> pa.Table:
    """Keep the old fixtures' native clock while testing the new long-stream fixes."""
    names = [n for n in ts.column_names if n.startswith("tpms_")]
    times = np.rint(
        (ts["t_session_s"].to_numpy() if "t_session_s" in ts.column_names else np.arange(len(ts)))
        * 1000
    )
    samples = concat([samples_for("s", name, times, ts[name]) for name in names])
    if "stint_id" in ts.column_names and "lap_num" in ts.column_names:
        laps = []
        for ln in set(ts["lap_num"].to_pylist()):
            m = ts["lap_num"].to_numpy() == ln
            laps.append(
                {
                    "lap_num": ln,
                    "stint_id": int(ts["stint_id"].to_numpy()[m][0]),
                    "start_ms": times[m].min(),
                    "end_ms": times[m].max() + 1,
                }
            )
        lap_table = pa.Table.from_pylist(laps)
    else:
        lap_table = pa.table({"lap_num": [], "stint_id": [], "start_ms": [], "end_ms": []})
    context = CorrectionContext("s", lap_table, pa.table({}), {}, {}, samples, (None, None))
    for fix in fixes:
        samples = fix(samples, context)
    for name in names:
        values = samples.filter(pc.equal(samples["channel"], name))["value"].cast(ts[name].type)
        ts = ts.set_column(ts.schema.get_field_index(name), name, values)
    return ts


def mask_stale_session_prefix(ts):
    return _correct_wide(ts, held_at_wakeup)


def mask_stale_stint_starts(ts):
    return _correct_wide(ts, held_at_stint_start)


def mask_stale_tpms(ts):
    return _correct_wide(ts, held_at_wakeup, held_at_stint_start)


def _laps(rows: list[dict]) -> pa.Table:
    if not rows:
        return pa.table({})
    cols: dict[str, list] = {k: [] for k in rows[0].keys()}
    for r in rows:
        for k in cols:
            cols[k].append(r.get(k, None))
    return pa.table(cols)


def _base_lap(**overrides) -> dict:
    d = {
        "lap_num": 1,
        "stint_id": 1,
        "lap_time_s": 60.0,
        "is_outlap": False,
        "is_inlap": False,
        "speed_kmh_mean": 120.0,
        "on_track_s": 60.0,
        # Healthy warmup span of 0.10 bar (100 kPa equivalent) — far above the
        # 0.003 bar stuck threshold.
        "tpms_press_fl_min": 2.00,
        "tpms_press_fl_max": 2.10,
        "tpms_press_fr_min": 2.00,
        "tpms_press_fr_max": 2.10,
        "tpms_press_rl_min": 2.00,
        "tpms_press_rl_max": 2.10,
        "tpms_press_rr_min": 2.00,
        "tpms_press_rr_max": 2.10,
    }
    d.update(overrides)
    return d


def test_outlap_is_usable_when_it_rolled_long_enough() -> None:
    t = _laps(
        [
            _base_lap(is_outlap=True, lap_time_s=310.0, speed_kmh_mean=25.0, moving_s=70.0),
            # rolled only 20 s (recording started just before the line): not usable
            _base_lap(lap_num=2, is_outlap=True, lap_time_s=20.0, moving_s=20.0),
            _base_lap(lap_num=3, moving_s=60.0),
        ]
    )
    out = apply_filters(t, FilterConfig())
    assert out.column("tire_usable").to_pylist() == [True, False, True]
    assert out.column("exclude_reason").to_pylist() == [None, "outlap_too_short", None]
    # The out-lap's long lap time must not count as the stint's best lap nor
    # make the flying lap look slow.
    legacy = apply_filters(t, FilterConfig(exclude_outlap=True))
    assert legacy.column("exclude_reason").to_pylist()[0] == "outlap"


def test_short_lap_excluded() -> None:
    t = _laps([_base_lap(lap_time_s=10.0)])
    out = apply_filters(t, FilterConfig())
    assert out.column("exclude_reason").to_pylist() == ["lap_too_short"]


def test_stuck_tpms_excluded() -> None:
    base = _base_lap()
    for c in ("fl", "fr", "rl", "rr"):
        base[f"tpms_press_{c}_min"] = 2.00
        base[f"tpms_press_{c}_max"] = 2.001  # 0.001 bar range < 0.003 tolerance
    t = _laps([base])
    out = apply_filters(t, FilterConfig())
    assert out.column("exclude_reason").to_pylist() == ["tpms_stuck"]


def test_missing_tpms_excluded() -> None:
    base = _base_lap()
    for c in ("fl", "fr", "rl", "rr"):
        base[f"tpms_press_{c}_min"] = float("nan")
        base[f"tpms_press_{c}_max"] = float("nan")
    t = _laps([base])
    out = apply_filters(t, FilterConfig())
    assert out.column("exclude_reason").to_pylist() == ["no_tpms"]


def test_normal_lap_passes() -> None:
    t = _laps([_base_lap()])
    out = apply_filters(t, FilterConfig())
    assert out.column("tire_usable").to_pylist() == [True]
    assert out.column("exclude_reason").to_pylist() == [None]


def test_slow_relative_to_best_excluded() -> None:
    t = _laps(
        [
            _base_lap(lap_num=1, lap_time_s=60.0),
            _base_lap(lap_num=2, lap_time_s=120.0),
        ]
    )
    out = apply_filters(t, FilterConfig())
    reasons = out.column("exclude_reason").to_pylist()
    assert reasons[0] is None
    assert reasons[1] == "lap_too_slow"


def test_a_short_inlap_is_not_the_stints_best() -> None:
    t = _laps(
        [_base_lap(lap_num=i + 1, lap_time_s=s) for i, s in enumerate((114.8, 114.8, 113.8, 113.7))]
        + [_base_lap(lap_num=5, lap_time_s=72.4, is_inlap=True)]
        + [_base_lap(lap_num=6, lap_time_s=200.0)]
    )
    reasons = apply_filters(t, FilterConfig()).column("exclude_reason").to_pylist()
    assert reasons == [None, None, None, None, "inlap", "lap_too_slow"]
    kept = apply_filters(t, FilterConfig(exclude_inlap=False))
    assert kept.column("exclude_reason").to_pylist()[:5] == [None] * 5


def test_empty_table() -> None:
    t = pa.table(
        {
            "lap_num": pa.array([], type=pa.int16()),
            "stint_id": pa.array([], type=pa.int16()),
            "lap_time_s": pa.array([], type=pa.float32()),
            "is_outlap": pa.array([], type=pa.bool_()),
            "is_inlap": pa.array([], type=pa.bool_()),
            "speed_kmh_mean": pa.array([], type=pa.float32()),
            "on_track_s": pa.array([], type=pa.float32()),
        }
    )
    out = apply_filters(t, FilterConfig())
    assert len(out) == 0
    assert "tire_usable" in out.schema.names


def test_stale_prefix_len_detects_constant_run() -> None:
    assert _stale_prefix_len(np.array([2.40, 2.40, 2.40, 2.40, 2.45, 2.50])) == 4


def test_stale_prefix_len_zero_when_data_starts_moving() -> None:
    # Sample 1 already differs from sample 0 → no stale prefix, return 0.
    assert _stale_prefix_len(np.array([2.40, 2.45, 2.50, 2.55])) == 0


def test_stale_prefix_len_returns_full_size_when_all_constant() -> None:
    arr = np.array([2.40, 2.40, 2.40, 2.40])
    assert _stale_prefix_len(arr) == arr.size


def test_mask_stale_session_prefix_masks_each_tpms_channel_independently() -> None:
    ts = pa.table(
        {
            "t_lap_s": pa.array([0.0, 0.1, 0.2, 0.3, 0.4], type=pa.float32()),
            "tpms_press_fl_bar": pa.array([2.40, 2.40, 2.40, 2.45, 2.45], type=pa.float32()),
            "tpms_press_fr_bar": pa.array([2.30, 2.31, 2.32, 2.33, 2.34], type=pa.float32()),
            "tpms_temp_fl_c": pa.array([30.0, 30.0, 30.0, 32.0, 32.0], type=pa.float32()),
        }
    )
    out = mask_stale_session_prefix(ts)
    fl = out.column("tpms_press_fl_bar").to_pylist()
    assert all(v is None or v != v for v in fl[:3])  # NaN
    assert fl[3] == pytest.approx(2.45)
    fr = out.column("tpms_press_fr_bar").to_pylist()
    assert fr[0] == pytest.approx(2.30)
    temp = out.column("tpms_temp_fl_c").to_pylist()
    assert all(v is None or v != v for v in temp[:3])
    assert temp[3] == pytest.approx(32.0)


def test_stale_mask_is_per_corner_first_change_on_either_stream() -> None:
    import numpy as np
    import pyarrow as pa

    n = 12
    # FL: pressure changes at sample 3, temperature only at sample 8.
    press_fl = np.array([2.0] * 3 + [2.03] * 9)
    temp_fl = np.array([20.0] * 8 + [21.0] * 4)
    press_rr = np.array([2.0] * 5 + [2.03] * 7)
    temp_rr = np.array([20.0] * 5 + [21.0] * 7)
    ts = pa.table(
        {
            "tpms_press_fl_bar": press_fl,
            "tpms_temp_fl_c": temp_fl,
            "tpms_press_rr_bar": press_rr,
            "tpms_temp_rr_c": temp_rr,
        }
    )
    out = mask_stale_session_prefix(ts)
    fl_t = out.column("tpms_temp_fl_c").to_numpy(zero_copy_only=False)
    fl_p = out.column("tpms_press_fl_bar").to_numpy(zero_copy_only=False)
    assert np.isnan(fl_t[:3]).all() and np.isnan(fl_p[:3]).all()
    assert fl_t[3] == 20.0 and fl_p[3] == 2.03
    rr_t = out.column("tpms_temp_rr_c").to_numpy(zero_copy_only=False)
    assert np.isnan(rr_t[:5]).all() and rr_t[5] == 21.0


def test_clean_laps_rebuilds_tpms_summary_from_masked_timeseries(tmp_path) -> None:
    root = tmp_path
    (root / "laps").mkdir()
    (root / "timeseries" / "2026-10").mkdir(parents=True)
    sid = "abc123"
    n0, n1 = 8, 6
    press = [2.19, 2.19, 2.19, 1.60, 1.60, 1.60, 1.63, 1.63] + [1.66] * n1
    temp = [36.0, 36.0, 36.0, 27.0, 27.0, 27.0, 27.0, 28.0] + [31.0] * n1
    ts = pa.table(
        {
            "session_id": [sid] * (n0 + n1),
            "lap_num": pa.array([0] * n0 + [1] * n1, type=pa.int16()),
            "t_lap_s": pa.array(
                list(np.arange(n0, dtype=np.float32)) + list(np.arange(n1, dtype=np.float32)),
                type=pa.float32(),
            ),
            "tpms_press_rl_bar": pa.array(press, type=pa.float32()),
            "tpms_temp_rl_c": pa.array(temp, type=pa.float32()),
        }
    )
    write_session_timeseries(root, sid, ts, partition="2026-10", lap_times_s={0: 120, 1: 80})
    laps = pd.DataFrame(
        [
            {
                "session_id": sid,
                "lap_num": 0,
                "stint_id": 1,
                "lap_time_s": 120.0,
                "is_outlap": True,
                "is_inlap": False,
                "on_track_s": 120.0,
                "moving_s": 100.0,
                "speed_kmh_mean": 60.0,
                "tpms_press_rl_start": 2.19,
                "tpms_temp_rl_start": 36.0,
                "tpms_press_rl_min": 1.60,
                "tpms_press_rl_max": 2.19,
            },
            {
                "session_id": sid,
                "lap_num": 1,
                "stint_id": 1,
                "lap_time_s": 80.0,
                "is_outlap": False,
                "is_inlap": False,
                "on_track_s": 80.0,
                "moving_s": 80.0,
                "speed_kmh_mean": 100.0,
                "tpms_press_rl_start": 1.66,
                "tpms_temp_rl_start": 31.0,
                "tpms_press_rl_min": 1.66,
                "tpms_press_rl_max": 1.66,
            },
        ]
    )
    pq.write_table(
        pa.Table.from_pandas(laps, preserve_index=False), root / "laps" / "2026-10.parquet"
    )

    out = clean_laps(root, laps)
    lap0 = out[out["lap_num"] == 0].iloc[0]
    assert lap0["tpms_press_rl_start"] == pytest.approx(1.60)
    assert lap0["tpms_temp_rl_start"] == pytest.approx(27.0)
    assert lap0["tpms_press_rl_first_valid_s"] == pytest.approx(3.0)
    assert lap0["tpms_press_rl_max"] == pytest.approx(1.63)
    assert bool(lap0["tire_usable"])
    lap1 = out[out["lap_num"] == 1].iloc[0]
    assert lap1["exclude_reason"] == "tpms_stuck"
    assert not bool(lap1["tire_usable"])


def test_all_held_packets_replace_existing_lap_figures(tmp_path):
    (tmp_path / "laps").mkdir()
    sid = "held"
    write_session_timeseries(
        tmp_path,
        sid,
        pa.table(
            {
                "lap_num": [1] * 4,
                "t_lap_s": [0.0, 1.0, 2.0, 3.0],
                "tpms_press_fl_bar": [1.6] * 4,
                "tpms_temp_fl_c": [20.0] * 4,
            }
        ),
    )
    laps = _laps([_base_lap(session_id=sid, tpms_press_fl_start=1.6, tpms_temp_fl_start=20.0)])
    pq.write_table(laps, tmp_path / "laps/laps.parquet")
    out = clean_laps(tmp_path, laps.to_pandas())
    assert np.isnan(out["tpms_press_fl_start"].iloc[0])
    assert np.isnan(out["tpms_temp_fl_start"].iloc[0])


def test_clean_laps_passes_through_synthetic_frames_with_usability() -> None:
    laps = pd.DataFrame({"session_id": ["s"], "lap_num": [1], "tire_usable": [True]})
    out = clean_laps(Path("/nonexistent"), laps)
    assert out.equals(laps)


def test_apply_filters_best_lap_is_per_session_and_stint() -> None:
    rows = []
    for sid, times in (("a", [80.0, 100.0]), ("b", [100.0, 101.0])):
        for i, t in enumerate(times):
            rows.append(
                {
                    "session_id": sid,
                    "lap_num": i + 1,
                    "stint_id": 1,
                    "lap_time_s": t,
                    "is_outlap": False,
                    "is_inlap": False,
                    "on_track_s": t,
                    "speed_kmh_mean": 90.0,
                    "tpms_press_fl_min": 1.6,
                    "tpms_press_fl_max": 1.8,
                }
            )
    out = apply_filters(pd.DataFrame(rows), FilterConfig(max_lap_time_vs_best_pct=1.2))
    assert isinstance(out, pd.DataFrame)
    assert out["exclude_reason"].tolist() == [None, "lap_too_slow", None, None]


TPMS_DT_S = 0.8  # the modules' 1.25 Hz clock


def _tpms_table(segments: list[tuple[int, int, float, list[float], list[float]]]) -> pa.Table:
    cols: dict[str, list] = {"stint_id": [], "lap_num": [], "t_session_s": [], "p": [], "t": []}
    for stint, lap, t0, press, temp in segments:
        assert len(press) == len(temp)
        cols["stint_id"] += [stint] * len(press)
        cols["lap_num"] += [lap] * len(press)
        cols["t_session_s"] += list(t0 + TPMS_DT_S * np.arange(len(press)))
        cols["p"] += press
        cols["t"] += temp
    return pa.table(
        {
            "stint_id": pa.array(cols["stint_id"], type=pa.int16()),
            "lap_num": pa.array(cols["lap_num"], type=pa.int16()),
            "t_session_s": pa.array(cols["t_session_s"], type=pa.float64()),
            "tpms_press_rr_bar": pa.array(cols["p"], type=pa.float32()),
            "tpms_temp_rr_c": pa.array(cols["t"], type=pa.float32()),
        }
    )


def _col(ts: pa.Table, name: str) -> np.ndarray:
    return ts.column(name).to_numpy(zero_copy_only=False).astype(np.float64)


def _dither(base: float, n: int) -> list[float]:
    return [round(base + 0.03 * (i % 2), 2) for i in range(n)]


def test_three_counts_is_between_the_quantised_step_sizes() -> None:
    threshold = 2.5 * TPMS_PRESSURE_STEP_BAR
    assert 0.07 < threshold < 0.09


def test_stint_start_after_a_mid_session_stop_is_masked() -> None:
    ts = _tpms_table(
        [
            (1, 0, 0.0, _dither(1.30, 100), [20.0] * 100),
            (1, 1, 100.0, _dither(1.60, 100), [45.0] * 100),
            (2, 2, 400.0, [1.72] * 10 + _dither(1.60, 90), [46.0] * 10 + [41.0] * 90),
            (2, 3, 500.0, _dither(1.66, 100), [47.0] * 100),
        ]
    )
    session_only = mask_stale_session_prefix(ts)
    assert np.isfinite(_col(session_only, "tpms_press_rr_bar")).all()

    out = mask_stale_tpms(ts)
    assert out.schema == ts.schema
    p, temp = _col(out, "tpms_press_rr_bar"), _col(out, "tpms_temp_rr_c")
    lap = _col(out, "lap_num")
    stale = np.flatnonzero(lap == 2)[:10]
    assert np.isnan(p[stale]).all() and np.isnan(temp[stale]).all()
    # the stint's first fresh reading, with its own time
    first = np.flatnonzero((lap == 2) & np.isfinite(p))[0]
    assert p[first] == pytest.approx(1.60)
    assert _col(out, "t_session_s")[first] == pytest.approx(400.0 + 10 * TPMS_DT_S)
    assert np.isfinite(p[lap != 2]).all() and np.isfinite(temp[lap != 2]).all()
    assert np.isfinite(p[lap == 2][10:]).all()


def test_pressure_is_unmasked_at_its_own_first_change() -> None:
    n_t, n_p = 28, 55  # first temperature change at 22.4 s, pressure's at 44.0 s
    press = [1.41] * n_p + _dither(1.22, 45)
    temp = [31.0] * n_t + [27.0] * (100 - n_t)
    ts = _tpms_table([(1, 0, 0.0, press, temp)])

    session_only = mask_stale_session_prefix(ts)
    p0 = _col(session_only, "tpms_press_rr_bar")
    assert int(np.argmax(np.isfinite(p0))) == n_t  # unmasked at the temperature's change
    assert p0[n_t] == pytest.approx(1.41)

    out = mask_stale_tpms(ts)
    p, t = _col(out, "tpms_press_rr_bar"), _col(out, "tpms_temp_rr_c")
    assert np.isnan(p[:n_p]).all() and np.isnan(t[:n_p]).all()
    assert p[n_p] == pytest.approx(1.22) and t[n_p] == pytest.approx(27.0)


def test_first_of_day_single_stale_packet_is_masked() -> None:
    ts = _tpms_table([(1, 0, 5.0, [2.19] + _dither(1.60, 99), [36.0] + [27.0] * 99)])
    session_only = mask_stale_session_prefix(ts)
    assert _col(session_only, "tpms_press_rr_bar")[0] == pytest.approx(2.19)

    out = mask_stale_tpms(ts)
    p, t = _col(out, "tpms_press_rr_bar"), _col(out, "tpms_temp_rr_c")
    assert np.isnan(p[0]) and np.isnan(t[0])
    assert p[1] == pytest.approx(1.60) and t[1] == pytest.approx(27.0)
    assert np.isfinite(p[1:]).all()


@pytest.mark.parametrize(
    "press",
    [
        # two counts (0.07 bar logged): a hot restart can do it
        [1.72] * 10 + _dither(1.65, 90),
        [1.72] * 78 + _dither(1.62, 22),
        [1.72] * 5 + [1.69] * 5 + _dither(1.55, 90),
    ],
    ids=["two_counts", "after_60_s", "dither_first"],
)
def test_stint_start_is_left_alone_unless_three_counts_within_60_s(press: list[float]) -> None:
    ts = _tpms_table(
        [
            (1, 0, 0.0, _dither(1.30, 100), [20.0] * 100),
            (2, 1, 400.0, press, [40.0] * len(press)),
        ]
    )
    out = mask_stale_stint_starts(ts)
    assert np.isfinite(_col(out, "tpms_press_rr_bar")).all()
    assert np.isfinite(_col(out, "tpms_temp_rr_c")).all()


def _write_wet_outlap_session(root: Path, sid: str) -> None:
    n0, n1 = 140, 100
    t0 = 0.1 + TPMS_DT_S * np.arange(n0)
    press = np.full(n0, 1.82)
    press[t0 < 19.4] = 1.88
    press[(t0 > 19.4) & (t0 < 24.0)] = 1.79
    press[t0 > 84.0] = 1.85
    temp = np.where(t0 < 8.3, 20.0, 19.0)
    t_sess = np.concatenate([t0, 115.0 + TPMS_DT_S * np.arange(n1)])
    lap = np.r_[np.zeros(n0, int), np.ones(n1, int)]
    frame = pd.DataFrame(
        {
            "lap_num": lap,
            "stint_id": 1,
            "t_session_s": t_sess,
            "t_lap_s": np.where(lap == 0, t_sess, t_sess - 115.0),
            "speed_ms": 20.0,
            "lat_g": 0.5,
            "long_g": 0.0,
            "tpms_press_rr_bar": np.r_[press, _dither(1.88, n1)],
            "tpms_temp_rr_c": np.r_[temp, np.full(n1, 21.0)],
        }
    )
    write_session_timeseries(root, sid, frame, partition="2026-02")
    laps = pd.DataFrame(
        [
            {
                "session_id": sid,
                "lap_num": ln,
                "stint_id": 1,
                "lap_time_s": 115.0 if ln == 0 else 80.0,
                "is_outlap": ln == 0,
                "is_inlap": False,
                "outlap_from_pit": ln == 0,
                "on_track_s": 115.0 if ln == 0 else 80.0,
                "moving_s": 105.0 if ln == 0 else 80.0,
                "speed_kmh_mean": 70.0,
            }
            for ln in (0, 1)
        ]
    )
    (root / "laps").mkdir()
    pq.write_table(
        pa.Table.from_pandas(laps, preserve_index=False), root / "laps" / "2026-02.parquet"
    )


def test_a_real_cooling_step_is_read_with_its_time(tmp_path) -> None:
    sid = "2026-02-07_103020_Inferno-86_sodegaura_a4512"
    _write_wet_outlap_session(tmp_path, sid)
    # what the session-start mask alone leaves: 1.88 bar from the temperature's refresh
    raw = (
        Telemetry.open(tmp_path)
        .only([sid])
        .using(RAW)
        .native(sid, "tpms")
        .select(["t_session_s", "tpms_press_rr_bar", "tpms_temp_rr_c"])
    )
    p_old = _col(mask_stale_session_prefix(raw), "tpms_press_rr_bar")
    k_old = int(np.argmax(np.isfinite(p_old)))
    assert p_old[k_old] == pytest.approx(1.88)
    assert _col(raw, "t_session_s")[k_old] == pytest.approx(8.9)

    laps = pq.read_table(tmp_path / "laps" / "2026-02.parquet").to_pandas()
    out = clean_laps(tmp_path, laps)
    out_lap = out[out["lap_num"] == 0].iloc[0]
    assert out_lap["tpms_press_rr_start"] == pytest.approx(1.79)
    assert out_lap["tpms_temp_rr_start"] == pytest.approx(19.0)
    assert out_lap["tpms_press_rr_first_valid_s"] == pytest.approx(20.1, abs=1e-4)
    assert out_lap["tpms_temp_rr_first_valid_s"] == pytest.approx(20.1, abs=1e-4)
    # the next lap is not a stint start
    assert out[out["lap_num"] == 1].iloc[0]["tpms_press_rr_start"] == pytest.approx(1.88)


def test_both_consumers_mask_the_same_samples(tmp_path) -> None:
    from motorsports_data_notebook.tire_model import heat_frame, statespace

    sid = "2026-02-07_103020_Inferno-86_sodegaura_a4512"
    _write_wet_outlap_session(tmp_path, sid)
    statespace._SERIES.clear()
    try:
        with heat_frame.using(heat_frame.SENSOR):
            series = statespace._session_timeseries(str(tmp_path), sid)
    finally:
        statespace._SERIES.clear()
    assert series is not None and series.tpms is not None
    agg = load_tpms_timeseries(tmp_path, sid)
    assert agg is not None
    fit = series.tpms
    for name in ("tpms_press_rr_bar", "tpms_temp_rr_c"):
        a = _col(agg, name)
        b = fit[name].to_numpy(dtype=np.float64)
        assert a.size == b.size
        np.testing.assert_array_equal(np.isnan(a), np.isnan(b))
        np.testing.assert_array_equal(a[~np.isnan(a)], b[~np.isnan(b)])
        assert int(np.isnan(a).sum()) == 25  # 11 by the session-start mask, 14 by rule A


def _steady_session(sid: str, loss_pct: dict[str, float], n: int = 12, lap_s: float = 100.0):
    rows = []
    for i in range(n):
        row = {"session_id": sid, "lap_num": i, "on_track_s": lap_s, "tire_usable": True}
        for c, base in zip(("fl", "fr", "rl", "rr"), (1.46, 1.48, 1.40, 1.42)):
            frac = 1.0 - loss_pct.get(c, 0.0) / 100.0 * i / (n - 1)
            row[f"tpms_press_{c}_mean"] = (base + 1.013) * frac - 1.013
            row[f"tpms_temp_{c}_mean"] = 73.0
            row[f"tpms_temp_{c}_min"] = 73.0
            row[f"tpms_temp_{c}_max"] = 74.0
        rows.append(row)
    return pd.DataFrame(rows)


def test_gas_drift_screen_reads_a_tyre_losing_gas_against_its_siblings() -> None:
    screen = gas_drift_screen(_steady_session("a1603", {"fl": 4.0}))
    by = screen.set_index("corner")
    assert by.loc["fl", "change_pct"] == pytest.approx(100 * np.log(0.96), rel=0.03)
    for c in ("fr", "rl", "rr"):
        assert by.loc[c, "change_pct"] == pytest.approx(-100 * np.log(0.96) / 3, rel=0.03)
    # FL's siblings, each against the remaining two, do not move
    assert max(abs(x) for x in by.loc["fl", "sibling_changes_pct"]) < 1e-9
    assert (screen["n_steady"] == 12).all() and (screen["span_s"] == 1100.0).all()


def test_gas_drift_screen_needs_enough_steady_laps() -> None:
    short = _steady_session("s", {}, n=7)
    assert gas_drift_screen(short).empty
    brief = _steady_session("s", {}, n=12, lap_s=60.0)  # 11 x 60 s span < 15 min
    assert gas_drift_screen(brief).empty
    unsteady = _steady_session("s", {})
    unsteady.loc[::2, "tpms_temp_rr_max"] = 76.0  # RR warming on every other lap
    assert gas_drift_screen(unsteady).empty


def _population(n_sound: int, leaks: dict[str, dict[str, float]]) -> pd.DataFrame:
    rng = np.random.default_rng(3)
    parts = [
        _steady_session(
            f"sound{i:02d}", {c: float(rng.normal(0, 0.5)) for c in ("fl", "fr", "rl", "rr")}
        )
        for i in range(n_sound)
    ]
    parts += [_steady_session(sid, loss) for sid, loss in leaks.items()]
    return pd.concat(parts, ignore_index=True)


def test_drifting_tpms_flags_a_leak_and_no_sound_tyre() -> None:
    laps = _population(20, {"leak": {"fl": 6.0}})
    flags = drifting_tpms(gas_drift_screen(laps))
    hit = flags[flags["flagged"]]
    assert list(zip(hit["session_id"], hit["corner"])) == [("leak", "fl")]
    # the threshold comes from the sound tyres' spread, not a fixed number
    assert flags["threshold_pct"].nunique() == 1 and flags["threshold_pct"].iloc[0] < 0


def test_drifting_tpms_wants_a_sound_reference() -> None:
    laps = _population(20, {"two": {"fl": 6.0, "fr": 6.0}})
    flags = drifting_tpms(gas_drift_screen(laps))
    assert not flags.loc[flags["session_id"] == "two", "flagged"].any()


def test_drifting_tpms_flags_nothing_on_too_few_sessions() -> None:
    laps = _population(2, {"leak": {"fl": 6.0}})
    screen = gas_drift_screen(laps)
    assert len(screen) < DRIFT_MIN_SCREENED
    assert not drifting_tpms(screen)["flagged"].any()


def test_mask_corner_sessions_masks_that_corner_in_that_session_only() -> None:
    laps = pd.concat(
        [_steady_session("a", {}), _steady_session("b", {})], ignore_index=True
    ).assign(tpms_press_fl_start=1.4, tpms_temp_fl_start=30.0, tpms_temp_fr_start=31.0)
    out = mask_corner_sessions(laps, {("a", "fl")})
    a, b = out["session_id"] == "a", out["session_id"] == "b"
    for col in ("tpms_press_fl_mean", "tpms_press_fl_start", "tpms_temp_fl_start"):
        assert out.loc[a, col].isna().all() and out.loc[b, col].notna().all()
    assert out.loc[a, "tpms_temp_fr_start"].notna().all()
    assert out.loc[a, "tire_usable"].all()


def _fold_dataset(root: Path) -> None:
    from motorsports_data_notebook.tire_etl.paths import laps_dir, sessions_dir, timeseries_dir

    for d in (laps_dir(root), sessions_dir(root), timeseries_dir(root)):
        d.mkdir(parents=True)
    for k in range(4):
        sid = f"s{k}"
        rows = [
            _base_lap(lap_num=n, lap_time_s=60.0 + k + n, tpms_press_fl_max=2.1 + 0.01 * n)
            | {"session_id": sid}
            for n in (1, 2)
        ]
        pq.write_table(_laps(rows), laps_dir(root) / f"{sid}.parquet")
        write_session_timeseries(
            root,
            sid,
            pa.table(
                {
                    "lap_num": [1] * 3 + [2] * 3,
                    "t_lap_s": [0.0, 10.0, 59.0] * 2,
                    "tpms_press_fl_bar": [2.00, 2.01, 2.02, 2.03, 2.04, 2.05],
                    "tpms_press_rr_bar": [2.00, 2.01, 2.02, 2.03, 2.04, 2.05],
                }
            ),
            lap_times_s={1: 61.0 + k, 2: 62.0 + k},
        )
        pq.write_table(
            pa.table(
                {
                    "session_id": [sid],
                    "status": ["ok" if k < 3 else "bad"],
                    "has_tpms": [True],
                    "track_canonical": ["t"],
                    "car": ["FJ"],
                    "session_start_utc": [pd.Timestamp("2026-01-10T01:00", tz="UTC")],
                    "date": ["2026-01-10"],
                }
            ),
            sessions_dir(root) / f"{sid}.parquet",
        )


def test_fit_and_validation_use_edited_lap_intervals_with_warm_caches(tmp_path):
    from motorsports_data_notebook.tire_model import statespace as ss
    from motorsports_data_notebook.tire_model import warmup_table as wt
    from motorsports_data_notebook.tire_model.validate import _load_sessions_and_laps

    _fold_dataset(tmp_path)
    with ss.reusing_sessions({}):
        initial = wt._load_filtered_laps(tmp_path).set_index(["session_id", "lap_num"])
        assert initial.loc[("s0", 1), "lap_time_s"] == 61
        assert initial.loc[("s0", 1), "tpms_press_fl_max"] == pytest.approx(2.02)
        path = tmp_path / "telemetry" / "laps.parquet"
        rows = pq.read_table(path).to_pylist()
        by_key = {(r["session_id"], r["lap_num"]): r for r in rows}
        by_key[("s0", 1)].update(stint_id=2, end_ms=55_000)
        by_key[("s0", 2)].update(lap_num=3, stint_id=2)
        by_key[("s1", 2)].update(start_ms=500_000, end_ms=563_000)
        by_key[("s2", 1)].update(lap_type="in")
        pq.write_table(pa.Table.from_pylist(rows, schema=pq.read_schema(path)), path)

        fitted = wt._load_filtered_laps(tmp_path).set_index(["session_id", "lap_num"])
        _, validated = _load_sessions_and_laps(tmp_path)
        validated = validated.set_index(["session_id", "lap_num"])
        for frame in (fitted, validated):
            assert ("s0", 2) not in frame.index
            assert frame.loc[("s0", 1), "stint_id"] == 2
            assert frame.loc[("s0", 1), "lap_time_s"] == 55
            assert frame.loc[("s0", 1), "tpms_press_fl_max"] == pytest.approx(2.01)
            assert frame.loc[("s0", 3), "tpms_press_fl_start"] == pytest.approx(2.03)
        assert ("s1", 2) not in fitted.index
        assert ("s2", 1) not in fitted.index
        assert np.isnan(validated.loc[("s1", 2), "tpms_press_fl_max"])
        assert validated.loc[("s1", 2), "exclude_reason"] == "no_tpms"
        assert validated.loc[("s2", 1), "is_inlap"]
        # Cleaning a subset of sessions must not put the other sessions back.
        legacy_s0 = pq.read_table(tmp_path / "laps" / "s0.parquet").to_pandas()
        subset = clean_laps(tmp_path, legacy_s0)
        assert subset["session_id"].tolist() == ["s0", "s0"]
        assert subset["lap_num"].tolist() == [1, 3]
    pd.testing.assert_frame_equal(
        fitted, wt._load_filtered_laps(tmp_path).set_index(["session_id", "lap_num"])
    )


def test_a_folds_laps_are_the_frame_kept_for_the_run_with_its_own_drift_masked(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    from motorsports_data_notebook.tire_model import cleaning as cl
    from motorsports_data_notebook.tire_model import statespace as ss
    from motorsports_data_notebook.tire_model import warmup_table as wt

    _fold_dataset(tmp_path)

    def flags(root: str, signature: object, without: frozenset[str]) -> frozenset:
        if "s2" in without:
            return frozenset({("s0", "fl"), ("s3", "rr")})  # s3 is not in the frame
        return frozenset({("s1", "rr")})

    monkeypatch.setattr(cl, "_drifting_tpms_flags", flags)
    folds = [frozenset({"s2"}), frozenset({"s1"}), frozenset({"s2"}), frozenset()]
    plain = []
    for held in folds:
        with cl.holding_out(held):
            plain.append(wt._load_filtered_laps(tmp_path))
    assert not plain[0].equals(plain[1])
    assert plain[0]["tpms_press_fl_max"].isna().any()
    with ss.reusing_sessions({}) as memo:
        for held, want in zip(folds, plain):
            with cl.holding_out(held):
                got = wt._load_filtered_laps(tmp_path)
            pd.testing.assert_frame_equal(got, want, check_exact=True)
            got.loc[:, "tpms_press_rr_max"] = -1.0  # the fold's own copy
        assert sum(1 for k in memo if k[:2] == ("of_run", "filtered_laps")) == 1


def test_training_reader_rejects_held_out_sessions(tmp_path):
    from motorsports_data_notebook.tire_model.cleaning import (
        training_without,
        tire_telemetry,
        session_fingerprint,
    )

    _fold_dataset(tmp_path)
    session_fingerprint(tmp_path, "s1")
    with training_without(tmp_path, ["s1"]):
        assert "s1" not in tire_telemetry(tmp_path).recordings["session_id"].to_pylist()
        with pytest.raises(ValueError, match="selection"):
            session_fingerprint(tmp_path, "s1")
    assert session_fingerprint(tmp_path, "s1")


def test_the_weather_and_its_water_balance_kept_for_the_run_are_the_ones_read(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    from motorsports_data_notebook.tire_model import statespace as ss
    from motorsports_data_notebook.tire_model import warmup_table as wt
    from motorsports_data_notebook.tire_model import wetness

    hours = pd.date_range("2026-01-09T00:00", periods=48, freq="h", tz="UTC")
    record = pd.DataFrame(
        {
            "track_canonical": "tsukuba_2000",
            "ts_utc": hours.strftime("%Y-%m-%dT%H:00"),
            "temperature_2m": 8.0,
            "cloud_cover": 50.0,
            "precipitation": np.where(np.arange(48) == 30, 2.0, 0.0),
            "relative_humidity_2m": 70.0,
            "wind_speed_10m": 2.0,
        }
    )
    reads = []

    def read(root: Path) -> pd.DataFrame:
        reads.append(root)
        return record.copy()

    monkeypatch.setattr(wt, "_read_weather", read)
    with ss.reusing_sessions({}):
        first = wt._load_weather(tmp_path)
        first.loc[:, "temperature_2m"] = 99.0
        again = wt._load_weather(tmp_path)
        pd.testing.assert_frame_equal(again, record, check_exact=True)
        wetter = again.copy()
        wetter.loc[31, "precipitation"] = 3.0
        for weather in (again, wetter, again):
            got = wt._surface_water(weather)
            want = wetness.surface_water_by_track(weather)
            assert got.keys() == want.keys()
            for k in want:
                pd.testing.assert_series_equal(got[k], want[k], check_exact=True)
        assert not wt._surface_water(wetter)["tsukuba_2000"].equals(
            wt._surface_water(again)["tsukuba_2000"]
        )
    assert len(reads) == 1
