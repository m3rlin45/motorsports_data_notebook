"""Offline checks of the Tsukuba pit survey and its joins to the main track."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_tsukuba_pit as builder
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
TRACK = SURVEY / "tsukuba_2000.csv"
PIT = SURVEY / "tsukuba_2000_pit.csv"


def test_wall_and_frontage_edges_before_roof_shadow(monkeypatch):
    monkeypatch.setattr(builder.ss, "ORIGIN", 0j)
    monkeypatch.setattr(builder.ss, "AXIS", 1 + 0j)
    rgb = np.full((50, 400, 3), 155.0)
    rgb[:19] = 105
    rgb[26:29] = 190
    rgb[29:] = 40
    wall, front = builder._garage_edges(sv.Ortho(rgb, -60, 0, 0.5))
    np.testing.assert_allclose(np.polyval(wall, [-40, 115]), 9.5, atol=0.2)
    np.testing.assert_allclose(np.polyval(front, [35, 115]), 13, atol=0.2)


def test_tapered_mouths_share_track_edge_in_plan_and_height():
    track = SurveyTrack.load(TRACK)
    pit = SurveyTrack.load(PIT)
    c = pit.columns
    joined = c["left_join"].astype(bool)
    assert not pit.closed and 574 < pit.length_m < 578
    assert len(sp.open_runs(joined)) == 2 and joined[0] and joined[-1]
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert np.min(c["width_m"][~joined]) > 2.25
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


def test_final_bend_and_garage_frontage():
    c = SurveyTrack.load(PIT).columns

    def local(side):
        return (c[side + "x_m"] + 1j * c[side + "y_m"] - builder.ss.ORIGIN) / builder.ss.AXIS

    z = local("")
    # The narrow lane runs around the lake between the main circuit
    # and the access road. Check the straight on both sides of the gate.
    assert abs(z[170] - complex(-154.5, -118)) < 2
    assert np.max(c["width_m"][100:222]) < 3.3
    straight = (z.real > -45) & (z.real < 115) & (-z.imag < 20)
    assert straight.sum() > 150 and c["left_wall"][straight].all()
    # Upstream the shadow begins at about 12.7 m. Downstream the
    # bright garage frontage starts closer to 13 m.
    front = np.where(z.real[straight] < 0, 12.7, 13.0)
    for side, y in (("left_", 9.45), ("right_", front)):
        edge = local(side)
        assert np.max(abs(-edge.imag[straight] - y)) < 0.45
        d = np.diff(edge)
        assert np.max(abs(np.angle(d[1:] / d[:-1]))) < 0.06
        bridged = c[side + "bridged"].astype(bool)
        covered = c["covered"].astype(bool)
        assert covered.any() and bridged[covered].all()
        assert c[side + "edge_weak"][bridged].all()
    assert np.isnan(c["lane_line_m"]).all() and np.isnan(c["line_s_m"]).all()
    assert not c["line_kind"].any()
