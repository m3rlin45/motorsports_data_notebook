"""Offline checks for the Sodegaura format-3 survey and paired edge tracing."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura as ss
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/sodegaura.csv"


def test_colour_gradient_finds_verge_before_gravel_or_wall():
    # The verge has almost the same luminance as the asphalt. Behind it
    # are much stronger contrasts, the gravel and a dark barrier.
    rgb = np.empty((31, 60, 3))
    rgb[:, :28] = (145, 145, 151)
    rgb[:, 28:36] = (139, 150, 139)
    rgb[:, 36:46] = (192, 177, 160)
    rgb[:, 46:] = (50, 50, 56)
    scores = ss._section_score(ss._departure(rgb, rgb[:, :8]))
    assert np.all(scores[:, 27] > scores[:, 35:].max(axis=1))
    assert np.all(np.abs(np.argmax(scores, axis=1) - 27.5) <= 3)


def test_centre_search_uses_both_edges_across_gate():
    left = np.zeros((31, 51))
    right = np.zeros_like(left)
    left[:, 20] = right[:, 30] = 1.0
    # Opposite ordering of outward offsets. Even through the timing gate,
    # a short gap on the left must not pull the pair onto a secondary edge.
    blind = [29, 30, 0, 1]
    left[blind, 20] = 0.0
    left[blind, 16] = 1.1
    assert np.all(ss._centre_path(left + right[:, ::-1]) == 20)


def test_sodegaura_asphalt_edges_at_photo_landmarks():
    # GSI June 2024 aerial photo, processed. Approximate photo readings
    # in plane IX, held fixed as the new fit changes the lap's stationing.
    controls = {
        "left": [
            (23449.03, -67262.29),  # verge, well before the barrier
            (23448.27, -67282.49),
            (23448.07, -67302.72),
            (23215.45, -67192.33),  # opposite the apron
        ],
        "right": [
            (23184.04, -67201.64),  # pale divider across the apron
            (23009.36, -67319.97),  # shadowed verge before the pit wall
            (23013.47, -67311.84),
        ],
    }
    c = SurveyTrack.load(TABLE).columns
    for side, points in controls.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        segment = np.roll(edge, -1) - edge
        for x, y in points:
            relative = complex(x, y) - edge
            fraction = np.clip((relative / segment).real, 0, 1)
            assert np.min(np.abs(relative - fraction * segment)) < 0.85


def test_sodegaura_edges_are_smooth_in_plan():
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
        for start, stop in [(250, 315), (505, 625), (2220, 2410)]:
            straight = edge[start:stop] - edge[start]
            normal = (straight * np.exp(-1j * np.angle(straight[-1]))).imag
            assert np.max(abs(normal)) < 0.02


def test_sodegaura_table_closes_and_supports_driving_offsets():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed
    assert len(track.s) > 2400
    assert abs(track.length_m - 2436.0) < 12.0
    assert 0.99 < track.h < 1.01
    assert np.isfinite(track.z).all()
    assert 13.0 < np.ptp(track.z) < 15.0
    assert np.max(np.abs(track.bank)) < 0.05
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
