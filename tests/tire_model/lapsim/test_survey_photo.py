"""The Fuji photo moved onto the LiDAR (#572): the shift measured by
correlating the photo's brightness with the intensity, the moved photo, the
gate's items and what the committed table holds of them."""

from __future__ import annotations

import re
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv

TABLE = Path(__file__).resolve().parents[3] / "data" / "lapsim" / "survey" / "fuji_gp.csv"

#: The synthetic photo's shift (east, north, m): not whole pixels (0.2 m)
#: nor whole intensity cells (0.5 m), and different in sign and size in the
#: two directions, so a swapped axis or sign shows.
SHIFT = (-0.37, 0.13)
RADIUS, HALF = 60.0, 7.0
FINE = 0.1


def _scene(e: np.ndarray, n: np.ndarray) -> np.ndarray:
    """A ring road (asphalt, a painted line at each edge, grass beyond) with
    bright patches scattered over it all, so that every stretch holds both
    directions of a shift. Brightness 0 to 1. ``e``, ``n``: a north-up grid
    :data:`FINE` apart."""
    r = np.hypot(e, n)
    v = np.where(np.abs(r - RADIUS) < HALF, 0.25, 0.55)
    v = np.where((np.abs(r - RADIUS) >= HALF) & (np.abs(r - RADIUS) < HALF + 0.25), 0.95, v)
    rng = np.random.default_rng(7)
    e0, n1 = float(e[0, 0]), float(n[0, 0])
    for ce, cn, rad in zip(
        rng.uniform(-75, 75, 900), rng.uniform(-75, 75, 900), rng.uniform(0.3, 1.2, 900)
    ):
        j0, i0 = int((ce - rad - e0) / FINE), int((n1 - cn - rad) / FINE)
        j1, i1 = j0 + int(2 * rad / FINE) + 3, i0 + int(2 * rad / FINE) + 3
        j0, i0 = max(j0, 0), max(i0, 0)
        box = np.hypot(e[i0:i1, j0:j1] - ce, n[i0:i1, j0:j1] - cn) < rad
        v[i0:i1, j0:j1][box] = 0.85
    return np.asarray(v)


def _block(fine: np.ndarray, k: int) -> np.ndarray:
    h, w = fine.shape[0] // k, fine.shape[1] // k
    return np.asarray(fine[: h * k, : w * k].reshape(h, k, w, k).mean(axis=(1, 3)))


@pytest.fixture(scope="module")
def world() -> tuple[sv.Ortho, sv.Raster, np.ndarray, np.ndarray]:
    """The intensity of the scene in 0.5 m cells where it is, and a 0.2 m
    photo of it that puts everything :data:`SHIFT` off; the ring's middle
    line every metre."""
    e0, n1, size = -80.0, 80.0, 160.0
    c = (np.arange(int(size / FINE)) + 0.5) * FINE
    ee, nn = np.meshgrid(e0 + c, n1 - c)
    inten = sv.Raster((_block(_scene(ee, nn), 5) * 2500.0).astype(np.float32), e0, n1, 0.5)
    # the photo shows at P what is at P less the shift
    photo = _block(_scene(ee - SHIFT[0], nn - SHIFT[1]), 2)
    rgb = np.repeat((photo * 255).round().astype(np.uint8)[..., None], 3, axis=2)
    ortho = sv.Ortho(rgb, e0, n1, 0.2)
    a = np.arange(0.0, 2 * np.pi * RADIUS, 1.0) / RADIUS
    return ortho, inten, RADIUS * np.cos(-a), RADIUS * np.sin(-a)


