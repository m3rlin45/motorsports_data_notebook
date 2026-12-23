"""Autopolis full course, photo controls and separation from the pit lane."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_autopolis as sa
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/autopolis.csv"


def test_full_course_from_finish_by_tower():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed and abs(track.length_m - 4674.003) < 20
    # The separate start stripe is 243 m farther along the pit straight.
    assert abs(complex(track.x[0], track.y[0]) - (-2499.14 + 4292j)) < 0.8
    east, north = sv.latlon_to_jpc(c["lat"], c["lon"], sa.PLANE)
    np.testing.assert_allclose(east, track.x, atol=0.002, rtol=0)
    np.testing.assert_allclose(north, track.y, atol=0.002, rtol=0)
    np.testing.assert_allclose(c["kappa_1_per_m"].sum() * track.h, 2 * np.pi, atol=1e-5)
    assert 11 < c["width_m"].min() < 12
    assert 14.5 < c["width_m"][0] < 15.5
    assert np.max(abs(c["kappa_1_per_m"][:620])) < 0.001


def test_edges_follow_visible_stripes_and_bridge_pit_joins():
    # GSI stripe brightness peaks in plane II. The first three left controls
    # distinguish the course marking from the pit wall and exit chevrons.
    # The final right control passes the shortcut on the full course.
    controls = {
        "left": [
            -2413 + 4241.7j,
            -2180 + 4088.8j,
            -2099 + 4035.2j,
            -2218 + 3674.2j,
            -2714.2 + 4203j,
            -2855.8 + 4178j,
            -2990 + 4274.2j,
            -2616 + 4377.7j,
        ],
        "right": [
            -2421 + 4228.8j,
            -2222 + 3684.8j,
            -2542 + 3782.2j,
            -2702.3 + 4207j,
            -2868.2 + 4180j,
            -2990 + 4261.8j,
            -2716.8 + 4462j,
        ],
    }
    c = SurveyTrack.load(TABLE).columns
    for side, points in controls.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        segments = np.roll(edge, -1) - edge
        for point in points:
            delta = point - edge
            fraction = np.clip((delta / segments).real, 0, 1)
            assert np.min(abs(delta - fraction * segments)) < 0.8
        # No kink as the fit enters or leaves a gap.
        k = np.angle(segments / np.roll(segments, 1))
        assert np.max(abs(k - np.roll(k, 1))) < 0.02
        assert c[f"{side}_edge_weak"][c[f"{side}_bridged"] == 1].all()
    assert c["left_bridged"][-120:-70].all()
    assert c["left_bridged"][398:462].all()
    assert c["right_bridged"][4360:4380].all()
