"""Straight-line control replay (#809). All accelerations and gains are in SI per logged unit."""

from __future__ import annotations

from collections.abc import Iterable

import numpy as np

from ...tire_etl.kinematics import G_MS2
from . import samples as smp
from .solver import SolverCar


class Unsupported(ValueError):
    """A window cannot be driven with the available controls."""


def _ratios(car: SolverCar, sig: smp.Signals) -> np.ndarray:
    """Speed per 1000 rpm. Resolve shift gaps before applying any full-power comparison."""
    t, gear = sig.geom.t, sig.gear
    known = np.flatnonzero(np.isin(gear, car.gear_numbers))
    if not len(known) or not np.isfinite(gear).all():
        raise Unsupported("missing gear")
    ratio = dict(zip(car.gear_numbers, car.gears))
    result = np.zeros_like(t, dtype=float)
    changes = np.flatnonzero(np.diff(gear[known])) + 1
    start = 0
    for index in changes:
        a, b = known[index - 1], known[index]
        middle = (t[a] + t[b]) / 2
        if gear[b] == gear[a] + 1:
            lifts = [
                (lo, hi)
                for lo, hi in smp.runs(sig.throttle < smp.FULL_THROTTLE)
                if lo <= b and hi >= a
            ]
            if lifts:
                left, right = min(lifts, key=lambda p: abs((t[p[0]] + t[p[1]]) / 2 - middle))
                middle = (t[left] + t[right]) / 2
        stop = np.searchsorted(t, middle)
        result[start:stop] = ratio[gear[a]]
        start = stop
    result[start:] = ratio[gear[known[-1]]]
    # An unmatched ratio during an off-power coast needs no engine lookup.
    invalid = ~np.isin(gear, car.gear_numbers)
    if np.any(invalid & (sig.throttle > smp.CLOSED_THROTTLE)):
        if not len(changes) or invalid[0] or invalid[-1]:
            raise Unsupported("missing gear under power")
    return result


def _drag(car: SolverCar, sig: smp.Signals) -> np.ndarray:
    # Logged lateral g includes measured speed. Use the same heading rate with predicted speed.
    yaw = np.gradient(sig.geom.course, sig.geom.t)
    return np.asarray(car.c_drag + car.k_corner_drag * yaw**2 / G_MS2)


def _controls(car, sig, closed, gain, full_power=False):
    for name in ("throttle", "brake"):
        if not np.isfinite(getattr(sig, name)).all():
            raise Unsupported(f"missing {name}")
    ratios = _ratios(car, sig)
    opening = np.ones_like(sig.throttle) if full_power else np.clip(sig.throttle, 0, 1)
    pressure = np.where(sig.brake_on, np.maximum(sig.brake, 0), 0.0)
    if not np.isfinite(closed) or (pressure.any() and not np.isfinite(gain)):
        raise Unsupported("no fit")
    retard = np.minimum(
        car.mu_b * G_MS2,
        closed * ((opening <= smp.CLOSED_THROTTLE) | sig.brake_on) + pressure * np.nan_to_num(gain),
    )
    return ratios, opening, retard


def replay(
    car: SolverCar, sig: smp.Signals, closed: float, gain: float, *, full_power: bool = False
) -> tuple[np.ndarray, np.ndarray]:
    """Speed (m/s), distance (m) on the fixes of one window. Only its first speed seeds the run."""
    ratios, opening, retard = _controls(car, sig, closed, gain, full_power)
    drag = _drag(car, sig)
    slope = G_MS2 * sig.grade if sig.grade is not None else np.zeros_like(drag)
    if not np.isfinite(drag + slope).all():
        raise Unsupported("missing grade or lateral acceleration")
    loss = slope + retard
    speed = np.empty(len(opening))
    speed[0] = sig.geom.speed[0]
    distance = np.zeros(len(speed))
    dt = np.diff(sig.geom.t)

    def acceleration(v: float, i: int) -> float:
        power = car.p_specific
        if car.curve_rpm:
            rpm = v * 1000 / ratios[i]
            power = car._curve(np.array([rpm]))[0]
        return float(opening[i] * power * car.power_scale / v - drag[i] * v**2 - loss[i])

    for i, step in enumerate(dt):
        v = speed[i]
        initial = acceleration(v, i)
        trial = v + step * initial
        if trial <= 0:
            raise Unsupported("stopped")
        speed[i + 1] = v + step * (initial + acceleration(trial, i + 1)) / 2
        distance[i + 1] = distance[i] + step * (v + speed[i + 1]) / 2
    return speed, distance


def fit_constants(
    training: Iterable[tuple[str, SolverCar, smp.Signals]], *, closed: float = np.nan
) -> tuple[float, float]:
    """Median coast loss per car/engine, then gain for one logger with that loss supplied.

    Remove road loads on measured training traces. Give each coast one vote, and use the
    straight, pressure-bearing samples of brake applications below the fitted grip limit.
    """
    coasts, brakes = [], []
    for kind, car, sig in training:
        if kind not in ("coast", "braking"):
            continue
        v = sig.geom.speed
        grade = sig.grade if sig.grade is not None else 0.0
        decel = -(sig.long_g + grade) * G_MS2 - _drag(car, sig) * v**2
        good = smp.in_straight_line(sig) & np.isfinite(decel)
        if kind == "coast":
            if good.any():
                coasts.append(np.median(decel[good]))
        else:
            good &= sig.brake_on & (sig.brake > 0) & (decel < car.mu_b * G_MS2)
            if good.any():
                brakes.append((decel[good], sig.brake[good]))
    if not np.isfinite(closed) and coasts:
        closed = max(0.0, float(np.median(coasts)))
    gains = [np.median((d - closed) / p) for d, p in brakes] if np.isfinite(closed) else []
    return closed, max(0.0, float(np.median(gains))) if gains else np.nan
