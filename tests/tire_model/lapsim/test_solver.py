from __future__ import annotations

import json
import math
from dataclasses import replace
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import _kernel
from motorsports_data_notebook.tire_model.lapsim import circuit as circ
from motorsports_data_notebook.tire_model.lapsim import solver as sv
from motorsports_data_notebook.tire_model.lapsim.car import CarModel

G = 9.80665
CAR = sv.SolverCar(mu_y=1.2, mu_b=1.0, p_specific=100.0, c_drag=3.36e-4)
P_OVER_C = CAR.p_specific / CAR.c_drag
COASTING = replace(CAR, p_specific=0.0, c_drag=0.0)  # only brakes and slopes change its speed

# Tests of root finding solve on a coarser grid, which keeps several nodes on
# each curvature ramp. Physical accuracy and resolution tests keep their finer grids.
SOLVE_TEST_DS_M = 5.0
CAP_SOLVE_TEST_DS_M = 8.0


def _drive(prof, car, use, **kw):
    return sv.drive_laps(
        prof, sv.Cars.of([car] if isinstance(car, sv.SolverCar) else car), use, **kw
    )


def _solve_many(prof, car, target, **kw):
    return sv.solve_laps(
        prof, sv.Cars.of([car] if isinstance(car, sv.SolverCar) else car), target, **kw
    )


def _lap(prof, car, use=1.0, **kw):
    return _drive(prof, car, [use], **kw).steps().row(0)


def _time(prof, car, use, **kw):
    return _drive(prof, car, [use], nodes=False, **kw).lap_time_s[0]


def _solve(prof, car, target, guess=1.0, **kw):
    lap = _solve_many(prof, car, [target], guess=guess, nodes=False, **kw)
    return lap.use[0], lap.status[0]


def _table(car):
    cars = sv.Cars.of([car])
    _, _, (_, tables, *_) = sv._batch(_short(), cars, [1.0], False, None, None, 1.0)
    return tables[0]


def _combined_use(sim, profile, car, u=1.0):
    """Check the solver's returned speeds against the physical tire envelope."""
    n = profile.n
    first = np.arange(n if profile.closed else n - 1)
    nxt = (first + 1) % n
    surface = (
        np.abs(profile.curvature[0]),
        profile.grade[0],
        profile.vertical_curvature[0],
        profile.lean[0],
    )
    fixed, per_v2 = circ.load_terms(*(0.5 * (a[first] + a[nxt]) for a in surface))
    load = fixed + sim.v_ms**2 * per_v2 / G
    lat = np.abs(sim.lat_tyre_g)
    a_y = car.mu_y * min(u, car.use_cap) * load
    a_b = car.mu_b * min(car.brake_use * u, car.use_cap) * load
    tyre = sim.long_tyre_g
    used = np.minimum(lat / a_y, 1.0)
    left = (1 - car.brake_ellipse) * (1 - used) + car.brake_ellipse * np.sqrt(1 - used**2)
    with np.errstate(divide="ignore", invalid="ignore"):
        braking = np.where(left > 0.0, -tyre / (a_b * left), lat / a_y)
    if car.brake_ellipse == 0.0:
        braking = -tyre / a_b + lat / a_y
    return np.where(tyre < 0.0, braking, np.sqrt((tyre / car.drive_share) ** 2 + lat**2) / a_y)


def _straight(length_m, ds=2.0, grade=0.0):
    n = int(round(length_m / ds)) + 1
    return sv.Profile(ds, np.zeros(n), np.full(n, grade), np.zeros(n), closed=False)


def _oval(ds=2.0, straight=400.0, radius=60.0, ramp=40.0):
    arc = math.pi * radius - ramp  # the ramps turn as much as ramp/2 of full curvature each
    piece = np.concatenate(
        [
            np.zeros(int(straight / ds)),
            np.linspace(0.0, 1.0, int(ramp / ds), endpoint=False),
            np.ones(int(round(arc / ds))),
            np.linspace(1.0, 0.0, int(ramp / ds), endpoint=False),
        ]
    )
    return sv.Profile.flat(np.concatenate([piece, piece]) / radius, ds)


class TestClosedForms:
    def test_constant_radius(self):
        car = replace(CAR, c_drag=0.0)
        sim = _lap(sv.Profile.flat(np.full(200, 1 / 50.0), 2.0), car)
        assert sim.v_node_ms == pytest.approx(math.sqrt(1.2 * G * 50.0), abs=1e-9)
        assert sim.lat_g == pytest.approx(1.2, abs=1e-9)
        assert sim.long_kin_g == pytest.approx(0.0, abs=1e-12)

    def test_constant_radius_with_drag_holds_just_under_the_limit(self):
        # what is left of the grip has to carry the drag
        sim = _lap(sv.Profile.flat(np.full(2000, 1 / 50.0), 2.0), CAR)
        v = float(sim.v_node_ms[1000])
        assert v < math.sqrt(1.2 * G * 50.0)
        room = math.sqrt((1.2 * G) ** 2 - (v * v / 50.0) ** 2)
        assert room == pytest.approx(CAR.c_drag * v * v, abs=1e-3)

    def test_power_and_drag_on_a_straight(self):
        prof = _straight(1000.0)
        sim = _lap(prof, CAR, v_start=20.0)
        s = np.arange(prof.n) * prof.ds_m
        want = np.cbrt(P_OVER_C + (20.0**3 - P_OVER_C) * np.exp(-3.0 * CAR.c_drag * s))
        assert np.abs(sim.v_node_ms - want).max() < 0.01

    def test_braking_with_drag(self):
        prof = _straight(600.0)
        sim = _lap(prof, CAR, v_start=55.0, v_end=20.0)
        s = np.arange(prof.n) * prof.ds_m
        k = CAR.mu_b * G / CAR.c_drag
        back = np.sqrt((20.0**2 + k) * np.exp(2.0 * CAR.c_drag * (600.0 - s)) - k)
        on = np.cbrt(P_OVER_C + (55.0**3 - P_OVER_C) * np.exp(-3.0 * CAR.c_drag * s))
        want = np.minimum(on, back)
        cross = int(np.argmin(np.abs(on - back)))
        away = np.abs(np.arange(prof.n) - cross) > 1
        assert np.abs(sim.v_node_ms - want)[away].max() < 0.01
        s_cross = np.interp(
            0.0, (back - on)[cross + 1 : cross - 2 : -1], s[cross + 1 : cross - 2 : -1]
        )
        leaves = s[np.flatnonzero(sim.long_kin_g < 0.0)[0]]
        assert abs(leaves - s_cross) < prof.ds_m

    def test_terminal_speed_on_a_grade(self):
        grade = 0.05
        lo, hi = 20.0, 80.0
        for _ in range(60):
            mid = 0.5 * (lo + hi)
            if CAR.p_specific / mid - CAR.c_drag * mid * mid - G * grade > 0:
                lo = mid
            else:
                hi = mid
        sim = _lap(_straight(8000.0, grade=grade), CAR, v_start=lo - 3.0)
        assert sim.v_node_ms[-1] == pytest.approx(lo, rel=1e-4)

    def test_a_crest_takes_grip_away(self):
        n = 200
        prof = sv.Profile(2.0, np.full(n, 1 / 50.0), np.zeros(n), np.full(n, -0.002))
        lim = sv.corner_speed_limit(prof, 1.2)
        assert lim == pytest.approx(math.sqrt(1.2 * G / (1 / 50.0 + 1.2 * 0.002)))
        flat = sv.corner_speed_limit(sv.Profile.flat(np.full(n, 1 / 50.0), 2.0), 1.2)
        assert (lim < flat).all()

    def test_a_downhill_helix_is_held_at_the_root_of_the_combined_rule(self):
        n, curvature, grade = 400, 1 / 50.0, -0.08
        prof = sv.Profile(2.0, np.full(n, curvature), np.full(n, grade), np.zeros(n))
        load = G / math.sqrt(1.0 + grade**2)

        def net(v, shape):  # what is left to speed the car up, braked at the limit
            used = v * v * curvature / (CAR.mu_y * load)
            left = (1.0 - shape) * (1.0 - used) + shape * math.sqrt(1.0 - used * used)
            return -CAR.mu_b * load * left - CAR.c_drag * v * v - G * grade

        for shape in (0.0, 0.6):
            lo, hi = 1.0, math.sqrt(CAR.mu_y * load / curvature)
            for _ in range(80):
                mid = 0.5 * (lo + hi)
                lo, hi = (mid, hi) if net(mid, shape) < 0.0 else (lo, mid)
            assert lo < math.sqrt(CAR.mu_y * load / curvature) - 0.02  # under the cornering limit
            sim = _lap(prof, replace(CAR, brake_ellipse=shape), 1.0)
            assert sim.v_node_ms == pytest.approx(lo, rel=1e-4)

    def test_the_engines_work_is_the_tyres_work_at_full_throttle(self):
        sim = _lap(_straight(1000.0), CAR, v_start=20.0)
        tyres = float(np.sum(sim.long_tyre_g * G * sim.v_ms * sim.dt_s))
        engine = CAR.p_specific * float(sim.dt_s.sum())
        assert tyres == pytest.approx(engine, rel=1e-4)
        gained = 0.5 * (sim.v_node_ms[-1] ** 2 - sim.v_node_ms[0] ** 2)
        drag = float(np.sum(CAR.c_drag * sim.v_ms**3 * sim.dt_s))
        assert gained + drag == pytest.approx(engine, rel=1e-4)

    def test_a_full_stop_on_the_brakes(self):
        # 1 g stops the car in v0²/2g: here the last 50 m of 100
        v0 = math.sqrt(2.0 * G * 50.0)
        sim = _lap(_straight(100.0), COASTING, v_start=v0, v_end=0.0)
        want = np.minimum(v0, np.sqrt(2.0 * G * np.arange(100.0, -1.0, -2.0)))
        assert sim.v_node_ms == pytest.approx(want, abs=1e-9)
        assert sim.lap_time_s == pytest.approx(50.0 / v0 + v0 / G)

    def test_a_start_too_fast_to_brake_from_is_lowered(self):
        sim = _lap(_straight(50.0), COASTING, v_start=50.0, v_end=10.0)
        assert sim.v_node_ms[0] == pytest.approx(math.sqrt(10.0**2 + 2.0 * G * 50.0), abs=1e-9)
        assert sim.v_node_ms[-1] == 10.0 and sim.long_kin_g == pytest.approx(-1.0)

    def test_the_work_against_a_slope_is_the_height_climbed(self):
        # 200 m up a 5 % grade is 10 m of height
        sim = _lap(_straight(200.0, grade=0.05), COASTING, v_start=30.0)
        assert sim.v_node_ms[-1] == pytest.approx(math.sqrt(30.0**2 - 2.0 * G * 10.0), abs=1e-9)

    def test_a_crest_that_takes_all_the_load_leaves_no_force(self):
        # a crest of 100 m radius carries no load at sqrt(g·100): no braking and no drive on it
        prof = _straight(300.0)
        prof.vertical_curvature[0, 80:111] = -1.0 / 100.0
        sim = _lap(prof, replace(CAR, c_drag=0.0), v_start=40.0)
        assert sim.v_node_ms[80:111] == pytest.approx(math.sqrt(G * 100.0), abs=1e-9)
        # one end of the step onto it brakes, and one end of the step off it drives
        assert sim.v_node_ms[79] == pytest.approx(math.sqrt(G * 100.0 + G * 2.0), abs=1e-9)
        v_off = sim.v_node_ms[111]
        assert v_off**2 == pytest.approx(G * 100.0 + 2.0 * 100.0 / v_off, abs=1e-5)

    def test_a_straight_has_no_cornering_limit(self):
        assert sv.corner_speed_limit(sv.Profile.flat(np.zeros(5), 2.0), 1.2) == pytest.approx(
            sv.V_MAX_MS
        )


