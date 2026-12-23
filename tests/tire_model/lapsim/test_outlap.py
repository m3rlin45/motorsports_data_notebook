"""The out-lap use (lapsim/outlap.py, #377)."""

from __future__ import annotations

import math
from pathlib import Path

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import car_gate as cg
from motorsports_data_notebook.tire_model.lapsim import outlap as ol
from motorsports_data_notebook.tire_model.lapsim import pace, pit
from motorsports_data_notebook.tire_model.lapsim import solver as sv

from .test_car_gate import CAR, _model, _oval_track

PIT = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}


def _track(layout: str = "oval", **over):
    track = _oval_track(layout, **over)
    track.meta["pit"] = dict(PIT)
    return track


def _logged(distance_m: float, part_s: float, before_m: float = 300.0) -> pit.OutLap:
    """An out-lap that crawls for ``before_m`` and then takes ``part_s``
    over its last ``distance_m`` metres, in a straight line."""
    slow = np.arange(0.0, before_m, 5.0)
    fast = before_m + np.linspace(0.0, distance_m, 400)
    x = np.concatenate([slow, fast])
    t = np.concatenate([slow / 5.0, before_m / 5.0 + np.linspace(0.0, part_s, 400)])
    return t, x, np.zeros_like(x), np.full_like(x, 20.0)


class TestPartTime:
    def test_the_time_over_the_last_metres_by_the_distance_driven(self):
        lap = _logged(1500.0, 70.0)
        assert ol.part_time(lap, 1500.0) == pytest.approx(70.0)
        assert ol.part_time(lap, 750.0) == pytest.approx(35.0)
        # the crawl before the join is not read
        assert ol.part_time(_logged(1500.0, 70.0, before_m=900.0), 1500.0) == pytest.approx(70.0)

    def test_an_out_lap_shorter_than_the_part_has_none(self):
        assert math.isnan(ol.part_time(_logged(1500.0, 70.0, before_m=0.0), 1600.0))


class TestUseOf:
    def test_the_part_is_slower_at_a_lower_use_and_read_between_the_uses(self):
        track = _track()
        profile = sv.Profile.from_track(track)
        times = ol.part_times(profile, CAR, track.meta["pit"])
        assert times is not None and (np.diff(times) < 0).all()
        speeds = pace.out_laps(profile, CAR, ol.USES, track.meta["pit"])
        assert speeds is not None
        row_times = np.array([np.sum(profile.ds_m[0] / (0.5 * (v[:-1] + v[1:]))) for v in speeds])
        np.testing.assert_array_equal(times, row_times)
        assert ol.use_of(float(times[5]), times) == pytest.approx(ol.USES[5])
        mid = math.sqrt(times[5] * times[6])
        assert ol.USES[5] < ol.use_of(mid, times) < ol.USES[6]

    def test_beyond_either_end_it_is_the_ends_and_no_time_is_no_use(self):
        times = np.array([100.0, 80.0, 60.0])
        uses = np.array([0.25, 0.5, 1.0])
        assert ol.use_of(140.0, times, uses) == 0.25
        assert ol.use_of(50.0, times, uses) == 1.0  # past a use of 1 the knob is not a use
        assert math.isnan(ol.use_of(float("nan"), times, uses))

    def test_a_track_without_a_pit_exit_has_no_part(self):
        assert ol.part_times(sv.Profile.from_track(_oval_track()), CAR, {}) is None


class TestOutlapUse:
    """A logged out-lap that took the simulated part's time at a use comes
    back as that use."""

    def _setup(self, monkeypatch, uses: dict[tuple[str, str, str, str], list[float]]):
        tracks = {"oval": _track(), "long": _track("long", straight=1300.0)}
        laps: dict[tuple[str, str], list[pit.OutLap]] = {}
        rows = []
        for (raw_car, layout, cond, date), own in uses.items():
            track = tracks[layout]
            sid = f"{raw_car}-{layout}-{cond}-{date}"
            distance = track.length_m - PIT["s_join_m"]
            profile = sv.Profile.from_track(track)
            times = ol.part_times(profile, CAR, track.meta["pit"], np.array(own))
            laps[(sid, layout)] = [_logged(distance, float(t)) for t in times]
            rows.append(
                {"session_id": sid, "raw_car": raw_car, "date": date, "layout_id": layout}
                | {"condition": cond, "car": "car"}
            )
        nums = {
            lay: {sid: list(range(len(v))) for (sid, at), v in laps.items() if at == lay}
            for lay in tracks
        }
        monkeypatch.setattr(pit, "pit_outlaps", lambda root, layout: nums[layout])
        monkeypatch.setattr(pit, "_outlaps", lambda root, sid, layout, n: laps[(sid, layout)])
        return tracks, pd.DataFrame(rows)

    def test_per_raw_car_condition_and_layout(self, monkeypatch):
        tracks, outs = self._setup(
            monkeypatch,
            {
                ("a", "oval", "dry", "d1"): [0.60, 0.70, 0.80],  # the session's median: 0.70
                ("a", "oval", "dry", "d2"): [0.60],
                ("a", "oval", "wet", "d3"): [0.40],
                ("a", "long", "dry", "d1"): [0.75],
                ("b", "oval", "dry", "d1"): [0.50],
            },
        )
        got = ol.outlap_use(_model(), tracks, Path("."), outs)
        dry = got["a"]["dry"]
        assert dry["oval"]["use"] == pytest.approx(0.65, abs=2e-3)  # the median of its sessions
        assert dry["oval"]["sessions"] == 2 and dry["oval"]["laps"] == 4
        assert dry["oval"]["low"] == pytest.approx(0.60, abs=2e-3)
        assert dry["long"]["use"] == pytest.approx(0.75, abs=2e-3)
        assert got["a"]["wet"]["oval"]["use"] == pytest.approx(0.40, abs=2e-3)
        assert got["b"]["dry"]["oval"]["use"] == pytest.approx(0.50, abs=2e-3)

    def test_a_layout_without_a_pit_exit_or_a_track_gives_nothing(self, monkeypatch):
        tracks, outs = self._setup(monkeypatch, {("a", "oval", "dry", "d1"): [0.7]})
        tracks["oval"].meta["pit"] = {"n": 0}
        assert ol.outlap_use(_model(), tracks, Path("."), outs) == {}
        assert ol.outlap_use(_model(), {}, Path("."), outs) == {}

    def test_a_session_with_no_readable_out_lap_is_left_out(self, monkeypatch):
        tracks, outs = self._setup(monkeypatch, {("a", "oval", "dry", "d1"): [0.7]})
        monkeypatch.setattr(pit, "_outlaps", lambda root, sid, layout, n: [])
        assert ol.outlap_use(_model(), tracks, Path("."), outs) == {}

    def test_it_is_solved_with_the_days_car(self, monkeypatch):
        tracks, outs = self._setup(monkeypatch, {("a", "oval", "dry", "d1"): [0.7]})
        seen = []

        def _car(who, row):
            seen.append(row)
            return CAR

        monkeypatch.setattr(cg, "_lap_car", _car)
        ol.outlap_use(_model(), tracks, Path("."), outs)
        assert seen == [{"raw_car": "a", "date": "d1", "session_id": "a-oval-dry-d1"}]


