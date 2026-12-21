from __future__ import annotations

import math

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model import statespace as ss
from motorsports_data_notebook.tire_model.heat_input import PHYSICAL_HEAT_INPUT, ShareParams
from motorsports_data_notebook.tire_model.lapsim import heat, heat_gate

SHARE = ShareParams(
    p_f=0.45,
    g_transfer_front=2.5,
    g_transfer_rear=2.5,
    beta0=math.log(0.6 / 0.4),
    beta1=0.0,
    eps_drive=1.0,
    eps_brake=1.0,
)


def _kin(laps=(3, 4), seconds=30.0, hz=50.0, discard=None, gps=False):
    t = np.arange(0.0, seconds * len(laps), 1.0 / hz) + 500.0
    lap = np.repeat(np.asarray(laps), int(seconds * hz))
    src = np.full(t.size, "gps_channel" if gps else "imu", dtype=object)
    if discard is not None:
        src[(t >= discard[0]) & (t < discard[1])] = "discard"
    return pd.DataFrame(
        {
            "t_session_s": t,
            "lap_num": lap,
            "speed_ms": 35.0 + 10.0 * np.sin(t / 5.0),
            "lat_g": 1.1 * np.sin(t / 3.0),
            "long_g": 0.6 * np.cos(t / 2.0) - 0.2,
            "lat_source": src,
        }
    )


class TestAgainstProductionsBins:
    def test_a_stints_bins_are_the_chains(self):
        kin = _kin(laps=(3,))
        series = ss.SessionSeries(kin=kin, tpms=None, surf=None)
        theirs = ss._bin_stint(series, [3], PHYSICAL_HEAT_INPUT, "car")
        t = kin["t_session_s"].to_numpy()
        ours = heat.bin_1s(
            t, kin["speed_ms"], kin["lat_g"], kin["long_g"], float(t[0]), float(t[0]) + 30.0
        )
        for name in ("lat_pos", "lat_neg", "long_pos", "long_neg"):
            assert getattr(ours, name) == pytest.approx(theirs[name], abs=1e-6)
        assert ours.v_ms == pytest.approx(theirs["v"], abs=1e-6)
        assert theirs["valid"].all()

    def test_the_chain_on_the_laps_production_fits(self, monkeypatch):
        kin = _kin(discard=(545.0, 548.0))
        monkeypatch.setattr(
            ss, "_session_timeseries", lambda root, sid: ss.SessionSeries(kin, None, None)
        )
        laps = pd.DataFrame({"session_id": "s", "lap_num": [3, 4], "car": "car"})
        got = heat_gate.chain_lap_heat("root", laps, {"car": SHARE}).set_index("lap_num")
        first = kin[kin["lap_num"] == 3]
        t = first["t_session_s"].to_numpy()
        want = heat.series_heat(
            t, first["speed_ms"], first["lat_g"], first["long_g"], SHARE, t[0], t[-1] + 0.02
        )
        assert got.loc[3, [f"q_{c}" for c in heat.CORNERS]].to_numpy(float) == pytest.approx(want)
        assert not got.loc[3, "hole"] and got.loc[3, "source"] == "imu"
        assert got.loc[3, "phase_fl"] == pytest.approx(got.loc[3, "q_fl"], rel=0.05)
        assert got.loc[3, "smooth_fl"] < got.loc[3, "q_fl"]
        assert got.loc[4, "hole"]
        assert np.isnan(got.loc[4, [f"q_{c}" for c in heat.CORNERS]].to_numpy(float)).all()

    def test_a_car_without_shares_and_a_gps_lap(self, monkeypatch):
        kin = _kin(gps=True)
        monkeypatch.setattr(
            ss, "_session_timeseries", lambda root, sid: ss.SessionSeries(kin, None, None)
        )
        laps = pd.DataFrame({"session_id": "s", "lap_num": [3, 4], "car": "car"})
        assert heat_gate.chain_lap_heat("root", laps, {}).empty
        got = heat_gate.chain_lap_heat("root", laps, {"car": SHARE})
        assert set(got["source"]) == {"gps"}


