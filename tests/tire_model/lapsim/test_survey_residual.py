"""The surface residual grid beside the survey's tables: built from points
(lapsim/survey_residual.py) and read back (lapsim/survey_path.py), #251."""

from __future__ import annotations

import shutil
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey_path as spth
from motorsports_data_notebook.tire_model.lapsim import survey_residual as sr
from .test_survey_path import PIT, TABLE, ring, straight

HALF = 7.0


def crown(d):
    """8 mm higher in the middle than at the edges."""
    return 0.008 * (1.0 - (d / HALF) ** 2)


def dip(s, d, s0, length):
    """A 25 mm dip 1.5 m across, centred at (s0, +2 m); ``s`` wraps on a
    closed line of ``length``."""
    ds = (s - s0 + length / 2) % length - length / 2 if length else s - s0
    return -0.025 * np.exp(-0.5 * ((ds / 1.5) ** 2 + ((d - 2.0) / 1.5) ** 2))


def surface_points(track, *, s0, density=30.0, seed=3):
    """Ground points on ``track``'s plane plus the crown and the dip, with
    5 mm of noise and two flight strips 30 mm apart that overlap in the
    middle (the left strip high, the right low)."""
    rng = np.random.default_rng(seed)
    n = int(density * track.length_m * 2 * HALF)
    s = np.sort(rng.uniform(0.0, track.length_m, n))
    d = rng.uniform(-HALF, HALF, n)
    p = track.path(s, d, d1=0.0, d2=0.0)
    truth = crown(d) + dip(s, d, s0, track.length_m if track.closed else 0.0)
    left = d > -3.0
    right = d < 3.0
    both = left & right
    src = np.where(both, rng.integers(1, 3, n), np.where(left, 1, 2))
    z = p.z + truth + np.where(src == 1, 0.015, -0.015) + rng.normal(0.0, 0.005, n)
    pts = sr.GroundPoints(p.x, p.y, z, src.astype(int), np.zeros(n, int))
    return pts, s, d, truth


def built(track, s0):
    pts, *_ = surface_points(track, s0=s0)
    grid, work = sr.build_grid(track, pts, table="synthetic.csv")
    return grid, work


@pytest.fixture(scope="module")
def straight_grid():
    tr = straight(n=121, bank=0.03, grade=0.01)
    grid, work = built(tr, 60.0)
    return tr, grid, work


@pytest.fixture(scope="module")
def ring_grid():
    tr, _ = ring(radius=60.0, n=377)
    grid, work = built(tr, 0.0)
    return tr, grid, work


def as_reader(grid, meta=None):
    return spth.ResidualGrid(
        residual_m=grid.residual_m,
        count=grid.count,
        spread_m=grid.spread_m,
        kind=grid.kind,
        d0=grid.d0,
        dd=grid.dd,
        closed=grid.closed,
        meta=meta or {},
    )