def _use(value: float, sessions: int = 2) -> dict:
    return {"use": value, "sessions": sessions}


class TestCellUse:
    USES = {
        "KK-F": {
            "dry": {"fuji": _use(0.70), "suzuka": _use(0.72), "tsukuba": _use(0.76)},
            "wet": {"tsukuba": _use(0.62)},
        },
        "KK-F-V2": {"dry": {"fuji": _use(0.78)}},
    }

    def test_the_raw_cars_own_at_the_layout_where_it_has_out_laps_there(self):
        got = ol.cell_use(self.USES, "KK-F", "tsukuba", "dry")
        assert got is not None and got["use"] == 0.76 and got["kind"] == ol.AT_LAYOUT
        assert got["layouts"] == ["tsukuba"] and got["sessions"] == 2
        assert got["from"] == "the raw car's out-laps at this layout"
        wet = ol.cell_use(self.USES, "KK-F", "tsukuba", "wet")
        assert wet is not None and wet["use"] == 0.62 and wet["kind"] == ol.AT_LAYOUT

    def test_else_the_median_over_the_raw_cars_layouts(self):
        got = ol.cell_use(self.USES, "KK-F", "motegi", "dry")
        assert got is not None and got["use"] == pytest.approx(0.72) and got["kind"] == ol.AT_CAR
        assert got["layouts"] == ["fuji", "suzuka", "tsukuba"] and got["sessions"] == 6
        # the raw car's own layouts before another raw car's out-laps at this one
        other = ol.cell_use(self.USES, "KK-F-V2", "suzuka", "dry")
        assert other is not None and other["use"] == 0.78 and other["kind"] == ol.AT_CAR
        assert ol.cell_use(self.USES, "KK-F", "fuji", "wet")["use"] == 0.62

    def test_else_the_car_models_other_raw_cars_read_the_same_way(self):
        here = ol.cell_use(self.USES, "KK-F-V2", "tsukuba", "wet")
        assert here is not None and here["use"] == 0.62 and here["kind"] == ol.AT_MODEL
        assert "KK-F" in here["from"] and here["from"].endswith("at this layout")
        assert here["layouts"] == ["tsukuba"]
        away = ol.cell_use(self.USES, "KK-F-V2", "fuji", "wet")
        assert away is not None and away["use"] == 0.62 and away["kind"] == ol.AT_MODEL
        assert away["from"].endswith("the median over their layouts")

    def test_none_where_the_model_has_no_out_lap_in_the_condition(self):
        dry_only = {car: {"dry": own["dry"]} for car, own in self.USES.items()}
        assert ol.cell_use(dry_only, "KK-F", "tsukuba", "wet") is None
        assert ol.cell_use(dry_only, "KK-F-V2", "tsukuba", "wet") is None
        assert ol.cell_uses(dry_only, "KK-F", "tsukuba") == {
            "dry": ol.cell_use(dry_only, "KK-F", "tsukuba", "dry")
        }
        assert sorted(ol.cell_uses(self.USES, "KK-F-V2", "tsukuba")) == ["dry", "wet"]


def test_the_sessions_the_out_lap_use_is_read_by():
    index = pd.DataFrame(
        {
            "session_id": ["s1", "s1", "s2", "s3"],
            "car": ["KK-F", "KK-F", "KK-SII", "KK-F"],
            "date": ["d1", "d1", "d2", "d3"],
            "layout_id": ["oval"] * 4,
            "condition": ["dry", "dry", "wet", "unknown"],
            "lap_num": [0, 1, 0, 0],
        }
    )
    got = ol.sessions(index)
    assert list(got["session_id"]) == ["s1", "s2"] and list(got["condition"]) == ["dry", "wet"]
