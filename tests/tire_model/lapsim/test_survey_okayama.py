"""Okayama International Circuit (#558): plane V, the iBox sheets and
files, GSI's PNG tiles, the walk on a photo and the committed table,
without the network or the raw tiles."""

from __future__ import annotations

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_okayama as so
from motorsports_data_notebook.tire_model.lapsim.dem import GsiPngTiles, decode_png_heights

TABLE = Path(__file__).resolve().parents[3] / "data" / "lapsim" / "survey" / "okayama_gp.csv"


class TestPlaneV:
    # EPSG:4326 -> EPSG:6673 by PROJ 9 (pyproj), read once and kept here
    POINTS = [
        (34.9143, 134.21895, -10451.677433, -120439.291836),
        (34.5, 133.5, -76526.639739, -166085.902143),
        (35.2, 134.9, 51598.903146, -88605.324859),
        (36.4, 133.9, -38868.895576, 44467.871410),
    ]

    def test_forward_matches_proj(self):
        lat, lon, east, north = (np.array(c) for c in zip(*self.POINTS))
        e, n = sv.latlon_to_jpc(lat, lon, sv.PLANE_V)
        assert np.max(np.abs(e - east)) < 1e-3
        assert np.max(np.abs(n - north)) < 1e-3

    def test_origin_and_round_trip(self):
        e, n = sv.latlon_to_jpc(np.array([36.0]), np.array([134.0 + 20.0 / 60.0]), sv.PLANE_V)
        assert abs(e[0]) < 1e-6 and abs(n[0]) < 1e-6
        lat = np.array([34.91, 34.6, 35.4])
        lon = np.array([134.22, 133.7, 134.8])
        back = sv.jpc_to_latlon(*sv.latlon_to_jpc(lat, lon, sv.PLANE_V), sv.PLANE_V)
        assert np.max(np.abs(back[0] - lat)) < 1e-9 and np.max(np.abs(back[1] - lon)) < 1e-9

    def test_the_gate_is_on_the_control_line(self):
        # the painted line's foot in the orthophoto, within the gate's rounding
        e, n = so.gate_point()
        assert abs(e - -10452.03) < 1.0 and abs(n - -120439.39) < 1.0


class TestSheets:
    def test_extent_of_a_sheet(self):
        # 05OD0712's world file: north-west pixel's centre at (-10999.875, -120000.125)
        assert so.tile_extent("05OD0712") == (-11000.0, -10000.0, -120750.0, -120000.0)
        # 05ND9744's and 05ND9733's: (-8999.875, -119250.125), (-11999.875, -119250.125)
        assert so.tile_extent("05ND9744") == (-9000.0, -8000.0, -120000.0, -119250.0)
        assert so.tile_extent("05ND9733") == (-12000.0, -11000.0, -120000.0, -119250.0)
        with pytest.raises(ValueError):
            so.tile_extent("05OD0715")
        with pytest.raises(ValueError):
            so.tile_extent("08ME3926")

    def test_the_sheets_tile_the_mosaic(self):
        frame = so.mosaic_frame(so.TILES, 1.0)
        assert frame.values.shape == (2250, 4000)
        assert (frame.east0, frame.north1) == (-12000.0, -119250.0)

    def test_world_file(self, tmp_path):
        p = tmp_path / "a.tfw"
        p.write_text("0.25\n0\n-0\n-0.25\n-10999.875\n-120000.125\n")
        assert so.read_world_file(p) == (0.25, -11000.0, -120000.0)
        p.write_text("0.25\n0.1\n0\n-0.25\n-10999.875\n-120000.125\n")
        with pytest.raises(ValueError):
            so.read_world_file(p)

    def test_read_grid(self, tmp_path):
        p = tmp_path / "g.txt"
        p.write_text(
            "1,-10999.75,-120000.25,288.90,0\n2,-10999.25,-120000.25,288.70,1\n"
            "3,-10998.75,-120000.25,288.40,-9999\n"
        )
        e, n, z, f = so.read_grid(p)
        assert e.tolist() == [-10999.75, -10999.25, -10998.75]
        assert np.allclose(n, -120000.25) and z.tolist() == [288.9, 288.7, 288.4]
        assert f.tolist() == [0, 1, so.FLAG_NONE]


