"""The path function on the surveyed table (lapsim/survey_path.py, #251)."""

from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey_path as spth

REPO = Path(__file__).resolve().parents[3]
TABLE = REPO / "data" / "lapsim" / "survey" / "fuji_gp.csv"
PIT = REPO / "data" / "lapsim" / "survey" / "fuji_gp_pit.csv"
TRACK = REPO / "data" / "lapsim" / "tracks" / "fuji_gp.json"


def _columns(x, y, heading, kappa, *, z=None, grade=None, bank=None, half=7.0):
    n = len(x)
    zero = np.zeros(n)
    h = float(np.hypot(x[1] - x[0], y[1] - y[0]))
    return {
        "s_m": np.arange(n) * h,
        "x_m": np.asarray(x, float),
        "y_m": np.asarray(y, float),
        "heading_rad": np.asarray(heading, float),
        "kappa_1_per_m": np.asarray(kappa, float),
        "z_m": zero if z is None else np.asarray(z, float),
        "grade": zero if grade is None else np.asarray(grade, float),
        "kappa_v_1_per_m": zero,
        "bank_rad": zero if bank is None else np.asarray(bank, float),
        "twist_rad_per_m": zero,
        "left_m": zero + half,
        "right_m": zero + half,
    }


def ring(radius=100.0, n=628):
    """A clockwise circle (the lapsim's curvature +1/R), its stations evenly
    spaced by arc length (the chord is shorter: station h is the arc)."""
    a = -np.arange(n) * (2 * np.pi / n)  # clockwise from the east
    x, y = radius * np.cos(a), radius * np.sin(a)
    heading = a - np.pi / 2
    c = _columns(x, y, heading, np.full(n, 1.0 / radius))
    c["s_m"] = np.arange(n) * (2 * np.pi * radius / n)
    return spth.SurveyTrack.from_columns(c), radius


def straight(n=400, bank=0.0, grade=0.0):
    x = np.arange(n, dtype=float)
    y = np.zeros(n)
    z = grade * x
    c = _columns(
        x, y, np.zeros(n), np.zeros(n), z=z, grade=np.full(n, grade), bank=np.full(n, bank)
    )
    return spth.SurveyTrack.from_columns(c, closed=False)


class TestRing:
    def test_reference_is_the_circle(self):
        tr, r0 = ring()
        s = np.linspace(0, tr.length_m, 5001)[:-1]
        ref = tr.reference(s)
        assert np.max(np.abs(np.hypot(ref["x"], ref["y"]) - r0)) < 1e-6
        assert np.max(np.abs(ref["kappa"] - 1 / r0)) < 1e-12

    @pytest.mark.parametrize("d", [-6.0, -2.5, 0.0, 3.0, 7.0])
    def test_constant_offset(self, d):
        tr, r0 = ring()
        s = np.linspace(0, tr.length_m, 2001)
        p = tr.path(s, d)
        # clockwise: the left is outside; an offset curve of a circle is a circle
        assert np.max(np.abs(np.hypot(p.x, p.y) - (r0 + d))) < 1e-6
        # the identity kappa = kappa_c / (1 - kappa_m d), kappa_m = -kappa_c
        k_c = 1 / r0
        assert np.max(np.abs(p.kappa - k_c / (1 + k_c * d))) < 1e-10
        assert p.sigma[-1] == pytest.approx(2 * np.pi * (r0 + d) * s[-1] / tr.length_m, rel=1e-9)
        assert np.allclose(p.to_left_edge, 7.0 - d) and np.allclose(p.to_right_edge, 7.0 + d)
        # kappa as kappa_heat reads it (over 10 m) is the same on a circle
        k10 = p.curvature_over(10.0)
        assert np.max(np.abs(k10[200:-200] - 1 / (r0 + d))) < 1e-8

    def test_locate_is_the_inverse(self):
        tr, _ = ring()
        rng = np.random.default_rng(1)
        s = rng.uniform(0, tr.length_m, 300)
        d = rng.uniform(-7, 7, 300)
        p = tr.path(np.sort(s), d, d1=0.0, d2=0.0)
        s2, d2 = tr.locate(p.x, p.y)
        ds = (s2 - p.s + tr.length_m / 2) % tr.length_m - tr.length_m / 2
        assert np.max(np.abs(ds)) < 1e-6 and np.max(np.abs(d2 - p.d)) < 1e-6

    def test_wraps_round_the_lap(self):
        tr, _ = ring()
        a, b = tr.reference(np.array([0.3])), tr.reference(np.array([0.3 + tr.length_m]))
        assert a["x"] == pytest.approx(b["x"], abs=1e-9)
        assert b["heading"] - a["heading"] == pytest.approx(-2 * np.pi, abs=1e-9)


