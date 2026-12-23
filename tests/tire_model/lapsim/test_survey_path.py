from __future__ import annotations

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey_path as spth

REPO = Path(__file__).resolve().parents[3]
TABLE = REPO / "data" / "lapsim" / "survey" / "fuji_gp.csv"
PIT = REPO / "data" / "lapsim" / "survey" / "fuji_gp_pit.csv"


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


def place(track, s, d):
    """East, north and height of the points ``(s, d)`` of a table's road."""
    r = track.reference(s)
    x, y = r["x"] - np.sin(r["heading"]) * d, r["y"] + np.cos(r["heading"]) * d
    return x, y, r["z"] + r["cross"] * d


class TestRing:
    def test_reference_is_the_circle(self):
        tr, r0 = ring()
        s = np.linspace(0, tr.length_m, 5001)[:-1]
        ref = tr.reference(s)
        assert np.max(np.abs(np.hypot(ref["x"], ref["y"]) - r0)) < 1e-6
        assert np.max(np.abs(ref["kappa"] - 1 / r0)) < 1e-12

    def test_wraps_round_the_lap(self):
        tr, _ = ring()
        a, b = tr.reference(np.array([0.3])), tr.reference(np.array([0.3 + tr.length_m]))
        assert a["x"] == pytest.approx(b["x"], abs=1e-9)
        assert b["heading"] - a["heading"] == pytest.approx(-2 * np.pi, abs=1e-9)


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
class TestCommittedTable:
    @pytest.fixture(scope="class")
    def track(self):
        return spth.SurveyTrack.load()

    def test_stations_are_reproduced(self, track):
        r = track.reference(track.s)
        assert np.max(np.hypot(r["x"] - track.x, r["y"] - track.y)) < 1e-5
        assert np.max(np.abs(r["heading"] - track.heading)) < 1e-7
        e = 1e-7
        a, b = track.reference(track.s[1:-1] - e), track.reference(track.s[1:-1] + e)
        assert np.max(np.hypot(a["x"] - b["x"], a["y"] - b["y"])) < 1e-6
        assert np.max(np.abs(a["heading"] - b["heading"])) < 1e-6

    def test_limits_and_types_everywhere(self, track):
        for side in ("left", "right"):
            types = getattr(track, f"{side}_limit_type")
            assert set(types) <= {"paint", "kerb", "island", "merge", "mouth"}
            assert np.all(getattr(track, f"{side}_limit_m") >= getattr(track, f"{side}_m"))

    @pytest.mark.skipif(not PIT.exists(), reason="the committed pit table is not in this checkout")
    def test_the_pit_lane_is_open(self):
        pit = spth.SurveyTrack.load(PIT)
        assert not pit.closed
        assert pit.length_m == pytest.approx(pit.s[-1])
        assert np.all(np.isfinite(pit.z)) and np.all(np.isfinite(pit.bank))
