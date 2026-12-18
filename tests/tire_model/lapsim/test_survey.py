"""The surveyed Fuji GP (#251): coordinates, tiles, the edge walk and the
committed table, without the network or the raw tiles."""

from __future__ import annotations

import dataclasses
import math
import struct
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

TABLE = Path(__file__).resolve().parents[3] / "data" / "lapsim" / "survey" / "fuji_gp.csv"


class TestCoordinates:
    # EPSG:4326 -> EPSG:6676 by PROJ 9 (pyproj), read once and kept here
    POINTS = [
        (35.3647, 138.92, 38166.435242, -70400.508030),
        (35.3764, 138.934, 39432.966386, -69097.053465),
        (35.0, 139.9, 127795.044334, -110043.037214),
        (37.0, 137.2, -115706.364802, 111747.256117),
    ]

    def test_forward_matches_proj(self):
        lat, lon, east, north = (np.array(c) for c in zip(*self.POINTS))
        e, n = sv.latlon_to_jpc(lat, lon)
        assert np.max(np.abs(e - east)) < 1e-3
        assert np.max(np.abs(n - north)) < 1e-3

    def test_origin_and_round_trip(self):
        e, n = sv.latlon_to_jpc(np.array([36.0]), np.array([138.5]))
        assert abs(e[0]) < 1e-6 and abs(n[0]) < 1e-6
        lat = np.array([35.37, 34.9, 36.2])
        lon = np.array([138.93, 139.4, 138.1])
        back = sv.jpc_to_latlon(*sv.latlon_to_jpc(lat, lon))
        assert np.max(np.abs(back[0] - lat)) < 1e-9 and np.max(np.abs(back[1] - lon)) < 1e-9


class TestSheets:
    def test_extent_of_a_sheet(self):
        # read off the 0.5 m grid of 08ME3926: east 38400-38800, north -69900 to -69600
        assert sv.tile_extent("08ME3926") == (38400.0, 38800.0, -69900.0, -69600.0)
        assert sv.tile_code(2, 6) == "08ME3926"
        with pytest.raises(ValueError):
            sv.tile_extent("08ME4026")
        with pytest.raises(ValueError):
            sv.tile_code(10, 0)

    def test_sheets_near_a_line(self):
        # a line along the boundary between rows 2 and 3, columns 6 to 7
        east = np.array([38500.0, 39100.0])
        north = np.array([-69900.0, -69900.0])
        assert sv.tiles_near(east, north, buffer_m=0.0) == ["08ME3936", "08ME3937"]
        near = sv.tiles_near(east, north, buffer_m=10.0)
        assert {"08ME3926", "08ME3927", "08ME3936", "08ME3937"} <= set(near)
        assert "08ME3928" not in sv.tiles_near(east, north, buffer_m=10.0)


def _write_las(path: Path, pts: list[tuple]) -> None:
    """A LAS 1.2 file of point format 3 (``east, north, z, intensity,
    class, source``), scale 1 mm."""
    head = bytearray(227)
    head[0:4] = b"LASF"
    head[24], head[25] = 1, 2
    struct.pack_into("<HIIBHI", head, 94, 227, 227, 0, 3, 34, len(pts))
    struct.pack_into("<3d", head, 131, 0.001, 0.001, 0.001)
    struct.pack_into("<3d", head, 155, 0.0, 0.0, 0.0)
    body = b"".join(
        struct.pack(
            "<3iHBBbBHd3H",
            round(e * 1000),
            round(n * 1000),
            round(z * 1000),
            inten,
            0,
            cls,
            -12,
            0,
            src,
            0.0,
            0,
            0,
            0,
        )
        for e, n, z, inten, cls, src in pts
    )
    path.write_bytes(bytes(head) + body)


class TestTiles:
    def test_read_las(self, tmp_path):
        path = tmp_path / "t.las"
        _write_las(path, [(38400.25, -69600.75, 580.5, 1200, 2, 21), (1.0, 2.0, 3.0, 7, 1, 22)])
        for mmap in (True, False):
            pts = sv.read_las(path, mmap=mmap)
            assert pts.east[0] == pytest.approx(38400.25) and pts.north[0] == pytest.approx(
                -69600.75
            )
            assert pts.z[0] == pytest.approx(580.5)
            assert list(pts.intensity) == [1200, 7]
            assert list(pts.classification) == [2, 1]
            assert list(pts.source) == [21, 22] and pts.scan_angle[0] == -12

    def test_not_a_las_file(self, tmp_path):
        path = tmp_path / "x.las"
        path.write_bytes(b"PK\x03\x04" + bytes(400))
        with pytest.raises(ValueError):
            sv.read_las(path)

    def test_grid_text_into_a_mosaic_and_bilinear(self, tmp_path):
        path = tmp_path / "g.txt"
        rows = []
        for n in np.arange(-69899.75, -69599.0, 0.5):
            for e in np.arange(38400.25, 38800.0, 0.5):
                rows.append(f"{e:.3f} {n:.3f} {100 + 0.01 * (e - 38400) + 0.02 * (n + 69900):.3f}")
        path.write_text("\n".join(rows))
        dem = sv.mosaic_frame(["08ME3926", "08ME3927"])
        assert dem.shape == (600, 1600)
        sv.put_points(dem, *sv.read_grid_text(path))
        z = dem.sample(np.array([38500.1, 38900.0]), np.array([-69700.3, -69700.0]))
        assert z[0] == pytest.approx(100 + 1.001 + 3.994, abs=1e-3)
        assert np.isnan(z[1])  # the second sheet has no data

    def test_intensity_levels_the_flight_lines(self):
        rng = np.random.default_rng(1)
        frame = sv.mosaic_frame(["08ME3926"])
        n = 40000
        e = rng.uniform(38400, 38440, n)
        north = rng.uniform(-69640, -69600, n)
        truth = np.where(e < 38420, 500.0, 2000.0)
        src = rng.integers(0, 2, n) + 21
        # line 22 reads 0.6 of line 21 everywhere
        inten = (truth * np.where(src == 22, 0.6, 1.0) * rng.uniform(0.95, 1.05, n)).astype(
            np.float32
        )
        pts = sv.LasPoints(
            e, north, np.zeros(n), inten, np.full(n, 2, np.uint8), src, np.zeros(n, np.int8)
        )
        pairs = sv.strip_pairs(frame, pts, np.ones(n, bool), min_points=2)
        assert len(pairs) == 1 and pairs[0][:2] == (21, 22)
        assert pairs[0][2] == pytest.approx(-math.log(0.6), abs=0.03)
        gains = sv.solve_gains(pairs)
        assert gains[22] / gains[21] == pytest.approx(1 / 0.6, rel=0.03)
        raster = sv.mosaic_frame(["08ME3926"])
        sv.intensity_raster(raster, pts, None, gains)
        left = raster.sample(np.array([38410.0]), np.array([-69620.0]))[0]
        right = raster.sample(np.array([38430.0]), np.array([-69620.0]))[0]
        assert right / left == pytest.approx(4.0, rel=0.05)

    def test_near_ground_keeps_class_1_on_the_surface(self):
        dem = sv.Raster(np.full((4, 4), 10.0, np.float32), 0.0, 2.0, 0.5)
        pts = sv.LasPoints(
            np.array([0.5, 0.5, 0.5, 0.5]),
            np.array([1.0, 1.0, 1.0, 1.0]),
            np.array([10.05, 12.0, 10.0, 9.9]),
            np.zeros(4, np.float32),
            np.array([1, 1, 2, 7], np.uint8),
            np.zeros(4, np.uint16),
            np.zeros(4, np.int8),
        )
        assert list(sv.near_ground(pts, dem)) == [True, False, True, False]
        assert list(sv.near_ground(pts, None)) == [False, False, True, False]


