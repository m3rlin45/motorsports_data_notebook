from __future__ import annotations

from dataclasses import replace
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_etl.kinematics import G_MS2
from motorsports_data_notebook.tire_model.lapsim import circuit as circ
from motorsports_data_notebook.tire_model.lapsim import geometry as geo
from motorsports_data_notebook.tire_model.lapsim import solver as sv
from motorsports_data_notebook.tire_model.lapsim.car import CarModel
from motorsports_data_notebook.tire_model.lapsim.survey_map import CIRCUITS
from motorsports_data_notebook.tire_model.lapsim.survey_path import write_circuit
from motorsports_data_notebook.tire_model.lapsim.track import DrivenLine, _periodic_mean

DATA = Path(__file__).resolve().parents[3] / "data" / "lapsim"
SURVEYED = sorted(CIRCUITS)
RADIUS = 100.0
HALF = 6.0


def _surface(n, ds, *, curvature=0.0, grade=0.0, cross=0.0, left=HALF, right=HALF):
    cols = [np.broadcast_to(np.asarray(v, float), n) for v in (curvature, grade, cross)]
    slope = [circ._slope(c, ds) for c in cols]
    limits = [np.full(n, v) for v in (left, right)]
    return np.stack([cols[0], cols[1], slope[1], cols[2], *limits, slope[0], slope[2]], -1)


def ring(*, turn=1.0, bank=0.0, n=628):
    """A circle driven to the right (``turn`` 1) or left (-1), banked by ``bank``."""
    ds = 2.0 * np.pi * RADIUS / n
    course = turn * np.arange(n) * ds / RADIUS
    # the left of a car on a right-hand circle is the outside
    out = np.stack([-np.cos(course), np.sin(course)], -1)
    lat0, lon0 = geo.local_lat_lon(
        turn * RADIUS * out[:, 0], turn * RADIUS * out[:, 1], 35.0, 139.0
    )
    lat1, lon1 = geo.local_lat_lon(
        (turn * RADIUS + 1.0) * out[:, 0], (turn * RADIUS + 1.0) * out[:, 1], 35.0, 139.0
    )
    zero, cross = np.zeros(n), np.full(n, np.tan(bank))
    gps = np.stack([np.stack([lat0, lon0, zero]), np.stack([lat1 - lat0, lon1 - lon0, cross])], -1)
    surface = _surface(n, ds, curvature=turn / RADIUS, cross=np.tan(bank))
    return circ.Circuit("ring", surface, np.moveaxis(gps, 1, 0), ds, 1.0, "")


def flat(n=1000, ds=1.0, **surface):
    return circ.Circuit("flat", _surface(n, ds, **surface), np.zeros((n, 3, 2)), ds, 1.0, "")


def wave(circuit, amplitude=2.0, waves=5):
    return amplitude * np.sin(2.0 * np.pi * waves * circuit.s / circuit.length)


