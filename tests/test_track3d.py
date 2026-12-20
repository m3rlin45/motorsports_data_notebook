"""Tests for the surveyed 3D track (track3d), its builder and its map."""

import json
import math
import warnings
from pathlib import Path

import numpy as np
import pytest
from matplotlib.tri import LinearTriInterpolator, Triangulation

from motorsports_data_notebook import track3d as t3
from motorsports_data_notebook import track_outline as to
from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_map as sm
from motorsports_data_notebook.tire_model.lapsim import survey_map3d as sm3
from motorsports_data_notebook.visualization import plot_track_map, plot_track_map_3d
from tests._pit_ring import OKAYAMA, ring_pit, ring_xy_to_latlon

ASSET = Path(t3.__file__).parent / "data" / "track_outlines" / "3d" / "fuji_gp.json"
TERRAIN = ASSET.with_name("fuji_gp_terrain.npz")
TABLE = Path(__file__).resolve().parents[1] / "data" / "lapsim" / "survey" / "fuji_gp.csv"
PIT_TABLE = TABLE.with_name("fuji_gp_pit.csv")
UNSURVEYED = (36.30, 139.80)
CENTRE = (35.3722, 138.9271)
OK_ASSET = ASSET.with_name("okayama_gp.json")
OK_TERRAIN = ASSET.with_name("okayama_gp_terrain.npz")
OK_TABLE = TABLE.with_name("okayama_gp.csv")
OK_PIT = TABLE.with_name("okayama_gp_pit.csv")
FUJI_WORDS = ("Shizuoka", "静岡", "SHIZUOKA", "LiDAR", "VIII", "6676", "2020-01", "measured on")


def _check_mesh(mesh, n_vertices=None):
    """Indices in range, no degenerate triangle, every one wound
    counter-clockwise seen from above."""
    n = len(mesh.x) if n_vertices is None else n_vertices
    tri = np.c_[mesh.i, mesh.j, mesh.k]
    assert tri.min() >= 0 and tri.max() < n
    x, y = mesh.x, mesh.y
    cross = (x[tri[:, 1]] - x[tri[:, 0]]) * (y[tri[:, 2]] - y[tri[:, 0]]) - (
        y[tri[:, 1]] - y[tri[:, 0]]
    ) * (x[tri[:, 2]] - x[tri[:, 0]])
    assert (cross > 1e-6).all(), f"{(cross <= 1e-6).sum()} degenerate or downward triangles"
    assert np.isfinite(mesh.z).all()


# ---------------------------------------------------------------- synthetic


def _slope_table(
    radius=100.0, half=7.0, cs=0.04, opening=False, centre=CENTRE, plane=sv.PLANE_VIII
):
    """A circular survey table near Fuji's gate, driven clockwise, its centre
    rising and falling 3 m once a lap, cross-slope ``cs`` (left higher), a
    kerb on the right and a painted line on the left. With ``opening``, a pit
    lane's blend line on the right over stations 400-479, 4 m right of the
    centre, and the asphalt beyond it to 10 m (the merge area). ``centre``
    and ``plane`` put it elsewhere (Okayama's, plane V)."""
    e0, n0 = sv.latlon_to_jpc(np.array([centre[0]]), np.array([centre[1]]), plane)
    n = int(round(2 * math.pi * radius))
    a = -np.arange(n) / radius
    s = np.arange(n, dtype=float) * (2 * math.pi * radius / n)
    lap = 2 * math.pi * radius
    z = 500.0 + 3.0 * np.sin(2 * math.pi * s / lap)
    left_m = np.full(n, half)
    right_m = np.full(n, half)
    right_open = np.zeros(n)
    right_blend = np.full(n, np.nan)
    if opening:
        right_m[400:480] = half + 3.0
        right_blend[400:480] = half - 3.0
        right_open[400:480] = 1
    r_left, r_right = radius + left_m, radius - right_m
    x = e0[0] + radius * np.cos(a)
    y = n0[0] + radius * np.sin(a)
    i = np.arange(n)
    return {
        "s_m": s,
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
        "width_m": left_m + right_m,
        "z_m": z,
        "grade": 3.0 * 2 * math.pi / lap * np.cos(2 * math.pi * s / lap),
        "cross_slope": np.full(n, cs),
        "left_line_m": np.where((i > 100) & (i < 250), 0.25, np.nan),
        "right_line_m": np.full(n, np.nan),
        "left_kerb_m": np.full(n, np.nan),
        "right_kerb_m": np.where((i > 300) & (i < 380), half + 1.0, np.nan),
        "left_bridged": np.zeros(n),
        "right_bridged": np.zeros(n),
        "left_open": np.zeros(n),
        "right_open": right_open,
        "left_blend_m": np.full(n, np.nan),
        "right_blend_m": right_blend,
    }


@pytest.fixture(scope="module")
def ring():
    table = _slope_table()
    doc = sm3.build_track3d(table)
    return t3.track3d_from_dict(json.loads(json.dumps(doc))), table, doc


