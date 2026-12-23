from __future__ import annotations

import importlib.util
import math
import sys
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest

_SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "survey_flythrough.py"
_spec = importlib.util.spec_from_file_location("survey_flythrough", _SCRIPT)
assert _spec is not None and _spec.loader is not None
fly = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = fly  # its dataclass looks itself up there
_spec.loader.exec_module(fly)

OKAYAMA_LAP = 3695.3


class TestTimeline:
    def test_track_then_card_then_pit_then_closing(self) -> None:
        specs = fly.frame_specs(OKAYAMA_LAP, 725.2)
        parts = fly.timeline(specs)
        assert list(parts) == ["track", "card", "pit", "closing"]
        t_card, t_pit = parts["card"][0], parts["pit"][0]
        assert parts["track"][0] == 0.0
        assert parts["track"][1] == pytest.approx(t_card)
        assert t_pit - t_card == pytest.approx(fly.CARD_S)
        assert parts["closing"][1] - parts["closing"][0] == pytest.approx(fly.CLOSING_S)

    def test_station_is_speed_times_video_time(self) -> None:
        specs = fly.frame_specs(OKAYAMA_LAP, 725.2)
        t_pit = fly.timeline(specs)["pit"][0]
        for k, (kind, s) in enumerate(specs):
            t = k / fly.FPS
            if kind == "track":
                assert s == pytest.approx(fly.SPEED * t)
            elif kind == "pit":
                assert s == pytest.approx(fly.SPEED * (t - t_pit))
        assert fly.SPEED == 27.0 and fly.FPS == 30

    def test_whole_lap_and_whole_lane(self) -> None:
        specs = fly.frame_specs(OKAYAMA_LAP, 725.2)
        track = [s for kind, s in specs if kind == "track"]
        pit = [s for kind, s in specs if kind == "pit"]
        assert track[0] == 0.0 and OKAYAMA_LAP - 2 * fly.STEP <= track[-1] < OKAYAMA_LAP
        assert pit[0] == 0.0 and 725.2 - fly.STEP <= pit[-1] <= 725.2

    def test_no_closing_card(self) -> None:
        assert "closing" not in fly.timeline(fly.frame_specs(100.0, 10.0, closing=False))

    def test_main_course_only(self) -> None:
        specs = fly.frame_specs(2428.3, None)
        parts = fly.timeline(specs)
        assert list(parts) == ["track", "closing"]
        assert parts["track"][1] == pytest.approx(parts["closing"][0])
        assert specs[0] == ("track", 0.0)
        last = specs[int(parts["track"][1] * fly.FPS) - 1]
        assert last[0] == "track" and 2428.3 - 2 * fly.STEP <= last[1] < 2428.3
        assert parts["closing"][1] - parts["closing"][0] == pytest.approx(fly.CLOSING_S)


class TestHeadingUpWindow:
    PW, PH, RES = 600, 1040, 0.1

    def station_pixel(self) -> tuple[float, float]:
        return self.PW / 2, self.PH - fly.BEHIND_M / self.RES

    @pytest.mark.parametrize("psi", [0.0, 1.0, math.pi / 2, -2.5, 3.0])
    def test_travel_up_and_left_on_the_left(self, psi: float) -> None:
        qx, qy = 1000.0, -2000.0
        ahead = (qx + 20 * math.cos(psi), qy + 20 * math.sin(psi))
        left = (qx - 10 * math.sin(psi), qy + 10 * math.cos(psi))
        cx, cy = self.station_pixel()
        args = (qx, qy, psi, self.PW, self.PH, self.RES)
        ax, ay = fly.panel_pixels(*args, *ahead)
        lx, ly = fly.panel_pixels(*args, *left)
        assert (float(ax), float(ay)) == pytest.approx((cx, cy - 200))  # 20 m up
        assert (float(lx), float(ly)) == pytest.approx((cx - 100, cy))  # 10 m left

    def test_northbound_road_has_east_on_the_right(self) -> None:
        x, _ = fly.panel_pixels(0.0, 0.0, math.pi / 2, self.PW, self.PH, self.RES, 5.0, 0.0)
        assert float(x) > self.PW / 2

    def test_pixels_and_world_agree(self) -> None:
        args = (12.0, 34.0, 0.7, 60, 104, 1.0)
        E, N = fly.panel_world(*args)
        px, py = fly.panel_pixels(*args, E, N)
        cols, rows = np.meshgrid(np.arange(60) + 0.5, np.arange(104) + 0.5)
        np.testing.assert_allclose(px, cols, atol=1e-9)
        np.testing.assert_allclose(py, rows, atol=1e-9)