class TestWalk:
    def test_otsu_splits_asphalt_from_grass(self):
        rng = np.random.default_rng(0)
        v = np.r_[
            rng.lognormal(math.log(450), 0.15, 5000), rng.lognormal(math.log(2000), 0.2, 5000)
        ]
        t = sv.otsu_threshold(v)
        assert 700 < t < 1300

    def _profile(self):
        # asphalt 6 m, a 0.5 m painted line, a lighter shoulder 3 m, then grass
        o = np.arange(0, 20, 0.25)
        p = np.where(o < 6.0, 450.0, np.where(o < 6.5, 2200.0, np.where(o < 9.5, 800.0, 2000.0)))
        p[3] = np.nan  # a cell with no return inside the asphalt
        return p

    def test_candidates_at_the_line_and_the_grass(self):
        cands = sv.side_candidates(self._profile(), 0.25, 1000.0)
        offs = [c.offset_m for c in cands]
        # one cell with no return inside the asphalt is not an edge (the medians)
        assert len(cands) == 2
        assert offs[0] == pytest.approx(5.9, abs=0.15)  # the paint's inner side
        assert offs[1] == pytest.approx(9.4, abs=0.15)  # shoulder to grass
        assert cands[0].step > math.log(2.5)

    def test_walk_stops_at_grass(self):
        p = np.r_[np.full(20, 450.0), np.full(30, 2000.0), np.full(20, 450.0), np.full(4, 2000.0)]
        cands = sv.side_candidates(p, 0.25, 1000.0)
        assert len(cands) == 1 and cands[0].offset_m == pytest.approx(4.875, abs=0.15)

    @staticmethod
    def _pit_wall(o):
        # asphalt; an edge line 0.3 m wide at 6 m; 3 m of asphalt; the wall's base
        # (bright) and 2.5 m with no ground return; the pit lane, with its box line
        p = np.full(len(o), 450.0)
        p[(o >= 6.0) & (o < 6.3)] = 2000.0
        p[(o >= 9.3) & (o < 9.6)] = 1500.0
        p[(o >= 9.6) & (o < 12.1)] = np.nan
        p[(o >= 17.0) & (o < 17.3)] = 2000.0
        return p

    def test_a_thin_line_with_asphalt_beyond_is_a_candidate(self):
        o = np.arange(0, 20, 0.25)
        p = np.full(len(o), 450.0)
        p[(o >= 6.0) & (o < 6.25)] = 1600.0  # one 0.25 m sample of paint
        cands = sv.side_candidates(p, 0.25, 1000.0)
        assert cands and cands[0].offset_m == pytest.approx(6.0, abs=0.2)

    def test_the_walk_stops_at_a_wall(self):
        o = np.arange(0, 25, 0.25)
        cands = sv.side_candidates(self._pit_wall(o), 0.25, 1000.0)
        offs = [c.offset_m for c in cands]
        assert offs[0] == pytest.approx(5.9, abs=0.15)
        assert max(offs) < 10.0  # nothing in the pit lane behind the wall
        # the path keeps to the line, not the wall behind it
        edge = sv.choose_edge([cands] * 50)
        assert np.allclose(edge, offs[0])

    def test_a_single_empty_cell_does_not_stop_the_walk(self):
        o = np.arange(0, 20, 0.25)
        p = np.full(len(o), 450.0)
        p[8:12] = np.nan  # 1 m: one empty 0.5 m cell read bilinearly
        p[o >= 12.0] = 2000.0
        cands = sv.side_candidates(p, 0.25, 1000.0)
        assert any(c.offset_m == pytest.approx(11.9, abs=0.2) for c in cands)

    def test_the_path_stays_on_the_line_past_a_run_off(self):
        n = 200
        cands = []
        for i in range(n):
            here = [sv.Candidate(7.0 + 0.002 * i, math.log(2.0))]
            if 80 <= i < 120:  # a run-off: the line is faint, its far edge strong
                here = [sv.Candidate(7.0 + 0.002 * i, math.log(1.5)), sv.Candidate(18.0, 2.0)]
            if i in (150, 151):  # nothing found
                here = []
            cands.append(here)
        edge = sv.choose_edge(cands)
        assert np.all(np.abs(edge[:150] - (7.0 + 0.002 * np.arange(150))) < 1e-9)
        assert np.isnan(edge[150]) and np.isnan(edge[151])
        fixed, bridges = sv.bridge_edge(edge, "left")
        assert np.all(np.isfinite(fixed))
        assert [(b.s_from_m, b.s_to_m, b.reason) for b in bridges] == [
            (150.0, 152.0, "no edge found")
        ]
        assert fixed[150] == pytest.approx(7.3, abs=0.01)

    def test_bridge_a_jump_and_runs_through_the_start(self):
        o = np.full(100, 7.0)
        o[[98, 99, 0, 1]] = 12.0
        fixed, bridges = sv.bridge_edge(o, "right", window_m=10.0, jump_m=0.75)
        assert np.allclose(fixed, 7.0)
        assert len(bridges) == 1
        b = bridges[0]
        assert (b.s_from_m, b.s_to_m, b.length_m) == (98.0, 102.0, 4.0)
        assert b.reason == "edge jumps out of line" and b.max_dev_m == pytest.approx(5.0)
        assert sv.runs(np.array([True, False, False, True])) == [(3, 5)]
        assert sv.runs(np.ones(3, bool)) == [(0, 3)]