class TestPhotoShift:
    def test_measured(self, world):
        ortho, inten, e, n = world
        got = sv.photo_shift(ortho, inten, e, n)
        assert got.east_m == pytest.approx(SHIFT[0], abs=0.02)
        assert got.north_m == pytest.approx(SHIFT[1], abs=0.02)
        for p in got.parts:
            assert p["east_m"] == pytest.approx(SHIFT[0], abs=0.05)
            assert p["north_m"] == pytest.approx(SHIFT[1], abs=0.05)
        assert len(got.windows) == int(np.ceil(2 * np.pi * RADIUS / sv.SHIFT_WINDOW_M))

    def test_corrected_and_measured_again(self, world):
        ortho, inten, e, n = world
        got = sv.photo_shift(ortho, inten, e, n)
        move = sv.applied_shift(got)
        assert move == pytest.approx((-SHIFT[0], -SHIFT[1]), abs=0.02)
        assert all(round(v / sv.SHIFT_ROUND_M) * sv.SHIFT_ROUND_M == pytest.approx(v) for v in move)
        left = sv.photo_shift(ortho.moved(*move), inten, e, n)
        assert np.hypot(left.east_m, left.north_m) < 0.03
        # the opposite move doubles it: the measurement sees the sign
        wrong = sv.photo_shift(ortho.moved(-move[0], -move[1]), inten, e, n)
        assert wrong.east_m == pytest.approx(2 * SHIFT[0], abs=0.05)
        assert wrong.north_m == pytest.approx(2 * SHIFT[1], abs=0.05)

    def test_same_bytes_twice(self, world):
        ortho, inten, e, n = world
        a, b = sv.photo_shift(ortho, inten, e, n), sv.photo_shift(ortho, inten, e, n)
        assert (a.east_m, a.north_m, a.corr) == (b.east_m, b.north_m, b.corr)
        assert a.windows == b.windows

    def test_moved_photo_samples_the_right_place(self, world):
        ortho, _, _, _ = world
        rng = np.random.default_rng(1)
        pe, pn = rng.uniform(-70, 70, 5000), rng.uniform(-70, 70, 5000)
        moved = ortho.moved(0.37, -0.13)
        # a thing the photo shows at P is at P + move on the moved photo
        assert np.array_equal(moved.sample(pe + 0.37, pn - 0.13), ortho.sample(pe, pn))
        assert moved.extent() == pytest.approx(np.add(ortho.extent(), (0.37, 0.37, -0.13, -0.13)))
        assert moved.rgb is ortho.rgb  # the pixels are not resampled
        same = ortho.moved(0.0, 0.0)
        assert (same.east0, same.north1) == (ortho.east0, ortho.north1)

    def test_quadratic_peak(self):
        xs = np.round(np.arange(-0.3, 0.301, 0.05), 6)
        xx, yy = np.meshgrid(xs, xs, indexing="ij")
        z = 1.0 - (xx - 0.123) ** 2 - 2.0 * (yy + 0.071) ** 2
        x, y, peak = sv._quadratic_peak(z, xs, xs)
        assert (x, y, peak) == pytest.approx((0.123, -0.071, 1.0), abs=1e-9)
        # at the grid's edge: not placed
        edge = 1.0 - (xx - 0.6) ** 2 - yy**2
        assert np.isnan(sv._quadratic_peak(edge, xs, xs)[0])


class TestKerbHeading:
    def _table(self, shift: tuple[float, float]) -> dict[str, np.ndarray]:
        """A ring's kerbs, each 1.0-1.4 m wide, read on a photo ``shift`` off."""
        m = 720
        hd = -np.arange(m) * 2 * np.pi / m
        c = {"heading_rad": hd, "left_m": np.full(m, 7.0), "right_m": np.full(m, 7.0)}
        rng = np.random.default_rng(2)
        for side, sign in (("left", 1.0), ("right", -1.0)):
            ne, nn = -sign * np.sin(hd), sign * np.cos(hd)
            kerb = np.full(m, np.nan)
            for a in range(0, m, 40):
                k = np.arange(a + (10 if side == "left" else 25), a + 32) % m
                width = rng.uniform(1.0, 1.4)
                kerb[k] = 7.0 + width + shift[0] * ne[k] + shift[1] * nn[k]
            c[f"{side}_kerb_m"] = kerb
        return c

    def test_slope_is_the_shift(self):
        got = sv.kerb_heading(self._table((-0.5, -0.1)))
        assert got["b_e"] == pytest.approx(-0.5, abs=3 * got["se_e"] + 0.02)
        assert got["b_n"] == pytest.approx(-0.1, abs=3 * got["se_n"] + 0.02)
        assert got["kerbs"] == 36
        none = sv.kerb_heading(self._table((0.0, 0.0)))
        assert abs(none["b_e"]) < 3 * none["se_e"] + 0.02