class TestRaisedRoad:
    @pytest.mark.parametrize("near_first", [True, False])
    def test_decks_and_overlays_obey_depth(self, near_first: bool) -> None:
        rgb, depth = np.zeros((64, 64, 3), np.uint8), np.zeros((64, 64), np.float32)
        square = np.array([[-1.0, -1.0], [1.0, -1.0], [1.0, 1.0], [-1.0, 1.0]])
        near = np.column_stack((3 * square, np.full(4, 4.0)))
        far = np.column_stack((8 * square, np.full(4, 8.0)))
        quads, colours = np.array([near, far]), np.array([[200, 0, 0], [0, 0, 200]], np.uint8)
        if not near_first:
            quads, colours = quads[::-1].copy(), colours[::-1].copy()
        fly.depth_quads(rgb, depth, quads, colours, np.ones(2, bool), 30.0)
        np.testing.assert_array_equal(rgb[32, 32], [200, 0, 0])
        assert depth[32, 32] == pytest.approx(0.25)

        fly.depth_segments(
            rgb,
            depth,
            np.array([[3.0, 32.0, 0.125], [61.0, 32.0, 0.125]]),
            np.array([0]),
            np.array([1]),
            np.array([[0, 200, 0]], np.uint8),
            np.array([2]),
        )
        np.testing.assert_array_equal(rgb[32, 32], [200, 0, 0])
        np.testing.assert_array_equal(rgb[32, 8], [0, 200, 0])

        rgb[32, 32] = [80, 80, 80]
        depth[32, 32] = -0.25
        fly.depth_segments(
            rgb,
            depth,
            np.array([[3.0, 32.0, 0.25], [61.0, 32.0, 0.25]]),
            np.array([0]),
            np.array([1]),
            np.array([[0, 200, 0]], np.uint8),
            np.array([2]),
        )
        np.testing.assert_array_equal(rgb[32, 32], [80, 80, 80])

    def test_near_plane_retains_visible_road(self) -> None:
        rgb, depth = np.zeros((32, 32, 3), np.uint8), np.zeros((32, 32), np.float32)
        quad = np.array([[[-2.0, -1.0, 0.5], [2.0, -1.0, 0.5], [2.0, 0.0, 2.0], [-2.0, 0.0, 2.0]]])
        fly.depth_quads(rgb, depth, quad, np.array([[200, 0, 0]], np.uint8), np.ones(1, bool), 10.0)
        assert np.count_nonzero(depth) > 0
        assert np.max(depth) <= 1 / fly.NEAR_Z

    def test_ground_and_chase_follow_lower_road_at_crossing(self) -> None:
        c = {
            "s_m": np.array([0.0, 200.0, 400.0]),
            "x_m": np.array([0.0, 0.1, 100.0]),
            "y_m": np.zeros(3),
            "z_m": np.array([20.0, 26.0, 30.0]),
            "heading_rad": np.zeros(3),
            "bank_rad": np.zeros(3),
            "left_m": np.full(3, 5.0),
            "right_m": np.full(3, 5.0),
            "raised": np.array([0, 1, 0]),
        }
        route = SimpleNamespace(c=c, s=c["s_m"], x=c["x_m"], y=c["y_m"], z=c["z_m"], L=600.0)
        crossing = fly.lower_crossing_station(route)
        assert crossing == 0.0
        assert fly.chase_height(route, 599.0, crossing) == pytest.approx(2.8)
        assert fly.chase_height(route, 200.0, crossing) == pytest.approx(10.0)
        x, y = np.array([[0.08]]), np.array([[0.0]])
        z = fly.ground_under_roads(x, y, np.array([[26.0]]), (c,))
        assert z[0, 0] == pytest.approx(19.65)


class TestPitLaneAcrossTheLapLine:
    def test_synthetic_wrap(self) -> None:
        lap = 1000.0
        pit_s = np.arange(0.0, 50.0)
        track_s = (980.0 + pit_s) % lap  # crosses 0 between lane s 19 and 20
        got = [fly.track_s_on_pit(track_s, lap, pit_s, s) for s in np.arange(0, 49, 0.25)]
        steps = np.diff(np.unwrap(got, period=lap))
        np.testing.assert_allclose(steps, 0.25, atol=1e-9)
        assert fly.track_s_on_pit(track_s, lap, pit_s, 19.5) == pytest.approx(999.5)
        assert fly.track_s_on_pit(track_s, lap, pit_s, 20.5) == pytest.approx(0.5)

    def test_okayama_lane(self) -> None:
        fly.setup("okayama_gp", rasters=False)
        p, lap = fly.S.p, fly.S.track.L
        s = np.arange(0.0, fly.S.pit.L, 0.3)
        ts = np.array([fly.track_s_on_pit(p["track_s_m"], lap, p["s_m"], v) for v in s])
        assert np.all((ts >= 0) & (ts < lap))
        step = np.diff(ts)
        step = np.where(step < -lap / 2, step + lap, step)
        assert step.max() < 1.0 and step.min() > -0.1  # never through mid-lap
        wrap = s[1:][np.diff(ts) < -lap / 2]
        assert len(wrap) == 1 and 600 < wrap[0] < 660