class TestByHand:
    @pytest.mark.parametrize("d", [-5.0, 0.0, 4.0])
    def test_a_ring_and_its_offsets_are_circles(self, d):
        here = circ.along(ring(), np.full(628, d))
        assert here.curvature == pytest.approx(1.0 / (RADIUS + d), abs=1e-9)
        assert here.step.sum() == pytest.approx(2.0 * np.pi * (RADIUS + d), abs=1e-9)
        assert here.to_left == pytest.approx(HALF - d) and here.to_right == pytest.approx(HALF + d)

    def test_a_mirrored_bend_turns_and_leans_the_other_way(self):
        right, left = ring(bank=0.05), ring(turn=-1.0, bank=-0.05)
        a, b = circ.along(right, wave(right)), circ.along(left, -wave(left))
        for name in ("curvature", "bank"):
            assert getattr(a, name) == pytest.approx(-getattr(b, name), abs=1e-9)
        for name in ("grade", "vertical_curvature", "step"):
            assert getattr(a, name) == pytest.approx(getattr(b, name), abs=1e-9)
        assert a.to_left == pytest.approx(b.to_right, abs=1e-9)

    def test_a_banked_straight_is_climbed_by_crossing_it(self):
        road = flat(cross=np.tan(0.04))
        here = circ.along(road, np.full(1000, 2.0))
        assert here.bank == pytest.approx(0.04, abs=1e-9) and here.grade == pytest.approx(0.0)
        angle = 0.1  # to the left, which is higher
        here = circ.at(road, 10.0, 0.0, angle)
        assert here.grade == pytest.approx(np.tan(0.04) * np.sin(angle), abs=1e-9)
        assert here.bank == pytest.approx(np.arctan(np.tan(0.04) * np.cos(angle)), abs=1e-9)

    def test_a_crest_takes_load_off_and_a_sag_puts_it_on(self):
        for sign in (-1.0, 1.0):
            grade = sign * 0.001 * (np.arange(1000) - 500.0)
            here = circ.along(flat(grade=grade), np.zeros(1000))
            assert here.vertical_curvature[1:-1] == pytest.approx(sign * 0.001, abs=1e-9)
            fixed, per_v2 = circ.load_terms(0.0, 0.0, here.vertical_curvature[500], 0.0)
            assert fixed + 30.0**2 * per_v2 / G_MS2 == pytest.approx(1.0 + sign * 0.9 / G_MS2)

    def test_at_the_balanced_speed_of_a_banked_turn_the_tires_hold_nothing(self):
        here = circ.along(ring(bank=0.2), np.zeros(628))
        v2 = G_MS2 * np.tan(here.bank) / here.curvature
        held = circ.tire_lateral_g(v2 * here.curvature / G_MS2, here.bank)
        assert held == pytest.approx(0.0, abs=1e-9)
        fixed, per_v2 = circ.load_terms(here.curvature, 0.0, 0.0, here.bank)
        assert fixed + v2 * per_v2 / G_MS2 == pytest.approx(1.0 / np.cos(0.2), abs=1e-9)

    def test_many_lines_are_each_line_alone(self):
        road = ring(bank=0.03)
        lines = np.stack([wave(road, a, w) for a, w in ((0.5, 3), (2.0, 7), (0.0, 1))])
        many = circ.along(road, lines)
        for i, line in enumerate(lines):
            for name, got in vars(circ.along(road, line)).items():
                assert np.array_equal(getattr(many, name)[i], got), name

    def test_at_reads_what_along_does(self):
        road = ring(bank=0.03)
        line = np.full(628, 3.0)
        a, b = circ.along(road, line), circ.at(road, road.s, line)
        for name in ("grade", "bank", "to_left", "to_right"):
            assert getattr(a, name) == pytest.approx(getattr(b, name), abs=1e-12)

    def test_a_lap_joins_its_end_to_its_start_once(self):
        road = ring()
        line = wave(road)
        for lines in (line, np.stack([line, np.full(len(line), 4.0)])):
            here = circ.along(road, lines)
            prof = sv.Profile.from_circuit(here, ds_m=2.0)
            lengths = np.atleast_1d(here.step.sum(axis=-1))
            assert prof.curvature.shape == (len(lengths), prof.n)
            assert prof.length_m == pytest.approx(lengths, abs=1e-9)
            assert (prof.curvature * prof.ds_m[:, None]).sum(axis=1) == pytest.approx(
                np.full(len(lengths), 2.0 * np.pi), abs=1e-3
            )
            if len(lengths) == 2:
                assert prof.ds_m[0] != prof.ds_m[1]

    def test_a_line_keeps_its_bends_and_spans_a_hole(self):
        road = flat()
        line = wave(road)
        s = road.s[::3]
        d = np.interp(s, road.s, line)
        d[40] = np.nan
        assert circ.to_line(road, s, d) == pytest.approx(line, abs=5e-3)


CARS = sorted((DATA / "cars").glob("*.json"))


def test_bank_and_grade_change_logged_and_simulated_g_alike():
    car = sv.SolverCar.from_model(CarModel.load(CARS[0]))
    n = 400
    curve = 0.01 * np.sin(2.0 * np.pi * np.arange(n) / n)
    base = replace(sv.Profile.flat(curve, 2.0), bank=np.full(n, 0.02))
    for more in (replace(base, bank=base.bank + 0.01), replace(base, grade=base.grade + 0.01)):
        sim = sv.drive_laps(more, sv.Cars.of([car]), [0.9]).steps().row(0)
        v = sim.v_node_ms
        node = circ.tire_lateral_g(v * v * curve / G_MS2, more.bank[0])  # as a logged lap reads it
        assert sim.lat_tyre_g == pytest.approx(0.5 * (node + np.roll(node, -1)), abs=1e-9)
        logged = circ.tire_long_g((np.roll(v, -1) ** 2 - v**2) / 4.0 / G_MS2, more.grade[0])
        assert sim.long_sf_g == pytest.approx(logged, abs=1e-9)