class TestSynthetic:
    def test_stations_within_tolerance(self, ring):
        track, table, doc = ring
        assert doc["meta"]["max_departure_m"] <= sm3.TOLERANCE_M + 1e-9
        assert doc["meta"]["max_height_departure_m"] <= sm3.TOLERANCE_M + 1e-9
        assert len(track.s) < len(table["s_m"])
        sec = track.section(table["s_m"])
        assert np.abs(sec["z"] - table["z_m"]).max() <= sm3.TOLERANCE_M + 2e-3
        assert np.abs(sec["left"] - 7.0).max() < 0.02

    def test_meshes(self, ring):
        track, _, _ = ring
        rib = track.ribbon()
        _check_mesh(rib)
        assert rib.n_triangles == 2 * len(track.s)
        for kind in ("paint", "kerb"):
            strips = [p for p in track.strips if p.kind == kind]
            assert len(strips) == 1
            mesh, parity = track.strip_mesh(strips, lift=0.05, stripe_m=1.0)
            _check_mesh(mesh)
            assert len(parity) == mesh.n_triangles and set(parity.tolist()) <= {0, 1}
        _check_mesh(track.across(1.0))

    def test_lap_heights_on_the_slope(self, ring):
        track, _, _ = ring
        rng = np.random.default_rng(1)
        s = rng.uniform(0, track.lap_m, 2000)
        d = rng.uniform(-6.5, 6.5, len(s))
        x, y, z = track.point(s, d)
        p = track.project(x, y)
        lap = track.lap_m
        assert np.abs((p.s - s + lap / 2) % lap - lap / 2).max() < 0.25
        assert np.abs(p.d - d).max() < 0.05
        # the road's plane: the centre's height plus the cross-slope across
        expect = 500.0 + 3.0 * np.sin(2 * math.pi * s / lap) + 0.04 * d
        assert np.abs(p.z - expect).max() < 0.06
        assert np.abs(p.cross_slope - 0.04).max() < 1e-9
        assert p.on_asphalt.all()
        assert np.allclose(p.to_left_edge + p.to_right_edge, 14.0, atol=0.02)
        assert np.allclose(p.to_left_edge, 7.0 - p.d, atol=0.02)

    def test_beyond_the_edges_and_far_away(self, ring):
        track, _, _ = ring
        s = np.array([50.0, 50.0, 50.0])
        x, y, _ = track.point(s, np.array([10.0, -10.0, 0.0]))
        x[2], y[2] = x[2] + 500.0, y[2]
        p = track.project(x, y)
        sec = track.section(s[:1])
        edge_l = sec["z"][0] + 0.04 * 7.0
        edge_r = sec["z"][0] - 0.04 * 7.0
        assert p.z[0] == pytest.approx(edge_l, abs=0.02)  # the edge's height, carried flat
        assert p.z[1] == pytest.approx(edge_r, abs=0.02)
        assert not p.on_asphalt[0] and not p.on_asphalt[1]
        assert p.to_left_edge[0] == pytest.approx(-3.0, abs=0.02)
        assert p.to_right_edge[1] == pytest.approx(-3.0, abs=0.02)
        assert np.isnan(p.s[2]) and np.isnan(p.z[2]) and not p.on_asphalt[2]

    def test_map_lap_with_a_shift(self, ring):
        track, _, _ = ring
        s = np.linspace(0, track.lap_m, 300, endpoint=False)
        x, y, z = track.point(s, 0.0 * s + 1.0)
        shift = (1.5, -0.7)
        lat, lon = track.to_latlon(x - shift[0], y - shift[1])
        lat[5] = np.nan
        lon[6] = 0.0
        m = t3.map_lap(lat, lon, track=track, fit_to_outline=shift)
        assert m is not None and m.shift_m == shift and "onto the survey" in m.describe()
        p = m.projection
        good = np.ones(len(s), bool)
        good[[5, 6]] = False
        assert np.isnan(p.z[[5, 6]]).all() and not p.on_asphalt[[5, 6]].any()
        assert np.abs(p.z[good] - z[good]).max() < 0.06
        assert np.abs(p.d[good] - 1.0).max() < 0.05
        raw = t3.map_lap(lat, lon, track=track)
        assert raw is not None and raw.shift_m is None and raw.describe() == "raw GPS positions"
        assert np.nanmax(np.abs(raw.projection.d - 1.0)) > 0.5
        assert set(p.as_dict()) >= {"s", "d", "z", "grade", "cross_slope", "on_asphalt"}


def test_the_merge_area_beyond_a_blend_line_is_on_the_track():
    table = _slope_table(opening=True)
    track = t3.track3d_from_dict(json.loads(json.dumps(sm3.build_track3d(table))))
    # the centre line is the table's, straight through the opening
    p0 = track.project(*track.to_xy(table["lat"], table["lon"]))
    assert np.abs(p0.d).max() < 0.06 and p0.on_asphalt.all()
    assert len(track.openings) == 1
    op = track.openings[0]
    assert op.side == "right" and np.allclose(op.offset, -4.0, atol=0.01)
    s = np.full(5, 440.0)
    d = np.array([-9.0, -2.0, -11.0, 3.0, -4.5])
    p = track.project(*track.point(s, d)[:2])
    assert list(p.on_asphalt) == [True, True, False, True, True]
    assert p.beyond_blend[[0, 1, 3, 4]] == pytest.approx([5.0, -2.0, -7.0, 0.5], abs=0.05)
    assert p.to_right_edge[0] == pytest.approx(1.0, abs=0.05)
    assert track.section(np.array([440.0]))["right"][0] == pytest.approx(10.0, abs=0.05)
    # no blend line beside the road elsewhere
    q = track.project(*track.point(np.array([100.0]), np.array([-5.0]))[:2])
    assert np.isnan(q.beyond_blend).all() and q.on_asphalt.all()
    # the ribbon covers the merge area: a quad reaches 10 m right at the opening
    rib = track.ribbon()
    _check_mesh(rib)
    assert track.right_m.max() == pytest.approx(10.0, abs=0.05)


# ---------------------------------------------------------------- the pit lane


@pytest.fixture(scope="module")
def pit_ring():
    table = _slope_table()
    pit = ring_pit()
    doc = sm3.build_track3d(table, pit=pit)
    return t3.track3d_from_dict(json.loads(json.dumps(doc))), pit, doc


def _on_ring(track, r, track_s):
    return track.to_xy(*ring_xy_to_latlon(np.asarray(r, float), np.asarray(track_s, float)))