REF_RADIUS = 160.0 / math.pi
#: On a flat road g enters only with the grip: the reference's g against
#: the solver's is a factor on μ.
REF_G = 9.81 / G
REF_CAR = sv.SolverCar(mu_y=1.2 * REF_G, mu_b=1.0 * REF_G, p_specific=100.0, c_drag=3.36e-4)
#: "Ellipse both sides": braking and drive each within the ellipse with
#: μ_x along the car: the braking limit's shape at the ellipse, and the
#: drive at μ_x / μ_y of what the cornering leaves of the grip.
REF_ELLIPSE = replace(REF_CAR, brake_ellipse=1.0, drive_share=1.0 / 1.2)
#: "Diamond on braking only": the drive held by the engine alone.
REF_POWER_ONLY = replace(REF_CAR, drive_share=1.0e6)


def _reference_oval(ds, ramp):
    return _oval(ds, straight=400.0, radius=REF_RADIUS, ramp=ramp)


class TestReferenceOvals:

    def test_the_ovals_are_the_reviews(self):
        assert _reference_oval(2.0, 0.0).length_m == pytest.approx(1120.0)
        clothoid = _reference_oval(2.0, 40.0)
        assert clothoid.length_m == pytest.approx(1200.0)
        assert np.sum(clothoid.curvature) * 2.0 == pytest.approx(2.0 * math.pi)  # it closes

    def test_ellipse_both_sides_on_the_clothoid_oval(self):
        assert _time(_reference_oval(2.0, 40.0), REF_ELLIPSE, 1.0) == pytest.approx(
            35.7254, rel=4e-4
        )
        assert _time(_reference_oval(0.25, 40.0), REF_ELLIPSE, 1.0) == pytest.approx(
            35.7254, rel=5e-5
        )

    def test_ellipse_on_the_stepped_oval(self):
        assert _time(_reference_oval(2.0, 0.0), REF_ELLIPSE, 1.0) == pytest.approx(
            35.1056, rel=1e-4
        )
        assert _time(_reference_oval(0.25, 0.0), REF_ELLIPSE, 1.0) == pytest.approx(
            35.1056, rel=5e-5
        )

    def test_the_error_falls_with_the_step(self):
        off = [
            abs(_time(_reference_oval(ds, 40.0), REF_ELLIPSE, 1.0) / 35.7254 - 1.0)
            for ds in (2.0, 1.0, 0.5)
        ]
        assert off[1] < 0.5 * off[0] and off[2] < 0.5 * off[1]

    def test_braking_on_the_diamond_with_the_drive_by_power_alone(self):
        assert _time(_reference_oval(0.25, 40.0), REF_POWER_ONLY, 1.0) == pytest.approx(
            36.0337, rel=2e-4
        )
        prof = _reference_oval(0.25, 0.0)
        sim = _lap(prof, REF_POWER_ONLY, 1.0)
        assert sim.lap_time_s == pytest.approx(35.1036, rel=2e-4)
        # the straight after the arc, by the closed form with drag: speed 100, 200 and
        # 300 m on, the peak and where the braking begins
        v = sim.v_node_ms[: int(400.0 / 0.25)]
        at = [float(v[int(s / 0.25)]) for s in (100.0, 200.0, 300.0)]
        assert at == pytest.approx([34.7066, 40.4806, 44.5657], abs=0.03)
        assert float(v.max()) == pytest.approx(45.528, abs=0.01)
        assert 0.25 * int(np.argmax(v)) == pytest.approx(328.184, abs=0.5)

    def test_the_rule_as_written_holds_the_drive_within_the_grip(self):
        assert _time(_reference_oval(2.0, 0.0), REF_CAR, 1.0) == pytest.approx(35.1036, rel=1e-4)
        written = _time(_reference_oval(0.25, 40.0), REF_CAR, 1.0)
        assert 36.0337 * 1.0005 < written < 36.5213  # under "diamond both sides"
        assert written == pytest.approx(36.0787, abs=0.002)  # the solver's own figure


class TestClosedLap:
    def test_distance_time_and_the_closed_lap_identity(self):
        prof = _oval()
        sim = _lap(prof, CAR)
        assert float(np.sum(sim.v_ms * sim.dt_s)) == pytest.approx(prof.length_m, rel=1e-12)
        assert sim.t_s[-1] + sim.dt_s[-1] == pytest.approx(sim.lap_time_s)
        work = float(np.sum(sim.v_ms * sim.long_kin_g * sim.dt_s))
        assert abs(work) < 1e-9 * prof.length_m
        gain = float(np.sum(np.maximum(sim.long_kin_g, 0) * sim.v_ms * sim.dt_s))
        loss = float(np.sum(np.maximum(-sim.long_kin_g, 0) * sim.v_ms * sim.dt_s))
        assert gain / loss == pytest.approx(1.0, abs=1e-6)

    def test_it_brakes_accelerates_and_corners(self):
        sim = _lap(_oval(), CAR)
        assert sim.long_kin_g.min() < -0.9 and sim.long_kin_g.max() > 0.2
        assert sim.lat_g.max() == pytest.approx(1.2, abs=0.01) and sim.lat_g.min() >= 0.0
        assert 30.0 < sim.lap_time_s < 45.0

    def test_no_step_outside_the_envelope(self):
        prof = _oval()
        sim = _lap(prof, CAR)
        assert _combined_use(sim, prof, CAR).max() <= 1.005

    def test_the_start_node_does_not_matter(self):
        prof = _oval()
        base = _lap(prof, CAR)
        moved = _lap(prof.rolled(137), CAR)
        assert moved.lap_time_s == pytest.approx(base.lap_time_s, rel=1e-9)
        assert np.roll(moved.v_node_ms, 137) == pytest.approx(base.v_node_ms, abs=1e-6)

    def test_the_mirrored_track_mirrors_the_lateral(self):
        prof = _oval()
        right, left = _lap(prof, CAR), _lap(prof.mirrored(), CAR)
        assert left.lap_time_s == pytest.approx(right.lap_time_s, rel=1e-12)
        assert left.lat_g == pytest.approx(-right.lat_g)

    def test_halving_the_step(self):
        prof = _oval()
        coarse = _lap(prof, CAR).lap_time_s
        fine = _lap(prof.refined(2), CAR).lap_time_s
        assert fine == pytest.approx(coarse, rel=5e-4)

    def test_grade_and_the_three_longitudinal_series(self):
        prof = _oval()
        n = prof.n
        hill = replace(prof, grade=0.03 * np.sin(2 * math.pi * np.arange(n) / n))
        sim = _lap(hill, CAR)
        grade = 0.5 * (hill.grade + np.roll(hill.grade, -1))
        assert sim.long_sf_g - sim.long_kin_g == pytest.approx(grade[0])
        assert (sim.long_tyre_g > sim.long_sf_g).all()
        assert sim.lap_time_s != pytest.approx(_lap(prof, CAR).lap_time_s, rel=1e-4)


