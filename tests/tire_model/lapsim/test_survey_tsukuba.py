from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_tsukuba as ss
from motorsports_data_notebook.tire_model.lapsim.survey_line import SmoothLine
from motorsports_data_notebook.tire_model.lapsim.survey_sodegaura import Dem5aSurface
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/tsukuba_2000.csv"


def test_chroma_detects_grass_before_brighter_gravel_and_masks_gantry():
    rgb = np.empty((60, 96, 3))
    rgb[:] = (210, 197, 178)
    rgb[15:45] = (136, 151, 136)
    rgb[20:40] = (144, 144, 152)
    photo = sv.Ortho(rgb, -2.0, 15.0, 0.5)
    s = np.arange(40.0)
    z = np.zeros_like(s)
    line = SmoothLine(s, z, s, 1.0, z, z, False, z)
    left, wl, right, wr = ss._observe(photo, line, np.full_like(s, 10), 0.045)
    for d, w in ((left, wl), (right, wr)):
        np.testing.assert_allclose(d, 5, atol=0.4)
        assert not w[:11].any() and np.min(w[11:]) > 0.5


def test_no_fallback_when_dem5a_is_unavailable(tmp_path):
    dem = Dem5aSurface(tmp_path, fetch=False)
    with pytest.raises(FileNotFoundError, match="DEM5A"):
        dem.sample(np.array([ss.ORIGIN.real]), np.array([ss.ORIGIN.imag]))


def test_photo_landmarks_on_car_loop():
    # Plane IX regression points from the reviewed photo overlay. The
    # right edge skirts the island, excluding the motorcycle diversion.
    controls = {
        "left": [(7814, 16564.5), (7960.5, 16571), (7943, 16547)],
        "right": [
            (7967.5, 16704.5),
            (7983, 16705.5),
            (7993.5, 16706.5),
            (7935.5, 16552.5),
            (7747.5, 16528.5),
            (7750.5, 16603),
        ],
    }
    c = SurveyTrack.load(TABLE).columns
    for side, points in controls.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        for x, y in points:
            assert min(abs(edge - complex(x, y))) < 0.9
    assert np.all(c["right_bridged"][920:1025])
    assert np.all(c["left_bridged"][1660:1760])


def test_tsukuba_edges_are_smooth_in_plan():
    # Check the physical curves, including the seam. Width alone would
    # miss a pair of edges wandering in the same direction.
    c = SurveyTrack.load(TABLE).columns
    for side in ("left", "right"):
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        segment = np.roll(edge, -1) - edge
        previous = np.roll(segment, 1)
        curvature = np.angle(segment / previous) / (0.5 * (abs(segment) + abs(previous)))
        change = curvature - np.roll(curvature, 1)
        assert np.sqrt(np.mean(change**2)) < 0.003
        assert np.max(abs(change)) < 0.03
        for start, stop in [(10, 118), (1380, 1725), (2050, 2115)]:
            straight = edge[start:stop] - edge[start]
            normal = (straight * np.exp(-1j * np.angle(straight[-1]))).imag
            assert np.max(abs(normal)) < 0.02


def test_tsukuba_table_closes_and_supports_driving_offsets():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed
    assert len(track.s) > 2100
    assert abs(track.length_m - 2117.0) < 4.0
    assert 0.99 < track.h < 1.01
    assert np.isfinite(track.z).all()
    assert 4.5 < np.ptp(track.z) < 5.5
    assert np.max(np.abs(track.bank)) < 0.11
    assert np.min(track.left_m) > 4.0 and np.min(track.right_m) > 4.0
    assert np.all(c["left_open"] == 0) and np.all(c["right_open"] == 0)
    assert not track.has_residuals

    for side in ("left", "right"):
        assert np.any(c[f"{side}_bridged"])
        assert np.all(c[f"{side}_edge_weak"][c[f"{side}_bridged"] == 1] == 1)
        assert np.all(c[f"{side}_limit_assumed"] == 1)
        assert np.isnan(c[f"{side}_line_m"]).all()
        assert np.isfinite(c[f"{side}_kerb_m"]).any()

    samples = track.path([0.0, track.length_m], 2.0)
    np.testing.assert_allclose(samples.x[0], samples.x[1], atol=1e-6)
    np.testing.assert_allclose(samples.y[0], samples.y[1], atol=1e-6)
    np.testing.assert_allclose(samples.z[0], samples.z[1], atol=1e-6)

    east, north = sv.latlon_to_jpc(c["lat"], c["lon"], ss.PLANE)
    np.testing.assert_allclose(east, track.x, rtol=0.0, atol=0.002)
    np.testing.assert_allclose(north, track.y, rtol=0.0, atol=0.002)