class TestGsiTiles:
    def test_decode(self):
        rgb = np.array([[[0, 48, 57], [0x80, 0, 0], [0xFF, 0xFF, 0xFF], [0, 0, 0]]])
        h = decode_png_heights(rgb)
        assert h[0, 0] == pytest.approx(123.45)
        assert np.isnan(h[0, 1])
        assert h[0, 2] == pytest.approx(-0.01)
        assert h[0, 3] == 0.0

    def test_cached_tile_without_the_network(self, tmp_path):
        from PIL import Image

        lat, lon, zoom = 34.9143, 134.21895, 17
        n = 2**zoom
        gx = (lon + 180.0) / 360.0 * n * 256
        gy = (1 - np.arcsinh(np.tan(np.radians(lat))) / np.pi) / 2 * n * 256
        x, y = int(gx // 256), int(gy // 256)
        tiles = GsiPngTiles(tmp_path, fetch=False)
        # a plane rising 0.01 m per pixel eastward: 26300 + column
        col = np.arange(256)
        val = 26300 + np.tile(col, (256, 1))
        rgb = np.stack([val >> 16, (val >> 8) & 255, val & 255], axis=-1).astype(np.uint8)
        p = tiles.path(x, y)
        p.parent.mkdir(parents=True)
        Image.fromarray(rgb).save(p)
        h = tiles.elevation(np.array([lat]), np.array([lon]))
        expect = (26300 + (gx - x * 256 - 0.5)) * 0.01
        assert h[0] == pytest.approx(expect, abs=1e-6)
        # a tile that is not cached is NaN offline
        far = tiles.elevation(np.array([lat + 0.05]), np.array([lon]))
        assert np.isnan(far[0])


def _ring_photo(radius=100.0, half=6.0, line=0.25, cell=0.25, seed=5):
    """A photo of a ring road: grey asphalt with noise, a white line inside
    each edge, grass beyond; centred on the origin."""
    rng = np.random.default_rng(seed)
    size = int(2 * (radius + 40) / cell)
    c = (np.arange(size) + 0.5) * cell - (radius + 40)
    e, n = np.meshgrid(c, -c)
    d = np.abs(np.hypot(e, n) - radius)
    img = np.empty(d.shape + (3,))
    img[:] = (95.0, 98.0, 100.0)
    img[(d > half - line) & (d <= half)] = (225.0, 225.0, 222.0)
    img[d > half] = (95.0, 125.0, 70.0)
    img += rng.normal(0, 4.0, img.shape)
    return sv.Ortho(np.clip(img, 0, 255).astype(np.uint8), -(radius + 40), radius + 40, cell)


@pytest.fixture(scope="module")
def ring_walk():
    ortho = _ring_photo()
    a = -np.linspace(0, 2 * np.pi, 40, endpoint=False)
    seed_e, seed_n = 103.0 * np.cos(a), 103.0 * np.sin(a)
    prof = so.OrthoProfiler(ortho)
    ce, cn = so.centred_seed(np.r_[seed_e, seed_e[:1]], np.r_[seed_n, seed_n[:1]], prof)
    coarse = sv.walk_reseeded(None, ce, cn, profiler=prof)
    assert prof.asphalt is not None
    return ortho, so.refine_on_ortho(coarse, ortho, prof.asphalt)


class TestWalkOnAPhoto:
    def test_the_centred_seed_is_in_the_middle(self):
        ortho = _ring_photo()
        a = -np.linspace(0, 2 * np.pi, 40, endpoint=False)
        ce, cn = so.centred_seed(
            np.r_[103.0 * np.cos(a), 103.0], np.r_[103.0 * np.sin(a), 0.0], so.OrthoProfiler(ortho)
        )
        r = np.hypot(ce, cn)
        assert np.max(np.abs(r - 100.0)) < 0.5

    def test_edges_at_the_lines_inner_side(self, ring_walk):
        _, walk = ring_walk
        r = np.hypot(walk.east, walk.north)
        inner = (100.0 + 5.75) - r  # left of a clockwise lap is outside
        outer = r - (100.0 - 5.75)
        assert np.median(np.abs(walk.left - inner)) < 0.1
        assert np.median(np.abs(walk.right - outer)) < 0.1
        assert not walk.bridges

    def test_the_table_on_the_ring(self, ring_walk):
        ortho, walk = ring_walk

        class Flat:
            def sample(self, east, north):
                return 300.0 + 0.0 * np.asarray(east)

        survey = sv.derive_table(Flat(), walk, 0.0, -150.0, ortho=ortho, plane=sv.PLANE_V)
        c = survey.columns
        assert survey.length_m == pytest.approx(2 * np.pi * 100.0, rel=2e-3)
        assert np.median(c["width_m"]) == pytest.approx(11.5, abs=0.1)
        assert np.all(np.isnan(c["left_line_m"]))
        assert np.all(c["left_limit_assumed"] == 1)
        report = so.check_okayama(
            survey,
            heights={
                k: 0.0
                for k in (
                    "offset_m",
                    "rms_m",
                    "p99_m",
                    "relief_gsi_m",
                    "relief_ibox_m",
                    "noise_gsi_m",
                    "noise_ibox_m",
                )
            },
            breaks=[],
        )
        names = [i.name for i in report.items]
        assert names[:3] == ["centre-line length", "edges continuous, bridges listed", "width"]
        assert report.items[2].passed is False  # 11.5 m is under the drawing's 12 m
        assert next(i for i in report.items if i.name == "sector lines").passed is None


def _kerbed_photo(theta=(0.3, 0.8), r_in=105.95, r_out=106.8, block=1.0):
    """The ring photo with a kerb outside the outer edge's line over an arc:
    red and white blocks `block` long along it."""
    ortho = _ring_photo()
    h, w = ortho.rgb.shape[:2]
    c = (np.arange(w) + 0.5) * ortho.cell + ortho.east0
    e, n = np.meshgrid(c, ortho.north1 - (np.arange(h) + 0.5) * ortho.cell)
    r, a = np.hypot(e, n), np.arctan2(n, e)
    on = (r > r_in) & (r <= r_out) & (a >= theta[0]) & (a <= theta[1])
    red = (np.floor(r * a / block) % 2 == 0) & on
    img = ortho.rgb.copy()
    img[on] = (230, 230, 228)
    img[red] = (190, 70, 70)
    return sv.Ortho(img, ortho.east0, ortho.north1, ortho.cell)


class TestKerbs:
    def test_a_kerb_is_read_where_its_blocks_alternate(self, ring_walk):
        _, walk = ring_walk
        photo = _kerbed_photo()

        class Flat:
            def sample(self, east, north):
                return 300.0 + 0.0 * np.asarray(east)

        survey = sv.derive_table(Flat(), walk, 0.0, -150.0, plane=sv.PLANE_V)
        left, right, runs, threshold = so.kerb_pattern(survey, photo)
        assert threshold > 0
        assert [r.side for r in runs] == ["left"]  # left of a clockwise lap is outside
        # the arc 0.3-0.8 rad, from the gate's foot at -pi/2 clockwise
        s0 = 100.0 * (2 * np.pi - np.pi / 2 - 0.8)
        s1 = 100.0 * (2 * np.pi - np.pi / 2 - 0.3)
        k = survey.length_m / (2 * np.pi * 100.0)
        assert runs[0].s_from_m == pytest.approx(s0 * k, abs=1.5)
        assert runs[0].s_to_m == pytest.approx(s1 * k, abs=1.5)
        c = survey.columns
        has = np.isfinite(left)
        assert not np.isfinite(right).any()
        # its outer side: 106.8 against the edge at 105.75
        assert np.median(left[has] - c["left_m"][has]) == pytest.approx(1.05, abs=0.15)

    def test_a_plain_line_is_not_a_kerb(self, ring_walk):
        ortho, walk = ring_walk

        class Flat:
            def sample(self, east, north):
                return 300.0 + 0.0 * np.asarray(east)

        survey = sv.derive_table(Flat(), walk, 0.0, -150.0, plane=sv.PLANE_V)
        left, right, runs, _ = so.kerb_pattern(survey, ortho)
        assert runs == [] and not np.isfinite(left).any() and not np.isfinite(right).any()

    def test_the_score_against_the_list(self, monkeypatch):
        monkeypatch.setattr(
            so,
            "KERB_REFERENCE",
            (
                ("left", 100.0, 150.0, "a"),
                ("right", 300.0, 340.0, "b"),
                ("left", 500.0, 520.0, "c"),
            ),
        )
        runs = [
            so.KerbRun("left", 101.0, 120.0, 10.0),
            so.KerbRun("left", 125.0, 154.0, 10.0),
            so.KerbRun("right", 296.0, 341.0, 10.0),
            so.KerbRun("right", 700.0, 710.0, 10.0),
        ]
        sc = so.kerb_score(runs)
        assert (sc["found"], sc["missed"], sc["broken"]) == (2, 1, 1)
        assert [(r.side, r.s_from_m) for r in sc["false"]] == [("right", 700.0)]
        assert sc["rows"][0]["start error (m)"] == pytest.approx(1.0)
        assert sc["rows"][0]["end error (m)"] == pytest.approx(4.0)
        assert sc["ends_over"] == 2  # 4 m and the 4 m early start on the right
        item = so._kerb_item(sc, 6.0)
        assert item.passed is False


class TestTheFinderOnASurvey:
    def test_a_shifted_photo_and_its_bias_are_told_apart(self, ring_walk):
        import dataclasses

        ortho, walk = ring_walk

        class Flat:
            def sample(self, east, north):
                return 300.0 + 0.0 * np.asarray(east)

        table = sv.derive_table(Flat(), walk, 0.0, -150.0, ortho=ortho).columns
        moved = dataclasses.replace(walk, east=walk.east + 0.3, north=walk.north - 0.1)
        rows = so.compare_edges(moved, table)
        # unmoved: the table's own smoothing of the edges, a couple of cm
        base = {r["side"]: r for r in so.compare_edges(walk, table)}
        assert {r["side"] for r in rows} == {"left", "right"}
        for r in rows:
            assert r["shift_e_m"] == pytest.approx(0.3, abs=0.02)
            assert r["shift_n_m"] == pytest.approx(-0.1, abs=0.02)
            b = base[r["side"]]["shift removed: median (m)"]
            assert abs(b) < 0.03
            assert r["shift removed: median (m)"] == pytest.approx(b, abs=0.01)
            assert r["over 0.3 m off"] > 0.1  # the shift alone moves the edges

    def test_resample(self):
        img = np.zeros((10, 10, 3), np.uint8)
        img[:, 5:] = 200
        photo = so.resample_ortho(sv.Ortho(img, 0.0, 2.0, 0.2), 0.25)
        assert photo.rgb.shape == (8, 8, 3) and photo.cell == 0.25
        assert photo.rgb[0, 0, 0] == 0 and photo.rgb[0, -1, 0] == 200


class TestRegistration:
    def test_a_step_and_its_shadow(self):
        off = np.arange(-5.0, 5.0 + 1e-9, 0.05)
        z = np.where(off < 0.3, 1.0, 0.0)  # high to the left, the step at +0.3
        k = np.exp(-0.5 * (np.arange(-20, 21) * 0.05 / 0.2) ** 2)
        z = np.convolve(np.pad(z, 20, mode="edge"), k / k.sum(), "valid")
        t, step = so.half_step(off, z)
        assert t == pytest.approx(0.3, abs=0.03) and step == pytest.approx(-1.0, abs=0.01)
        lum = np.where((off > -0.4) & (off < 0.5), 200.0, 100.0)
        lum = np.where((off >= 0.5) & (off < 1.5), 40.0, lum)
        assert so.photo_step(off, lum, t, 1.0) == pytest.approx(0.5, abs=0.05)

    def test_a_shifted_photo_is_measured(self):
        # a ground model with a 1 m bank running north (half-height at east 0),
        # a photo whose light falls to shadow at the pixels' edge at east 0.5
        class Bank:
            def __init__(self, at):
                self.at = at

            def sample(self, east, north):
                return np.clip(self.at - np.asarray(east), 0.0, 1.0) + 0.0 * np.asarray(north)

        cell = 0.25
        e = (np.arange(400) + 0.5) * cell - 50.0
        img = np.full((400, 400, 3), 120.0)
        lit = (e > -0.6) & (e <= 0.4)
        shade = (e > 0.4) & (e <= 1.4)
        img[:, lit] = 210.0
        img[:, shade] = 50.0
        ortho = sv.Ortho(img.astype(np.uint8), -50.0, 50.0, cell)
        rows = so.registration(ortho, Bank(0.5), Bank(0.5), (("bank", 0.0, 20.0, 0.0, -20.0),))
        r = rows[0]
        assert r["used"] and r["downhill_e"] == pytest.approx(1.0)
        assert r["gsi_vs_ibox_m"] == pytest.approx(0.0, abs=1e-6)
        assert r["photo_vs_ibox_m"] == pytest.approx(0.5, abs=0.05)


@pytest.fixture(scope="module")
def table():
    return sv.read_table(TABLE)


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table")
class TestCommittedTable:
    def test_attribution_and_columns(self, table):
        head = TABLE.read_text(encoding="utf-8").splitlines()[0]
        assert "Okayama iBox" in head and "CC BY 4.0" in head and "国土地理院" in head
        assert "no OSM coordinate" in head
        assert list(table) == list(so.TABLE_COLUMNS)

    def test_reads_as_a_survey_track(self):
        from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

        tr = SurveyTrack.load(TABLE)
        assert tr.length_m == pytest.approx(3703.0, rel=0.005)

    def test_what_cannot_be_measured_is_empty(self, table):
        for side in ("left", "right"):
            for col in ("line_m", "kerb_mid_m", "kerb_top_m", "kerb_beyond_m", "uncertain_m"):
                assert np.all(np.isnan(table[f"{side}_{col}"]))
            kind = table[f"{side}_kerb_kind"]  # an empty column reads as NaN
            assert all(v == "" or v != v for v in kind)

    def test_lat_lon_are_plane_v(self, table):
        lat, lon = sv.jpc_to_latlon(table["x_m"], table["y_m"], sv.PLANE_V)
        assert np.max(np.abs(lat - table["lat"])) < 1e-7
        assert np.max(np.abs(lon - table["lon"])) < 1e-7

    def test_heights_against_the_drawing(self, table):
        z = table["z_m"]
        assert 243.0 < z.min() < 247.0 and 274.0 < z.max() < 278.0
