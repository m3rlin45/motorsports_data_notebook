"""Two-wheel control replay (#814). SI per unit mass, positive right. Angles in radians
inside the integrator, logged steering and yaw rate in degrees and degrees/s.
"""

import math
from dataclasses import dataclass, field
from itertools import product
from typing import NamedTuple

import numpy as np

from ...tire_etl.kinematics import G_MS2 as G
from . import replay
from ._kernel import njit


@dataclass
class Turn:
    t: np.ndarray
    speed: np.ndarray
    steer: np.ndarray
    yaw: np.ndarray
    period: str
    bank: np.ndarray | None = None
    grade: np.ndarray | None = None


@dataclass
class Tire:
    ratio: float
    delay: float
    rear_grip: float
    rear_stiffness: float
    front_grip: float
    front_stiffness: float
    fourth_power: bool = False
    # Opt-in load law: axle stiffness and grip are static * (load / static) ** power.
    # Kept out of the repr, which the saved fits record.
    stiffness_power: float = field(default=1.0, repr=False)
    grip_power: float = field(default=1.0, repr=False)


# Assumed wheelbase (m), static front share, CG height / wheelbase, brake bias.
# Inferno shares and height follow heat_input. Assume axle point masses for yaw inertia.
GEOMETRY = {"Inferno 86": (2.57, 0.53, 0.18, 0.65), "KK-SII": (2.20, 0.45, 0.14, 0.58)}


@njit(cache=True)
def _axle(demand, slip, load, grip, stiffness, fourth_power=False, stiffness_load=None):
    limit = load * grip
    along = max(-limit, min(limit, demand))
    free = math.sqrt(max(0.0, limit**2 - along**2))
    if not free:
        return along, 0.0
    z = (load if stiffness_load is None else stiffness_load) * stiffness * slip / free
    across = free * z / math.sqrt(math.sqrt(1.0 + z**4)) if fourth_power else free * math.tanh(z)
    return along, across


@njit(cache=True)
def _scaled(load, static, power):
    return load if power == 1.0 else static * (load / static) ** power


@njit(cache=True)
def forces(u, v, yaw, angle, gx, gy, front, rear, geometry, tire):
    """Body-frame resultant and yaw moment, then front and rear components for inspection."""
    return _forces(u, v, yaw, angle, gx, front, rear, geometry, tire, False)


@njit(cache=True)
def _curve_forces(u, v, yaw, angle, gx, gy, front, rear, geometry, tire):
    return _forces(u, v, yaw, angle, gx, front, rear, geometry, tire, True)


@njit(cache=True)
def _forces(u, v, yaw, angle, gx, front, rear, geometry, tire, fourth_power):
    length, share, height, bias = geometry
    mu_f, cf, mu_r, cr, stiffness_power, grip_power = tire
    load = G * min(1.0, max(0.0, share - height * gx))
    rest, front_static, rear_static = G - load, G * share, G * (1 - share)
    a, b = length * (1 - share), length * share
    fx, fy = _axle(
        front,
        angle - math.atan2(v + a * yaw, u),
        _scaled(load, front_static, grip_power),
        mu_f,
        cf,
        fourth_power,
        _scaled(load, front_static, stiffness_power),
    )
    rx, ry = _axle(
        rear,
        math.atan2(b * yaw - v, u),
        _scaled(rest, rear_static, grip_power),
        mu_r,
        cr,
        fourth_power,
        _scaled(rest, rear_static, stiffness_power),
    )
    c, s = math.cos(angle), math.sin(angle)
    x, y = c * fx - s * fy, s * fx + c * fy
    return x + rx, y + ry, a * y - b * ry, x, y, rx, ry


