"""Tests for the surveyed track outline (track_outline) and its map."""

import json
import math
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook import track_outline as to
from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_map as sm
from motorsports_data_notebook.visualization import plot_lap_gps, plot_track_map
from tests._pit_ring import OKAYAMA, ring_pit, ring_xy_to_latlon

ASSET = Path(to.__file__).parent / "data" / "track_outlines" / "fuji_gp.json"
TABLE = Path(__file__).resolve().parents[1] / "data" / "lapsim" / "survey" / "fuji_gp.csv"
OK_ASSET = ASSET.with_name("okayama_gp.json")
OK_TABLE = TABLE.with_name("okayama_gp.csv")
OK_PIT = TABLE.with_name("okayama_gp_pit.csv")
#: What belongs to Fuji's survey and must not be in Okayama's assets.
FUJI_WORDS = ("Shizuoka", "静岡", "SHIZUOKA", "LiDAR", "VIII", "6676", "2020-01", "measured on")
# Position well outside the packaged survey extents.
UNSURVEYED = (36.30, 139.80)


def _segments_cross(ring_a: np.ndarray, ring_b: np.ndarray, same: bool) -> int:
    """Number of proper crossings between the edges of two closed rings (or
    of one ring with itself, neighbouring edges left out)."""
    a0, a1 = ring_a, np.roll(ring_a, -1, axis=0)
    b0, b1 = ring_b, np.roll(ring_b, -1, axis=0)

    def orient(p, q, r):
        return np.sign(
            (q[..., 0] - p[..., 0]) * (r[..., 1] - p[..., 1])
            - (q[..., 1] - p[..., 1]) * (r[..., 0] - p[..., 0])
        )

    count = 0
    n = len(ring_a)
    for i0 in range(0, n, 200):
        p, q = a0[i0 : i0 + 200, None, :], a1[i0 : i0 + 200, None, :]
        r, s = b0[None, :, :], b1[None, :, :]
        o1, o2 = orient(p, q, r), orient(p, q, s)
        o3, o4 = orient(r, s, p), orient(r, s, q)
        hit = (o1 * o2 < 0) & (o3 * o4 < 0)
        if same:
            i = np.arange(i0, min(i0 + 200, n))[:, None]
            j = np.arange(len(ring_b))[None, :]
            near = (np.abs(i - j) <= 1) | (np.abs(i - j) >= n - 1)
            hit &= ~near
        count += int(hit.sum())
    return count // 2 if same else count


def _xy(outline, path):
    x, y = outline.to_xy(*path)
    return np.column_stack([x, y])


# ---------------------------------------------------------------- the asset


@pytest.fixture(scope="module")
def outline():
    return to.load_outline("fuji_gp")


