"""Offline checks for the full Suzuka figure eight and its inferred decks."""

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_line
from motorsports_data_notebook.tire_model.lapsim import survey_suzuka as sz
from motorsports_data_notebook.tire_model.lapsim.survey_path import SurveyTrack

TABLE = Path(__file__).resolve().parents[3] / "data/lapsim/survey/suzuka_full.csv"


def test_ordered_projection_stays_on_the_same_branch():
    # A figure eight whose first and second visits to the intersection
    # have exactly the same position. Move the gate away from the join.
    t = np.linspace(-np.pi / 2, 1.5 * np.pi, 800, endpoint=False)
    z = 100 * np.sin(t) + 50j * np.sin(2 * t)
    tangent = np.roll(z, -1) - np.roll(z, 1)
    left = z + 4j * tangent / abs(tangent)
    s, d = sv.project_closed(z.real, z.imag, left.real, left.imag, ordered=True)
    assert np.all(np.diff(s[1:-1]) > 0)
    assert np.max(abs(d - 4)) < 0.001
    assert s[600] - s[200] > 300


def test_missing_dem5a_tile_stops_offline_build(tmp_path):
    ground = sz.GsiSurface(tmp_path, fetch=False)
    with pytest.raises(FileNotFoundError, match="DEM5A"):
        ground.sample(np.array([48600.0]), np.array([-128000.0]))


def test_upper_and_lower_roads_are_distinct_at_the_same_plan_position():
    track = SurveyTrack.load(TABLE)
    c = track.columns
    assert track.closed and abs(track.length_m - 5807) < 10
    assert abs(track.heading[-1] - track.heading[0]) < 0.001
    p = track.x + 1j * track.y
    # Intersect the two branches by their local chords. The road
    # separation at this point is distinct from structural clearance.
    segments = np.diff(p)
    ii, jj = np.unravel_index(np.argmin(abs(p[2500:2600, None] - p[4850:5000])), (100, 150))
    i, j = int(ii) + 2500, int(jj) + 4850
    matrix = np.array(
        [[segments[i].real, -segments[j].real], [segments[i].imag, -segments[j].imag]]
    )
    delta = p[j] - p[i]
    t, u = np.linalg.solve(matrix, [delta.real, delta.imag])
    assert max(abs(t), abs(u)) < 1
    lower = track.z[i] + t * (track.z[i + 1] - track.z[i])
    upper = track.z[j] + u * (track.z[j + 1] - track.z[j])
    assert 6 < upper - lower < 7
    assert not c["raised"][i] and c["raised"][j]
    for side in ("left", "right"):
        assert c[f"{side}_bridged"][i] and not c[f"{side}_bridged"][j]
        assert np.all(c[f"{side}_edge_weak"][c[f"{side}_bridged"] == 1])


def test_four_decks_and_smooth_approaches():
    c = SurveyTrack.load(TABLE).columns
    raised = c["raised"].astype(bool)
    spans = sv.runs(raised)
    assert len(spans) == 4
    for (a, b), centre in zip(spans, [354, 2010, 4928, 5350], strict=True):
        assert a < centre < b and 20 < b - a < 85
        assert np.max(abs(c["grade"][a - 5 : b + 5])) < 0.04
    assert np.array_equal(np.isnan(c["cross_rms_m"]), raised)
    assert 40 < np.ptp(c["z_m"]) < 41
    assert np.max(abs(c["bank_rad"])) < 0.09
    assert np.max(abs(c["grade"])) < 0.09
    assert np.max(abs(c["kappa_v_1_per_m"])) < 0.002


def test_edges_through_painted_shoulders_and_bypasses():
    c = SurveyTrack.load(TABLE).columns
    # Regression landmarks reviewed on the processed GSI aerial image
    # (plane VI). The service road and the alternate chicane stay out.
    points = {
        "left": [49688.5 - 128509j, 48040 - 127903j, 48962 - 127924.5j, 49221.5 - 127946j],
        "right": [
            48493.5 - 127877j,
            48340.5 - 127945j,
            47813.5 - 127816.5j,
            48452 - 128096.5j,
            48717.5 - 128077.5j,
            48919 - 127906j,
        ],
    }
    assert np.all((c["width_m"] > 8) & (c["width_m"] < 14.5))
    for side, controls in points.items():
        edge = c[f"{side}_x_m"] + 1j * c[f"{side}_y_m"]
        for point in controls:
            assert np.min(abs(point - edge)) < 0.85
        seg = np.roll(edge, -1) - edge
        prev = np.roll(seg, 1)
        k = np.angle(seg / prev) / (0.5 * (abs(seg) + abs(prev)))
        change = k - np.roll(k, 1)
        assert np.max(abs(change)) < 0.03
        assert np.sqrt(np.mean(change**2)) < 0.002
        for a, b in [(50, 520), (965, 1030), (2530, 2695), (4550, 4860)]:
            line = edge[a:b] - edge[a]
            assert np.max(abs((line / line[-1]).imag)) * abs(line[-1]) < 0.01


def test_local_contrast_prefers_marking_over_bright_barrier():
    # A pale narrow edge, more asphalt on the far side, then a wall.
    rgb = np.full((100, 100, 3), 115.0)
    rgb[30:32] = rgb[68:70] = 158
    rgb[:21] = rgb[79:] = 245
    photo = sv.Ortho(rgb, 0, 12.5, 0.25)
    x = np.arange(2.0, 22.0)
    zero = np.zeros_like(x)
    line = survey_line.SmoothLine(x, zero, x - x[0], 1.0, zero, zero, False, zero)
    left, wl, right, wr = sz._observe(photo, line, np.full_like(x, 9.4), 0.08)
    assert np.all(wl > 0.5) and np.all(wr > 0.5)
    np.testing.assert_allclose(left, 4.5, atol=0.35)
    np.testing.assert_allclose(right, 4.5, atol=0.35)
