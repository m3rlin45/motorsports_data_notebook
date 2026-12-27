from dataclasses import replace

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import bicycle as b
from motorsports_data_notebook.tire_model.lapsim import replay

from .test_replay import CAR, _window
from .test_samples import _signals

NAME = "Inferno 86"
TIRE = b.Tire(13.0, 0.05, 1.2, 14.0, 1.13, 13.0)
LENGTH, SHARE, HEIGHT, BIAS = b.GEOMETRY[NAME]


def turn(speed=23.0, steer=0.0, n=401):
    t = np.arange(n) * 0.005
    return b.Turn(t, np.full_like(t, speed), np.full_like(t, steer), t * 0.0, "a")


def test_m3_controls_only():
    case = turn(40)
    sig = _window()
    sig.geom.t[:] = case.t[: len(sig.geom.t)]
    sig.throttle[45:] = 0
    sig.brake_on[54:] = True
    sig.brake[54:] = 4
    sig.grade = sig.geom.t * 0.02
    case = turn(40, n=len(sig.geom.t))
    car = replace(
        CAR, curve_rpm=(5000.0, 9000.0), curve_p=(80.0, 110.0), c_drag=0.001, k_corner_drag=1.0
    )
    pedals = car, sig, 0.5, 1.0
    v, _ = replay.replay(*pedals)
    motion = b.simulate(case, TIRE, NAME, pedals)
    np.testing.assert_allclose(motion.state[:, 0], v, atol=1e-9, rtol=0)
    case.speed[1:] = case.yaw[1:] = sig.geom.speed[1:] = np.nan
    sig.geom.course[:] = sig.long_g[:] = sig.lat_g[:] = np.nan
    predicted = b.simulate(case, TIRE, NAME, pedals)
    np.testing.assert_array_equal(predicted.state, motion.state)


def test_symmetry_and_step():
    case = turn()
    case.steer[:] = 30 * np.sin(case.t * 4)
    motion = b.simulate(case, TIRE, NAME)
    mirror = b.simulate(replace(case, steer=-case.steer), TIRE, NAME)
    np.testing.assert_allclose(
        motion.state, mirror.state * [1, -1, -1, -1, 1, -1], rtol=0, atol=1e-9
    )
    fine = b.simulate(case, TIRE, NAME, step=0.0025)
    assert np.abs(motion.forces[:, 0]).max() < 1
    assert np.abs(np.rad2deg(fine.state[::2, 2] - motion.state[:, 2])).max() < 0.05


def test_exact_steady_turn():
    # Equal front and rear grip and stiffness, choose rear slip. Balance requires equal
    # transverse forces per static axle load after projection through the steering angle.
    from scipy.optimize import brentq

    tire = b.Tire(13.0, 0.0, 1.2, 14.0, 1.2, 14.0)
    slip = 0.035
    u = 22.0
    ay = 1.2 * b.G * np.tanh(14 * slip / 1.2)
    yaw = ay / u
    front = np.arctan(LENGTH * yaw / u - np.tan(slip))
    angle = brentq(lambda d: np.cos(d) * 1.2 * b.G * np.tanh(14 * (d - front) / 1.2) - ay, 0, 0.2)
    case = turn(u, np.degrees(angle) * 13, 2001)
    motion = b.simulate(case, tire, NAME)
    fine = b.simulate(case, tire, NAME, step=0.0025)
    assert motion.state[-1, 2] == pytest.approx(yaw, rel=0.001)
    assert abs(np.degrees(motion.state[-1, 2] - fine.state[-1, 2])) < 0.01


