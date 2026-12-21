from pathlib import Path

import numpy as np
import pyarrow as pa
import pytest
import yaml

from motorsports_data_notebook.tire_etl import dataset, kinematics
from motorsports_data_notebook.tire_etl.telemetry import (
    Calibration,
    TelemetryReader,
    independent_target,
    mask_stale_tpms,
)


def _table(times, values, stints, channel):
    n = len(times)
    return pa.table(
        {
            "t_session_s": pa.array(times, type=pa.float64()),
            "t_lap_s": pa.array(times, type=pa.float32()),
            "lap_num": pa.array([1] * n, type=pa.int16()),
            "stint_id": pa.array(stints, type=pa.int16()),
            "sample_idx": pa.array(np.arange(n), type=pa.int32()),
            channel: pa.array(values, type=pa.float32()),
        }
    )


def test_clock_scale_hold_and_discard(tmp_path: Path):
    c = Calibration.from_events(
        0.3 + 1.00008 * np.array([0.0, 300.0, 600.0, 900.0]),
        np.array([0.0, 300.0, 600.0, 900.0]),
        tolerance_s=0.01,
        evidence="planted training events",
    )
    assert c.delay_s == pytest.approx(0.3)
    assert c.drift_ppm == pytest.approx(80)
    with pytest.raises(ValueError, match="tolerance"):
        Calibration.from_events(
            np.array([0.0, 2.0, 3.0]), np.arange(3.0), tolerance_s=0.01, evidence="mispaired"
        )
    record = dict(
        channel="gear",
        revision="fixture-v1",
        installation="planted",
        delay_s=c.delay_s,
        drift_ppm=c.drift_ppm,
        scale=-0.5,
        zero=4.0,
        minimum=0.0,
        maximum=6.0,
        basis="fixed-fixture",
        apply=True,
    )
    (tmp_path / "calibrations.yaml").write_text(yaml.safe_dump({"schema": 1, "records": [record]}))
    t = np.array([0.3, 1.30008, 3.30024, 6.30048, 10.3008])
    part = _table(t, [2.0, 4.0, 6.0, 99.0, 2.0], [1, 1, 1, 2, 2], "gear")
    native = dataset.build_timeseries_table("s", [("gear-clock", "drivetrain", part)])
    path = tmp_path / "timeseries" / "month" / "s.parquet"
    verdict = kinematics.KinematicsVerdict(window_s=1.0, window_first=2, windows="D")
    dataset.write_timeseries(native, path, kinematics=verdict.to_json())

    reader = TelemetryReader(tmp_path)
    q = np.array([0.5, 1.5, 2.1, 3.4, 5.5, 6.4, 10.4])
    m = reader.aligned("s", "gear", q, stint=np.array([1, 1, 1, 1, 2, 2, 2]))
    np.testing.assert_allclose(m.value, [3, 2, np.nan, 1, np.nan, np.nan, 3], equal_nan=True)
    assert m.reason.tolist() == ["", "", "rejected", "", "boundary", "rejected", ""]
    assert m.raw[0] == 2.0 and m.raw_time_s[0] == pytest.approx(0.3)
    assert m.sample_time_s[0] == pytest.approx(0.0, abs=1e-10)
    assert m.calibration_revision == "fixture-v1"
    assert reader.native("s", ["gear"], family="drivetrain")["gear"][0].as_py() == 2.0
    assert reader.aligned("s", "gear", np.array([-1.0]), mode="causal").reason[0] == "missing"
    assert np.isnan(reader.aligned("s", "gear", np.array([3.5]), mode="offline").value[0])
    assert np.isnan(reader.aligned("s", "gear", np.array([8.8])).value[0])


def test_kinematics_loader_uses_shared_reader(tmp_path: Path, monkeypatch):
    expected = pa.table({"hard_discard": [True]})

    def read(self, session_id):
        assert self.root == tmp_path and session_id == "s"
        return expected

    monkeypatch.setattr(TelemetryReader, "kinematics", read)
    assert kinematics.load_kinematics(tmp_path, "s") is expected