@pytest.mark.skipif(not ASSET.exists(), reason="the outline asset is not in this checkout")
class TestPackagedOutline:

    def test_loads_with_attribution(self, outline):
        assert to.available_outlines() == [
            "fuji_gp",
            "motegi_full",
            "okayama_gp",
            "sodegaura",
            "suzuka_full",
            "tsukuba_2000",
        ]
        assert "CC BY 4.0" in outline.credit and "Shizuoka" in outline.credit
        assert "VIRTUAL SHIZUOKA" in outline.attribution and "CC BY 4.0" in outline.attribution
        assert outline.kerbs and outline.paint and len(outline.openings) == 2
        assert outline.sf_line is not None and len(outline.sf_line[0]) == 2
        assert ASSET.stat().st_size < 80_000
        assert outline.meta["max_departure_m"] <= 0.1

    def test_rings_and_polygons_closed_and_simple(self, outline):
        rings = [outline.edge_left, outline.edge_right, outline.limit_left, outline.limit_right]
        for path in rings + outline.paint + outline.kerbs:
            xy = _xy(outline, path)
            assert len(xy) >= 3
            # stored without the closing point: the first and last differ
            assert np.hypot(*(xy[0] - xy[-1])) > 1e-3
            assert _segments_cross(xy, xy, same=True) == 0
        # the edges never cross each other, nor do the limits
        el, er = _xy(outline, outline.edge_left), _xy(outline, outline.edge_right)
        assert _segments_cross(el, er, same=False) == 0
        ll, lr = _xy(outline, outline.limit_left), _xy(outline, outline.limit_right)
        assert _segments_cross(ll, lr, same=False) == 0

    def test_lap_on_the_middle_of_the_road_is_on_the_asphalt(self, outline):
        t = sv.read_table(TABLE)
        lat, lon = sv.jpc_to_latlon(
            (t["left_x_m"] + t["right_x_m"]) / 2, (t["left_y_m"] + t["right_y_m"]) / 2
        )
        fit = to.lap_fit(outline, lat, lon)
        assert fit.on_asphalt == 1.0 and fit.within_limits == 1.0
        # the centre line too, except where a blend line crosses it (survey s 601-680)
        centre = to.lap_fit(outline, t["lat"], t["lon"])
        assert centre.on_asphalt > 0.97 and centre.within_limits > 0.97
        assert to.find_outline(t["lat"], t["lon"]) is outline
        # a lap 30 m off the course is not on it
        moved = outline.shift_latlon(t["lat"], t["lon"], (30.0, 0.0))
        assert to.find_outline(*moved) is None

    def test_the_pit_lane(self, outline):
        pit = outline.pit
        assert pit is not None and "OpenStreetMap" in outline.attribution
        assert pit.length_m == pytest.approx(751.9, abs=1.0)
        assert [j["name"] for j in pit.joins] == ["entry", "exit"]
        assert [ln.kind for ln in pit.lines] == [1, 2, 3]
        assert len(pit.lane_line) >= 1
        poly = outline.pit_polygon_xy()
        assert poly is not None and _segments_cross(poly, poly, same=True) == 0
        # the lane and the track do not overlap: the pit polygon's inner points
        # are off the track
        el, er = _xy(outline, pit.edge_left), _xy(outline, pit.edge_right)
        mid = (el[len(el) // 2] + er[len(er) // 2]) / 2
        lat, lon = outline.to_latlon(np.array([mid[0]]), np.array([mid[1]]))
        assert to.surface_labels(outline, lat, lon).tolist() == ["pit"]

    def test_no_outline_elsewhere(self):
        lat = UNSURVEYED[0] + 1e-4 * np.sin(np.linspace(0, 6.28, 500))
        lon = UNSURVEYED[1] + 1e-4 * np.cos(np.linspace(0, 6.28, 500))
        assert to.find_outline(lat, lon) is None
        assert to.find_outline([], []) is None
        with pytest.raises(KeyError):
            to.load_outline("unknown_layout")


def test_encoding_round_trip():
    lat = np.array([35.3721812, 35.3721999, 35.37])
    lon = np.array([138.9270912, 138.9271, 138.93])
    doc = to.encode_path(lat, lon)
    assert doc["lat"][1] == 187  # differences of 1e-7 degree
    back = to.decode_path(json.loads(json.dumps(doc)))
    assert np.allclose(back[0], lat, atol=1e-7) and np.allclose(back[1], lon, atol=1e-7)


def test_refuses_another_format():
    with pytest.raises(ValueError):
        to.outline_from_dict({"format": "something/else"})


# ---------------------------------------------------------------- builder


def _ring_table(radius=100.0, half=7.0, n=None, centre=(35.3722, 138.9271), plane=sv.PLANE_VIII):
    """A circular survey table near Fuji's gate (or ``centre`` in ``plane``),
    driven clockwise: the left edge outside. Kerbs 1 m wide over a quarter, a
    measured line 0.25 m wide over another, a one-sided opening on the right:
    a blend line 4 m right of the centre, the asphalt beyond it to 10 m (the
    merge area)."""
    e0, n0 = sv.latlon_to_jpc(np.array([centre[0]]), np.array([centre[1]]), plane)
    n = n or int(round(2 * math.pi * radius))
    a = -np.arange(n) / radius  # clockwise
    x = e0[0] + radius * np.cos(a)
    y = n0[0] + radius * np.sin(a)
    left_m = np.full(n, half)
    right_m = np.full(n, half)
    right_open = np.zeros(n)
    right_blend = np.full(n, np.nan)
    right_m[400:480] = half + 3.0
    right_blend[400:480] = half - 3.0
    right_open[400:480] = 1
    r_left, r_right = radius + left_m, radius - right_m
    t = {
        "s_m": np.arange(n, dtype=float) * (2 * math.pi * radius / n),
        "x_m": x,
        "y_m": y,
        "lat": sv.jpc_to_latlon(x, y, plane)[0],
        "lon": sv.jpc_to_latlon(x, y, plane)[1],
        "left_x_m": e0[0] + r_left * np.cos(a),
        "left_y_m": n0[0] + r_left * np.sin(a),
        "right_x_m": e0[0] + r_right * np.cos(a),
        "right_y_m": n0[0] + r_right * np.sin(a),
        "left_m": left_m,
        "right_m": right_m,
        "left_line_m": np.where((np.arange(n) > 100) & (np.arange(n) < 250), 0.25, np.nan),
        "right_line_m": np.full(n, np.nan),
        "left_kerb_m": np.full(n, np.nan),
        "right_kerb_m": np.where((np.arange(n) > 300) & (np.arange(n) < 380), half + 1.0, np.nan),
        "left_bridged": np.zeros(n),
        "right_bridged": np.zeros(n),
        "left_open": np.zeros(n),
        "right_open": right_open,
        "left_blend_m": np.full(n, np.nan),
        "right_blend_m": right_blend,
    }
    return t


@pytest.fixture(scope="module")
def ring_outline():
    doc = sm.build_outline(_ring_table())
    return to.outline_from_dict(json.loads(json.dumps(doc))), doc


def _ring_centre(outline):
    e0, n0 = sv.latlon_to_jpc(np.array([35.3722]), np.array([138.9271]))
    x, y = outline.to_xy(*sv.jpc_to_latlon(e0, n0))
    return float(x[0]), float(y[0])


class TestBuilder:
    def test_simplify(self):
        x = np.linspace(0, 100, 101)
        y = 0.01 * np.sin(x)
        assert list(sm.simplify(x, y, 0.05)) == [0, 100]
        keep = sm.simplify(x, 5 * np.sin(x / 10), 0.05)
        assert sm.max_departure(x, 5 * np.sin(x / 10), keep, closed=False) <= 0.05
        a = np.linspace(0, 2 * np.pi, 600, endpoint=False)
        rx, ry = 100 * np.cos(a), 100 * np.sin(a)
        k = sm.simplify_ring(rx, ry, 0.05)
        assert 30 < len(k) < 300 and sm.max_departure(rx, ry, k, closed=True) <= 0.05

    def test_ring_outline(self, ring_outline):
        outline, doc = ring_outline
        r = math.hypot
        el = _xy(outline, outline.edge_left)
        er = _xy(outline, outline.edge_right)
        centre = _ring_centre(outline)
        assert np.allclose([r(*(p - centre)) for p in el], 107.0, atol=0.08)
        rr = np.array([r(*(p - centre)) for p in er])
        # the right edge is the asphalt's: the merge area beyond the blend line is in
        assert rr.min() == pytest.approx(90.0, abs=0.1) and rr.max() == pytest.approx(
            93.0, abs=0.08
        )
        # the limit is the kerb's outer side (1 m) or the measured line's (0.25 m)
        ll = np.array([r(*(p - centre)) for p in _xy(outline, outline.limit_left)])
        lr = np.array([r(*(p - centre)) for p in _xy(outline, outline.limit_right)])
        assert ll.max() == pytest.approx(107.25, abs=0.08) and ll.min() == pytest.approx(
            107.0, abs=0.08
        )
        assert lr.min() == pytest.approx(90.0, abs=0.1)
        assert len(outline.paint) == 1 and len(outline.kerbs) == 1
        assert [o.side for o in outline.openings] == ["right"]
        # the blend line is drawn where it is, 4 m right of the centre line
        rb = np.array([r(*(p - centre)) for p in _xy(outline, outline.openings[0].path)])
        assert np.allclose(rb, 96.0, atol=0.08)
        assert doc["meta"]["max_departure_m"] <= sm.TOLERANCE_M + 1e-9
        assert "CC BY 4.0" in outline.attribution

    def test_shift_recovers_a_known_offset(self, ring_outline):
        outline, _ = ring_outline
        # two lines hugging each limit 0.8 m inside it, then moved by a known offset
        a = np.linspace(0, 2 * np.pi, 2000, endpoint=False)
        cx, cy = _ring_centre(outline)
        r = np.r_[np.full(2000, 107.0 - 0.8), np.full(2000, 93.0 + 0.8)]
        ang = np.r_[a, a]
        ok = ~((ang > 300 / 100) & (ang < 480 / 100))  # away from the kerb and the opening
        x = cx + r[ok] * np.cos(-ang[ok])
        y = cy + r[ok] * np.sin(-ang[ok])
        lat, lon = outline.to_latlon(x + 1.5, y - 0.7)
        fit = to.fit_shift(outline, lat, lon)
        assert fit.east_m == pytest.approx(-1.5, abs=0.05)
        assert fit.north_m == pytest.approx(0.7, abs=0.05)
        assert fit.before.within_limits < 0.8 and fit.after.within_limits > 0.999
        assert "shifted 1.7 m" in fit.describe()
        # a trace already inside the margin is not moved
        lat0, lon0 = outline.to_latlon(x, y)
        assert to.fit_shift(outline, lat0, lon0).magnitude_m < 0.05

    def test_the_merge_area_is_on_the_track(self, ring_outline):
        outline, _ = ring_outline
        cx, cy = _ring_centre(outline)
        # at station 440: 2 m beyond the blend line (between it and the edge), 2 m on
        # the track's side of it, and 1 m beyond the asphalt's edge
        ang = -440 / 100.0
        r = np.array([94.0, 98.0, 89.0])
        lat, lon = outline.to_latlon(cx + r * np.cos(ang), cy + r * np.sin(ang))
        beyond = to.beyond_blend(outline, lat, lon)
        assert beyond[:2] == pytest.approx([2.0, -2.0], abs=0.05)
        fit = to.lap_fit(outline, lat[:1], lon[:1])
        assert fit.on_asphalt == 1.0 and fit.within_limits == 1.0 and fit.beyond_blend == 1.0
        fit = to.lap_fit(outline, lat[1:], lon[1:])
        assert fit.on_asphalt == 0.5 and fit.beyond_blend == 0.0
        # away from the opening there is no blend line beside the road
        lat2, lon2 = outline.to_latlon(np.array([cx + 95.0]), np.array([cy]))
        assert np.isnan(to.beyond_blend(outline, lat2, lon2)).all()


# ---------------------------------------------------------------- the map


def _plain_lap():
    a = np.linspace(0, 2 * np.pi, 300)
    return UNSURVEYED[0] + 1e-3 * np.sin(a), UNSURVEYED[1] + 1e-3 * np.cos(a)


def test_a_pit_lane_beside_the_ring():
    doc = sm.build_outline(_ring_table(), pit=ring_pit())
    outline = to.outline_from_dict(json.loads(json.dumps(doc)))
    pit = outline.pit
    assert pit is not None and [j["name"] for j in pit.joins] == ["entry", "exit"]
    assert [ln.label for ln in pit.lines][0].startswith("pit-entry")
    assert "OpenStreetMap" in doc["attribution"]
    # on the track, in the wall between the two, in the lane, beyond it
    lat, lon = ring_xy_to_latlon(np.array([96.0, 92.0, 88.5, 84.0]), np.full(4, 200.0))
    assert to.surface_labels(outline, lat, lon).tolist() == ["track", "none", "pit", "none"]
    shifted = to.surface_labels(outline, *outline.shift_latlon(lat, lon, (-1.0, 0.0)), (1.0, 0.0))
    assert shifted.tolist() == ["track", "none", "pit", "none"]
    fit = to.lap_fit(outline, lat, lon)
    assert fit.on_pit_lane == 0.25 and fit.on_asphalt == 0.25
    # the lane's edges start and end on the track's right edge (radius 93 m)
    cx, cy = _ring_centre(outline)
    for path in (pit.edge_left, pit.edge_right):
        xy = _xy(outline, path)
        assert math.hypot(*(xy[0] - (cx, cy))) == pytest.approx(93.0, abs=0.06)
        assert math.hypot(*(xy[-1] - (cx, cy))) == pytest.approx(93.0, abs=0.06)
    fig = plot_track_map(lat, lon, outline=outline)
    names = [tr.name for tr in fig.data]
    assert names[0] == "Pit lane (surveyed)" and "Pit lane: line across" in names


class TestMap:
    def test_falls_back_to_the_plain_map(self):
        lat, lon = _plain_lap()
        speed = np.linspace(50, 150, 300)
        fig = plot_track_map(lat, lon, [(speed, "Speed", "Viridis")], fit_to_outline=True)
        assert fig.layout.meta == {"outline": None, "shift_m": None}
        plain = plot_lap_gps(lat, lon, [(speed, "Speed", "Viridis")])
        assert [t.name for t in fig.data] == [t.name for t in plain.data]
        # the default of plot_lap_gps is unchanged: no outline is looked for
        assert [t.name for t in plain.data] == ["Speed", "Track Outline", "Start/Finish"]

    @pytest.mark.skipif(not ASSET.exists(), reason="the outline asset is not in this checkout")
    def test_fuji_lap_on_the_outline(self):
        t = sv.read_table(TABLE)
        outline = to.load_outline("fuji_gp")
        lat, lon = outline.shift_latlon(t["lat"][::5], t["lon"][::5], (1.0, -0.5))
        speed = np.linspace(60, 200, len(lat))
        fig = plot_lap_gps(lat, lon, [(speed, "Speed (km/h)", "Viridis")], outline="auto")
        names = [tr.name for tr in fig.data]
        # the pit lane first, under the track's asphalt
        assert names[:2] == ["Pit lane (surveyed)", "Asphalt (surveyed)"]
        assert "Kerbs" in names and "Speed (km/h)" in names
        assert fig.layout.meta["outline"] == "fuji_gp" and fig.layout.meta["shift_m"] is None
        assert fig.layout.xaxis.scaleratio == pytest.approx(
            math.cos(math.radians(35.372)), abs=6e-3
        )
        assert "CC BY 4.0" in fig.layout.annotations[0].text
        shifted = plot_track_map(
            lat, lon, other_laps={"Lap 2": (lat, lon)}, fit_to_outline=(-1.0, 0.5)
        )
        assert shifted.layout.meta["shift_m"] == (-1.0, 0.5)
        assert "not raw GPS" in shifted.layout.title.text
        lap = [tr for tr in shifted.data if tr.name and tr.name.startswith("Lap (")][0]
        assert np.allclose(lap.y, t["lat"][::5], atol=1e-8)
        plain = plot_track_map(lat, lon, outline=None)
        assert plain.layout.meta["outline"] is None


@pytest.mark.skipif(
    not (ASSET.exists() and TABLE.exists()), reason="the asset or the table is not here"
)
def test_asset_is_reproducible_from_the_table(tmp_path):
    report = sm.run_survey_map(TABLE, tmp_path / "fuji_gp.json")
    assert report.passed
    assert (tmp_path / "fuji_gp.json").read_bytes() == ASSET.read_bytes()


# ---------------------------------------------------------------- Okayama


def _okayama_lines(t, inside_m=0.8):
    """Two synthetic laps from Okayama's table: lines ``inside_m`` inside
    each track limit (as a car's antenna hugging them), in latitude and
    longitude."""
    h = t["heading_rad"]
    nx, ny = -np.sin(h), np.cos(h)  # left of the driving direction
    lats, lons = [], []
    for d in (t["left_limit_m"] - inside_m, -(t["right_limit_m"] - inside_m)):
        lat, lon = sv.jpc_to_latlon(t["x_m"] + nx * d, t["y_m"] + ny * d, sv.PLANE_V)
        lats.append(lat)
        lons.append(lon)
    return np.concatenate(lats), np.concatenate(lons)


@pytest.fixture(scope="module")
def okayama():
    return to.load_outline("okayama_gp")


@pytest.fixture(scope="module")
def table():
    return sv.read_table(OK_TABLE)


@pytest.mark.skipif(
    not (OK_ASSET.exists() and OK_TABLE.exists()), reason="Okayama's outline or table is not here"
)
class TestOkayamaOutline:
    def test_attribution_and_nothing_of_fuji(self, okayama):
        from motorsports_data_notebook.tire_etl.layouts import VENUES

        assert "Okayama iBox" in okayama.credit and "CC BY 4.0" in okayama.credit
        assert "国土地理院" in okayama.credit and "加工して作成" in okayama.credit
        assert "おかやまiボックス" in okayama.attribution and "国土地理院" in okayama.attribution
        assert "OpenStreetMap way 177330893" in okayama.attribution
        text = OK_ASSET.read_text(encoding="utf-8")
        assert not [w for w in FUJI_WORDS if w in text]
        gate = VENUES["okayama"].gates["sf"]
        assert okayama.gate == (gate.lat, gate.lon)
        assert okayama.sf_label == "control line (painted)"
        assert okayama.meta["source"] == "data/lapsim/survey/okayama_gp.csv"
        # no painted line's width was measured: none drawn, and the meta says why
        assert okayama.paint == [] and "not measured" in okayama.meta["paint"]
        assert "assumed 0.26 m" in okayama.meta["limits"]
        assert len(okayama.kerbs) == 22 and [o.side for o in okayama.openings] == ["right"] * 2
        assert okayama.meta["max_departure_m"] <= sm.TOLERANCE_M + 1e-9
        assert OK_ASSET.stat().st_size < 60_000

    def test_rings_closed_and_simple(self, okayama):
        rings = [okayama.edge_left, okayama.edge_right, okayama.limit_left, okayama.limit_right]
        for path in rings + okayama.kerbs:
            xy = _xy(okayama, path)
            assert len(xy) >= 3 and np.hypot(*(xy[0] - xy[-1])) > 1e-3
            assert _segments_cross(xy, xy, same=True) == 0
        el, er = _xy(okayama, okayama.edge_left), _xy(okayama, okayama.edge_right)
        assert _segments_cross(el, er, same=False) == 0

    def test_on_the_table_in_plane_v(self, okayama, table):
        t = table
        # the table's edges (plane rectangular V) lie on the outline's rings
        for side in ("left", "right"):
            lat, lon = sv.jpc_to_latlon(t[f"{side}_x_m"], t[f"{side}_y_m"], sv.PLANE_V)
            ring = to._RingIndex(_xy(okayama, getattr(okayama, f"edge_{side}")))
            d, *_ = ring.query(*okayama.to_xy(lat, lon))
            assert d.max() <= sm.TOLERANCE_M + 0.005
        # the limits are the edge and 0.26 m of paint, or the kerb's outer side
        h = t["heading_rad"]
        lat, lon = sv.jpc_to_latlon(
            t["x_m"] - np.sin(h) * t["left_limit_m"],
            t["y_m"] + np.cos(h) * t["left_limit_m"],
            sv.PLANE_V,
        )
        d, *_ = to._RingIndex(_xy(okayama, okayama.limit_left)).query(*okayama.to_xy(lat, lon))
        assert d.max() <= sm.TOLERANCE_M + 0.005
        # the middle of the road is on the asphalt and within the limits
        lat, lon = sv.jpc_to_latlon(
            (t["left_x_m"] + t["right_x_m"]) / 2, (t["left_y_m"] + t["right_y_m"]) / 2, sv.PLANE_V
        )
        fit = to.lap_fit(okayama, lat, lon)
        assert fit.on_asphalt == 1.0 and fit.within_limits == 1.0 and fit.on_pit_lane == 0.0

    def test_each_circuit_its_own_outline(self, okayama, table):
        assert to.find_outline(table["lat"], table["lon"]) is okayama
        if TABLE.exists():
            fuji = sv.read_table(TABLE)
            assert to.find_outline(fuji["lat"], fuji["lon"]).layout_id == "fuji_gp"
        lat = UNSURVEYED[0] + 1e-4 * np.sin(np.linspace(0, 6.28, 500))
        lon = UNSURVEYED[1] + 1e-4 * np.cos(np.linspace(0, 6.28, 500))
        assert to.find_outline(lat, lon) is None
        # 30 m off the course is not on it
        assert (
            to.find_outline(*okayama.shift_latlon(table["lat"], table["lon"], (30.0, 0.0))) is None
        )

    def test_shift_recovers_a_known_offset(self, okayama, table):
        lat, lon = _okayama_lines(table)
        fit0 = to.fit_shift(okayama, lat, lon)
        assert fit0.magnitude_m < 0.1 and fit0.before.within_limits > 0.999
        moved = okayama.shift_latlon(lat, lon, (1.5, -0.7))
        fit = to.fit_shift(okayama, *moved)
        assert fit.east_m == pytest.approx(-1.5, abs=0.1)
        assert fit.north_m == pytest.approx(0.7, abs=0.1)
        assert fit.before.within_limits < 0.9 and fit.after.within_limits > 0.99

    @pytest.mark.skipif(not OK_PIT.exists(), reason="Okayama's pit lane table is not here")
    def test_the_pit_lane(self, okayama, table):
        pit = okayama.pit
        assert pit is not None and "OpenStreetMap way 267173063" in okayama.attribution
        assert "okayama_gp_pit.csv" in okayama.attribution
        assert pit.length_m == pytest.approx(725.2, abs=0.1)
        # six lines across, none a speed-limit or control line
        assert [(ln.kind, ln.label) for ln in pit.lines] == [(4, "line across the lane")] * 6
        assert [j["name"] for j in pit.joins] == ["entry", "exit"]
        assert pit.joins[0]["track_s_from_m"] == pytest.approx(3015.0, abs=1.0)
        assert pit.joins[0]["track_s_to_m"] == pytest.approx(3066.6, abs=1.0)
        assert pit.joins[1]["track_s_to_m"] == pytest.approx(91.3, abs=1.0)
        poly = okayama.pit_polygon_xy()
        assert poly is not None and _segments_cross(poly, poly, same=True) == 0
        # the lane's centre line is on the lane exactly where the table puts it
        # between the lane's edges: not the entry's first metres (a wedge widening
        # beside the track's edge, the centre line beyond it) nor the exit's last
        # (inside the track's mouth, which is the track's)
        p = sv.read_table(OK_PIT)
        inside = (p["left_m"] > 0) & (p["right_m"] > 0)
        lab = to.surface_labels(okayama, p["lat"], p["lon"])
        assert ((lab == "pit") == inside).all() and inside.sum() >= 700
        assert (lab[~inside & (p["left_m"] <= 0)] == "track").all()
        # and the track's centre line on the track, at the joins too
        assert (to.surface_labels(okayama, table["lat"], table["lon"]) == "track").all()

    def test_the_map(self, okayama, table):
        lat, lon = table["lat"][::5], table["lon"][::5]
        speed = np.linspace(60, 200, len(lat))
        fig = plot_track_map(lat, lon, [(speed, "Speed (km/h)", "Viridis")])
        names = [tr.name for tr in fig.data]
        assert fig.layout.meta["outline"] == "okayama_gp"
        assert "Kerbs" in names and "Asphalt (surveyed)" in names
        assert not [n for n in names if n and "Painted line" in n]
        assert ("Pit lane (surveyed)" in names) == (okayama.pit is not None)
        credit = fig.layout.annotations[0].text
        assert "Okayama iBox" in credit and "国土地理院" in credit and "Shizuoka" not in credit
        # one line per source, so that it is not cut off at the figure's edge
        assert credit.count("<br>") == okayama.credit.count("; ")
        assert fig.layout.xaxis.scaleratio == pytest.approx(
            math.cos(math.radians(34.915)), abs=6e-3
        )


def test_okayama_without_and_with_a_pit_lane():
    """Okayama's builder with the pit lane's table and without it: a ring in
    plane rectangular V near Okayama's gate, and the pit lane beside it."""
    table = _ring_table(centre=OKAYAMA, plane=sv.PLANE_V)
    bare = sm.build_outline(table, circuit="okayama_gp")
    assert "pit_lane" not in bare["features"] and "pit lane" not in bare["attribution"]
    assert bare["layout_id"] == "okayama_gp" and bare["features"]["sf_line"]["s_m"] == 0.0
    seed = "OpenStreetMap way 1 v1 (the pit lane), (c) OpenStreetMap contributors, ODbL"
    doc = sm.build_outline(
        table, pit=ring_pit(centre=OKAYAMA, plane=sv.PLANE_V), circuit="okayama_gp", pit_seed=seed
    )
    assert f"The pit lane's seed: {seed}; no OSM coordinate" in doc["attribution"]
    assert "okayama_gp_pit.csv" in doc["attribution"] and "fuji" not in doc["attribution"]
    outline = to.outline_from_dict(json.loads(json.dumps(doc)))
    pit = outline.pit
    assert pit is not None and [j["name"] for j in pit.joins] == ["entry", "exit"]
    # the plane: the ring and the lane where the tables put them
    lat, lon = ring_xy_to_latlon(
        np.array([96.0, 92.0, 88.5, 84.0]), np.full(4, 200.0), centre=OKAYAMA, plane=sv.PLANE_V
    )
    assert to.surface_labels(outline, lat, lon).tolist() == ["track", "none", "pit", "none"]
    cx, cy = (float(v[0]) for v in outline.to_xy(np.array([OKAYAMA[0]]), np.array([OKAYAMA[1]])))
    for path in (pit.edge_left, pit.edge_right):
        xy = _xy(outline, path)
        assert math.hypot(*(xy[0] - (cx, cy))) == pytest.approx(93.0, abs=0.06)


def test_the_pit_lanes_seed_from_its_table(tmp_path):
    table = tmp_path / "okayama_gp.csv"
    assert sm.pit_seed_of(table) is None
    head = (
        "# Derived from: x. Seed line for the search only: OpenStreetMap way 5 v2 (the pit lane), "
    )
    (tmp_path / "okayama_gp_pit.csv").write_text(
        head + "(c) OpenStreetMap contributors, ODbL; no OSM coordinate is in this table.\ns_m\n"
    )
    assert sm.pit_seed_of(table) == (
        "OpenStreetMap way 5 v2 (the pit lane), (c) OpenStreetMap contributors, ODbL"
    )
    (tmp_path / "okayama_gp_pit.csv").write_text("# Derived from: y, seeded otherwise.\ns_m\n")
    assert (
        sm.pit_seed_of(table)
        == "as its table's attribution says: Derived from: y, seeded otherwise."
    )
    with pytest.raises(KeyError):
        sm.circuit("unknown_layout")


@pytest.mark.skipif(
    not (OK_ASSET.exists() and OK_TABLE.exists()), reason="Okayama's outline or table is not here"
)
def test_okayama_asset_is_reproducible_from_the_table(tmp_path):
    report = sm.run_survey_map(OK_TABLE, tmp_path / "okayama_gp.json", "okayama_gp")
    assert report.passed and report.gate == "SMO"
    assert (tmp_path / "okayama_gp.json").read_bytes() == OK_ASSET.read_bytes()


def test_sodegaura_outline_from_survey(tmp_path):
    path = tmp_path / "sodegaura.json"
    table_path = TABLE.with_name("sodegaura.csv")
    report = sm.run_survey_map(table_path, path, "sodegaura")
    assert report.passed and path.read_bytes() == ASSET.with_name(path.name).read_bytes()

    outline = to.load_outline("sodegaura")
    table = sv.read_table(table_path)
    assert "国土地理院" in outline.credit and "seamless" in outline.meta["edges"]
    assert not outline.paint
    pit = outline.pit
    assert pit is not None and not pit.lane_line and not pit.lines
    assert [j["name"] for j in pit.joins] == ["entry", "exit"]
    assert "sodegaura_pit.csv" in outline.attribution
    assert outline.attribution.count(sm.SODEGAURA.attribution) == 1
    assert "OpenStreetMap" not in outline.attribution
    pit_table = sm.read_pit(table_path)
    assert pit_table is not None
    poly = outline.pit_polygon_xy()
    assert poly is not None and _segments_cross(poly, poly, same=True) == 0
    inside = (pit_table["left_m"] > 1.0) & (pit_table["right_m"] > 1.0)
    assert inside.any()
    assert (
        to.surface_labels(outline, pit_table["lat"][inside], pit_table["lon"][inside]) == "pit"
    ).all()
    assert outline.sf_label == "B2 timing gate (approximate)"
    assert to.find_outline(table["lat"], table["lon"]) is outline
    for side in ("left", "right"):
        lat, lon = sv.jpc_to_latlon(table[f"{side}_x_m"], table[f"{side}_y_m"], sm.SODEGAURA.plane)
        ring = to._RingIndex(_xy(outline, getattr(outline, f"edge_{side}")))
        d, *_ = ring.query(*outline.to_xy(lat, lon))
        assert d.max() <= sm.TOLERANCE_M + 0.01
    figure = plot_track_map(table["lat"][::10], table["lon"][::10])
    assert figure.layout.meta["outline"] == "sodegaura"
    names = {trace.name for trace in figure.data}
    assert {"Course edge", "B2 timing gate (approximate)", "Pit lane (surveyed)"} <= names


@pytest.mark.parametrize(
    "layout", [c.layout_id for c in (sm.SUZUKA, sm.MOTEGI, sm.TSUKUBA, sm.SODEGAURA)]
)
def test_gsi_outline_kerbs_match_the_survey_table(layout):
    circuit = sm.circuit(layout)
    table = sv.read_table(TABLE.with_name(circuit.table))
    outline = to.load_outline(layout)
    assert not outline.paint

    frame = sm._Frame(table)
    expected = []
    for side in ("left", "right"):
        width = table[f"{side}_kerb_m"] - table[f"{side}_m"]
        for start, stop in sv.runs(np.isfinite(width)):
            idx = np.arange(start, stop) % frame.n
            expected.append((side, idx, width[idx]))

    assert len(outline.kerbs) == len(expected)
    for polygon, (side, idx, width) in zip(outline.kerbs, expected, strict=True):
        xy = _xy(outline, polygon)
        assert _segments_cross(xy, xy, same=True) == 0
        ring = to._RingIndex(xy)
        limit = to._RingIndex(_xy(outline, getattr(outline, f"limit_{side}")))
        for offset in (np.zeros_like(width), width):
            east, north = frame.out(side, idx, offset)
            lat, lon = sv.jpc_to_latlon(east, north, circuit.plane)
            distance, *_ = ring.query(*outline.to_xy(lat, lon))
            assert distance.max() <= sm.TOLERANCE_M + 0.01
        distance, *_ = limit.query(*outline.to_xy(lat, lon))
        assert distance.max() <= sm.TOLERANCE_M + 0.01

    if expected:
        assert "GSI seamless imagery" in outline.meta["kerbs"]
        assert "assumed paint allowance elsewhere" in outline.meta["limits"]


def test_gsi_outline_uses_fitted_kerb_widths_without_smoothing_the_tip():
    table = _ring_table(centre=(35.588, 140.048), plane=sm.SODEGAURA.plane)
    table["left_line_m"][:] = np.nan
    table["right_kerb_m"][:] = np.nan
    idx = np.arange(120, 125)
    widths = np.array([0.4, 0.6, 1.65, 0.6, 0.4])
    table["right_kerb_m"][idx] = table["right_m"][idx] + widths
    table["right_limit_m"] = np.where(
        np.isfinite(table["right_kerb_m"]), table["right_kerb_m"], table["right_m"] + 0.26
    )
    doc = sm.build_outline(table, circuit=sm.SODEGAURA)
    assert len(doc["features"]["kerbs"]) == 1
    assert "GSI seamless imagery" in doc["meta"]["kerbs"]
    outline = to.outline_from_dict(doc)
    ring = to._RingIndex(_xy(outline, outline.kerbs[0]))
    east, north = sm._Frame(table).out("right", idx, widths)
    lat, lon = sv.jpc_to_latlon(east, north, sm.SODEGAURA.plane)
    distance, *_ = ring.query(*outline.to_xy(lat, lon))
    assert distance.max() <= sm.TOLERANCE_M + 0.01
