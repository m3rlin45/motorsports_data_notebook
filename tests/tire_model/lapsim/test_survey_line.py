"""The smooth reference line and its profiles (lapsim/survey_line.py, #251)."""

from __future__ import annotations

import numpy as np
import pytest

pytest.importorskip("scipy")

from motorsports_data_notebook.tire_model.lapsim import survey_line as sl  # noqa: E402


def circle(radius=100.0, n=628, clockwise=True):
    a = np.arange(n) * (2 * np.pi / n)
    if clockwise:
        a = -a
    return radius * np.cos(a), radius * np.sin(a)


class TestStationGeometry:
    def test_a_circle(self):
        x, y = circle()
        h = 2 * 100.0 * np.sin(np.pi / 628) * (2 * np.pi / 628) / (2 * np.sin(np.pi / 628))
        th, k = sl.station_geometry(x, y, h, closed=True)
        assert np.allclose(k, 1 / 100.0, rtol=1e-6)  # lapsim sign: clockwise is right
        a = -np.arange(628) * (2 * np.pi / 628)
        assert np.max(np.abs(th - (a - np.pi / 2))) < 1e-6

    def test_chord_geometry_sign(self):
        x, y = circle(clockwise=False)
        k, _, seg = sl.chord_geometry(x, y, closed=True)
        assert np.all(k > 0)  # mathematical: counter-clockwise is positive
        assert seg.mean() == pytest.approx(2 * np.pi * 100 / 628, rel=1e-4)


class TestTrendFilter:
    def test_piecewise_linear_with_noise(self):
        rng = np.random.default_rng(0)
        s = np.arange(400.0)
        truth = np.where(s < 200, 0.01 * s, 2.0 - 0.02 * (s - 200))
        y = truth + rng.normal(0, 0.01, len(s))
        fit = sl.trend_filter(y, 2, 5.0, closed=False, eps=1e-6)
        assert np.sqrt(np.mean((fit - truth) ** 2)) < 0.004
        # the kink is kept: the slope on each side
        assert np.median(np.diff(fit[20:180])) == pytest.approx(0.01, abs=5e-4)
        assert np.median(np.diff(fit[220:380])) == pytest.approx(-0.02, abs=5e-4)

    def test_weights_drop_samples(self):
        y = np.linspace(0, 1, 101)
        bad = y.copy()
        bad[50] = 9.0
        w = np.ones(101)
        w[50] = 0.0
        fit = sl.trend_filter(bad, 2, 1.0, closed=False, eps=1e-6, weights=w)
        assert np.max(np.abs(fit - y)) < 1e-3


class TestFitLine:
    def test_a_noisy_circle(self):
        rng = np.random.default_rng(2)
        x, y = circle(radius=150.0, n=942)
        a = np.arctan2(y, x)
        r = 150.0 + rng.normal(0, 0.02, len(x))
        line = sl.fit_line(r * np.cos(a), r * np.sin(a), closed=True, ds=1.0)
        assert line.length_m == pytest.approx(2 * np.pi * 150.0, rel=1e-4)
        assert np.sqrt(np.mean((line.kappa - 1 / 150.0) ** 2)) < 5e-5
        assert np.max(np.abs(np.hypot(line.x, line.y) - 150.0)) < 0.02
        assert np.sqrt(np.mean(line.residual_m**2)) < 0.03

    def test_an_open_line_keeps_its_ends(self):
        s = np.arange(0.0, 300.0)
        x, y = s, 5.0 * np.sin(s / 60.0)
        line = sl.fit_line(x, y, closed=False, ds=1.0)
        assert line.x[0] == pytest.approx(0.0, abs=1e-6) and line.y[0] == pytest.approx(
            0.0, abs=1e-6
        )
        assert line.x[-1] == pytest.approx(x[-1], abs=1e-3)
        assert line.y[-1] == pytest.approx(y[-1], abs=1e-3)
        assert np.max(np.abs(line.residual_m)) < 0.02

    def test_a_step_with_low_weight_is_not_followed(self):
        s = np.arange(0.0, 400.0)
        y = np.where((s > 190) & (s < 210), 0.3, 0.0)
        w = np.where((s > 180) & (s < 220), sl.LINE_WEAK, 1.0)
        line = sl.fit_line(s, y, closed=False, ds=1.0, weights=w)
        assert np.max(np.abs(line.y)) < 0.1
        assert np.sqrt(np.mean(line.kappa**2)) < 5e-4


class TestProfile:
    def test_a_parabola_and_a_bank_ramp(self):
        h = 1.0
        s = np.arange(0.0, 500.0)
        z = 550.0 + 0.02 * s - 0.5 * 1e-4 * (s - 250.0) ** 2
        cs = np.clip((s - 200.0) / 100.0, 0.0, 1.0) * 0.04
        rng = np.random.default_rng(4)
        p = sl.fit_profile(z + rng.normal(0, 0.002, len(s)), cs, h, closed=False)
        g = 0.02 - 1e-4 * (s - 250.0)
        assert np.sqrt(np.mean((p.grade - g)[5:-5] ** 2)) < 5e-4
        assert np.median(p.kappa_v[20:-20]) == pytest.approx(-1e-4, abs=2e-5)
        assert np.max(np.abs(np.tan(p.bank) - cs)) < 2e-3
        assert np.max(np.abs(p.twist[220:280] - 0.04 / 100.0)) < 1e-4

    def test_grown(self):
        m = np.zeros(20, bool)
        m[0] = True
        g = sl.grown(m, 2, closed=True)
        assert np.flatnonzero(g).tolist() == [0, 1, 2, 18, 19]
