"""Quasi-steady-state lap solver in the ground frame. The pace knob scales tire grip only. Trapezoidal
steps integrate squared speed forward under drive and backward under braking, then close the lap to
itself. Per-step outputs preserve distance and time. See docs/tire_model.md §2.12 D1 for the
equations.
"""

from __future__ import annotations

import math
from collections.abc import Sequence
from dataclasses import dataclass, fields, replace

import numpy as np

from ...tire_etl.kinematics import G_MS2
from . import _kernel
from . import circuit as circ
from .car import CarModel
from .track import DrivenLine

V_MAX_MS = 150.0
V_FLOOR_MS = 1.0
FIXED_POINT_ROUNDS = 4
STEP_TOL_MS = 1e-7
CLOSE_TOL_MS = 1e-3
CLOSE_MAX_ROUNDS = 20
#: Inferred gears inform shift points and reports. Driving through their curve failed the held-out
#: speed gate (§2.12), so use level power.
INFERRED_GEARS_DRIVE = False
#: Interpolate the braking constraint from the diamond toward an ellipse by grip.brake_ellipse.
BRAKE_SHAPE_DEFAULT = True
BRAKE_ONSET_DEFAULT = False
SHIFT_LOSS_DEFAULT = True
#: Apply an upshift's drive loss in a band just above shift speed, at this fraction of engine
#: power.
SHIFT_BAND_SHARE = 0.25
#: Avoid starting extra threads for small batches.
PARALLEL_MIN_NODES = 8000
U_RANGE = (0.3, 2.5)
U_TOL = 1e-7
CORNER_DRAG_DEFAULT = True
DRIVEN_AXLE_DEFAULT = True
#: The measured wet braking term stays out of the solver until it passes gate D2 (#206).
WET_BRAKE_DEFAULT = False
CURVE_BIN_RPM = 250.0
POWER_TABLE_DV = 0.25