class TestPitLane:
    def test_stations_and_parse(self, pit_ring):
        track, pit, doc = pit_ring
        meta = doc["pit_lane"]["meta"]
        assert max(meta["max_departure_m"], meta["max_height_departure_m"]) <= sm3.TOLERANCE_M
        p = track.pit
        assert p is not None and p.length_m == pytest.approx(pit["s_m"][-1], abs=1e-3)
        assert len(p.s) < len(pit["s_m"])
        assert [j["name"] for j in p.joins] == ["entry", "exit"]
        assert p.joins[0]["track_s_from_m"] == pytest.approx(100.0, abs=0.1)
        assert p.joins[1]["track_s_to_m"] == pytest.approx(300.0, abs=0.1)
        assert [(ln["kind"], ln["s_m"]) for ln in p.lines] == [
            (1, 30.0),
            (3, round(float(pit["s_m"][-1]) - 30.0, 2)),
        ]
        sec = p.section(pit["s_m"])
        assert np.abs(sec["z"] - pit["z_m"]).max() <= sm3.TOLERANCE_M + 2e-3
        assert np.abs(sec["track_s"] - pit["track_s_m"]).max() < 0.1
        # the lane line: 1 m right of the centre line
        assert len(p.lane_line) == 1 and np.allclose(p.lane_line[0][1], -1.0, atol=0.01)

    def test_meshes(self, pit_ring):
        track, _, _ = pit_ring
        p = track.pit
        rib = p.ribbon()
        _check_mesh(rib)
        # a quad a station, less the two triangles of no width at the outer ends
        assert rib.n_triangles == 2 * (len(p.s) - 1) - 2
        _check_mesh(p.across(30.0))
        lx, ly, lz = p.lane_line_points()[0]
        assert np.isfinite(lz).all() and len(lx) > 100

    def test_the_lane_meets_the_track(self, pit_ring):
        track, _, _ = pit_ring
        p = track.pit
        for j in p.joins:
            k = (p.s >= j["s_from_m"]) & (p.s <= j["s_to_m"])
            pr = track.project(p.lx[k], p.ly[k])
            assert np.abs(pr.to_right_edge).max() < 0.06
            zt = track.point(pr.s, -track.section(pr.s)["right"])[2]
            assert np.abs(p.edge_z("left")[k] - zt).max() < 0.06

    def test_surfaces_by_containment(self, pit_ring):
        track, _, _ = pit_ring
        # at track s 200: on the track, in the wall, in the lane, beyond it
        x, y = _on_ring(track, [96.0, 92.0, 88.5, 84.0], np.full(4, 200.0))
        pr = track.project(x, y)
        assert pr.surface.tolist() == ["track", "none", "pit", "none"]
        assert pr.on_pit_lane.tolist() == [False, False, True, False]
        assert pr.on_asphalt.tolist() == [True, False, False, False]
        # the lane's height in the lane, the nearer surface's edge carried flat outside
        z200 = 500.0 + 3.0 * np.sin(2 * math.pi * 200.0 / track.lap_m)
        assert pr.z[0] == pytest.approx(z200 + 0.04 * -4.0, abs=0.06)
        assert pr.z[2] == pytest.approx(z200 + 0.04 * -11.5, abs=0.06)
        assert pr.z[3] == pytest.approx(z200 + 0.04 * -14.0, abs=0.06)
        assert pr.pit_d[2] == pytest.approx(0.0, abs=0.05)
        assert pr.pit_to_left_edge[2] == pytest.approx(2.5, abs=0.05)
        assert pr.pit_to_right_edge[3] == pytest.approx(-2.0, abs=0.05)
        assert np.isfinite(pr.pit_s).all()
        # far from the lane: no pit station
        q = track.project(*_on_ring(track, [96.0], [500.0]))
        assert np.isnan(q.pit_s).all() and q.surface.tolist() == ["track"]

    def test_a_sample_across_the_wall_stays_in_the_lane(self, pit_ring):
        track, _, _ = pit_ring
        # down the pit lane from its entry onto the track at its exit, 0.5 m apart,
        # with three samples thrown across the wall onto the track at track s 200
        ts = np.arange(101.0, 330.0, 0.5)
        r = np.where(ts < 285, 88.5, 96.0)
        r = np.where((ts >= 100) & (ts < 115), 93.0 - 2.5 * (ts - 100) / 15, r)
        r[(ts >= 200) & (ts < 201.5)] = 95.0
        lat, lon = ring_xy_to_latlon(r, ts)
        raw = t3.map_lap(lat, lon, track=track, continuity=False)
        held = t3.map_lap(lat, lon, track=track)
        assert raw is not None and held is not None
        hop = (ts >= 200) & (ts < 201.5)
        assert (raw.projection.surface[hop] == "track").all()
        assert (held.projection.surface[hop] == "pit").all()
        pp = track.pit.project(*_on_ring(track, r[hop], ts[hop]))
        assert np.allclose(held.projection.z[hop], pp.z)
        # the real change of surface, at the exit's mouth, is kept
        assert (held.projection.surface[ts > 300] == "track").all()
        changed = held.projection.surface != raw.projection.surface
        assert changed.sum() == hop.sum()

    def test_a_long_stay_or_a_mouth_is_not_a_hop(self, pit_ring):
        track, _, _ = pit_ring
        ts = np.arange(120.0, 280.0, 0.5)
        r = np.full(len(ts), 88.5)
        r[(ts >= 150) & (ts < 150 + t3.HOP_MAX_M + 5)] = 96.0  # longer than a hop
        lat, lon = ring_xy_to_latlon(r, ts)
        m = t3.map_lap(lat, lon, track=track)
        assert m is not None and (m.projection.surface[r > 90] == "track").all()
        # at a mouth: in the lane, on the track beside the mouth, back in the lane
        ts = np.arange(101.0, 140.0, 0.25)
        r = np.full(len(ts), 89.5)
        r = np.where(ts < 115, 92.5 - 1.5 * (ts - 101) / 14, r)
        r[(ts >= 104) & (ts < 106)] = 94.0
        lat, lon = ring_xy_to_latlon(r, ts)
        m = t3.map_lap(lat, lon, track=track)
        assert m is not None and (m.projection.surface[(ts >= 104) & (ts < 106)] == "track").all()
        # the lap's first and last runs have nothing on one side: never moved
        ts = np.arange(150.0, 200.0, 0.5)
        for r in (np.where(ts < 152, 88.5, 96.0), np.where(ts < 198, 96.0, 88.5)):
            lat, lon = ring_xy_to_latlon(r, ts)
            m = t3.map_lap(lat, lon, track=track)
            assert m is not None
            assert m.projection.surface.tolist() == np.where(r < 90, "pit", "track").tolist()

    def test_figure_draws_the_lane(self, pit_ring):
        track, _, _ = pit_ring
        ts = np.arange(120.0, 280.0, 1.0)  # the middle of the lane, past the mouths
        lat, lon = ring_xy_to_latlon(np.full(len(ts), 88.5), ts)
        fig = plot_track_map_3d(lat, lon, [(ts, "s", "Viridis")], outline=track, terrain=False)
        names = [tr.name for tr in fig.data]
        assert "Pit lane (surveyed)" in names and "Pit lane: line across" in names
        assert "Pit lane: fast / working lane line" in names
        lap = [tr for tr in fig.data if tr.name and tr.name.startswith("Lap")][0]
        assert set(lap.text) == {"pit lane"}


def test_no_track_elsewhere():
    a = np.linspace(0, 2 * np.pi, 200)
    lat, lon = UNSURVEYED[0] + 1e-3 * np.sin(a), UNSURVEYED[1] + 1e-3 * np.cos(a)
    assert t3.map_lap(lat, lon) is None
    with pytest.warns(UserWarning, match="No surveyed 3D track"):
        fig = plot_track_map_3d(lat, lon, [(np.arange(200.0), "Speed", "Viridis")])
    assert fig.layout.meta["track3d"] is None
    assert all(tr.type != "mesh3d" for tr in fig.data)


def test_terrain_npz_round_trip(tmp_path):
    meta = {
        "format": t3.TERRAIN_FORMAT,
        "credit": "c",
        "attribution": "a",
        "xy_scale": 10.0,
        "z_scale": 100.0,
        "z_base_m": 500.0,
    }
    arrays = {
        "meta": np.frombuffer(json.dumps(meta).encode(), dtype=np.uint8),
        "x": np.array([0, 100, 0], np.int16),
        "y": np.array([0, 0, 100], np.int16),
        "z": np.array([0, 50, 125], np.uint16),
        "tri": np.array([[0, 1, 2]], np.int32),
    }
    a = t3.write_npz(tmp_path / "a.npz", arrays)
    b = t3.write_npz(tmp_path / "b.npz", arrays)
    assert a.read_bytes() == b.read_bytes()
    ter = t3.load_terrain(a)
    assert ter is not None
    assert ter.x.tolist() == [0.0, 10.0, 0.0] and ter.z.tolist() == [500.0, 500.5, 501.25]
    _check_mesh(ter.mesh)


