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


def _session():
    """Six turns: gentle, medium at 0.5, medium, near limit at 0.8, a direction change, 30 deg."""
    sig = _signals(n=700, steer=np.zeros(700), raw_yaw=np.ones(700), info={"mu": 1.25})
    sig.geom.lag = maneuvers.geo.LagFit(tau_s=0.0, scatter_deg=0.1)
    turns_at = [(20, 20, 0.6), (120, -20, 0.625), (220, 25, 0.99), (320, 31, 1.0), (420, 31, 1.0)]
    for first, steer, g in turns_at:
        sig.steer[first : first + 50] = steer
        sig.lat_g[first : first + 50] = g * np.sign(steer)
    sig.steer[445:470], sig.lat_g[445:470] = -31, -1.2
    sig.steer[520:545], sig.steer[545:570], sig.lat_g[520:570] = 30, -30, 0.3
    return sig


def test_windows_classes_are_unchanged_by_the_shared_grip_rule():
    assert list(turns.windows(_session())) == [
        (20, 69, "gentle"),
        (120, 169, "medium"),
        (220, 269, "medium"),
        (320, 369, "near limit"),
        (420, 469, "direction change"),
        (520, 569, "gentle"),
    ]
    for g in [0.0, 0.49999, 0.5, 0.79999, 0.8, 1.5, np.nan]:
        before = "gentle" if g < 0.5 else "near limit" if g >= 0.8 else "medium"
        assert turns.grip_kind(g) == before
    assert [turns.grip_kind(g) for g in (0.49999, 0.5, 0.79999, 0.8)] == [
        "gentle",
        "medium",
        "medium",
        "near limit",
    ]


def _held(n, first, count, value, step=0.04):
    series = np.zeros(n)
    series[first : first + count] = value
    return np.arange(n) * step, series


def test_slide_needs_opposite_signs_past_both_thresholds_for_five_samples():
    assert (turns.STEER_DEG, turns.YAW_DPS, turns.HOLD_S) == (30, 5, 0.2)
    t, steer = _held(50, 10, 20, 31.0)
    for sign in [1, -1]:
        assert turns.slide(t, sign * steer, _held(50, 20, 5, -6.0 * sign)[1])
        assert not turns.slide(t, sign * steer, _held(50, 20, 4, -6.0 * sign)[1])
        # The same sign is a turn, however long.
        assert not turns.slide(t, sign * steer, _held(50, 10, 20, 6.0 * sign)[1])
    long = _held(50, 10, 20, -6.0)[1]
    assert turns.slide(t, steer, long)
    # Both thresholds are exclusive.
    assert not turns.slide(t, _held(50, 10, 20, 30.0)[1], long)
    assert not turns.slide(t, steer, _held(50, 10, 20, -5.0)[1])
    # Four samples twice are not five in a row.
    broken = long.copy()
    broken[14::5] = 0
    assert not turns.slide(t, steer, broken)
    broken[14] = np.nan
    assert not turns.slide(t, steer, broken)


def test_a_run_lasts_its_samples_times_the_median_step():
    for step, enough in [(0.04, 5), (0.05, 4), (0.02, 10)]:
        t, steer = _held(60, 10, 40, 31.0, step)
        assert turns.slide(t, steer, _held(60, 20, enough, -6.0)[1])
        assert not turns.slide(t, steer, _held(60, 20, enough - 1, -6.0)[1])
        both = _held(60, 5, enough, 6.0)[1] + _held(60, 30, enough, -6.0)[1]
        assert turns.reverses(t, both)
        assert not turns.reverses(t, both + _held(60, 30, 1, 6.0)[1])
    assert not turns.slide(np.zeros(1), np.full(1, 31.0), np.full(1, -6.0))
    assert not turns.reverses(np.zeros(0), np.zeros(0))