class TestBuilt:
    def test_axis_and_kinds(self, straight_grid):
        tr, grid, _ = straight_grid
        assert grid.residual_m.shape == (len(tr.s), int(round(2 * HALF / sr.RES_DD_M)) + 1)
        assert grid.d0 == -HALF and grid.dd == sr.RES_DD_M
        # the cells' centres at ±7 m are on the edge: asphalt; no cell is off
        assert np.all(grid.kind == spth.RESIDUAL_KIND_CODES["asphalt"])

    def test_crown_and_dip_recovered(self, straight_grid):
        tr, grid, _ = straight_grid
        dd = grid.d0 + grid.dd * np.arange(grid.residual_m.shape[1])
        want = crown(dd)[None, :] + dip(tr.s[:, None], dd[None, :], 60.0, 0.0)
        inner = slice(2, -2)  # the end rows hold half a cell of points
        err = grid.residual_m[inner] - want[inner]
        assert np.nanmax(np.abs(err)) < 0.009
        assert np.sqrt(np.nanmean(err**2)) < 0.0025
        # the dip's bottom
        i = int(np.argmin(np.abs(tr.s - 60.0)))
        j = int(np.argmin(np.abs(dd - 2.0)))
        assert grid.residual_m[i, j] == pytest.approx(want[i, j], abs=0.004)

    def test_flight_strips_levelled(self, straight_grid):
        tr, grid, work = straight_grid
        # before levelling the strips step 30 mm across the overlap; after it, no step
        adj = work["adjust"]
        assert np.sqrt(np.mean(adj.correction**2)) == pytest.approx(0.015, abs=0.003)
        dd = grid.d0 + grid.dd * np.arange(grid.residual_m.shape[1])
        rows = np.abs(tr.s - 60.0) > 10
        for lo, hi in ((-6.0, -4.0), (4.0, 6.0)):
            m = (dd >= lo) & (dd <= hi)
            err = grid.residual_m[np.ix_(rows, m)] - crown(dd[m])[None, :]
            assert abs(np.nanmedian(err)) < 0.002

    def test_analysis_reads_the_crown(self, straight_grid):
        tr, grid, work = straight_grid
        an = sr.analyse(grid, tr, work)
        far = np.abs(tr.s - 60.0) > 8
        # the crown is read inside CROWN_MARGIN_M of the edges, on a parabola: the
        # middle's height above the edges' chord is the planted 8 mm
        assert np.nanmedian(an.crown_m[far]) == pytest.approx(
            0.008 * (6.25 / HALF) ** 2, abs=0.0015
        )
        assert an.noise_m < 0.003
        assert an.noise_raw_m > an.noise_m
        assert any(f["peak_mm"] < -12 and abs(f["peak_s"] - 60) < 3 for f in an.features)

    def test_closed_line_wraps(self, ring_grid):
        tr, grid, _ = ring_grid
        # the dip sits on the station at s = 0: the first and the last rows see it
        dd = grid.d0 + grid.dd * np.arange(grid.residual_m.shape[1])
        j = int(np.argmin(np.abs(dd - 2.0)))
        assert grid.residual_m[0, j] == pytest.approx(
            crown(2.0) + dip(0.0, 2.0, 0.0, tr.length_m), abs=0.005
        )
        assert grid.residual_m[-1, j] == pytest.approx(
            crown(2.0) + dip(tr.s[-1], 2.0, 0.0, tr.length_m), abs=0.005
        )
        rg = as_reader(grid)
        a = rg.at(
            np.array([-0.3, tr.length_m - 0.3, 2 * tr.length_m - 0.3]), 2.0, tr.length_m, tr.h
        )
        assert np.ptp(a) < 1e-12 and np.isfinite(a).all()


class TestReader:
    def grid(self, closed=True):
        n, nd = 10, 5
        i, j = np.meshgrid(np.arange(n), np.arange(nd), indexing="ij")
        res = 0.001 * (i + 10.0 * j)  # linear in both: bilinear is exact
        res[7, 4] = np.nan
        return spth.ResidualGrid(
            residual_m=res,
            count=np.full((n, nd), 20, np.uint8),
            spread_m=np.full((n, nd), 0.005),
            kind=np.zeros((n, nd), np.uint8),
            d0=-1.0,
            dd=0.5,
            closed=closed,
        )

    def test_bilinear(self):
        g = self.grid()
        s = np.array([2.25, 4.5, 0.0])
        d = np.array([-0.75, 0.1, 1.0])
        want = 0.001 * (s + 10.0 * (d + 1.0) / 0.5)
        assert np.allclose(g.at(s, d, 10.0, 1.0), want, atol=1e-12)

    def test_nan_outside_and_where_empty(self):
        g = self.grid(closed=False)
        out = g.at(
            np.array([3.0, 3.0, -0.6, 9.6, 7.0]), np.array([-1.3, 1.3, 0.0, 0.0, 1.0]), 9.0, 1.0
        )
        assert np.isnan(out).all()
        # beside the empty cell the value comes from its neighbours alone
        v = g.at(np.array([6.4]), np.array([0.9]), 9.0, 1.0)
        assert np.isfinite(v).all()

    def test_closed_rows_wrap(self):
        g = self.grid()
        # between the last row (9) and the first (0)
        v = g.at(np.array([9.5, -0.5, 19.5]), np.array([0.0, 0.0, 0.0]), 10.0, 1.0)
        assert np.allclose(v, 0.5 * (0.001 * (9 + 20) + 0.001 * (0 + 20)))