class TestFrameFactor:
    def test_the_per_tyre_median_per_car_layout_and_source(self):
        rng = np.random.default_rng(1)
        rows = []
        for session, source, lift in (
            ("s1", "imu", 1.04),
            ("s2", "imu", 1.06),
            ("s3", "gps", 1.10),
        ):
            for lap in range(20):
                row = {"car": "FJ", "layout_id": "a", "source": source, "session_id": session}
                for k, c in enumerate(heat_gate.CORNERS):
                    base = 100.0 + 10.0 * k
                    row[f"t_{c}"] = base
                    row[f"q_{c}"] = base * lift * np.exp(rng.normal(0.0, 0.002))
                rows.append({**row, "lap_num": lap})
        factors, left = heat_gate.frame_factor(pd.DataFrame(rows))
        by = factors.set_index("source")
        assert by.loc["imu", "laps"] == 40 and by.loc["imu", "sessions"] == 2
        assert by.loc["imu", "f_fl"] == pytest.approx(1.05, abs=0.011)
        assert by.loc["gps", "f_rr"] == pytest.approx(1.10, abs=0.003)
        imu = left[left["source"] == "imu"].iloc[0]
        assert imu["sessions"] == 2 and imu["median"] == pytest.approx(0.0095, abs=0.002)
        assert left[left["source"] == "gps"].iloc[0]["median"] < 0.002

    def test_laps_without_a_heat_on_either_side_are_left_out(self):
        row = {"car": "FJ", "layout_id": "a", "source": "imu", "session_id": "s", "lap_num": 1}
        for c in heat_gate.CORNERS:
            row[f"q_{c}"], row[f"t_{c}"] = np.nan, 100.0
        factors, left = heat_gate.frame_factor(pd.DataFrame([row]))
        assert factors.empty and left.empty


class TestBinsBeforeTheShares:

    def test_the_sensor_bins_split_to_the_chains_heat(self, monkeypatch):
        kin = _kin(discard=(545.0, 548.0))
        monkeypatch.setattr(
            ss, "_session_timeseries", lambda root, sid: ss.SessionSeries(kin, None, None)
        )
        laps = pd.DataFrame({"session_id": "s", "lap_num": [3, 4], "car": "car"})
        bins = heat_gate.sensor_lap_bins("root", laps)
        assert set(bins) == {("s", 3), ("s", 4)}
        other = ShareParams(
            p_f=0.55,
            g_transfer_front=1.2,
            g_transfer_rear=1.2,
            beta0=math.log(0.7 / 0.3),
            beta1=0.0,
            eps_drive=1.0,
            eps_brake=1.0,
        )
        for share in (SHARE, other):
            want = heat_gate.chain_lap_heat("root", laps, {"car": share}).set_index("lap_num")
            for lap_num in (3, 4):
                own, source, hole = bins[("s", lap_num)]
                got = heat.lap_heat(own, share)
                np.testing.assert_array_equal(
                    got, want.loc[lap_num, [f"q_{c}" for c in heat.CORNERS]].to_numpy(float)
                )
                assert source == want.loc[lap_num, "source"] and hole == want.loc[lap_num, "hole"]
        a = heat.lap_heat(bins[("s", 3)][0], SHARE)
        b = heat.lap_heat(bins[("s", 3)][0], other)
        assert np.abs(np.log(a / b)).max() > 0.02

    @pytest.mark.parametrize("source", ["imu", "imu_rotated"])
    def test_in_the_tyres_frame_the_kind_is_the_sensor_verdicts_label(self, monkeypatch, source):
        kin = _kin(discard=(545.0, 548.0))
        kin["sensor_source"] = source
        kin.loc[kin["lap_num"] == 4, "sensor_source"] = "gps_channel"
        kin["lat_source"] = np.where(kin["lat_source"] == "discard", "discard", "tyres")
        monkeypatch.setattr(
            ss, "_session_timeseries", lambda root, sid: ss.SessionSeries(kin, None, None)
        )
        laps = pd.DataFrame({"session_id": "s", "lap_num": [3, 4], "car": "car"})
        bins = heat_gate.sensor_lap_bins("root", laps)
        assert bins[("s", 3)][1:] == ("imu", False)
        assert bins[("s", 4)][1:] == ("gps", True)  # the discarded window is in lap 4

    def test_the_bins_need_no_shares_for_the_car(self, monkeypatch):
        kin = _kin(gps=True)
        monkeypatch.setattr(
            ss, "_session_timeseries", lambda root, sid: ss.SessionSeries(kin, None, None)
        )
        laps = pd.DataFrame({"session_id": "s", "lap_num": [3, 4], "car": "a car with no fit"})
        bins = heat_gate.sensor_lap_bins("root", laps)
        assert {source for _, source, _ in bins.values()} == {"gps"}