def _ring_world(radius=100.0, half=7.0, tilt=0.03):
    """A circular asphalt ring (dark) in grass (bright), on ground rising
    east by ``tilt``; rasters at 0.5 m round the origin."""
    cell = 0.5
    size = int(2 * (radius + 40) / cell)
    east0, north1 = -(radius + 40), radius + 40
    jj, ii = np.meshgrid(np.arange(size), np.arange(size))
    e = east0 + (jj + 0.5) * cell
    n = north1 - (ii + 0.5) * cell
    r = np.hypot(e, n)
    inten = np.where(np.abs(r - radius) <= half, 450.0, 2000.0).astype(np.float32)
    dem = (500.0 + tilt * e).astype(np.float32)
    return sv.Raster(dem, east0, north1, cell), sv.Raster(inten, east0, north1, cell)


def _write_las_array(path: Path, e, n, z, inten, cls, src) -> None:
    """:func:`_write_las` for many points at once."""
    rec = np.zeros(
        len(e),
        dtype=np.dtype(
            {
                "names": ["x", "y", "z", "i", "cls", "src"],
                "formats": ["<i4", "<i4", "<i4", "<u2", "u1", "<u2"],
                "offsets": [0, 4, 8, 12, 15, 18],
                "itemsize": 34,
            }
        ),
    )
    rec["x"], rec["y"], rec["z"] = (np.round(np.asarray(v) * 1000) for v in (e, n, z))
    rec["i"], rec["cls"], rec["src"] = inten, cls, src
    head = bytearray(227)
    head[0:4] = b"LASF"
    head[24], head[25] = 1, 2
    struct.pack_into("<HIIBHI", head, 94, 227, 227, 0, 3, 34, len(e))
    struct.pack_into("<3d", head, 131, 0.001, 0.001, 0.001)
    path.write_bytes(bytes(head) + rec.tobytes())


def _ring_points(path: Path, radius=100.0, half=7.0, tilt=0.03, line=0.0, seed=3):
    """Ground points near the ring's edges (25 per m², intensity with 10 %
    noise; a painted line ``line`` m wide inside each edge if given, its
    inner side then at ``half - line``)."""
    rng = np.random.default_rng(seed)
    out = []
    for r0 in (radius - half, radius + half):
        area = 2 * np.pi * r0 * 6.0
        k = int(area * 25)
        r = rng.uniform(r0 - 3.0, r0 + 3.0, k)
        a = rng.uniform(0, 2 * np.pi, k)
        out.append((r * np.cos(a), r * np.sin(a), r))
    e = np.concatenate([o[0] for o in out])
    n = np.concatenate([o[1] for o in out])
    r = np.concatenate([o[2] for o in out])
    d = np.abs(r - radius)
    inten = np.where(d <= half, 450.0, 2000.0)
    if line:
        inten = np.where((d > half - line) & (d <= half), 2000.0, inten)
        inten = np.where(d > half, 450.0, inten)  # asphalt beyond the line
        inten = np.where(d > half + 3.0, 2000.0, inten)
    inten = inten * rng.uniform(0.9, 1.1, len(e))
    _write_las_array(path, e, n, 500.0 + tilt * e, inten.astype(int), 2, 7)


@pytest.fixture(scope="module")
def ring(tmp_path_factory):
    radius = 100.0
    dem, inten = _ring_world(radius)
    # the seed: a 40-gon 2 m outside the ring's middle, driven clockwise
    a = -np.linspace(0, 2 * np.pi, 40, endpoint=False)
    seed_e, seed_n = 102.0 * np.cos(a), 102.0 * np.sin(a)
    walk = sv.walk_edges(inten, seed_e, seed_n)
    las = tmp_path_factory.mktemp("ring") / "ring.las"
    _ring_points(las, radius)
    walk = sv.refine_walk(walk, [las], dem, {})
    return sv.derive_table(dem, walk, gate_e=0.0, gate_n=-150.0), radius


