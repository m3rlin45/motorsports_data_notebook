"""Z6 check script (not a repo test). Run inside the patched worktree:

    cd <worktree> && uv run python <this file>

Part A: the patched bicycle.simulate against the committee harness on rotation 1's draw.
Part B: the numbers behind #814's checks at powers (1, 1) and (0.5, 0.5), on the cases of tests/tire_model/lapsim/test_bicycle.py
and on variants that move load between the axles.
"""

import sys
from dataclasses import replace
from pathlib import Path

import numpy as np
from scipy.optimize import brentq

DATA = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data"
sys.path.insert(0, DATA)
sys.path.insert(0, str(Path.cwd()))

import harness as h  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import bicycle as b  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import replay  # noqa: E402
from tests.tire_model.lapsim.test_bicycle import BIAS, HEIGHT, LENGTH, NAME, SHARE, TIRE, law, scaled, turn  # noqa: E402
from tests.tire_model.lapsim.test_replay import CAR, _window  # noqa: E402
from tests.tire_model.lapsim.test_samples import _signals  # noqa: E402

X6 = np.array([15.7, 0.065, 2.0, 35.0, 1.3, 27.0])
LAWS = [(1.0, 1.0), (0.5, 0.5)]


def part_a():
    print("== A. patched bicycle.simulate against the harness, rotation 1's draw h.draw(h.rotation(h.dev(), 1)[0], 40, 814)")
    print(f"   parameters: ratio {X6[0]}, delay {X6[1]}, rear grip {X6[2]}, rear stiffness {X6[3]}, front grip {X6[4]}, front stiffness {X6[5]}")
    sample = h.draw(h.rotation(h.dev(), 1)[0], 40, 814)
    shipped = None
    for p, q, curve in [(1.0, 1.0, False), (0.5, 0.5, False), (0.5, 1.0, False), (1.0, 0.5, False), (0.5, 0.5, True)]:
        opt = h.options(p, q, curve=curve)
        yaw_gap = all_gap = 0.0
        finite, extreme, yaws = True, 0, []
        for case in h.prepare(sample, opt):
            out = h.run(case, X6, opt)
            m = b.simulate(case.turn, b.Tire(*X6, curve, p, q), h.CAR)
            mine = np.hstack([m.state, m.forces])
            yaw_gap = max(yaw_gap, float(np.abs(np.rad2deg(out[:, 2] - mine[:, 2])).max()))
            all_gap = max(all_gap, float(np.abs(out - mine).max()))
            finite &= bool(np.isfinite(mine).all())
            extreme += h.is_extreme(mine)
            yaws.append(np.rad2deg(mine[:, 2]))
        if shipped is None:
            shipped = yaws
        moved = max(float(np.abs(a - c).max()) for a, c in zip(yaws, shipped))
        rms = float(np.sqrt(np.mean(np.concatenate([a - c for a, c in zip(yaws, shipped)]) ** 2)))
        print(
            f"   p {p} q {q} curve {curve}: {len(sample)} turns, max |yaw - harness| {yaw_gap:.3g} deg/s, "
            f"max over all 14 columns {all_gap:.3g}, finite {finite}, extreme turns {extreme}, "
            f"yaw against (1, 1) tanh: max difference {moved:.3g}, RMS {rms:.3g} deg/s"
        )


def m3_case():
    sig = _window()
    case = turn(40)
    sig.geom.t[:] = case.t[: len(sig.geom.t)]
    sig.throttle[45:] = 0
    sig.brake_on[54:] = True
    sig.brake[54:] = 4
    sig.grade = sig.geom.t * 0.02
    case = turn(40, n=len(sig.geom.t))
    car = replace(CAR, curve_rpm=(5000.0, 9000.0), curve_p=(80.0, 110.0), c_drag=0.001, k_corner_drag=1.0)
    return case, (car, sig, 0.5, 1.0)