class TestKnob:
    def test_lap_time_falls_as_u_rises(self):
        prof = _oval()
        times = [_time(prof, CAR, u) for u in np.arange(0.5, 1.5001, 0.05)]
        assert (np.diff(times) < 0).all()

    def test_the_knob_scales_grip_and_leaves_the_engine(self):
        prof = _oval()
        slow = _lap(prof, CAR, 0.8)
        assert slow.lat_g.max() == pytest.approx(0.96, abs=0.01)
        assert slow.long_kin_g.min() > -0.9  # braking falls with it
        full = _lap(prof, CAR, 1.0)
        i = int(np.argmax(full.v_ms))
        assert slow.long_kin_g[i - 20] * slow.v_ms[i - 20] == pytest.approx(
            full.long_kin_g[i - 20] * full.v_ms[i - 20], rel=0.05
        )

    def test_wet_is_the_same_knob(self):
        prof = _oval()
        car = replace(CAR, wet_scale=0.8)
        assert _time(prof, car, 1.0, wet=True) == pytest.approx(_time(prof, CAR, 0.8))
        assert _time(prof, car, 1.0) == pytest.approx(_time(prof, CAR, 1.0))

    def test_solve_u_round_trip(self):
        prof = _oval()
        u, status = _solve(prof, CAR, _time(prof, CAR, 0.9))
        assert status == "ok" and u == pytest.approx(0.9, abs=1e-6)

    def test_a_lap_time_the_car_cannot_do(self):
        prof = _oval()
        u, status = _solve(prof, CAR, _time(prof, CAR, 1.0) / 3.0)
        assert status == "no_root" and math.isnan(u)

    def test_cornering_drag_is_a_variant(self):
        prof = _oval()
        assert _time(prof, replace(CAR, k_corner_drag=0.05), 1.0) > _time(prof, CAR, 1.0)


class TestInputs:
    def test_car_from_a_model(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "n_brake": 1.0},
            power={"p_specific": 70.0, "c_drag": 2.4e-4, "k_corner_drag": 0.04},
            wet={"grip_scale": 0.8},
        )
        car = sv.SolverCar.from_model(model)
        assert (car.mu_y, car.mu_b, car.p_specific, car.c_drag) == (1.3, 0.9, 70.0, 2.4e-4)
        assert car.wet_scale == 0.8
        # the cost of cornering at full throttle is carried unless it is switched off
        assert sv.CORNER_DRAG_DEFAULT and car.k_corner_drag == 0.04
        assert sv.SolverCar.from_model(model, corner_drag=False).k_corner_drag == 0.0
        assert sv.SolverCar.from_model(model, corner_drag=True).k_corner_drag == 0.04

    def test_refined_profile_keeps_the_track(self):
        prof = _oval()
        fine = prof.refined(2)
        assert fine.n == 2 * prof.n and fine.length_m == pytest.approx(prof.length_m)
        assert fine.curvature[:, ::2] == pytest.approx(prof.curvature)


GEARED = replace(
    CAR,
    curve_rpm=(5000.0, 6000.0, 7000.0),
    curve_p=(80.0, 100.0, 100.0),
    gears=(5.0, 6.5, 8.0),
    gear_numbers=(3, 4, 5),
    shift_rpm=7000.0,
)


SHIFTING = replace(GEARED, shift_s=(0.4, 0.3, 0.0))


class TestBrakeOnset:

    def _open(self, v, tau, closed=True, ds=2.0):
        out = np.empty(len(v))
        _kernel.open_peaks(np.asarray(v, float), ds, tau, closed, out)
        return out

    def test_a_peak_is_cut_flat_where_it_is_that_long(self):
        # 20 m/s rising 0.1 m/s a node to 40 and falling 0.5 a node: a sharp peak
        v = np.concatenate([np.linspace(20.0, 40.0, 201), np.linspace(39.5, 20.0, 40)])
        got = self._open(v, 0.5, closed=False)
        top = got.max()
        flat = np.flatnonzero(got == top)
        assert 36.0 < top < 40.0 and len(flat) > 3
        assert (flat[-1] - flat[0]) * 2.0 / top == pytest.approx(0.5, abs=2.0 / top)
        assert flat[0] < 195 and 199 <= flat[-1] <= 203  # it leaves the drive curve early
        away = np.r_[np.arange(0, flat[0] - 1), np.arange(flat[-1] + 2, len(v))]
        assert np.array_equal(got[away], v[away])  # both curves are otherwise as they were
        assert np.all(got <= v)

    def test_minima_and_tops_already_that_flat_are_left(self):
        dip = np.concatenate([np.linspace(40.0, 20.0, 60), np.linspace(20.0, 40.0, 60)])
        assert np.array_equal(self._open(dip, 0.4, closed=False), dip)
        table = np.concatenate(
            [np.linspace(20.0, 40.0, 50), np.full(40, 40.0), np.linspace(40, 20, 50)]
        )
        assert np.array_equal(self._open(table, 0.4, closed=False), table)
        assert np.array_equal(self._open(table, 0.0, closed=False), table)

    def test_it_moves_smoothly_with_the_time_and_round_the_lap(self):
        v = 30.0 + 8.0 * np.abs(np.sin(np.linspace(0.0, 4.0 * np.pi, 400, endpoint=False)))
        tops = [self._open(v, tau).max() for tau in np.linspace(0.0, 1.0, 101)]
        assert np.all(np.diff(tops) <= 1e-12) and np.max(np.abs(np.diff(tops))) < 0.05
        assert np.array_equal(np.roll(self._open(np.roll(v, 137), 0.4), -137), self._open(v, 0.4))

    def test_the_lap_stops_gaining_speed_earlier_and_takes_longer(self):
        prof = _oval(straight=500.0)
        plain = _lap(prof, CAR)
        slow = _lap(prof, replace(CAR, onset_s=0.4))
        assert slow.lap_time_s > plain.lap_time_s and slow.lap_time_s < plain.lap_time_s + 0.4
        a, b = int(np.argmax(plain.v_node_ms[:260])), int(np.argmax(slow.v_node_ms[:260]))
        assert 3 <= a - b <= 12  # the speed peak comes 6 to 24 m earlier
        assert slow.v_node_ms.min() == plain.v_node_ms.min()  # the apexes are the same
        assert np.all(slow.v_node_ms <= plain.v_node_ms)
        times = _drive(prof, replace(CAR, onset_s=0.4), np.linspace(0.6, 1.5, 181)).lap_time_s
        assert np.all(np.diff(times) < 0)  # and the lap time still falls as u rises

    def test_from_a_model_and_the_days_own(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "onset_s": 0.42},
            power={"c_drag": 2.0e-4, "p_specific": 70.0},
            wet={"grip_scale": None},
        )
        default = sv.SolverCar.from_model(model).onset_s
        assert default == (0.42 if sv.BRAKE_ONSET_DEFAULT else 0.0)
        assert sv.SolverCar.from_model(model, brake_onset=True).onset_s == 0.42
        assert sv.SolverCar.from_model(model, brake_onset=True, onset_s=0.3).onset_s == 0.3
        assert (
            sv.SolverCar.from_model(model, brake_onset=True, onset_s=float("nan")).onset_s == 0.42
        )
        assert sv.SolverCar.from_model(model, brake_onset=False, onset_s=0.3).onset_s == 0.0
        model.grip["onset_s"] = None
        assert sv.SolverCar.from_model(model, brake_onset=True).onset_s == 0.0


class TestBrakingShape:

    def test_in_a_straight_line_the_shape_changes_nothing(self):
        prof = _straight(600.0)
        for share in (0.5, 1.0):
            a = _lap(prof, CAR, v_start=55.0, v_end=20.0)
            b = _lap(prof, replace(CAR, brake_ellipse=share), v_start=55.0, v_end=20.0)
            assert np.array_equal(a.v_node_ms, b.v_node_ms)

    def test_into_a_corner_the_car_brakes_later_and_no_step_is_over_its_limit(self):
        prof = _oval(straight=500.0)
        laps = {s: _lap(prof, replace(CAR, brake_ellipse=s)) for s in (0.0, 0.5, 1.0)}
        times = [laps[s].lap_time_s for s in (0.0, 0.5, 1.0)]
        assert times[0] > times[1] > times[2]  # more of the grip is used on the way in
        tops = [float(np.argmax(laps[s].v_node_ms[:260])) for s in (0.0, 0.5, 1.0)]
        assert tops[0] < tops[1] < tops[2]  # the braking point moves down the straight
        for share, sim in laps.items():
            use = _combined_use(sim, prof, replace(CAR, brake_ellipse=share))
            assert use.max() <= 1.005
        assert _combined_use(laps[0.0], prof, replace(CAR, brake_ellipse=1.0)).max() <= 1.005
        assert _combined_use(laps[1.0], prof, CAR).max() > 1.2

    def test_the_lap_time_still_falls_as_u_rises(self):
        prof = _oval(straight=500.0)
        times = _drive(prof, replace(CAR, brake_ellipse=0.7), np.linspace(0.6, 1.5, 91))
        assert np.all(np.diff(times.lap_time_s) < 0)

    def test_from_a_model_unless_switched_off(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "n_brake": 1.0, "brake_ellipse": 0.7},
            power={"c_drag": 2.0e-4, "p_specific": 70.0},
            wet={"grip_scale": None},
        )
        assert sv.BRAKE_SHAPE_DEFAULT and sv.SolverCar.from_model(model).brake_ellipse == 0.7
        assert sv.SolverCar.from_model(model, brake_shape=False).brake_ellipse == 0.0
        model.grip["brake_ellipse"] = None  # a car whose zones do not say: the diamond
        assert sv.SolverCar.from_model(model).brake_ellipse == 0.0