class TestTable:
    def test_ring_geometry(self, ring):
        survey, radius = ring
        c = survey.columns
        assert survey.length_m == pytest.approx(2 * np.pi * radius, rel=2e-3)
        # the edges placed on the points: within a few centimetres
        assert survey.walk.n_refined[0] > 0.95 * len(survey.walk.east)
        assert np.median(c["width_m"]) == pytest.approx(14.0, abs=0.05)
        assert np.percentile(np.abs(c["width_m"] - 14.0), 95) < 0.1
        assert np.max(np.abs(np.hypot(c["x_m"], c["y_m"]) - radius)) < 0.1
        # clockwise: the left edge is outside
        r_left = np.hypot(c["left_x_m"], c["left_y_m"])
        assert np.median(r_left) == pytest.approx(radius + 7.0, abs=0.05)
        # the first station is the foot of the gate, due south
        assert c["x_m"][0] == pytest.approx(0.0, abs=0.5) and c["y_m"][0] < 0
        assert not survey.walk.bridges

    def test_ring_slopes(self, ring):
        survey, _ = ring
        c = survey.columns
        # at the south point driving west (clockwise) the left is north: no cross-fall;
        # at the west point driving north the left is west, lower by 3 %
        k_west = int(np.argmin(c["x_m"]))
        assert c["cross_slope"][0] == pytest.approx(0.0, abs=2e-3)
        assert c["cross_slope"][k_west] == pytest.approx(-0.03, abs=2e-3)
        # grade: driving west at the south point the ground falls by 3 %
        assert c["grade"][0] == pytest.approx(-0.03, abs=2e-3)
        assert np.nanmax(c["cross_rms_m"]) < 0.01

    def test_write_and_read_back(self, ring, tmp_path):
        survey, _ = ring
        path = sv.write_table(survey, tmp_path / "t.csv", ["a ring"])
        text = path.read_text(encoding="utf-8")
        assert text.startswith("# Derived from: VIRTUAL SHIZUOKA") and "CC BY 4.0" in text
        back = sv.read_table(path)
        assert list(back) == list(sv.TABLE_COLUMNS)
        assert np.allclose(back["width_m"], survey.columns["width_m"], atol=1e-3)

    def test_gate_on_the_ring(self, ring):
        survey, radius = ring
        c = survey.columns
        # a line 3 m inside the middle, and one that leaves the asphalt on one side
        a = -np.linspace(0, 2 * np.pi, 300, endpoint=False)
        m = sv.line_margins(c, survey.length_m, 97.0 * np.cos(a), 97.0 * np.sin(a))
        assert np.median(m["d"]) == pytest.approx(-3.0, abs=0.1)  # right of the middle
        assert np.min(m["margin"]) == pytest.approx(4.0, abs=0.3)
        out = sv.line_margins(c, survey.length_m, 92.0 * np.cos(a), 92.0 * np.sin(a))
        assert np.all(out["margin"] < 0)
        report = sv.check_survey(survey)
        names = [i.name for i in report.items]
        assert names[0] == "centre-line length" and report.items[0].passed is False
        assert report.items[1].passed is True  # continuous
        assert not survey.meta["openings"]

    @staticmethod
    def _at_fuji(survey, line=None):
        """The ring with its low point at the operator's 545 m (its top, 6 m
        higher, misses 585 m) and, if given, a painted line ``line`` m wide
        on both edges; a copy, the fixture's survey is shared."""
        c = dict(survey.columns)
        c["z_m"] = c["z_m"] - np.nanmin(c["z_m"]) + 545.0
        if line is not None:
            c["left_line_m"] = np.full(len(c["s_m"]), line)
            c["right_line_m"] = np.full(len(c["s_m"]), line)
        return dataclasses.replace(survey, columns=c, meta=dict(survey.meta))

    @staticmethod
    def _b2_track(survey, relief_off=0.0):
        """A B2 track on the ring (a 97 m circle from a gate at its south
        point) whose altitudes have the survey's relief plus ``relief_off``."""
        z = survey.columns["z_m"]
        a = -np.linspace(0, 2 * np.pi, 300, endpoint=False) - np.pi / 2
        e, n = 97.0 * np.cos(a), 97.0 * np.sin(a)
        lat, lon = sv.jpc_to_latlon(e[:1], n[:1])
        relief = float(np.nanmax(z) - np.nanmin(z)) + relief_off
        return {
            "sf_gate": {"lat": float(lat[0]), "lon": float(lon[0])},
            "x_m": list(e - e[0]),
            "y_m": list(n - n[0]),
            "ds_m": 2 * np.pi * 97.0 / 300,
            "alt_m": list(600.0 + relief * (0.5 - 0.5 * np.cos(a))),
        }

    @staticmethod
    def _items(report):
        return {i.name: i for i in report.items}

    def test_the_operators_figures_reported_beside_their_restated_checks(self, ring):
        # the ring is 14 m wide: under the operator's 15 m, to the paint's
        # outer side (0.5 m each side) 15 m
        survey = self._at_fuji(ring[0], line=0.5)
        items = self._items(sv.check_survey(survey, b2_track=self._b2_track(survey)))
        width = items["width outside the pit straight"]
        assert width.passed is None and "reported" in width.threshold
        assert "15–25 m" in width.threshold
        assert "under 15 m at 100 %" in width.measured
        assert "misses the operator's figure" in width.measured
        assert items["width to the paint's outer side (restated)"].passed is True
        alt = items["altitude range"]
        assert alt.passed is None and "reported" in alt.threshold
        assert "545–585 m" in alt.threshold
        assert "misses the operator's figure" in alt.measured
        assert items["altitude: low point and relief (restated)"].passed is True
        assert items["B2 line between the edges"].passed is True
        # the two pairs alone pass: the figures missed are not gated
        pairs = [
            width,
            items["width to the paint's outer side (restated)"],
            alt,
            items["altitude: low point and relief (restated)"],
        ]
        assert GateReport("SV", "pairs", pairs).passed

    def test_the_operators_figures_gate_without_their_restated_checks(self, ring):
        # no painted line read, no B2 track: nothing restated, the figures gate
        survey = self._at_fuji(ring[0])
        assert not np.isfinite(survey.columns["left_line_m"]).any()
        report = sv.check_survey(survey)
        items = self._items(report)
        assert "width to the paint's outer side (restated)" not in items
        assert "altitude: low point and relief (restated)" not in items
        for name, figure in (
            ("width outside the pit straight", "15–25 m everywhere"),
            ("altitude range", "545–585 m, each ± 2.5 m"),
        ):
            assert items[name].passed is False and items[name].threshold == figure
            assert "operator's figure" not in items[name].measured
        assert not report.passed

    def test_a_failing_restated_check_fails_the_report(self, ring):
        # a line 0.1 m wide: 14.2 m to the paint's outer side; the logs' relief 3 m more
        survey = self._at_fuji(ring[0], line=0.1)
        report = sv.check_survey(survey, b2_track=self._b2_track(survey, relief_off=3.0))
        items = self._items(report)
        width_r = items["width to the paint's outer side (restated)"]
        alt_r = items["altitude: low point and relief (restated)"]
        assert width_r.passed is False and alt_r.passed is False
        width, alt = items["width outside the pit straight"], items["altitude range"]
        assert width.passed is None and alt.passed is None
        assert not report.passed
        # each pair alone fails on its restated check
        assert not GateReport("SV", "width", [width, width_r]).passed
        assert not GateReport("SV", "altitude", [alt, alt_r]).passed