class TestStraight:
    def test_a_sine_line(self):
        tr = straight()
        s = np.linspace(10, 380, 3701)
        amp, lam = 2.0, 80.0
        w = 2 * np.pi / lam
        d = amp * np.sin(w * s)
        d1 = amp * w * np.cos(w * s)
        d2 = -amp * w * w * np.sin(w * s)
        p = tr.path(s, d, d1=d1, d2=d2)
        # y = d(x): the mathematical curvature is d''/(1+d'^2)^1.5, lapsim's the opposite
        k = -d2 / (1 + d1**2) ** 1.5
        assert np.max(np.abs(p.kappa - k)) < 1e-12
        assert np.allclose(p.y, d) and np.allclose(p.x, s)
        # with d's differences in place of the derivatives
        q = tr.path(s, d)
        assert np.max(np.abs(q.kappa - k)[2:-2]) < 1e-5

    def test_height_grade_and_bank(self):
        tr = straight(bank=0.04, grade=0.02)
        s = np.linspace(10, 380, 371)
        p = tr.path(s, 3.0)
        assert np.allclose(p.z, 0.02 * s + np.tan(0.04) * 3.0)
        assert np.allclose(p.grade, 0.02) and np.allclose(p.kappa_v, 0.0, atol=1e-12)
        assert np.allclose(p.bank, 0.04)
        # a line crossing the road climbs the bank: d' = 0.1
        q = tr.path(s, 3.0 + 0.1 * (s - s[0]), d1=0.1, d2=0.0)
        w = np.hypot(1.0, 0.1)
        assert np.allclose(q.grade, (0.02 + np.tan(0.04) * 0.1) / w)
        assert np.allclose(q.stretch, w)

    def test_open_line_is_clamped(self):
        tr = straight()
        s, d = tr.locate(np.array([-5.0, 500.0]), np.array([1.0, -1.0]))
        assert s[0] == pytest.approx(0.0) and s[1] == pytest.approx(tr.length_m)


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
class TestCommittedTable:
    @pytest.fixture(scope="class")
    def track(self):
        return spth.SurveyTrack.load()

    def test_stations_are_reproduced(self, track):
        r = track.reference(track.s)
        # s_m is written to the micrometre, so a station is found to about that
        assert np.max(np.hypot(r["x"] - track.x, r["y"] - track.y)) < 1e-5
        assert np.max(np.abs(r["heading"] - track.heading)) < 1e-7
        # continuous between stations: either side of each station
        e = 1e-7
        a, b = track.reference(track.s[1:-1] - e), track.reference(track.s[1:-1] + e)
        assert np.max(np.hypot(a["x"] - b["x"], a["y"] - b["y"])) < 1e-6
        assert np.max(np.abs(a["heading"] - b["heading"])) < 1e-6

    def test_limits_and_types_everywhere(self, track):
        p = track.path(track.s, 0.0)
        for side in ("left", "right"):
            types = getattr(p, f"{side}_limit_type")
            assert set(types) <= {"paint", "kerb", "island", "merge", "mouth"}
            assert np.all(getattr(p, f"to_{side}_limit") >= getattr(p, f"to_{side}_edge"))

    @pytest.mark.skipif(not TRACK.exists(), reason="the committed track is not in this checkout")
    def test_the_tracks_line_through_it(self, track):
        """The committed track's reference line (data/lapsim/tracks/fuji_gp.json)
        as a line on the survey: its curvature read as kappa_heat is read."""
        from motorsports_data_notebook.tire_model.lapsim import survey as sv
        from motorsports_data_notebook.tire_model.lapsim import survey_line as sl

        tj = json.loads(TRACK.read_text())
        e, n = (np.asarray(v, float) for v in sv.b2_line(tj))
        kh = np.asarray(tj["kappa_heat_1_per_m"], float)
        m = len(e)
        hb = float(np.hypot(np.diff(np.r_[e, e[:1]]), np.diff(np.r_[n, n[:1]])).mean())
        th, kb = sl.station_geometry(e, n, hb, closed=True)
        line = spth.SurveyTrack.from_columns(_columns(e, n, th, kb) | {"s_m": np.arange(m) * hb})
        step = 0.25
        rb = line.reference(np.arange(0, line.length_m, step))
        s, d = track.locate(rb["x"], rb["y"])
        su = spth.unwrap_s(s, track.length_m)
        p = track.path(su, d)
        assert np.max(np.hypot(p.x - rb["x"], p.y - rb["y"])) < 1e-6
        sig, lap = p.sigma, p.sigma[-1] + step
        turns = round((p.heading[-1] - p.heading[0]) / (2 * np.pi)) * 2 * np.pi
        se = np.r_[sig - lap, sig, sig + lap]
        he = np.r_[p.heading - turns, p.heading, p.heading + turns]
        # each node at its own distance along the path: they are not evenly
        # spaced along it, and even steps shift them by tenths of a metre
        nodes = np.interp(np.arange(m) * hb, np.arange(len(sig)) * step, sig)
        k10 = -(np.interp(nodes + 5, se, he) - np.interp(nodes - 5, se, he)) / 10.0
        assert np.sqrt(np.mean((k10 - kh) ** 2)) < 1e-4

    @pytest.mark.skipif(not PIT.exists(), reason="the committed pit table is not in this checkout")
    def test_the_pit_lane_is_open(self):
        pit = spth.SurveyTrack.load(PIT)
        assert not pit.closed
        assert pit.length_m == pytest.approx(pit.s[-1])
        p = pit.path(pit.s, 0.0)
        assert np.all(np.isfinite(p.z)) and np.all(np.isfinite(p.bank))


class TestTumExport:
    def test_ring(self):
        tr, r0 = ring()
        text = spth.tum_track(tr, every=2)
        rows = [r for r in text.splitlines() if not r.startswith("#")]
        assert text.splitlines()[-len(rows) - 1] == "# x_m,y_m,w_tr_right_m,w_tr_left_m"
        data = np.array([[float(v) for v in r.split(",")] for r in rows])
        assert len(data) == len(tr.s) // 2
        assert np.allclose(np.hypot(data[:, 0], data[:, 1]), r0, atol=1e-4)
        assert np.allclose(data[:, 2:], 7.0)  # no limits given: the edges
        with pytest.raises(ValueError):
            spth.tum_track(tr, bounds="kerb")

    @pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
    def test_committed_table_carries_the_attribution(self):
        text = spth.tum_track(spth.SurveyTrack.load())
        assert "VIRTUAL SHIZUOKA" in text and "CC BY 4.0" in text
