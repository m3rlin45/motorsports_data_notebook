"""The survey's walk does not depend on where its seed lies (#251; the
readiness review of 2026-12-12). Needs the survey's cached rasters in
workspace/lapsim/vshizuoka/ (``just tire-lapsim survey-fuji`` makes them);
skipped without them. About a minute: one walk of the lap, seeded twice."""

from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import survey as sv

REPO = Path(__file__).resolve().parents[3]
ROOT = REPO / "workspace" / "lapsim" / "vshizuoka"
TABLE = REPO / "data" / "lapsim" / "survey" / "fuji_gp.csv"
HAVE = all(
    (ROOT / f).exists()
    for f in ("intensity.npy", "dem.npy", "mosaic.json", f"osm_way_{sv.OSM_WAY}.json")
)

pytestmark = pytest.mark.skipif(
    not (HAVE and TABLE.exists()), reason="the survey's cached rasters are not here"
)

#: the walk's own edges (on the 0.5 m raster, before they are placed on the
#: points) are within this of the table's at 99 % of the stations outside the
#: flagged stretches; the single walk moved the right edge by 1.17 m at
#: s 1723-1757 with the seed 1.5 m to the right
WALK_TOL_M = 0.5


@pytest.fixture(scope="module")
def shifted_walk():
    seed = json.loads((ROOT / f"osm_way_{sv.OSM_WAY}.json").read_text())
    lat, lon, _ = sv.osm_line(seed)
    east, north = sv.latlon_to_jpc(lat, lon)
    _, intensity = sv.build_mosaics(ROOT, sv.tiles_near(east, north), fetch=False)
    # the seed 1.5 m to the right of itself
    e, n = east[:-1], north[:-1]
    tx, ty = np.roll(e, -1) - np.roll(e, 1), np.roll(n, -1) - np.roll(n, 1)
    k = np.hypot(tx, ty)
    e2, n2 = e + ty / k * 1.5, n - tx / k * 1.5
    return sv.walk_reseeded(intensity, np.r_[e2, e2[0]], np.r_[n2, n2[0]])


def test_the_edges_do_not_follow_the_seed(shifted_walk):
    w = shifted_walk
    t = sv.read_table(TABLE)
    length = float(t["s_m"][-1] + (t["s_m"][-1] - t["s_m"][-2]))
    for side, sign in (("left", 1.0), ("right", -1.0)):
        off = getattr(w, side)
        px = w.east - w.tn * sign * off
        py = w.north + w.te * sign * off
        s, d = sv.project_closed(t["x_m"], t["y_m"], px, py)
        edge = np.interp(s, t["s_m"], t[f"{side}_m"], period=length)
        miss = np.abs(sign * d - edge)
        flagged = np.interp(s, t["s_m"], np.isfinite(t[f"{side}_uncertain_m"]), period=length)
        opened = np.interp(s, t["s_m"], t[f"{side}_open"], period=length) > 0
        free = (flagged == 0) & ~opened
        assert np.mean(miss[free] <= WALK_TOL_M) >= 0.99, side


def test_the_same_openings(shifted_walk):
    w = shifted_walk
    t = sv.read_table(TABLE)
    s_walk, _ = sv.project_closed(t["x_m"], t["y_m"], w.east, w.north)
    found = [
        (float(s_walk[op.start % len(s_walk)]), float(s_walk[(op.stop - 1) % len(s_walk)]))
        for op in sv.openings(w.left, w.right)
        if op.side == "right" and op.stop - op.start > 20
    ]
    assert len(found) == 2
    # the table's openings carry the smoothing's reach either side
    s = t["s_m"]
    length = float(s[-1] + (s[-1] - s[-2]))

    def apart(u: float, v: float) -> float:
        return abs((u - v + length / 2) % length - length / 2)

    runs = sorted((s[a % len(s)], s[(b - 1) % len(s)]) for a, b in sv.runs(t["right_open"] > 0))
    for (a, b), (ta, tb) in zip(sorted(found), runs):
        assert apart(a, ta) < 25 and apart(b, tb) < 25