class TestOnPoints:
    def test_a_line_with_asphalt_beyond(self, tmp_path):
        # a straight road along east; a 0.3 m line whose inner side is 7 m left
        rng = np.random.default_rng(5)
        k = 40000
        e = rng.uniform(0, 40, k)
        n = rng.uniform(4.0, 10.0, k)
        inten = np.where((n >= 7.0) & (n < 7.3), 2000.0, 450.0) * rng.uniform(0.9, 1.1, k)
        st_e = np.arange(5.0, 35.0)
        ones = np.ones(len(st_e))
        off, width = sv.refine_offsets(st_e, 0 * ones, ones, 0 * ones, 6.8 * ones, 1.0, e, n, inten)
        assert np.median(off) == pytest.approx(7.0, abs=0.03)
        assert np.median(width) == pytest.approx(0.3, abs=0.05)
        # no step there: the walk's edge is kept
        flat = np.full(k, 450.0) * rng.uniform(0.9, 1.1, k)
        off2, _ = sv.refine_offsets(st_e, 0 * ones, ones, 0 * ones, 6.8 * ones, 1.0, e, n, flat)
        assert np.isnan(off2).all()

    def test_a_ring_with_painted_lines(self, tmp_path):
        radius = 100.0
        dem, inten = _ring_world(radius)
        a = -np.linspace(0, 2 * np.pi, 40, endpoint=False)
        walk = sv.walk_edges(inten, 101.0 * np.cos(a), 101.0 * np.sin(a))
        las = tmp_path / "ring.las"
        _ring_points(las, radius, line=0.3)  # inner sides now 6.7 m from the middle
        walk = sv.refine_walk(walk, [las], dem, {})
        assert np.median(walk.left_raw + walk.right_raw) == pytest.approx(13.4, abs=0.05)
        lines = np.r_[walk.left_line, walk.right_line]
        assert np.nanmedian(lines) == pytest.approx(0.3, abs=0.05)


class TestOpenings:
    @staticmethod
    def _edges():
        n = 1000
        left = np.full(n, 7.0)
        right = np.full(n, 7.0)
        # a blend line starting 4 m inside the right edge at 100, back at the edge by 300
        right[100:300] = np.linspace(3.0, 7.0, 200)
        return left, right

    def test_found_and_carried_across(self):
        left, right = self._edges()
        ops = sv.openings(left, right)
        assert len(ops) == 1
        op = ops[0]
        assert op.side == "right" and op.start == 100 and 270 <= op.stop <= 300
        assert op.width_before_m == pytest.approx(14.0) and op.step_m < -2.0
        tl, tr, mask = sv.through_edges(left, right, ops)
        assert np.allclose(tl, left) and np.allclose(tr[op.start : op.stop], 6.75, atol=0.3)
        assert mask["right"][150] and not mask["right"][50] and not mask["left"].any()

    def test_a_corner_off_the_seed_is_not_an_opening(self):
        # both edges move together (the seed cuts a corner): no opening
        n = 1000
        shift = np.r_[np.zeros(400), np.linspace(0, 4, 20), np.full(580, 4.0)]
        assert not sv.openings(7.0 + shift, 7.0 - shift)
        # a lasting change of width is not an opening either
        right = np.r_[np.full(500, 7.0), np.full(500, 3.0)]
        assert not sv.openings(np.full(n, 7.0), right)

    def test_the_centre_line_does_not_follow_the_step(self):
        radius = 300.0
        n = int(round(2 * np.pi * radius))
        a = -np.arange(n) / radius
        e, nn = radius * np.cos(a), radius * np.sin(a)
        te, tn = -np.sin(a) * -1.0, np.cos(a) * -1.0  # clockwise tangent
        left, right = np.full(n, 7.0), np.full(n, 7.0)
        right[100:300] = np.linspace(3.0, 7.0, 200)
        walk = sv.Walk(e, nn, te, tn, left, right, left, right, [], 1000.0, (1.0, 1.0))
        dem = sv.Raster(np.full((10, 10), 500.0, np.float32), -400.0, 400.0, 80.0)
        survey = sv.derive_table(dem, walk, gate_e=0.0, gate_n=-400.0)
        c = survey.columns
        kappa = sv.centre_curvature(c)
        assert np.max(np.abs(np.abs(kappa) - 1 / radius)) < 2e-3
        # the width carried across is interpolated to where it is back within
        # OPEN_TOL_M: the centre moves by at most half that
        assert np.max(np.abs(np.hypot(c["x_m"], c["y_m"]) - radius)) < 0.3
        assert c["right_open"].sum() > 180 and not c["left_open"].any()
        assert np.min(c["width_m"]) == pytest.approx(10.0, abs=0.3)  # the edge as found
        report = sv.check_survey(survey)
        cont = next(i for i in report.items if i.name == "edges continuous, bridges listed")
        assert cont.passed is True  # the step is in a flagged opening
        # without the flag the same step fails the item
        c["right_open"][:] = 0
        report = sv.check_survey(survey)
        cont = next(i for i in report.items if i.name == "edges continuous, bridges listed")
        assert cont.passed is False