class TestBrakingUse:

    USED = replace(CAR, brake_use=0.8, brake_ellipse=0.5)

    def test_a_share_of_the_limit_is_that_limit(self):
        prof = _oval(straight=500.0)
        used = _lap(prof, self.USED)
        lower = _lap(prof, replace(CAR, mu_b=CAR.mu_b * 0.8, brake_ellipse=0.5))
        assert np.array_equal(used.v_node_ms, lower.v_node_ms)
        at_limit = _lap(prof, replace(CAR, brake_ellipse=0.5))
        assert used.lap_time_s > at_limit.lap_time_s + 0.05
        assert np.argmax(used.v_node_ms[:260]) < np.argmax(at_limit.v_node_ms[:260])
        assert _combined_use(used, prof, self.USED).max() <= 1.005
        braking = used.long_tyre_g < -0.3
        assert _combined_use(used, prof, replace(self.USED, brake_use=1.0))[braking].max() < 0.85

    def test_the_knob_multiplies_it_and_the_lap_time_still_falls(self):
        prof = _oval(straight=500.0)
        times = _drive(prof, self.USED, np.linspace(0.6, 1.5, 91))
        assert np.all(np.diff(times.lap_time_s) < 0)
        same = _drive(prof, replace(CAR, mu_b=0.8, brake_ellipse=0.5), [0.9, 1.1])
        assert np.array_equal(_drive(prof, self.USED, [0.9, 1.1]).v_node_ms, same.v_node_ms)

    def test_from_a_models_driver_unless_switched_off(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "n_brake": 1.0, "brake_ellipse": 0.7},
            power={"c_drag": 2.0e-4, "p_specific": 70.0},
            wet={"grip_scale": None},
            driver={"brake_use": 0.8, "brake_use_ellipse": 0.4},
        )
        car = sv.SolverCar.from_model(model)
        # the limit stays the car's; the lap is braked at the driver's level and shape
        assert (car.mu_b, car.brake_use, car.brake_ellipse) == (0.9, 0.8, 0.4)
        limit = sv.SolverCar.from_model(model, brake_use=False)
        assert (limit.mu_b, limit.brake_use, limit.brake_ellipse) == (0.9, 1.0, 0.7)
        diamond = sv.SolverCar.from_model(model, brake_shape=False)
        assert (diamond.brake_use, diamond.brake_ellipse) == (0.8, 0.0)
        assert CarModel.from_json(model.to_json()).driver == model.driver
        model.driver = {}  # a car whose driver was not read: braked at the limit
        assert sv.SolverCar.from_model(model).brake_use == 1.0
        assert sv.SolverCar.from_model(model).brake_ellipse == 0.7
        old = {k: v for k, v in model.to_json().items() if k != "driver"}
        assert CarModel.from_json(old).driver == {}  # a JSON from before the entry


class TestShiftTime:

    def test_a_band_above_each_upshift_and_none_above_the_top_gear(self):
        bands = SHIFTING.shift_bands()
        assert [b[0] for b in bands] == pytest.approx([35.0, 45.5])
        eta = sv.SHIFT_BAND_SHARE
        for (v_s, dv), lost, ratio in zip(bands, (0.4, 0.3), (6.5, 8.0)):
            p = float(np.interp(v_s / ratio * 1000.0, GEARED.curve_rpm, GEARED.curve_p))
            assert dv == pytest.approx(lost * ((1 - eta) * p / v_s - CAR.c_drag * v_s**2) / eta)
        v = np.array([34.9, 35.2, 35.0 + bands[0][1] + 0.1, 45.6, 60.0])
        ratio = SHIFTING.power_at(v) / GEARED.power_at(v)
        assert ratio == pytest.approx([1.0, 1 - eta, 1.0, 1 - eta, 1.0])
        assert GEARED.shift_bands() == [] and CAR.shift_bands() == []
        assert replace(GEARED, shift_s=(0.0, 0.0, 0.0)).shift_bands() == [(35.0, 0.0), (45.5, 0.0)]

    def test_a_band_stops_at_the_next_shift_and_where_the_car_cannot_pull(self):
        slow = replace(GEARED, shift_s=(60.0, 0.3, 0.0)).shift_bands()
        assert slow[0][1] == pytest.approx(45.5 - 35.0)
        dragging = replace(GEARED, c_drag=3e-3, shift_s=(0.4, 0.3, 0.0)).shift_bands()
        assert dragging[1][1] == 0.0  # 75 W/kg cannot overcome that drag at 45 m/s

    def test_the_table_holds_the_band_at_its_width(self):
        grid = np.arange(0.0, sv.V_MAX_MS + 10.0, sv.POWER_TABLE_DV)
        for shift_rpm in (7000.0, 7013.0, 6951.0):  # the edges fall anywhere between points
            car = replace(SHIFTING, shift_rpm=shift_rpm)
            plain = _table(replace(car, shift_s=()))
            share = 1.0 - _table(car)[1:] / plain[1:]
            width = np.sum(share) * sv.POWER_TABLE_DV / sv.SHIFT_BAND_SHARE
            assert width == pytest.approx(sum(dv for _, dv in car.shift_bands()), rel=1e-9)
            assert share.max() <= sv.SHIFT_BAND_SHARE + 1e-12 and grid.size == plain.size

    def test_on_the_flat_the_car_is_later_by_the_shift_time(self):
        car = replace(
            SHIFTING, c_drag=0.0, mu_y=5.0, curve_p=(100.0, 100.0, 100.0), shift_s=(0.4, 0.0, 0.0)
        )
        prof = _straight(1200.0)
        late = _lap(prof, car, v_start=25.0)
        soon = _lap(prof, replace(car, shift_s=()), v_start=25.0)

        def time_at(sim, speed):
            return float(np.interp(speed, sim.v_node_ms[:-1], sim.t_s))

        (v_s, dv), _ = car.shift_bands()
        assert time_at(late, 34.0) == pytest.approx(time_at(soon, 34.0), abs=1e-6)
        lost = time_at(late, 42.0) - time_at(soon, 42.0)
        assert lost == pytest.approx(0.4 * (1 + dv / (2 * v_s)), rel=0.03)
        t = 0.9 * late.t_s[-1]
        e_late = np.interp(t, late.t_s, late.v_node_ms[:-1]) ** 2 / 2
        e_soon = np.interp(t, soon.t_s, soon.v_node_ms[:-1]) ** 2 / 2
        assert e_soon - e_late == pytest.approx(100.0 * 0.4 * (1 + dv / (2 * v_s)), rel=0.03)

    def test_the_lap_time_still_falls_as_u_rises(self):
        prof = _oval(straight=700.0)
        us = np.linspace(0.6, 1.5, 181)
        times = _drive(prof, SHIFTING, us).lap_time_s
        assert np.all(np.diff(times) < 0)
        assert times[90] > _time(prof, GEARED, float(us[90]))  # and shifting costs time

    def test_from_a_model_by_gear_number_by_order_or_by_ratio(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "n_brake": 1.0},
            power={
                "c_drag": 2.0e-4,
                "default_engine": "e",
                "p_specific": 70.0,
                "engines": {
                    "e": {
                        "p_specific": 70.0,
                        "curve": [[5000.0, 60.0], [6000.0, 70.0]],
                        "gears": {"2": 3.5, "3": 5.0, "4": 6.5},
                        "shift_rpm": 7000.0,
                        "shift_s": {"2": 0.3, "3": 0.4},
                    }
                },
            },
            wet={"grip_scale": None},
        )
        assert sv.SolverCar.from_model(model, shift_loss=False).shift_s == ()
        assert sv.SHIFT_LOSS_DEFAULT
        on = sv.SolverCar.from_model(model)
        assert on.shift_s == (0.3, 0.4, 0.0)  # nothing out of the top gear
        day = sv.SolverCar.from_model(model, shift_loss=True, gears=[3.6, 5.2, 6.8])
        assert day.shift_s == (0.3, 0.4, 0.0) and day.gears == (3.6, 5.2, 6.8)
        two = sv.SolverCar.from_model(model, shift_loss=True, gears=[5.05, 6.5])
        assert two.shift_s == (0.4, 0.0)
        odd = sv.SolverCar.from_model(model, shift_loss=True, gears=[4.2, 6.5])
        assert odd.shift_s == (0.35, 0.0)
        model.power["engines"]["e"]["shift_s"] = None
        assert sv.SolverCar.from_model(model, shift_loss=True).shift_s == ()


