"""The main Motegi pit, its two shared edges and the observed frontage."""

from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_motegi_pit as builder
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
TRACK = SURVEY / "motegi_full.csv"
PIT = SURVEY / "motegi_full_pit.csv"


def test_detect_two_edges_and_ignore_gaps_in_the_wall():
    rgb = np.full((80, 520, 3), 160.0)
    rgb[23:25, :] = 190
    rgb[23:25, 150:190] = 160
    rgb[44:58, :] = 200
    rgb[58:, :] = 120
    wall, front = builder._garage_edges(sv.Ortho(rgb, -260, 0, 0.5), 0j, 1 + 0j)
    for line, expected in [(wall, 12.5), (front, 29.0)]:
        np.testing.assert_allclose(np.polyval(line, [-245, -15]), expected, atol=0.2)


def test_two_tapers_adjoin_track_in_plan_and_elevation():
    track = SurveyTrack.load(TRACK)
    pit = SurveyTrack.load(PIT)
    c = pit.columns
    assert not pit.closed and 598 < pit.length_m < 605
    joined = c["left_join"].astype(bool)
    assert joined[0] and joined[-1] and len(sp.open_runs(joined)) == 2
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert c["width_m"][1:-1].min() > 0
    assert c["width_m"][~joined].min() > 4
    s = c["join_track_s_m"][joined]

    def at(name):
        return np.interp(s, track.s, track.columns[name], period=track.length_m)

    dx = c["left_x_m"][joined] - at("right_x_m")
    dy = c["left_y_m"][joined] - at("right_y_m")
    dz = (
        pit.z[joined]
        + c["left_m"][joined] * np.tan(pit.bank[joined])
        - at("z_m")
        + at("right_m") * np.tan(at("bank_rad"))
    )
    assert np.max(np.hypot(dx, dy)) < 0.002
    assert np.max(abs(dz)) < 0.01
    assert np.max(abs(c["grade"])) < 0.04 and np.max(abs(pit.bank)) < 0.045


def test_narrow_dogleg_avoids_paddock_links_and_then_widens_at_garages():
    t = SurveyTrack.load(TRACK).columns
    c = SurveyTrack.load(PIT).columns
    origin = complex(t["x_m"][0], t["y_m"][0])
    direction = np.exp(1j * t["heading_rad"][0])
    p = (c["x_m"] + 1j * c["y_m"] - origin) / direction
    # Controls describe the asphalt midpoint. The smooth reference cuts
    # inside it in the short succession of tight bends at pit entry.
    p += 0.5j * np.exp(1j * c["heading_rad"]) / direction * (c["left_m"] - c["right_m"])
    for point in [-352 - 69j, -332 - 53j, -315 - 58j, -296 - 42j]:
        assert min(abs(p - point)) < 1.5
    apron = (p.real > -235) & (p.real < -25)
    assert np.count_nonzero(apron) > 200
    assert c["working_lane"][apron].all() and c["left_wall"][apron].all()
    for side, y in (("left", 12.5), ("right", 29.3)):
        z = (c[side + "_x_m"] + 1j * c[side + "_y_m"] - origin) / direction
        assert np.max(abs(z.imag[apron] + y)) < 0.2
        assert c[side + "_edge_weak"][c[side + "_bridged"] == 1].all()
    assert np.isnan(c["line_s_m"]).all() and not c["line_kind"].any()
