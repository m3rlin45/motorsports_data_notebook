import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import maneuvers, turns

from .test_samples import _signals


def test_steering_law_and_mirror():
    t = np.arange(500) * 0.04
    v = 25 + 7 * np.sin(t * 0.6)
    steer = 50 * np.sin(t * 1.5)
    mu = 1.3
    params = (2400.0, 15.0, 0.12)
    yaw = turns.predict(t, v, steer, 0.0, mu, *params)
    for sign in [1, -1]:
        assert turns.fit(t, v, yaw * sign, steer * sign, mu) == pytest.approx(params, rel=0.01)
        np.testing.assert_allclose(
            turns.predict(t, v, steer * sign, 0.0, mu, *params), yaw * sign, atol=1e-9
        )


def test_windows_stop_at_gaps_and_missing_samples():
    sig = _signals(steer=np.full(500, 31.0), raw_yaw=np.ones(500), info={"mu": 1.3})
    sig.geom.lag = maneuvers.geo.LagFit(tau_s=0.0, scatter_deg=0.1)
    sig.steer[60:70] = 0
    sig.steer[70:120] = -31
    sig.geom.seg[130:] = 1
    sig.geom.t_discard = sig.geom.t[200:202]
    sig.raw_yaw[300] = np.nan
    sig.geom.speed[400] = 7
    rows = maneuvers.session_windows(sig, "s", "Inferno 86", "sodegaura").to_pylist()
    turns_only = [r for r in rows if r["kind"] == "turn"]
    assert len(turns_only) == 5
    assert turns_only[0]["turn_type"] == "direction change"
    assert len({r["window_id"] for r in turns_only}) == 5
    for w, k in zip(turns_only, [130, 200, 300, 400, 500]):
        assert w["end_ms"] < k * 40


def test_rejected_yaw_never_uses_gps_fallback(monkeypatch):
    import pyarrow as pa

    sig = _signals()
    sig.lat_g[:] = np.sin(sig.geom.t)
    sig.lat_g[:50] = 0
    yaw = np.degrees(sig.lat_g * turns.G_MS2 / sig.geom.speed)

    class Reader:
        def only(self, ids):
            return self

        def using(self, corrections):
            assert corrections == turns.RAW
            return self

        def samples(self, names):
            values = 4 * yaw + 8 if names == ["steer_deg"] else 0.874 * yaw
            keep = (sig.geom.t < 10) | (sig.geom.t > 10.5)
            return pa.table({"t_ms": sig.geom.t[keep] * 1000, "value": values[keep]})

    monkeypatch.setattr(turns.geo, "session_telemetry", lambda root: Reader())
    row = {"car": "Inferno 86"}
    assert turns.read(None, "s", sig, row) is None
    assert row["slope"] == pytest.approx(0.874)
    assert row["zero"] == pytest.approx(8, abs=0.05)
    assert np.isnan(sig.raw_yaw[250:263]).all()
    np.testing.assert_allclose(sig.raw_yaw[:250], 0.874 * yaw[:250], atol=1e-9)
