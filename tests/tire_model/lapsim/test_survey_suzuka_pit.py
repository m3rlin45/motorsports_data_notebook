"""Offline checks of Suzuka's pit lane, including both ties to the main circuit."""

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_pit as sp
from motorsports_data_notebook.tire_model.lapsim import survey_suzuka_pit as builder
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

SURVEY = Path(__file__).resolve().parents[3] / "data/lapsim/survey"
TRACK = SURVEY / "suzuka_full.csv"
PIT = SURVEY / "suzuka_full_pit.csv"


def test_frontage_fit_ignores_local_gaps_and_rejects_blank_image():
    x = builder.ORIGIN.real - 50
    y = builder.ORIGIN.imag + 20
    z = x + (np.arange(600) + 0.5) * 0.5 + 1j * (y - (np.arange(600)[:, None] + 0.5) * 0.5)
    local = (z - builder.ORIGIN) / builder.DIRECTION
    across = -local.imag - 0.066 * local.real
    light = np.where((across < 14.1) | (across > 31.1), 180, 85)
    light[(local.real > 120) & (local.real < 155)] = 85
    rgb = np.repeat(light[:, :, None], 3, axis=2)
    photo = sv.Ortho(rgb, x, y, 0.5)
    wall, front = builder._garage_edges(photo)
    for fit, intercept in ((wall, 14.1), (front, 31.1)):
        s = np.array([0, 290])
        np.testing.assert_allclose(np.polyval(fit, s), intercept + 0.066 * s, atol=0.15)
    rgb.fill(85)
    with pytest.raises(ValueError, match="Unresolved pit frontage"):
        builder._garage_edges(photo)


def test_pit_joins_match_main_right_edge_in_plan_and_height():
    track = SurveyTrack.load(TRACK)
    pit = SurveyTrack.load(PIT)
    c = pit.columns
    joined = c["left_join"].astype(bool)
    assert not pit.closed and 740 < pit.length_m < 743
    assert len(sp.open_runs(joined)) == 2 and joined[0] and joined[-1]
    assert np.all(c["width_m"][[0, -1]] == 0)
    assert np.all(c["width_m"][1:-1] > 0)
    assert np.min(c["width_m"][~joined]) > 3
    assert np.array_equal(joined, np.isfinite(c["join_track_s_m"]))
    s = c["join_track_s_m"][joined]
    assert np.count_nonzero(np.diff(s) < 0) == 1
    np.testing.assert_allclose(s[[0, -1]], [track.length_m - 243, 508], atol=0.005)

    def at(name):
        return np.interp(s, track.s, track.columns[name], period=track.length_m)

    dx = c["left_x_m"][joined] - at("right_x_m")
    dy = c["left_y_m"][joined] - at("right_y_m")
    assert np.max(np.hypot(dx, dy)) < 0.002
    pit_z = c["z_m"][joined] + c["left_m"][joined] * np.tan(c["bank_rad"][joined])
    course_z = at("z_m") - at("right_m") * np.tan(at("bank_rad"))
    assert np.max(abs(pit_z - course_z)) < 0.01


def test_trackside_fork_apron_and_exit_taper():
    c = SurveyTrack.load(PIT).columns
    local = (c["x_m"] + 1j * c["y_m"] - builder.ORIGIN) / builder.DIRECTION
    # The other fork leads away from the circuit and around the paddock.
    assert abs(local[50] - complex(-179, -40)) < 2
    garage = (local.real > 0) & (local.real < 290)
    assert garage.sum() >= 285
    assert np.all((c["working_lane"][garage] > 0) & (c["left_wall"][garage] > 0))
    for side, intercept in (("left", 14.2), ("right", 31.1)):
        edge = (c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"] - builder.ORIGIN) / builder.DIRECTION
        assert np.max(abs(-edge.imag[garage] - (intercept + 0.066 * edge.real[garage]))) < 0.55
        segment = np.diff(edge)
        assert np.max(abs(np.angle(segment[1:] / segment[:-1]))) < 0.08
        bridged = c[f"{side}_bridged"].astype(bool)
        assert bridged.any() and np.all(c[f"{side}_edge_weak"][bridged])
    assert np.all(np.diff(c["width_m"][local.real > 425]) < 0)
    assert np.isnan(c["lane_line_m"]).all() and np.isnan(c["line_s_m"]).all()
    assert not c["line_kind"].any()


def test_elevation_bridges_depression_around_course_station_350():
    c = SurveyTrack.load(PIT).columns
    missing = np.isnan(c["cross_rms_m"])
    assert np.all(missing[(c["track_s_m"] > 340) & (c["track_s_m"] < 370)])
    assert missing.sum() in range(38, 42)
    for name in ("z_section_m", "cross_slope"):
        assert np.all(np.isfinite(c[name]))
        np.testing.assert_allclose(
            c[name][missing],
            np.interp(c["s_m"][missing], c["s_m"][~missing], c[name][~missing]),
            atol=0.0001,
        )
    assert np.all((c["grade"] > -0.1) & (c["grade"] < -0.01))
    assert np.max(abs(c["bank_rad"])) < 0.06