@dataclass(frozen=True)
class Profile:
    """Lines of equally spaced nodes with right-positive horizontal curvature, sag-positive vertical
    curvature and bank in radians positive with the left edge higher. Each line has its own spacing.
    On a closed track the last node wraps to the first.
    """

    ds_m: np.ndarray
    curvature: np.ndarray
    grade: np.ndarray
    vertical_curvature: np.ndarray
    closed: bool = True
    bank: np.ndarray | None = None

    def __post_init__(self) -> None:
        arrays = [
            np.atleast_2d(np.asarray(a, float))
            for a in (self.curvature, self.grade, self.vertical_curvature)
        ]
        if self.bank is not None:
            arrays.append(np.atleast_2d(np.asarray(self.bank, float)))
        shape = np.broadcast_shapes(*(a.shape for a in arrays), (np.size(self.ds_m), 1))
        for name, a in zip(("curvature", "grade", "vertical_curvature", "bank"), arrays):
            object.__setattr__(self, name, a if a.shape == shape else np.broadcast_to(a, shape))
        object.__setattr__(self, "ds_m", np.broadcast_to(np.asarray(self.ds_m, float), (shape[0],)))

    @classmethod
    def from_track(cls, track: DrivenLine, *, bank: bool = True) -> "Profile":
        """The profile of ``track`` on its surveyed circuit; ``bank=False`` takes the road as
        flat."""
        curvature, grade, vertical, left = track.surface
        return cls(
            ds_m=np.array([track.ds_m]),
            curvature=curvature,
            grade=grade,
            vertical_curvature=vertical,
            bank=left if bank else None,
        )

    @classmethod
    def from_circuit(cls, here: circ.Here, *, ds_m: float = 2.0) -> "Profile":
        """Lines of :func:`.circuit.along` at equal steps of about ``ds_m``. They share a node count
        and each keeps its own length, including the interval from the last station to the first."""
        assert here.step is not None and here.vertical_curvature is not None
        step = np.atleast_2d(here.step)
        end = np.concatenate([np.zeros((len(step), 1)), np.cumsum(step, axis=1)], axis=1)
        lengths = end[:, -1]
        n = max(2, int(round(float(lengths.mean()) / ds_m)))
        ds = lengths / n
        curvature, grade, vertical, bank = (
            np.array(
                [
                    np.interp(np.arange(n) * d, e, np.append(row, row[0]))
                    for row, d, e in zip(np.atleast_2d(a), ds, end)
                ]
            )
            for a in (here.curvature, here.grade, here.vertical_curvature, here.bank)
        )
        return cls(ds, curvature, grade, vertical, bank=bank)

    @classmethod
    def flat(cls, curvature: np.ndarray, ds_m: float, *, closed: bool = True) -> "Profile":
        k = np.asarray(curvature, float)
        return cls(
            ds_m=np.atleast_1d(ds_m),
            curvature=k,
            grade=np.zeros_like(k),
            vertical_curvature=np.zeros_like(k),
            closed=closed,
        )

    @property
    def n(self) -> int:
        return int(self.curvature.shape[1])

    @property
    def length_m(self) -> np.ndarray:
        return self.ds_m * (self.n if self.closed else self.n - 1)

    @property
    def lean(self) -> np.ndarray:
        """The bank as the lean into the turn at each node (rad): the
        bank with the curvature's sign, zeros on a flat road."""
        if self.bank is None:
            return np.zeros_like(self.curvature)
        return np.asarray(self.bank * np.where(self.curvature >= 0.0, 1.0, -1.0))

    def mirrored(self) -> "Profile":
        return replace(
            self, curvature=-self.curvature, bank=None if self.bank is None else -self.bank
        )

    def rolled(self, shift: int) -> "Profile":
        """The same closed track with its first node ``shift`` nodes on."""
        return replace(
            self,
            curvature=np.roll(self.curvature, -shift, axis=1),
            grade=np.roll(self.grade, -shift, axis=1),
            vertical_curvature=np.roll(self.vertical_curvature, -shift, axis=1),
            bank=None if self.bank is None else np.roll(self.bank, -shift, axis=1),
        )

    def refined(self, factor: int) -> "Profile":
        """The same track on ``factor`` times as many nodes (linear between
        the nodes; a closed track wraps)."""
        n = self.n
        x = np.arange((n if self.closed else n - 1) * factor + (not self.closed)) / factor

        def _fine(a: np.ndarray) -> np.ndarray:
            return np.array(
                [
                    np.interp(
                        x,
                        np.arange(n + self.closed),
                        np.append(row, row[0]) if self.closed else row,
                    )
                    for row in a
                ]
            )

        return replace(
            self,
            ds_m=self.ds_m / factor,
            curvature=_fine(self.curvature),
            grade=_fine(self.grade),
            vertical_curvature=_fine(self.vertical_curvature),
            bank=None if self.bank is None else _fine(self.bank),
        )


