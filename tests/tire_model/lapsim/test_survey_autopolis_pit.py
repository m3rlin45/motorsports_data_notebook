from pathlib import Path

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_autopolis_pit as builder
from motorsports_data_notebook.tire_model.lapsim.circuit import load_circuit, to_circuit
from motorsports_data_notebook.tire_model.lapsim.survey import jpc_to_latlon
from motorsports_data_notebook.tire_model.lapsim.survey_autopolis import PLANE
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
TRACK = SURVEY / "autopolis.csv"
PIT = SURVEY / "autopolis_pit.csv"


def test_reflection_swaps_lateral_geometry_and_preserves_height_profile():
    fields = (
        "left_m",
        "right_m",
        "left_y_m",
        "right_y_m",
        "kappa_1_per_m",
        "bank_rad",
        "heading_rad",
        "z_m",
        "grade",
        "centre_m",
    )
    c = {name: np.array([float(i + 1)]) for i, name in enumerate(fields)}
    reflected = builder.reflect_columns(c)
    np.testing.assert_array_equal(reflected["right_m"], c["left_m"])
    np.testing.assert_array_equal(reflected["right_y_m"], -c["left_y_m"])
    for name in ("kappa_1_per_m", "bank_rad", "heading_rad", "centre_m"):
        np.testing.assert_array_equal(reflected[name], -c[name])
    for name in ("z_m", "grade"):
        np.testing.assert_array_equal(reflected[name], c[name])
    for name, values in builder.reflect_columns(reflected).items():
        np.testing.assert_array_equal(values, c[name])


def test_left_side_pit_shares_both_track_tapers_in_plan_and_height():
    track, pit = SurveyTrack.load(TRACK), SurveyTrack.load(PIT)
    c = pit.columns
    assert not pit.closed and 590 < pit.length_m < 610
    joined = c["right_join"] > 0
    assert joined[0] and joined[-1] and len(sp.open_runs(joined)) == 2
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert c["width_m"][1:-1].min() > 0
    assert c["width_m"][~joined].min() > 3.5
    s = c["join_track_s_m"][joined]

    def at(name):
        return np.interp(s, track.s, track.columns[name], period=track.length_m)

    dx = c["right_x_m"][joined] - at("left_x_m")
    dy = c["right_y_m"][joined] - at("left_y_m")
    dz = (
        pit.z[joined]
        - c["right_m"][joined] * np.tan(pit.bank[joined])
        - at("z_m")
        - at("left_m") * np.tan(at("bank_rad"))
    )
    assert np.max(np.hypot(dx, dy)) < 0.002
    assert np.max(abs(dz)) < 0.01
    circuit = load_circuit("autopolis")
    assert circuit is not None
    edge = jpc_to_latlon(c["right_x_m"], c["right_y_m"], PLANE)
    ts, offset, _ = to_circuit(circuit, *edge, np.pi / 2 - pit.heading)
    gap = offset - np.interp(ts, track.s, track.columns["left_m"], period=track.length_m)
    assert gap.min() > -0.002 and gap[~joined].min() > 0
    assert np.max(abs(c["grade"])) < 0.03 and np.max(abs(pit.bank)) < 0.04
    assert np.isfinite(c["cross_rms_m"]).all()


def test_dogleg_and_garage_frontage_follow_photo():
    c = SurveyTrack.load(PIT).columns
    mid = (
        c["x_m"]
        + 1j * c["y_m"]
        + 0.5j * np.exp(1j * c["heading_rad"]) * (c["left_m"] - c["right_m"])
    )
    # Photo readings at the bend, the entrance to the garages, and before exit.
    for point in (-2515 + 4327j, -2492 + 4308j, -2269 + 4158j, -2218 + 4126j):
        assert min(abs(mid - point)) < 3.0
    apron = (c["track_s_m"] >= 25) & (c["track_s_m"] <= 255)
    assert apron.sum() > 200
    assert c["working_lane"][apron].all() and c["right_wall"][apron].all()
    assert c["width_m"][apron].min() > 7.0 and c["width_m"][apron].max() < 11.0
    for side in ("left", "right"):
        assert c[f"{side}_edge_weak"][c[f"{side}_bridged"] > 0].all()
    assert np.isnan(c["line_s_m"]).all() and not c["line_kind"].any()
