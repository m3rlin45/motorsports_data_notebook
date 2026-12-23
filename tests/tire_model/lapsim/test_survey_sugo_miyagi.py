"""Relative image alignment on a fixed, north-up survey grid."""

import io
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image
from scipy.ndimage import gaussian_filter, map_coordinates

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_sugo_miyagi as sm
from motorsports_data_notebook.tire_model.lapsim import survey_sugo_registration as sr


def test_miyagi_world_file_has_pixel_centres(tmp_path: Path, monkeypatch):
    archive = tmp_path / "10QD8841.zip"
    photo = np.arange(18, dtype=np.uint8).reshape(2, 3, 3)
    stream = io.BytesIO()
    Image.fromarray(photo).save(stream, format="TIFF")
    with zipfile.ZipFile(archive, "w") as zf:
        zf.writestr("10qd8841.tif", stream.getvalue())
        zf.writestr("10qd8841.tfw", "0.2\n0\n0\n-0.2\n-5999.9\n-205500.1\n")
    monkeypatch.setattr(sm, "MIYAGI_SHAPE", (2, 3))
    sheet = sm._read_sheet(archive, "10QD8841")
    assert sheet.east0 == -6000
    assert sheet.north1 == -205500
    np.testing.assert_array_equal(sheet.rgb, photo)


def test_inverse_crop_applies_displacement_to_source():
    # Negative northing means row order matters, as does the half-pixel in
    # the world transform. A registration samples east and south here.
    photo = sv.Ortho(np.arange(4 * 5 * 3, dtype=np.uint8).reshape(4, 5, 3), -6000, -205500, 0.2)
    bounds = (-6000.0, -205500.4, -5999.6, -205500.0)
    raw, extent = sm._crop(photo, bounds, 0.2)
    np.testing.assert_array_equal(raw, photo.rgb[:2, :2])

    def inverse(points):
        return np.broadcast_to([0.2, -0.2], points.shape)

    aligned, aligned_extent = sm._crop(photo, bounds, 0.2, inverse)
    np.testing.assert_array_equal(aligned, photo.rgb[1:3, 1:3])
    assert aligned_extent == extent == bounds


def test_recovers_photo_offset_without_using_the_road_as_target():
    # Create a textured native photo and a blurred GSI reference with a
    # known displacement (+0.4, -0.2) m. Deliberately give neither image a
    # road shape. Stations only nominate patch locations.
    rng = np.random.default_rng(1234)
    target = np.clip(128 + 500 * gaussian_filter(rng.normal(size=(250, 250)), 2), 0, 255)
    target = target.astype(np.uint8)
    smooth = gaussian_filter(target.astype(float), 1.8)
    axis = (np.arange(100) + 0.5) * 2.5 - 0.5
    py, px = np.meshgrid(axis + 1, axis + 2, indexing="ij")
    reference = np.rint(map_coordinates(smooth, [py, px], order=1)).astype(np.uint8)
    gsi = sv.Ortho(np.repeat(reference[..., None], 3, axis=2), -5500, -206000, 0.5)
    miyagi = sv.Ortho(np.repeat(target[..., None], 3, axis=2), -5500, -206000, 0.2)
    s = np.arange(11) + 100.0
    road = {"s_m": s, "heading_rad": np.zeros_like(s)}
    for prefix in ("", "left_", "right_"):
        road[prefix + "x_m"] = -5487.0 + s - 100
        road[prefix + "y_m"] = np.full_like(s, -206020.0)
    pit = {name: values[:0] for name, values in road.items()}
    controls = sr.measure_controls(gsi, miyagi, road, pit)
    assert len(controls) == 3
    np.testing.assert_allclose(controls[:, 2:4], np.tile([0.4, -0.2], (3, 1)), atol=0.11)
    points = np.array([[-5485.0, -206020.0], [-6000.0, -206000.0]])
    displacement = sr.predict_displacement(points, controls)
    np.testing.assert_allclose(displacement, np.tile([0.4, -0.2], (2, 1)), atol=0.11)


def test_holdout_excludes_nearby_controls_and_their_mean():
    # Two close observations must both be excluded when testing either.
    # The remote opposite shift is the only allowed training observation.
    controls = np.array(
        [[0, 0, 0.5, 0, 0, 0, 1, 0], [10, 0, 0.5, 0, 1, 5, 1, 0], [40, 0, -0.5, 0, 0, 40, 1, 0]]
    )
    report = sr.assess_controls(controls)
    np.testing.assert_allclose(
        report["predictions"],
        [[-0.5, 0, -0.5, 0, -0.5, 0], [-0.5, 0, -0.5, 0, -0.5, 0], [0.5, 0, 0.5, 0, 0.5, 0]],
    )


def test_matern_refits_even_the_prior_without_the_withheld_matches():
    # The 20 m boundary and the nearby pit lane are both withheld. Keep
    # several differently displaced training controls to exercise the solve.
    controls = np.array(
        [
            [0, 0, 0.5, 0.2, 0, 350, 1, 0],
            [10, 0, 0.6, 0.1, 1, 100, 1, 0],
            [20, 0, 0.7, 0.0, 0, 360, 1, 0],
            [50, 0, -0.2, 0.1, 0, 500, 1, 0],
            [70, 0, 0.0, -0.1, 0, 520, 1, 0],
            [100, 0, 0.1, -0.3, 0, 550, 1, 0],
        ]
    )
    expected = sr.predict_displacement(controls[:1, :2], controls[3:])[0]
    report = sr.assess_controls(controls)
    predicted = np.asarray(report["predictions"])
    np.testing.assert_allclose(predicted[0, 4:], expected)

    regions = report["regions"]
    assert regions["T1"]["matches"] == 1
    assert regions["T2"]["matches"] == 2
    assert regions["Pit"]["matches"] == 1
    error = controls[0, 2:4] - expected
    np.testing.assert_allclose(
        regions["T1"]["matern"]["distance"]["median_m"], np.linalg.norm(error)
    )
    np.testing.assert_allclose(regions["T1"]["matern"]["lateral"]["median_m"], abs(error[1]))

    controls[:3, 2:4] += 10
    changed = np.asarray(sr.assess_controls(controls)["predictions"])
    np.testing.assert_allclose(changed[0], predicted[0])


def test_fitted_matern_predicts_grid_strips_consistently():
    controls = np.array([[0, 0, 0.5, 0.2], [45, 10, -0.3, 0.1], [85, -5, 0.1, -0.4]])
    query = np.array([[0, 0], [50, 5], [70, -5], [5000, 5000]])
    fit = sr.fit_displacement(controls)
    expected = sr.predict_displacement(query, controls)
    np.testing.assert_allclose(np.vstack([fit(query[:2]), fit(query[2:])]), expected)
    np.testing.assert_allclose(expected[-1], controls[:, 2:4].mean(axis=0))
    assert np.linalg.norm(expected[0] - expected[1]) > 0.1