def test_both_real_consumers_use_the_same_kinematics_and_tpms(tmp_path: Path, monkeypatch):
    from motorsports_data_notebook.tire_model import cleaning, heat_frame, statespace
    from motorsports_data_notebook.tire_model.lapsim import frame, samples

    root = Path(__file__).resolve().parents[2] / "data" / "tire_dataset"
    sid = "2025-11-01_103906_Inferno-86_fuji_a2248"
    source = dataset.timeseries_path(root, sid)
    assert source is not None
    path = tmp_path / "timeseries" / source.parent.name / source.name
    path.parent.mkdir(parents=True)
    path.symlink_to(source)
    monkeypatch.delenv("M0_TELEMETRY_MODE", raising=False)
    # A calibration of the tire's pressure is observable in both tire
    # cleaning and continuous thermal preparation. It is not applied to yaw.
    (tmp_path / "calibrations.yaml").write_text(
        yaml.safe_dump(
            {
                "schema": 1,
                "records": [
                    {
                        "channel": "tpms_press_fl_bar",
                        "revision": "fixture-v2",
                        "scale": 1.1,
                        "apply": True,
                    }
                ],
            }
        )
    )
    reader = TelemetryReader(tmp_path)
    tire = cleaning.load_tpms_timeseries(tmp_path, sid)
    assert tire is not None
    native = reader.native(sid, family="tpms")
    assert native is not None
    raw_pressure = mask_stale_tpms(native)["tpms_press_fl_bar"].to_numpy(zero_copy_only=False)
    np.testing.assert_allclose(
        tire["tpms_press_fl_bar"].to_numpy(zero_copy_only=False), 1.1 * raw_pressure, equal_nan=True
    )
    with heat_frame.using(heat_frame.SENSOR):
        inputs = statespace._read_inputs(str(tmp_path), sid, heat_frame.SENSOR)
        assert inputs.tpms is not None
        np.testing.assert_allclose(
            inputs.tpms["tpms_press_fl_bar"], 1.1 * raw_pressure, equal_nan=True
        )
        tire_kin = inputs.heat.kin
        assert tire_kin is not None
        inertial = frame.load_inertial(tmp_path, sid)
        assert inertial is not None
        np.testing.assert_allclose(
            inertial.lat_g, tire_kin["lat_g"].to_numpy(zero_copy_only=False), equal_nan=True
        )
        np.testing.assert_allclose(
            inertial.t, tire_kin["t_session_s"].to_numpy(zero_copy_only=False)
        )
    sig = samples.session_signals(tmp_path, sid, "fuji_gp")
    assert sig is not None
    assert sig.info["release_id"] == reader.release_id
    assert sig.info["telemetry_signature"] == reader.signature
    assert np.isfinite(sig.geom.speed).any()
    yaw = reader.aligned(sid, "yaw_rate_dps", sig.geom.t[100:110], mode="offline")
    assert set(yaw.source) == {"gps_position"}
    assert not independent_target("gps_position", {"gps"})
    assert independent_target("independent_heading", {"gps", "imu"})


def test_installation_change_and_unknown(tmp_path: Path):
    records = [
        {
            "channel": "steer_deg",
            "until": "2026-06-01",
            "revision": "first",
            "scale": 1.0,
            "apply": True,
        },
        {
            "channel": "steer_deg",
            "from": "2026-06-01",
            "revision": "second",
            "scale": -1.0,
            "apply": True,
        },
    ]
    (tmp_path / "calibrations.yaml").write_text(yaml.safe_dump({"schema": 1, "records": records}))
    r = TelemetryReader(tmp_path)
    assert r.calibration("2026-05-31_session", "steer_deg").revision == "first"
    assert r.calibration("2026-06-01_session", "steer_deg").scale == -1.0
    assert r.calibration("2026-06-01_session", "brake_bar").basis == "unknown"
    assert np.isnan(r.calibration("2026-06-01_session", "brake_bar").uncertainty)


def test_telemetry_policy_no_compatibility_mode(tmp_path: Path, monkeypatch):
    monkeypatch.delenv("M0_TELEMETRY_MODE", raising=False)
    default = TelemetryReader(tmp_path)
    assert default.mode == "refined"
    monkeypatch.setenv("M0_TELEMETRY_MODE", "refined")
    assert TelemetryReader(tmp_path).signature == default.signature
    monkeypatch.setenv("M0_TELEMETRY_MODE", "compatibility")
    with pytest.raises(ValueError, match="Unset M0_TELEMETRY_MODE"):
        TelemetryReader(tmp_path)