@njit(cache=True)
def _integrate(grid, controls, engine, geometry, tire, yaw, pedals, force):
    length, share, height, bias = geometry
    inertia = length**2 * share * (1 - share)
    rpm, power, drag = engine
    # u, v, yaw rate, heading, forward and rightward displacement from the initial pose.
    state = np.zeros(6)
    state[0], state[2] = controls[0, 0], yaw
    result = np.empty((len(grid), 14))
    gy = 0.0
    initial = np.empty(6)
    for i in range(len(grid)):
        dt = grid[i + 1] - grid[i] if i + 1 < len(grid) else 0.0
        for stage in range(2):
            speed, steer, bank, grade, opening, ratio, loss = controls[i + stage]
            if not pedals:
                state[0] = speed
            u, v, r, heading, x, y = state
            if u < 8:
                raise replay.Unsupported("below 8 m/s")
            if pedals:
                revs = u * 1000 / ratio
                p = power[0] * revs / rpm[0] if revs < rpm[0] else np.interp(revs, rpm, power)
                drive = opening * p / u
            else:
                drive = max(0.0, opening)
            front = -bias * loss
            rear = drive - (1 - bias) * loss
            gx = (front + rear - drag * u**2) / G
            total = force(u, v, r, steer, gx, gy, front, rear, geometry, tire)
            fx, fy, moment, xf, yf, xr, yr = total
            gy = fy / G
            c, s = math.cos(heading), math.sin(heading)
            rate = (
                fx - drag * u**2 - G * grade + r * v,
                (fy + G * math.sin(bank)) / math.cos(bank) - r * u,
                moment / inertia,
                r,
                u * c - v * s,
                u * s + v * c,
            )
            if stage == 0:
                result[i, :6] = state
                result[i, 6:] = gy, fx, fy, moment, xf, yf, xr, yr
                if not dt:
                    break
                for k in range(6):
                    initial[k] = state[k]
                    state[k] += dt * rate[k]
            else:
                for k in range(6):
                    state[k] = (initial[k] + state[k] + dt * rate[k]) / 2
    return result


class Motion(NamedTuple):
    t: np.ndarray
    state: np.ndarray
    forces: np.ndarray


def _inputs(turn, pedals, step):
    t = turn.t
    grid = np.linspace(t[0], t[-1], max(1, round((t[-1] - t[0]) / step)) + 1)
    bank = np.zeros_like(t) if turn.bank is None else turn.bank
    grade = np.zeros_like(t) if turn.grade is None else turn.grade
    if pedals is None:
        # Infer tractive effort from recorded speed. No measured accelerations or yaw feedback.
        effort = np.gradient(turn.speed, t) + G * grade
        opening, ratios, loss = effort, np.ones_like(t), np.maximum(0, -effort)
        engine = (np.ones(1), np.zeros(1), 0.0)
        speed = turn.speed
    else:
        car, sig, closed, gain = pedals
        ratios, opening, loss = replay._controls(car, sig, closed, gain)
        rpm = np.array(car.curve_rpm or (1.0,))
        power = np.array(car.curve_p or (car.p_specific,)) * car.power_scale
        engine = rpm, power, car.c_drag
        speed = np.full_like(t, turn.speed[0], dtype=float)
        if sig.grade is not None:
            grade = sig.grade
    controls = np.column_stack(
        [np.interp(grid, t, x) for x in (speed, turn.steer, bank, grade, opening, ratios, loss)]
    )
    if not np.isfinite(controls).all():
        raise replay.Unsupported("missing turn input")
    if not np.isfinite(turn.yaw[0]):
        raise replay.Unsupported("missing initial yaw")
    return grid, controls, engine


def simulate(turn, tire, car_name, pedals=None, *, step=0.005, force=forces):
    """Heun replay at 5 ms. Motion columns u,v,r,heading,x,y and lateral tire g,
    Fx,Fy,M,Fxf,Fyf,Fxr,Fyr per kg. Pedals supplies M3's (car, signals, closed, gain).
    """
    grid, controls, engine = _inputs(turn, pedals, step)
    controls[:, 1] = np.deg2rad(np.interp(grid - tire.delay, turn.t, turn.steer)) / tire.ratio
    axles = tire.front_grip, tire.front_stiffness, tire.rear_grip, tire.rear_stiffness
    params = *axles, tire.stiffness_power, tire.grip_power
    run = _integrate if force is forces else getattr(_integrate, "py_func", _integrate)
    if force is forces and tire.fourth_power:
        force = _curve_forces
    out = run(
        grid,
        controls,
        engine,
        GEOMETRY[car_name],
        params,
        np.deg2rad(turn.yaw[0]),
        pedals is not None,
        force,
    )
    return Motion(grid, out[:, :6], out[:, 6:])