class TestDrivenAxle:

    def test_the_whole_cars_grip_is_the_default(self):
        assert CAR.drive_share == 1.0

    def test_the_rear_axle_alone_cannot_take_all_the_engine_gives(self):
        car = replace(CAR, p_specific=400.0, c_drag=0.0, drive_share=0.5)
        prof = _oval()
        sim = _lap(prof, car, 1.0)
        pulling = (np.abs(sim.lat_g) < 1e-9) & (sim.long_tyre_g > 0.0)
        assert pulling.sum() > 50
        assert sim.long_tyre_g[pulling] == pytest.approx(0.5 * car.mu_y, rel=1e-6)
        use = _combined_use(sim, prof, car)
        assert use[pulling] == pytest.approx(1.0, rel=1e-6)  # at its limit, by the axle's share
        whole = _lap(prof, replace(car, drive_share=1.0), 1.0)
        assert whole.long_tyre_g.max() > 1.1  # the whole car's grip takes it

    def test_out_of_a_corner_the_car_is_slower(self):
        prof = _oval()
        car = replace(CAR, p_specific=200.0)
        whole = _lap(prof, car, 1.0)
        rear = _lap(prof, replace(car, drive_share=0.5), 1.0)
        assert rear.lap_time_s > whole.lap_time_s
        assert rear.v_node_ms.min() == pytest.approx(whole.v_node_ms.min(), rel=1e-3)
        assert (rear.v_node_ms <= whole.v_node_ms + 1e-9).all()
        assert (_combined_use(rear, prof, replace(car, drive_share=0.5)) <= 1.005).all()

    def test_the_lap_time_still_falls_as_u_rises(self):
        prof = _oval()
        car = replace(CAR, p_specific=200.0, drive_share=0.5)
        times = [_time(prof, car, u) for u in np.arange(0.5, 1.5001, 0.05)]
        assert (np.diff(times) < 0).all()

    def test_from_a_model_unless_switched_off(self):
        model = CarModel(
            car="car",
            raw_car="car",
            mass_kg=None,
            grip={"mu_y": 1.2, "mu_b": 1.0, "drive_share": 0.47},
            power={"p_specific": 100.0, "c_drag": 3e-4},
        )
        assert sv.SolverCar.from_model(model).drive_share == 0.47
        assert sv.SolverCar.from_model(model, driven_axle=False).drive_share == 1.0
        del model.grip["drive_share"]
        assert sv.SolverCar.from_model(model).drive_share == 1.0


class TestGears:
    def test_the_lowest_gear_under_the_shift_point(self):
        gear, rpm = GEARED.gear_and_rpm(np.array([30.0, 35.0, 36.0, 50.0, 70.0]))
        assert list(gear) == [0, 0, 1, 2, 2]  # third to 35 m/s, fourth to 45.5, then top
        assert rpm == pytest.approx([6000.0, 7000.0, 36 / 6.5 * 1000, 6250.0, 8750.0])

    def test_power_follows_the_curve_in_the_gear(self):
        p = GEARED.power_at(np.array([25.0, 27.5, 30.0, 36.0, 60.0, 20.0]))
        assert p[0] == pytest.approx(80.0)  # 5,000 rpm in third
        assert p[1] == pytest.approx(90.0)
        assert p[2] == pytest.approx(100.0)
        assert p[3] == pytest.approx(80.0 + 20.0 * (36 / 6.5 * 1000 - 5000) / 1000)
        assert p[4] == pytest.approx(100.0)  # past the curve in top: held
        assert p[5] == pytest.approx(80.0 * 4000 / 5000)  # under it: the torque is held

    def test_without_gears_power_is_one_number(self):
        assert not CAR.geared
        assert CAR.power_at(np.array([10.0, 60.0])) == pytest.approx(100.0)
        assert replace(CAR, power_scale=0.9).power_at(30.0) == pytest.approx(90.0)

    def test_holding_a_gear_longer_is_faster_where_the_curve_is_flat(self):
        prof = _oval(straight=900.0)
        early = _time(prof, replace(GEARED, shift_rpm=6200.0), 1.0)
        late = _time(prof, GEARED, 1.0)
        assert late < early
        sim = _lap(prof, GEARED, 1.0)
        assert float(np.sum(sim.v_ms * sim.dt_s)) == pytest.approx(prof.length_m, rel=1e-12)
        assert _combined_use(sim, prof, GEARED).max() <= 1.005

    def test_car_from_a_model_with_powertrains(self):
        model = CarModel(
            car="c",
            raw_car="c",
            mass_kg=None,
            grip={"mu_y": 1.3, "mu_b": 0.9, "n_brake": 1.0},
            power={
                "c_drag": 2.0e-4,
                "rho_ref": 1.157,
                "k_corner_drag": 0.04,
                "default_engine": "new",
                "p_specific": 80.0,
                "engines": {
                    "old": {
                        "p_specific": 70.0,
                        "curve": [[5000.0, 60.0], [6000.0, 70.0]],
                        "gears": {"3": 5.0, "4": 6.5},
                        "shift_rpm": 7000.0,
                    },
                    "new": {"p_specific": 80.0, "curve": None, "gears": None, "shift_rpm": None},
                },
            },
            wet={"grip_scale": None},
        )
        new = sv.SolverCar.from_model(model)
        assert not new.geared and new.p_specific == 80.0
        old = sv.SolverCar.from_model(model, engine="old", shift_rpm=7300.0, cf=1.05, rho=1.25)
        assert old.geared and old.shift_rpm == 7300.0 and old.gear_numbers == (3, 4)
        assert old.curve_rpm == (5125.0, 6125.0)  # the bins' centres
        assert old.power_scale == pytest.approx(1 / 1.05)
        assert old.c_drag == pytest.approx(2.0e-4 * 1.25 / 1.157)
        assert sv.SolverCar.from_model(model, engine="old").shift_rpm == 7000.0
        day = sv.SolverCar.from_model(model, engine="old", gears=[6.0, 4.6, 7.4])
        assert day.gears == (4.6, 6.0, 7.4) and day.gear_numbers == (1, 2, 3)
        model.power["engines"]["old"]["gears_inferred"] = True
        level = sv.SolverCar.from_model(model, engine="old", gears=[6.0, 4.6, 7.4])
        assert not level.geared and level.p_specific == 70.0
        assert sv.SolverCar.from_model(model, engine="old", through_gears=True).geared
        model.power["engines"]["old"]["gears_inferred"] = False
        assert not sv.SolverCar.from_model(model, engine="old", through_gears=False).geared


def _hilly(prof):
    n = prof.n
    x = 2 * math.pi * np.arange(n) / n
    return replace(prof, grade=0.04 * np.sin(x), vertical_curvature=0.0006 * np.cos(3 * x))


def _rough(prof):
    rng = np.random.default_rng(3)
    return replace(_hilly(prof), curvature=prof.curvature + rng.normal(0.0, 4e-4, prof.n))


class TestCompiled:

    def test_lap_time_is_the_simulated_laps(self):
        for prof in (_oval(), _straight(800.0)):
            sim = _lap(prof, CAR, 0.9)
            assert _time(prof, CAR, 0.9) == pytest.approx(sim.lap_time_s, rel=1e-13)

    def test_the_power_tables_are_shared_by_powertrain_numbers(self):
        cars = sv.Cars.of(
            [GEARED, replace(GEARED, mu_y=1.5, drive_share=0.5), replace(GEARED, shift_rpm=6500.0)]
        )
        _, _, (_, tables, _, which, *_) = sv._batch(_short(), cars, [1.0], False, None, None, 1.0)
        assert len(tables) == 2
        assert which[0] == which[1] != which[2]


