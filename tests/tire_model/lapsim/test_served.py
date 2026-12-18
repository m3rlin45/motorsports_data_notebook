"""A simulated entry as the calculators are served it (lapsim/served.py)."""

from __future__ import annotations

import copy
from dataclasses import asdict, replace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model import predict
from motorsports_data_notebook.tire_model import sim_entries as sea
from motorsports_data_notebook.tire_model.lapsim import pace
from motorsports_data_notebook.tire_model.lapsim import pressure as pr
from motorsports_data_notebook.tire_model.lapsim import served as srv
from motorsports_data_notebook.tire_model.entry_chain import (
    lookup_g2 as _lookup_g2,
    lookup_lap_time as _lookup_lap_time,
    lookup_outlap as _lookup_outlap,
)

from .test_car_gate import _model, _oval_track
from .test_holdout import SHARE
from .test_pace import _ranged
from .test_pressure import TYRES, _fold_model

HEAT = "g2_typ_by_track_car_cond"
LAP = "lap_time_typ_by_track_car_cond"
OUT = "outlap_typ_by_track_car_cond"
RAW = {t: t.replace("_car_", "_raw_car_") for t in (HEAT, LAP, OUT)}


def _entry() -> pr.Entry:
    return pr.Entry(
        lap_time_s=58.0,
        q=np.array([3.0, 3.5, 4.0, 4.5]),
        curve_t=np.array([50.0, 58.0, 70.0]),
        curve_q=np.array([[4.0] * 4, [3.0, 3.5, 4.0, 4.5], [2.0] * 4]),
        out_s=95.0,
        out_q=np.array([1.0] * 4),
        source="sim",
    )


def _pooled_model() -> dict:
    """The fold model with raw cars "r" and "s" pooled as "c"; "s" has its
    own logged rows at track "a"."""
    model = _fold_model()
    model["car_aliases"] = {"r": "c", "s": "c"}
    for t in (HEAT, LAP, OUT):
        model[RAW[t]] = [
            {**copy.deepcopy(r), "car": "s"} for r in model[t] if r["track_canonical"] == "a"
        ]
    return model


def _cell(model: dict, table: str, track: str, car: str) -> list[dict]:
    return [r for r in model.get(table) or [] if r["track_canonical"] == track and r["car"] == car]


def _sims(model: dict, table: str, track: str, car: str) -> list[dict]:
    return [r for r in _cell(model, table, track, car) if r.get("source") == "sim"]