class TestMergeArea:
    """Where a pit lane's blend line cuts into the track the asphalt beyond it
    is track: the edge is the asphalt's physical edge, the line a marking."""

    def test_the_first_unbroken_line_beyond_the_blend_line(self):
        n = 60
        c = sv.Candidate
        cands = []
        for i in range(n):
            here = [c(3.0, 1.0)]  # the blend line itself
            if i % 4 < 2:
                here.append(c(6.0, 1.0))  # a dashed lane line: crossed
            here.append(c(9.0 + 0.2 * i, 1.0))  # the lane's edge line, slanting outward
            here.append(c(25.0 if i % 9 else 21.0, 1.0))  # beyond it, broken
            cands.append(here)
        out = sv.outer_edges(cands, np.full(n, 3.0))
        assert out == pytest.approx(9.0 + 0.2 * np.arange(n))
        # nothing unbroken outside: no edge
        assert np.isnan(sv.outer_edges([[c(3.0, 1.0)]] * 10, np.full(10, 3.0))).all()

    @staticmethod
    def _walk(outer):
        radius = 300.0
        n = int(round(2 * np.pi * radius))
        a = -np.arange(n) / radius
        e, nn = radius * np.cos(a), radius * np.sin(a)
        te, tn = -np.sin(a) * -1.0, np.cos(a) * -1.0  # clockwise tangent
        left, right = np.full(n, 7.0), np.full(n, 7.0)
        right[100:300] = np.linspace(3.0, 7.0, 200)  # the blend line
        walk = sv.Walk(e, nn, te, tn, left, right, left, right, [], 1000.0, (1.0, 1.0))
        walk.right_outer = outer
        dem = sv.Raster(np.full((10, 10), 500.0, np.float32), -400.0, 400.0, 80.0)
        return sv.derive_table(dem, walk, gate_e=0.0, gate_n=-400.0)

    def test_the_merge_area_is_track(self):
        n = int(round(2 * np.pi * 300.0))
        # the asphalt beyond the line: widening from the edge (grass tapering
        # off) to a lane 4 m wide, then a painted island's tip where the line
        # meets the edge, so the lane's mouth is closed across
        outer = np.full(n, np.nan)
        outer[100:150] = np.linspace(7.0, 11.0, 50)
        outer[150:300] = 11.0
        plain = self._walk(None).columns
        c = self._walk(outer).columns
        # the centre line is unchanged
        assert np.allclose(c["x_m"], plain["x_m"]) and np.allclose(c["y_m"], plain["y_m"])
        opened = c["right_open"] > 0
        # the edge is the physical one, 11 m inside the seed ring (driven clockwise,
        # the right is the inside)
        r_edge = np.hypot(c["right_x_m"], c["right_y_m"])
        mid = opened & (r_edge < 289.1)
        assert mid.sum() > 100
        assert np.median(r_edge[mid]) == pytest.approx(289.0, abs=0.02)
        # the line is kept, and the width between the lines; not where the walk
        # jumped onto it (a step of 4 m at the opening's start)
        given = np.isfinite(c["right_blend_m"])
        assert given.sum() > 150 and not given[~opened].any()
        assert np.allclose(c["right_blend_m"][given], plain["right_m"][given], atol=1e-6)
        assert np.allclose(c["width_lines_m"][given], plain["width_m"][given], atol=1e-6)
        assert np.allclose(c["width_lines_m"][~given], c["width_m"][~given])
        jump = np.abs(np.diff(plain["right_m"])) > 0.5
        assert jump.any() and not (given[:-1] & jump).any()
        assert np.allclose(c["width_m"], c["left_m"] + c["right_m"])
        assert c["width_m"].max() == pytest.approx(18.0, abs=0.1)
        # the start tapers off with the grass: nothing bridged; the end is closed
        # across the lane's mouth by a 1:4 taper (4 m across, 16 m along), bridged
        bridged = np.flatnonzero(c["right_bridged"] > 0)
        assert 14 <= len(bridged) <= 18
        ramp = np.diff(c["right_m"][bridged])
        assert np.all(ramp < 0) and np.median(-ramp) == pytest.approx(0.25, abs=0.03)
        # no notch: the edge moves by at most the taper's step from metre to metre
        step = np.abs(np.diff(c["right_m"]))
        assert step.max() < 0.3
        # the painted line was measured at the blend line, not at this edge
        assert np.isnan(c["right_line_m"][mid]).all()

    def test_the_gate_lists_the_mouth(self):
        n = int(round(2 * np.pi * 300.0))
        outer = np.full(n, np.nan)
        outer[100:300] = 11.0  # a mouth at both ends
        survey = self._walk(outer)
        reasons = [r["reason"] for r in survey.meta["mouths"]]
        assert reasons == ["lane mouth closed (start)", "lane mouth closed (end)"]
        report = sv.check_survey(survey)
        cont = next(i for i in report.items if i.name == "edges continuous, bridges listed")
        assert cont.passed is True and "2 across a lane's mouth" in cont.measured


