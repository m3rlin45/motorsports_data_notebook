"""The inspection viewer must draw every raster and survey path in one world frame."""

from __future__ import annotations

import importlib.util
import sys
from pathlib import Path

import numpy as np
import pytest

_SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "survey_previews.py"
_spec = importlib.util.spec_from_file_location("survey_previews", _SCRIPT)
assert _spec is not None and _spec.loader is not None
previews = importlib.util.module_from_spec(_spec)
sys.modules[_spec.name] = previews
_spec.loader.exec_module(previews)


def test_photo_and_geometry_share_world_coordinates():
    # An origin chosen in plane X, with independently sampled GSI and Miyagi rasters.
    view = previews.View((-4800.0, -206500.0, -4700.0, -206400.0), 0.2)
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


def test_multi_raster_payload_for_non_sugo_survey():
    from motorsports_data_notebook.tire_model.lapsim import survey as sv
    from motorsports_data_notebook.tire_model.lapsim import survey_map as smap

    circuit = smap.SODEGAURA
    road = sv.read_table(smap.default_table_path(circuit))
    bounds = previews.limits(np.concatenate(previews.edges(road)), pad=35)
    west, south, east, north = bounds
    width, height = int(east - west), int(north - south)
    layers = {
        "native": previews.PhotoLayer(
            previews.Raster(np.zeros((height * 2, width * 2, 3), np.uint8), bounds),
            "Native",
            "Native credit",
        ),
        "other": previews.PhotoLayer(
            previews.Raster(np.zeros((height, width, 3), np.uint8), bounds),
            "Other",
            "Other credit",
        ),
    }
    payload = previews.aerial_payload(circuit, road, None, layers, bounds)
    assert payload["title"] == circuit.title
    assert payload["attribution"] == circuit.attribution
    assert payload["cell"] == pytest.approx(0.5)
    assert payload["pit"] == []
    assert payload["regions"]
    assert "T1" not in payload["regions"]
    assert list(payload["photos"]) == ["native", "other"]
    assert payload["photos"]["native"]["cell"] == pytest.approx(0.5)
    assert payload["photos"]["other"]["cell"] == pytest.approx(1)
    assert payload["photos"]["native"]["rect"] == payload["photos"]["other"]["rect"]
    assert payload["photos"]["other"]["credit"] == "Other credit"
    assert (
        payload["road"][0][0] == previews.View(bounds, 0.5).pixels(previews.edges(road)[0][:1])[0]
    )


def test_gsi_photo_loader_uses_selected_survey_plane(monkeypatch, tmp_path):
    from motorsports_data_notebook.tire_model.lapsim import survey as sv
    from motorsports_data_notebook.tire_model.lapsim import survey_map as smap
    from motorsports_data_notebook.tire_model.lapsim import survey_sodegaura

    bounds = (1000.0, 2000.0, 1020.0, 2010.0)
    calls = []

    def mosaic(cache, east, north, *, fetch, margin_m, plane):
        calls.append((cache, east.tolist(), north.tolist(), fetch, margin_m, plane))
        return sv.Ortho(np.zeros((20, 40, 3), np.uint8), 1000.0, 2010.0, 0.5)

    monkeypatch.setattr(survey_sodegaura, "ortho_mosaic", mosaic)
    layers = previews.load_photos("autopolis", tmp_path, bounds, offline=True)
    assert calls == [(tmp_path, [1000, 1020], [2000, 2010], False, 0, smap.AUTOPOLIS.plane)]
    assert list(layers) == ["gsi"]
    assert layers["gsi"].raster.bounds == bounds
    assert layers["gsi"].raster.cell == 0.5


def test_fuji_photo_origin_respects_survey_move(monkeypatch, tmp_path):
    import json
    from motorsports_data_notebook.tire_model.lapsim import survey as sv
    from motorsports_data_notebook.tire_model.lapsim import survey_map as smap

    table = smap.default_table_path(smap.FUJI)
    move = sv.photo_move(table.read_text().splitlines())
    assert move is not None
    folder = tmp_path / "Ortho" / "example"
    folder.mkdir(parents=True)
    (folder / "example.tif").touch()
    (tmp_path / "mosaic.json").write_text(json.dumps({"key": {"codes": ["example"]}}))

    rgb = np.zeros((100, 100, 3), np.uint8)

    def mosaic(cache, codes, *, fetch):
        assert cache == tmp_path and codes == ["example"] and not fetch
        return sv.Ortho(rgb, 1000, 2020, 0.2)

    monkeypatch.setattr(sv, "ortho_mosaic", mosaic)
    east, north = move
    bounds = (1002 + east, 2002 + north, 1018 + east, 2018 + north)
    layers = previews.load_photos("fuji_gp", tmp_path, bounds, offline=True)
    raster = layers["ortho"].raster
    assert raster.bounds == pytest.approx(bounds)
    assert raster.cell == pytest.approx(0.2)
    assert raster.rgb.shape == (80, 80, 3)

    # Video requests a wider crop than the native sheets supply. Retain
    # the actual shifted bounds and original resolution without padding.
    wide = (995.0, 1995.0, 1025.0, 2025.0)
    raster = previews.load_photos("fuji_gp", tmp_path, wide, offline=True)["ortho"].raster
    assert raster.bounds == pytest.approx((1000 + east, 2000 + north, 1020 + east, 2020 + north))
    assert raster.cell == pytest.approx(0.2)
    np.testing.assert_array_equal(raster.rgb, rgb)


def test_explicit_default_photo_loads_only_its_source(monkeypatch, tmp_path):
    from motorsports_data_notebook.tire_model.lapsim import survey_okayama_registration

    bounds = (1000.0, 2000.0, 1020.0, 2010.0)
    calls = []

    def load_ibox(cache, extent, *, offline):
        calls.append((cache, extent, offline))
        return np.zeros((40, 80, 3), np.uint8), extent

    def load_gsi(*args, **kwargs):
        pytest.fail("Loading only the iBox photo should not load GSI imagery")

    monkeypatch.setattr(survey_okayama_registration, "load_ibox_crop", load_ibox)
    monkeypatch.setattr(survey_okayama_registration, "load_gsi_crop", load_gsi)
    layers = previews.load_photos("okayama_gp", tmp_path, bounds, offline=True, source="default")
    assert list(layers) == ["ibox"]
    assert layers["ibox"].raster.cell == 0.25
    assert calls == [(tmp_path, bounds, True)]
    with pytest.raises(ValueError, match="Unknown layer"):
        previews.load_photos("okayama_gp", tmp_path, bounds, offline=True, source="missing")
