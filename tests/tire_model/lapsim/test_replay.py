from dataclasses import replace

import numpy as np
import pytest

from motorsports_data_notebook.tire_etl.kinematics import G_MS2
from motorsports_data_notebook.tire_model.lapsim import heat, sim_export
from motorsports_data_notebook.tire_model.lapsim.replay import (
    SolverCar,
    Unsupported,
    fit_constants,
    replay,
)

from .test_heat import SHARE
from .test_samples import _signals

CAR = SolverCar(1, 1, 100, 0, gears=(5, 10), gear_numbers=(2, 3))


def _window():
    return _signals(126, throttle=np.ones(126), gear=np.full(126, 2.0))


def test_exact_after_five_seconds():
    sig = _window()
    v, s = replay(CAR, sig, 0, 0)
    assert v[-1] == pytest.approx(np.sqrt(40**2 + 2 * 100 * 5), abs=0.01)
    assert s[-1] == pytest.approx((v[-1] ** 3 - 40**3) / 300, abs=0.01)
    force = replace(CAR, curve_rpm=(12000.0,), curve_p=(120.0,))
    v, s = replay(force, sig, 0, 0)
    assert v[-1] == pytest.approx(50, abs=0.01)
    assert s[-1] == pytest.approx(225, abs=0.01)
    sig.throttle[:] = 0
    sig.grade = np.full(126, 0.02)
    v, _ = replay(CAR, sig, 1, 0)
    assert v[-1] == pytest.approx(40 - 5 * (1 + G_MS2 * 0.02), abs=0.01)


@pytest.mark.parametrize("name", ["Inferno 86", "KK-F", "KK-SII"])
def test_fitted_car_respects_supplied_gear_and_only_first_speed(name):
    models, _ = sim_export.load_cars(sim_export.default_cars())
    car = SolverCar.from_model(models[name], through_gears=True)
    sig = _window()
    sig.geom.speed[0] = 24.0
    sig.gear[45:80] = 0
    sig.gear[80:] = 3
    sig.throttle[50:70] = 0
    result = replay(car, sig, 1, 0)
    sig.geom.speed[1:] = np.nan
    sig.long_g[:] = sig.lat_g[:] = np.nan
    np.testing.assert_array_equal(result, replay(car, sig, 1, 0))
    assert result[0][70] < result[0][49]
    assert replay(car, sig, 1, 0, full_power=True)[0][-1] > result[0][-1]
    sig.gear[:] = 2
    assert replay(car, sig, 1, 0)[0][-1] != result[0][-1]


@pytest.mark.parametrize("field", ["power_scale", "c_drag"])
def test_car_scaling(field):
    sig = _window()
    sig.geom.t[1] = 1e-5
    car = replace(CAR, c_drag=0.001)

    def speed(factor):
        return replay(replace(car, **{field: getattr(car, field) * factor}), sig, 0, 0)[0][1]

    assert speed(1.01) - speed(0) == pytest.approx(1.01 * (speed(1) - speed(0)), abs=1e-9, rel=0)


@pytest.mark.parametrize("channel", ["gear", "brake", "throttle"])
def test_missing(channel):
    sig = _window()
    getattr(sig, channel)[10] = np.nan
    with pytest.raises(Unsupported, match=channel):
        replay(CAR, sig, 0, 0)


def test_logger_gain_and_braking_cap():
    coast = _window()
    coast.throttle[:] = 0
    coast.long_g[:] = -1 / G_MS2
    brake = _window()
    brake.throttle[:] = 0
    brake.brake_on[:] = True
    brake.brake[:] = 10
    brake.long_g[:] = -6 / G_MS2
    training = [("coast", CAR, coast), ("braking", CAR, brake)]
    closed, gain = fit_constants(training)
    assert (closed, gain) == pytest.approx((1, 0.5))
    brake.brake *= 1.6
    assert fit_constants(training[1:], closed=closed)[1] == pytest.approx(gain / 1.6)
    brake.brake[:30] = 100
    brake.brake_on[30:] = False
    assert replay(CAR, brake, closed, gain)[0][25] == pytest.approx(40 - G_MS2)


def test_replay_heat_stays_in_one_lap():
    sig = _window()
    v, _ = replay(CAR, sig, 0, 0)
    t = np.arange(250) * 0.04
    lat = np.full_like(t, 0.1)

    def laps(speed):
        return np.array(
            [
                heat.series_heat(t, speed, lat, np.zeros_like(t), SHARE, start, start + 5)
                for start in (0, 5)
            ]
        )

    logged = np.full_like(t, 40.0)
    baseline = laps(logged)
    logged[:125] = replay(replace(CAR, p_specific=0), sig, 0, 0)[0][:-1]
    np.testing.assert_allclose(laps(logged), baseline, atol=1e-9, rtol=0)
    logged[:125] = v[:-1]
    changed = laps(logged)
    assert np.all(changed[0] > baseline[0])
    np.testing.assert_array_equal(changed[1], baseline[1])