def test_fill_holes_and_inside_ring():
    z = np.ones((20, 20))
    z[8:11, 8:11] = np.nan  # a hole
    z[:, :2] = np.nan  # the edge of the data
    f = sm3.fill_holes(z, 5)
    assert np.isfinite(f[8:11, 8:11]).all() and np.allclose(f[8:11, 8:11], 1.0)
    assert np.isnan(f[:, :2]).all()
    a = np.linspace(0, 2 * np.pi, 50, endpoint=False)
    inside = sm3.inside_ring(
        np.array([0.0, 2.0, 0.5]), np.array([0.0, 0.0, 0.5]), np.cos(a), np.sin(a)
    )
    assert inside.tolist() == [True, False, True]


# ---------------------------------------------------------------- the assets


@pytest.fixture(scope="module")
def fuji():
    return t3.load_track3d("fuji_gp")


@pytest.mark.skipif(not ASSET.exists(), reason="the 3D asset is not in this checkout")
class TestPackaged:
    def test_attribution(self, fuji):
        assert "CC BY 4.0" in fuji.credit and "Shizuoka" in fuji.attribution
        assert t3.available_tracks3d() == [
            "fuji_gp",
            "motegi_full",
            "okayama_gp",
            "sodegaura",
            "suzuka_full",
            "tsukuba_2000",
        ]

    def test_meshes(self, fuji):
        _check_mesh(fuji.ribbon())
        for kind in ("paint", "kerb"):
            mesh, _ = fuji.strip_mesh([p for p in fuji.strips if p.kind == kind], lift=0.05)
            _check_mesh(mesh)

    @pytest.mark.skipif(not TABLE.exists(), reason="the survey table is not here")
    def test_heights_match_the_table(self, fuji):
        t = sv.read_table(TABLE)
        sec = fuji.section(t["s_m"])
        tol = 0.05 + 2e-3
        assert np.abs(sec["z"] - t["z_m"]).max() <= tol
        # the road's plane as the path function reads it: tan of the fitted bank
        cs = np.tan(t["bank_rad"])
        zl = t["z_m"] + cs * t["left_m"]
        zr = t["z_m"] - cs * t["right_m"]
        assert np.abs(sec["z"] + sec["cross_slope"] * sec["left"] - zl).max() <= tol + 0.01
        assert np.abs(sec["z"] - sec["cross_slope"] * sec["right"] - zr).max() <= tol + 0.01
        ex, ey = fuji.to_xy(*sv.jpc_to_latlon(t["left_x_m"], t["left_y_m"]))
        px = sec["cx"] + sec["nx"] * sec["left"]
        py = sec["cy"] + sec["ny"] * sec["left"]
        assert np.hypot(px - ex, py - ey).max() <= tol + 0.02
        # the surveyed centre line maps to itself
        cx, cy = fuji.to_xy(t["lat"], t["lon"])
        p = fuji.project(cx, cy)
        assert np.abs(p.z - t["z_m"]).max() <= tol + 0.02
        assert np.abs(p.d).max() < 0.06
        # on the asphalt everywhere: in the pit lanes' openings the edge is the
        # asphalt's beyond the blend line, which the centre line crosses
        assert p.on_asphalt.all()
        opened = t["right_open"] > 0
        # NaN: no line there; the reference line crosses the pit exit's blend
        # line before T1 by 0.13 m at most (the measured centre line by more)
        crossed = opened & (t["right_blend_m"] < -0.05)
        assert crossed.sum() > 10
        assert (p.beyond_blend[crossed] > 0).all()
        assert np.isnan(p.beyond_blend[~opened]).all()
        inside = opened & (t["right_blend_m"] > 0.05)
        drawn = np.isfinite(p.beyond_blend)  # a run of one station is not drawn
        assert drawn[inside].mean() > 0.99
        assert (p.beyond_blend[inside & drawn] < 0).all()
        # the blend lines drawn where the table has them
        given = np.isfinite(t["right_blend_m"])
        assert given.sum() > 400 and not given[~opened].any()
        # the asset keeps s to the millimetre; the table to the micrometre
        off, sign = fuji.blend_offset(np.round(t["s_m"][given], 3))
        assert (sign == -1).all()
        assert np.abs(off + t["right_blend_m"][given]).max() < 0.02

    @pytest.mark.skipif(not PIT_TABLE.exists(), reason="the pit lane's table is not here")
    def test_the_pit_lane(self, fuji):
        from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp

        p = fuji.pit
        assert p is not None and "OpenStreetMap" in fuji.attribution
        _check_mesh(p.ribbon())
        t = sp.read_pit_table(PIT_TABLE)
        sec = p.section(t["s_m"])
        tol = 0.05 + 2e-3
        assert np.abs(sec["z"] - t["z_m"]).max() <= tol
        zl = t["z_m"] + t["cross_slope"] * t["left_m"]
        assert np.abs(sec["z"] + sec["cross_slope"] * sec["left"] - zl).max() <= tol + 0.01
        assert [j["name"] for j in p.joins] == ["entry", "exit"]
        assert p.joins[0]["track_s_from_m"] == pytest.approx(4347.2, abs=1.0)
        assert p.joins[1]["track_s_to_m"] == pytest.approx(538.3, abs=1.0)
        # across each mouth the lane's left edge is the track's right edge, at its
        # height: each surface a plane across a station, measured apart (within 5 cm
        # in the tables), each kept to 5 cm
        for j in p.joins:
            k = (p.s >= j["s_from_m"]) & (p.s <= j["s_to_m"])
            pr = fuji.project(p.lx[k], p.ly[k])
            assert np.abs(pr.to_right_edge).max() < 0.06
            zt = fuji.point(pr.s, -fuji.section(pr.s)["right"])[2]
            assert np.abs(p.edge_z("left")[k] - zt).max() < 0.1
        # the lane's centre line is in the lane, not on the track, away from the mouths
        mid = (t["s_m"] > 20) & (t["s_m"] < t["s_m"][-1] - 20)
        cx, cy = fuji.to_xy(t["lat"][mid], t["lon"][mid])
        pr = fuji.project(cx, cy)
        assert (pr.surface == "pit").all()
        assert np.abs(pr.z - t["z_m"][mid]).max() <= tol + 0.02

    @pytest.mark.skipif(not TERRAIN.exists(), reason="the terrain asset is not packaged")
    def test_terrain(self, fuji):
        ter = t3.load_terrain("fuji_gp")
        assert ter is not None and "CC BY 4.0" in ter.credit
        _check_mesh(ter.mesh)
        # the terrain stays under the road: no vertex within the asphalt is above it
        p = fuji.project(ter.x, ter.y)
        on = p.on_asphalt & (np.minimum(p.to_left_edge, p.to_right_edge) > 0.3)
        assert (ter.z[on] <= p.z[on] + 0.02).all()
        # nor within the pit lane
        assert p.on_pit_lane is not None and p.pit_to_left_edge is not None
        inside = p.on_pit_lane & (np.minimum(p.pit_to_left_edge, p.pit_to_right_edge) > 0.3)
        assert inside.sum() > 0 and (ter.z[inside] <= p.z[inside] + 0.02).all()

    @pytest.mark.skipif(not TABLE.exists(), reason="the survey table is not here")
    def test_figure(self, fuji):
        t = sv.read_table(TABLE)
        lat, lon = t["lat"][::7], t["lon"][::7]
        speed = np.linspace(60, 200, len(lat))
        fig = plot_track_map_3d(
            lat, lon, [(speed, "Speed (km/h)", "Viridis")], other_laps={"Lap 2": (lat, lon)}
        )
        names = [tr.name for tr in fig.data]
        assert "Asphalt (surveyed)" in names and "Kerbs" in names
        assert "Pit lane (surveyed)" in names
        assert fig.layout.meta["track3d"] == "fuji_gp"
        assert fig.layout.meta["terrain"] == TERRAIN.exists()
        assert ("Terrain" in names) == TERRAIN.exists()
        assert "CC BY 4.0" in fig.layout.annotations[0].text
        lap = [tr for tr in fig.data if tr.name and tr.name.startswith("Lap (GPS)")][0]
        assert np.allclose(np.asarray(lap.z) - 0.3, t["z_m"][::7], atol=0.07)
        ar = fig.layout.scene.aspectratio
        xr, yr, zr = (fig.layout.scene[a].range for a in ("xaxis", "yaxis", "zaxis"))
        big = max(xr[1] - xr[0], yr[1] - yr[0])
        assert ar.z == pytest.approx((zr[1] - zr[0]) * 2.5 / big)
        bare = plot_track_map_3d(lat, lon, terrain=False, vertical_exaggeration=1.0)
        assert "Terrain" not in [tr.name for tr in bare.data]
        assert bare.layout.meta["terrain"] is False and "True scale" in bare.layout.title.text
        with warnings.catch_warnings():
            warnings.simplefilter("error")
            shifted = plot_track_map_3d(lat, lon, fit_to_outline=(1.0, -0.5), terrain=False)
        assert shifted.layout.meta["shift_m"] == (1.0, -0.5)
        assert "not raw GPS" in shifted.layout.title.text
        # the 2D map is unchanged by the 3D one
        flat = plot_track_map(lat, lon)
        assert all(tr.type == "scatter" for tr in flat.data)


