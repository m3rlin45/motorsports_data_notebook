"""Okayama's pit lane (survey_okayama_pit and what it added to survey_pit
and survey_okayama): the seed kept off the track, the joins along the lane,
the cells with no ground return, the photo's sections averaged along an
open line, the lines across, and the committed table, without the network
or the raw tiles."""

from __future__ import annotations

from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_okayama as so
from motorsports_data_notebook.tire_model.lapsim import survey_okayama_pit as sop
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

DATA = Path(__file__).resolve().parents[3] / "data" / "lapsim" / "survey"
TABLE = DATA / "okayama_gp.csv"
PIT_TABLE = DATA / "okayama_gp_pit.csv"

R = 100.0
HALF = 7.0


def _ring_track(radius: float = R, half: float = HALF) -> dict[str, np.ndarray]:
    """A ring track about the origin, driven clockwise (its right side
    inside), a station every metre, 7 m each side."""
    lap = 2 * np.pi * radius
    s = np.arange(0.0, np.floor(lap))
    a = -s / radius
    x, y = radius * np.cos(a), radius * np.sin(a)
    head = np.arctan2(-np.cos(s / radius), -np.sin(s / radius))
    return {
        "s_m": s,
        "x_m": x,
        "y_m": y,
        "heading_rad": head,
        "left_m": np.full(len(s), half),
        "right_m": np.full(len(s), half),
        "right_x_m": (radius - half) * np.cos(a),
        "right_y_m": (radius - half) * np.sin(a),
    }


def _at(r: float, s: np.ndarray, radius: float = R) -> tuple[np.ndarray, np.ndarray]:
    a = -np.asarray(s, float) / radius
    return r * np.cos(a), r * np.sin(a)


class TestSeedAndJoins:
    def test_joins_from_the_mouths(self):
        mouths = [
            {
                "side": "right",
                "s_from_m": 79.3,
                "s_to_m": 91.3,
                "reason": "lane mouth closed (start)",
            },
            {"side": "right", "s_from_m": 98.3, "s_to_m": 109.3, "reason": "no edge beyond"},
        ]
        entry, exit_ = sop.joins(mouths)
        assert (entry.track_s_from_m, entry.track_s_to_m) == sop.ENTRY_TRACK_S_M
        # the exit is the track survey's lane mouth, as at Fuji
        assert (exit_.track_s_from_m, exit_.track_s_to_m) == (79.3, 91.3)
        with pytest.raises(ValueError):
            sop.joins(mouths[1:])

    def test_the_seed_is_moved_off_the_track(self):
        cols = _ring_track()
        s = np.arange(10.0, 200.0)
        # on the track's centre line for s < 100, 12 m inside it after
        r = np.where(s < 100.0, R, R - 12.0)
        e, n = sop.off_the_track(*_at_r(r, s), cols)
        rr = np.hypot(e, n)
        far = R - HALF - sop.SEED_OFF_M
        k, _ = sv.project_closed(cols["x_m"], cols["y_m"], e, n)
        # (the seed's smoothing pulls an arc of radius 100 m in by about 9 cm)
        early = k < 90.0
        assert np.all(np.abs(rr[early][5:] - far) < 0.15)
        late = k > 110.0
        assert np.all(np.abs(rr[late][:-5] - (R - 12.0)) < 0.15)
        # a seed already off the track comes back as it was
        e2, n2 = _at(R - 12.0, s)
        b = sop.off_the_track(e2, n2, cols)
        assert b[0] is e2 and b[1] is n2

    def test_join_crossings(self):
        cols = _ring_track()
        s = np.arange(60.0, 240.0)
        e, n = _at(R - 12.0, s)
        # the normal to the left of a clockwise walk: outward
        nx, ny = np.cos(-s / R), np.sin(-s / R)
        t = sp.join_crossings(cols, (sp.Join("j", 120.0, 160.0),), e, n, nx, ny)
        inside = (s > 121.0) & (s < 159.0)
        assert np.allclose(t[inside], 5.0, atol=0.01)
        far = (s < 120.0 - sp.JOIN_REACH_M - 1) | (s > 160.0 + sp.JOIN_REACH_M + 1)
        assert np.isnan(t[far]).all()


