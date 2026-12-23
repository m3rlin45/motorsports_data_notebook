from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_sugo_pit as builder
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
PIT = SURVEY / "sugo_pit.csv"


def test_frontage_skips_the_tower_and_uses_the_full_apron(monkeypatch):
    monkeypatch.setattr(builder.ss, "ORIGIN", 0j)
    monkeypatch.setattr(builder.ss, "AXIS", 1 + 0j)
    rgb = np.full((60, 640, 3), 90.0)
    rgb[17:22] = 200
    rgb[31:46] = 180
    rgb[:, 230:310] = 50  # gap between the garage blocks
    wall, roof = builder._frontage(sv.Ortho(rgb, -130, 0, 0.5))
    np.testing.assert_allclose(np.polyval(wall, [-120, 170]), 11, atol=0.2)
    np.testing.assert_allclose(np.polyval(roof, [-120, 170]), 23, atol=0.2)


def test_both_tapers_share_the_course_edge_and_height():
    track = SurveyTrack.load(SURVEY / "sugo.csv")
    pit = SurveyTrack.load(PIT)
    assert not pit.closed and 870 < pit.length_m < 879
    c = pit.columns
    joined = c["left_join"].astype(bool)
    assert len(sp.open_runs(joined)) == 2 and joined[0] and joined[-1]
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert np.min(c["width_m"][~joined]) > 3.3
    assert np.isfinite(c["cross_rms_m"]).all()
    s = c["join_track_s_m"][joined]

    def at(name):
        return np.interp(s, track.s, track.columns[name], period=track.length_m)

    dx = c["left_x_m"][joined] - at("right_x_m")
    dy = c["left_y_m"][joined] - at("right_y_m")
    assert np.hypot(dx, dy).max() < 0.002
    pit_z = c["z_m"][joined] + c["left_m"][joined] * np.tan(c["bank_rad"][joined])
    track_z = at("z_m") - at("right_m") * np.tan(at("bank_rad"))
    assert np.max(abs(pit_z - track_z)) < 0.01


def test_uphill_entry_garage_blocks_and_four_wheel_fork():
    c = SurveyTrack.load(PIT).columns

    def local(prefix):
        z = c[prefix + "x_m"] + 1j * c[prefix + "y_m"]
        return (z - builder.ss.ORIGIN) / builder.ss.AXIS

    covered = c["covered"].astype(bool)
    assert covered.any() and c["left_join"][covered].all()
    garages = c["working_lane"].astype(bool)
    assert len(sp.open_runs(garages)) == 2 and c["left_wall"][garages].all()
    np.testing.assert_allclose(c["width_m"][garages], 12, atol=0.5)
    for side in ("left_", "right_"):
        assert c[side + "bridged"][covered].all()
        # A section normal can also intersect the far side of the bend.
        assert np.max(abs(np.diff(local(side)))) < 1.5
    # The exit wraps inside both bends and takes the car branch on the
    # course side of the chevrons. The motorcycle lane stays north of it.
    z = local("")
    for point in (271 - 60j, 205 - 117j, 132 - 125j):
        assert np.min(abs(z - point)) < 1.5
