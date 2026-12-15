"""The surveyed Fuji GP pit lane (survey_pit): the open walk, the working
lane, the lines across and the committed table, without the network or the
raw tiles."""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp

DATA = Path(__file__).resolve().parents[3] / "data" / "lapsim" / "survey"
TABLE = DATA / "fuji_gp.csv"
PIT_TABLE = DATA / "fuji_gp_pit.csv"


class TestOpenLines:
    def test_resample_and_smooth(self):
        e, n, s = sp.resample_open(np.array([0.0, 3.0, 3.0]), np.array([0.0, 0.0, 4.0]), 1.0)
        assert s[-1] == pytest.approx(7.0) and len(s) == 8
        assert (e[0], n[0], e[-1], n[-1]) == (0.0, 0.0, 3.0, 4.0)
        a = np.arange(10.0)
        m = sp.moving_mean_open(a, 2)
        assert m[0] == pytest.approx(1.0) and m[5] == pytest.approx(5.0)
        assert m[-1] == pytest.approx(8.0)  # the window cut at the end
        g = sp.grade_open(0.02 * np.arange(50.0), 1.0, 5.0)
        assert np.allclose(g, 0.02)

    def test_runs_in_order(self):
        mask = np.array([True, True, False, True, False, True])
        assert sp.open_runs(mask) == [(0, 2), (3, 4), (5, 6)]
        assert sp.open_runs(np.zeros(3, bool)) == []

    def test_joins_from_the_mouths(self):
        mouths = [
            {"side": "right", "s_from_m": 514.3, "s_to_m": 533.3, "reason": "x (start)"},
            {"side": "right", "s_from_m": 4347.2, "s_to_m": 4363.1, "reason": "x (end)"},
            {"side": "left", "s_from_m": 10.0, "s_to_m": 12.0, "reason": "x (end)"},
        ]
        entry, exit_ = sp.joins_from_mouths(mouths)
        assert (entry.name, entry.track_s_from_m, entry.track_s_to_m) == ("entry", 4347.2, 4363.1)
        assert (exit_.name, exit_.track_s_from_m) == ("exit", 514.3)
        with pytest.raises(ValueError):
            sp.joins_from_mouths(mouths[:1])


# ------------------------------------------------------------- a straight lane


def _lane_raster() -> sv.Raster:
    """A straight lane eastward along north = 0 from east 0 to 200: the left
    edge line at north 2.5 (0.25 m), a strip of asphalt, then a pit wall (no
    ground return, north 3.5-6) and grass; the line between the fast lane
    and the working lane at north -2.5, the working lane to north -12, a
    building beyond it (no return, -12 to -18) and grass. A line across the
    lane, 0.4 m wide, at east 100."""
    cell = 0.5
    east = np.arange(-20.0, 220.0, cell) + cell / 2
    north = np.arange(30.0, -30.0, -cell) - cell / 2
    ee, nn = np.meshgrid(east, north)
    v = np.full(ee.shape, 2000.0)  # grass
    v[(nn > -12.0) & (nn < 3.5)] = 450.0  # asphalt and the working lane
    v[(nn >= 2.5) & (nn < 3.0)] = 2200.0  # the left edge line
    v[(nn > -3.0) & (nn <= -2.5)] = 2200.0  # the fast / working lane line
    v[(nn >= 3.5) & (nn < 6.0)] = np.nan  # the wall
    v[(nn <= -12.0) & (nn > -18.0)] = np.nan  # the garages
    v[(ee >= 99.75) & (ee < 100.25) & (nn > -2.5) & (nn < 2.5)] = 2200.0
    rng = np.random.default_rng(4)
    v = v * rng.lognormal(0.0, 0.05, v.shape)
    return sv.Raster(v, float(east[0] - cell / 2), float(north[0] + cell / 2), cell)


@pytest.fixture(scope="module")
def lane():
    ras = _lane_raster()
    e = np.arange(0.0, 200.0, 1.0)
    return ras, sp.walk_lane(ras, e, np.zeros(len(e)))


class TestStraightLane:
    def test_the_walk_finds_both_lines(self, lane):
        _, lw = lane
        w = lw.walk
        mid = slice(20, 180)
        assert np.median(w.left[mid]) == pytest.approx(2.5, abs=0.2)
        assert np.median(w.right[mid]) == pytest.approx(2.5, abs=0.2)
        assert np.ptp(w.left[mid]) < 0.3 and np.ptp(w.right[mid]) < 0.3

    def test_the_working_lane_and_the_wall(self, lane):
        _, lw = lane
        mid = slice(20, 180)
        # the garages' front: the band of no return, 12 m right of the line
        assert np.nanmedian(lw.apron[mid]) == pytest.approx(12.0, abs=0.4)
        assert np.isfinite(lw.apron[mid]).all()
        assert lw.wall_left[mid].all()

    def test_no_working_lane_without_a_wall_or_a_building(self):
        o = np.arange(-20.0, 20.0 + 1e-9, 0.25)
        row = np.where(np.abs(o) < 8.0, 450.0, 2000.0)
        prof = np.tile(row, (60, 1))
        apron, wall, filled = sp.apron_edges(prof, o, np.full(60, 2.5), np.full(60, 2.5))
        assert np.isnan(apron).all() and not wall.any() and not filled.any()

    def test_the_line_across(self, lane):
        ras, lw = lane
        e = np.arange(10.0, 190.0, 1.0)
        cols = {
            "s_m": e - 10.0,
            "x_m": e,
            "y_m": np.zeros(len(e)),
            "left_m": np.full(len(e), 2.5),
            "right_m": np.full(len(e), 12.0),
            "lane_line_m": np.full(len(e), 2.5),
        }
        found = sp.cross_lines(ras, cols)
        assert len(found) == 1
        assert found[0]["s_m"] == pytest.approx(90.0, abs=0.3)
        assert found[0]["width_m"] <= sp.CROSS_WIDTH_M