def _mixed(n):
    rng = np.random.default_rng(11)
    cars = [
        replace(
            GEARED if k % 3 == 0 else CAR,
            c_drag=CAR.c_drag * f,
            mu_b=CAR.mu_b * b,
            brake_ellipse=(0.0, 0.6, 1.0)[k % 3 if k % 2 else 0],
            onset_s=(0.0, 0.3, 0.45)[(k // 2) % 3],
            shift_s=(0.3, 0.2, 0.0) if k % 6 == 0 else (),
        )
        for k, (f, b) in enumerate(zip(rng.uniform(0.8, 1.2, n), rng.uniform(0.9, 1.1, n)))
    ]
    return cars, rng.uniform(0.85, 1.15, n)


def _short(ds=2.0):
    return _oval(ds=ds, straight=160.0, radius=35.0, ramp=30.0)


class TestBatch:

    def test_a_lap_of_a_batch_is_the_lap_alone(self):
        prof = _rough(_short(ds=SOLVE_TEST_DS_M))
        cars, us = _mixed(12)
        times = _drive(prof, cars, us).lap_time_s.tolist()
        got = _solve_many(prof, cars, times, guess=0.97)
        assert got.status == ["ok"] * 12
        assert got.use == pytest.approx(us, abs=2e-7)
        assert got.lap_time_s == pytest.approx(times, rel=1e-15)
        for k in range(12):
            u, status = _solve(prof, cars[k], times[k], 0.97)
            assert status == "ok" and got.use[k] == u
            alone = _lap(prof, cars[k], float(got.use[k])).v_node_ms
            assert np.array_equal(got.v_node_ms[k], alone)

    def test_one_car_and_one_guess_serve_every_lap(self):
        prof = _short(ds=SOLVE_TEST_DS_M)
        times = [_time(prof, CAR, u) for u in (0.9, 1.0, 1.1)]
        one = _solve_many(prof, CAR, times)
        each = _solve_many(prof, [CAR] * 3, times, guess=[1.0, 1.0, 1.0])
        assert np.array_equal(one.use, each.use) and np.array_equal(one.v_node_ms, each.v_node_ms)
        assert one.use == pytest.approx([0.9, 1.0, 1.1], abs=2e-7)

    def test_a_lap_the_car_cannot_do_has_no_root_and_no_speeds(self):
        prof = _short(ds=SOLVE_TEST_DS_M)
        t = _time(prof, CAR, 1.0)
        got = _solve_many(prof, CAR, [t * 0.2, t, t * 30.0, float("nan")])
        assert got.status == ["no_root", "ok", "no_root", "no_root"]
        assert np.isnan(got.use[[0, 2, 3]]).all() and np.isnan(got.lap_time_s[[0, 2, 3]]).all()
        assert np.isnan(got.v_node_ms[[0, 2, 3]]).all() and np.isfinite(got.v_node_ms[1]).all()

    def test_a_guess_far_from_the_root_finds_the_same_root(self):
        prof = _rough(_short(ds=SOLVE_TEST_DS_M))
        t = _time(prof, GEARED, 0.8)
        got = _solve_many(prof, GEARED, [t] * 6, guess=[0.31, 0.8, 1.0, 1.7, 2.5, math.nan])
        assert got.status == ["ok"] * 6
        assert got.use == pytest.approx(0.8, abs=2e-7)

    def test_in_the_wet(self):
        prof = _short(ds=SOLVE_TEST_DS_M)
        car = replace(CAR, wet_scale=0.8)
        t = _time(prof, car, 1.0, wet=True)
        got = _solve_many(prof, car, [t], wet=True)
        assert got.use[0] == pytest.approx(1.0, abs=2e-7)
        assert got.use[0] == pytest.approx(_solve(prof, car, t, wet=True)[0], abs=1e-12)
        assert _solve_many(prof, car, [t]).use[0] == pytest.approx(0.8, abs=2e-7)

    def test_laps_driven_at_their_own_u(self):
        prof = _rough(_short())
        cars, us = _mixed(9)
        got = _drive(prof, cars, us)
        assert got.ok.all() and np.array_equal(got.use, us)
        for k, car in enumerate(cars):
            sim = _lap(prof, car, float(us[k]))
            assert np.abs(got.v_node_ms[k] - sim.v_node_ms).max() < 1e-12
            assert got.lap_time_s[k] == pytest.approx(sim.lap_time_s, rel=1e-12)

    def test_open_paths_with_distinct_start_and_end_speeds(self):
        prof = _straight(800.0)
        cars = sv.Cars.of([CAR])
        starts, ends = np.array([20.0, 30.0]), np.array([15.0, 40.0])
        got = sv.drive_laps(prof, cars, 1.0, v_start=starts, v_end=ends)
        assert got.steps().v_ms.shape == (2, prof.n - 1)
        for i in range(2):
            alone = _lap(prof, CAR, v_start=starts[i], v_end=ends[i])
            np.testing.assert_array_equal(got.v_node_ms[i], alone.v_node_ms)

    def test_a_line_car_and_use_per_lap(self):
        lines = [_banked(_rough(_short())), _short().mirrored()]
        prof = sv.Profile(
            np.array([2.0, 1.9]),
            np.concatenate([p.curvature for p in lines]),
            np.concatenate([p.grade for p in lines]),
            np.concatenate([p.vertical_curvature for p in lines]),
            bank=np.concatenate([lines[0].bank, np.zeros_like(lines[1].curvature)]),
        )
        cars = replace(
            sv.Cars.of([SHIFTING]), mu_y=np.array([1.2, 1.4]), c_drag=np.array([0.0003, 0.0004])
        )
        use = np.array([0.9, 1.1])
        got = sv.drive_laps(prof, cars, use, wet=np.array([False, True]))
        solved = sv.solve_laps(prof, cars, got.lap_time_s, wet=np.array([False, True]))
        np.testing.assert_allclose(solved.use, use, atol=sv.U_TOL, rtol=0.0)
        for i in range(2):
            single = replace(lines[i], ds_m=prof.ds_m[i : i + 1], bank=prof.bank[i : i + 1])
            car = replace(SHIFTING, mu_y=cars.mu_y[i], c_drag=cars.c_drag[i])
            alone = _lap(single, car, use[i], wet=bool(i))
            np.testing.assert_array_equal(got.v_node_ms[i], alone.v_node_ms)
            for name in (
                "s_m",
                "t_s",
                "dt_s",
                "v_ms",
                "lat_g",
                "lat_tyre_g",
                "long_kin_g",
                "long_sf_g",
                "long_tyre_g",
            ):
                np.testing.assert_array_equal(getattr(got.steps(), name)[i], getattr(alone, name))

    def test_no_laps_and_the_wrong_number_of_cars(self):
        prof = _short()
        none = _solve_many(prof, CAR, [])
        assert len(none.use) == 0 and none.v_node_ms.shape == (0, prof.n) and none.status == []
        assert _drive(prof, [], []).v_node_ms.shape == (0, prof.n)
        with pytest.raises(ValueError, match="shape mismatch"):
            _solve_many(prof, [CAR, CAR], [40.0, 41.0, 42.0])

    def test_spread_over_the_cores_it_is_the_same(self, monkeypatch):
        prof = _rough(_short())
        cars, us = _mixed(24)
        times = _drive(prof, cars, us).lap_time_s.tolist()
        got = {}
        for name, least in (("spread", 0), ("in turn", 10**12)):
            monkeypatch.setattr(sv, "PARALLEL_MIN_NODES", least)
            got[name] = (_solve_many(prof, cars, times), _drive(prof, cars, us))
        for a, b in zip(got["spread"], got["in turn"]):
            assert np.array_equal(a.use, b.use) and np.array_equal(a.ok, b.ok)
            assert np.array_equal(a.v_node_ms, b.v_node_ms)
            assert np.array_equal(a.lap_time_s, b.lap_time_s)


@pytest.mark.skipif(not _kernel.HAVE_NUMBA, reason="numba is not installed")
class TestTheCompiledShortcuts:

    ROUNDS, DS, FLOOR = sv.FIXED_POINT_ROUNDS, 2.0, sv.V_FLOOR_MS

    def _bound(self, v_j, grd):
        e = v_j * v_j - self.DS * ((0.0 - G * grd[1]) + (0.0 - G * grd[0]))
        floor2 = self.FLOOR * self.FLOOR
        return math.sqrt(e if e > floor2 else floor2)

    def test_a_step_said_not_to_lower_its_node_does_not(self):
        rng = np.random.default_rng(5)
        said = level = 0
        for k in range(20000):
            kap, gsb = rng.uniform(0.0, 0.05, 2), rng.uniform(-1.0, 1.0, 2)
            grd, kv = rng.uniform(-0.12, 0.12, 2), rng.uniform(-0.02, 0.01, 2)
            cos, lim = rng.uniform(0.9, 1.0, 2), rng.uniform(3.0, 80.0, 2)
            bare = (k // 4) % 3 == 0
            mu, mub = rng.uniform(0.0, 1.6), 0.0 if bare else rng.uniform(0.0, 1.6)
            c, be = 0.0 if bare else rng.uniform(0.0, 1e-3), (0.0, 0.4, 1.0)[k % 3]
            v_j = rng.uniform(0.0, 90.0)
            bound = self._bound(v_j, grd)
            v_i = (bound, np.nextafter(bound, 0.0), np.nextafter(bound, 99.0), 40.0)[k % 4 - 1]
            if not _kernel._cannot_lower(v_j, v_i, 0, 1, kv, cos, grd, lim, G, self.DS, self.FLOOR):
                continue
            said += 1
            back = _kernel._step_back(
                v_j, 0, 1, kap, cos, kv, grd, gsb, lim, mu, mub, c, G, be, self.DS, self.FLOOR,
                self.ROUNDS,
            )  # fmt: skip
            assert not back < v_i
            level += back == v_i
        assert said > 4000 and level > 100

    def test_it_is_not_asked_where_its_signs_do_not_hold(self):
        n = 4
        road = [np.zeros(n), np.zeros(n), np.zeros(n), np.ones(n), np.zeros(n), np.full(n, 30.0)]
        args = (1.2, 1.0, 3e-4, 0.5, G, self.DS, self.FLOOR, self.ROUNDS)
        assert _kernel._sane_road(*road, *args)
        for at, bad in ((0, np.inf), (1, np.nan), (5, -1.0), (2, 1e16)):
            spoilt = [a.copy() for a in road]
            spoilt[at][2] = bad
            assert not _kernel._sane_road(*spoilt, *args)
        for at, bad in ((0, np.inf), (1, -0.1), (2, np.nan), (3, 1.5), (5, 0.0), (7, 0)):
            assert not _kernel._sane_road(*road, *args[:at], bad, *args[at + 1 :])
        grd, kv, cos, lim = np.zeros(2), np.zeros(2), np.ones(2), np.full(2, 30.0)
        for v_j in (np.inf, np.nan, -1.0):
            assert not _kernel._cannot_lower(v_j, 0.0, 0, 1, kv, cos, grd, lim, G, 2.0, 1.0)
        lifted = np.array([0.0, -0.02])
        assert not _kernel._cannot_lower(30.0, 0.0, 0, 1, lifted, cos, grd, lim, G, 2.0, 1.0)
        assert not _kernel._cannot_lower(1.0, 0.0, 1, 0, lifted, cos, grd, lim, G, 2.0, 1.0)

    def test_the_passes_take_the_shortcuts_and_come_out_the_same(self, monkeypatch):
        prof = _banked(_rough(_short()), 0.09, -0.03)
        compiled = _kernel.passes
        count = {"steps": 0, "skipped": 0}
        step_back, cannot_lower = _kernel._step_back, _kernel._cannot_lower

        def counted_step(*args):
            count["steps"] += 1
            return step_back(*args)

        def counted_skip(*args):
            said = cannot_lower(*args)
            count["skipped"] += bool(said)
            return said

        for car in (CAR, SHIFTING, replace(CAR, mu_b=0.6, brake_ellipse=1.0)):
            for u in (0.8, 1.0, 1.2):
                road = [a[0] for a in sv._road(prof)]
                lim = sv.corner_speed_limit(prof, car.mu_y * u)[0]
                start = int(np.argmin(lim))
                args = (
                    *[np.roll(a, -start) for a in road],
                    np.roll(lim, -start),
                    _table(car),
                    1.0 / sv.POWER_TABLE_DV,
                    car.mu_y * u,
                    car.mu_b * u,
                    car.c_drag,
                    car.k_corner_drag,
                    car.brake_ellipse,
                    sv.G_MS2,
                    prof.ds_m[0],
                    True,
                    np.nan,
                    np.nan,
                    sv.V_FLOOR_MS,
                    sv.FIXED_POINT_ROUNDS,
                    sv.STEP_TOL_MS,
                    sv.CLOSE_TOL_MS,
                    sv.CLOSE_MAX_ROUNDS,
                    car.drive_share,
                )
                fast = np.roll(_kernel.passes(*args), start)
                np.testing.assert_array_equal(fast, _lap(prof, car, u).v_node_ms)
                with monkeypatch.context() as m:
                    m.setattr(_kernel, "_step_back", counted_step)
                    m.setattr(_kernel, "_cannot_lower", counted_skip)
                    m.setattr(_kernel, "passes", compiled.py_func)
                    slow = np.roll(_kernel.passes(*args), start)
                with monkeypatch.context() as m:  # every step taken
                    m.setattr(_kernel, "_cannot_lower", lambda *args: False)
                    m.setattr(_kernel, "passes", compiled.py_func)
                    plain = np.roll(_kernel.passes(*args), start)
                assert np.array_equal(fast, slow) and np.array_equal(fast, plain)
        assert count["skipped"] > 0
        assert count["steps"] + count["skipped"] < 9 * 2 * prof.n

    def test_lanes_share_a_bracket_only_bit_for_bit(self, monkeypatch):
        prof = _short()
        cars = [CAR, CAR, CAR, replace(CAR, c_drag=np.nextafter(CAR.c_drag, 1.0)), GEARED, CAR]
        guess = np.array([1.0, 1.0, np.nextafter(1.0, 2.0), 1.0, 1.0, -0.0])
        run = _kernel.solve_lanes

        def check(target, guesses, group, first, nodes, *lanes):
            assert group[0] == group[1] and len(set(group[1:])) == 5
            assert np.array_equal(group[first], np.arange(len(first)))
            return run(target, guesses, group, first, nodes, *lanes)

        monkeypatch.setattr(_kernel, "solve_lanes", check)
        _solve_many(prof, cars, [20.0] * 6, guess=guess)

    def test_shared_brackets_and_laps_left_undriven_change_nothing(self, monkeypatch):
        prof = _banked(_rough(_short(ds=SOLVE_TEST_DS_M)), 0.09, -0.03)
        cars, us = _mixed(6)
        times = _drive(prof, cars, us).lap_time_s.tolist()
        cars, times = cars * 3, times * 3
        guess = [0.97] * 12 + [1.05] * 5 + [float("nan")]
        scalar = {}
        for k in (0, 6, 12, 17):
            u, status = _solve(prof, cars[k], times[k], guess[k])
            scalar[k] = (u, status, _lap(prof, cars[k], u).v_node_ms)
        for least in (0, 10**12):  # spread over the cores and in turn
            monkeypatch.setattr(sv, "PARALLEL_MIN_NODES", least)
            got = _solve_many(prof, cars, times, guess=guess)
            bare = _solve_many(prof, cars, times, guess=guess, nodes=False)
            for k, (u, status, alone) in scalar.items():
                assert got.use[k] == u and got.status[k] == status
                assert np.array_equal(got.v_node_ms[k], alone)
            assert np.array_equal(got.use, bare.use) and np.array_equal(got.ok, bare.ok)
            assert np.array_equal(got.lap_time_s, bare.lap_time_s, equal_nan=True)
            assert bare.v_node_ms.shape == (0, prof.n)


def _banked(prof, into=0.06, across=0.02):
    top = np.abs(prof.curvature).max()
    lean = across + (into - across) * np.abs(prof.curvature) / top
    # the bank is stored left side higher: the outside of a right turn
    return replace(prof, bank=lean * np.where(prof.curvature >= 0.0, 1.0, -1.0))


class _Track:

    def __init__(self, n, bank):
        self.n, self.ds_m = n, 2.0
        self.kappa_heat = np.full(n, 1 / 50.0)
        flat = np.zeros(n)
        self.surface = (self.kappa_heat, flat, flat, bank if len(bank) else flat)


class TestBank:

    FREE = replace(CAR, c_drag=0.0)

    @pytest.mark.parametrize("side", [1.0, -1.0])
    @pytest.mark.parametrize("lean", [0.08, -0.05])
    def test_constant_radius(self, side, lean):
        n, mu, radius = 200, 1.2, 50.0
        prof = replace(
            sv.Profile.flat(np.full(n, side / radius), 2.0), bank=np.full(n, side * lean)
        )
        sim = _lap(prof, self.FREE)
        want = math.sqrt(
            G * radius * (mu * math.cos(lean) + math.sin(lean))
            / (math.cos(lean) - mu * math.sin(lean))
        )  # fmt: skip
        assert sim.v_node_ms == pytest.approx(want, abs=1e-9)
        flat = math.sqrt(mu * G * radius)
        assert (want > flat) == (lean > 0.0)
        assert np.abs(sim.lat_g) == pytest.approx(want**2 / radius / G, abs=1e-9)
        load = math.cos(lean) + want**2 / radius * math.sin(lean) / G
        assert sim.lat_tyre_g * side == pytest.approx(mu * load, abs=1e-9)
        assert _combined_use(sim, prof, self.FREE) == pytest.approx(1.0, abs=1e-9)

    def test_no_bank_and_a_bank_of_nothing_are_the_flat_road(self):
        prof = _rough(_short())
        cars, us = _mixed(6)
        flat = _drive(prof, cars, us)
        zero = _drive(replace(prof, bank=np.zeros(prof.n)), cars, us)
        assert np.array_equal(flat.v_node_ms, zero.v_node_ms)  # to the last bit
        assert np.array_equal(flat.lap_time_s, zero.lap_time_s)
        steps = _drive(prof, CAR, [0.95]).steps()
        assert steps.lat_tyre_g is steps.lat_g

    def test_into_the_turn_is_faster_and_out_of_it_slower(self):
        prof = _short()
        flat = _time(prof, CAR, 1.0)
        assert _time(_banked(prof, 0.06, 0.0), CAR, 1.0) < flat - 0.1
        assert _time(_banked(prof, -0.06, 0.0), CAR, 1.0) > flat + 0.1

    def test_a_cross_slope_on_a_straight_takes_from_the_braking(self):
        lean = 0.1
        prof = replace(_straight(600.0), bank=np.full(_straight(600.0).n, lean))
        sim = _lap(prof, self.FREE, v_start=55.0, v_end=20.0)
        used = math.sin(lean) / (CAR.mu_y * math.cos(lean))
        assert sim.long_tyre_g.min() == pytest.approx(
            -CAR.mu_b * math.cos(lean) * (1.0 - used), abs=1e-6
        )
        other = _lap(replace(prof, bank=-prof.bank), self.FREE, v_start=55.0, v_end=20.0)
        assert np.array_equal(other.v_node_ms, sim.v_node_ms)

    def test_mirrored_rolled_and_refined_it_is_the_same_road(self):
        prof = _banked(_rough(_short()))
        lap = _lap(prof, CAR, 0.97)
        mirror = _lap(prof.mirrored(), CAR, 0.97)
        assert np.array_equal(mirror.v_node_ms, lap.v_node_ms)
        assert np.array_equal(mirror.lat_tyre_g, -lap.lat_tyre_g)
        nodes = circ.tire_lateral_g(lap.v_node_ms**2 * prof.curvature[0] / sv.G_MS2, prof.bank[0])
        assert lap.lat_tyre_g == pytest.approx(0.5 * (nodes + np.roll(nodes, -1)), abs=1e-12)
        rolled = _lap(prof.rolled(37), CAR, 0.97)
        assert np.roll(rolled.v_node_ms, 37) == pytest.approx(lap.v_node_ms, abs=1e-6)
        assert _time(prof.refined(2), CAR, 0.97) == pytest.approx(lap.lap_time_s, rel=2e-3)

    def test_no_step_is_over_the_limit_and_the_lap_time_falls_as_u_rises(self):
        prof = _banked(_rough(_short()))
        car = replace(CAR, brake_ellipse=0.6, k_corner_drag=0.02)
        sim = _lap(prof, car, 0.95)
        assert _combined_use(sim, prof, car, 0.95).max() <= 1.005
        apex = int(np.argmax(np.abs(prof.curvature)))
        assert abs(sim.lat_tyre_g[apex]) < abs(sim.lat_g[apex])
        times = [_time(prof, car, u) for u in np.linspace(0.6, 1.4, 17)]
        assert np.all(np.diff(times) < 0.0)

    def test_a_road_leaning_out_by_more_than_the_grip_holds_leaves_the_floor(self):
        n = 100
        prof = replace(sv.Profile.flat(np.full(n, 1 / 50.0), 2.0), bank=np.full(n, -0.6))
        got = _drive(prof, replace(CAR, mu_y=0.5), [1.0])
        assert got.v_node_ms[0] == pytest.approx(sv.V_FLOOR_MS)

    def test_a_tracks_bank_is_taken_unless_the_road_is_asked_flat(self):
        n = 60
        banked, bare = _Track(n, np.full(n, 0.05)), _Track(n, np.zeros(0))
        got = sv.Profile.from_track(banked)
        assert got.bank == pytest.approx(0.05) and got.lean == pytest.approx(0.05)
        assert sv.Profile.from_track(banked, bank=False).bank is None
        assert sv.Profile.from_track(bare).lean == pytest.approx(0.0)
        flat = _time(sv.Profile.from_track(banked, bank=False), self.FREE, 1.0)
        assert _time(sv.Profile.from_track(banked), self.FREE, 1.0) < flat - 0.05


class TestUseCap:

    CAPPED = replace(REF_CAR, brake_use=0.85, use_cap=1.0)

    def _track(self, ds=2.0):
        return _reference_oval(ds, 40.0)

    def test_at_or_under_the_cap_nothing_changes(self):
        track = self._track()
        free = replace(self.CAPPED, use_cap=math.inf)
        for u in (0.8, 1.0):
            a = _lap(track, self.CAPPED, u)
            b = _lap(track, free, u)
            np.testing.assert_array_equal(a.v_node_ms, b.v_node_ms)
        both = _drive(track, [self.CAPPED, free], [0.93, 0.93])
        np.testing.assert_array_equal(both.v_node_ms[0], both.v_node_ms[1])

    def test_above_it_the_cornering_stays_and_the_braking_rises(self):
        track = self._track()
        at_cap = _lap(track, self.CAPPED, 1.0)
        above = _lap(track, self.CAPPED, 1.1)
        free = _lap(track, replace(self.CAPPED, use_cap=math.inf), 1.1)
        assert above.v_node_ms.min() == pytest.approx(at_cap.v_node_ms.min(), rel=1e-12)
        assert free.v_node_ms.min() > above.v_node_ms.min() * 1.02
        assert -above.long_tyre_g.min() == pytest.approx(-at_cap.long_tyre_g.min() * 1.1, rel=0.01)
        assert at_cap.lap_time_s > above.lap_time_s > free.lap_time_s
        same = replace(self.CAPPED, brake_use=0.85 * 1.1, use_cap=math.inf)
        np.testing.assert_array_equal(above.v_node_ms, _lap(track, same, 1.0).v_node_ms)

    def test_lap_time_is_continuous_through_the_cap_and_flat_past_the_end(self):
        track = self._track()
        end = sv.knob_end(self.CAPPED)
        assert end == pytest.approx(1.0 / 0.85)
        t = [_time(track, self.CAPPED, u) for u in (1.0 - 1e-6, 1.0, 1.0 + 1e-6)]
        # no step at the cap; past it a knob buys less lap time (braking only)
        assert 0.0 < t[1] - t[2] < t[0] - t[1] < 1e-4
        assert _time(track, self.CAPPED, end) == _time(track, self.CAPPED, end * 1.3)
        # the end lap is the car braked at its own level, on the shape it holds
        own_level = replace(self.CAPPED, brake_use=1.0, use_cap=math.inf)
        assert _time(track, self.CAPPED, end) == pytest.approx(
            _time(track, own_level, 1.0), rel=1e-12
        )
        assert sv.knob_end(REF_CAR) == math.inf

    def test_every_way_of_solving_agrees_above_the_cap(self):
        track = self._track(ds=CAP_SOLVE_TEST_DS_M)
        target = _time(track, self.CAPPED, 1.08)
        near, near_status = _solve(track, self.CAPPED, target, guess=0.95)
        batch = _solve_many(track, self.CAPPED, [target, _time(track, self.CAPPED, 0.9)])
        assert near_status == "ok" and batch.ok.all()
        for got in (near, batch.use[0]):
            assert got == pytest.approx(1.08, abs=2e-5)
        assert batch.use[1] == pytest.approx(0.9, abs=2e-5)
        np.testing.assert_allclose(
            batch.v_node_ms[0], _lap(track, self.CAPPED, 1.08).v_node_ms, atol=2e-3
        )

    def test_faster_than_the_end_lap_has_no_root(self):
        track = self._track(ds=CAP_SOLVE_TEST_DS_M)
        target = _time(track, self.CAPPED, sv.knob_end(self.CAPPED)) - 0.05
        assert _solve(track, self.CAPPED, target)[1] == "no_root"
        assert _solve(track, self.CAPPED, target, guess=1.0)[1] == "no_root"
        batch = _solve_many(track, self.CAPPED, [target])
        assert not batch.ok[0] and np.isnan(batch.use[0]) and np.isnan(batch.v_node_ms[0]).all()
        assert _solve_many(track, replace(self.CAPPED, use_cap=math.inf), [target]).ok[0]

    def test_how_much_of_the_envelope_a_capped_lap_uses(self):
        track = self._track()
        sim = _lap(track, self.CAPPED, 1.1)
        used = _combined_use(sim, track, self.CAPPED, 1.1)
        assert used.max() == pytest.approx(1.0, abs=0.02)


SAVED = Path(__file__).with_name("solver_speeds.json")


def _saved_laps():
    """Every tenth node speed; ``python -m tests.tire_model.lapsim.test_solver`` saves them."""
    road = _banked(_rough(_short(ds=4.0)), 0.09, -0.03)
    cars, us = _mixed(6)
    capped = replace(SHIFTING, brake_use=0.85, use_cap=1.0, onset_s=0.3)
    wet = replace(CAR, wet_scale=0.8, wet_brake=0.9, k_corner_drag=0.05, drive_share=0.5)
    join = int(round(200.0 / road.ds_m[0]))
    open_road = replace(road.rolled(join), closed=False)
    laps = {
        "closed": _drive(road, cars, us).v_node_ms,
        "out-lap": _drive(open_road, capped, [0.7, 1.0], v_start=15.0).v_node_ms[
            :, : road.n - join + 1
        ],
        "wet": _drive(road, wet, [1.0], wet=True).v_node_ms,
        "above the use cap": _drive(road, capped, [1.1]).v_node_ms,
    }
    return {name: np.round(v[:, ::10], 10).tolist() for name, v in laps.items()}


def test_the_laps_are_the_saved_ones():
    saved = json.loads(SAVED.read_text())
    for name, laps in _saved_laps().items():
        np.testing.assert_allclose(laps, saved[name], rtol=0.0, atol=1e-9, err_msg=name)


_OUT_OF_TABLE = """
import sys
import numpy as np
from dataclasses import replace
from tests.tire_model.lapsim.test_solver import CAR, _short, _table, _time, _drive, _solve_many
from motorsports_data_notebook.tire_model.lapsim import _kernel
from motorsports_data_notebook.tire_model.lapsim import solver as sv

prof = _short()
corner = int(np.argmax(np.abs(prof.curvature)))
kap, grd, kv, cos, gsb = [a[0] for a in sv._road(prof)]
ptab = _table(CAR)
for bad in (np.nan, np.inf, -np.inf, 1e300, -3.0):
    for at in (0, 1, corner, prof.n - 1):
        for closed in (True, False):
            lim = sv.corner_speed_limit(prof, CAR.mu_y)[0]
            lim[at] = bad
            v = _kernel.passes(
                kap, grd, kv, cos, gsb, lim, ptab, 1.0 / sv.POWER_TABLE_DV, CAR.mu_y, CAR.mu_b,
                CAR.c_drag, CAR.k_corner_drag, CAR.brake_ellipse, sv.G_MS2, prof.ds_m[0], closed,
                np.nan, np.nan, sv.V_FLOOR_MS, sv.FIXED_POINT_ROUNDS, sv.STEP_TOL_MS,
                sv.CLOSE_TOL_MS, sv.CLOSE_MAX_ROUNDS, CAR.drive_share,
            )
            assert np.isnan(v).all(), (bad, at, closed)
# a road whose grade is NaN at a corner: a NaN limit inside the compiled lanes
grade = prof.grade.copy()
grade[0,corner] = np.nan
broken = replace(prof, grade=grade)
target = _time(prof, CAR, 1.0)
solved = _solve_many(broken, [CAR, CAR], [target, target], guess=1.0)
assert not np.asarray(solved.ok).any() and np.isnan(solved.use).all()
driven = _drive(broken, [CAR, CAR], np.array([1.0, 1.0]))
assert np.isnan(driven.lap_time_s).all()
assert np.isnan(_time(broken, CAR, 1.0))
print("survived")
"""


@pytest.mark.skipif(not _kernel.HAVE_NUMBA, reason="numba is not installed")
def test_a_limit_the_power_table_does_not_cover_fails_the_lap_and_nothing_else():
    import subprocess
    import sys
    from pathlib import Path

    root = Path(__file__).resolve().parents[3]
    got = subprocess.run(
        [sys.executable, "-c", _OUT_OF_TABLE],
        cwd=root,
        capture_output=True,
        text=True,
        timeout=300,
    )
    assert got.returncode == 0, got.stderr[-2000:]
    assert got.stdout.strip().endswith("survived")


if __name__ == "__main__":
    SAVED.write_text(json.dumps(_saved_laps()) + "\n")