@dataclass(frozen=True)
class SolverCar:
    """The car's numbers as the solver takes them."""

    mu_y: float
    mu_b: float
    p_specific: float  # W/kg
    c_drag: float  # 1/m
    wet_scale: float = 1.0
    wet_brake: float = 1.0
    k_corner_drag: float = 0.0
    curve_rpm: tuple[float, ...] = ()
    curve_p: tuple[float, ...] = ()
    gears: tuple[float, ...] = ()
    gear_numbers: tuple[int, ...] = ()
    shift_rpm: float = float("nan")
    power_scale: float = 1.0
    brake_ellipse: float = 0.0
    brake_use: float = 1.0
    onset_s: float = 0.0
    #: The most of ``mu_y`` and of ``mu_b`` a lap may use:
    #: 1 where a lap is answered for a car whose ``mu_y`` is its limit (a
    #: pace table, a held-out lap of the fitted car), no cap otherwise.
    use_cap: float = math.inf
    shift_s: tuple[float, ...] = ()
    drive_share: float = 1.0

    @property
    def geared(self) -> bool:
        """Whether the engine is a curve driven through gears."""
        return bool(self.curve_rpm) and bool(self.gears) and math.isfinite(self.shift_rpm)

    def gear_and_rpm(self, v: np.ndarray | float) -> tuple[np.ndarray, np.ndarray]:
        """``(index of the gear, rpm)`` at speed ``v``: the lowest gear
        whose rpm there is under the shift point, the top gear beyond it."""
        speed = np.atleast_1d(np.asarray(v, float))
        ratios = np.asarray(self.gears, float)
        rpm_all = speed[:, None] / ratios[None, :] * 1000.0
        ok = rpm_all <= self.shift_rpm
        gear = np.where(ok.any(axis=1), ok.argmax(axis=1), len(ratios) - 1)
        return gear, rpm_all[np.arange(len(speed)), gear]

    def power_at(self, v: np.ndarray | float) -> np.ndarray:
        """Power at the wheels per mass (W/kg) at speed ``v``, at full throttle in a straight line."""
        speed = np.atleast_1d(np.asarray(v, float))
        if not self.geared:
            return np.full(speed.shape, self.p_specific * self.power_scale)
        power = self.power_through_gears(speed)
        for v_shift, dv in self.shift_bands():
            band = (speed > v_shift) & (speed <= v_shift + dv)
            power[band] *= 1.0 - SHIFT_BAND_SHARE
        return np.asarray(power)

    def power_through_gears(self, v: np.ndarray | float) -> np.ndarray:
        """:meth:`power_at` before the time lost in the shifts is taken out."""
        speed = np.atleast_1d(np.asarray(v, float))
        if not self.geared:
            return np.full(speed.shape, self.p_specific * self.power_scale)
        _, rpm = self.gear_and_rpm(speed)
        return np.asarray(self._curve(rpm) * self.power_scale)

    def _curve(self, rpm: np.ndarray) -> np.ndarray:
        xs, ps = np.asarray(self.curve_rpm), np.asarray(self.curve_p)
        power = np.interp(rpm, xs, ps)
        low = rpm < xs[0]
        power[low] = ps[0] * rpm[low] / xs[0]
        return np.asarray(power)

    def shift_bands(self) -> list[tuple[float, float]]:
        """``(speed, width)`` of the band above each upshift in which the engine gives
        :data:`SHIFT_BAND_SHARE` less (m/s), one per gear but the top one; width 0 where the shift
        costs nothing.
        """
        if not self.geared or not self.shift_s:
            return []
        return [
            (v, float(_shift_width(v, pull, lost, reach, self.power_scale, self.c_drag)))
            for v, pull, lost, reach in self._shift_data()
        ]

    def _shift_data(self) -> list[tuple[float, float, float, float]]:
        out = []
        if self.geared:
            for k, lost in enumerate(self.shift_s[: len(self.gears) - 1]):
                v = self.shift_rpm * self.gears[k] / 1000.0
                rpm = np.array([v / self.gears[k + 1] * 1000.0])
                pull = (1.0 - SHIFT_BAND_SHARE) * float(self._curve(rpm)[0])
                reach = self.shift_rpm * self.gears[k + 1] / 1000.0 - v
                out.append((v, pull, lost, reach))
        return out

    @classmethod
    def from_model(
        cls,
        model: CarModel,
        *,
        corner_drag: bool | None = None,
        engine: str | None = None,
        shift_rpm: float | None = None,
        gears: Sequence[float] | None = None,
        cf: float = 1.0,
        rho: float | None = None,
        through_gears: bool | None = None,
        shift_loss: bool | None = None,
        brake_shape: bool | None = None,
        onset_s: float | None = None,
        brake_onset: bool | None = None,
        brake_use: bool = True,
        driven_axle: bool | None = None,
        wet_brake: bool | None = None,
        use_cap: bool = False,
    ) -> "SolverCar":
        """The solver's car from a model."""
        on = CORNER_DRAG_DEFAULT if corner_drag is None else corner_drag
        wet = model.wet.get("grip_scale")
        k = model.power.get("k_corner_drag") if on else 0.0
        engines = model.power.get("engines") or {}
        spec = engines.get(engine or model.power.get("default_engine") or "") or {}
        p_spec = spec.get("p_specific") or model.power.get("p_specific")
        if p_spec is None:
            raise ValueError(f"{model.car}: no power for powertrain {engine!r}")
        curve, own_gears = spec.get("curve") or [], spec.get("gears") or {}
        shift = shift_rpm if shift_rpm is not None and math.isfinite(shift_rpm) else None
        if shift is None:
            shift = spec.get("shift_rpm")
        if gears:  # the day's own set, lowest first
            ratios = sorted(float(k) for k in gears)
            numbers = list(range(1, len(ratios) + 1))
        else:
            numbers = sorted(int(g) for g in own_gears)
            ratios = [float(own_gears[str(g)]) for g in numbers]
        if through_gears is None:
            through_gears = INFERRED_GEARS_DRIVE or not spec.get("gears_inferred")
        geared = bool(curve) and bool(ratios) and shift is not None and through_gears
        lost: tuple[float, ...] = ()
        if geared and (SHIFT_LOSS_DEFAULT if shift_loss is None else shift_loss):
            lost = _shift_times_for(spec.get("shift_s") or {}, own_gears, numbers, ratios, gears)
        driver = model.driver if brake_use else {}
        use, held = driver.get("brake_use"), driver.get("brake_use_ellipse")
        ellipse = held if use is not None and held is not None else model.grip.get("brake_ellipse")
        c_drag = float(model.power["c_drag"])
        if rho is not None and math.isfinite(rho) and model.power.get("rho_ref"):
            c_drag *= rho / float(model.power["rho_ref"])
        return cls(
            mu_y=float(model.grip["mu_y"]),
            mu_b=float(model.grip["mu_b"]),
            p_specific=float(p_spec),
            c_drag=c_drag,
            wet_scale=float(wet) if wet is not None else 1.0,
            wet_brake=(
                float(model.wet.get("brake_term") or 1.0)
                if (WET_BRAKE_DEFAULT if wet_brake is None else wet_brake)
                else 1.0
            ),
            use_cap=1.0 if use_cap and _at_limit(model) else math.inf,
            k_corner_drag=float(k) if k is not None else 0.0,
            curve_rpm=tuple(float(r) + CURVE_BIN_RPM / 2.0 for r, _ in curve) if geared else (),
            curve_p=tuple(float(p) for _, p in curve) if geared else (),
            gears=tuple(ratios) if geared else (),
            gear_numbers=tuple(numbers) if geared else (),
            shift_rpm=float(shift) if geared and shift is not None else float("nan"),
            power_scale=1.0 / cf if cf and math.isfinite(cf) else 1.0,
            shift_s=lost,
            brake_ellipse=(
                float(ellipse or 0.0)
                if (BRAKE_SHAPE_DEFAULT if brake_shape is None else brake_shape)
                else 0.0
            ),
            brake_use=float(use) if use is not None else 1.0,
            drive_share=(
                float(model.grip.get("drive_share") or 1.0)
                if (DRIVEN_AXLE_DEFAULT if driven_axle is None else driven_axle)
                else 1.0
            ),
            onset_s=(
                float(
                    onset_s
                    if onset_s is not None and math.isfinite(onset_s)
                    else model.grip.get("onset_s") or 0.0
                )
                if (BRAKE_ONSET_DEFAULT if brake_onset is None else brake_onset)
                else 0.0
            ),
        )