@pytest.mark.skipif(
    not (ASSET.exists() and TABLE.exists()), reason="the asset or the table is not here"
)
def test_asset_is_reproducible_from_the_table(tmp_path):
    report = sm3.run_survey_map3d(TABLE, tmp_path / "fuji_gp.json")
    assert report.passed
    assert (tmp_path / "fuji_gp.json").read_bytes() == ASSET.read_bytes()


# ---------------------------------------------------------------- Okayama


def test_fill_water():
    z = np.full((12, 12), 250.0)
    z[3:9, 3:9] = 251.0 + np.arange(6)[None, :]  # a bank, lowest 251 m
    z[5:7, 5:7] = np.nan  # a pond inside it
    z[:, :1] = np.nan  # the edge of the data
    f, holes = sm3.fill_water(z)
    assert np.allclose(f[5:7, 5:7], 252.0)  # flat, at the lowest height round it
    assert np.isnan(f[:, :1]).all() and (holes[:, :1] == 0).all()
    assert (holes[5:7, 5:7] > 0).all() and len(np.unique(holes[holes > 0])) == 1


class _Pond:
    """A height model in plane rectangular V with a pond (no height) 40 m
    across about a point: 250 m and a 1 % slope east, the pond's bank
    lowest at its west side."""

    def __init__(self, centre_e: float, centre_n: float) -> None:
        self.e, self.n = centre_e, centre_n

    def sample(self, east, north):
        z = 250.0 + 0.01 * (np.asarray(east) - self.e)
        return np.where(np.hypot(east - self.e, north - self.n) < 20.0, np.nan, z)


def test_okayama_ring_with_and_without_a_pit_lane_and_its_terrain():
    table = _slope_table(centre=OKAYAMA, plane=sv.PLANE_V)
    bare = sm3.build_track3d(table, circuit="okayama_gp")
    assert "pit_lane" not in bare and bare["layout_id"] == "okayama_gp"
    assert (
        bare["credit"].startswith("Track: Okayama iBox") and "not measured" in bare["meta"]["paint"]
    )
    assert bare["sf_line"] == {"s_m": 0.0, "label": "control line (painted)"}
    doc = sm3.build_track3d(
        table, pit=ring_pit(centre=OKAYAMA, plane=sv.PLANE_V), circuit="okayama_gp", pit_seed="seed"
    )
    assert doc["pit_lane"]["meta"]["source"] == "data/lapsim/survey/okayama_gp_pit.csv"
    track = t3.track3d_from_dict(json.loads(json.dumps(doc)))
    assert track.pit is not None
    # where the tables put them: on the ring, in the wall, in the lane
    lat, lon = ring_xy_to_latlon(
        np.array([96.0, 92.0, 88.5]), np.full(3, 200.0), centre=OKAYAMA, plane=sv.PLANE_V
    )
    m = t3.map_lap(lat, lon, track=track, continuity=False)
    assert m is not None and m.projection.surface.tolist() == ["track", "none", "pit"]
    # the terrain, in plane V, with its pond filled flat at its lowest bank
    e0, n0 = sv.latlon_to_jpc(np.array([OKAYAMA[0]]), np.array([OKAYAMA[1]]), sv.PLANE_V)
    arrays = sm3.build_terrain(doc, _Pond(float(e0[0]), float(n0[0])), grid_m=5.0, crop_m=40.0)
    meta = json.loads(bytes(arrays["meta"]).decode())
    assert meta["credit"].startswith("Terrain: 出典：国土地理院") and meta["unfilled_points"] == 0
    (hole,) = meta["holes"]
    assert hole["level_m"] == pytest.approx(249.8, abs=0.06)
    assert abs(hole["x_m"] - track.to_xy(*OKAYAMA)[0]) < 3.0
    assert "filled flat at the lowest height" in meta["attribution"]


@pytest.fixture(scope="module")
def okayama3d():
    return t3.load_track3d("okayama_gp")