class TestWhatTheTablesDecide:
    @pytest.mark.parametrize(
        "layout",
        [
            "suzuka_full",
            "motegi_full",
            "tsukuba_2000",
            "sodegaura",
            "autopolis",
            "sugo",
            "okayama_gp",
        ],
    )
    def test_photo_kerbs_use_banked_road_plane_and_no_nominal_paint_surface(
        self, layout: str
    ) -> None:
        fly.setup(layout, rasters=False)
        state = fly.S
        t = state.t.copy()
        count = len(t["s_m"])
        for side in ("left", "right"):
            t[f"{side}_kerb_m"] = np.full(count, np.nan)
            t[f"{side}_kerb_kind"] = np.full(count, "", dtype=object)
            t[f"{side}_paint_m"] = np.full(count, 0.26)
        rows = slice(50, 80)
        t["left_kerb_m"][rows] = t["left_m"][rows] + 0.20
        t["left_limit_m"] = t["left_m"] + t["left_paint_m"]
        t["left_limit_m"][rows] = t["left_kerb_m"][rows]
        t["left_limit_type"] = np.full(count, "paint", dtype=object)
        t["left_limit_type"][rows] = "kerb"
        t["left_limit_assumed"] = np.ones(count)
        t["left_limit_assumed"][rows] = 0
        state.traits = fly.table_traits(t, state.p)

        polys, quads, colours, _, overlays = fly.build_scene(t, state.p, state.circuit.sf_s_m, True)
        palette = {fly.C_KERB_RED, fly.C_KERB_WHITE}
        assert not {fly.C_PAINT, fly.C_PAINT_ASSUMED} & {tuple(c) for c in colours}
        assert len(overlays) == 1
        overlay, bands = overlays[0]
        assert len(overlay) == 29 and {tuple(c) for c in bands} == palette
        is_band = np.all(colours == fly.C_KERB_RED, axis=1) | np.all(
            colours == fly.C_KERB_WHITE, axis=1
        )
        np.testing.assert_array_equal(quads[is_band], overlay)
        np.testing.assert_allclose(overlay[:, 0], fly.offset_points(t, t["left_m"])[50:79])
        np.testing.assert_allclose(overlay[:, 3], fly.offset_points(t, t["left_kerb_m"])[50:79])
        limit = polys[2]
        assert not limit.dash[rows].any()
        np.testing.assert_array_equal(t["left_limit_type"][limit.a], t["left_limit_type"][limit.b])
        lines, surfaces = fly.legend_items()
        kerb_label = "kerb outer side (photo trace)"
        assert (fly.C_LIMIT["kerb"], False, kerb_label) in lines
        assert (fly.C_KERB_RED, "kerb (photo trace)") in surfaces
        assert "band spacing is illustrative" in " ".join(fly.legend_notes())

        t["left_limit_assumed"][rows] = 1
        state.traits = fly.table_traits(t, state.p)
        assert (fly.C_LIMIT["kerb"], True, kerb_label) in fly.legend_items()[0]

    def test_tsukuba_uses_gsi_and_shows_the_pit_in_the_lap_timeline(self) -> None:
        fly.setup("tsukuba_2000", rasters=False)
        state = fly.S
        assert state.direction == "clockwise" and state.lower_crossing is None
        assert state.imagery.photo == "GSI May 2021 aerial imagery"
        assert state.imagery.ground == "GSI DEM5A (5 m)"
        assert state.approximate_gate and not state.show_paint_surface
        assert state.pit is not None
        assert list(fly.timeline(fly.frame_specs(state.track.L, state.pit.L))) == [
            "track",
            "card",
            "pit",
            "closing",
        ]

    def test_autopolis_left_blend_and_right_wall(self) -> None:
        fly.setup("autopolis", rasters=False)
        state = fly.S
        assert state.approximate_gate and not state.show_paint_surface
        assert state.pit is not None
        assert state.imagery.photo == "GSI May 2021 aerial imagery"
        assert "2016 LiDAR" in state.imagery.ground

        t = state.t.copy()
        rows = slice(50, 80)
        t["right_blend_m"] = np.full(len(t["s_m"]), np.nan)
        t["left_blend_m"] = np.full(len(t["s_m"]), np.nan)
        t["left_blend_m"][rows] = t["left_m"][rows] - 1.5
        state.traits = fly.table_traits(t, state.p)
        _, quads, colours, _, _ = fly.build_scene(t, state.p, state.circuit.sf_s_m, True)
        merge = quads[np.all(colours == fly.C_MERGE, axis=1)]
        assert len(merge) == 29
        np.testing.assert_allclose(merge[:, 0], fly.offset_points(t, t["left_blend_m"])[50:79])
        np.testing.assert_allclose(merge[:, 3], fly.offset_points(t, t["left_m"])[50:79])

        p = state.p.copy()
        p["right_wall"] = np.ones(len(p["s_m"]))
        k = int(np.flatnonzero(p["right_join"])[0])
        assert ("JOIN (edge = track's)", True) in fly.flags_of(p, k, True)
        assert ("PIT WALL right", True) in fly.flags_of(p, k, True)

    def test_motegi_flags_both_underpasses_in_a_clockwise_lap(self) -> None:
        fly.setup("motegi_full", rasters=False)
        state = fly.S
        assert state.direction == "clockwise" and state.lower_crossing is None
        assert state.depth_scene and state.approximate_gate and not state.show_paint_surface
        assert state.imagery.photo == "GSI May–July 2022 aerial imagery"
        assert state.imagery.ground == "GSI DEM5A (5 m)"
        for s in (1780.0, 4150.0):
            k = int(np.searchsorted(state.t["s_m"], s))
            assert ("UNDERPASS (height fit)", True) in fly.flags_of(state.t, k, False)
        assert ("UNDERPASS (height fit)", False) in fly.flags_of(state.t, 0, False)

    def test_okayama(self) -> None:
        fly.setup("okayama_gp", rasters=False)
        T = fly.S.traits
        assert fly.S.direction == "clockwise"
        assert fly.S.depth_scene and not fly.S.approximate_gate and not fly.S.show_paint_surface
        assert not T.paint_measured and not T.kerb_kinds and not T.uncertain and T.kerbs
        assert T.paint_m == pytest.approx(0.26)
        assert {"island"}.isdisjoint(T.limit_types)
        labels = [lab for lab, _ in fly.flags_of(fly.S.t, 0, False)]
        assert not any("UNCERTAIN" in lab for lab in labels)
        labels = [lab for lab, _ in fly.flags_of(fly.S.p, 0, True)]
        assert "COVERED" not in labels and "WORKING LANE" in labels

    def test_fuji(self) -> None:
        fly.setup("fuji_gp", rasters=False)
        T = fly.S.traits
        assert T.paint_measured and T.kerb_kinds and T.islands

    def test_sodegaura_shows_edges_limits_approximate_gate_and_pit_lane(self) -> None:
        fly.setup("sodegaura", rasters=False)
        state = fly.S
        assert state.pit is not None and not state.pit.closed and state.direction == "clockwise"
        assert state.pit_seed is None
        assert not state.traits.pit_lane_line and not state.traits.pit_lines
        assert state.traits.weak and not state.traits.paint_measured
        polys, _, colours, _, _ = fly.build_scene(state.t, state.p, state.circuit.sf_s_m, True)
        assert {fly.C_ASPHALT, fly.C_PIT} <= {tuple(c) for c in colours}
        assert not any(np.any(np.all(poly.col == fly.C_PITLINE, axis=1)) for poly in polys)
        assert {tuple(c) for c in polys[0].col} == {fly.C_EDGE, fly.C_WEAK, fly.C_BRIDGED}
        assert polys[2].dash[state.t["left_limit_type"] == "paint"].all()
        assert polys[-1].dash.all() and (polys[-1].col == fly.C_GATE).all()
        lines, surfaces = fly.legend_items()
        assert (fly.C_GATE, True, "B2 timing gate (approximate)") in lines
        assert not any(line[0] == fly.C_PITLINE for line in lines)
        assert all(
            item in surfaces
            for item in (
                (fly.C_ASPHALT, "asphalt"),
                (fly.C_PIT, "pit lane"),
                (fly.C_MARK, "current station"),
            )
        )
        assert ("L WEAK/FITTED", True) in fly.flags_of(state.t, 0, False)
        specs = fly.frame_specs(state.track.L, state.pit.L)
        assert list(fly.timeline(specs)) == ["track", "card", "pit", "closing"]
        s = [station for kind, station in specs if kind == "pit"]
        assert s[0] == 0.0 and state.pit.L - fly.STEP <= s[-1] <= state.pit.L