def _shift_width(v, pull, lost, reach, scale, drag):
    room = pull * scale / v - drag * v * v
    width = np.where((lost > 0.0) & (room > 0.0), lost * room / SHIFT_BAND_SHARE, 0.0)
    return np.minimum(width, reach)


def _at_limit(model: CarModel) -> bool:
    limit = model.grip.get("mu_y_limit")
    if not limit:
        return False
    return math.isclose(float(limit), float(model.grip["mu_y"]), rel_tol=1e-9)


def _shift_times_for(
    shift_s: dict,
    own_gears: dict,
    numbers: Sequence[int],
    ratios: Sequence[float],
    day_gears: Sequence[float] | None,
) -> tuple[float, ...]:
    if not shift_s:
        return ()
    known = {int(g): float(v) for g, v in shift_s.items()}
    typical = float(np.median(list(known.values())))
    own = sorted((float(r), int(g)) for g, r in own_gears.items())
    if not day_gears:
        got = [known.get(int(n), typical) for n in numbers]
    elif len(own) == len(ratios):
        got = [known.get(g, typical) for _, g in own]
    else:
        got = []
        for ratio in ratios:
            near = min(own, key=lambda rg: abs(rg[0] / ratio - 1.0)) if own else None
            hit = near is not None and abs(near[0] / ratio - 1.0) < 0.03
            got.append(known.get(near[1], typical) if hit and near is not None else typical)
    return tuple(got[:-1]) + (0.0,) if got else ()


