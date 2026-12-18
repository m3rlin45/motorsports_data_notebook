"""Simulated entries in tire_model.json (tire_model/sim_entries.py)."""

from __future__ import annotations

import copy
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model import sim_entries as se
from motorsports_data_notebook.tire_model.lapsim import pace
from motorsports_data_notebook.tire_model.lapsim import sim_export as sx
from motorsports_data_notebook.tire_model.lapsim.holdout import shares_of
from motorsports_data_notebook.tire_model.lapsim.pressure import SimSource
from motorsports_data_notebook.tire_model.predict import (
    NoPrediction,
    _lookup_g2,
    _lookup_lap_time,
    _lookup_outlap,
)
from tests.tire_model.lapsim.test_car_gate import _model, _oval_track
from tests.tire_model.lapsim.test_pace import _ranged
from tests.tire_model.lapsim.test_pressure import _fold_model

TRACK = "tsukuba_2000"  # the oval stands in for its main layout
HEAT = "g2_typ_by_track_car_cond"
RAW_HEAT = "g2_typ_by_track_raw_car_cond"
RAW_LAP = "lap_time_typ_by_track_raw_car_cond"


@pytest.fixture(scope="module")
def exports_dir(tmp_path_factory: pytest.TempPathFactory) -> Path:
    track = _oval_track()
    track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
    exp = pace.build_table(_ranged(_model(), oval=(0.80, 0.97)), track).laps_export(
        warm_up={"dry": 0.7}  # no out-lap use in the wet: driven at the flying lap's
    )
    exp.layout_id = TRACK
    exp.raw_car = "r"
    exp.fed = {
        "use": 0.9,
        "from": "test",
        "sessions": 3,
        "wet": {"use": 0.6, "from": "test", "sessions": 2, "layouts": [TRACK]},
    }
    out = tmp_path_factory.mktemp("exports")
    sx.write_exports({("r", TRACK): exp}, out, [{"car": "z", "why": "#378: never logged"}], {})
    return out


def _tyres_model() -> dict:
    """A fold-like model in the tyres' frame: pooled car "c" with raw cars
    "r" and "s", logged entries at TRACK (renamed from "a") and "b"."""
    model = copy.deepcopy(_fold_model())
    for name in (HEAT, "lap_time_typ_by_track_car_cond", "outlap_typ_by_track_car_cond"):
        for r in model[name]:
            if r["track_canonical"] == "a":
                r["track_canonical"] = TRACK
    model["car_aliases"] = {"r": "c", "s": "c"}
    # a logged wet lap time at TRACK (the pooled car's)
    model["lap_time_typ_by_track_car_cond"].append(
        {
            "track_canonical": TRACK,
            "car": "c",
            "condition": "wet",
            "lap_time_typ_s": 68.0,
            "n_laps_used": 9,
        }
    )
    model["heat_input"] = {
        "frame": "tyres",
        "fitted_by_car": {"c": {"g_transfer": 2.0}},
        "car_facts_by_car": {"c": {"p_f": 0.5, "brake_bias_front": 0.6, "driven": "rear"}},
    }
    return model