def predict(turn, tire, car_name, pedals=None):
    """Speed, yaw (deg/s) and lateral tire g at logged times."""
    t, state, loads = simulate(turn, tire, car_name, pedals)
    return np.column_stack(
        [np.interp(turn.t, t, x) for x in (state[:, 0], np.rad2deg(state[:, 2]), loads[:, 0])]
    )


def _starts(rng, count, car_name, experiment):
    if experiment:
        from .turns import MU

        if car_name != "Inferno 86" or experiment not in ("stable", "curve"):
            raise ValueError(f"Unsupported steering experiment {experiment} for {car_name}")
        for ratio, rear, stiffness in product([12.0, 16.0], [1.6, 1.9], [25.0, 40.0]):
            yield np.array(
                [ratio, 0.075, rear, stiffness] + [MU[car_name], 0.75 * stiffness] * count
            )
    else:
        for _ in range(8):
            yield rng.uniform(
                [7.0, 0.0, 1.0, 8.0] + [1.0, 8.0] * count,
                [18.0, 0.15, 1.6, 25.0] + [1.6, 25.0] * count,
            )


def fit(turns, car_name, experiment=None):
    """Joint fit of car and period parameters. Stiffnesses can trade off at similar cost."""
    from scipy.optimize import least_squares
    from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

    fourth_power = experiment == "curve"
    force = _curve_forces if fourth_power else forces
    periods = sorted({turn.period for turn in turns})
    rng = np.random.default_rng(814)
    cases = []
    for i, period in enumerate(periods):
        group = [turn for turn in turns if turn.period == period]
        for j in rng.choice(len(group), min(len(group), 96 // len(periods)), replace=False):
            turn = group[j]
            cases.append((i, turn, *_inputs(turn, None, 0.005)))

    # Each turn depends on six settings. Perturb each period's fronts together,
    # then scatter those two columns into the joint Jacobian for the optimizer.
    row_period = np.repeat([i for i, *_ in cases], [len(t.t) for _, t, *_ in cases])

    def residual(x):
        errors = []
        for i, turn, grid, controls, engine in cases:
            controls[:, 1] = np.deg2rad(np.interp(grid - x[1], turn.t, turn.steer)) / x[0]
            params = x[4 + 2 * i], x[5 + 2 * i], x[2], x[3], 1.0, 1.0
            out = _integrate(
                grid,
                controls,
                engine,
                GEOMETRY[car_name],
                params,
                np.deg2rad(turn.yaw[0]),
                False,
                force,
            )
            errors.append(np.interp(turn.t, grid, np.rad2deg(out[:, 2])) - turn.yaw)
        return np.concatenate(errors)

    def jacobian(x):
        base = residual(x)
        jac = np.zeros((len(base), len(x)))
        rows = np.arange(len(base))
        for k in range(6):
            trial = x.copy()
            if k < 4:
                trial[k] += 1e-6
                column = np.full(len(base), k)
            else:
                trial[k::2] += 1e-6
                column = k + 2 * row_period
            jac[rows, column] = (residual(trial) - base) / 1e-6
        return jac

    lower = [3.0, 0.0, 0.6, 3.0] + [0.6, 3.0] * len(periods)
    upper = [30.0, 0.3, 2.0, 45.0] + [2.0, 45.0] * len(periods)
    fits = []
    with threadpool_limits(limits=1, user_api="blas"):
        for start in _starts(rng, len(periods), car_name, experiment):
            fits.append(
                least_squares(
                    residual,
                    start,
                    jac=jacobian,
                    bounds=(lower, upper),
                    x_scale="jac",
                    ftol=1e-5,
                    max_nfev=36,
                )
            )
    fits.sort(key=lambda f: f.cost)
    x = fits[0].x
    tires = {
        p: Tire(x[0], x[1], x[2], x[3], x[4 + 2 * i], x[5 + 2 * i], fourth_power)
        for i, p in enumerate(periods)
    }
    return tires, np.array([np.sqrt(np.mean(f.fun**2)) for f in fits])