@dataclass(frozen=True)
class Cars:
    """Lap-axis arrays of car numbers, with indices into the distinct engines."""

    mu_y: np.ndarray
    mu_b: np.ndarray
    p_specific: np.ndarray
    c_drag: np.ndarray
    wet_scale: np.ndarray
    wet_brake: np.ndarray
    k_corner_drag: np.ndarray
    power_scale: np.ndarray
    brake_ellipse: np.ndarray
    brake_use: np.ndarray
    onset_s: np.ndarray
    use_cap: np.ndarray
    drive_share: np.ndarray
    which: np.ndarray
    engines: tuple[SolverCar, ...]

    @classmethod
    def of(cls, cars: Sequence[SolverCar]) -> "Cars":
        index: dict[tuple, int] = {}
        engines: list[SolverCar] = []
        which = []
        for car in cars:
            key = (
                (car.curve_rpm, car.curve_p, car.gears, car.shift_rpm, car.shift_s)
                if car.geared
                else ()
            )
            if key not in index:
                index[key] = len(engines)
                engines.append(replace(car, power_scale=1.0))
            which.append(index[key])

        def array(name: str) -> np.ndarray:
            return np.array([getattr(car, name) for car in cars], dtype=float)

        return cls(
            array("mu_y"), array("mu_b"), array("p_specific"), array("c_drag"),
            array("wet_scale"), array("wet_brake"), array("k_corner_drag"), array("power_scale"),
            array("brake_ellipse"), array("brake_use"), array("onset_s"), array("use_cap"),
            array("drive_share"), np.array(which, dtype=np.int64), tuple(engines),
        )  # fmt: skip


def _road(profile: Profile) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, np.ndarray]:
    kap = np.abs(profile.curvature)
    grd = np.ascontiguousarray(profile.grade, dtype=float)
    lean = profile.lean
    fixed, per_v2 = circ.load_terms(kap, grd, profile.vertical_curvature, lean)
    return kap * np.cos(lean), grd, per_v2, fixed, G_MS2 * np.sin(lean)


def corner_speed_limit(profile: Profile, mu: np.ndarray | float) -> np.ndarray:
    kap, _, kv, cos, gsb = _road(profile)
    mu = np.atleast_1d(mu)[:, None]
    den = kap - mu * kv
    v2 = np.where(den > 1e-9, (mu * G_MS2 * cos + gsb) / np.maximum(den, 1e-9), V_MAX_MS**2)
    return np.minimum(np.sqrt(np.maximum(v2, V_FLOOR_MS**2)), V_MAX_MS)


def knob_end(car: SolverCar) -> float:
    """The knob at which a capped car brakes at its own level."""
    return car.use_cap / car.brake_use if car.brake_use > 0.0 else car.use_cap


def _power_tables(cars: Cars, values: dict[str, np.ndarray]) -> tuple[np.ndarray, np.ndarray]:
    """Build the tables from distinct powertrain, level, scale and drag combinations."""
    which = values["which"]
    keys, inverse = np.unique(
        np.column_stack([which, values["p_specific"], values["power_scale"], values["c_drag"]]),
        axis=0,
        return_inverse=True,
    )
    grid = np.arange(0.0, V_MAX_MS + 10.0, POWER_TABLE_DV)
    tables = np.empty((len(keys), len(grid)))
    half = POWER_TABLE_DV / 2.0
    for i, engine in enumerate(cars.engines):
        take = keys[:, 0] == i
        level, scale, drag = keys[take, 1:].T[:, :, None]
        table = (engine.power_through_gears(grid) if engine.geared else level) * scale
        table = np.broadcast_to(table, (int(take.sum()), len(grid))).copy()
        for v_shift, pull, lost, reach in engine._shift_data():
            width = _shift_width(v_shift, pull, lost, reach, scale, drag)
            inside = np.minimum(grid + half, v_shift + width) - np.maximum(grid - half, v_shift)
            table *= 1.0 - SHIFT_BAND_SHARE * np.clip(inside / POWER_TABLE_DV, 0.0, 1.0)
        tables[take] = table
    return tables, inverse.reshape(-1)


