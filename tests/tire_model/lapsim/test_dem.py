from __future__ import annotations

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import dem as demmod
from motorsports_data_notebook.tire_model.lapsim import geometry as geo

from ._synthetic import LAYOUT_ID


def _write_tile(cache, layer, zoom, x, y, values):
    path = cache / layer / str(zoom) / str(x) / f"{y}.txt"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("\n".join(",".join(v for v in row) for row in values))


def _plane_tile(x0, y0):
    rows = [[f"{100 + c + 2 * r:.2f}" for c in range(256)] for r in range(256)]
    rows[y0][x0] = "e"
    return rows


class TestTiles:
    def test_tile_coordinates(self):
        x, y = demmod.tile_coordinates(np.array([0.0, 35.37218]), np.array([0.0, 138.92709]), 15)
        assert x[0] == pytest.approx(16384.0) and y[0] == pytest.approx(16384.0)
        assert int(x[1]) == 29029 and int(y[1]) == 12937

    def test_parse_tile(self):
        arr = demmod.parse_tile("1.5,e,3\n4,5,6\n")
        assert arr.shape == (256, 256)
        assert arr[0, 0] == 1.5 and np.isnan(arr[0, 1]) and arr[1, 2] == 6.0
        assert np.isnan(arr[5, 5])

    def test_bilinear_inside_a_cached_tile(self, tmp_path):
        _write_tile(tmp_path, "dem5a", 15, 29028, 12928, _plane_tile(200, 200))
        dem = demmod.GsiDem(tmp_path, fetch=False)
        n = 2.0**15

        def _at(px, py):
            x, y = (29028 + (px + 0.5) / 256) / n, (12928 + (py + 0.5) / 256) / n
            lon = x * 360.0 - 180.0
            lat = np.degrees(np.arctan(np.sinh(np.pi * (1 - 2 * y))))
            return lat, lon

        lat, lon = zip(_at(10, 20), _at(10.25, 20.5), _at(200, 200))
        height, layer = dem.elevation(np.array(lat), np.array(lon))
        assert height[0] == pytest.approx(100 + 10 + 40)
        assert height[1] == pytest.approx(100 + 10.25 + 41.0)
        assert layer[0] == "dem5a"
        assert np.isnan(height[2]) and layer[2] == ""

    def test_falls_back_to_the_next_layer(self, tmp_path):
        _write_tile(tmp_path, "dem5a", 15, 29028, 12928, _plane_tile(10, 20))
        coarse = [["7.00"] * 256 for _ in range(256)]
        _write_tile(tmp_path, "dem", 14, 14514, 6464, coarse)
        dem = demmod.GsiDem(tmp_path, fetch=False)
        n = 2.0**15
        x, y = (29028 + 10.5 / 256) / n, (12928 + 20.5 / 256) / n
        lat = np.degrees(np.arctan(np.sinh(np.pi * (1 - 2 * y))))
        height, layer = dem.elevation(np.array([lat]), np.array([x * 360.0 - 180.0]))
        assert height[0] == pytest.approx(7.0) and layer[0] == "dem"

    def test_offline_and_uncached_is_no_data(self, tmp_path):
        dem = demmod.GsiDem(tmp_path, fetch=False)
        height, layer = dem.elevation(np.array([35.0]), np.array([139.0]))
        assert np.isnan(height[0]) and layer[0] == ""
        assert not any(tmp_path.iterdir())


class TestLocalLatLon:
    def test_local_lat_lon_inverts_local_xy(self):
        gate = geo.layout_gate(LAYOUT_ID)
        x, y = np.array([0.0, 250.0, -900.0]), np.array([0.0, -400.0, 1200.0])
        lat, lon = geo.local_lat_lon(x, y, gate.lat, gate.lon)
        back = geo.local_xy(lat, lon, gate.lat, gate.lon)
        assert back[:, 0] == pytest.approx(x, abs=1e-6)
        assert back[:, 1] == pytest.approx(y, abs=1e-6)