@pytest.mark.parametrize("layout", SURVEYED)
class TestCommitted:
    def test_the_file_is_its_tables(self, layout, tmp_path):
        table = DATA / "survey" / f"{layout}.csv"
        made = write_circuit(table, CIRCUITS[layout].plane, tmp_path / f"{layout}.npz")
        a, b = circ.load_circuit(layout), circ.load_circuit(layout, tmp_path)
        assert made.exists() and a is not None and b is not None
        # processors round differently: 1e-12 of a degree is a tenth of a micrometer
        assert a.surface == pytest.approx(b.surface, rel=1e-12, abs=1e-12)
        assert a.gps == pytest.approx(b.gps, rel=1e-12, abs=1e-12)
        assert (a.ds, a.scale) == pytest.approx((b.ds, b.scale), rel=1e-12)

    def test_gps_and_back(self, layout):
        c = circ.load_circuit(layout)
        rng = np.random.default_rng(5)
        s = rng.uniform(0.0, c.length, 5000)
        wide = circ.at(c, s, 0.0)
        d = wide.to_left - rng.uniform(0.0, 1.0, 5000) * (wide.to_left + wide.to_right)
        lat, lon, _ = circ.to_gps(c, s, d)
        la, lo, _ = circ.to_gps(c, s + 0.01, d)
        course = np.arctan2((lo - lon) * np.cos(np.radians(lat)), la - lat)
        s2, d2, angle = circ.to_circuit(c, lat, lon, course)
        off = (s2 - s + c.length / 2.0) % c.length - c.length / 2.0
        assert np.abs(off).max() < 1e-3 and np.abs(d2 - d).max() < 1e-3
        assert np.abs(angle).max() < 0.05

    def test_a_meter_left_is_a_meter_less_to_the_left_limit(self, layout):
        c = circ.load_circuit(layout)
        line = np.zeros(len(c.s))
        a, b = circ.along(c, line), circ.along(c, line + 1.0)
        for name, change in (("to_left", -1.0), ("to_right", 1.0)):
            assert getattr(b, name) - getattr(a, name) == pytest.approx(change, abs=0.01)
            p, q = circ.at(c, c.s + 0.4, 0.0), circ.at(c, c.s + 0.4, 1.0)
            assert getattr(q, name) - getattr(p, name) == pytest.approx(change, abs=0.01)


def test_the_suzuka_crossing_stays_on_its_level():
    c = circ.load_circuit("suzuka_full")
    plan = c._plan[1][..., 0]
    gap = np.hypot(*(plan[:, None] - plan[None]).transpose(2, 0, 1))
    apart = np.abs(c.s[:, None] - c.s[None])
    gap[np.minimum(apart, c.length - apart) < 200.0] = np.inf
    cross = np.unravel_index(np.argmin(gap), gap.shape)
    for i in cross:
        s = c.s[i] + np.linspace(-60.0, 60.0, 241)
        lat, lon, _ = circ.to_gps(c, s, 1.5)
        course = np.arctan2(np.gradient(lon) * np.cos(np.radians(lat)), np.gradient(lat))
        got, d, _ = circ.to_circuit(c, lat, lon, course)
        assert got == pytest.approx(s, abs=1e-3) and d == pytest.approx(1.5, abs=1e-3)


@pytest.mark.parametrize("layout", ["fuji_gp", "tsukuba_2000", "sodegaura"])
def test_along_the_driven_line_is_the_committed_track(layout):
    c = circ.load_circuit(layout)
    track = DrivenLine.load(DATA / "driven_lines" / f"{layout}.json")
    s, d = track.place(c)
    here = circ.along(c, circ.to_line(c, s, d))
    # the track's curvature is its heading's change over 10 m
    bend = 0.5 * (here.curvature + np.roll(here.curvature, -1))
    turned = np.r_[0.0, np.cumsum(bend * here.step)]
    end = np.r_[0.0, np.cumsum(here.step)]
    way = np.interp(s, np.r_[c.s, c.length], end)
    lap = np.r_[end[:-1] - end[-1], end, end[1:] + end[-1]]
    whole = np.r_[turned[:-1] - turned[-1], turned, turned[1:] + turned[-1]]
    ahead, behind = np.interp(way + 5.0, lap, whole), np.interp(way - 5.0, lap, whole)
    assert np.sqrt(np.mean(((ahead - behind) / 10.0 - track.kappa_heat) ** 2)) < 1e-4
    assert here.step.sum() == pytest.approx(track.length_m, abs=0.15)


def test_a_circuit_never_logged_gives_a_lap_time():
    c = circ.load_circuit("okayama_gp")
    car = sv.SolverCar.from_model(CarModel.load(CARS[0]))
    laps = sv.drive_laps(
        sv.Profile.from_circuit(circ.along(c, np.zeros(len(c.s)))), sv.Cars.of([car]), [0.9]
    )
    assert 80.0 < laps.lap_time_s[0] < 140.0


def test_no_survey_is_no_circuit(tmp_path):
    assert circ.load_circuit("nowhere", tmp_path) is None