def test_reversal_needs_the_yaw_rate_held_both_ways():
    t, left = _held(50, 5, 5, 6.0)
    assert turns.reverses(t, left + _held(50, 30, 5, -6.0)[1])
    assert turns.reverses(t, -left - _held(50, 30, 5, -6.0)[1])
    assert not turns.reverses(t, left + _held(50, 30, 4, -6.0)[1])
    assert not turns.reverses(t, _held(50, 5, 4, 6.0)[1] + _held(50, 30, 5, -6.0)[1])
    assert not turns.reverses(t, left)
    assert not turns.reverses(t, -left)
    # Exclusive on both sides.
    assert not turns.reverses(t, left + _held(50, 30, 5, -5.0)[1])
    assert not turns.reverses(t, _held(50, 5, 5, 5.0)[1] + _held(50, 30, 5, -6.0)[1])


def test_measured_class_of_a_turn():
    t = np.arange(50) * 0.04
    swing = np.where(t < 1, 40.0, -40.0)
    reversal = np.where(t < 1, 10.0, -10.0)
    one_way = np.where(t < 1, 10.0, -2.0)
    kind = "direction change"
    assert turns.measured_kind(kind, "near limit", t, swing, reversal) == kind
    # Steering both ways without the car turning both ways is its grip class.
    for grip in ["gentle", "medium", "near limit"]:
        assert turns.measured_kind(kind, grip, t, swing, one_way) == grip
    # A reversal moves nothing into direction changes.
    for other in ["gentle", "medium", "near limit"]:
        assert turns.measured_kind(other, "gentle", t, swing / 2, reversal) == other
    # A slide comes first, whatever the class and with a reversal as well.
    caught = reversal.copy()
    caught[30:35] = 10.0
    assert turns.reverses(t, caught)
    for other in [kind, "gentle", "medium", "near limit"]:
        assert turns.measured_kind(other, "medium", t, swing, caught) == "slide"
    caught[34] = -10.0
    assert turns.measured_kind(kind, "medium", t, swing, caught) == kind


def test_measured_windows_use_supplied_calibration_and_preserve_boundaries():
    sig = _session()
    sig.raw_yaw[320:325] = -4.5
    sig.raw_yaw[420:445] = 8
    sig.raw_yaw[445:470] = -8
    original = list(turns.windows(sig))
    measured = list(turns.measured_windows(sig, 0.8, 0.0))
    assert measured == original[:3] + [(320, 369, "slide"), *original[4:]]
    assert list(turns.measured_windows(sig, 1.2, 0.0)) == original
    sig.raw_yaw[445:470] = -1
    assert list(turns.measured_windows(sig, 1.2, 0.0))[4] == (420, 469, "near limit")
    assert list(turns.windows(sig)) == original


def test_yaw_error_weights_elapsed_time_across_irregular_samples_and_window_splits():
    import pandas as pd

    t = np.array([0, 0.1, 0.4, 0.6])
    error = np.array([0, -2, 4, 0])
    rate = np.array([10, 10, -10, -10])

    def row(span):
        return dict(
            yaw=turns.squared_integral(t[span], error[span]),
            rate=turns.squared_integral(t[span], rate[span]),
        )

    whole = pd.DataFrame([row(slice(None))])
    split = pd.DataFrame([row(slice(0, 2)), row(slice(1, None))])
    # Trapezoids contribute 0.2, 3 and 1.6. The shared endpoint adds no duration.
    assert whole.yaw.iloc[0] == pytest.approx(4.8)
    expected = 100 * np.sqrt(4.8 / 60)
    for rows in [whole, split]:
        assert turns.yaw_error_pct(rows) == pytest.approx(expected)
        assert turns.yaw_error_pct(rows.assign(simple=rows.yaw / 4), "simple") == pytest.approx(
            expected / 2
        )
    assert np.isnan(turns.yaw_error_pct(split.assign(rate=0)))
    assert np.isnan(turns.yaw_error_pct(pd.DataFrame()))
    for column in ["yaw", "rate"]:
        for invalid in [np.nan, np.inf]:
            broken = split.copy()
            broken.loc[0, column] = invalid
            assert np.isnan(turns.yaw_error_pct(broken))
