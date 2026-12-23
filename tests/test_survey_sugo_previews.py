"""The inspection viewer must draw every raster and survey path in one world frame."""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path

import numpy as np
import pytest

_SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "survey_sugo_previews.py"
_spec = importlib.util.spec_from_file_location("survey_sugo_previews", _SCRIPT)
assert _spec is not None and _spec.loader is not None
previews = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = previews
_spec.loader.exec_module(previews)


def test_photo_and_geometry_share_world_coordinates():
    # An origin chosen in plane X, with independently sampled GSI and Miyagi rasters.
    view = previews.View((-4800.0, -206500.0, -4700.0, -206400.0))
    photo_bounds = (-4798.0, -206497.0, -4702.0, -206402.0)
    assert view.rect(photo_bounds) == pytest.approx([10, 10, 480, 475])
    west, south, east, north = photo_bounds
    points = view.pixels(np.array([west + 1j * north, east + 1j * south]))
    np.testing.assert_allclose(points, [[10, 10], [490, 485]])


def test_raster_crop_preserves_native_pixel_edges():
    rgb = np.arange(20 * 20 * 3).reshape((20, 20, 3))
    raster = previews.Raster(rgb, (-4800, -206500, -4790, -206490))
    crop = raster.crop((-4799.9, -206498.9, -4796.9, -206495.9))
    np.testing.assert_array_equal(crop.rgb, rgb[11:18, :7])
    np.testing.assert_allclose(crop.bounds, [-4800, -206499, -4796.5, -206495.5])
    with pytest.raises(ValueError, match="does not cover"):
        raster.crop((-4800.1, -206499, -4795, -206495))


def test_kerbs_follow_surveyed_edge_and_break_at_gaps():
    x = np.arange(6.0)
    columns = dict(
        x_m=x,
        y_m=np.zeros(6),
        heading_rad=np.zeros(6),
        left_x_m=x,
        right_x_m=x,
        left_y_m=np.ones(6),
        right_y_m=-np.ones(6),
        left_kerb_m=np.array([2, 2, np.nan, 3, 3, 3]),
        right_kerb_m=np.full(6, np.nan),
    )
    first, second = previews.kerb_outlines(columns)
    np.testing.assert_allclose(first, [1j, 1 + 1j, 1 + 2j, 2j])
    np.testing.assert_allclose(second, [3 + 1j, 4 + 1j, 5 + 1j, 5 + 3j, 4 + 3j, 3 + 3j])
    selected = np.isin(x, [1, 3, 4])
    [outline] = previews.kerb_outlines(columns, selected)
    np.testing.assert_allclose(outline, [3 + 1j, 4 + 1j, 4 + 3j, 3 + 3j])
