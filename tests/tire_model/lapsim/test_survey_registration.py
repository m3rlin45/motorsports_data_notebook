"""Photo registration across independently georeferenced image grids."""

import numpy as np
from scipy.ndimage import gaussian_filter, map_coordinates

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_imagery as imagery
from motorsports_data_notebook.tire_model.lapsim import survey_registration as registration


def test_measure_different_pixel_sizes_and_fractional_raster_origins():
    # Simulate a circuit whose original survey uses a 0.25 m aerial photo.
    # GSI is a blurrier 0.5 m reference with a fractional corner offset.
    rng = np.random.default_rng(24)
    source = np.clip(128 + 650 * gaussian_filter(rng.normal(size=(300, 300)), 2), 0, 255)
    source = source.astype(np.uint8)
    east0, north1 = -1240.0, -5670.0
    ref_east0, ref_north1 = -1234.875, -5678.05
    delta = np.array([0.3, -0.2])
    axis = (np.arange(100) + 0.5) * 0.5
    px = (ref_east0 + axis + delta[0] - east0) / 0.25 - 0.5
    py = (north1 - ref_north1 + axis - delta[1]) / 0.25 - 0.5
    gx, gy = np.meshgrid(px, py)
    smooth = gaussian_filter(source.astype(float), 0.36 / 0.25)
    reference = np.rint(map_coordinates(smooth, [gy, gx], order=1)).astype(np.uint8)
    gsi = sv.Ortho(np.repeat(reference[..., None], 3, axis=2), ref_east0, ref_north1, 0.5)
    native = sv.Ortho(np.repeat(source[..., None], 3, axis=2), east0, north1, 0.25)
    # Three requested controls on a table with 0.8 m station spacing.
    s = np.arange(11) * 0.8
    table = {"s_m": s, "heading_rad": np.zeros_like(s)}
    for prefix, offset in (("", 0.0), ("left_", 2.0), ("right_", -2.0)):
        table[prefix + "x_m"] = ref_east0 + 15.0 + s
        table[prefix + "y_m"] = np.full_like(s, ref_north1 - 25.0 + offset)
    controls = registration.measure_controls(gsi, native, table, station_interval_m=4.0)
    assert len(controls) == 3
    np.testing.assert_allclose(controls[:, 5], [0, 4, 8])
    np.testing.assert_allclose(controls[:, 2:4], np.tile(delta, (3, 1)), atol=0.11)

    # Align GSI to the native survey frame by swapping each match's role.
    inverted = registration.invert_controls(controls)
    np.testing.assert_allclose(inverted[:, :2], controls[:, :2] + controls[:, 2:4])
    np.testing.assert_allclose(inverted[:, 2:4], -controls[:, 2:4])
    np.testing.assert_array_equal(inverted[:, 4:], controls[:, 4:])
    fit = registration.fit_displacement(inverted)
    grid = imagery.displacement_grid(fit, (ref_east0, ref_north1 - 50, ref_east0 + 50, ref_north1))
    np.testing.assert_allclose(grid(inverted[:, :2]), np.tile(-delta, (3, 1)), atol=0.11)


def test_displacement_grid_covers_fractional_bounds():
    # The final partial grid cell should interpolate right up to the east
    # and south crop boundaries, rather than extrapolate a constant value.
    def linear(points):
        return points * 0.001

    bounds = (10.0, -0.1, 14.1, 4.0)
    grid = imagery.displacement_grid(linear, bounds, cell_m=2.0)
    query = np.array([[14.1, -0.1], [10.0, 4.0], [12.4, 1.2]])
    np.testing.assert_allclose(grid(query), linear(query))
