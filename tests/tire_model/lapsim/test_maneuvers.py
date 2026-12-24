from __future__ import annotations

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import maneuvers as mv

from ._synthetic import LAYOUT_ID, no_survey  # noqa: F401
from .test_samples import DT, _dataset, _signals

pytestmark = pytest.mark.usefixtures("no_survey")


def _windows(sig, kind):
    sig.geom.lag = mv.geo.LagFit(tau_s=0.0, scatter_deg=0.1)
    table = mv.session_windows(sig, "s", "car", LAYOUT_ID)
    return [
        (round(w["start_ms"] / 1000 / DT), round(w["end_ms"] / 1000 / DT), w["reason"])
        for w in table.to_pylist()
        if w["kind"] == kind
    ]


def test_no_window_crosses_a_gap_a_rejected_fix_or_a_missing_reading():
    sig = _signals(throttle=np.ones(500))
    sig.geom.seg[100:] = 1
    sig.geom.t_implausible = np.array([200.5 * DT])  # dropped from the clock
    sig.geom.t_discard = sig.geom.t[300:320]
    sig.throttle[400] = np.nan
    pulls = _windows(sig, "pull")
    pieces = [(0, 99), (100, 200), (201, 299), (320, 399), (401, 499)]
    assert len(pulls) == len(pieces)
    for (start, end, reason), (first, last) in zip(pulls, pieces):
        # 0.8 s after the piece opens to 0.25 s before it closes
        assert start - first in (20, 21) and last - end in (6, 7) and reason is None
    sig = _signals(throttle=np.zeros(500), brake=np.zeros(500))
    sig.brake[250] = np.nan  # not a brake that is off
    before, after = _windows(sig, "coast")
    assert before[1] < 250 < after[0]
    sig = _signals(brake_on=np.arange(500) // 50 == 4, brake=np.zeros(500))
    sig.geom.seg[220:] = 1
    assert _windows(sig, "braking") == [(200, 219, "cut_off"), (220, 249, "cut_off")]


def test_a_shift_runs_through_the_readings_without_a_gear():
    gear = np.full(500, 2.0)
    gear[200:225], gear[225:] = 0.0, 3.0
    gear[400:410] = 100.0  # and back into the same gear
    sig = _signals(gear=gear, throttle=np.ones(500))
    shift, same = _windows(sig, "shift")
    assert shift[2] is None and shift[0] in (192, 193) and shift[1] in (232, 233)
    assert same[2] == "same_gear"
    pulls = _windows(sig, "pull")
    assert [p[2] for p in pulls] == [None] * 3
    assert pulls[0][1] < shift[0] and shift[1] < pulls[1][0] and pulls[1][1] < same[0]


def test_a_session_without_tire_sensors_and_a_rebuild(tmp_path):
    root = _dataset(tmp_path)  # its sessions log no tire channel
    table = mv.maneuver_windows(root, cache_dir=tmp_path / "cache")
    eligible = table.filter(mv.pc.is_null(table["reason"]))
    assert len(eligible["session_id"].unique()) == 3
    assert {"pull", "shift", "braking"} <= set(eligible["kind"].to_pylist())
    assert len(table["window_id"].unique()) == len(table)
    assert mv.maneuver_windows(root).equals(table)
    assert mv.maneuver_windows(root, cache_dir=tmp_path / "cache").equals(table)
    counts = mv.window_counts(table, "kind", "layout_id", "car").to_pylist()
    assert sum(c["eligible"] for c in counts) == len(eligible)
    assert sum(c["eligible"] + c["excluded"] for c in counts) == len(table)
