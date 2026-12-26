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
# The shipped law and the opt-in load law. At constant speed on the flat the loads are static and
# the two are the same model, so the load law's recorded-speed cases swing the speed.
LAW = pytest.mark.parametrize("powers", [(1.0, 1.0), (0.5, 0.5)])
MOVING = pytest.mark.parametrize("powers, swing", [((1.0, 1.0), 0.0), ((0.5, 0.5), 3.0)])


def turn(speed=23.0, steer=0.0, n=401, swing=0.0):
    t = np.arange(n) * 0.005
    speed = np.full_like(t, speed) + swing * np.sin(2 * t)
    return b.Turn(t, speed, np.full_like(t, steer), t * 0.0, "a")


def law(tire, powers):
    return replace(tire, stiffness_power=powers[0], grip_power=powers[1])


def scaled(load, static, power):
    return static * (load / static) ** power


@LAW
def test_m3_controls_only(powers):
    tire = law(TIRE, powers)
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
    motion = b.simulate(case, tire, NAME, pedals)
    np.testing.assert_allclose(motion.state[:, 0], v, atol=1e-9, rtol=0)
    case.speed[1:] = case.yaw[1:] = sig.geom.speed[1:] = np.nan
    sig.geom.course[:] = sig.long_g[:] = sig.lat_g[:] = np.nan
    predicted = b.simulate(case, tire, NAME, pedals)
    np.testing.assert_array_equal(predicted.state, motion.state)


@MOVING
def test_symmetry_and_step(powers, swing):
    tire = law(TIRE, powers)
    case = turn(swing=swing)
    case.steer[:] = 30 * np.sin(case.t * 4)
    motion = b.simulate(case, tire, NAME)
    mirror = b.simulate(replace(case, steer=-case.steer), tire, NAME)
    np.testing.assert_allclose(
        motion.state, mirror.state * [1, -1, -1, -1, 1, -1], rtol=0, atol=1e-9
    )
    fine = b.simulate(case, tire, NAME, step=0.0025)
    assert np.abs(motion.forces[:, 0]).max() < 1
    assert np.abs(np.rad2deg(fine.state[::2, 2] - motion.state[:, 2])).max() < 0.05


@pytest.mark.parametrize("powers, grade", [((1.0, 1.0), 0.0), ((0.5, 0.5), 0.0), ((0.5, 0.5), 0.1)])
def test_exact_steady_turn(powers, grade):
    # Equal front and rear grip and stiffness, choose rear slip. Balance requires equal
    # transverse forces per static axle load after projection through the steering angle.
    # On the flat the loads are static whatever the powers. On a climb the rear drives against
    # the grade inside its limit, and load moves to it at the grade's forward g.
    from scipy.optimize import brentq

    tire = law(b.Tire(13.0, 0.0, 1.2, 14.0, 1.2, 14.0), powers)
    slip = 0.035
    u = 22.0
    static = np.array([SHARE, 1 - SHARE]) * b.G
    load = static + np.array([-1, 1]) * HEIGHT * grade * b.G
    (cf, cr), (mf, mr) = (scaled(load, static, p) * k for p, k in zip(powers, (14, 1.2)))
    free = np.sqrt(mr**2 - (b.G * grade) ** 2)
    ay = free * np.tanh(cr * slip / free) / (1 - SHARE)
    yaw = ay / u
    front = np.arctan(LENGTH * yaw / u - np.tan(slip))
    angle = brentq(lambda d: np.cos(d) * mf * np.tanh(cf * (d - front) / mf) - SHARE * ay, 0, 0.2)
    case = replace(turn(u, np.degrees(angle) * 13, 2001), grade=np.full(2001, grade))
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


def test_load_law():
    # Front share 0.625 at rest and 0.15625 at 1.875 g forward: a quarter of the front's static
    # load and 2.25 times the rear's. Stiffness to the power 0.5 is a half and 1.5 times the
    # static one, grip to the power 2 a sixteenth and 5.0625 times. Both axles at the same slip.
    geometry = 2.0, 0.625, 0.25, 0.6
    front, rear = 0.625 * b.G, 0.375 * b.G
    slip = 0.02
    args = 20.0, -20.0 * np.tan(slip), 0.0, 0.0, 1.875, 0.0, 0.0, 0.0, geometry
    grip = front / 16, 0.1 * 5.0625 * rear
    stiffness = 8.0 * front / 2, 8.0 * 1.5 * rear
    for force, curve in ((b.forces, np.tanh), (b._curve_forces, lambda z: z / (1 + z**4) ** 0.25)):
        total = force(*args, (1.0, 8.0, 0.1, 8.0, 0.5, 2.0))
        expected = [g * curve(c * slip / g) for g, c in zip(grip, stiffness)]
        assert total[4::2] == pytest.approx(expected, rel=1e-12)


@MOVING
def test_force_handover(powers, swing):
    tire = law(TIRE, powers)
    case = turn(20, 40, n=70, swing=swing)

    def split(*args):
        total = b.forces(*args)
        xf, yf, xr, yr = total[3:]
        x, y, m = (
            np.array([xf, yf, LENGTH * (1 - SHARE) * yf]) * 0.5
            + np.array([xr, yr, -LENGTH * SHARE * yr]) * 0.5
        ) * 2
        return x, y, m, *total[3:]

    motion = b.simulate(case, tire, NAME)
    np.testing.assert_allclose(
        b.simulate(case, tire, NAME, force=split).state, motion.state, atol=1e-9, rtol=0
    )

    def extra(*args):
        fx, fy, m, *axles = b.forces(*args)
        return fx, fy, m + 1.0, *axles

    still = turn(20, n=2)
    # For a constant moment isolate yaw acceleration by disabling cornering stiffness.
    loose = replace(tire, rear_stiffness=0.0, front_stiffness=0.0)
    derivative = b.simulate(still, loose, NAME, force=extra).state[1, 2] / 0.005
    assert derivative == pytest.approx(1 / (LENGTH**2 * SHARE * (1 - SHARE)), abs=1e-9)


@LAW
@pytest.mark.parametrize("braking", [True, False])
def test_limits(braking, powers):
    tire = law(TIRE, powers)
    sig = _signals(5, gear=np.full(5, 2.0))
    sig.brake_on[:] = braking
    sig.brake[:] = 100 if braking else 0
    sig.throttle[:] = 0 if braking else 1
    for speed in np.arange(8.0, 86.0):
        case = turn(speed, 450, n=len(sig.gear))
        if speed == 8 and braking:
            with pytest.raises(replay.Unsupported, match="8 m/s"):
                b.simulate(case, tire, NAME, (CAR, sig, 0.5, 1.0))
            continue
        sig.geom.t[:] = np.arange(len(sig.gear)) * 0.005
        motion = b.simulate(case, tire, NAME, (CAR, sig, 0.5, 1.0))
        assert np.isfinite(motion.state).all()
        g, x, y, m, xf, yf, xr, yr = motion.forces.T
        load = b.G * SHARE - HEIGHT * (
            -CAR.mu_b * b.G if braking else CAR.p_specific / motion.state[:, 0]
        )
        front = scaled(load, b.G * SHARE, powers[1])
        rear = scaled(b.G - load, b.G * (1 - SHARE), powers[1])
        assert np.all(np.hypot(xf, yf) <= TIRE.front_grip * front + 1e-9)
        assert np.all(np.hypot(xr, yr) <= TIRE.rear_grip * rear + 1e-9)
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