class TestServe:
    def test_shipping_adds_the_simulated_rows_beside_the_logged_ones(self) -> None:
        model = _fold_model()
        got = srv.serve(model, "a", "c", "dry", _entry(), srv.SHIPPING)
        (heat,) = _sims(got, HEAT, "a", "c")
        assert heat["q_typ_by_corner"] == dict(zip(TYRES, [3.0, 3.5, 4.0, 4.5]))
        assert heat["g2_vs_lap_time"]["method"] == "sim"
        (lap,) = _sims(got, LAP, "a", "c")
        assert lap["lap_time_typ_s"] == 58.0
        assert _lookup_g2(got, "a", "c", "dry", "fl")[0] == 3.0
        assert _lookup_lap_time(got, "a", "c", "dry")[0] == 58.0
        logged = [r for r in _cell(got, HEAT, "a", "c") if "source" not in r]
        assert logged == _cell(model, HEAT, "a", "c")
        assert predict.has_prediction(got, "a", "c", "dry")

    def test_shipping_serves_the_simulated_out_lap_beside_a_logged_one(self) -> None:
        """#377: every simulated cell's out-lap is the simulated one; the
        logged row stays beside it and no longer answers."""
        model = _fold_model()
        got = srv.serve(model, "a", "c", "dry", _entry(), srv.SHIPPING)
        logged = [r for r in _cell(got, OUT, "a", "c") if r.get("source") != "sim"]
        assert logged == _cell(model, OUT, "a", "c")
        (row,) = _sims(got, OUT, "a", "c")
        assert row["outlap_moving_s"] == 95.0
        hit = _lookup_outlap(got, "a", "c", "dry", "fl")
        assert hit is not None and hit[0] == 95.0 and hit[-1] == "exact"
        assert sea.answer(got, "outlap", "a", "c", "dry") == "sim"

    def test_a_cell_with_no_logged_out_lap_gets_the_simulated_one(self) -> None:
        model = _fold_model()
        assert _cell(model, OUT, "b", "c") == []
        shipping = srv.serve(model, "b", "c", "dry", _entry(), srv.SHIPPING)
        (row,) = _cell(shipping, OUT, "b", "c")
        assert row["outlap_moving_s"] == 95.0 and row["source"] == "sim"

    def test_only_the_cell_changes(self) -> None:
        model = _fold_model()
        got = srv.serve(model, "b", "c", "dry", _entry(), srv.SHIPPING)
        for t in (HEAT, LAP, OUT):
            assert _cell(got, t, "a", "c") == _cell(model, t, "a", "c")
        assert {k: v for k, v in got.items() if not k.endswith("_cond")} == {
            k: v for k, v in model.items() if not k.endswith("_cond")
        }

    def test_support_goes_on_the_curve(self) -> None:
        sup = {"lap_time_min_s": 52.0, "lap_time_max_s": 66.0}
        got = srv.serve(_fold_model(), "b", "c", "dry", _entry(), srv.SHIPPING, support=sup)
        (heat,) = _sims(got, HEAT, "b", "c")
        assert heat["g2_vs_lap_time"]["support"] == sup

    def test_serving_again_replaces_the_simulated_row_only(self) -> None:
        model = _fold_model()
        once = srv.serve(model, "a", "c", "dry", _entry(), srv.SHIPPING)
        twice = srv.serve(once, "a", "c", "dry", _entry(), srv.SHIPPING)
        assert len(_sims(twice, HEAT, "a", "c")) == 1
        assert len(_cell(twice, HEAT, "a", "c")) == 2  # the logged row beside it


class TestRawRows:
    def test_shipping_writes_the_raw_cars_own_rows_and_leaves_the_pooled_one(self) -> None:
        model = _pooled_model()
        got = srv.serve(model, "a", "r", "dry", _entry(), srv.SHIPPING)
        for t in (HEAT, LAP, OUT):
            assert _cell(got, t, "a", "c") == _cell(model, t, "a", "c")  # the pooled FJ row
            assert _cell(got, RAW[t], "a", "s") == _cell(model, RAW[t], "a", "s")  # another raw car
        assert [r["source"] for r in _cell(got, RAW[HEAT], "a", "r")] == ["sim"]
        assert [r["source"] for r in _cell(got, RAW[LAP], "a", "r")] == ["sim"]
        assert [r["source"] for r in _cell(got, RAW[OUT], "a", "r")] == ["sim"]
        # read by the calculators' chain: the raw car's own simulated heat and out-lap
        assert _lookup_g2(got, "a", "r", "dry", "fl")[0] == 3.0
        assert _lookup_lap_time(got, "a", "r", "dry")[0] == 58.0
        hit = _lookup_outlap(got, "a", "r", "dry", "fl")
        assert hit is not None and hit[0] == 95.0
        assert _lookup_g2(got, "a", "c", "dry", "fl")[0] == 4.0  # a saved FJ: logged
        hit = _lookup_outlap(got, "a", "c", "dry", "fl")
        assert hit is not None and hit[0] == 80.0
        # the one lookup: the raw car's own simulated rows, nothing of the pooled car
        assert predict.has_prediction(got, "a", "r", "dry")
        assert not predict.has_prediction(got, "a", "c", "dry")

    def test_a_raw_car_gets_its_own_out_lap_beside_another_raw_cars_logged_one(self) -> None:
        model = _pooled_model()
        model[OUT] = []  # no pooled out-lap at all; "s" has a logged one of its own
        got = srv.serve(model, "a", "r", "dry", _entry(), srv.SHIPPING)
        (row,) = _cell(got, RAW[OUT], "a", "r")
        assert row["source"] == "sim"
        assert _cell(got, RAW[OUT], "a", "s") == _cell(model, RAW[OUT], "a", "s")