@pytest.mark.parametrize(
    "control",
    [
        "none",
        "hard_outer",
        "spike_outer",
        "gap",
        "native_discard",
        "missing_speed",
        "missing_derived",
        "threshold",
    ],
)
def test_outer_imu_rows_and_real_holes_use_the_same_heat_veto(tmp_path, monkeypatch, control):
    import pyarrow as pa

    from motorsports_data_notebook.tire_etl.telemetry import TelemetryReader
    from motorsports_data_notebook.tire_model import heat_frame as hf
    from motorsports_data_notebook.tire_model.lapsim import geometry as geo
    from .test_tyres_frame import _geometry, _track

    # Two independent native GPS acquisition spans. IMU samples without
    # GPS speed bracket both spans, including the restart at second 80.
    tick = np.arange(8000)
    t = tick * 0.02
    stint = (tick >= 4000).astype(int) + 1
    outer = (tick % 4000 < 4) | (tick % 4000 > 3996)
    native_t = t[(tick % 2 == 0) & ~outer]
    v = np.where(outer, np.nan, 25.0)
    hard = np.zeros(len(t), bool)
    if control == "hard_outer":
        hard[t == 80.02] = True
    elif control == "gap":
        native_t = native_t[(native_t < 90.0) | (native_t > 90.4)]
        v[(t > 90.0) & (t < 90.4)] = np.nan
    elif control == "missing_speed":
        v[t == 90.0] = np.nan
    elif control == "threshold":
        v[t == 80.02] = ss.MOVING_SPEED_MS
    geom = _geometry(native_t)
    geom.refined = True
    geom.stint_id = (native_t >= 80).astype(int) + 1
    geom.native_stint_spans = {
        st: (float(native_t[geom.stint_id == st].min()), float(native_t[geom.stint_id == st].max()))
        for st in (1, 2)
    }
    if control == "native_discard":
        geom.discard[native_t == 90.0] = True
    if control == "missing_derived":
        geom.course[(native_t >= 90.0) & (native_t <= 93.0)] = np.nan
    if control == "spike_outer":
        geom.t_implausible = np.array([80.02])
        geom.native_stint_spans[2] = 80.02, geom.native_stint_spans[2][1]
    raw = pa.table(
        {
            "t_session_s": t,
            "lap_num": stint - 1,
            "stint_id": stint,
            "speed_ms": v,
            "lat_g": np.where(hard, np.nan, 0.6),
            "long_g": np.where(hard, np.nan, 0.0),
            "lat_source": np.where(hard, "discard", "imu"),
            "hard_discard": hard,
        }
    )
    track = _track()
    monkeypatch.setenv("M0_TELEMETRY_MODE", "refined")
    monkeypatch.setattr(TelemetryReader, "kinematics", lambda self, sid: raw)
    monkeypatch.setattr(hf, "session_layout", lambda *args: "tsukuba_2000")
    monkeypatch.setattr(hf, "layout_track", lambda *args: track)
    monkeypatch.setattr(geo, "load_session_geometry", lambda *args: geom)
    tpms = pd.DataFrame(
        {
            "t_session_s": t,
            "lap_num": stint - 1,
            **{f"tpms_press_{c}_bar": 2.0 for c in heat.CORNERS},
        }
    )
    monkeypatch.setattr(
        ss,
        "_read_inputs",
        lambda root, sid, frame: ss.SessionInputs(hf.heat_inputs(root, sid, frame), tpms, None),
    )
    laps = pd.DataFrame(
        {
            "session_id": "s",
            "lap_num": [0, 1],
            "stint_id": [1, 2],
            "car": "car",
            "condition": "dry",
            "track_canonical": "tsukuba_2000",
            "t_eff_c": 20.0,
        }
    )
    for c in heat.CORNERS:
        laps[f"t_anchor_{c}"] = 0.0
        laps[f"t_start_{c}"] = 20.0
        laps[f"p_start_{c}"] = 2.0
    with hf.using(hf.TYRES):
        inputs = hf.heat_inputs(tmp_path, "s")
        assert inputs.kin is not None
        # The classifications do not alter any sensor data or verdicts.
        pd.testing.assert_frame_equal(
            inputs.kin.select(raw.column_names).to_pandas(), raw.to_pandas()
        )
        laid = hf.lay_heat(inputs, track)
        assert laid is not None
        for row in (0, 3999, 4000, 7999):
            assert laid["lat_source"][row].as_py() == "discard"
            assert math.isnan(laid["lat_g"][row].as_py())
        assert laid["outside_heat_clock"][0].as_py()
        if control == "none":
            # The corrected verdict leaves the clock and the heat means unchanged.
            frame = laid.to_pandas()
            old = frame.drop(columns=[hf.OUTSIDE_HEAT_CLOCK, hf.GPS_HEAT_REJECTED])
            before = ss._bin_stint(ss.SessionSeries(old, tpms, None), [0])
            after = ss._bin_stint(ss.SessionSeries(frame, tpms, None), [0])
            assert not before["valid"].all() and after["valid"].all()
            for col in (
                "g2",
                "v",
                "lap_end",
                "press",
                "lat_pos",
                "lat_neg",
                "long_pos",
                "long_neg",
            ):
                np.testing.assert_array_equal(before[col], after[col])
        direct = ss.build_stint_series(tmp_path, laps)
        with ss.storing_inputs(tmp_path / "inputs"):
            stored = ss._session_inputs(str(tmp_path), "s", hf.TYRES)
            assert hf.OUTSIDE_HEAT_CLOCK in stored.heat.kin.column_names
            with hf.laid_on({"tsukuba_2000": track}), ss.reusing_sessions() as memo:
                cached = ss.build_stint_series(tmp_path, laps)
                assert any(k[0] == "clock" for k in memo)
        chain = heat_gate.chain_lap_heat(tmp_path, laps, {"car": SHARE}).set_index("lap_num")
        d1_bins = heat_gate.sensor_lap_bins(tmp_path, laps)
    # A rejected GPS fix between the two acquired spans also rejects the
    # native bracket on the earlier stint's tail.
    expect = set() if control == "spike_outer" else {0, 1} if control == "none" else {0}
    for stints in (direct, cached):
        assert len(stints) == 2
        assert set(ss.lap_heat_share(stints, {"car": SHARE})["lap_num"]) == expect
        assert (stints[0].valid is None) == (0 in expect)
        assert set(stints[0].hole_laps) == (set() if 0 in expect else {0})
        assert np.isfinite(stints[0].v).all()
        assert set(stints[1].hole_laps) == (set() if control == "none" else {1})
    pd.testing.assert_frame_equal(
        ss.lap_heat_share(direct, {"car": SHARE}), ss.lap_heat_share(cached, {"car": SHARE})
    )
    for lap in (0, 1):
        assert bool(chain.loc[lap, "hole"]) == (lap not in expect)
        assert bool(d1_bins[("s", lap)][2]) == (lap not in expect)
        assert np.isfinite(
            chain.loc[lap, [f"q_{c}" for c in heat.CORNERS]].to_numpy(float)
        ).all() == (lap in expect)
        assert chain.loc[lap, "outside_heat_clock"] > 0
    assert bool(chain.loc[1, "hard_rejected"]) == (
        control in ("hard_outer", "spike_outer", "native_discard")
    )
    assert bool(chain.loc[1, "unavailable"]) == (
        control in ("gap", "missing_speed", "missing_derived", "threshold")
    )

    if control == "hard_outer":
        own = laps.merge(ss.lap_heat_share(direct, {"car": SHARE}), how="left")
        monkeypatch.setattr(heat_gate, "production_lap_heat", lambda root: own)
        monkeypatch.setattr(heat_gate.ho, "production_shares", lambda root: {"car": SHARE})
        monkeypatch.setattr(heat_gate, "tyres_frame_lap_heat", lambda *a, **kw: pd.DataFrame())
        with hf.using(hf.TYRES):
            report = heat_gate.check_heat_chain(tmp_path)
        assert next(
            item for item in report.items if item.name == "A lap with a hole has no heat"
        ).passed
        assert "1 hard rejected rows in 1 laps" in report.notes[-1]
        assert "unsupported outer rows in 2 laps" in report.notes[-1]
        assert "0 otherwise unavailable rows in 0 laps" in report.notes[-1]
