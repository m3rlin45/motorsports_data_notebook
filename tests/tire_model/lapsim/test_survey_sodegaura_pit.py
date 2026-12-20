"""Offline checks of the Sodegaura pit survey and its joins to the main track."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura_pit as builder
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
TRACK = SURVEY / "sodegaura.csv"
PIT = SURVEY / "sodegaura_pit.csv"


def test_frontage_fit_ignores_short_gaps_in_wall_and_shadow_after_bright_band():
    rgb = np.full((60, 600, 3), 120.0)
    rgb[:26] = 200
    rgb[:26, 180:220] = 120
    rgb[41:42] = 190
    rgb[42:] = 30
    wall, front = builder._garage_edges(sv.Ortho(rgb, -250, 0, 0.5), 0j, 1 + 0j)
    np.testing.assert_allclose(np.polyval(wall, [-235, -36]), 13, atol=0.2)
    np.testing.assert_allclose(np.polyval(front, [-235, -36]), 20.5, atol=0.2)


def test_tapered_mouths_share_track_edge_in_plan_and_height():
    track = SurveyTrack.load(TRACK)
    pit = SurveyTrack.load(PIT)
    c = pit.columns
    joined = c["left_join"].astype(bool)
    assert not pit.closed and 409 < pit.length_m < 412
    assert len(sp.open_runs(joined)) == 2 and joined[0] and joined[-1]
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert np.min(c["width_m"][~joined]) > 3
    s = c["join_track_s_m"][joined]
    assert np.count_nonzero(np.diff(s) < 0) == 1

    def at(name):
        return np.interp(s, track.s, track.columns[name], period=track.length_m)

    dx = c["left_x_m"][joined] - at("right_x_m")
    dy = c["left_y_m"][joined] - at("right_y_m")
    assert np.max(np.hypot(dx, dy)) < 0.002
    pit_z = c["z_m"][joined] + c["left_m"][joined] * np.tan(c["bank_rad"][joined])
    course_z = at("z_m") - at("right_m") * np.tan(at("bank_rad"))
    assert np.max(abs(pit_z - course_z)) < 0.01


def test_trackside_branch_and_garage_edges():
    t = SurveyTrack.load(TRACK).columns
    c = SurveyTrack.load(PIT).columns
    origin = complex(t["x_m"][0], t["y_m"][0])
    direction = np.exp(1j * t["heading_rad"][0])
    local = (c["x_m"] + 1j * c["y_m"] - origin) / direction
    # The paddock road is about 12 m further from the course here.
    assert abs(local[70] - complex(-288, -24)) < 3
    straight = (local.real > -220) & (local.real < -50)
    assert np.count_nonzero(straight) > 165
    for side, across in (("left", 13.15), ("right", 20.7)):
        edge = (c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"] - origin) / direction
        assert np.max(abs(-edge.imag[straight] - across)) < 0.45
        segment = np.diff(edge)
        assert np.max(abs(np.angle(segment[1:] / segment[:-1]))) < 0.1
    covered = c["covered"].astype(bool)
    bridged = c["right_bridged"].astype(bool)
    assert covered.any() and np.all(bridged[covered])
    assert np.all(c["right_edge_weak"][bridged])
    assert np.isnan(c["lane_line_m"]).all() and np.isnan(c["line_s_m"]).all()
    assert not c["line_kind"].any()