class TestWetOutLap:
    def test_a_cell_with_no_out_lap_of_its_condition_no_longer_reads_anothers(self) -> None:
        """#377's emptied cell: the wet cell has no logged wet out-lap and
        the dry one's answered for it; its own simulated out-lap does now."""
        model = _fold_model()
        got = srv.serve(model, "a", "c", "wet", _entry(), srv.SHIPPING)
        hit = _lookup_outlap(got, "a", "c", "wet", "fl")
        assert hit is not None and hit[0] == 95.0 and hit[-1] == "exact"
        (row,) = [r for r in _cell(got, OUT, "a", "c") if r["condition"] == "wet"]
        assert row["source"] == "sim"
        # the dry cell still reads its own logged out-lap: nothing was served there
        hit = _lookup_outlap(got, "a", "c", "dry", "fl")
        assert hit is not None and hit[0] == 80.0


@pytest.fixture(scope="module")
def source() -> pr.SimSource:
    track = _oval_track()
    track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
    table = pace.build_table(_ranged(_model(), oval=(0.80, 0.97)), track)
    return pr.SimSource.of(table.laps_export(), SHARE)


class TestWetFedUse:
    """A wet cell is the wet car run on the track: the table at the wet
    fed use, with no logged wet lap time."""

    RULES = srv.RULES["shipping_unrounded"]

    def test_the_wet_entry_is_the_table_at_the_wet_fed_use(self, source) -> None:
        ones = np.ones(4)
        dry, how = srv.sim_entry(source, ones, "dry", 0.9, self.RULES, 0.6)
        wet, how_wet = srv.sim_entry(source, ones, "wet", 0.9, self.RULES, 0.6)
        assert how == how_wet == srv.SIM and dry is not None and wet is not None
        assert dry.lap_time_s == source.export.lap_time_at(0.9)
        assert wet.lap_time_s == source.export.lap_time_at(0.6) > dry.lap_time_s
        assert (wet.q < dry.q).all()  # the same car at a lower use
        want = source.entry(ones, use=0.6)
        assert want is not None and list(wet.q) == list(want.q)

    def test_no_wet_fed_use_or_no_lap_of_it_no_wet_entry(self, source) -> None:
        ones = np.ones(4)
        got, why = srv.sim_entry(source, ones, "wet", 0.9, self.RULES, None)
        assert got is None and "no wet fed use" in why
        got, why = srv.sim_entry(source, ones, "wet", 0.9, self.RULES, 0.2)  # under the knots
        assert got is None and "outside the pace table" in why

    def test_a_wet_cell_is_served_with_no_logged_wet_lap_time(self, source) -> None:
        model = _fold_model()
        assert not [r for r in model[LAP] if r["condition"] == "wet"]
        got, how = srv.serve_cell(
            model, source, np.ones(4), "b", "c", 0.9, ("dry", "wet"), self.RULES, wet_use=0.6
        )
        assert how == {"dry": srv.SIM, "wet": srv.SIM}
        assert _lookup_lap_time(got, "b", "c", "wet")[0] == source.export.lap_time_at(0.6)
        assert _lookup_lap_time(got, "b", "c", "dry")[0] == source.export.lap_time_at(0.9)
        wet = [r for r in _sims(got, LAP, "b", "c") if r["condition"] == "wet"]
        assert len(wet) == 1  # a simulated lap-time row of the wet's own
        assert _lookup_g2(got, "b", "c", "wet", "fl")[0] < _lookup_g2(got, "b", "c", "dry", "fl")[0]

    def test_without_a_wet_fed_use_the_wet_is_not_served_and_says_why(self, source) -> None:
        model = _fold_model()
        got, how = srv.serve_cell(
            model, source, np.ones(4), "b", "c", 0.9, ("dry", "wet"), self.RULES
        )
        assert how["dry"] == srv.SIM and "no wet fed use" in how["wet"]
        assert [r["condition"] for r in _sims(got, HEAT, "b", "c")] == ["dry"]