# ------------------------------------------------------------- the committed table


@pytest.mark.skipif(
    not (PIT_TABLE.exists() and TABLE.exists()), reason="the committed tables are not here"
)
class TestCommittedPitTable:
    @pytest.fixture
    def pit(self):
        return sp.read_pit_table(PIT_TABLE)

    @pytest.fixture
    def track(self):
        return sv.read_table(TABLE)

    def test_attribution_and_columns(self, pit):
        head = PIT_TABLE.read_text(encoding="utf-8").splitlines()[0]
        assert "VIRTUAL SHIZUOKA" in head and "CC BY 4.0" in head
        assert "OpenStreetMap" in head and str(sp.PIT_OSM_WAY) in head
        assert list(pit) == list(sp.PIT_TABLE_COLUMNS)
        assert sp.default_pit_table_path() == PIT_TABLE

    def test_stations_length_and_width(self, pit):
        s = pit["s_m"]
        assert s[0] == 0.0 and np.all(np.abs(np.diff(s) - 1.0) < 0.05)
        assert s[-1] == pytest.approx(751.9, abs=1.0)
        joined = pit["left_join"] > 0
        w = pit["width_m"][~joined]
        assert 3.8 < w.min() < 4.3 and 16.5 < w.max() < 18.0
        assert np.allclose(pit["left_m"] + pit["right_m"], pit["width_m"], atol=2e-3)
        # the centre line is inside the lane outside the mouths
        assert (pit["left_m"][~joined] > 0.3).all() and (pit["right_m"][~joined] > 0.3).all()
        # the lane starts and ends with no width, at the mouths' outer ends
        assert pit["width_m"][0] == pytest.approx(0.0, abs=1e-3)
        assert pit["width_m"][-1] == pytest.approx(0.0, abs=1e-3)

    def test_the_joins_are_the_mouths(self, pit, track):
        runs = sp.open_runs(pit["left_join"] > 0)
        assert len(runs) == 2 and runs[0][0] == 0 and runs[1][1] == len(pit["s_m"])
        (a0, b0), (a1, b1) = runs
        js = pit["join_track_s_m"]
        assert (js[a0], js[b0 - 1]) == pytest.approx((4347.2, 4363.1), abs=1.0)
        assert (js[a1], js[b1 - 1]) == pytest.approx((519.2, 538.3), abs=1.0)
        # across each mouth the lane's left edge lies on the track's right edge, and
        # the right edge starts and ends on it
        rx, ry = track["right_x_m"], track["right_y_m"]
        for xs, ys in (
            (pit["left_x_m"][a0:b0], pit["left_y_m"][a0:b0]),
            (pit["left_x_m"][a1:b1], pit["left_y_m"][a1:b1]),
            (pit["right_x_m"][[0, -1]], pit["right_y_m"][[0, -1]]),
        ):
            _, d = sv.project_closed(rx, ry, xs, ys)
            assert np.abs(d).max() < 0.05
        # at the track's height there (each surface a plane across its station)
        zl = pit["z_m"] + pit["cross_slope"] * pit["left_m"]
        zr = track["z_m"] - track["cross_slope"] * track["right_m"]
        for a, b in runs:
            k = np.arange(a, b)
            assert np.abs(zl[k] - np.interp(js[k], track["s_m"], zr)).max() < 0.06

    def test_the_lines_across(self, pit, track):
        k = np.flatnonzero(pit["line_kind"] > 0)
        assert pit["line_kind"][k].tolist() == [sp.LINE_ENTRY, sp.LINE_CONTROL, sp.LINE_EXIT]
        assert pit["line_s_m"][k] == pytest.approx([170.6, 207.2, 657.4], abs=1.0)
        # the control line is the line across the track carried across the lane
        lap = track["s_m"][-1] + 1.0
        sf = (sp.SF_TRACK_S_M) % lap
        assert pit["track_s_m"][k[1]] == pytest.approx(sf, abs=sp.CONTROL_TOL_M)

    def test_the_working_lane(self, pit):
        s = pit["s_m"]
        work = pit["working_lane"] > 0
        runs = sp.open_runs(work)
        assert len(runs) == 1
        assert (s[runs[0][0]], s[runs[0][1] - 1]) == pytest.approx((188.0, 648.0), abs=3.0)
        line = pit["lane_line_m"]
        assert np.isfinite(line[work]).all() and np.isnan(line[~work]).all()
        # the line between the lanes is between the edges, the fast lane 3-5 m wide
        fast = pit["left_m"][work] + line[work]
        assert (line[work] < pit["right_m"][work]).all()
        assert 3.0 < np.median(fast) < 5.0
        # a pit wall beside the fast lane along the garages
        assert (pit["left_wall"][work] > 0).mean() > 0.95
        assert not (pit["covered"] > 0).any()

    def test_profile(self, pit):
        assert np.abs(np.diff(pit["z_m"])).max() < 0.1
        assert np.abs(pit["grade"]).max() < 0.05
        assert np.abs(pit["cross_slope"]).max() < 0.06
        lat, lon = sv.jpc_to_latlon(pit["x_m"], pit["y_m"])
        assert np.abs(lat - pit["lat"]).max() < 1e-7 and np.abs(lon - pit["lon"]).max() < 1e-7