class TestPlace:
    def test_the_raw_cars_cells_are_served_and_no_logged_row_ships(self, exports_dir) -> None:
        model = _tyres_model()
        logged = copy.deepcopy(model)
        got = se.place_simulated(model, exports_dir)
        assert got["simulation"]["placed"] and "logged_cells_moved" not in got["simulation"]
        raw = [r for r in got[RAW_HEAT] if r["car"] == "r"]
        assert sorted(r["condition"] for r in raw) == ["dry", "wet"]
        assert all(r["source"] == "sim" and r["g2_vs_lap_time"]["method"] == "sim" for r in raw)
        # #547: the logged entries leave the artifact (the pooled car's too);
        # the fit's own model keeps them
        for name in (HEAT, "lap_time_typ_by_track_car_cond", "outlap_typ_by_track_car_cond"):
            assert got[name] == []
            assert got.get(name.replace("_car_", "_raw_car_")) is not None
            assert all(r["source"] == "sim" for r in got[name.replace("_car_", "_raw_car_")])
        assert model == logged and model[HEAT]
        # the raw car reads its own simulated heat, at its fed use's lap
        dry = next(r for r in raw if r["condition"] == "dry")
        lap = _lookup_lap_time(got, TRACK, "r", "dry")
        (exp,), _ = sx.load_exports(exports_dir)
        exp = exp.rounded(sx.DIGITS)  # as the export is committed and served
        assert lap == exp.lap_time_at(0.9)
        assert _lookup_g2(got, TRACK, "r", "dry", "fl") == dry["q_typ_by_corner"]["fl"]
        # the wet: the wet car on the same track, the table at the export's wet fed use
        wet = next(r for r in raw if r["condition"] == "wet")
        assert _lookup_lap_time(got, TRACK, "r", "wet") == exp.lap_time_at(0.6)
        src = SimSource.of(exp, shares_of(model)["r"])
        want = src.entry(np.ones(4), use=0.6).q
        assert [wet["q_typ_by_corner"][c] for c in ("fl", "fr", "rl", "rr")] == list(want)
        assert [r["source"] for r in got[RAW_LAP] if r["car"] == "r"] == ["sim", "sim"]
        assert got["simulation"]["attribution"] == sx.ATTRIBUTION

    def test_coverage_says_which_rows_answer(self, exports_dir) -> None:
        got = se.place_simulated(_tyres_model(), exports_dir)
        rows = {(r["track_canonical"], r["car"], r["condition"]): r for r in got["entry_coverage"]}
        sim = rows[(TRACK, "r", "dry")]
        assert (sim["heat"], sim["lap_time"], sim["outlap"]) == ("sim", "sim", "sim")
        assert sim["layout_id"] == TRACK and "reason" not in sim and "sim_only" not in sim
        assert rows[(TRACK, "r", "wet")]["outlap"] == "sim"
        # the cells: the tracks with a simulated row (not "b", which has logged
        # rows only) x the simulated, fitted, raw and noted cars; a cell with
        # no answer says why
        assert sorted(rows) == [(TRACK, c, k) for c in ("c", "r", "s", "z") for k in ("dry", "wet")]
        for k in ("dry", "wet"):
            assert (
                rows[(TRACK, "c", k)]["reason"]
                == "a pooled car: the simulation answers its raw cars (r, s)"
            )
            assert rows[(TRACK, "s", k)]["reason"] == "no simulated laps for the car at this track"
            assert rows[(TRACK, "z", k)]["reason"] == "#378: never logged"
            assert all(rows[(TRACK, c, k)][x] == "none" for c in "csz" for x in se.LOOKUPS)

    def test_the_out_lap_is_the_simulated_one_at_the_exports_out_lap_use(self, exports_dir) -> None:
        """#377: the cell has a logged out-lap (the pooled car's, 80 s); the
        raw car's simulated one answers, the dry driven at the export's
        out-lap use and the wet, which has none, at the flying lap's."""
        model = _tyres_model()
        got = se.place_simulated(model, exports_dir)
        (exp,), _ = sx.load_exports(exports_dir)
        src = SimSource.of(exp.rounded(sx.DIGITS), shares_of(model)["r"])
        dry = _lookup_outlap(got, TRACK, "r", "dry", "fl")
        assert dry[0] == exp.rolling_s + src.warm_up["dry"][0]
        assert dry[0] > src.entry(np.ones(4), use=0.9).out_s
        wet = _lookup_outlap(got, TRACK, "r", "wet", "fl")
        assert wet[0] == src.entry(np.ones(4), use=0.6).out_s
        (cell,) = got["simulation"]["cells"]
        assert cell["out_lap_use"] == {"dry": 0.7}
        # the pooled car has no simulated row: no answer, not its logged out-lap
        with pytest.raises(NoPrediction):
            _lookup_outlap(got, TRACK, "c", "dry", "fl")

    def test_only_the_chosen_conditions(self, exports_dir) -> None:
        got = se.place_simulated(_tyres_model(), exports_dir, conditions=("dry",))
        raw = [r for r in got[RAW_HEAT] if r["car"] == "r"]
        assert [r["condition"] for r in raw] == ["dry"]
        wet = next(
            r
            for r in got["entry_coverage"]
            if (r["track_canonical"], r["car"], r["condition"]) == (TRACK, "r", "wet")
        )
        # a simulated row answers only its own condition: the wet has no answer
        assert (wet["heat"], wet["lap_time"]) == ("none", "none") and "reason" in wet

    def test_a_wet_row_needs_no_logged_wet_lap_time(self, exports_dir) -> None:
        model = _tyres_model()
        model["lap_time_typ_by_track_car_cond"] = [
            r for r in model["lap_time_typ_by_track_car_cond"] if r["condition"] != "wet"
        ]
        got = se.place_simulated(model, exports_dir)
        raw = [r for r in got[RAW_HEAT] if r["car"] == "r"]
        assert sorted(r["condition"] for r in raw) == ["dry", "wet"]
        wet = next(
            r
            for r in got["entry_coverage"]
            if (r["track_canonical"], r["car"], r["condition"]) == (TRACK, "r", "wet")
        )
        assert (wet["heat"], wet["lap_time"], wet["curve"]) == ("sim", "sim", "sim")

    def test_no_wet_row_without_a_wet_fed_use(self, exports_dir, tmp_path: Path) -> None:
        (exp,), index = sx.load_exports(exports_dir)
        del exp.fed["wet"]
        sx.write_exports({("r", TRACK): exp}, tmp_path, index["notes"], {})
        got = se.place_simulated(_tyres_model(), tmp_path)
        raw = [r for r in got[RAW_HEAT] if r["car"] == "r"]
        assert [r["condition"] for r in raw] == ["dry"]  # the dry fed use is no wet prefill
        wet = next(
            r
            for r in got["entry_coverage"]
            if (r["track_canonical"], r["car"], r["condition"]) == (TRACK, "r", "wet")
        )
        assert wet["heat"] == "none" and "no wet fed use" in wet["reason"]


class TestNotPlaced:
    def test_a_sensor_frame_model_gets_no_simulated_row(self, exports_dir) -> None:
        model = _tyres_model()
        del model["heat_input"]["frame"]
        got = se.place_simulated(model, exports_dir)
        assert not got["simulation"]["placed"] and "sensor" in got["simulation"]["why"]
        assert "entry_coverage" not in got and RAW_HEAT not in got and got[HEAT] == []

    def test_no_export_no_simulated_row(self, tmp_path: Path) -> None:
        got = se.place_simulated(_tyres_model(), tmp_path)
        assert not got["simulation"]["placed"] and RAW_HEAT not in got and got[HEAT] == []

    def test_a_main_layout_maps_to_its_track_and_another_layout_to_none(self) -> None:
        assert se.track_of("fuji_gp") == "fuji" and se.track_of("fuji_short") is None
        assert se.track_of("tsukuba_2000") == "tsukuba_2000"