def test_project_and_offsets_along_a_square():
    # a 100 m square, anticlockwise, stations every metre
    side = np.arange(100.0)
    e = np.r_[side, np.full(100, 100.0), 100.0 - side, np.zeros(100)]
    n = np.r_[np.zeros(100), side, np.full(100, 100.0), 100.0 - side]
    s, d = sv.project_closed(e, n, np.array([50.0, 50.0, 103.0]), np.array([2.0, -1.0, 40.0]))
    assert s[:2] == pytest.approx([50.0, 50.0]) and d[:2] == pytest.approx([2.0, -1.0])
    assert s[2] == pytest.approx(140.0) and d[2] == pytest.approx(-3.0)
    off = sv.offsets_along(e, n, 400.0, e[:100], n[:100] + 1.5, np.array([20.0, 70.0]))
    assert off == pytest.approx([1.5, 1.5])
    ee, nn = sv.rotate_to_gate(e, n, 100.5, 30.0)
    assert (ee[0], nn[0]) == pytest.approx((100.0, 30.0))
    assert sv.grade_closed(np.arange(10.0), 1.0, 1.0)[5] == pytest.approx(1.0)
    assert list(sv.in_range_closed(np.array([0.0, 50.0, 95.0]), 90.0, 10.0)) == [True, False, True]


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
class TestCommittedTable:
    """The table in data/lapsim/survey/, as built from the tiles."""

    @pytest.fixture
    def table(self):
        return sv.read_table(TABLE)

    def test_attribution_and_columns(self, table):
        head = TABLE.read_text(encoding="utf-8").splitlines()[0]
        assert "VIRTUAL SHIZUOKA" in head and "CC BY 4.0" in head and "OpenStreetMap" in head
        assert list(table) == list(sv.TABLE_COLUMNS)
        sparse = ("cross_slope", "left_line_m", "right_line_m", "left_kerb_m", "right_kerb_m")
        sparse += ("left_blend_m", "right_blend_m", "left_island_m", "right_island_m")
        sparse += tuple(f"{side}_kerb_{p}_m" for side in ("left", "right") for p in sv.KERB_PARTS)
        sparse += ("left_uncertain_m", "right_uncertain_m")
        text = [k for k, (_, dec) in sv.TABLE_COLUMNS.items() if dec < 0]
        assert all(table[k].dtype == object for k in text)
        assert all(np.isfinite(table[k]).all() for k in table if k not in sparse and k not in text)
        # the header says how to read it
        header = [r for r in TABLE.read_text(encoding="utf-8").splitlines() if r.startswith("#")]
        joined = " ".join(header)
        assert f"format: {sv.TABLE_FORMAT}" in joined and "clockwise" in joined
        assert "positive in a RIGHT turn" in joined and "LEFT side is higher" in joined
        assert "not repeated" in joined and sv.LIMIT_DEFINITION in joined

    def test_stations_and_length(self, table):
        s = table["s_m"]
        assert s[0] == 0.0 and np.all(np.abs(np.diff(s) - 1.0) < 0.02)
        step = np.hypot(np.diff(table["x_m"]), np.diff(table["y_m"]))
        assert np.max(np.abs(step - np.median(step))) < 0.01
        length = s[-1] + np.median(np.diff(s))
        assert abs(length / 4563.0 - 1) < 0.005  # gate #251: the official centre-line length

    def test_edges_agree_with_offsets(self, table):
        assert np.allclose(table["left_m"] + table["right_m"], table["width_m"], atol=2e-3)
        d_left = np.hypot(table["left_x_m"] - table["x_m"], table["left_y_m"] - table["y_m"])
        assert np.allclose(d_left, np.abs(table["left_m"]), atol=0.02)
        shut = (table["left_open"] + table["right_open"]).astype(bool)
        assert np.all(table["left_m"][~shut] > 6.5) and np.all(table["right_m"][~shut] > 6.5)
        assert 14.3 < np.median(table["width_m"]) < 14.8  # line to line (inner sides)
        assert 0.2 < np.nanmedian(np.r_[table["left_line_m"], table["right_line_m"]]) < 0.35

    def test_the_pit_straight_is_straight(self, table):
        # review of 2026-12-11: no S-bends from one-sided edge steps
        p0, p1 = sv.pit_straight(table)
        straight = sv.in_range_closed(table["s_m"], p0, p1)
        assert straight.sum() > 1200
        assert np.max(np.abs(sv.centre_curvature(table)[straight])) < 0.005
        # the right edge there is the edge line in front of the pit wall
        main = sv.in_range_closed(table["s_m"], 20.0, 320.0)
        assert np.median(table["width_m"][main]) == pytest.approx(14.5, abs=0.3)
        assert np.median(table["cross_slope"][main]) == pytest.approx(0.025, abs=0.003)

    def test_the_pit_lanes_merge_areas_are_track(self, table):
        # owner's review of the map, 2026-12-11: the blend line is a marking and the
        # track is usable beyond it; the edge there is the asphalt's physical edge
        s = table["s_m"]
        opened = table["right_open"] > 0
        assert not (table["left_open"] > 0).any()
        runs = [(s[a % len(s)], s[(b - 1) % len(s)]) for a, b in sv.runs(opened)]
        assert len(runs) == 2
        assert runs[0] == pytest.approx((512.0, 702.0), abs=3.0)  # pit exit
        assert runs[1] == pytest.approx((4103.0, 4371.0), abs=3.0)  # pit entry
        # the blend line, where it is a line: from the island's tip to the line across
        # the lane at T1, and from the dashed line's start to the island's tip
        given = np.isfinite(table["right_blend_m"])
        runs = [(s[a % len(s)], s[(b - 1) % len(s)]) for a, b in sv.runs(given)]
        assert np.ravel(runs) == pytest.approx([512.0, 681.0, 4114.0, 4371.0], abs=3.0)
        assert not given[~opened].any()
        # the edge is outside the line (within the smoothing where the two meet)
        assert (table["right_m"][given] >= table["right_blend_m"][given] - 0.05).all()
        lines = table["left_m"] + np.where(given, table["right_blend_m"], table["right_m"])
        assert np.allclose(table["width_lines_m"], lines, atol=2e-3)
        # pit exit: the lane's outer edge line, 12.3 m right of the centre line
        exit_ = sv.in_range_closed(s, 540.0, 660.0)
        # (from the measured centre line: the reference line is fitted loosely there)
        from_centre = table["right_m"] + table["centre_m"]
        # (12.3 m from the single walk's centre line; 12.5 m since the walk is
        # seeded twice: the edges did not move, the opening's construction did)
        assert np.median(from_centre[exit_]) == pytest.approx(12.5, abs=0.2)
        assert np.median(table["width_m"][exit_]) == pytest.approx(19.6, abs=0.2)
        assert np.ptp(from_centre[exit_]) < 0.5
        # pit entry: the lane's edge line in front of the wall, 11.4 m right
        entry = sv.in_range_closed(s, 4190.0, 4330.0)
        assert np.median(from_centre[entry]) == pytest.approx(11.4, abs=0.2)
        assert np.median(table["width_m"][entry]) == pytest.approx(18.5, abs=0.2)
        assert np.ptp(from_centre[entry]) < 0.5
        # the lanes' mouths, closed across from the painted islands' tips, are bridged
        for s0, s1 in ((520.0, 537.0), (4348.0, 4362.0)):
            assert (table["right_bridged"][sv.in_range_closed(s, s0, s1)] > 0).all()
        # and the edge has no step: at most the taper's quarter metre per metre
        for a, b in sv.runs(opened):
            run = table["right_m"][np.arange(a, b) % len(s)]
            assert np.abs(np.diff(run)).max() < 0.5

    def test_lat_lon_are_the_plane_coordinates(self, table):
        lat, lon = sv.jpc_to_latlon(table["x_m"], table["y_m"])
        assert np.max(np.abs(lat - table["lat"])) < 1e-7
        assert np.max(np.abs(lon - table["lon"])) < 1e-7
        # the start is at the registry's start/finish gate
        e, n = sv.latlon_to_jpc(np.array([35.37218]), np.array([138.92709]))
        assert math.hypot(table["x_m"][0] - e[0], table["y_m"][0] - n[0]) < 5.0

    def test_profile(self, table):
        z = table["z_m"]
        assert 543.5 < np.min(z) < 545.0 and 580.5 < np.max(z) < 582.0
        assert -0.12 < np.min(table["grade"]) < -0.08 and 0.07 < np.max(table["grade"]) < 0.11
        assert np.nanmax(np.abs(table["cross_slope"])) < 0.12