@pytest.mark.skipif(
    not (OK_ASSET.exists() and OK_TABLE.exists()), reason="Okayama's 3D track or table is not here"
)
class TestOkayama3D:
    def test_attribution_and_nothing_of_fuji(self, okayama3d):
        assert "Okayama iBox" in okayama3d.credit and "国土地理院" in okayama3d.credit
        assert "おかやまiボックス" in okayama3d.attribution
        text = OK_ASSET.read_text(encoding="utf-8")
        assert not [w for w in FUJI_WORDS if w in text]
        assert okayama3d.meta["heights"].startswith("m, GSI's heights")
        assert "not measured" in okayama3d.meta["paint"]
        assert [s.kind for s in okayama3d.strips] == ["kerb"] * 22
        assert okayama3d.sf_s == 0.0
        m = okayama3d.meta
        assert max(m["max_departure_m"], m["max_height_departure_m"]) <= sm3.TOLERANCE_M + 1e-9
        assert OK_ASSET.stat().st_size < 120_000

    def test_meshes(self, okayama3d):
        _check_mesh(okayama3d.ribbon())
        mesh, _ = okayama3d.strip_mesh(okayama3d.strips, lift=0.05)
        _check_mesh(mesh)

    def test_heights_and_synthetic_laps(self, okayama3d):
        t = sv.read_table(OK_TABLE)
        sec = okayama3d.section(t["s_m"])
        tol = 0.05 + 2e-3
        assert np.abs(sec["z"] - t["z_m"]).max() <= tol
        cs = np.tan(t["bank_rad"])
        zl = t["z_m"] + cs * t["left_m"]
        assert np.abs(sec["z"] + sec["cross_slope"] * sec["left"] - zl).max() <= tol + 0.01
        ex, ey = okayama3d.to_xy(*sv.jpc_to_latlon(t["left_x_m"], t["left_y_m"], sv.PLANE_V))
        px = sec["cx"] + sec["nx"] * sec["left"]
        py = sec["cy"] + sec["ny"] * sec["left"]
        assert np.hypot(px - ex, py - ey).max() <= tol + 0.02
        # a lap on the table's centre line, found by its positions alone
        m = t3.map_lap(t["lat"], t["lon"])
        assert m is not None and m.track is okayama3d
        p = m.projection
        assert np.abs(p.z - t["z_m"]).max() <= tol + 0.02 and np.abs(p.d).max() < 0.06
        assert p.on_asphalt.all()
        # a line 3 m left of it, GPS 1 m off: on the asphalt, its height the plane's
        h = t["heading_rad"]
        lat, lon = sv.jpc_to_latlon(
            t["x_m"] - 3.0 * np.sin(h), t["y_m"] + 3.0 * np.cos(h), sv.PLANE_V
        )
        lat, lon = to_shift(okayama3d, lat, lon, (1.0, -0.4))
        m2 = t3.map_lap(lat, lon, fit_to_outline=(-1.0, 0.4))
        assert m2 is not None and "shifted 1.1 m" in m2.describe()
        assert np.abs(m2.projection.d - 3.0).max() < 0.08
        assert np.abs(m2.projection.z - (t["z_m"] + 3.0 * cs)).max() <= tol + 0.02
        # beyond the pit exit's blend line only in its opening
        assert np.isnan(m.projection.beyond_blend[t["right_open"] == 0]).all()

    @pytest.mark.skipif(not OK_PIT.exists(), reason="Okayama's pit lane table is not here")
    def test_the_pit_lane(self, okayama3d):
        p = okayama3d.pit
        assert p is not None and "OpenStreetMap way 267173063" in okayama3d.attribution
        _check_mesh(p.ribbon())
        assert p.meta["stations"] < 400 and p.length_m == pytest.approx(725.2, abs=0.1)
        assert max(p.meta["max_departure_m"], p.meta["max_height_departure_m"]) <= 0.05 + 1e-9
        t = sv.read_table(OK_PIT)
        tol = 0.05 + 2e-3
        assert np.abs(p.section(t["s_m"])["z"] - t["z_m"]).max() <= tol
        assert [ln["kind"] for ln in p.lines] == [4] * 6
        # across each join the lane's left edge is the track's right edge
        for j in p.joins:
            k = (p.s >= j["s_from_m"]) & (p.s <= j["s_to_m"])
            pr = okayama3d.project(p.lx[k], p.ly[k])
            assert np.abs(pr.to_right_edge).max() < 0.06
        # a lap along the lane's centre line: on the lane exactly where the table
        # puts it between the lane's edges (not the entry's widening wedge, not
        # the track's mouth at the exit), at the lane's heights
        m = t3.map_lap(t["lat"], t["lon"], track=okayama3d)
        assert m is not None
        inside = (t["left_m"] > 0) & (t["right_m"] > 0)
        assert ((m.projection.surface == "pit") == inside).all() and inside.sum() >= 700
        assert np.abs(m.projection.z - t["z_m"])[inside].max() <= tol

    @pytest.mark.skipif(not OK_TERRAIN.exists(), reason="Okayama's terrain is not packaged")
    def test_terrain(self, okayama3d):
        ter = t3.load_terrain("okayama_gp")
        assert ter is not None and ter.credit.startswith("Terrain: 出典：国土地理院")
        assert not [w for w in FUJI_WORDS if w in json.dumps(ter.meta, ensure_ascii=False)]
        _check_mesh(ter.mesh)
        # the ponds GSI leaves empty are listed, filled; nothing in the crop is left out
        assert len(ter.meta["holes"]) >= 1 and ter.meta["unfilled_points"] == 0
        p = okayama3d.project(ter.x, ter.y)
        on = p.on_asphalt & (np.minimum(p.to_left_edge, p.to_right_edge) > 0.3)
        assert (ter.z[on] <= p.z[on] + 0.02).all()
        if okayama3d.pit is not None:
            assert p.on_pit_lane is not None and p.pit_to_left_edge is not None
            lane = p.on_pit_lane & (np.minimum(p.pit_to_left_edge, p.pit_to_right_edge) > 0.3)
            assert (ter.z[lane] <= p.z[lane] + 0.02).all()
        # the terrain meets the road: the ring at the edge (where no kerb is) is
        # 2 cm under the road's edge
        edge = np.minimum(np.abs(p.to_left_edge), np.abs(p.to_right_edge)) < 0.06
        assert edge.sum() > 1000
        assert np.abs(ter.z[edge] - (p.z[edge] - 0.02)).max() < 0.03

    def test_figure(self, okayama3d):
        t = sv.read_table(OK_TABLE)
        lat, lon = t["lat"][::7], t["lon"][::7]
        fig = plot_track_map_3d(lat, lon, [(np.linspace(60, 200, len(lat)), "Speed", "Viridis")])
        names = [tr.name for tr in fig.data]
        assert fig.layout.meta["track3d"] == "okayama_gp"
        assert "Asphalt (surveyed)" in names and "Kerbs" in names
        assert "Painted line" not in names
        assert ("Terrain" in names) == OK_TERRAIN.exists()
        credit = fig.layout.annotations[0].text
        assert "Okayama iBox" in credit and "国土地理院" in credit and "Shizuoka" not in credit
        lap = [tr for tr in fig.data if tr.name and tr.name.startswith("Lap (GPS)")][0]
        assert np.allclose(np.asarray(lap.z) - 0.3, t["z_m"][::7], atol=0.07)


def to_shift(track, lat, lon, shift_m):
    x, y = track.to_xy(lat, lon)
    return track.to_latlon(x + shift_m[0], y + shift_m[1])