def m3(powers):
    tire = law(TIRE, powers)
    case, pedals = m3_case()
    v, _ = replay.replay(*pedals)
    motion = b.simulate(case, tire, NAME, pedals)
    gap = float(np.abs(motion.state[:, 0] - v).max())

    def matches(factor):
        weak = replace(tire, front_grip=tire.front_grip * factor, rear_grip=tire.rear_grip * factor)
        return np.abs(b.simulate(case, weak, NAME, pedals).state[:, 0] - v).max() <= 1e-9

    # Peak use of the grip limit: the smallest factor on both grips that still matches M3.
    low, high = 0.0, 1.0
    for _ in range(40):
        mid = (low + high) / 2
        low, high = (low, mid) if matches(mid) else (mid, high)
    case.speed[1:] = case.yaw[1:] = pedals[1].geom.speed[1:] = np.nan
    pedals[1].geom.course[:] = pedals[1].long_g[:] = pedals[1].lat_g[:] = np.nan
    again = b.simulate(case, tire, NAME, pedals)
    leak = float(np.abs(again.state - motion.state).max())
    both = bool(np.array_equal(again.state, motion.state) and np.array_equal(again.forces, motion.forces))
    return gap, high, leak, both


def mirror_and_step(powers, swing):
    tire = law(TIRE, powers)
    case = turn(swing=swing)
    case.steer[:] = 30 * np.sin(case.t * 4)
    motion = b.simulate(case, tire, NAME)
    mirror = b.simulate(replace(case, steer=-case.steer), tire, NAME)
    fine = b.simulate(case, tire, NAME, step=0.0025)
    shipped = b.simulate(case, TIRE, NAME)
    return (
        float(np.abs(motion.state - mirror.state * [1, -1, -1, -1, 1, -1]).max()),
        float(np.abs(np.rad2deg(fine.state[::2, 2] - motion.state[:, 2])).max()),
        float(np.abs(motion.forces[:, 0]).max()),
        float(np.abs(np.rad2deg(motion.state[:, 2] - shipped.state[:, 2])).max()),
    )


def steady(powers, grade):
    tire = law(b.Tire(13.0, 0.0, 1.2, 14.0, 1.2, 14.0), powers)
    slip, u = 0.035, 22.0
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
    return (
        float(motion.state[-1, 2] / yaw - 1),
        float(abs(np.degrees(motion.state[-1, 2] - fine.state[-1, 2]))),
        float(np.degrees(yaw)),
        float(ay / b.G),
    )


def limits(powers, braking):
    tire = law(TIRE, powers)
    sig = _signals(5, gear=np.full(5, 2.0))
    sig.brake_on[:] = braking
    sig.brake[:] = 100 if braking else 0
    sig.throttle[:] = 0 if braking else 1
    sig.geom.t[:] = np.arange(len(sig.gear)) * 0.005
    finite, over_front, over_rear, addition, runs = True, -np.inf, -np.inf, 0.0, 0
    for speed in np.arange(8.0, 86.0):
        if speed == 8 and braking:
            continue  # the test expects Unsupported here: the car is below 8 m/s after one step
        motion = b.simulate(turn(speed, 450, n=len(sig.gear)), tire, NAME, (CAR, sig, 0.5, 1.0))
        runs += 1
        finite &= bool(np.isfinite(motion.state).all() and np.isfinite(motion.forces).all())
        g, x, y, m, xf, yf, xr, yr = motion.forces.T
        load = b.G * SHARE - HEIGHT * (-CAR.mu_b * b.G if braking else CAR.p_specific / motion.state[:, 0])
        front = TIRE.front_grip * scaled(load, b.G * SHARE, powers[1])
        rear = TIRE.rear_grip * scaled(b.G - load, b.G * (1 - SHARE), powers[1])
        over_front = max(over_front, float((np.hypot(xf, yf) - front).max()))
        over_rear = max(over_rear, float((np.hypot(xr, yr) - rear).max()))
        parts = [xf + xr, yf + yr, LENGTH * ((1 - SHARE) * yf - SHARE * yr)]
        addition = max(addition, float(np.abs(np.array([x, y, m]) - parts).max()))
    return runs, finite, over_front, over_rear, addition