class TestLimits:
    def test_paint_widths_per_run(self):
        line = np.full(200, np.nan)
        line[10:40:3] = 0.30  # one run, measured every third station
        line[120:150:2] = 0.22
        w, assumed = sv.paint_widths(line, 1.0)
        assert w[10] == pytest.approx(0.30) and w[37] == pytest.approx(0.30)
        assert w[130] == pytest.approx(0.22)
        assert w[80] == pytest.approx(sv.PAINT_DEFAULT_M) and assumed[80]
        assert not assumed[[10, 37, 130]].any()

    def _survey(self):
        n = 400
        s = np.arange(n, dtype=float)
        cols = {
            "s_m": s,
            "left_m": np.full(n, 7.0),
            "right_m": np.full(n, 7.0),
            "left_line_m": np.where(s % 3 == 0, 0.25, np.nan),
            "right_line_m": np.full(n, np.nan),
            "left_kerb_m": np.where((s > 100) & (s < 150), 8.5, np.nan),
            "right_kerb_m": np.where((s > 200) & (s < 240), 10.0, np.nan),
            "left_open": np.zeros(n, int),
            "right_open": np.where((s > 180) & (s < 300), 1, 0),
        }
        mouth = {"side": "right", "s_from_m": 241.0, "s_to_m": 255.0, "reason": "lane mouth closed"}
        return sv.Survey(columns=cols, length_m=float(n), walk=None, meta={"mouths": [mouth]})

    def test_limit_columns(self):
        survey = self._survey()
        sv.limit_columns(survey)
        c = survey.columns
        # left: the paint measured, then a kerb beyond it
        assert c["left_limit_type"][50] == "paint" and c["left_limit_m"][50] == pytest.approx(7.25)
        assert not c["left_limit_assumed"][50]
        assert c["left_limit_type"][120] == "kerb" and c["left_limit_m"][120] == pytest.approx(8.5)
        # right: a red run touching a lane's mouth is the painted island, not a kerb
        assert c["right_limit_type"][220] == "island"
        assert np.isnan(c["right_kerb_m"][220]) and c["right_island_m"][220] == pytest.approx(10.0)
        assert c["right_limit_m"][220] == pytest.approx(7.0 + sv.PAINT_DEFAULT_M)
        assert c["right_limit_type"][250] == "mouth" and c["right_limit_m"][250] == 7.0
        assert c["right_limit_type"][280] == "merge" and c["right_limit_assumed"][280]
        assert all(c[f"{side}_limit_type"].dtype == object for side in ("left", "right"))
        assert all((c[f"{side}_limit_type"] != "").all() for side in ("left", "right"))

    def test_kerb_profile(self):
        rng = np.random.default_rng(0)
        b = rng.uniform(-1.2, 2.6, 20000)
        # a kerb 1.5 m wide ramping to 5 cm at its outer side, then a 4 cm gutter
        h = np.where(b < 0, 0.0, np.where(b < 1.5, 0.05 * b / 1.5, -0.04))
        mid, top, beyond, count = sv.kerb_profile(b, h + rng.normal(0, 0.005, len(b)), 1.5)
        assert mid == pytest.approx(0.05 * 0.85 / 1.5, abs=0.005)
        assert top == pytest.approx(0.05, abs=0.006) and beyond == pytest.approx(-0.04, abs=0.003)
        assert count > 15000


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
class TestCommittedLimits:
    """The readiness review of 2026-12-12: limits, kerbs, islands, heights."""

    @pytest.fixture
    def table(self):
        return sv.read_table(TABLE)

    def test_a_limit_and_its_kind_everywhere(self, table):
        for side in ("left", "right"):
            assert np.isfinite(table[f"{side}_limit_m"]).all()
            assert set(table[f"{side}_limit_type"]) <= set(sv.LIMIT_TYPES)
            assert (table[f"{side}_limit_m"] >= table[f"{side}_m"] - 1e-9).all()

    def test_islands_and_kerbs(self, table):
        s = table["s_m"]
        island = np.isfinite(table["right_island_m"])
        runs = [(s[a], s[b - 1]) for a, b in sv.runs(island)]
        assert np.ravel(runs) == pytest.approx([453.0, 509.0, 4366.0, 4450.0], abs=3.0)
        assert not np.isfinite(table["right_kerb_m"][island]).any()
        assert not np.isfinite(table["left_island_m"]).any()
        # the kerb beyond the paint at the right, s 1349-1411 (missed before the review)
        k = sv.in_range_closed(s, 1352.0, 1405.0)
        assert np.isfinite(table["right_kerb_m"][k]).mean() > 0.9

    def test_kerb_heights(self, table):
        # every figure within 1 cm of its reading but those a known miss (#627)
        # accepts, and those no further off than it accepts
        _, bounds = sv.KNOWN_MISSES["kerbs' heights"]
        accepted = {b.figure: b for b in bounds}
        missing = set(accepted["figures off over 1 cm"].accepted)
        figs = sv.kerb_reference_misses(table)
        for r in sv.kerb_reference_rows(table):
            for name in ("mid", "top", "beyond"):
                f = r[name]
                if not np.isfinite(f["want"]):
                    continue
                if f["label"] in missing:
                    b = accepted[f"{f['label']} off (cm)"]
                    assert round(f["off"] * 100, b.decimals) <= b.accepted
                else:
                    assert f["got"] == pytest.approx(f["want"], abs=sv.KERB_REFERENCE_TOL_M)
        assert set(figs["figures off over 1 cm"]) <= missing
        island = np.isfinite(table["right_island_m"])
        assert (table["right_kerb_kind"][island] == "island").mean() > 0.95

    def test_uncertain_edge_flagged(self, table):
        s = table["s_m"]
        flagged = np.isfinite(table["right_uncertain_m"])
        assert flagged[sv.in_range_closed(s, 1565.0, 1577.0)].all()
        assert not np.isfinite(table["left_uncertain_m"]).any()