@dataclass
class Steps:
    """Time, speed and acceleration of each step, with the lap axis first."""

    s_m: np.ndarray
    t_s: np.ndarray
    dt_s: np.ndarray
    v_ms: np.ndarray
    lat_g: np.ndarray
    long_kin_g: np.ndarray
    long_sf_g: np.ndarray
    long_tyre_g: np.ndarray
    lat_tyre_g: np.ndarray
    v_node_ms: np.ndarray

    @property
    def lap_time_s(self) -> np.ndarray:
        return self.dt_s.sum(axis=-1)

    def row(self, i: int) -> "Steps":
        """One lap's step arrays for a consumer of individual laps."""
        return Steps(*(getattr(self, f.name)[i] for f in fields(self)))

    @classmethod
    def from_nodes(cls, profile: Profile, cars: Cars, v_node_ms: np.ndarray) -> "Steps":
        v = np.asarray(v_node_ms, float)
        n = profile.n
        first = np.arange(n if profile.closed else n - 1)
        nxt = (first + 1) % n
        ds = profile.ds_m[:, None]
        v_i, v_j = v[:, first], v[:, nxt]
        v_mid = 0.5 * (v_i + v_j)
        dt = np.ascontiguousarray(ds / v_mid)  # preserve the contiguous rowwise sum
        kin = (v_j * v_j - v_i * v_i) / (2.0 * ds * G_MS2)
        grade = 0.5 * (profile.grade[:, first] + profile.grade[:, nxt])
        lat = (
            0.5
            * (v_i * v_i * profile.curvature[:, first] + v_j * v_j * profile.curvature[:, nxt])
            / G_MS2
        )
        lat_tyre = lat
        if profile.bank is not None:
            held = circ.tire_lateral_g(v * v * profile.curvature / G_MS2, profile.bank)
            lat_tyre = 0.5 * (held[:, first] + held[:, nxt])
        drag = np.asarray(cars.c_drag)[:, None] * 0.5 * (v_i * v_i + v_j * v_j) / G_MS2
        return cls(
            np.broadcast_to(first * ds, dt.shape),
            np.concatenate([np.zeros((len(v), 1)), np.cumsum(dt, axis=1)[:, :-1]], axis=1),
            dt,
            v_mid,
            lat,
            kin,
            circ.tire_long_g(kin, grade),
            circ.tire_long_g(kin, grade) + drag,
            lat_tyre,
            v,
        )


@dataclass
class Laps:
    """One row per lap: its use, success, lap time and optional node speeds."""

    profile: Profile
    cars: Cars
    use: np.ndarray
    ok: np.ndarray
    lap_time_s: np.ndarray
    v_node_ms: np.ndarray

    @property
    def status(self) -> list[str]:
        return ["ok" if good else "no_root" for good in self.ok]

    def steps(self) -> Steps:
        if len(self.use) != len(self.v_node_ms):
            raise ValueError("steps need node speeds")
        return Steps.from_nodes(self.profile, self.cars, self.v_node_ms)


def _surface(profile: Profile) -> tuple[np.ndarray, ...]:
    """Keep shared lines compact until the kernel computes their road terms."""
    arrays = (
        profile.curvature,
        profile.grade,
        profile.vertical_curvature,
        profile.bank if profile.bank is not None else np.empty((0, profile.n)),
    )
    return tuple(
        np.ascontiguousarray(a[:1] if a.strides[0] == 0 else a) if len(a) else a for a in arrays
    )


