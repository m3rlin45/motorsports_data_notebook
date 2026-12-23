"""GSI kerb recognition on synthetic strips and the published main courses."""

from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv
from motorsports_data_notebook.tire_model.lapsim import survey_kerbs as sk

TABLES = Path(__file__).resolve().parents[3] / "data/lapsim/survey"


@pytest.mark.parametrize(
    "track,pitch,outer", [("suzuka", 1.6, 1.2), ("suzuka", 2.2, 1.55), ("sodegaura", 3.6, 1.8)]
)
def test_alternation_tracks_first_band_despite_noise_and_reversed_outer_blocks(track, pitch, outer):
    s = np.arange(0, 120, sk.STEP_M)
    d = sk.OFFSETS
    paint = np.where((d >= 0) & (d < outer), 1, np.where((d >= outer) & (d < outer + 1), -1, 0))
    signal = 14 * np.sin(2 * np.pi * s / pitch) * ((s >= 25) & (s < 90))
    noise = np.random.default_rng(49).normal(0, 1.5, (len(s), len(d)))
    strip = 140 + 0.15 * s[:, None] + signal[:, None] * paint + noise
    widths = sk._widths(strip, s, track, "left")
    ((start, stop),) = sv.runs(np.isfinite(widths))
    assert s[start] == pytest.approx(25, abs=4)
    assert s[stop] == pytest.approx(90, abs=4)
    np.testing.assert_allclose(widths[start:stop], outer, atol=0.15)


def test_reject_line_gravel_shadow_and_detached_runoff():
    s = np.arange(0, 250, sk.STEP_M)
    d = sk.OFFSETS
    rng = np.random.default_rng(50)
    strip = 145 + np.zeros((len(s), len(d)))
    strip[:, (d >= 0) & (d < 0.3)] += 80
    strip[(s > 30) & (s < 80)] += rng.normal(0, 14, (np.sum((s > 30) & (s < 80)), len(d)))
    strip[(s > 100) & (s < 110)] -= 80
    blocks = 17 * np.sin(2 * np.pi * s / 1.7)
    strip += (blocks * (s > 125) * (s < 165))[:, None]
    strip += (blocks * (s > 190))[:, None] * (d > 1.5)
    assert np.isnan(sk._widths(strip, s, "suzuka", "right")).all()


def test_guided_windows_require_image_evidence():
    s = np.arange(0, 420, sk.STEP_M)
    d = sk.OFFSETS
    strip = 130 + 60 * np.broadcast_to((d >= 0) & (d < 0.3), (len(s), len(d)))
    assert np.isnan(sk._widths(strip, s, "motegi", "left")).all()
    assert np.isnan(sk._bright_bands(strip, s, "left")).all()
    strip[:, (d >= 0) & (d < 1.4)] = 200
    widths = sk._bright_bands(strip, s, "left")
    assert np.isnan(widths[s < 150]).all()
    np.testing.assert_allclose(widths[(s > 160) & (s < 200)], 1.4, atol=0.1)


@pytest.mark.parametrize(
    "name,counts,clear",
    [
        ("autopolis", (18, 21), [(0, 680), (3926, 3942), (4510, 4660)]),
        ("suzuka_full", (14, 15), [(0, 300), (2545, 2590), (3178, 3270), (5750, 5800)]),
        ("motegi_full", (18, 13), [(1745, 1825), (4120, 4185)]),
        ("tsukuba_2000", (5, 8), [(0, 145), (890, 1030), (1650, 1770)]),
        ("sodegaura", (7, 6), [(0, 125), (212, 244), (2290, 2400)]),
    ],
)
def test_kerbs_set_limits_but_leave_unknown_paint_and_heights(name, counts, clear):
    c = sv.read_table(TABLES / f"{name}.csv")
    for side, count in zip(("left", "right"), counts, strict=True):
        kerb = c[f"{side}_kerb_m"]
        has = np.isfinite(kerb)
        assert len(sv.runs(has)) == count
        for lo, hi in clear:
            assert not has[(c["s_m"] >= lo) & (c["s_m"] <= hi)].any()
        w = kerb - c[f"{side}_m"]
        assert np.all((w[has] > 0.6) & (w[has] < 2.6))
        assert np.nanmax(abs(np.diff(w))) < 0.15
        assert np.array_equal(c[f"{side}_limit_type"], np.where(has, "kerb", "paint"))
        np.testing.assert_allclose(
            c[f"{side}_limit_m"], np.where(has, kerb, c[f"{side}_m"] + 0.26), atol=0.001
        )
        assert (c[f"{side}_limit_assumed"] == 1).all()
        for suffix in ("line_m", "kerb_kind", "kerb_top_m", "kerb_mid_m", "kerb_beyond_m"):
            assert np.isnan(c[f"{side}_{suffix}"]).all()
