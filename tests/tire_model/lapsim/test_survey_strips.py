"""The flight strips levelled and the sections measured on the ground points
(lapsim/survey_strips.py, #251)."""

from __future__ import annotations

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey_strips as ss

from .test_survey_path import straight


def test_section_planes_recover_a_line():
    rng = np.random.default_rng(0)
    n = 5
    st = np.repeat(np.arange(n), 400)
    d = rng.uniform(-6, 6, st.size)
    a, b = 100.0 + 0.1 * np.arange(n), 0.02 - 0.01 * np.arange(n)
    z = a[st] + b[st] * d + rng.normal(0, 0.005, st.size)
    z[::97] += 0.2  # leaves, sheen: dropped by the second pass
    lo, hi = np.full(n, -5.0), np.full(n, 5.0)
    lo[4], hi[4] = 0.0, 2.0  # too narrow
    h, s, cnt = ss.section_planes(st, d, z, lo, hi, n)
    assert np.allclose(h[:4], a[:4], atol=0.001) and np.allclose(s[:4], b[:4], atol=3e-4)
    assert np.isnan(h[4]) and np.isnan(s[4])
    # only the points between lo and hi (5/6 of them), the outliers dropped
    assert ((cnt[:4] > 300) & (cnt[:4] < 360)).all()


def test_moving_mean():
    v = np.arange(10.0)
    assert ss.moving_mean(v, 1, closed=True)[0] == pytest.approx((9 + 0 + 1) / 3)
    assert ss.moving_mean(v, 1, closed=False)[0] == pytest.approx(0.5)
    w = v.copy()
    w[5] = np.nan
    assert ss.moving_mean(w, 1, closed=False)[5] == pytest.approx(5.0)
    # a window of whole laps is the lap's mean
    assert np.allclose(ss.moving_mean(np.arange(9.0), 13, closed=True), 4.0)


def test_model_correction():
    nb = 4
    off = np.zeros((nb, 256))
    off[:, 7] = [0.01, 0.02, 0.03, 0.04]
    m = ss.StripModel(off, np.full(40, 0.002), 1.0, 40.0, closed=True)
    # block centres at 5, 15, 25, 35 m; linear between, round the lap
    c = m.correction(np.array([5.0, 10.0, 0.0, 15.0]), np.array([7, 7, 7, 8]))
    assert np.allclose(c, [0.008, 0.013, 0.025 - 0.002, -0.002])


def test_level_ties_the_datum():
    # a straight with a sag, two strips 30 mm apart over its two halves (an overlap in the
    # middle), and a ground model 5 mm high on the whole and 15 mm low over 20 m
    tr = straight(n=400, bank=0.02)
    rng = np.random.default_rng(4)
    npt = 400 * 14 * 25
    s = np.sort(rng.uniform(0, tr.length_m, npt))
    d = rng.uniform(-7, 7, npt)
    p = tr.path(s, d, d1=0.0, d2=0.0)
    sag = 0.1 * np.exp(-0.5 * ((s - 200) / 40) ** 2)
    left, right = d > -2, d < 2
    src = np.where(left & right, rng.integers(1, 3, npt), np.where(left, 1, 2))
    z = p.z - sag + np.where(src == 1, 0.015, -0.015) + rng.normal(0, 0.005, npt)
    pts = ss.GroundPoints(p.x, p.y, z, src.astype(int), np.zeros(npt, int))
    true = -0.1 * np.exp(-0.5 * ((tr.s - 200) / 40) ** 2)
    band = np.where(np.abs(tr.s - 300) < 10, -0.015, 0.0)
    dem = true + 0.005 + band
    lo, hi = np.full(400, -6.0), np.full(400, 6.0)
    lev = ss.level(tr, pts, lo, hi, dem, np.full(400, 0.02))
    inner = slice(5, -5)
    # the points' shape, the ground model's level: the band is not taken over
    err = lev.height - (true + 0.005)
    assert np.nanmax(np.abs(err[inner])) < 0.002
    assert np.allclose(lev.slope[inner], 0.02, atol=5e-4)
    # the strips were found and their gap removed
    m = lev.model
    gap = m.strip_offset(np.full(1, 100.0), np.array([1])) - m.strip_offset(
        np.full(1, 100.0), np.array([2])
    )
    assert gap[0] == pytest.approx(0.03, abs=0.002)
    assert lev.noise["height_m"] < 0.001
    z_mu, cs_mu = ss.regularisation(lev)
    assert z_mu <= ss.survey_line.Z_MU and cs_mu <= ss.survey_line.CS_MU