@pytest.fixture(scope="module")
def warm() -> pr.SimSource:
    """A table whose export has an out-lap use in the dry and in the wet."""
    track = _oval_track()
    track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
    table = pace.build_table(_ranged(_model(), oval=(0.80, 0.97)), track)
    return pr.SimSource.of(table.laps_export(warm_up={"dry": 0.6, "wet": 0.35}), SHARE)


class TestOutLapUse:
    """#377: what ships drives the out-lap at the cell's out-lap use."""

    UNROUNDED = srv.RULES["shipping_unrounded"]

    def test_the_rules(self) -> None:
        # what the shipped model records of its rules (simulation.rules), as it was
        assert asdict(srv.SHIPPING) == {
            "outlap": "always",
            "outlap_use": "warm_up",
            "rows": "raw",
            "wet_lap_time": "wet_fed",
            "digits": 7,
        }
        assert srv.ServeRules() == srv.SHIPPING
        assert set(srv.RULES) == {"flying_outlap", "shipping_unrounded", "shipping"}
        flying = srv.RULES["flying_outlap"]
        assert (flying.outlap, flying.outlap_use) == (srv.OUTLAP_ALWAYS, srv.OUT_FLYING)
        # nothing else differs from shipping
        assert replace(flying, outlap_use="warm_up") == srv.SHIPPING
        assert replace(srv.RULES["shipping_unrounded"], digits=7) == srv.SHIPPING

    def test_a_rule_that_left_an_entry_to_the_chain_is_refused(self) -> None:
        for retired in ({"outlap": "chain"}, {"outlap": "sim"}, {"rows": "pooled"}):
            with pytest.raises(ValueError, match="retired"):
                replace(srv.SHIPPING, **retired)
        with pytest.raises(ValueError, match="retired"):
            srv.ServeRules(wet_lap_time="fed")
        with pytest.raises(ValueError, match="outlap_use"):
            srv.ServeRules(outlap_use="other")

    def test_each_conditions_out_lap_is_driven_at_its_own_use(self, warm) -> None:
        ones = np.ones(4)
        flying = srv.RULES["flying_outlap"]
        for cond in ("dry", "wet"):
            got, _ = srv.sim_entry(warm, ones, cond, 0.9, self.UNROUNDED, 0.6)
            old, _ = srv.sim_entry(warm, ones, cond, 0.9, replace(flying, digits=None), 0.6)
            assert got is not None and old is not None
            part = warm.warm_up[cond][0]
            assert got.out_s == 20.0 + part and got.out_s > old.out_s
            assert got.lap_time_s == old.lap_time_s and list(got.q) == list(old.q)
        dry, _ = srv.sim_entry(warm, ones, "dry", 0.9, self.UNROUNDED, 0.6)
        wet, _ = srv.sim_entry(warm, ones, "wet", 0.9, self.UNROUNDED, 0.6)
        assert dry is not None and wet is not None and wet.out_s > dry.out_s

    def test_a_cell_without_an_out_lap_use_is_driven_at_the_flying_laps(self, source) -> None:
        ones = np.ones(4)
        got, how = srv.sim_entry(source, ones, "dry", 0.9, self.UNROUNDED, 0.6)
        flying = replace(srv.RULES["flying_outlap"], digits=None)
        old, _ = srv.sim_entry(source, ones, "dry", 0.9, flying, 0.6)
        assert how == srv.SIM and got is not None and old is not None
        assert got.out_s == old.out_s and list(got.out_q) == list(old.out_q)

    def test_served_in_every_cell_whatever_out_lap_is_logged(self, warm) -> None:
        model = _fold_model()  # a logged dry out-lap at "a" (80 s), none at "b"
        for track in ("a", "b"):
            got, how = srv.serve_cell(
                model, warm, np.ones(4), track, "c", 0.9, ("dry", "wet"), self.UNROUNDED,
                wet_use=0.6,
            )  # fmt: skip
            assert how == {"dry": srv.SIM, "wet": srv.SIM}
            for cond in ("dry", "wet"):
                hit = _lookup_outlap(got, track, "c", cond, "fl")
                assert hit is not None and hit[-1] == "exact"
                assert hit[0] == 20.0 + warm.warm_up[cond][0]
                assert sea.answer(got, "outlap", track, "c", cond) == "sim"

    def test_the_rounded_export_keeps_its_out_lap_uses(self, warm) -> None:
        src, _, _ = srv.as_served(warm, 0.9, srv.SHIPPING, 0.6)
        assert sorted(src.warm_up) == ["dry", "wet"]
        assert src.warm_up["dry"][0] == pytest.approx(warm.warm_up["dry"][0], rel=1e-6)


