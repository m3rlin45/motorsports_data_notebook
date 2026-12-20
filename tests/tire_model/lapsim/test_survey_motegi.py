"""Checks for Motegi's full road course. No live GSI tiles needed."""

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_motegi as sm
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/motegi_full.csv"


def test_plane_ix_closed_loop_and_inferred_limits():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed and abs(track.length_m - 4801) < 12
    assert abs(track.h - 1) < 0.001
    east, north = sv.latlon_to_jpc(c["lat"], c["lon"], sm.PLANE)
    np.testing.assert_allclose(east, track.x, atol=0.002, rtol=0)
    np.testing.assert_allclose(north, track.y, atol=0.002, rtol=0)
    samples = track.path([0, track.length_m], 2.0)
    for v in (samples.x, samples.y, samples.z):
        np.testing.assert_allclose(v[0], v[1], atol=1e-6, rtol=0)
    widening = (c["s_m"] >= 4290) & (c["s_m"] <= 4322)
    assert c["width_m"].min() > 10.5
    assert c["width_m"][~widening].max() < 15
    assert 15.5 < c["width_m"][widening].max() < 16.2
    for side in ("left", "right"):
        assert np.all(c[f"{side}_limit_assumed"] == 1)
        assert np.isnan(c[f"{side}_line_m"]).all()
        assert np.isfinite(c[f"{side}_kerb_m"]).any()
        assert c[f"{side}_edge_weak"][c[f"{side}_bridged"] == 1].all()


def test_photo_landmarks_and_straights():
    # Approximate GSI photo controls in plane IX. At T3 the runoff has
    # two additional stripes further out. The eastern apron lies outside
    # the downhill straight, and the final left-right bypasses the pits.
    controls = {
        "left": [(35539.7, 59032.1), (35421.0, 58882.5)],
        "right": [(35541, 59019.4), (35582.2, 59047), (36162, 59209), (35422, 58896.7)],
    }
    c = SurveyTrack.load(TABLE).columns
    for side, points in controls.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        seg = np.roll(edge, -1) - edge
        for x, y in points:
            delta = complex(x, y) - edge
            frac = np.clip((delta / seg).real, 0, 1)
            assert np.min(abs(delta - frac * seg)) < 1
        k = np.angle(seg / np.roll(seg, 1))
        assert np.max(abs(k - np.roll(k, 1))) < 0.03
        for a, b in (
            (440, 880),
            (1190, 1580),
            (1740, 1835),
            (2840, 3100),
            (3320, 3950),
            (4100, 4195),
            (4490, 4750),
        ):
            v = edge[a:b] - edge[a]
            normal = (v * np.exp(-1j * np.angle(v[-1]))).imag
            assert np.max(abs(normal)) < 0.02


def test_both_underpasses_continue_beneath_oval():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert 29 < np.ptp(track.z) < 32
    assert np.max(abs(c["grade"])) < 0.055
    assert np.max(abs(c["kappa_v_1_per_m"])) < 0.001
    assert np.max(abs(c["bank_rad"])) < 0.07
    assert np.max(abs(c["twist_rad_per_m"])) < 0.002
    mask = c["height_interpolated"].astype(bool)
    assert len(sv.runs(mask)) == 2
    for a, b in ((1750, 1825), (4120, 4175)):
        assert mask[a:b].all()
        for side in ("left", "right"):
            assert c[f"{side}_bridged"][a:b].all()
    assert np.all(c["grade"][4120:4175] < -0.015)
    # The raw DEM grid contains the spurious step under the second bridge.
    assert np.max(c["z_section_m"][4120:4175] - track.z[4120:4175]) > 0.5


def test_left_edge_follows_pit_approach_paint():
    c = SurveyTrack.load(TABLE).columns
    s = c["s_m"]
    span = (s >= 4272) & (s <= 4328)
    edge = (c["left_x_m"] + 1j * c["left_y_m"])[span]
    segments = np.diff(edge)
    # GSI controls on the track side of the left stripe in plane IX.
    for point in (35528.0 + 58895.9j, 35516.0 + 58899.3j, 35507.0 + 58901.8j):
        delta = point - edge[:-1]
        frac = np.clip((delta / segments).real, 0, 1)
        assert np.min(abs(delta - frac * segments)) < 0.15
    chord = edge[-1] - edge[0]
    assert np.max(abs(((edge - edge[0]) / (chord / abs(chord))).imag)) < 0.01
    assert c["left_edge_weak"][span].all()
    assert not c["left_bridged"][span].any()


@pytest.mark.parametrize("has_stripe", [True, False])
def test_local_left_stripe_fit_requires_photo_evidence(has_stripe):
    s = np.arange(4250.0, 4351.0)
    zeros = np.zeros_like(s)
    c = {
        "s_m": s,
        "x_m": s - s[0],
        "y_m": zeros.copy(),
        "heading_rad": zeros.copy(),
        "left_m": zeros + 6,
        "left_x_m": s - s[0],
        "left_y_m": zeros + 6,
        "right_m": zeros + 7,
        "width_m": zeros + 13,
        "width_lines_m": zeros + 13,
        "centre_m": zeros - 0.5,
        "left_limit_m": zeros + 6 + sv.PAINT_DEFAULT_M,
        "left_paint_m": zeros + sv.PAINT_DEFAULT_M,
    }
    before = {key: values.copy() for key, values in c.items()}
    survey = sv.Survey(c, 4794.0, None, {"line": {}})  # type: ignore[arg-type]
    rgb = np.full((24, 206, 3), 160, dtype=np.uint8)
    if not has_stripe:
        with pytest.raises(ValueError, match="Cannot locate the left boundary stripe"):
            sm._pit_approach_left(sv.Ortho(rgb, -1, 12, 0.5), survey)
        for key in before:
            np.testing.assert_array_equal(c[key], before[key])
        return

    rgb[7] = 200  # The inboard half-contrast crossing lies at northing 8.0 m.
    corrected = sm._pit_approach_left(sv.Ortho(rgb, -1, 12, 0.5), survey)
    np.testing.assert_array_equal(s[corrected], np.arange(4257.0, 4344.0))
    outside = (s <= 4256) | (s >= 4344)
    for key in before:
        np.testing.assert_array_equal(c[key][outside], before[key][outside])
    span = (s >= 4272) & (s <= 4328)
    np.testing.assert_allclose(c["left_m"][span], 8.0)
    np.testing.assert_allclose(c["left_y_m"], c["left_m"])
    np.testing.assert_allclose(c["width_m"], c["left_m"] + c["right_m"])
    np.testing.assert_allclose(c["width_lines_m"], c["width_m"])
    np.testing.assert_allclose(c["centre_m"], (c["left_m"] - c["right_m"]) / 2)
    np.testing.assert_allclose(c["left_limit_m"], c["left_m"] + sv.PAINT_DEFAULT_M)
    for key in ("s_m", "x_m", "y_m", "heading_rad", "left_x_m", "right_m"):
        np.testing.assert_array_equal(c[key], before[key])


def test_underpass_fit_excludes_grid_artifacts_without_discarding_raw_samples():
    s = np.arange(1650.0, 1950.0)
    mask = (s >= 1730) & (s <= 1845)
    c = {
        "s_m": s,
        "z_section_m": np.where(mask, 151.0, 147.0),
        "cross_slope": np.where(mask, 0.15, 0.03),
    }
    sm._road_profiles(c)
    np.testing.assert_allclose(c["z_m"], 147.0, atol=0.002, rtol=0)
    np.testing.assert_allclose(np.tan(c["bank_rad"]), 0.03, atol=0.0001)
    assert np.all(c["z_section_m"][mask] == 151.0)