def handover(powers, swing):
    tire = law(TIRE, powers)
    case = turn(20, 40, n=70, swing=swing)

    def split(*args):
        total = b.forces(*args)
        xf, yf, xr, yr = total[3:]
        x, y, m = (
            np.array([xf, yf, LENGTH * (1 - SHARE) * yf]) * 0.5 + np.array([xr, yr, -LENGTH * SHARE * yr]) * 0.5
        ) * 2
        return x, y, m, *total[3:]

    def extra(*args):
        fx, fy, m, *axles = b.forces(*args)
        return fx, fy, m + 1.0, *axles

    motion = b.simulate(case, tire, NAME)
    swapped = b.simulate(case, tire, NAME, force=split)
    shipped = b.simulate(case, TIRE, NAME)
    loose = replace(tire, rear_stiffness=0.0, front_stiffness=0.0)
    derivative = b.simulate(turn(20, n=2), loose, NAME, force=extra).state[1, 2] / 0.005
    return (
        float(np.abs(swapped.state - motion.state).max()),
        float(abs(derivative - 1 / (LENGTH**2 * SHARE * (1 - SHARE)))),
        float(np.abs(np.rad2deg(motion.state[:, 2] - shipped.state[:, 2])).max()),
    )


def part_b():
    print("== B. #814's checks. 'law moves yaw by' is the largest yaw-rate difference from the shipped law on the same case.")
    for powers in LAWS:
        gap, use, leak, same = m3(powers)
        print(
            f"   {powers} M3 match, pedal mode, no steering: max |speed - M3| {gap:.3g} m/s (limit 1e-9); "
            f"peak use of a grip limit {use:.3f}; measured motion after the first sample set to NaN: "
            f"max change {leak:.3g}, state and forces identical {same}"
        )
    for powers in LAWS:
        for swing in (0.0, 3.0):
            mirror, halving, lat, moved = mirror_and_step(powers, swing)
            print(
                f"   {powers} mirror and step, speed swing {swing} m/s: mirror residual {mirror:.3g} (limit 1e-9); "
                f"step halving {halving:.3g} deg/s (limit 0.05); peak lateral g {lat:.3f}; law moves yaw by {moved:.3g} deg/s"
            )
    for powers in LAWS:
        for grade in (0.0, 0.1):
            error, halving, yaw, ay = steady(powers, grade)
            print(
                f"   {powers} steady turn, grade {grade}: yaw / exact - 1 = {error:+.3g} (limit 0.001); "
                f"step halving {halving:.3g} deg/s (limit 0.01); exact yaw {yaw:.6f} deg/s at {ay:.4f} g"
            )
    for powers in LAWS:
        for braking in (True, False):
            runs, finite, front, rear, addition = limits(powers, braking)
            print(
                f"   {powers} full steering, full {'brake' if braking else 'throttle'}, {runs} speeds to 85 m/s: finite {finite}; "
                f"largest |front force| - limit {front:+.3g}, |rear force| - limit {rear:+.3g} (limit +1e-9); "
                f"largest sum residual {addition:.3g} (limit 1e-9)"
            )
    for powers in LAWS:
        for swing in (0.0, 3.0):
            split, moment, moved = handover(powers, swing)
            print(
                f"   {powers} hand-over, speed swing {swing} m/s: left-right split residual {split:.3g} (limit 1e-9); "
                f"extra moment: |yaw acceleration - 1/inertia| {moment:.3g} (limit 1e-9); law moves yaw by {moved:.3g} deg/s"
            )


if __name__ == "__main__":
    part_b()
    part_a()
