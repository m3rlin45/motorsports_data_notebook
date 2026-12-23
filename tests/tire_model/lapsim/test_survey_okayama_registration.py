"""The Okayama adapter's fixed frame is the original survey's iBox image."""

import numpy as np

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_okayama_registration as adapter


def test_okayama_matches_coarse_gsi_then_uses_ibox_as_destination(tmp_path, monkeypatch):
    gsi = sv.Ortho(np.zeros((5, 5, 3), dtype=np.uint8), -100, -200, 0.5)
    ibox = sv.Ortho(np.zeros((10, 10, 3), dtype=np.uint8), -100, -200, 0.25)
    table = {"s_m": np.arange(10.0), "x_m": np.arange(10.0), "y_m": np.arange(10.0)}
    matched = np.array([[-99, -201, 0.2, -0.3, 0, 5, 0.9, 0]])

    def measure(reference, target, road, pit, **kwargs):
        assert reference is gsi
        assert target is ibox
        assert road is table and pit is table
        return matched

    def gsi_mosaic(*args, plane, **kwargs):
        assert plane == adapter.so.PLANE
        return gsi

    monkeypatch.setattr(adapter, "_read_tables", lambda: (table, table))
    monkeypatch.setattr(adapter.sd, "ortho_mosaic", gsi_mosaic)
    monkeypatch.setattr(adapter, "load_ibox_mosaic", lambda *args, **kwargs: ibox)
    monkeypatch.setattr(adapter.registration, "measure_controls", measure)
    adapter._controls.cache_clear()
    try:
        controls, bounds, metadata = adapter._controls(tmp_path, True)
    finally:
        adapter._controls.cache_clear()
    np.testing.assert_allclose(controls[0, :4], [-98.8, -201.3, -0.2, 0.3])
    np.testing.assert_array_equal(controls[:, 4:], matched[:, 4:])
    assert bounds == (-100, -202.5, -97.5, -200)
    assert metadata["candidate_windows_before_exclusions"] == 12


def test_okayama_registered_crop_warps_gsi_only(tmp_path, monkeypatch):
    rgb = np.arange(4 * 5 * 3, dtype=np.uint8).reshape(4, 5, 3)
    gsi = sv.Ortho(rgb, -100, -200, 0.5)
    native = sv.Ortho(rgb.copy(), -100, -200, 0.25)
    monkeypatch.setattr(adapter.sd, "ortho_mosaic", lambda *args, **kwargs: gsi)
    monkeypatch.setattr(adapter, "load_ibox_mosaic", lambda *args, **kwargs: native)

    def displacement(*args, **kwargs):
        return lambda points: np.broadcast_to([0.5, -0.5], points.shape)

    monkeypatch.setattr(adapter, "registration_displacement", displacement)
    bounds = (-100, -201, -99, -200)
    raw, raw_bounds = adapter.load_gsi_crop(tmp_path, bounds, aligned=False, offline=True)
    aligned, aligned_bounds = adapter.load_gsi_crop(tmp_path, bounds, aligned=True, offline=True)
    ibox, ibox_bounds = adapter.load_ibox_crop(tmp_path, bounds, offline=True)
    assert raw_bounds == aligned_bounds == ibox_bounds == bounds
    np.testing.assert_array_equal(raw, rgb[:2, :2])
    np.testing.assert_array_equal(aligned, rgb[1:3, 1:3])
    np.testing.assert_array_equal(ibox, rgb[:4, :4])