class TestRounding:
    def test_the_shipping_rules_read_the_uses_to_the_exports_digits(self, source) -> None:
        src, use, wet = srv.as_served(source, 0.123456789, srv.SHIPPING, 0.987654321)
        assert (use, wet) == (0.1234568, 0.9876543)
        assert srv.as_served(source, 0.5, srv.SHIPPING)[2] is None


class TestScored:
    """The holdout's scorer reads what is served: a raw car's own row."""

    def test_a_raw_cars_session_is_scored_on_its_served_row(self) -> None:
        from motorsports_data_notebook.tire_model.validate import (
            _score_fold_laps,
            shipped_lap_inputs,
        )
        from tests.tire_model.test_validate import _harness_laps, _harness_model

        prep = _harness_laps()
        prep.flying["raw_car"] = "r"
        model = _harness_model()
        model["car_aliases"] = {"r": "c"}
        entry = pr.Entry(lap_time_s=60.0, q=np.array([8.0] * 4), source="sim")
        calc = _score_fold_laps(prep, model)
        served = srv.serve(model, "t", "r", "dry", entry, srv.SHIPPING)
        shipping = _score_fold_laps(prep, served)
        shipped = _score_fold_laps(prep, served, lap_inputs_fn=shipped_lap_inputs)
        assert (calc["g2_used"] == 4.0).all()  # the logged entry
        assert (shipping["g2_used"] == 8.0).all()  # the raw car's own simulated row
        pd.testing.assert_frame_equal(shipping, shipped)  # the chain and the one lookup agree


class TestBesideTheLoggedRows:
    """Schema §9: a simulated row answers only its own exact condition."""

    def test_a_wet_cell_falls_back_to_the_logged_dry_row_not_the_simulated_one(self) -> None:
        model = _pooled_model()
        before = (
            _lookup_g2(model, "a", "s", "wet", "fl"),
            _lookup_lap_time(model, "a", "s", "wet"),
        )
        got = srv.serve(model, "a", "s", "dry", _entry(), srv.SHIPPING)
        assert _lookup_g2(got, "a", "s", "dry", "fl")[0] == 3.0  # the exact step: simulated
        after = (_lookup_g2(got, "a", "s", "wet", "fl"), _lookup_lap_time(got, "a", "s", "wet"))
        assert after == before  # the wet reads exactly what it read

    def test_the_source_decides_not_the_order(self) -> None:
        model = srv.serve(_pooled_model(), "a", "s", "dry", _entry(), srv.SHIPPING)
        for t in (RAW[HEAT],):
            model[t] = list(reversed(model[t]))
        assert _lookup_g2(model, "a", "s", "dry", "fl")[0] == 3.0
        model[RAW[HEAT]] = sorted(model[RAW[HEAT]], key=lambda r: r.get("source") == "sim")
        assert _lookup_g2(model, "a", "s", "dry", "fl")[0] == 3.0

    def test_the_raw_cars_sim_row_before_its_logged_one_before_the_pooled_rows(self) -> None:
        model = _pooled_model()
        model[HEAT] = model[HEAT] + [
            {**model[HEAT][0], "q_typ_by_corner": dict(zip(TYRES, [9.0] * 4)), "source": "sim"}
        ]
        # a pooled sim row does not beat the raw car's own logged row
        assert _lookup_g2(model, "a", "s", "dry", "fl")[0] == 4.0
        # a raw car with no row of its own reads the pooled sim row before the pooled logged one
        assert _lookup_g2(model, "a", "r", "dry", "fl")[0] == 9.0