def test_fourth_power_curve():
    # Unit normalized slip at the front at turn-in, with no longitudinal demand.
    angle = TIRE.front_grip / TIRE.front_stiffness
    case = turn(steer=np.degrees(angle) * TIRE.ratio, n=2)
    tire = replace(TIRE, fourth_power=True)
    motion = b.simulate(case, tire, NAME)
    limit = b.G * SHARE * tire.front_grip
    assert motion.forces[0, 5] == pytest.approx(np.cos(angle) * limit / 2**0.25)

    # A 3-4-5 friction circle leaves four units for lateral force.
    for slip in (1e-8, -0.1, 100.0):
        along, across = b._axle(-3.0, slip, 5.0, 1.0, 8.0, True)
        z = 10 * slip
        assert across == pytest.approx(4 * z / (1 + z**4) ** 0.25, rel=1e-12, abs=0)
        assert np.hypot(along, across) <= 5.0 + 1e-12
    assert b._axle(-6.0, 0.1, 5.0, 1.0, 8.0, True) == (-5.0, 0.0)


def test_force_handover():
    case = turn(20, 40, n=70)

    def split(*args):
        total = b.forces(*args)
        xf, yf, xr, yr = total[3:]
        x, y, m = (
            np.array([xf, yf, LENGTH * (1 - SHARE) * yf]) * 0.5
            + np.array([xr, yr, -LENGTH * SHARE * yr]) * 0.5
        ) * 2
        return x, y, m, *total[3:]

    motion = b.simulate(case, TIRE, NAME)
    np.testing.assert_allclose(
        b.simulate(case, TIRE, NAME, force=split).state, motion.state, atol=1e-9, rtol=0
    )

    def extra(*args):
        fx, fy, m, *axles = b.forces(*args)
        return fx, fy, m + 1.0, *axles

    still = turn(20, n=2)
    # For a constant moment isolate yaw acceleration by disabling cornering stiffness.
    loose = replace(TIRE, rear_stiffness=0.0, front_stiffness=0.0)
    derivative = b.simulate(still, loose, NAME, force=extra).state[1, 2] / 0.005
    assert derivative == pytest.approx(1 / (LENGTH**2 * SHARE * (1 - SHARE)), abs=1e-9)


@pytest.mark.parametrize("braking", [True, False])
def test_limits(braking):
    sig = _signals(5, gear=np.full(5, 2.0))
    sig.brake_on[:] = braking
    sig.brake[:] = 100 if braking else 0
    sig.throttle[:] = 0 if braking else 1
    for speed in np.arange(8.0, 86.0):
        case = turn(speed, 450, n=len(sig.gear))
        if speed == 8 and braking:
            with pytest.raises(replay.Unsupported, match="8 m/s"):
                b.simulate(case, TIRE, NAME, (CAR, sig, 0.5, 1.0))
            continue
        sig.geom.t[:] = np.arange(len(sig.gear)) * 0.005
        motion = b.simulate(case, TIRE, NAME, (CAR, sig, 0.5, 1.0))
        assert np.isfinite(motion.state).all()
        g, x, y, m, xf, yf, xr, yr = motion.forces.T
        load = b.G * SHARE - HEIGHT * (
            -CAR.mu_b * b.G if braking else CAR.p_specific / motion.state[:, 0]
        )
        assert np.all(np.hypot(xf, yf) <= TIRE.front_grip * load + 1e-9)
        assert np.all(np.hypot(xr, yr) <= TIRE.rear_grip * (b.G - load) + 1e-9)
        np.testing.assert_allclose(
            [x, y, m],
            [xf + xr, yf + yr, LENGTH * ((1 - SHARE) * yf - SHARE * yr)],
            atol=1e-9,
            rtol=0,
        )


def test_stable_starts_share_front_parameters_across_periods():
    from motorsports_data_notebook.tire_model.lapsim.turns import MU

    starts = list(b._starts(np.random.default_rng(814), 3, NAME, "stable"))
    expected = [
        [ratio, 0.075, rear, stiffness] + [MU[NAME], front] * 3
        for ratio in (12, 16)
        for rear in (1.6, 1.9)
        for stiffness, front in ((25, 18.75), (40, 30))
    ]
    np.testing.assert_array_equal(starts, expected)