@pytest.mark.skipif(
    not (OK_ASSET.exists() and OK_TABLE.exists()), reason="Okayama's 3D track or table is not here"
)
def test_okayama_asset_is_reproducible_from_the_table(tmp_path):
    report = sm3.run_survey_map3d(OK_TABLE, tmp_path / "okayama_gp.json", layout="okayama_gp")
    assert report.passed and report.gate == "SM3O"
    assert (tmp_path / "okayama_gp.json").read_bytes() == OK_ASSET.read_bytes()


def test_sodegaura_3d_track_and_terrain(tmp_path):
    path = tmp_path / "sodegaura.json"
    table_path = TABLE.with_name("sodegaura.csv")
    report = sm3.run_survey_map3d(table_path, path, layout="sodegaura")
    assert report.passed and path.read_bytes() == ASSET.with_name(path.name).read_bytes()

    table = sv.read_table(table_path)
    mapped = t3.map_lap(table["lat"], table["lon"])
    assert mapped is not None and mapped.track.layout_id == "sodegaura"
    assert mapped.projection.on_asphalt.all()
    assert np.allclose(mapped.projection.z, table["z_m"], atol=0.07)
    track = mapped.track
    assert "国土地理院" in track.credit
    assert track.sf_s == 0.0 and track.sf_label == "B2 timing gate (approximate)"
    _check_mesh(track.ribbon())
    pit = track.pit
    assert pit is not None and not pit.lane_line and not pit.lines
    assert [j["name"] for j in pit.joins] == ["entry", "exit"]
    assert "sodegaura_pit.csv" in track.attribution and "OpenStreetMap" not in track.attribution
    _check_mesh(pit.ribbon())
    pit_table = sm3.read_pit(table_path)
    assert pit_table is not None
    assert np.allclose(pit.section(pit_table["s_m"])["z"], pit_table["z_m"], atol=0.052)
    terrain = t3.load_terrain("sodegaura")
    assert terrain is not None and terrain.meta["unfilled_points"] == 0
    _check_mesh(terrain.mesh)
    projected = track.project(terrain.x, terrain.y)
    inside = projected.on_asphalt & (
        np.minimum(projected.to_left_edge, projected.to_right_edge) > 0.3
    )
    assert (terrain.z[inside] <= projected.z[inside] + 0.02).all()
    pit_ground = pit.project(terrain.x, terrain.y)
    pit_inside = pit_ground.inside & (
        np.minimum(pit_ground.to_left_edge, pit_ground.to_right_edge) > 0.3
    )
    assert (terrain.z[pit_inside] <= pit_ground.z[pit_inside] + 0.02).all()

    figure = plot_track_map_3d(table["lat"][::10], table["lon"][::10])
    assert figure.layout.meta["track3d"] == "sodegaura"
    names = {trace.name for trace in figure.data}
    assert {"Terrain", "B2 timing gate (approximate)", "Pit lane (surveyed)"} <= names
    assert "国土地理院" in figure.layout.annotations[0].text


def test_suzuka_crossover_keeps_the_lap_on_each_deck():
    track = t3.load_track3d("suzuka_full")
    assert track.crossing is not None
    lower, upper = track.crossing
    assert track.elevated([lower, upper]).tolist() == [False, True]
    assert float(track.section(upper)["z"] - track.section(lower)["z"]) > 3.0
    _check_mesh(track.ribbon())

    outline = to.load_outline("suzuka_full")
    offsets = np.arange(-38.0, 39.0)
    for st in track.crossing:
        # Exercise GPS offsets that make nearest XY alone select the
        # other deck, and a missing sample in the crossover.
        s = st + offsets
        x, y, _ = track.point(s, np.ones_like(s))
        lat, lon = track.to_latlon(x, y)
        assert np.all(to.surface_labels(outline, lat, lon) == "track")
        assert np.any(np.abs(track.project(x, y).s - s) > 1000.0)
        lat[37] = np.nan
        mapped = t3.map_lap(lat, lon, track=track)
        assert mapped is not None
        good = np.isfinite(lat)
        p = mapped.projection
        assert p.on_asphalt[good].all() and np.isnan(p.s[~good]).all()
        assert np.max(np.abs(p.s[good] - s[good])) < 0.5
        assert np.max(np.abs(p.z[good] - track.section(s[good])["z"])) < 0.2


def test_suzuka_terrain_passes_beneath_the_upper_deck():
    track = t3.load_track3d("suzuka_full")
    terrain = t3.load_terrain("suzuka_full")
    assert terrain is not None and terrain.meta["unfilled_points"] == 0
    _check_mesh(terrain.mesh)
    assert track.crossing is not None
    lower, upper = track.crossing

    x, y, _ = track.point(lower, 0.0)
    p = track.project(x, y, grounded=True)
    assert float(p.s[0]) == pytest.approx(lower, abs=0.3)
    assert p.on_asphalt[0]

    ground = terrain.mesh
    terrain_height = LinearTriInterpolator(
        Triangulation(ground.x, ground.y, np.c_[ground.i, ground.j, ground.k]), ground.z
    )
    road = track.ribbon()
    triangles = np.c_[road.i, road.j, road.k]
    stations = triangles % len(track.s)
    # Select the upper ribbon triangles between the stations bracketing both patches.
    first, last = np.searchsorted(track.s, [upper - 20.0, upper + 20.0])
    near_upper = ((stations >= first - 1) & (stations <= last)).all(axis=1)
    road_height = LinearTriInterpolator(
        Triangulation(road.x, road.y, triangles[near_upper]), road.z
    )

    # Check vertical clearance across the asphalt on each side of the lower road.
    for centre in (upper - 18.0, upper + 18.0):
        s = np.linspace(centre - 2.0, centre + 2.0, 21)[:, None]
        sec = track.section(s)
        # Keep the samples just inside both edges.
        d = -sec["right"] + (sec["left"] + sec["right"]) * np.linspace(0.025, 0.975, 37)
        x, y, _ = track.point(s, d)
        clearance = road_height(x, y) - terrain_height(x, y)
        assert not np.ma.getmaskarray(clearance).any()
        assert clearance.min() > 1.0


def test_motegi_maps_keep_the_road_course_through_both_underpasses(tmp_path):
    layout = "motegi_full"
    path = TABLE.with_name(f"{layout}.csv")
    outline_file = tmp_path / "outline.json"
    road_file = tmp_path / "track.json"
    assert sm3.run_survey_map3d(path, road_file, layout=layout).passed
    from motorsports_data_notebook.tire_model.lapsim.survey_map import run_survey_map

    assert run_survey_map(path, outline_file, layout=layout).passed
    outline, track = to.load_outline(outline_file), t3.load_track3d(road_file)
    assert outline.layout_id == track.layout_id == layout
    assert track.pit is not None and outline.pit is not None
    assert track.crossing is None and not track.raised
    _check_mesh(track.ribbon())
    assert len(track.meta["height_interpolated"]) == 2

    table = sv.read_table(path)
    for a, b in track.meta["height_interpolated"]:
        use = (table["s_m"] >= a - 2) & (table["s_m"] <= b + 2)
        lat, lon = table["lat"][use], table["lon"][use]
        assert np.all(to.surface_labels(outline, lat, lon) == "track")
        projected = track.map_lap(lat, lon)
        np.testing.assert_allclose(projected.s, table["s_m"][use], atol=0.25)
        np.testing.assert_allclose(projected.z, table["z_m"][use], atol=0.06)


