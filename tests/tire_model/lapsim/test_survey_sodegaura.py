"""Offline checks for the Sodegaura format-3 survey and paired edge tracing."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura as ss
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/sodegaura.csv"


def test_pair_tracer_uses_both_edges_to_cross_a_gap():
    offsets = np.arange(0.0, 12.0, 0.25)
    left = np.zeros((31, len(offsets)))
    right = np.zeros_like(left)
    left[:, 28] = 14.0
    right[:, 32] = 14.0
    # The right edge is visible across the seam, where the left edge is not.
    blind = [29, 30, 0, 1]
    left[blind, 28] = 0.0
    left[blind, 8] = 18.0
    li, ri = ss._paired_edges(left, right, offsets, nominal_width_m=15.0)
    assert np.all(li == 28)
    assert np.all(ri == 32)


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
        assert np.isnan(c[f"{side}_kerb_m"]).all()

    samples = track.path([0.0, track.length_m], 2.0)
    np.testing.assert_allclose(samples.x[0], samples.x[1], atol=1e-6)
    np.testing.assert_allclose(samples.y[0], samples.y[1], atol=1e-6)
    np.testing.assert_allclose(samples.z[0], samples.z[1], atol=1e-6)

    east, north = sv.latlon_to_jpc(c["lat"], c["lon"], ss.PLANE)
    np.testing.assert_allclose(east, track.x, rtol=0.0, atol=0.002)
    np.testing.assert_allclose(north, track.y, rtol=0.0, atol=0.002)