def _at_r(r: np.ndarray, s: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    a = -np.asarray(s, float) / R
    return r * np.cos(a), r * np.sin(a)


class TestNoReturn:
    def _grid(self):
        flag = np.ones((20, 40), np.int16)
        flag[5:9, 10:30] = 0  # a roof: north 5.5-7.5, east 5-15
        flag[15, 3] = 0  # one empty cell on open ground
        flag[0, 0] = so.FLAG_NONE
        z = np.zeros(flag.shape, np.float32)
        return sop.NoReturn(sv.Raster(z, 0.0, 10.0, 0.5), flag)

    def test_sample(self):
        nr = self._grid()
        # cell (row 6, col 12): east 6.0-6.5, north 6.5-7.0
        got = nr.sample(np.array([6.2, 1.7, 0.1, -5.0, 6.2]), np.array([6.7, 2.3, 9.9, 6.7, 6.7]))
        assert got.tolist() == [True, True, False, False, True]

    def test_long_runs(self):
        m = np.array([[1, 1, 0, 1, 1, 1, 0, 1], [0, 0, 0, 0, 0, 0, 0, 0]], bool)
        out = sop._long_runs(m, 3)
        assert out[0].tolist() == [False, False, False, True, True, True, False, False]
        assert not out[1].any()

    def test_covered(self):
        nr = self._grid()
        cov = sop.covered_by(nr)
        # sections every 0.5 m along north 7 (under the roof from east 5 to 15)
        e = np.arange(0.25, 20.0, 0.5)
        off = np.linspace(-0.5, 0.5, 5)
        pe, pn = e[:, None] + 0 * off[None, :], 7.0 + off[None, :] + 0 * e[:, None]
        got = cov(pe, pn)
        assert got[(e > 5.5) & (e < 14.5)].all() and not got[(e < 4.5) | (e > 15.5)].any()

    def test_blocked_cells(self):
        nr = self._grid()
        # the line eastward along north 4; left (north) is the roof's side
        e = np.array([6.0, 12.0, 32.0])
        offsets = np.arange(-6.0, 6.0 + 1e-9, 0.25)
        lum = np.full((3, len(offsets)), 100.0)
        lum[0, offsets < -3.0] = 200.0  # a bright roof right of the line
        prof = SimpleNamespace(
            lum=lum,
            asphalt=SimpleNamespace(y=np.full(3, 100.0)),
            last=(e, np.full(3, 4.0), np.ones(3), np.zeros(3)),
        )
        got = sop.blocked_cells(nr, prof)(np.zeros_like(lum), offsets)  # type: ignore[arg-type]
        left_roof = (offsets > 1.6) & (offsets < 3.4)  # north 5.5-7.5
        assert got[0, left_roof].all() and got[1, left_roof].all()
        assert not got[2, offsets > 0].any()  # east 32: beyond the roof
        assert got[0, offsets < -3.0].all() and not got[0, (offsets < 0) & (offsets > -3.0)].any()
        assert not got[1, offsets < 0].any()


def _photo(dash: bool = True, cell: float = 0.25) -> sv.Ortho:
    """Grey asphalt eastward along north 0 from east 0 to 100, grass beyond
    north ±6, and a dashed white line along north 3 (0.25 m wide; 1 m painted,
    1 m not)."""
    e = (np.arange(0, int(110 / cell)) + 0.5) * cell - 5.0
    n = 10.0 - (np.arange(0, int(20 / cell)) + 0.5) * cell
    ee, nn = np.meshgrid(e, n)
    img = np.empty(ee.shape + (3,))
    img[:] = (95.0, 98.0, 100.0)
    img[np.abs(nn) > 6.0] = (95.0, 125.0, 70.0)
    paint = (nn > 2.875) & (nn <= 3.125)
    if dash:
        paint &= np.floor(ee) % 2 == 0
    img[paint] = (225.0, 225.0, 222.0)
    img += np.random.default_rng(3).normal(0, 3.0, img.shape)
    return sv.Ortho(np.clip(img, 0, 255).astype(np.uint8), -5.0, 10.0, cell)


class TestProfiler:
    def test_along_averaging_sees_a_dashed_line_everywhere(self):
        ortho = _photo()
        e = np.arange(10.5, 90.0, 1.0)  # each station mid-dash or mid-gap
        z = np.zeros(len(e))
        offsets = np.arange(-8.0, 8.0 + 1e-9, 0.25)
        at3 = np.argmin(np.abs(offsets - 3.0))
        one = so.OrthoProfiler(ortho, closed=False)
        p1, _ = one(e, z, np.ones(len(e)), z, offsets)
        avg = so.OrthoProfiler(ortho, along_m=1.0, ref_half_m=2.0, closed=False)
        p2, _ = avg(e, z, np.ones(len(e)), z, offsets)
        gap = np.floor(e) % 2 == 1
        assert np.median(p1[gap, at3]) < 1.5  # a section in a gap shows no line
        assert np.all(p2[:, at3] > 3.0)  # averaged along, every section does
        assert avg.last is not None and avg.lum is not None and avg.lum.shape == p2.shape

    def test_the_asphalt_on_an_open_line(self):
        m, ra = 40, so.REF_ALONG
        offsets = np.arange(-2.0, 2.0 + 1e-9, 0.25)
        rgb = np.empty((m, len(offsets), 3))
        rgb[:] = (100.0, 100.0, 100.0)
        rgb[1 : ra + 1] = (220.0, 220.0, 220.0)
        rgb[m - ra :] = (220.0, 220.0, 220.0)
        closed = so.asphalt_reference(rgb, offsets, closed=True)
        open_ = so.asphalt_reference(rgb, offsets, closed=False)
        # the first station: on a lap it sees the last rows, on an open line not
        assert closed.y[0] > open_.y[0] + 20.0
        assert open_.y[0] == pytest.approx(100.0, abs=1.0)


class TestGrass:
    def test_a_station_on_grass_takes_its_neighbours_asphalt(self):
        b = np.array([22.0, 21.0, 12.0, 11.0, np.nan, 10.0, 20.5])
        asp = so.Asphalt(np.arange(7.0), np.zeros(7), b, np.ones(7))
        got = asp.without_grass(sop.GRASS_B_MIN)
        assert got.y.tolist() == [2.0, 2.0, 2.0, 3.0, 3.0, 5.0, 5.0]
        assert np.all(got.b < sop.GRASS_B_MIN)
        # none on grass, or all: as read
        clean = so.Asphalt(np.arange(3.0), np.zeros(3), np.array([8.0, 9.0, 21.0]), np.ones(3))
        assert clean.without_grass(30.0) is clean and clean.without_grass(5.0) is clean


class TestLinesAcross:
    def test_a_faint_line_needs_the_lower_ratio(self):
        class Faint:
            def sample(self, east, north):
                east = np.asarray(east, float)
                return np.where(np.abs(east - 100.0) < 0.15, 125.0, 100.0) + 0 * np.asarray(north)

        e = np.arange(10.0, 190.0, 1.0)
        cols = {
            "s_m": e - 10.0,
            "x_m": e,
            "y_m": np.zeros(len(e)),
            "left_m": np.full(len(e), 2.5),
            "right_m": np.full(len(e), 2.5),
            "lane_line_m": np.full(len(e), np.nan),
        }
        assert sp.cross_lines(Faint(), cols) == []
        found = sp.cross_lines(Faint(), cols, ratio_min=sop.CROSS_RATIO)
        assert len(found) == 1 and found[0]["s_m"] == pytest.approx(90.0, abs=0.3)

    def test_score_against_the_list(self):
        found = [
            {"s_m": 50.0, "track_s_m": ts + 0.4, "name": "x"} for ts, _ in sop.LINES_BY_EYE[1:]
        ] + [{"s_m": 99.0, "track_s_m": 3500.0, "name": "x"}]
        pit = SimpleNamespace(
            meta={"lines": found, "track_length_m": 3695.0},
            columns={"track_s_m": np.array([3066.5, 3067.5]), "left_join": np.array([1.0, 1.0])},
        )
        got = sop.score_lines(pit)  # type: ignore[arg-type]
        assert got["missed"] == 0  # the first, on the join, is not looked for
        assert got["rows"][0]["note"] and len(got["false"]) == 1
        assert all(r["off (m)"] == pytest.approx(0.4) for r in got["rows"][1:])


def _garage_shadow_fixture():
    s = np.arange(350.1, 632.0)
    shadow = (s >= 586.0) & (s <= 601.5)
    right = np.where(shadow, 6.2, 7.4)
    columns = {
        "s_m": s,
        "x_m": s.copy(),
        "y_m": np.zeros_like(s),
        "heading_rad": np.zeros_like(s),
        "right_x_m": s.copy(),
        "right_y_m": -right,
        "left_m": np.full_like(s, 3.0),
        "right_m": right,
        "width_m": 3.0 + right,
        "working_lane": np.ones(len(s), dtype=int),
        "right_bridged": np.zeros(len(s), dtype=int),
        "left_join": np.zeros(len(s), dtype=int),
        "covered": np.zeros(len(s), dtype=int),
        "line_s_m": np.full_like(s, np.nan),
        "line_kind": np.zeros(len(s), dtype=int),
    }
    return SimpleNamespace(columns=columns, meta={"bridges": {"right": []}}), shadow


def _garage_shadow_photo(bright_roof: bool):
    cell = so.ORTHO_CELL_M
    east0, north1 = 348.0, 3.0
    ee = east0 + (np.arange(1144) + 0.5) * cell
    out = -north1 + (np.arange(100) + 0.5) * cell
    # A thin painted band is brighter than the eave. At s 587–591 the
    # actual eave is hidden in the image, so the straight fit must carry it.
    roof = (out[:, None] >= 7.5) & ((ee < 587.0) | (ee > 591.0))
    paint = ((out >= 4.7) & (out <= 5.2))[:, None]
    y = np.where(paint, 220, np.where(roof & bright_roof, 190, 110))
    return sv.Ortho(np.repeat(y[..., None], 3, axis=2).astype(np.uint8), east0, north1, cell)


def test_garage_eave_bridges_shadow_on_the_original_normals():
    pit, shadow = _garage_shadow_fixture()
    old = {key: value.copy() for key, value in pit.columns.items()}
    sop.correct_garage_shadow(pit, _garage_shadow_photo(bright_roof=True))
    c = pit.columns
    assert "garage_shadow" in pit.meta
    assert np.array_equal(c["right_m"][~shadow], old["right_m"][~shadow])
    assert np.all(np.abs(c["right_m"][shadow] - 7.5) < 0.40)
    # A clearly visible eave in the transition agrees with its neighbor
    # inside the window even when the old edge is displaced.
    full, transition = np.searchsorted(c["s_m"], [600.0, 601.0])
    assert c["right_m"][transition] == pytest.approx(c["right_m"][full])
    inferred = c["right_bridged"] > 0
    assert inferred[shadow].any() and (~inferred[shadow]).any()
    assert not inferred[~shadow].any()
    assert pit.meta["bridges"]["right"]
    assert np.allclose(c["right_x_m"], old["x_m"])
    assert np.allclose(c["right_y_m"], -c["right_m"])
    assert np.allclose(c["width_m"], c["left_m"] + c["right_m"])
    for key in ("s_m", "x_m", "y_m", "heading_rad", "left_m"):
        assert np.array_equal(c[key], old[key])


def test_garage_shadow_keeps_original_edge_without_coherent_roof_evidence():
    pit, _ = _garage_shadow_fixture()
    old = pit.columns["right_m"].copy()
    sop.correct_garage_shadow(pit, _garage_shadow_photo(bright_roof=False))
    assert "garage_shadow" not in pit.meta
    assert np.array_equal(pit.columns["right_m"], old)
    assert not pit.columns["right_bridged"].any()


# ------------------------------------------------------------- the committed table


@pytest.mark.skipif(
    not (PIT_TABLE.exists() and TABLE.exists()), reason="the committed tables are not here"
)
class TestCommittedPitTable:
    @pytest.fixture
    def pit(self):
        return sp.read_pit_table(PIT_TABLE)

    def test_header_and_columns(self, pit):
        head = PIT_TABLE.read_text(encoding="utf-8").splitlines()
        assert "OpenStreetMap" in head[0] and str(sop.PIT_OSM_WAY) in head[0]
        assert str(sp.PIT_OSM_WAY) not in head[0]
        assert list(pit) == list(sp.PIT_TABLE_COLUMNS)
        assert sop.default_pit_table_path() == PIT_TABLE

    def test_an_open_line_for_the_map(self):
        t = SurveyTrack.load(PIT_TABLE)
        assert not t.closed and t.s[0] == 0.0
        assert 700.0 < t.length_m < 750.0

    def test_the_joins(self, pit):
        runs = sp.open_runs(pit["left_join"] > 0)
        assert len(runs) == 2 and runs[0][0] == 0 and runs[1][1] == len(pit["s_m"])
        js = pit["join_track_s_m"]
        (a0, b0), (a1, b1) = runs
        assert js[a0] == pytest.approx(sop.ENTRY_TRACK_S_M[0], abs=1.0)
        # the exit's join is the track's lane mouth (track s 79.3-91.3)
        assert js[a1] == pytest.approx(79.3, abs=1.0)
        assert js[b1 - 1] == pytest.approx(91.3, abs=1.0)
        assert pit["width_m"][0] == pytest.approx(0.0, abs=1e-3)
        assert pit["width_m"][-1] == pytest.approx(0.0, abs=1e-3)
        # the lane runs across the lap's start
        ts = pit["track_s_m"]
        assert ts[0] > 3000.0 and ts[-1] < 200.0

    def test_the_entry_join_runs_to_its_end(self, pit):
        # every station whose foot lies inside the entry's join takes its line
        # (the walk's bridge across the faint dashed paint stopped 4 m short)
        track = sv.read_table(TABLE)
        ts, _ = sv.project_closed(track["x_m"], track["y_m"], pit["left_x_m"], pit["left_y_m"])
        inside = (ts > sop.ENTRY_TRACK_S_M[0] + 0.5) & (ts < sop.ENTRY_TRACK_S_M[1] - 0.5)
        assert pit["left_join"][inside].all()

    def test_the_lane_stays_off_the_track_after_the_entry(self, pit):
        # after the entry's join no edge lies on the track (the first build's
        # left edge ran 7.2 m onto it after the pit-in line); the gate's item
        # over the whole lane is a FAIL at the exit mouth's start (0.13 m)
        track = sv.read_table(TABLE)
        k = (pit["track_s_m"] > 3067.0) & (pit["track_s_m"] < 3300.0)
        got = sop.edge_clearance({c: v[k] for c, v in pit.items()}, track)
        assert got["track"][0] >= -sop.EDGE_TRACK_TOL_M

    def test_the_entry_starts_along_the_track(self, pit):
        # the lane leaves the track beside it: its reference line's first
        # 20 m run along the track's (a build whose centre before A was the
        # walk's bridged edge started 11 degrees off and bent)
        track = sv.read_table(TABLE)
        th = np.interp(pit["track_s_m"][:20], track["s_m"], np.unwrap(track["heading_rad"]))
        assert np.abs(pit["heading_rad"][:20] - th).max() < 0.03

    def test_the_exit_lies_between_its_two_lines(self, pit):
        # from the pit wall's end the lane runs between the line from the
        # wall's end to the track (left) and the line right of the fast lane
        # carried on (right), not on the paved strip outside that line, and
        # ends at D, where the track's mouth closes onto that line
        track = sv.read_table(TABLE)
        ts, d = sv.project_closed(track["x_m"], track["y_m"], pit["right_x_m"], pit["right_y_m"])
        rm = np.interp(ts[-1], track["s_m"], track["right_m"])
        assert ts[-1] == pytest.approx(91.3, abs=1.0) and -d[-1] == pytest.approx(rm, abs=0.05)
        ls, ld = sv.project_closed(track["x_m"], track["y_m"], pit["left_x_m"], pit["left_y_m"])
        k = (ls > 20.0) & (ls < 60.0)
        beyond = -ld[k] - np.interp(ls[k], track["s_m"], track["right_m"])
        # the line from the wall's end: 1-5 m beyond the track's edge (the
        # strip outside the right line lay 8-9 m beyond it)
        assert beyond.min() > 0.5 and beyond.max() < 5.0
        assert 4.0 < np.median(pit["width_m"][k]) < 5.5

    def test_lines_and_working_lane(self, pit):
        k = np.flatnonzero(pit["line_kind"] > 0)
        # no line across is named a speed-limit line
        assert not np.isin(pit["line_kind"][k], [sp.LINE_ENTRY, sp.LINE_EXIT]).any()
        runs = sp.open_runs(pit["working_lane"] > 0)
        assert len(runs) == 1
        s = pit["s_m"]
        a, b = s[runs[0][0]], s[runs[0][1] - 1]
        # beside the garage building (track s about 3428-3680)
        assert 340.0 < a < 380.0 and 620.0 < b < 660.0
        assert np.abs(np.diff(pit["z_m"])).max() < 0.1


class TestLaneOffTheTrack:
    def _track(self, radius=600.0):
        cols = _ring_track(radius)
        m = len(cols["s_m"])
        kerb = np.full(m, np.nan)
        kerb[(cols["s_m"] >= 3060.0) & (cols["s_m"] <= 3105.0)] = HALF + 1.0
        cols["right_kerb_m"] = kerb
        return cols

    def _pit(self, r_left, s, radius=600.0, joined=None):
        a = -s / radius
        r_right = r_left - 4.0
        return {
            "s_m": s - s[0],
            "left_x_m": r_left * np.cos(a),
            "left_y_m": r_left * np.sin(a),
            "right_x_m": r_right * np.cos(a),
            "right_y_m": r_right * np.sin(a),
            "left_join": np.zeros(len(s)) if joined is None else joined,
        }

    def test_clear_of_the_track_and_the_kerb(self):
        cols = self._track()
        s = np.arange(3040.0, 3120.0)
        # the lane's left edge 1.2 m beyond the track's edge: 0.2 m beyond the kerb
        got = sop.edge_clearance(self._pit(np.full(len(s), 600.0 - HALF - 1.2), s), cols)
        assert got["track"][0] == pytest.approx(1.2, abs=0.01) and got["track"][2] == "left"
        assert got["kerb"][0] == pytest.approx(0.2, abs=0.01) and got["kerb_inside"] == 0

    def test_an_edge_on_the_track_is_caught(self):
        # the defect of the first build: after the join the left edge ran onto the track
        cols = self._track()
        s = np.arange(3040.0, 3120.0)
        r = np.full(len(s), 600.0 - HALF - 1.2)
        r[(s >= 3068.0) & (s <= 3075.0)] = 600.0 - HALF + 3.0  # 3 m inside the track
        joined = (s < 3067.0).astype(float)
        r[s < 3067.0] = 600.0 - HALF  # on the join: the track's edge, not judged
        got = sop.edge_clearance(self._pit(r, s, joined=joined), cols)
        assert got["track"][0] == pytest.approx(-3.0, abs=0.01)
        assert got["kerb"][0] == pytest.approx(-4.0, abs=0.01) and got["kerb_inside"] == 8
        assert got["track"][0] < -sop.EDGE_TRACK_TOL_M


class TestLeftMax:
    def test_no_left_edge_past_the_cap(self):
        from tests.tire_model.lapsim.test_survey_pit import _lane_raster

        ras = _lane_raster()
        e = np.arange(0.0, 200.0, 1.0)
        free, _, _ = sp.walk_once(ras, e, np.zeros(len(e)))
        assert np.nanmedian(free.left_raw[20:180]) == pytest.approx(2.5, abs=0.2)

        def cap(e, n, te, tn):
            return np.where((e > 80.0) & (e < 120.0), 1.0, np.nan)

        held, _, _ = sp.walk_once(ras, e, np.zeros(len(e)), left_max=cap)
        k = (e > 82.0) & (e < 118.0)
        assert np.isnan(held.left_raw[k]).all()  # the line lies past the cap
        assert any(b.side == "left" and b.s_from_m <= 82 and b.s_to_m >= 118 for b in held.bridges)
        assert np.nanmedian(held.left_raw[20:70]) == pytest.approx(2.5, abs=0.2)


class TestBridgedStations:
    def test_a_walk_that_starts_before_the_lane(self):
        # the walk starts 13 m before the lane: its bridge over its own
        # stations 20-30 lies on the lane's 7-17
        ds = 1.0
        ws = np.arange(-13.0, 87.0)
        s = np.arange(0.0, 70.0)
        br = [sv.Bridge("left", 20.0, 30.0, "test", 0.0)]
        got = sp.bridged_stations(br, ws, s, ds, True)
        assert np.flatnonzero(got["left"]).tolist() == list(range(7, 17))
        assert not got["right"].any()
        # read as the lane's arc length the flags land 13 m on (Fuji's table)
        old = sp.bridged_stations(br, ws, s, ds, False)
        assert np.flatnonzero(old["left"]).tolist() == list(range(20, 30))


class TestWallAlong:
    def test_a_station_alone_is_no_pit_wall(self):
        o = np.arange(-20.0, 20.0 + 1e-9, 0.25)
        m = 60
        empty = np.zeros((m, len(o)), bool)
        empty[:, o <= -8.5] = True  # a building 6 m beyond the right edge
        empty[::10, (o >= 3.0) & (o <= 5.0)] = True  # a "wall" at single stations
        left, right = np.full(m, 2.5), np.full(m, 2.5)
        prof = np.zeros((m, len(o)))
        apron, wall, _ = sp.apron_edges(prof, o, left, right, empty=empty)
        assert np.isfinite(apron).sum() > 40  # Fuji's rule: the gaps bridged
        apron2, wall2, _ = sp.apron_edges(prof, o, left, right, empty=empty, wall_along_m=1.5)
        assert np.isnan(apron2).all()
        assert (wall2 == wall).all()  # the flags as read; only the working lane needs the run


class TestExitSeed:
    def test_kept_then_the_walk_then_the_mouth(self):
        cols = _ring_track()
        track = sp._Track(cols)
        s_seed = np.arange(-10.0, 150.0)
        seed_e, seed_n = _at(R - 13.0, s_seed)  # on the wrong strip
        s_w = np.arange(0.0, 100.0)
        we, wn = _at(R - 10.0, s_w)
        apron = np.full(len(s_w), np.nan)
        apron[20:61] = 5.0
        lane = SimpleNamespace(walk=SimpleNamespace(east=we, north=wn), apron=apron)
        e, n = sop.exit_seed(lane, seed_e, seed_n, track, sp.Join("exit", 120.0, 130.0))
        half = int(round(sv.SEED_SMOOTH_M / sv.DS_M))
        j0 = 30 - half  # the seed's point nearest the walk's station 20
        assert np.array_equal(e[:j0], seed_e[:j0]) and np.array_equal(n[:j0], seed_n[:j0])
        s, d = sv.project_closed(cols["x_m"], cols["y_m"], e, n)
        on_walk = (s > 30.0) & (s < 50.0)
        # (the seed's smoothing pulls an arc of radius 90 m in by about 10 cm)
        assert np.abs(np.hypot(e, n)[on_walk] - (R - 10.0)).max() < 0.15
        # through the mouth's middle (the track's right edge at s 125), on beside it
        near = np.hypot(e - (R - HALF) * np.cos(-125.0 / R), n - (R - HALF) * np.sin(-125.0 / R))
        assert near.min() < 1.0
        after = (s > 135.0) & (s < 300.0)
        assert np.abs(np.hypot(e, n)[after] - (R - HALF)).max() < 0.15
        assert d[after].max() < 0.0


class TestOneLineAcross:
    def test_a_dip_in_a_line_is_one_line(self):
        # a faint line (1.18 times the asphalt) with a dip below the ratio but
        # above its half level: the two runs either side widen to one line
        s = np.arange(0.0, 100.0)
        cols = {
            "s_m": s,
            "x_m": s,
            "y_m": np.zeros(len(s)),
            "left_m": np.full(len(s), 2.0),
            "right_m": np.full(len(s), 2.0),
            "lane_line_m": np.full(len(s), np.nan),
        }

        class Paint:
            def sample(self, e, n):
                v = np.full(np.shape(e), 100.0)
                v[(e >= 50.0) & (e <= 50.6)] = 118.0
                v[(e >= 50.25) & (e <= 50.35)] = 109.5
                return v

        got = sp.cross_lines(Paint(), cols, ratio_min=1.10)
        assert len(got) == 1 and got[0]["s_m"] == pytest.approx(50.3, abs=0.2)