class TestGateItems:
    def _shift(self, e: float, n: float) -> sv.PhotoShift:
        part = {"s_from_m": 0.0, "s_to_m": 100.0, "east_m": e, "north_m": n}
        win = dict(part, corr=0.7)
        return sv.PhotoShift(e, n, 0.7, [part], [win])

    def test_photo_item(self):
        got = self._shift(-0.46, -0.06)
        ok = sv.photo_item(
            {"measured": got, "applied": (0.46, 0.06), "left": self._shift(0.01, -0.01)}
        )
        assert ok.passed is True
        bad = sv.photo_item(
            {"measured": got, "applied": (0.46, 0.06), "left": self._shift(0.09, 0.05)}
        )
        assert bad.passed is False

    def test_header_line_read_back(self):
        line = sv.PHOTO_MOVE_LINE.format(
            east=0.46,
            north=-0.06,
            got_e=-0.46,
            got_n=0.06,
            windows=77,
            window=60,
            left_e=-0.012,
            left_n=0.009,
        )
        assert sv.photo_move(["something else", line]) == (0.46, -0.06)
        assert sv.photo_move(["no move here"]) is None


class TestKerbBeyondTheEdge:
    """A kerb's outer side lies beyond the edge (#572): red that ends at or
    inside it (a red-fringed pixel of a line painted across the track) is
    no kerb."""

    def test_red_inside_the_edge_is_no_kerb(self):
        n = 400
        s = np.arange(n, dtype=float)
        cols = {
            "s_m": s,
            "x_m": s,
            "y_m": np.zeros(n),
            "left_m": np.full(n, 7.0),
            "right_m": np.full(n, 7.0),
        }
        survey = sv.Survey(columns=cols, length_m=float(n), walk=None, meta={})  # type: ignore[arg-type]
        cell, e0, n1 = 0.2, -10.0, 20.0
        rgb = np.full((int(40 / cell), int(420 / cell), 3), 90, np.uint8)
        c = (np.arange(rgb.shape[1]) + 0.5) * cell + e0
        r = n1 - (np.arange(rgb.shape[0]) + 0.5) * cell
        ee, nn = np.meshgrid(c, r)
        # the left (north) side: a kerb 1.2 m wide beyond the edge at s 100-150,
        # and red that ends 0.2 m inside the edge at s 250-260
        kerb = (ee > 100) & (ee < 150) & (nn > 7.0) & (nn < 8.2)
        fringe = (ee > 250) & (ee < 260) & (nn > 6.6) & (nn < 6.8)
        rgb[kerb | fringe] = (200, 60, 60)
        left, right = sv.kerb_offsets(survey, sv.Ortho(rgb, e0, n1, cell))
        assert np.nanmedian(left[110:140]) == pytest.approx(8.25, abs=0.11)
        assert np.isnan(left[240:275]).all()
        assert np.isnan(right).all()
        # the same red just beyond the edge is a kerb
        rgb[fringe] = 90
        rgb[(ee > 250) & (ee < 260) & (nn > 6.8) & (nn < 7.2)] = (200, 60, 60)
        left, _ = sv.kerb_offsets(survey, sv.Ortho(rgb, e0, n1, cell))
        assert np.isfinite(left[252:258]).all() and (left[252:258] > 7.0).all()


@pytest.mark.skipif(not TABLE.exists(), reason="the committed table is not in this checkout")
class TestCommittedTable:
    @pytest.fixture
    def header(self) -> list[str]:
        return [r for r in TABLE.read_text(encoding="utf-8").splitlines() if r.startswith("#")]

    def test_the_move_and_what_is_left(self, header):
        move = sv.photo_move(header)
        assert move is not None
        line = next(r for r in header if "onto the LiDAR" in r)
        got = re.search(r"lies E ([+-][\d.]+) m, N ([+-][\d.]+) m off", line)
        left = re.search(r"after the move, E ([+-][\d.]+) m, N ([+-][\d.]+) m is left", line)
        assert got and left
        # the move is the measured shift's opposite, and what is left is small
        assert move == pytest.approx((-float(got.group(1)), -float(got.group(2))), abs=0.006)
        assert np.hypot(float(left.group(1)), float(left.group(2))) < sv.SHIFT_TOL_M
        # about half a metre west, as #572 found it two ways
        assert -0.6 < float(got.group(1)) < -0.4 and abs(float(got.group(2))) < 0.15

    def test_kerb_width_not_the_photo_shift(self, header):
        """On the photo as published the kerbs' width leant on the heading by
        -0.60 m (east) across the lap; moved, a slope near the shift itself
        would mean the move was lost or went the wrong way."""
        move = sv.photo_move(header)
        assert move is not None
        got = sv.kerb_heading(sv.read_table(TABLE))
        assert abs(got["b_e"]) < 0.5 * abs(move[0])
