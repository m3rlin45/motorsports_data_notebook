"""SUGO four-wheel alignment, registered to the July 2022 GSI photo."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_sugo as sugo
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/sugo.csv"


def test_gate_and_car_course():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed
    assert abs(track.length_m - 3586) < 12
    assert 0.99 < track.h < 1.01
    # Grid stripe in front of the tower. The parallel pit wall and the
    # motorcycle chicane are both plausible false matches for an image fit.
    assert abs(complex(track.x[0], track.y[0]) - sugo.ORIGIN) < 0.5
    assert abs(np.exp(1j * c["heading_rad"][0]) - sugo.AXIS) < 0.01
    east, north = sv.latlon_to_jpc(c["lat"], c["lon"], sugo.PLANE)
    np.testing.assert_allclose(east, track.x, rtol=0, atol=0.002)
    np.testing.assert_allclose(north, track.y, rtol=0, atol=0.002)
    assert np.all((c["width_m"] > 8.8) & (c["width_m"] < 13))
    assert 69 < np.ptp(track.z) < 72
    assert -0.09 < np.median(c["grade"][1550:1750]) < -0.07
    assert 0.09 < np.median(c["grade"][3100:3280]) < 0.11
    assert np.max(c["cross_rms_m"]) < 0.08


def test_photo_edges_stay_on_the_car_course_at_junctions():
    c = SurveyTrack.load(TABLE).columns
    # Plane X checkpoints at the grid, pit lane exit and both ends of
    # the motorcycle diversion. The outside edge stays off the run-off.
    picks = {
        "left": (-4834.5 - 206210j, -4768.5 - 206366j, -5513 - 206274.5j, -5487.5 - 206212j),
        "right": (-4836 - 206222j, -4772.5 - 206357j, -5503 - 206275.5j, -5480 - 206217.5j),
    }
    for side, points in picks.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        for point in points:
            assert np.min(np.abs(edge - point)) < 0.9
        segment = np.roll(edge, -1) - edge
        curvature = np.angle(segment / np.roll(segment, 1)) / np.abs(segment)
        assert np.max(np.abs(curvature - np.roll(curvature, 1))) < 0.03
        weak = c[f"{side}_edge_weak"]
        assert np.all(weak[c[f"{side}_bridged"] == 1] == 1)
        assert np.all(weak[2760:2940] == 1)
    assert np.all(c["right_bridged"][[550, 2884, 2940, 3250]] == 1)