class TestLayering:
    def test_tables_stand_alone(self, tmp_path):
        # the base geometry does not need the grid: a table with none beside it loads
        # and every path is the plane
        t = tmp_path / TABLE.name
        shutil.copy(TABLE, t)
        assert not sr.residual_path(t).exists()
        tr = spth.SurveyTrack.load(t)
        assert tr.residuals is None and not tr.has_residuals
        s = np.linspace(100.0, 200.0, 51)
        assert np.isnan(tr.residual(s, 0.0)).all()
        plane = tr.path(s, 1.0)
        res = tr.path(s, 1.0, surface="residual")
        assert np.array_equal(plane.z, res.z) and plane.residual is None
        assert np.isnan(res.residual).all()

    def test_plane_is_the_default(self):
        with_grid = spth.SurveyTrack.load()
        without = spth.SurveyTrack.load(residuals=False)
        assert with_grid.has_residuals and not without.has_residuals
        s = np.linspace(10.0, 4000.0, 400)
        d = 3.0 * np.sin(s / 50.0)
        a, b = with_grid.path(s, d), without.path(s, d)
        for k in ("x", "y", "z", "kappa", "bank", "grade"):
            assert np.array_equal(getattr(a, k), getattr(b, k))
        r = with_grid.path(s, d, surface="residual")
        assert np.allclose(r.z, a.z + np.nan_to_num(r.residual), atol=1e-12)
        assert np.isfinite(r.residual).mean() > 0.95
        with pytest.raises(ValueError):
            with_grid.path(s, d, surface="mesh")


class TestCommitted:
    @pytest.mark.parametrize("table,closed", [(TABLE, True), (PIT, False)])
    def test_the_files(self, table, closed):
        path = sr.residual_path(table)
        assert path.stat().st_size < 1_500_000
        tr = spth.SurveyTrack.load(table)
        g = tr.residuals
        assert g is not None and g.closed is closed
        assert g.residual_m.shape[0] == len(tr.s)
        meta = g.meta
        assert meta["format"] == spth.RESIDUAL_FORMAT
        assert "CC BY 4.0" in meta["attribution"] and "Shizuoka" in meta["attribution"]
        assert meta["stations"] == len(tr.s)
        asphalt = g.kind_mask("asphalt") & np.isfinite(g.residual_m)
        assert asphalt.sum() > 0.9 * g.kind_mask("asphalt").sum()
        # the file is the same bytes when written again from what it holds
        meta = dict(g.meta)
        grid = sr.Grid(
            residual_m=g.residual_m,
            count=g.count.astype(int),
            spread_m=g.spread_m,
            kind=g.kind,
            d0=g.d0,
            dd=g.dd,
            closed=g.closed,
            table=table.name,
        )
        arrays = sr.grid_arrays(grid, meta)
        with np.load(path) as z:
            for k, v in arrays.items():
                assert np.array_equal(z[k], v), k

    def test_track_has_no_strip_steps(self):
        tr = spth.SurveyTrack.load()
        g = tr.residuals
        assert g is not None
        asp = g.kind_mask("asphalt") & np.isfinite(g.residual_m)
        v = g.residual_m[asp]
        assert np.sqrt(np.mean(v**2)) < 0.01
        assert g.meta["noise_mm"] < 3.0

    def test_plane_and_grid_share_one_datum(self):
        """The tables' heights are fitted on the same levelled strips as the
        grid, so no full-width band is left: the asphalt's mean per row over
        20 m stays within 3 mm (95 %) and 8 mm (all) of the plane."""
        tr = spth.SurveyTrack.load()
        g = tr.residuals
        assert g is not None
        asp = g.kind_mask("asphalt") & np.isfinite(g.residual_m)
        v = np.where(asp, g.residual_m, 0.0)
        rows = v.sum(axis=1) / np.maximum(asp.sum(axis=1), 1)
        assert asp.any(axis=1).all()
        run = np.convolve(np.r_[rows[-10:], rows, rows[:9]], np.ones(20) / 20, mode="valid")
        assert len(run) == len(rows)
        assert np.percentile(np.abs(run), 95) < 0.003
        assert np.abs(run).max() < 0.008


def test_write_is_deterministic(tmp_path, straight_grid):
    tr, grid, work = straight_grid
    an = sr.analyse(grid, tr, work)
    meta = sr.grid_meta(grid, tr, an)
    a = sr.write_grid(tmp_path / "a.npz", grid, meta).read_bytes()
    b = sr.write_grid(tmp_path / "b.npz", grid, meta).read_bytes()
    assert a == b
    back = spth.read_residual(tmp_path / "a.npz")
    assert np.allclose(back.residual_m, np.round(grid.residual_m * 1000) / 1000, equal_nan=True)
    assert back.d0 == grid.d0 and back.closed is False


def test_absent_path_is_none(tmp_path):
    assert not (tmp_path / "x_residual.npz").exists()
    tr = straight(n=20)
    assert tr.residuals is None
    assert np.isnan(tr.residual(np.array([3.0]), np.array([0.0]))).all()
    assert Path(spth.residual_path_for(Path("a/fuji_gp.csv"))) == Path("a/fuji_gp_residual.npz")