def test_tsukuba_maps_follow_the_car_course_and_pit_lane(tmp_path):
    from motorsports_data_notebook.tire_model.lapsim.survey_map import run_survey_map

    layout = "tsukuba_2000"
    path = TABLE.with_name(f"{layout}.csv")
    outline_file, road_file = tmp_path / "outline.json", tmp_path / "track.json"
    assert run_survey_map(path, outline_file, layout=layout).passed
    assert sm3.run_survey_map3d(path, road_file, layout=layout).passed
    outline, track = to.load_outline(outline_file), t3.load_track3d(road_file)
    assert outline.layout_id == track.layout_id == layout
    _check_mesh(track.ribbon())
    assert track.pit is not None and outline.pit is not None
    _check_mesh(track.pit.ribbon())
    assert [join["name"] for join in track.pit.joins] == ["entry", "exit"]
    assert [join["name"] for join in outline.pit.joins] == ["entry", "exit"]

    table = sv.read_table(path)
    assert track.lap_m == pytest.approx(table["s_m"][-1] + table["s_m"][1], abs=0.001)
    mapped = track.map_lap(table["lat"], table["lon"])
    assert mapped.on_asphalt.all()
    np.testing.assert_allclose(mapped.z, table["z_m"], atol=0.07)


@pytest.mark.parametrize(
    "layout", [c.layout_id for c in (sm.SUZUKA, sm.MOTEGI, sm.TSUKUBA, sm.SODEGAURA)]
)
def test_gsi_track_kerbs_match_the_survey_table(layout):
    circuit = sm.circuit(layout)
    table = sv.read_table(TABLE.with_name(circuit.table))
    track = t3.load_track3d(layout)
    expected = []
    s = table["s_m"]
    for side in ("left", "right"):
        width = table[f"{side}_kerb_m"] - table[f"{side}_m"]
        for start, stop in sv.runs(np.isfinite(width)):
            idx = np.arange(start, stop) % len(s)
            stations = s[idx].copy()
            stations[stations < stations[0]] += track.lap_m
            expected.append((side, stations, width[idx]))

    assert len(track.strips) == len(expected)
    for strip, (side, stations, width) in zip(track.strips, expected, strict=True):
        assert strip.kind == "kerb" and strip.side == side
        np.testing.assert_allclose(strip.s[[0, -1]], stations[[0, -1]], atol=0.001)
        np.testing.assert_allclose(
            np.interp(stations, strip.s, strip.width),
            width,
            atol=sm3.WIDTH_TOLERANCE_M + 0.001,
        )
        mesh, _ = track.strip_mesh([strip])
        _check_mesh(mesh)
        count = len(mesh.x) // 2
        ss = np.linspace(strip.s[0], strip.s[-1], count)
        section = track.section(ss)
        sign = 1.0 if side == "left" else -1.0
        inner = sign * section[side]
        outer = inner + sign * np.interp(ss, strip.s, strip.width)
        for vertex_slice, offset in ((slice(None, count), inner), (slice(count, None), outer)):
            np.testing.assert_allclose(
                mesh.z[vertex_slice], section["z"] + section["cross_slope"] * offset
            )

    if expected:
        assert "extended road plane" in track.meta["kerbs"]


def test_gsi_track_keeps_variable_kerb_widths_without_changing_the_road_ribbon():
    table = _slope_table(centre=(35.588, 140.048), plane=sm.SODEGAURA.plane)
    table["left_line_m"][:] = np.nan
    table["right_kerb_m"][:] = np.nan
    before = sm3.build_track3d(table, circuit=sm.SODEGAURA)
    idx = np.r_[len(table["s_m"]) - 2 : len(table["s_m"]), 0:4]
    widths = np.array([0.4, 0.6, 1.65, 0.6, 0.4, 0.4])
    table["right_kerb_m"][idx] = table["right_m"][idx] + widths
    after = sm3.build_track3d(table, circuit=sm.SODEGAURA)
    assert after["stations"] == before["stations"]
    assert after["sf_line"] == before["sf_line"]
    assert after["openings"] == before["openings"]
    assert "extended road plane" in after["meta"]["kerbs"]
    track = t3.track3d_from_dict(after)
    assert len(track.strips) == 1
    strip = track.strips[0]
    assert strip.s[0] < track.lap_m < strip.s[-1]
    # The endpoints are stored to a millimetre and can move either way.
    np.testing.assert_allclose(strip.width[[0, -1]], widths[[0, -1]], atol=0.001)
    np.testing.assert_allclose(
        track.strip_extent("right", table["s_m"][idx[1:-1]]), widths[1:-1], atol=0.011
    )


def test_gsi_terrain_border_includes_a_kerb_width_knot_between_regular_samples():
    centre = t3.load_track3d(sm.SODEGAURA.layout_id).gate
    table = _slope_table(centre=centre, plane=sm.SODEGAURA.plane)
    table["left_line_m"][:] = np.nan
    table["right_kerb_m"][:] = np.nan
    idx = np.arange(125, 132)
    table["right_kerb_m"][idx] = table["right_m"][idx] + [0.4, 0.6, 2.0, 0.6, 0.4, 0.4, 0.4]
    doc = sm3.build_track3d(table, circuit=sm.SODEGAURA)
    track = t3.track3d_from_dict(doc)
    strip = track.strips[0]
    s = strip.s[np.argmax(strip.width)]
    assert abs(s - round(s / sm3.RING_M) * sm3.RING_M) > 0.5
    d = track.edge_offset("right", s) - strip.width.max()
    x, y, z = track.point(s, d, -sm3.LIMIT_UNDER_M)
    e0, n0 = sv.latlon_to_jpc(np.array([centre[0]]), np.array([centre[1]]), sm.SODEGAURA.plane)
    terrain = sm3.build_terrain(
        doc, _Pond(float(e0[0]), float(n0[0])), circuit=sm.SODEGAURA, crop_m=40.0
    )
    meta = json.loads(bytes(terrain["meta"]).decode())
    at_vertex = (terrain["x"] == round(float(x) * 10)) & (terrain["y"] == round(float(y) * 10))
    np.testing.assert_allclose(terrain["z"][at_vertex] * 0.01 + meta["z_base_m"], [z], atol=0.005)
