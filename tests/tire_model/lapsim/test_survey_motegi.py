"""Checks for Motegi's full road course. No live GSI tiles needed."""

from pathlib import Path

import numpy as np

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
    assert 10.5 < c["width_m"].min() < c["width_m"].max() < 15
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
