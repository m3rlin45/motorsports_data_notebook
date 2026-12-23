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
    # Both T1 markings flare out to about 14.4 m at the apex.
    t1 = (track.s > 250) & (track.s < 295)
    assert np.all((c["width_m"] > 8.8) & (c["width_m"] < np.where(t1, 15, 13)))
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


def test_photo_edges_follow_revised_corner_markings():
    c = SurveyTrack.load(TABLE).columns
    picks = {
        "left": (
            -4601.6 - 206246.7j,  # T1 outer stripe
            -4662.2 - 206370.7j,  # T2 exit
            -4828.3 - 206553.9j,  # T4 exit
            -4748.6 - 206527.8j,  # T5 inside
            -5357.9 - 206393.9j,  # final entry
            -5440.6 - 206172.5j,  # final exit
            -5352.0 - 206152.5j,
        ),
        "right": (
            -4611.2 - 206257.4j,  # T1 inside
            -4827.9 - 206563.6j,  # T4 exit
            -4732.2 - 206499.0j,  # T6 inside
            -5435.9 - 206180.9j,  # final exit verge
        ),
    }
    for side, points in picks.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        for point in points:
            assert np.min(np.abs(edge - point)) < 0.7

    # The old outer edge kink was around the join into the grid fit.
    left = c["left_x_m"] + 1j * c["left_y_m"]
    delta = np.roll(left, -1) - left
    kappa = np.angle(delta / np.roll(delta, 1)) / np.abs(delta)
    assert np.max(np.abs(kappa[3090:3125])) < 0.015


def test_missed_and_truncated_kerbs_follow_visible_blocks():
    c = SurveyTrack.load(TABLE).columns
    # Small tolerance on ends for the station shift after smoothing the edges.
    expected = {
        "left": ((415, 478), (866, 892), (2611, 2674)),
        "right": ((266, 290), (769, 847), (906, 935), (2693, 2872), (2889, 2934)),
    }
    for side, spans in expected.items():
        runs = sv.runs(np.isfinite(c[f"{side}_kerb_m"]))
        for start, stop in spans:
            assert any(abs(a - start) <= 2 and abs(b - stop) <= 2 for a, b in runs)
    # Preserve the gap at the motorcycle diversion and after its island.
    assert np.isnan(c["right_kerb_m"][2875:2888]).all()
    assert np.isnan(c["right_kerb_m"][2937:2980]).all()

    # The T2 exit has a stepped, double-width band. Check the outer
    # footprints in Plane X independently of the interpolation stations.
    for side, points in {
        "left": (-4652.4 - 206373.6j, -4662.4 - 206372.8j, -4750.9 - 206527.8j),
        "right": (-4612 - 206258.2j, -4827.8 - 206565.9j, -4729.1 - 206496j),
    }.items():
        normal = (1j if side == "left" else -1j) * np.exp(1j * c["heading_rad"])
        kerb = c["x_m"] + 1j * c["y_m"] + normal * c[f"{side}_kerb_m"]
        for point in points:
            assert np.nanmin(np.abs(kerb - point)) < 0.8


def test_miyagi_photo_resolves_narrower_kerb_bands():
    c = SurveyTrack.load(TABLE).columns
    # Median widths in rectangular-plane sections from the 20 cm image
    # series. The older GSI-only widths included the blur and adjacent
    # verge around several of these painted bands.
    for side, lo, hi, width in (
        ("right", 775, 820, 1.89),
        ("right", 822, 846, 1.11),
        ("left", 2615, 2670, 0.90),
        ("right", 2700, 2755, 0.43),
        ("right", 2760, 2870, 0.65),
        ("right", 2890, 2930, 0.61),
    ):
        use = (c["s_m"] >= lo) & (c["s_m"] < hi)
        observed = c[f"{side}_kerb_m"][use] - c[f"{side}_m"][use]
        assert np.isfinite(observed).all()
        assert abs(np.median(observed) - width) < 0.15

    assert "Miyagi Prefecture" in TABLE.read_text(encoding="utf-8").splitlines()[0]