def _batch(
    profile, cars, value, wet, v_start, v_end, guess
) -> tuple[np.ndarray, np.ndarray, tuple]:
    values = {f.name: np.atleast_1d(getattr(cars, f.name)) for f in fields(cars)[:-1]}
    value, wet, start, end, guess = (
        np.atleast_1d(x)
        for x in (
            value,
            wet,
            v_start if v_start is not None else np.nan,
            v_end if v_end is not None else np.nan,
            guess,
        )
    )
    shape = np.broadcast_shapes(
        profile.ds_m.shape,
        *(a.shape for a in values.values()),
        value.shape,
        wet.shape,
        start.shape,
        end.shape,
        guess.shape,
    )
    if len(shape) != 1:
        raise ValueError("each input must have one lap axis")
    value, wet, start, end, guess = (
        np.broadcast_to(a, shape) for a in (value, wet, start, end, guess)
    )
    values = {k: np.broadcast_to(a, shape) for k, a in values.items()}
    ptabs, which = _power_tables(cars, values)
    line = np.broadcast_to(np.arange(len(profile.ds_m)), shape)
    w = np.where(wet, values["wet_scale"], 1.0)
    wet_brake = np.where(wet, values["wet_brake"], 1.0)
    params = np.column_stack(
        [
            profile.ds_m[line],
            start,
            end,
            values["mu_y"],
            values["mu_b"] * values["brake_use"] * wet_brake,
            w,
            values["c_drag"],
            values["k_corner_drag"],
            values["brake_ellipse"],
            values["onset_s"],
            values["use_cap"],
            values["brake_use"],
            values["mu_b"] * wet_brake,
            values["drive_share"],
        ]
    )
    cst = np.array([
        1.0 / POWER_TABLE_DV, G_MS2, V_MAX_MS, V_FLOOR_MS, STEP_TOL_MS, CLOSE_TOL_MS,
        FIXED_POINT_ROUNDS, CLOSE_MAX_ROUNDS, *U_RANGE, U_TOL,
    ])  # fmt: skip
    return (
        np.ascontiguousarray(value, dtype=float),
        np.ascontiguousarray(guess, dtype=float),
        (_surface(profile), ptabs, line, which, params, cst, profile.closed),
    )


def drive_laps(
    profile: Profile,
    cars: Cars,
    use: Sequence[float] | np.ndarray | float,
    *,
    wet: bool | np.ndarray = False,
    v_start: float | np.ndarray | None = None,
    v_end: float | np.ndarray | None = None,
    nodes: bool = True,
) -> Laps:
    """Drive each lap at its requested use. Lap axes of length one are shared."""
    use, _, lanes = _batch(profile, cars, use, wet, v_start, v_end, 1.0)
    with _kernel.thread_limit(
        len(use) * profile.n // (10 * PARALLEL_MIN_NODES) if PARALLEL_MIN_NODES else len(use)
    ):
        t, v = _kernel.drive_lanes(use, nodes, *lanes)
    return Laps(profile, cars, use, np.isfinite(t), t, v)


def solve_laps(
    profile: Profile,
    cars: Cars,
    lap_time_s: Sequence[float] | np.ndarray | float,
    *,
    guess: Sequence[float] | np.ndarray | float = 1.0,
    wet: bool | np.ndarray = False,
    nodes: bool = True,
    v_start: float | np.ndarray | None = None,
    v_end: float | np.ndarray | None = None,
) -> Laps:
    """Find the use for each requested lap time, leaving speeds out with nodes=False."""
    target, guess, lanes = _batch(profile, cars, lap_time_s, wet, v_start, v_end, guess)
    _, _, line, which, params, _, _ = lanes
    bits = np.column_stack(
        [
            guess.view(np.uint64),
            line.astype(np.uint64),
            which.astype(np.uint64),
            params.view(np.uint64),
        ]
    )
    _, first, group = np.unique(bits, axis=0, return_index=True, return_inverse=True)
    with _kernel.thread_limit(
        len(target) * profile.n // PARALLEL_MIN_NODES if PARALLEL_MIN_NODES else len(target)
    ):
        use, ok, v = _kernel.solve_lanes(target, guess, group.reshape(-1), first, nodes, *lanes)
    return Laps(profile, cars, use, ok, np.where(ok, target, np.nan), v)


__all__ = [
    "Cars",
    "Laps",
    "Profile",
    "SolverCar",
    "Steps",
    "corner_speed_limit",
    "drive_laps",
    "knob_end",
    "solve_laps",
]