class TestCreditFont:
    def test_japanese_detected(self) -> None:
        assert fly.has_japanese("Okayama Prefecture (岡山県)")
        assert fly.has_japanese("出典：国土地理院")
        assert not fly.has_japanese("VIRTUAL SHIZUOKA 2019 LiDAR (c) Shizuoka Prefecture, ±0.1 → x")

    def test_without_a_japanese_font(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(fly, "find_cjk_font", lambda: None)
        assert fly.text_font(15, "Track: CC BY 4.0, processed", "credit") is not None
        with pytest.raises(SystemExit, match="fonts-noto-cjk"):
            fly.text_font(15, "Okayama Prefecture (岡山県)", "credit")

    def test_circuits_credits(self) -> None:
        # Fuji's 3D credit is Latin letters only; Okayama's names GSI in Japanese
        assert not fly.has_japanese(fly.smap.circuit("fuji_gp").credit_3d)
        assert fly.has_japanese(fly.smap.circuit("okayama_gp").credit_3d)


def test_parse_at() -> None:
    assert fly.parse_at("track:260, pit:20.5,card,closing") == [
        ("track", 260.0),
        ("pit", 20.5),
        ("card", 0.0),
        ("closing", 0.0),
    ]
    with pytest.raises(ValueError):
        fly.parse_at("lap:3")


def test_photo_cache_keeps_the_move(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    root = tmp_path / "vshizuoka"
    (root / "Ortho" / "S").mkdir(parents=True)
    (root / "Ortho" / "S" / "a.tif").write_bytes(b"")
    (root / "mosaic.json").write_text('{"key": {"codes": ["S"]}}')
    made = []

    def mosaic(root_: Path, codes: list[str], *, fetch: bool = True) -> object:
        made.append(codes)
        return fly.sv.Ortho(np.zeros((4, 5, 3), np.uint8), 100.0, 200.0, 0.2)

    monkeypatch.setattr(fly.sv, "ortho_mosaic", mosaic)
    monkeypatch.setattr(fly, "cache_dir", lambda layout: tmp_path / "cache")
    _, e0, n1, cell = fly.load_photo("fuji_gp", root, False, (0.46, 0.06))
    assert (e0, n1, cell) == pytest.approx((100.46, 200.06, 0.2)) and len(made) == 1
    fly.load_photo("fuji_gp", root, False, (0.46, 0.06))
    assert len(made) == 1  # the same move: the cache is used
    _, e0, _, _ = fly.load_photo("fuji_gp", root, False, (0.0, 0.0))
    assert e0 == 100.0 and len(made) == 2
    (tmp_path / "cache" / "ortho.json").write_text('{"east0": 100.0, "north1": 200.0, "cell": 0.2}')
    _, e0, _, _ = fly.load_photo("fuji_gp", root, False, (0.46, 0.06))
    assert e0 == pytest.approx(100.46) and len(made) == 3


def test_fuji_table_states_the_move() -> None:
    fly.setup("fuji_gp", rasters=False)
    path = fly.smap.default_table_path(fly.S.circuit)
    header = [r for r in path.read_text(encoding="utf-8").splitlines() if r.startswith("#")]
    move = fly.sv.photo_move(header)
    assert move is not None and 0.3 < move[0] < 0.7


def test_sugo_photo_uses_the_survey_without_b2(tmp_path, monkeypatch):
    from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura

    track = {"x_m": np.array([-5000.0, -4900.0]), "y_m": np.array([-206000.0, -206100.0])}
    pit = {"x_m": np.array([-4800.0]), "y_m": np.array([-206050.0])}

    def mosaic(root, east, north, *, fetch, margin_m, plane):
        np.testing.assert_array_equal(east, [*track["x_m"], *pit["x_m"]])
        np.testing.assert_array_equal(north, [*track["y_m"], *pit["y_m"]])
        assert plane == fly.sv.PLANE_X
        assert fetch and margin_m == fly.GSI_PHOTO_MARGIN_M
        return fly.sv.Ortho(np.zeros((4, 5, 3), np.uint8), -5220.0, -205780.0, 0.5)

    monkeypatch.setattr(fly, "REPO", tmp_path)
    monkeypatch.setattr(fly, "cache_dir", lambda layout: tmp_path / "cache")
    monkeypatch.setattr(fly.sv, "read_table", lambda path: track)
    monkeypatch.setattr(fly.smap, "read_pit", lambda path: pit)
    monkeypatch.setattr(survey_sodegaura, "ortho_mosaic", mosaic)
    rgb, e0, n1, cell = fly.load_photo("sugo", tmp_path / "sugo", True, fetch=True)
    assert rgb.shape == (4, 5, 3)
    assert (e0, n1, cell) == (-5220.0, -205780.0, 0.5)


def test_sugo_hills_join_the_road_and_kerbs(monkeypatch) -> None:
    from matplotlib.tri import LinearTriInterpolator, Triangulation
    from scipy.spatial import cKDTree

    fly.setup("sugo", rasters=False)
    t = fly.S.t
    # A synthetic steep hillside at each road edge exposes coarse terrain
    # triangles that straddle the descending back straight.
    cell = fly.GROUND_CELL
    e0, n1 = t["x_m"].min() - 100, t["y_m"].max() + 100
    rows = math.ceil((np.ptp(t["y_m"]) + 200) / fly.GROUND_BLOCK) * 4
    cols = math.ceil((np.ptp(t["x_m"]) + 200) / fly.GROUND_BLOCK) * 4
    e = e0 + (np.arange(cols) + 0.5) * cell
    n = n1 - (np.arange(rows) + 0.5) * cell

    centre = np.c_[t["x_m"], t["y_m"]]
    tree = cKDTree(centre)

    def hill(x, y):
        x, y = np.broadcast_arrays(x, y)
        xy = np.stack((x, y), axis=-1)
        _, near = tree.query(xy)
        heading = t["heading_rad"][near]
        dx, dy = np.moveaxis(xy - centre[near], -1, 0)
        along = dx * np.cos(heading) + dy * np.sin(heading)
        side = -dx * np.sin(heading) + dy * np.cos(heading)
        left = np.fmax(t["left_m"], t["left_kerb_m"])
        right = np.fmax(t["right_m"], t["right_kerb_m"])
        edge = np.where(side >= 0, left[near], right[near])
        return (
            t["z_m"][near]
            + t["grade"][near] * along
            + np.tan(t["bank_rad"][near]) * side
            + np.maximum(0.0, np.abs(side) - edge - 0.8)
        )

    dem = fly.sv.Raster(hill(e[None, :], n[:, None]), e0, n1, cell)
    rgb = np.full((rows, cols, 3), 120, np.uint8)
    monkeypatch.setattr(fly, "GROUND_REACH", 70.0)
    monkeypatch.setattr(fly, "load_photo", lambda *args: (rgb, e0, n1, cell))
    monkeypatch.setattr(fly, "load_ground", lambda *args: (dem, dem, (280.0, 340.0, 1.0)))
    monkeypatch.setattr(fly, "text_font", lambda size, *args: fly.font(size))
    fly.setup("sugo")
    verts, ii = np.unique(fly.S.TV.reshape(-1, 3), axis=0, return_inverse=True)
    quads = ii.reshape(-1, 4)
    triangles = np.r_[quads[:, [0, 1, 2]], quads[:, [0, 2, 3]]]
    triangles = triangles[triangles[:, 1] != triangles[:, 2]]
    ground = LinearTriInterpolator(Triangulation(verts[:, 0], verts[:, 1], triangles), verts[:, 2])

    sel = (t["s_m"] >= 1300) & (t["s_m"] <= 1820)
    fractions = np.linspace(0.005, 0.995, 97)
    left, right = fly.offset_points(t, t["left_m"]), fly.offset_points(t, -t["right_m"])
    points = right[sel, None, :] + (left - right)[sel, None, :] * fractions[None, :, None]
    delta = ground(points[..., 0], points[..., 1]) - points[..., 2]
    assert delta.count() > 0
    assert delta.max() < 0.05

    for side, sign in (("left", 1.0), ("right", -1.0)):
        width = t[f"{side}_kerb_m"]
        mask = sel & np.isfinite(width) & (width > t[f"{side}_m"])
        inner = fly.offset_points(t, sign * t[f"{side}_m"])
        outer = fly.offset_points(t, sign * width)
        points = inner[mask, None, :] + (outer - inner)[mask, None, :] * fractions[None, :, None]
        delta = ground(points[..., 0], points[..., 1]) - points[..., 2]
        assert delta.count() > 0
        assert delta.max() < 0.05

    station = fly.S.track.at(1500.0)
    heading = fly.S.track.angle(fly.S.track.hd, 1500.0)
    for offset in (-30.0, 30.0):
        x = station[0] - np.sin(heading) * offset
        y = station[1] + np.cos(heading) * offset
        assert float(ground(x, y)) == pytest.approx(hill(x, y), abs=0.15)


def test_okayama_terrain_joins_the_track_and_pit(monkeypatch) -> None:
    from matplotlib.tri import LinearTriInterpolator, Triangulation
    from scipy.spatial import cKDTree

    fly.setup("okayama_gp", rasters=False)
    t, p = fly.S.t, fly.S.p
    cell = fly.GROUND_CELL
    xs, ys = fly.route_coordinates(t, p)
    e0, n1 = xs.min() - 70, ys.max() + 70
    rows = math.ceil((np.ptp(ys) + 140) / fly.GROUND_BLOCK) * 4
    cols = math.ceil((np.ptp(xs) + 140) / fly.GROUND_BLOCK) * 4

    # A banked roadside hillside and raised ground along the pit apron.
    centre = np.c_[xs, ys]
    e, n = np.meshgrid(e0 + (np.arange(cols) + 0.5) * cell, n1 - (np.arange(rows) + 0.5) * cell)
    xy = np.stack((e, n), axis=-1)
    _, near = cKDTree(centre).query(xy)
    z = np.r_[t["z_m"], p["z_m"]][near]
    heading = np.r_[t["heading_rad"], p["heading_rad"]][near]
    dx, dy = np.moveaxis(xy - centre[near], -1, 0)
    side = -dx * np.sin(heading) + dy * np.cos(heading)
    z += np.r_[np.tan(t["bank_rad"]), np.tan(p["bank_rad"])][near] * side
    z += 0.2 * np.maximum(0.0, np.abs(side) - 4.0)
    dem = fly.sv.Raster(z, e0, n1, cell)
    rgb = np.full((rows, cols, 3), 120, np.uint8)
    monkeypatch.setattr(fly, "GROUND_REACH", 40.0)
    monkeypatch.setattr(fly, "load_photo", lambda *args: (rgb, e0, n1, cell))
    monkeypatch.setattr(fly, "load_ground", lambda *args: (dem, dem, (250.0, 300.0, 1.0)))
    monkeypatch.setattr(fly, "text_font", lambda size, *args: fly.font(size))
    fly.setup("okayama_gp")
    assert np.all(fly.S.TV[:, 2] == fly.S.TV[:, 3])  # triangles of the joined mesh
    verts, ii = np.unique(fly.S.TV[:, :3].reshape(-1, 3), axis=0, return_inverse=True)
    ground = LinearTriInterpolator(
        Triangulation(verts[:, 0], verts[:, 1], ii.reshape(-1, 3)), verts[:, 2]
    )
    fractions = np.linspace(0.005, 0.995, 97)
    for table, start, end in ((t, 700, 850), (p, 300, 645)):
        sel = (table["s_m"] >= start) & (table["s_m"] <= end)
        left = fly.offset_points(table, table["left_m"])[sel]
        right = fly.offset_points(table, -table["right_m"])[sel]
        points = right[:, None, :] + (left - right)[:, None, :] * fractions[None, :, None]
        delta = ground(points[..., 0], points[..., 1]) - points[..., 2]
        assert delta.filled(-np.inf).max() < 0.05


def test_sugo_miyagi_photo_grid_and_route_coverage(tmp_path, monkeypatch):
    from motorsports_data_notebook.tire_model.lapsim import survey_sugo_miyagi as miyagi

    monkeypatch.syspath_prepend(str(_SCRIPT.parent))
    fly.setup("sugo", rasters=False, miyagi=True)
    assert fly.S.imagery.photo == "Miyagi 2023 (aligned)"
    assert fly.S.imagery.ground == "GSI DEM1A (1 m)"
    assert fly.S.approximate_gate and fly.S.depth_scene
    x = np.r_[fly.S.t["x_m"], fly.S.p["x_m"]]
    y = np.r_[fly.S.t["y_m"], fly.S.p["y_m"]]
    source = np.array([[[255, 0, 0], [0, 255, 0]], [[0, 0, 255], [255, 255, 255]]], np.uint8)

    def crop(root, bounds, *, aligned, resolution_m=0.2, offline):
        assert root == tmp_path
        assert aligned and offline and resolution_m == 0.2
        w, s, e, n = bounds
        assert w == math.floor(x.min() - fly.GSI_PHOTO_MARGIN_M)
        assert n == math.ceil(y.max() + fly.GSI_PHOTO_MARGIN_M)
        native = miyagi.MIYAGI_BOUNDS
        assert native[0] <= w < e <= native[2] and native[1] <= s < n <= native[3]
        # Every heading-up road or pit window has its four corners within this crop.
        for c in (fly.S.t, fly.S.p):
            hd = c["heading_rad"]
            for across in (-30.0, 30.0):
                for along in (-35.0, 69.0):
                    east = c["x_m"] + along * np.cos(hd) - across * np.sin(hd)
                    north = c["y_m"] + along * np.sin(hd) + across * np.cos(hd)
                    assert east.min() > w and east.max() < e
                    assert north.min() > s and north.max() < n
        return source, (w, n - 0.4, w + 0.4, n)

    monkeypatch.setattr(miyagi, "load_miyagi_crop", crop)
    table = fly.smap.default_table_path("sugo")
    key, layer = fly.load_selected_photo("sugo", tmp_path, table, x, y, "aligned")
    assert key == "aligned"
    photo = layer.raster
    fly.S.rgb, fly.S.oe0, fly.S.on1, fly.S.ocell = (
        photo.rgb,
        photo.bounds[0],
        photo.bounds[3],
        photo.cell,
    )
    assert fly.S.rgb is source
    assert fly.GROUND_BLOCK / fly.S.ocell == pytest.approx(40)
    # The photo's origin is in the same corner convention as the GSI ground grid.
    # The sample at the centre of its NW pixel is the NW source pixel, and the
    # intersection of four neighbouring pixels is their bilinear mean.
    points = fly.sample_photo(
        np.array([fly.S.oe0 + 0.1, fly.S.oe0 + 0.2]),
        np.array([fly.S.on1 - 0.1, fly.S.on1 - 0.2]),
    )
    np.testing.assert_allclose(points, [[255, 0, 0], [127, 127, 127]], atol=1)
    fly.setup("sugo", rasters=False)
    assert fly.S.imagery.photo == "GSI July 2022 aerial imagery"


def test_miyagi_option_requires_sugo(capsys):
    for args in (["okayama_gp", "--miyagi"], ["sugo", "--miyagi", "--source", "raw"]):
        with pytest.raises(SystemExit) as exc:
            fly.main(args)
        assert exc.value.code == 2
        assert "--miyagi is available for SUGO only" in capsys.readouterr().err


def test_selected_photo_reuses_preview_loader_and_requires_explicit_fetch(tmp_path, monkeypatch):
    monkeypatch.syspath_prepend(str(_SCRIPT.parent))
    import survey_previews

    calls = []
    rgb = np.zeros((2, 2, 3), np.uint8)

    def load(layout, cache, bounds, *, offline, table, source):
        calls.append((layout, cache, bounds, offline, table, source))
        return {
            source: survey_previews.PhotoLayer(
                survey_previews.Raster(rgb, bounds), "label", "credit"
            )
        }

    monkeypatch.setattr(survey_previews, "load_photos", load)
    table = tmp_path / "okayama_gp.csv"
    xs, ys = np.array([100.1, 101.2]), np.array([-200.3, -199.4])
    key, layer = fly.load_selected_photo("okayama_gp", tmp_path, table, xs, ys, "aligned")
    assert key == "aligned" and layer.raster.rgb is rgb
    assert calls[-1] == ("okayama_gp", tmp_path, (-120, -421, 322, 21), True, table, "aligned")
    fly.load_selected_photo("okayama_gp", tmp_path, table, xs, ys, "aligned", fetch=True)
    assert calls[-1][3] is False


def test_fetch_photo_source_and_miyagi_alias(monkeypatch):
    calls = []

    def load(layout, root, table, xs, ys, source, *, fetch=False):
        calls.append((layout, source, fetch))

    monkeypatch.setattr(fly, "load_selected_photo", load)
    fly.main(["okayama_gp", "--source", "raw", "--fetch-photo"])
    fly.main(["sugo", "--miyagi", "--fetch-photo"])
    fly.main(["sugo", "--source", "aligned", "--fetch-photo"])
    assert calls == [
        ("okayama_gp", "raw", True),
        ("sugo", "aligned", True),
        ("sugo", "aligned", True),
    ]


def test_missing_selected_photo_advertises_matching_fetch_command(tmp_path, monkeypatch):
    monkeypatch.syspath_prepend(str(_SCRIPT.parent))
    import survey_previews

    def missing(*args, **kwargs):
        raise FileNotFoundError("raw source")

    monkeypatch.setattr(survey_previews, "load_photos", missing)
    with pytest.raises(fly.MissingCache, match="okayama_gp --fetch-photo --source aligned"):
        fly.load_selected_photo(
            "okayama_gp",
            tmp_path,
            tmp_path / "okayama_gp.csv",
            np.array([0, 1]),
            np.array([0, 1]),
            "aligned",
        )


def test_selected_okayama_layer_keeps_survey_geometry_and_uses_photo_credit(monkeypatch):
    fly.setup("okayama_gp", rasters=False)
    expected = fly.S.track.x.copy()
    rgb = np.zeros((2, 2, 3), np.uint8)
    layer = SimpleNamespace(
        raster=SimpleNamespace(rgb=rgb, bounds=(-10000.0, -120001.0, -9999.0, -120000.0), cell=0.5),
        label="GSI · aligned to iBox",
        credit="GSI source credit; registered to iBox.",
    )
    monkeypatch.setattr(fly, "load_selected_photo", lambda *args: ("aligned", layer))
    monkeypatch.setattr(fly, "load_ground", lambda *args: (None, None, (0.0, 1.0, 1.0)))
    monkeypatch.setattr(
        fly, "build_terrain", lambda *args, **kwargs: (np.zeros((1, 4, 3)), np.zeros((1, 3)))
    )
    monkeypatch.setattr(fly, "text_font", lambda size, *args: fly.font(size))
    fly.setup("okayama_gp", source="aligned")
    assert fly.S.rgb is rgb and fly.S.ocell == 0.5
    assert fly.S.imagery.photo == layer.label
    assert fly.S.oe0 == -10000.0 and fly.S.on1 == -120000.0
    assert layer.credit in fly.S.closing
    assert "GSI · aligned to iBox" in " ".join(fly.S.credit)
    np.testing.assert_array_equal(fly.S.track.x, expected)


def test_closing_card_draws_each_paragraph_on_its_own_line(monkeypatch):
    texts = []

    def text(xy, value, **kwargs):
        texts.append((xy, value))

    monkeypatch.setattr(
        fly.S, "closing", "Attribution paragraph.\nRegistration paragraph.", raising=False
    )
    monkeypatch.setattr(fly.S, "f_card", fly.font(20), raising=False)
    monkeypatch.setattr(fly.S, "f_card_title", fly.font(30), raising=False)
    monkeypatch.setattr(fly.ImageDraw, "Draw", lambda img: SimpleNamespace(text=text))
    fly.closing_card()
    assert texts == [
        ((160, 110), "Sources"),
        ((160, 170), "Attribution paragraph."),
        ((160, 202), "Registration paragraph."),
    ]
