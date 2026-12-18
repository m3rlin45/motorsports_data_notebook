"""Tests for gate F's folds and scores (#208)."""

from __future__ import annotations

import json
import os
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import car_gate as cg
from motorsports_data_notebook.tire_model.lapsim import pace
from motorsports_data_notebook.tire_model.lapsim import pressure as pr
from motorsports_data_notebook.tire_model.lapsim import pressure_gate as pg

from .test_car_gate import _model, _oval_track
from .test_holdout import SHARE
from .test_pace import _ranged
from .test_pressure import TYRES, _fold_model, _laps, _prep


def _production(tmp_path, sessions, trained=None) -> pg.Production:
    frame = pd.DataFrame(sessions)
    frame["pooled"] = frame["car"].replace({"KK-F": "FJ", "KK-SII": "FJ"})
    return pg.Production(
        root=tmp_path,
        sessions=frame,
        raw_laps=pd.DataFrame(),
        trained=set(frame["session_id"]) if trained is None else set(trained),
        conditions={s: c for s, c in zip(frame["session_id"], frame["condition"])},
        targets={},
    )


def _session(sid, car, track, date, condition="dry", status="ok"):
    return {
        "session_id": sid,
        "car": car,
        "track_canonical": track,
        "date": date,
        "condition": condition,
        "status": status,
    }


class TestFolds:
    def test_a_fold_leaves_out_every_session_of_the_pooled_car_at_the_track(self, tmp_path):
        prod = _production(
            tmp_path,
            [
                _session("a", "KK-F", "tsukuba", "d1"),
                _session("b", "KK-SII", "tsukuba", "d1", condition="wet"),
                _session("c", "KK-SII", "tsukuba", "d2", status="error"),
                _session("d", "KK-SII", "suzuka", "d3"),
                _session("e", "Inferno 86", "tsukuba", "d1"),
            ],
        )
        # the sibling, the wet session and the one that cannot be scored all go
        assert pg.cell_sessions(prod, "FJ", "tsukuba") == ["a", "b", "c"]
        assert pg.cell_sessions(prod, "Inferno 86", "tsukuba") == ["e"]

    def test_the_cells_per_raw_car(self, tmp_path):
        prod = _production(
            tmp_path,
            [
                _session("a", "KK-F", "tsukuba", "d1"),
                _session("b", "KK-F", "tsukuba", "d1"),
                _session("c", "KK-F", "tsukuba", "d2", condition="wet"),
                _session("d", "KK-SII", "tsukuba", "d3"),
                _session("e", "KK-SII", "tsukuba", "d4"),
            ],
            trained=["a", "b", "c", "d"],
        )
        got = pg.cell_table(prod).set_index("raw_car")
        assert got.loc["KK-F", "left_out"] == 5 and got.loc["KK-SII", "left_out"] == 5
        assert got.loc["KK-F", "trained"] == 3 and got.loc["KK-F", "dry_sessions"] == 2
        assert got.loc["KK-F", "dry_days"] == 1 and got.loc["KK-F", "wet_sessions"] == 1
        assert got.loc["KK-SII", "trained"] == 1  # "e" does not reach a fit

    def test_a_fold_is_fitted_once(self, tmp_path, monkeypatch):
        from motorsports_data_notebook.tire_model import validate

        fits: list[list[str]] = []

        def fit(root, ids, heat_frame="tyres"):
            fits.append(sorted(ids))
            return {"value": 1.0 / 3.0, "left_out": sorted(ids)}

        monkeypatch.setattr(validate, "_fit_fold", fit)
        monkeypatch.setattr(pg, "_fit_signature", lambda root: "sig")
        monkeypatch.setattr(pg, "_tyres_signature", lambda: "tyres")
        first = pg.fold_model(tmp_path, ["b", "a"], tmp_path / "cache")
        again = pg.fold_model(tmp_path, ["a", "b"], tmp_path / "cache")
        assert fits == [["a", "b"]] and again == first
        assert first["value"] == 1.0 / 3.0  # the numbers come back as they were fitted
        other = pg.fold_model(tmp_path, ["a"], tmp_path / "cache")
        assert other["left_out"] == ["a"] and len(fits) == 2
        # another dataset or another fit's source is another fold
        monkeypatch.setattr(pg, "_fit_signature", lambda root: "changed")
        pg.fold_model(tmp_path, ["a", "b"], tmp_path / "cache")
        assert len(fits) == 3
        files = list((tmp_path / "cache" / "pressure_folds").glob("*.json"))
        assert len(files) == 3 and json.loads(files[0].read_text())
        # without a cache directory nothing is kept
        pg.fold_model(tmp_path, ["a", "b"], None)
        assert len(fits) == 4

    def test_the_fit_signature_follows_the_amedas_cache(self, tmp_path):
        import os

        station = tmp_path / "weather_amedas_10min" / "50136"
        before = pg._fit_signature(tmp_path)
        assert pg._fit_signature(tmp_path) == before
        station.mkdir(parents=True)
        f = station / "2026.parquet"
        f.write_bytes(b"one")
        added = pg._fit_signature(tmp_path)
        assert added != before
        f.write_bytes(b"other")  # a refetched day
        os.utime(f, ns=(1, 1))
        assert pg._fit_signature(tmp_path) not in (before, added)
        assert "../tire_etl/amedas.py" in pg._FIT_SOURCES


class TestFedLaps:
    def _index(self):
        rows = []
        for sid, car, cond, times in (
            ("s1", "KK-F", "dry", [70.0, 61.0, 60.0, 62.0, 90.0]),  # 90 s is over 1.4 × 60 s
            ("s2", "KK-F", "wet", [70.0, 70.0, 70.0]),
            ("s3", "KK-SII", "dry", [60.0, 61.0]),  # two laps: no median to speak of
            ("s4", "KK-SII", "dry", [60.0, 61.0, 62.0, 5.0]),  # a 5 s fragment
        ):
            for k, t in enumerate(times):
                rows.append(
                    {
                        "session_id": sid,
                        "car": car,
                        "date": "2026-01-01",
                        "layout_id": "oval",
                        "condition": cond,
                        "lap_type": "full",
                        "stint_id": 0,
                        "lap_num": k + 1,
                        "lap_time_s": t,
                    }
                )
        rows.append({**rows[0], "lap_type": "out", "lap_num": 0, "lap_time_s": 61.5})
        return pd.DataFrame(rows)

    def test_a_dry_sessions_median_flying_lap(self):
        got = pg.fed_laps(self._index()).set_index("session_id")
        assert list(got.index) == ["s1", "s4"]
        assert got.loc["s1", "lap_time_s"] == 61.5 and got.loc["s1", "laps"] == 4
        assert got.loc["s4", "lap_time_s"] == 61.0 and got.loc["s4", "laps"] == 3

    def test_a_wet_sessions_when_asked(self):
        got = pg.fed_laps(self._index(), "wet").set_index("session_id")
        assert list(got.index) == ["s2"]
        assert got.loc["s2", "lap_time_s"] == 70.0 and got.loc["s2", "laps"] == 3


class TestFedUses:
    """The wet fed use beside the dry one, per raw car."""

    def _fed(self, track, uses):
        from motorsports_data_notebook.tire_model.lapsim import solver as sv
        from .test_car_gate import CAR

        rows = []
        for (raw_car, date), use in uses.items():
            lap = sv.simulate_lap(track, CAR, use)
            rows.append(
                {
                    "raw_car": raw_car,
                    "layout_id": "oval",
                    "date": date,
                    "session_id": f"{raw_car}-{date}-{use}",
                    "lap_time_s": lap.lap_time_s,
                }
            )
        return pd.DataFrame(rows)

    def test_a_raw_cars_wet_sessions_and_its_models_where_it_has_none(self):
        track = _oval_track()
        tracks = {"oval": track}
        dry = self._fed(track, {("a", "d1"): 0.85, ("b", "d1"): 0.9})
        wet = self._fed(track, {("a", "w1"): 0.55, ("a", "w2"): 0.65})
        got = pg.fed_uses(cg.Drive(_model()), tracks, dry, wet)
        assert got["a"]["use"] == pytest.approx(0.85, abs=1e-4)
        assert got["a"]["wet"]["use"] == pytest.approx(0.60, abs=1e-4)
        assert got["a"]["wet"]["layouts"]["oval"]["sessions"] == 2
        # a raw car with no wet session takes its car model's
        assert got["b"]["wet"]["use"] == got["a"]["wet"]["use"]
        assert got["b"]["wet"]["layouts"] == {} and got["b"]["wet"]["from"] == ["a"]

    def test_the_out_lap_use_beside_them_where_its_sessions_are_given(self, monkeypatch):
        track = _oval_track()
        dry = self._fed(track, {("a", "d1"): 0.85, ("b", "d1"): 0.9})
        seen = {}

        def _use(drive, tracks, root, outs):
            seen.update(root=root, sessions=list(outs["session_id"]))
            return {"a": {"dry": {"oval": {"use": 0.7, "sessions": 1}}}}

        monkeypatch.setattr(pg.ol, "outlap_use", _use)
        outs = pd.DataFrame({"session_id": ["s1"], "raw_car": ["a"], "layout_id": ["oval"]})
        drive = cg.Drive(_model())
        got = pg.fed_uses(drive, {"oval": track}, dry, dry.iloc[:0], outs, Path("root"))
        assert seen == {"root": Path("root"), "sessions": ["s1"]}
        assert got["a"]["outlap"] == {"dry": {"oval": {"use": 0.7, "sessions": 1}}}
        assert got["b"]["outlap"] == {}  # a raw car with no out-lap read
        assert "outlap" not in pg.fed_uses(drive, {"oval": track}, dry, dry.iloc[:0])["a"]

    def test_what_is_left_of_a_cars_sessions(self):
        def _frame(rows):
            return pd.DataFrame(rows, columns=["session_id", "car", "layout_id"])

        dry = _frame([("s1", "KK-F", "oval"), ("s2", "KK-F", "oval"), ("s3", "KK-SII", "oval")])
        outs = _frame([("s1", "KK-F", "oval"), ("s2", "KK-F", "oval"), ("s4", "KK-F", "gone")])
        got = pg._fed_left(dry, dry.iloc[:0], outs, "KK-F", {"s1"}, {"oval": None})
        assert list(got[0]["session_id"]) == ["s2"] and got[1].empty
        # the out-laps of the sessions left, at the layouts that have a track
        assert list(got[2]["session_id"]) == ["s2"]

    def test_no_wet_session_no_wet_side(self):
        track = _oval_track()
        dry = self._fed(track, {("a", "d1"): 0.85})
        got = pg.fed_uses(cg.Drive(_model()), {"oval": track}, dry, dry.iloc[:0])
        assert "wet" not in got["a"]
        want = cg.fed_use(_model(), {"oval": track}, dry)
        assert got["a"]["use"] == want["a"]["use"] and got["a"]["layouts"] == want["a"]["layouts"]


def _row(raw_car, date, session, stint, corner, arm, d, form="heat", pick=0, **over):
    return {
        "pooled": "FJ",
        "track": "t",
        "raw_car": raw_car,
        "date": date,
        "session_id": session,
        "stint_id": stint,
        "corner": corner,
        "n": 5,
        "form": form,
        "arm": arm,
        "pick": pick,
        "d_mbar": d,
        "gap": over.pop("gap", 0.0),
        "status": over.pop("status", pr.OK),
        "use": np.nan,
        **over,
    }


class TestScores:
    def _rows(self):
        rows = []
        # three days; another day is 4 mbar off on every one, the simulation 2, 3 and 9
        for date, sim in (("d1", 2.0), ("d2", -3.0), ("d3", 9.0)):
            for pick, off in enumerate((4.0, -6.0, 3.0)):
                rows.append(
                    _row("KK-F", date, f"s-{date}", 0, "fl", "other_day", off, pick=pick, gap=0.01)
                )
            rows.append(_row("KK-F", date, f"s-{date}", 0, "fl", "sim", sim))
        return pd.DataFrame(rows)

    def test_a_stint_is_the_median_over_an_arms_picks(self):
        got = pg.by_stint(self._rows())
        other = got[(got["arm"] == "other_day") & (got["date"] == "d1")].iloc[0]
        assert other["size"] == 4.0 and other["signed"] == 3.0 and other["picks"] == 3
        assert other["gap"] == pytest.approx(0.01)

    def test_a_cell_is_the_median_over_days_and_passes_beside_another_day(self):
        stints = pg.by_stint(self._rows())
        att = pg.attain(stints, "sim").iloc[0]
        assert att["size"] == 3.0 and att["signed"] == 2.0 and att["beside"] == 4.0
        assert att["days"] == 3 and att["scored"] and att["passed"]
        got = pg.tally(pg.attain(stints, "sim"))
        assert got == {
            "passed": 1,
            "scored": 1,
            "whole": 1,
            "groups": 1,
            "size": 3.0,
            "beside": 4.0,
        }

    def test_two_days_are_listed_and_not_scored(self):
        rows = self._rows()
        stints = pg.by_stint(rows[rows["date"] != "d3"])
        att = pg.attain(stints, "sim").iloc[0]
        assert att["days"] == 2 and not att["scored"] and not att["passed"]
        assert pg.tally(pg.attain(stints, "sim"))["scored"] == 0

    def test_a_day_without_a_pair_is_not_counted_for_either(self):
        rows = self._rows()
        lone = _row("KK-F", "d4", "s-d4", 0, "fl", "sim", 50.0)
        stints = pg.by_stint(pd.concat([rows, pd.DataFrame([lone])]))
        att = pg.attain(stints, "sim").iloc[0]
        assert att["days"] == 3 and att["size"] == 3.0  # the fourth day has no other day beside it

    def test_two_arms_are_compared_on_the_stints_both_have(self):
        """The simulation has no entry on the third day (no frame factor
        for that day's kind of source, say): the yardstick beside it is
        then of the first two days alone, not of all three."""
        rows = self._rows()
        rows.loc[rows["arm"] == "other_day", "d_mbar"] *= rows["date"].map(
            {"d1": 1.0, "d2": 1.0, "d3": 10.0}
        )
        rows = rows[~((rows["arm"] == "sim") & (rows["date"] == "d3"))]
        stints = pg.by_stint(rows)
        att = pg.attain(stints, "sim").iloc[0]
        assert att["days"] == 2 and att["beside_days"] == 2
        assert att["beside"] == 4.0  # d3's 40 mbar is not in it
        # the yardstick by itself is still of every day it has
        yard = pg.by_cell(stints)
        assert yard[yard["arm"] == "other_day"]["days"].iloc[0] == 3

    def test_a_lap_with_no_solution_is_a_miss_and_is_kept(self):
        rows = self._rows()
        rows.loc[(rows["arm"] == "sim") & (rows["date"] != "d1"), ["d_mbar", "status"]] = (
            np.nan,
            pr.NO_SOLUTION,
        )
        att = pg.attain(pg.by_stint(rows), "sim").iloc[0]
        assert np.isinf(att["size"]) and att["days"] == 3 and att["flagged"] == 2
        assert att["scored"] and not att["passed"]

    def test_the_four_tyres_of_a_cell_are_one_group(self):
        rows = self._rows()
        rear = rows.assign(corner="rl")
        rear.loc[rear["arm"] == "sim", "d_mbar"] = 20.0
        stints = pg.by_stint(pd.concat([rows, rear], ignore_index=True))
        got = pg.tally(pg.attain(stints, "sim"))
        assert got["passed"] == 1 and got["scored"] == 2
        assert got["whole"] == 0 and got["groups"] == 1

    def test_the_forms_and_the_raw_cars_are_apart(self):
        rows = self._rows()
        chain = rows.assign(form="chain", d_mbar=rows["d_mbar"] * 2.0)
        sibling = rows.assign(raw_car="KK-SII")
        stints = pg.by_stint(pd.concat([rows, chain, sibling], ignore_index=True))
        att = pg.attain(stints, "sim")
        assert len(att) == 3
        assert set(zip(att["raw_car"], att["form"], att["size"])) == {
            ("KK-F", "heat", 3.0),
            ("KK-F", "chain", 6.0),
            ("KK-SII", "heat", 3.0),
        }

    def test_nothing_scored(self):
        empty = pd.DataFrame()
        assert pg.by_stint(empty).empty and pg.by_cell(empty).empty
        assert pg.tally(empty)["scored"] == 0


# ------------------------------------------------- a fold, end to end


def _held(tmp_path, lap_times: dict[str, float]) -> pg.Held:
    """A fold of car "c" at track "new" (the fold model has it at "a" and
    "b"): one session a day, each lapping at its own pace."""
    frames = []
    for k, (date, pace_s) in enumerate(lap_times.items()):
        own = _laps(
            [pace_s + 2.0, pace_s + 1.0, pace_s + 0.5, pace_s, pace_s, pace_s, pace_s],
            session=f"s{k}",
            q=4.0 + 0.2 * k,
        )
        own["track_canonical"] = "new"
        own["t_cum_s"] = own["moving_s"].cumsum()
        for c in TYRES:
            own[f"t_gas_{c}_end"], own[f"tpms_temp_{c}_end"] = 45.0, 45.0
            own[f"t_anchor_{c}"], own[f"p_start_{c}"] = 5.0, 1.5
            own[f"tpms_press_{c}_end"] = 1.7
        own["date"], own["raw_car"], own["layout_id"] = date, "car", "oval"
        frames.append(own)
    full = pd.concat(frames, ignore_index=True)
    prep = _prep(full)
    prep.session_lap_time.update({f"s{k}": t for k, t in enumerate(lap_times.values())})
    raw = full[["session_id", "stint_id", "lap_num", "lap_time_s", "is_outlap"]]
    laps = pr.mark_laps(prep, raw)
    for name in ("date", "raw_car", "layout_id"):
        laps[name] = laps["session_id"].map(
            full.drop_duplicates("session_id").set_index("session_id")[name]
        )
    stints = pr.stints_of(prep, {("c", "DRY"): 1.8})
    entries, days = {}, []
    for sid, own in laps.groupby("session_id", sort=True):
        entries[str(sid)] = pr.day_entry(tmp_path, own, SHARE)
        days.append(
            {
                "session_id": str(sid),
                "raw_car": "car",
                "date": str(own["date"].iloc[0]),
                "layout_id": "oval",
                "powertrain": "engine",
                "source": "imu",
                "lap_time_s": entries[str(sid)].lap_time_s,
                "ordinary_laps": entries[str(sid)].n_laps,
            }
        )
    return pg.Held(
        tmp_path,
        "c",
        "new",
        _fold_model(),
        prep,
        SHARE,
        laps,
        stints,
        pd.DataFrame(days),
        entries,
        3,
    )


def _cell(lap_time_s: float) -> pg.SimCell:
    """The simulated side at "oval": a car whose fed use laps it in about
    ``lap_time_s``, and the same car with less power as the planted one."""
    track = _oval_track()
    track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
    model = _ranged(_model(), oval=(0.5, 1.0))
    table = pace.build_table(model, track)
    use = float(table.use_at(lap_time_s))
    drives = {"sim": cg.Drive(model), "low_power": cg.Drive(model), "other_car": None}
    return pg.SimCell(
        family="car",
        layout_id="oval",
        share=SHARE,
        drives=drives,
        fed={"sim": {"car": {"use": use}}, "low_power": {"car": {"use": use}}},
        factors={"imu": np.array([1.0, 1.01, 1.02, 1.03])},
        factor_laps={"imu": 40},
        neither=False,
        donors={"cars": [], "laps": 0, "days": 0},
        _sim=SimpleNamespace(tracks={"oval": track}),
        _raw_car="car",
    )


@pytest.fixture(scope="module")
def scored(tmp_path_factory):
    tmp = tmp_path_factory.mktemp("fold")
    table = pace.build_table(_ranged(_model(), oval=(0.5, 1.0)), _oval_track())
    mid = float(table.lap_time_s[6])
    times = {"d1": mid, "d2": mid * 1.01, "d3": mid * 0.99, "d4": mid * 1.02}
    held = _held(tmp, times)
    rows, tpms = pg.score_cell(held, {"car": _cell(mid)})
    return held, rows, tpms, mid


class TestAFold:

    def test_every_arm_in_both_forms(self, scored):
        _, rows, _, _ = scored
        heat = set(rows.loc[rows["form"] == "heat", "arm"])
        chain = set(rows.loc[rows["form"] == "chain", "arm"])
        both = {"other_day", "ceiling", "fallback", "heat_up", "heat_down", "sim", "low_power"}
        assert both <= heat and both <= chain
        assert {"sim_direct", "sim_9", "other_layouts"} <= heat
        assert {"lap_up", "lap_down"} <= chain and "lap_up" not in heat
        assert set(rows["n"]) == set(pr.FLYING_LAPS) and set(rows["corner"]) == set(TYRES)
        assert rows["d_mbar"].notna().all()

    def test_another_day_is_three_nearest_sessions_or_every_other_day(self, scored):
        _, rows, _, _ = scored
        d1 = rows[(rows["session_id"] == "s0") & (rows["arm"] == "other_day") & (rows["n"] == 5)]
        assert d1[d1["form"] == "heat"]["pick"].nunique() == 3
        assert d1[d1["form"] == "chain"]["pick"].nunique() == 3
        # at a given lap time the pair's laps are the other day's own, a per cent or two away
        assert d1[d1["form"] == "heat"]["gap"].abs().between(0.005, 0.03).all()

    def test_a_planted_heat_error_is_seen_and_has_its_sign(self, scored):
        _, rows, _, _ = scored
        main = rows[(rows["n"] == 5) & (rows["form"] == "heat")]
        up = main[main["arm"] == "heat_up"]["d_mbar"]
        down = main[main["arm"] == "heat_down"]["d_mbar"]
        # more heat, a hotter tyre, a lower cold pressure for the same hot one
        assert (up < 0).all() and (down > 0).all()
        assert up.abs().median() == pytest.approx(down.abs().median(), rel=0.1)

    def test_the_simulation_supplies_its_own_lap_time_in_the_chain(self, scored):
        _, rows, _, mid = scored
        chain = rows[(rows["form"] == "chain") & (rows["n"] == 5)]
        sim = chain[(chain["arm"] == "sim") & (chain["session_id"] == "s0")]
        assert sim["gap"].abs().max() < 1e-6  # its fed use laps the oval at the day's pace
        up = chain[(chain["arm"] == "lap_up") & (chain["session_id"] == "s0")]
        assert up["gap"].iloc[0] == pytest.approx(np.log(1.0 + pg.LAP_TIME_PLANT), abs=1e-6)
        slow = chain[(chain["arm"] == "sim") & (chain["session_id"] == "s3")]
        assert slow["gap"].iloc[0] == pytest.approx(-np.log(1.02), abs=1e-6)
        assert (rows.loc[rows["arm"] == "sim", "status"] == pr.OK).all()

    def test_the_linear_read_of_the_knots_against_the_tables_own(self, scored):
        _, rows, _, _ = scored
        main = rows[(rows["n"] == 5) & (rows["form"] == "heat")].set_index(
            ["session_id", "stint_id", "corner"]
        )
        knots = main[main["arm"] == "sim"]["d_mbar"]
        direct = main[main["arm"] == "sim_direct"]["d_mbar"]
        assert (knots - direct).abs().max() < 2.0  # mbar

    def test_the_cells_and_the_score(self, scored):
        _, rows, _, _ = scored
        stints = pg.by_stint(rows)
        att = pg.attain(stints[(stints["n"] == 5) & (stints["form"] == "heat")], "sim")
        assert len(att) == 4 and (att["days"] == 4).all() and att["scored"].all()
        assert pg.tally(att)["scored"] == 4

    def test_pressure_against_the_tpms_at_the_fifth_flying_lap(self, scored):
        _, _, tpms, _ = scored
        assert set(tpms["arm"]) == {
            "sim",
            "ceiling",
            "other_layouts",
            "fallback",
            "own_heat",
            "heat_up",
            "heat_down",
        }
        # one row per day and tyre for each arm: the same rows under every entry
        counts = pg.at_lap(tpms).groupby("arm").size()
        assert (counts == 16).all()
        # every scored lap is kept beside: the standing holdout's rows
        assert (tpms.groupby("arm").size() > 16).all() and set(tpms["flying_lap"]) >= {1, 5}
        table = pg.tpms_table(tpms)
        assert set(table.columns) >= {"rows", "mae_mbar", "bias_mbar", "set_aside"}
        assert (table["set_aside"] == 0).all()

    def test_a_seen_cell_is_scored_with_the_fold_models_own_entry(self, tmp_path):
        held = _held(tmp_path, {"d1": 60.0, "d2": 61.0})
        held.track = "a"  # the fold model has an entry there
        held.stints["track_canonical"] = "a"
        held.prep.flying["track_canonical"] = "a"
        rows, tpms = pg.score_cell(held, {}, seen=True)
        # the calculator as it is (the model's own entry), and the yardstick beside it
        assert set(rows["arm"]) == {"entry", "other_day"} and set(rows["form"]) == set(pg.FORMS)
        assert set(tpms["arm"]) == {"entry"}
        chain = rows[(rows["form"] == "chain") & (rows["arm"] == "entry")]
        assert chain["gap"].iloc[0] == pytest.approx(np.log(60.0 / 60.0), abs=1e-9)
        # only the days asked for are scored; the others are there to be paired with
        one, _ = pg.score_cell(held, {}, seen=True, sessions={"s1"})
        assert set(one["session_id"]) == {"s1"} and (one["arm"] == "other_day").any()


class TestWetDays:
    def test_a_wet_day_is_set_against_a_run_of_the_same_day(self, tmp_path):
        held = _held(tmp_path, {"d1": 70.0, "d2": 71.0})
        # a second session on the first day, and every session wet
        twin = _held(tmp_path, {"d1": 70.5})
        for frame in (twin.laps, twin.stints):
            frame["session_id"] = "s9"
        twin.days["session_id"] = "s9"
        held.laps = pd.concat([held.laps, twin.laps], ignore_index=True)
        held.stints = pd.concat([held.stints, twin.stints], ignore_index=True)
        held.days = pd.concat([held.days, twin.days], ignore_index=True)
        held.entries["s9"] = twin.entries["s0"]
        held.days["condition"] = "wet"
        held.laps["condition"] = "wet"
        held.stints["condition"] = "wet"
        rows, tpms = pg.score_cell(held, {"car": _cell(70.0)}, wet=True)
        assert tpms.empty and set(rows["form"]) == {"heat"}
        pairs = rows[rows["arm"] == "other_day"]
        # only the two sessions of d1 have a run of the same day beside them
        assert set(pairs["session_id"]) == {"s0", "s9"}
        assert {"sim", "fallback", "heat_up", "heat_down"} <= set(rows["arm"])
        sim = rows[(rows["arm"] == "sim") & (rows["session_id"] == "s1")]
        assert sim["use"].between(0.4, 1.0).all()  # the dry table read at the wet lap time
        att = pg.attain(pg.by_stint(rows[rows["n"] == 5]), "sim")
        assert (att["days"] == 1).all() and not att["scored"].any()


class TestPooling:
    def test_weights_are_usable_laps_in_the_folds_fit(self, tmp_path):
        prod = _production(
            tmp_path,
            [
                _session("a", "KK-F", "tsukuba", "d1"),
                _session("b", "KK-SII", "tsukuba", "d1"),
                _session("c", "KK-SII", "suzuka", "d2"),
                _session("d", "KK-F", "fuji", "d3"),
                _session("e", "Inferno 86", "fuji", "d3"),
            ],
        )
        prod.raw_laps = pd.DataFrame(
            {
                "session_id": ["a"] * 5 + ["b"] * 4 + ["c"] * 6 + ["d"] * 3 + ["e"] * 9,
                "tire_usable": [True] * 26 + [False],
            }
        )
        # with Tsukuba left out the pooled car's fit has the KK-SII's Suzuka and the KK-F's Fuji
        assert pg.pool_weights(prod, "FJ", ["a", "b"]) == {"KK-F": 3.0, "KK-SII": 6.0}
        assert pg.pool_weights(prod, "Inferno 86", []) == {"Inferno 86": 8.0}

    def test_the_pooled_simulated_entry_of_two_raw_cars(self):
        table = pace.build_table(_ranged(_model(), oval=(0.5, 1.0)), _oval_track())
        t_fast, t_slow = float(table.lap_time_s[8]), float(table.lap_time_s[6])
        fast, slow = _cell(t_fast), _cell(t_slow)
        for cell, raw in ((fast, "one"), (slow, "two")):
            cell.fed = {"sim": {raw: cell.fed["sim"]["car"]}}
        day = {
            "session_id": "s0",
            "raw_car": "one",
            "date": "d1",
            "powertrain": "engine",
            "source": "imu",
            "lap_time_s": t_fast,
        }
        got = pg.pooled_sim_arms({"one": fast, "two": slow}, {"one": 1.0, "two": 1.0}, day)
        assert [a["form"] for a in got] == ["heat", "chain"]
        chain = got[1]["entry"]
        # the reference lap time is between the two cars' own
        assert chain.lap_time_s == pytest.approx(np.sqrt(t_fast * t_slow), rel=1e-6)
        assert chain.source == "sim_pooled" and len(chain.curve_t) == len(pg.POOL_GRID)
        # the day's own raw car alone under the name: the pooled entry is its own
        assert pg.pooled_sim_arms({"one": fast}, {"one": 1.0}, day) == []
        # another raw car alone in the fit: the day is read through that car's entry
        other = pg.pooled_sim_arms({"one": fast, "two": slow}, {"two": 1.0}, day)
        assert other[1]["entry"].lap_time_s == pytest.approx(t_slow, rel=1e-6)
        # a raw car without a fed use has no part: what is left is the day's own car's
        slow.fed = {"sim": {}}
        assert pg.pooled_sim_arms({"one": fast, "two": slow}, {"one": 1.0, "two": 1.0}, day) == []


class TestFirstVisits:
    def test_a_cells_first_day_with_history_elsewhere_before_it(self, tmp_path):
        prod = _production(
            tmp_path,
            [
                _session("a", "KK-SII", "tsukuba", "2026-01-01"),
                _session("b", "KK-SII", "suzuka", "2026-02-01"),
                _session("c", "KK-SII", "suzuka", "2026-03-01"),
            ],
        )
        days = pd.DataFrame(
            {
                "pooled": ["FJ", "FJ", "FJ"],
                "track": ["tsukuba", "suzuka", "suzuka"],
                "date": ["2026-01-01", "2026-02-01", "2026-03-01"],
            }
        )
        # Suzuka was first run after Tsukuba; Tsukuba had nothing before it
        assert pg.first_visits(prod, days) == [("FJ", "suzuka", "2026-02-01")]
        assert pg.first_visits(prod, days.iloc[:0]) == []


class TestHoldoutOnSimulatedHeat:
    """The calculator's own measure (MAE over folds of held-out sessions);
    of two arms set side by side (the served arm and another run's, say),
    on the rows both have."""

    def _rows(self):
        rows = []
        for sid, car, calc, sim in (("s1", "FJ", 0.03, 0.02), ("s2", "FJ", -0.01, -0.04)):
            for lap in (1, 2):
                for corner in ("fl", "rr"):
                    for arm, resid in (("served", calc), ("sim", sim)):
                        rows.append(
                            {
                                "session_id": sid,
                                "car": car,
                                "condition": "dry",
                                "lap_num": lap,
                                "corner": corner,
                                "fold": 0,
                                "arm": arm,
                                "resid_bar": resid,
                            }
                        )
        # a session the other arm has no entry for is in neither side's figures
        rows.append({**rows[0], "session_id": "s3", "arm": "served", "resid_bar": 0.5})
        return pd.DataFrame(rows)

    def test_mae_and_bias_per_tyre_on_the_rows_both_have(self):
        arms = ("served", "sim")
        got = pg.mae_table(self._rows(), ["car"], arms).set_index("tyre")
        assert got.loc["all", "rows"] == 8
        assert got.loc["all", "served_mae"] == pytest.approx(0.02)
        assert got.loc["all", "sim_mae"] == pytest.approx(0.03)
        assert got.loc["fl", "served_bias"] == pytest.approx(0.01)
        assert got.loc["fl", "sim_bias"] == pytest.approx(-0.01)
        pooled = pg.mae_table(self._rows(), [], arms)
        assert set(pooled["tyre"]) == {"fl", "rr", "all"}
        # an arm with no rows: nothing to set beside the others
        assert pg.mae_table(self._rows(), [], ("served", "direct")).empty
        # the holdout's one arm alone: every row of it
        alone = pg.mae_table(self._rows(), [], pg.HOLDOUT_ARMS).set_index("tyre")
        assert alone.loc["all", "rows"] == 9

    def test_the_difference_session_by_session(self):
        got = pg.paired_by_session(self._rows(), "sim", base="served")
        # the simulation is 10 mbar nearer on one session and 30 further on the other
        assert got["sessions"] == 2 and got["nearer"] == 1
        assert got["mean"] == pytest.approx(0.01) and got["se"] == pytest.approx(0.02)


class TestHoldoutByPace:
    def test_a_cells_fastest_sessions_and_how_far_under_the_rest_they_are(self, tmp_path):
        sessions, laps = [], []
        for k in range(12):
            sid = f"s{k:02d}"
            sessions.append(_session(sid, "KK-SII", "tsukuba", f"2026-01-{k + 1:02d}"))
            for lap in range(4):
                t = 60.0 + k + 0.1 * lap
                laps.append(
                    {
                        "session_id": sid,
                        "lap_num": lap + 1,
                        "tire_usable": True,
                        "is_outlap": False,
                        "on_track_s": t,
                        "lap_time_s": t,
                    }
                )
        sessions.append(_session("few", "KK-F", "tsukuba", "2026-02-01"))
        prod = _production(tmp_path, sessions)
        prod.raw_laps = pd.DataFrame(laps)
        folds, margins = pg.fastest_sessions(prod, 0.25, min_sessions=10)
        # the fastest quarter of the one cell with ten dry sessions
        assert folds == [("KK-SII at tsukuba", ["s00", "s01", "s02"])]
        fastest = margins.set_index("session_id").loc["s00"]
        assert fastest["sessions_left"] == 9 and fastest["under_typed"] < 0
        # under the fastest typed lap time left, and under every single lap left
        assert fastest["under_typed"] == pytest.approx(np.log(60.075 / 63.075))
        assert fastest["under_lap"] == pytest.approx(np.log(60.075 / 63.0))


class TestSplitPooling:
    def test_raw_cars_fitted_as_a_pooled_car_of_their_own(self):
        from motorsports_data_notebook.tire_model import heat_input, warmup_table

        before, facts = dict(warmup_table.CAR_FIT_ALIASES), dict(heat_input.CAR_FACTS)
        try:
            got = pg.split_pooling(("KK-F", "KK-F-V2"))
            assert got == {"KK-F-V2": "KK-F", "KK-SII": "FJ"}
            assert warmup_table.CAR_FIT_ALIASES == got  # the one dict every module reads
            assert heat_input.CAR_FACTS["KK-F"] == facts["FJ"]  # the facts of the car it leaves
            assert pg.split_pooling(()) == got  # nothing asked: the pooling in force
        finally:
            warmup_table.CAR_FIT_ALIASES.clear()
            warmup_table.CAR_FIT_ALIASES.update(before)
            heat_input.CAR_FACTS.clear()
            heat_input.CAR_FACTS.update(facts)


class TestRedoingTheComparisons:
    def _rows(self, shift=0.0, older=False):
        """The served arm's rows; ``older``: a run saved before the holdout
        scored the shipped model alone, with a calculator arm beside it."""
        rows = []
        arms = (("calculator", 0.03),) if older else ()
        for sid, car, under_typed, under_lap in (
            ("s1", "KK-F", -0.035, -0.01),
            ("s2", "KK-F", -0.01, 0.004),
            ("s3", "KK-SII", -0.025, -0.002),
        ):
            for lap in (1, 2):
                for arm, resid in (*arms, ("served", 0.02 + shift)):
                    rows.append(
                        {
                            "session_id": sid,
                            "raw_car": car,
                            "car": "FJ",
                            "track": "tsukuba",
                            "condition": "dry",
                            "lap_num": lap,
                            "corner": "fl",
                            "fold": 0,
                            "arm": arm,
                            "resid_bar": resid,
                            "under_typed": under_typed,
                            "under_lap": under_lap,
                        }
                    )
        return pd.DataFrame(rows)

    def test_a_pace_holdout_by_how_far_under_the_training_pace(self):
        got = pg.by_margin(self._rows())
        whole = got[got["cell"] == "every cell"].set_index("sessions_of")
        assert whole.loc["every held-out session", "sessions"] == 3
        assert whole.loc["under every lap left in training", "sessions"] == 2
        assert whole.loc["more than 2 % under the training pace", "sessions"] == 2
        assert whole.loc["more than 3 % under the training pace", "sessions"] == 1
        assert whole.loc["every held-out session", "served_mae"] == pytest.approx(0.02)
        assert whole.loc["every held-out session", "served_bias"] == pytest.approx(0.02)
        assert not [c for c in got.columns if "_less_" in c]  # no arm to set it against
        # every session is also given per cell
        assert set(got["cell"]) == {"every cell", "KK-F at tsukuba", "KK-SII at tsukuba"}

    def test_two_runs_of_the_holdout_row_for_row(self):
        a, b = self._rows(older=True), self._rows(shift=0.01)
        rep = pg.compare_holdouts(a, b, ("pooled", "split"))
        text = rep.to_markdown()
        assert "served 0.0200 → 0.0300 bar" in text
        assert "calculator" not in text  # an older run's other arms are not compared
        assert "| KK-F | all | 2 | 2 | 10.00 |" in text  # 10 mbar worse on both its sessions
        assert "per session +10.00 ± 0.00 (session) / 0.00 (date) mbar" in text
        empty = pg.compare_holdouts(a, b.assign(fold=9), ("pooled", "split"))
        assert not empty.passed


def test_two_runs_compared_session_by_session_with_the_dates_together() -> None:
    def run(change: dict[str, float]) -> pd.DataFrame:
        return pd.DataFrame(
            {
                "session_id": sid,
                "lap_num": 1,
                "corner": "fl",
                "fold": 0,
                "arm": "served",
                "raw_car": "KK-F",
                "condition": "dry",
                "resid_bar": 0.02 + dv,
            }
            for sid, dv in change.items()
        )

    # b less a: +10, +30 and -10 mbar; the first two sessions on one date
    before = run({"2026-01-01_a": 0.0, "2026-01-01_b": 0.0, "2026-01-02_a": 0.0})
    after = run({"2026-01-01_a": 0.01, "2026-01-01_b": 0.03, "2026-01-02_a": -0.01})
    rep = pg.compare_holdouts(before, after, ("before", "after"))
    item = rep.items[0]
    # se by session: sd 20 / sqrt(3); by date: sums +20 and -20, sqrt(2 / 1 * 800) / 3
    assert (
        f"per session +10.00 ± {20 / np.sqrt(3):.2f} (session) / {40 / 3:.2f} (date)"
        in item.measured
    )
    assert "nearer the TPMS on 1 of 3 sessions (2 dates)" in item.measured
    assert "| every car | all | 3 | 2 | 10.00 |" in rep.to_markdown()


# ------------------------------------------------------------ draws of the folds


def test_clustered_standard_error_by_hand() -> None:
    values = pd.Series([1.0, 2.0, 3.0, 4.0])
    # one value a cluster: sd / sqrt(n)
    alone = pg._clustered_se(values, pd.Series(["a", "b", "c", "d"]))
    assert alone == pytest.approx(np.std(values, ddof=1) / 2.0)
    # two clusters: sums of the deviations -2 and +2, sqrt(2 / 1 * 8) / 4 = 1
    assert pg._clustered_se(values, pd.Series(["a", "a", "b", "b"])) == pytest.approx(1.0)
    assert np.isnan(pg._clustered_se(values, pd.Series(["a"] * 4)))


def test_a_run_s_tag_tells_its_options_apart() -> None:
    options, tag = pg.holdout_options()
    assert tag == ""  # the plain standing run keeps its file names
    assert options["draws"] == [[0, 2]] and options["arms"] == ["served"]
    assert pg.holdout_options(split=("KK-F", "KK-F-V2"))[1] == "__split-KK-F+KK-F-V2"
    assert pg.holdout_options(fastest=0.25)[1] == "__fast25"
    assert pg.holdout_options(heat_frame="sensor")[1] == "__sensor"
    assert pg.holdout_options(leaks=("tracks",))[1] == "__leak-tracks"
    # the defaults given are the plain run
    assert pg.holdout_options(n_folds=20, n_per_bucket=2, min_bucket_size=10)[1] == ""
    assert pg.holdout_options(draws=((0, 2),))[1] == ""
    draws = tuple(pg.holdout_draws(["16", "6:3"], 2))
    tags = {
        pg.holdout_options(draws=draws)[1],
        pg.holdout_options(draws=tuple(pg.holdout_draws(["16"], 2)))[1],
        pg.holdout_options(n_folds=10)[1],
        pg.holdout_options(n_per_bucket=3)[1],
        pg.holdout_options(min_bucket_size=8)[1],
        pg.holdout_options(split=("KK-F", "KK-F-V3"))[1],
        pg.holdout_options(fastest=0.25)[1],
        pg.holdout_options(heat_frame="sensor")[1],
        pg.holdout_options(leaks=("tracks",))[1],
        pg.holdout_options(leaks=("tracks", "cars"))[1],
        "",
    }
    assert len(tags) == 11  # every one its own files
    assert pg.holdout_options(draws=draws)[1].startswith("__draws__")


def test_the_rows_and_report_carry_the_run_s_options(tmp_path: Path) -> None:
    import pyarrow.parquet as pq

    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport, write_report

    options, tag = pg.holdout_options(n_folds=3)
    pg._save_with_options(_draw_rows(), tmp_path / f"holdout_rows{tag}.parquet", options)
    meta = pq.read_schema(tmp_path / f"holdout_rows{tag}.parquet").metadata
    assert json.loads(meta[b"holdout.options"]) == options
    rep = GateReport("FH", "test", tag=tag)
    assert write_report(rep, tmp_path).name == f"FH_pressure_holdout{tag}.md"
    assert write_report(GateReport("FH", "test"), tmp_path).name == "FH_pressure_holdout.md"


def test_a_run_of_draws_does_not_pair_with_a_standing_one() -> None:
    drawn = _draw_rows()
    standing = drawn[drawn["draw"] == 0].drop(columns=["draw", "seed", "n_per_bucket"])
    for a, b in ((drawn, standing), (standing, drawn)):
        with pytest.raises(ValueError, match="several draws"):
            pg.compare_holdouts(a.assign(raw_car="x"), b.assign(raw_car="x"), ("a", "b"))
    assert pg.compare_holdouts(drawn.assign(raw_car="x"), drawn.assign(raw_car="x"), ("a", "b"))


def test_holdout_draws_reads_counts_and_bucket_sizes() -> None:
    assert pg.holdout_draws([], 2) == [(0, 2)]
    assert pg.holdout_draws(["3"], 2) == [(0, 2), (1, 2), (2, 2)]
    got = pg.holdout_draws(["16", "6:3"], 2)
    assert got == [(s, 2) for s in range(16)] + [(s, 3) for s in range(6)]
    for bad in ("0", "x", "2:0", "2:y"):
        with pytest.raises(ValueError):
            pg.holdout_draws([bad], 2)


def _draw_rows() -> pd.DataFrame:
    """Three draws of one scheme (2 per bucket) and one of another (3), the
    same two sessions (dry ``d``, wet ``w``) in each, two rows a session;
    |resid| in mbar chosen so that every figure is easy by hand."""
    ae = {  # draw -> (d rows, w rows), mbar
        0: ((10.0, 20.0), (30.0, 50.0)),
        1: ((12.0, 22.0), (36.0, 56.0)),
        2: ((14.0, 18.0), (28.0, 44.0)),
        3: ((10.0, 10.0), (40.0, 40.0)),
    }
    rows = []
    for draw, per in ae.items():
        seed, size = (draw, 2) if draw < 3 else (0, 3)
        for sid, cond, vals in (("d", "dry", per[0]), ("w", "wet", per[1])):
            for lap, v in enumerate(vals):
                sign = -1.0 if lap else 1.0
                rows.append(
                    {
                        "session_id": sid,
                        "lap_num": lap,
                        "corner": "fl",
                        "fold": 0 if sid == "d" else 1,
                        "draw": draw,
                        "seed": seed,
                        "n_per_bucket": size,
                        "condition": cond,
                        "arm": "served",
                        "resid_bar": sign * v / 1000.0,
                    }
                )
    return pd.DataFrame(rows)


def test_noise_floor_by_hand() -> None:
    floor = pg.noise_floor(_draw_rows())
    draws = floor["draws"].set_index("draw")
    # draw 0: dry 15, wet 40, all four rows 27.5; bias of +10 -20 +30 -50 = -7.5
    assert draws.loc[0, ["total", "dry", "wet", "bias"]].tolist() == pytest.approx(
        [27.5, 15.0, 40.0, -7.5]
    )
    assert draws.loc[1, ["total", "dry", "wet"]].tolist() == pytest.approx([31.5, 17.0, 46.0])
    assert draws.loc[2, ["total", "dry", "wet"]].tolist() == pytest.approx([26.0, 16.0, 36.0])
    assert draws.loc[0, ["folds", "sessions", "rows", "n_per_bucket"]].tolist() == [2, 2, 4, 2]
    schemes = floor["schemes"].set_index(["n_per_bucket", "measure"])
    two = schemes.loc[(2, "total")]
    assert two["draws"] == 3
    assert [two["mean"], two["min"], two["max"]] == pytest.approx([85.0 / 3, 26.0, 31.5])
    assert two["sd"] == pytest.approx(np.std([27.5, 31.5, 26.0], ddof=1))
    assert schemes.loc[(2, "wet"), "sd"] == pytest.approx(np.std([40.0, 46.0, 36.0], ddof=1))
    assert np.isnan(schemes.loc[(3, "total"), "sd"])  # one draw: no spread
    null = floor["null"].set_index(["n_per_bucket", "sessions_of"])
    # per-session MAE: d 15, 17, 16; w 40, 46, 36. Pairs (0,1), (0,2), (1,2):
    # every session (2+6)/2 = 4, (1-4)/2 = -1.5, (-1-10)/2 = -5.5
    every = null.loc[(2, "every session")]
    assert every["pairs"] == 3 and every["sessions"] == 2
    assert every["sd"] == pytest.approx(np.std([4.0, -1.5, -5.5], ddof=1))
    # pairs (0,1), (0,2), (1,2) of the dry session: 2, 1, -1
    assert null.loc[(2, "dry"), "sd"] == pytest.approx(np.std([2.0, 1.0, -1.0], ddof=1))
    # the pairs share their draws: no tail of them is quoted as if they were independent
    assert not {"p95_abs", "max_abs"} & set(floor["null"].columns)
    sessions = floor["sessions"].set_index(["n_per_bucket", "condition"])
    assert sessions.loc[(2, "dry"), "sd_median"] == pytest.approx(1.0)  # sd of 15, 17, 16
    assert sessions.loc[(2, "wet"), "sd_max"] == pytest.approx(np.std([40, 46, 36], ddof=1))
    assert sessions.loc[(2, "wet"), "mae_median"] == pytest.approx(122.0 / 3)


def test_noise_floor_in_the_report_and_draws_kept_apart() -> None:
    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

    rows = _draw_rows()
    rep = GateReport("FH_draws", "test")
    pg.report_noise_floor(rep, rows)
    assert len(rep.items) == 1 and "served, 2 per bucket, 3 draws" in rep.items[0].measured
    # the same lap of two draws is two rows, not one
    assert len(pg._common(rows, ("served",))) == len(rows)
    assert pg.mae_table(rows, [], ("served",)).iloc[-1]["rows"] == len(rows)


def test_noise_floor_per_arm_and_no_arm_less_another() -> None:
    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

    served = _draw_rows()
    # another arm (an older run's, say): every |resid| 2 mbar above on dry rows, 4 below on wet
    other = served.assign(
        arm="other",
        resid_bar=np.sign(served["resid_bar"])
        * (served["resid_bar"].abs() + np.where(served["condition"] == "dry", 0.002, -0.004)),
    )
    rows = pd.concat([served, other], ignore_index=True)
    floor = pg.noise_floor(rows, ("served", "other"))
    draws = floor["draws"].set_index(["arm", "draw"])
    assert draws.loc[("other", 0), ["total", "dry", "wet"]].tolist() == pytest.approx(
        [26.5, 17.0, 36.0]
    )
    assert draws.loc[("served", 0), ["total", "dry", "wet"]].tolist() == pytest.approx(
        [27.5, 15.0, 40.0]
    )
    # the holdout scores one arm: no arm is set against a calculator
    assert set(floor) == {"draws", "schemes", "null", "sessions", "coverage"}
    assert set(floor["schemes"]["arm"]) == {"served", "other"}
    # the served arm's floor is the same whatever is beside it
    alone = pg.noise_floor(served)
    pd.testing.assert_frame_equal(
        floor["schemes"][floor["schemes"]["arm"] == "served"].reset_index(drop=True),
        alone["schemes"],
    )
    rep = GateReport("FH_draws", "test")
    pg.report_noise_floor(rep, rows, ("served", "other"))
    text = rep.items[0].measured
    assert "served, 2 per bucket" in text and "other, 2 per bucket" in text
    assert " - " not in text and "calculator" not in rep.items[0].detail


def test_workers_read_the_simulation_one_process_loaded(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """``_sim_job`` loads the simulation's side once and writes it whole;
    a worker given its path reads that object and loads nothing itself."""
    loads: list[str] = []

    def fake_sim(root, **kwargs):  # type: ignore[no-untyped-def]
        loads.append(str(root))
        return {"tables": np.arange(5.0), "root": str(root)}

    monkeypatch.setattr(pg, "load_sim", fake_sim)
    monkeypatch.setattr(pg, "load_production", lambda root: "prod")
    monkeypatch.setattr(pg, "_WORKER", {})
    path = str(pg._sim_job((tmp_path, None, None, None, (), "tyres", str(tmp_path / "sim.pickle"))))
    assert loads == [str(tmp_path)] and list(tmp_path.iterdir()) == [tmp_path / "sim.pickle"]
    state = pg._worker(tmp_path, None, None, None, (), "tyres", True, path)
    assert loads == [str(tmp_path)]  # not loaded again
    assert np.array_equal(state["sim"]["tables"], np.arange(5.0))
    assert state["prod"] == "prod" and state["memo"] == {} and state["traces"] == {}


def test_a_draw_asked_twice_and_what_is_the_standing_holdout() -> None:
    with pytest.raises(ValueError, match="twice"):
        pg.holdout_draws(["2", "2"], 2)
    with pytest.raises(ValueError, match="twice"):
        pg.holdout_draws(["1:3", "2:3"], 2)
    assert pg.holdout_draws(["2", "2:3"], 2) == [(0, 2), (1, 2), (0, 3), (1, 3)]
    assert pg.is_standing(((0, 2),), 2)
    assert not pg.is_standing(((0, 3),), 2)  # --draws 1:3 at the default 2
    assert not pg.is_standing(((1, 2),), 2)
    assert not pg.is_standing(((0, 2), (1, 2)), 2)


def test_the_floor_is_on_the_sessions_of_every_draw_and_each_arm_on_its_own() -> None:
    calc = _draw_rows()
    calc = calc[calc["n_per_bucket"] == 2]
    # a third session scored by draw 0 only: left out of the floor, and counted
    extra = calc[(calc["draw"] == 0) & (calc["session_id"] == "d")].assign(
        session_id="e", resid_bar=0.5
    )
    calc = pd.concat([calc, extra], ignore_index=True)
    # the other arm has no rows for the wet session in draw 1: the served floor
    # does not move, the other's leaves the wet session out
    other = calc[~((calc["draw"] == 1) & (calc["session_id"] == "w"))].assign(arm="other")
    rows = pd.concat([calc, other], ignore_index=True)
    floor = pg.noise_floor(rows, ("served", "other"))
    alone = pg.noise_floor(_draw_rows()[lambda x: x["n_per_bucket"] == 2])
    draws = floor["draws"].set_index(["arm", "draw"])
    mine = alone["draws"].set_index(["arm", "draw"])
    for d in (0, 1, 2):
        assert draws.loc[("served", d), "total"] == pytest.approx(mine.loc[("served", d), "total"])
    assert draws.loc[("other", 0), "total"] == pytest.approx(15.0)  # the dry session only
    cover = floor["coverage"].set_index("arm")
    assert cover.loc["served", ["sessions_some_draw", "left_out"]].tolist() == [3, 1]
    assert cover.loc["other", ["sessions_some_draw", "left_out"]].tolist() == [3, 2]
    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

    rep = GateReport("FH_draws", "test")
    pg.report_noise_floor(rep, rows, ("served", "other"))
    assert "do not all score the same sessions" in rep.items[0].measured


def test_a_failure_in_the_parent_stops_the_run_at_once(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """The labels failing while the workers fit: the error is raised at once
    and the fits queued behind are cancelled, not run first."""
    import time

    def broken() -> dict[str, str]:
        raise RuntimeError("labels failed")

    monkeypatch.setattr(pg, "_sim_job", _sim_nothing)
    t0 = time.monotonic()
    with pytest.raises(RuntimeError, match="labels failed"):
        pg._run_folds(
            [[f"s{k}"] for k in range(200)],
            broken,
            root=tmp_path,
            cache_dir=None,
            tracks_dir=None,
            folds_dir=None,
            split=(),
            heat_frame="sensor",
            workers=2,
            ground_dir=tmp_path / "gsi",
        )
    assert time.monotonic() - t0 < 120


def test_a_strict_run_has_banked_fold_tracks_or_stops(tmp_path: Path) -> None:
    """Without the ground elevation tiles a fold's own tracks would be flat
    beside the banked committed ones: a strict run stops before it starts."""
    with pytest.raises(ValueError, match="ground_dir"):
        pg._run_folds(
            [["s0"]],
            dict,
            root=tmp_path,
            cache_dir=None,
            tracks_dir=None,
            folds_dir=None,
            split=(),
            heat_frame="tyres",
            workers=1,
        )


def test_a_strict_run_refuses_the_sensor_frame(tmp_path: Path) -> None:
    """The sensor frame's factors are read off laps laid on the committed
    tracks: a strict run in it stops; with ``tracks`` leaked it is a
    measurement and goes on (here to the missing dataset)."""
    with pytest.raises(ValueError, match="tyres' frame"):
        pg.check_pressure_holdout(tmp_path, heat_frame="sensor", workers=1)
    with pytest.raises(Exception) as got:
        pg.check_pressure_holdout(tmp_path, heat_frame="sensor", workers=1, leaks=("tracks",))
    assert "tyres' frame" not in str(got.value)


def test_a_fold_runs_its_linear_algebra_on_one_thread() -> None:
    """What a fold's fit and scoring run in: BLAS on one thread, so that a
    fold's numbers do not move with the run's workers or the machine."""
    from threadpoolctl import threadpool_info  # type: ignore[import-untyped]

    with pg.one_blas_thread():
        blas = [i for i in threadpool_info() if i["user_api"] == "blas"]
        assert blas and all(i["num_threads"] == 1 for i in blas)


def _index_of(sessions: list[tuple[str, str, str]]) -> pd.DataFrame:
    """A lap index of four build laps a session: ``(session, car, layout)``."""
    rows = []
    for sid, car, layout in sessions:
        for lap in range(1, 5):
            rows.append(
                {
                    "session_id": sid,
                    "car": car,
                    "date": "2026-0" + sid[-1] + "-01",
                    "layout_id": layout,
                    "logger_id": "x",
                    "lap_num": lap,
                    "stint_id": 1,
                    "lap_time_s": 100.0 + lap,
                    "lap_type": "full",
                    "condition": "dry",
                    "clean": True,
                    "in_build": lap != 4,
                    "in_build_wet": False,
                }
            )
    return pd.DataFrame(rows)


def _session_tables(sig, sid: str, track, grp: pd.DataFrame) -> dict:
    """A session's sample tables as :func:`.samples.tables_on` gives them:
    numbers of the session and its track alone."""
    rng = np.random.default_rng([int(sid[1:]), int(track.n)])
    laps = pd.DataFrame({"session_id": sid, "basis": grp["basis"].to_numpy()})
    laps["lap_num"] = grp["lap_num"].to_numpy()
    out = {name: laps.assign(x=rng.normal(size=len(laps))) for name in pg.smp.TABLE_NAMES}
    out["sessions"] = pd.DataFrame({"session_id": [sid], "n_laps": [len(grp)]})
    out["speed_laps"] = laps.copy()
    out["speed"] = rng.normal(size=(len(laps), track.n))
    out["lateral"] = rng.normal(size=(len(laps), track.n))
    return out


def test_a_fold_lays_only_the_cars_it_drives_and_theirs_are_the_same(monkeypatch) -> None:
    """``fold_sim(families=...)`` lays again only the sessions of the cars the
    fold drives; what those cars read of its tables (their own rows, their
    speed and lateral traces) is what the fold laying every car gives."""
    sessions = [
        ("s1", "KK-F", "a"),
        ("s2", "Inferno 86", "a"),
        ("s3", "KK-F-V2", "a"),
        ("s4", "Inferno 86", "b"),
        ("s5", "KK-SII", "a"),
        ("s6", "KK-F", "b"),
        ("s7", "Inferno 86", "a"),
        ("s8", "Inferno 86", "c"),
    ]
    index = _index_of(sessions)
    committed = {k: SimpleNamespace(n=n) for k, n in (("a", 7), ("b", 5), ("c", 4))}

    def clean_index(root, cache_dir=None, without=()):
        return index[~index["session_id"].isin(set(without))].reset_index(drop=True)

    laid: list[str] = []

    def tables_on(sig, sid, track, grp):
        laid.append(sid)
        return _session_tables(sig, sid, track, grp)

    monkeypatch.setattr(pg.geo, "clean_lap_index", clean_index)
    monkeypatch.setattr(pg.smp, "tables_on", tables_on)
    rows = pg.smp.build_laps(index)
    base = pg.cm.as_families(
        pg.smp.assemble_tables(
            rows,
            lambda sid, grp: _session_tables(None, sid, committed[grp.iloc[0]["layout_id"]], grp),
        )
    )
    sim = SimpleNamespace(root=Path("."), cache_dir=None, tracks=committed, tables=base)
    signals = SimpleNamespace(get=lambda sid, layout, clean: object())
    held = {"s7"}
    fold_tracks = {"a": SimpleNamespace(n=9), "b": SimpleNamespace(n=6)}
    every = pg.fold_sim(sim, held, fold_tracks, signals)  # type: ignore[arg-type]
    assert sorted(laid) == ["s1", "s2", "s3", "s4", "s5", "s6"]
    laid.clear()
    some = pg.fold_sim(sim, held, fold_tracks, signals, families={"KK-F"})  # type: ignore[arg-type]
    assert sorted(laid) == ["s1", "s3", "s6"]  # the KK-F-V2 is a KK-F's
    for name in ("rows", "fed", "lap_time", "no_track"):
        assert pd.Series([getattr(every, name)]).equals(pd.Series([getattr(some, name)]))
    assert every.tracks == some.tracks
    a = pg.ch.car_only(every.tables, "KK-F")
    b = pg.ch.car_only(some.tables, "KK-F")
    for name in (*pg.smp.TABLE_NAMES, "speed_laps"):
        x, y = getattr(a, name).reset_index(drop=True), getattr(b, name).reset_index(drop=True)
        if name == "speed_laps":
            x, y = x.drop(columns="row"), y.drop(columns="row")
        assert x.equals(y), name
    assert len(b.speed_laps) == 9  # s1 and s3 at a, s6 at b: three dry laps each
    for layout in ("a", "b", "c"):
        for basis in ("dry", "wet"):
            ka, va = a.lap_speeds("KK-F", layout, basis)
            kb, vb = b.lap_speeds("KK-F", layout, basis)
            assert ka.drop(columns="row").equals(kb.drop(columns="row"))
            assert np.array_equal(va, vb)
            la, lb = a.lap_laterals("KK-F", layout, basis), b.lap_laterals("KK-F", layout, basis)
            assert (la is None) == (lb is None) and (la is None or np.array_equal(la, lb))
    # the car not driven has no rows at the layouts laid again, and the run's elsewhere
    other = pg.ch.car_only(some.tables, "Inferno 86").speed_laps
    assert set(other["session_id"]) == {"s8"}


class TestUsableCpus:
    """The pool shares out the CPUs the process may run on (#583): its
    affinity, capped by the tightest CPU quota of its cgroup and those above
    it, never the machine's count."""

    @pytest.fixture
    def allowed(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(pg.os, "process_cpu_count", lambda: 12, raising=False)
        monkeypatch.setattr(pg.os, "cpu_count", lambda: 64)

    @staticmethod
    def _own(tmp_path: Path, *lines: str) -> Path:
        own = tmp_path / "proc_self_cgroup"
        own.write_text("".join(f"{line}\n" for line in lines))
        return own

    @pytest.mark.usefixtures("allowed")
    def test_no_cgroup_files_is_the_affinity(self, tmp_path: Path) -> None:
        assert pg.usable_cpus(tmp_path, tmp_path / "none") == 12

    @pytest.mark.usefixtures("allowed")
    def test_a_v2_quota_at_the_root_caps_it_rounded_up(self, tmp_path: Path) -> None:
        none = tmp_path / "none"
        (tmp_path / "cpu.max").write_text("450000 100000\n")
        assert pg.usable_cpus(tmp_path, none) == 5
        (tmp_path / "cpu.max").write_text("max 100000\n")
        assert pg.usable_cpus(tmp_path, none) == 12
        (tmp_path / "cpu.max").write_text("9900000 100000\n")
        assert pg.usable_cpus(tmp_path, none) == 12  # a quota above the affinity

    @pytest.mark.usefixtures("allowed")
    def test_a_v1_quota_at_the_root_caps_it(self, tmp_path: Path) -> None:
        none = tmp_path / "none"
        (tmp_path / "cpu").mkdir()
        (tmp_path / "cpu" / "cpu.cfs_period_us").write_text("100000\n")
        (tmp_path / "cpu" / "cpu.cfs_quota_us").write_text("800000\n")
        assert pg.usable_cpus(tmp_path, none) == 8
        (tmp_path / "cpu" / "cpu.cfs_quota_us").write_text("-1\n")  # no quota
        assert pg.usable_cpus(tmp_path, none) == 12
        (tmp_path / "cpu" / "cpu.cfs_quota_us").write_text("garbled\n")
        assert pg.usable_cpus(tmp_path, none) == 12

    @pytest.mark.usefixtures("allowed")
    def test_the_process_s_own_v2_cgroup_and_those_above_it(self, tmp_path: Path) -> None:
        own = self._own(tmp_path, "0::/jobs/batch/step")
        step = tmp_path / "jobs" / "batch" / "step"
        step.mkdir(parents=True)
        (step / "cpu.max").write_text("max 100000\n")
        (tmp_path / "jobs" / "batch" / "cpu.max").write_text("300000 100000\n")
        (tmp_path / "jobs" / "cpu.max").write_text("700000 100000\n")
        assert pg.usable_cpus(tmp_path, own) == 3  # the tightest up the tree
        (step / "cpu.max").write_text("150000 100000\n")
        assert pg.usable_cpus(tmp_path, own) == 2
        # a sibling's quota is not the process's
        (tmp_path / "jobs" / "other").mkdir()
        (tmp_path / "jobs" / "other" / "cpu.max").write_text("100000 100000\n")
        assert pg.usable_cpus(tmp_path, own) == 2

    @pytest.mark.usefixtures("allowed")
    def test_the_process_s_own_v1_cpu_cgroup(self, tmp_path: Path) -> None:
        own = self._own(tmp_path, "7:memory:/elsewhere", "5:cpu,cpuacct:/job/task")
        mount = tmp_path / "cpu,cpuacct"
        task = mount / "job" / "task"
        task.mkdir(parents=True)
        (task / "cpu.cfs_period_us").write_text("100000\n")
        (task / "cpu.cfs_quota_us").write_text("400000\n")
        (mount / "job" / "cpu.cfs_period_us").write_text("100000\n")
        (mount / "job" / "cpu.cfs_quota_us").write_text("-1\n")
        assert pg.usable_cpus(tmp_path, own) == 4

    @pytest.mark.usefixtures("allowed")
    def test_a_path_not_mounted_here_reads_the_mount_s_root(self, tmp_path: Path) -> None:
        # in a container the cgroup file names the host's path; the container
        # sees its own cgroup at the mount's root
        own = self._own(tmp_path, "5:cpu,cpuacct:/host/container")
        (tmp_path / "cpu").mkdir()
        (tmp_path / "cpu" / "cpu.cfs_period_us").write_text("100000\n")
        (tmp_path / "cpu" / "cpu.cfs_quota_us").write_text("600000\n")
        assert pg.usable_cpus(tmp_path, own) == 6
        garbled = self._own(tmp_path, "not a cgroup line")
        assert pg.usable_cpus(tmp_path, garbled) == 6

    def test_never_below_one(self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(pg.os, "process_cpu_count", lambda: None, raising=False)
        (tmp_path / "cpu.max").write_text("1000 100000\n")
        assert pg.usable_cpus(tmp_path, tmp_path / "none") == 1

    def test_before_python_3_13_the_affinity_is_read(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        """Without ``os.process_cpu_count`` the affinity's own CPUs, as the
        system gives them; without affinity either, the CPU count."""
        if not hasattr(os, "sched_getaffinity"):
            pytest.skip("this platform has no CPU affinity")
        monkeypatch.delattr(pg.os, "process_cpu_count", raising=False)
        none = tmp_path / "none"
        assert pg.usable_cpus(tmp_path, none) == len(os.sched_getaffinity(0))
        monkeypatch.delattr(pg.os, "sched_getaffinity")
        assert pg.usable_cpus(tmp_path, none) == (os.cpu_count() or 1)


def test_a_run_of_draws_reports_its_floor_under_its_own_tag(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A run of several draws (the folds faked: two sessions a draw) saves its
    rows under its tag with its options, and its report has the floor."""
    import pyarrow.parquet as pq

    from motorsports_data_notebook.tire_model import validate as va

    ids = ["2026-01-10_a", "2026-01-11_b"]
    prod = SimpleNamespace(
        sessions=pd.DataFrame({"session_id": ids, "date": ["2026-01-10", "2026-01-11"]}),
        raw_laps=pd.DataFrame({"session_id": ids, "lap_num": [1, 1], "lap_time_s": [60.0, 61.0]}),
        conditions={i: "dry" for i in ids},
    )
    monkeypatch.setattr(pg, "load_production", lambda root: prod)

    def pick(sessions, raw_laps, *, fold, seed, **kwargs):  # type: ignore[no-untyped-def]
        return [ids[(fold + seed) % 2]] if fold < 2 else []

    monkeypatch.setattr(va, "_pick_holdout_sessions", pick)

    def run_folds(fits, make_labels, **kwargs):  # type: ignore[no-untyped-def]
        out = {}
        for k, held in enumerate(fits):
            rows = pd.DataFrame(
                {
                    "session_id": list(held) * 2,
                    "lap_num": [1, 2],
                    "corner": ["fl", "fl"],
                    "condition": ["dry", "dry"],
                    "car": ["car", "car"],
                    "track": ["t", "t"],
                    "arm": ["served", "served"],
                    "resid_bar": [0.010 + 0.001 * k, 0.012],
                    "anchor_kind": ["pit_exit", "pit_exit"],
                    "compound_known": [True, True],
                }
            )
            notes = pd.DataFrame(
                {
                    "session_id": list(held),
                    "raw_car": ["car"],
                    "car": ["car"],
                    "track": ["t"],
                    "condition": ["dry"],
                    "source": ["x"],
                    "why": [""],
                    "served": [True],
                    "fold_track": ["own"],
                    "compound_known": [True],
                }
            )
            out[k] = (rows, notes)
        return out

    monkeypatch.setattr(pg, "_run_folds", run_folds)
    draws = tuple(pg.holdout_draws(["3"], 1))
    rep = pg.check_pressure_holdout(
        tmp_path,
        cache_dir=tmp_path,
        workers=1,
        n_per_bucket=1,
        draws=draws,
        leaks=("tracks",),
    )
    _, tag = pg.holdout_options(n_per_bucket=1, draws=draws, leaks=("tracks",))
    assert rep.tag == tag and tag.startswith("__draws__leak-tracks__")
    saved = tmp_path / "pressure_rows" / f"holdout_rows{tag}.parquet"
    meta = json.loads(pq.read_schema(saved).metadata[b"holdout.options"])
    assert meta["draws"] == [[0, 1], [1, 1], [2, 1]] and meta["arms"] == ["served"]
    got = pd.read_parquet(saved)
    assert sorted(got["draw"].unique()) == [0, 1, 2] and set(got["arm"]) == {"served"}
    floor = [i for i in rep.items if i.name.startswith("The noise floor")]
    assert len(floor) == 1 and "served, 1 per bucket, 3 draws" in floor[0].measured
    names = [i.name for i in rep.items]
    assert "Sessions the shipped model answers" in names
    assert "Hot-pressure MAE over the held-out folds: the shipped model" in names
    # nothing is set against a calculator any more
    assert not [n for n in names if "calculator" in n or "shootout" in n]


def test_a_session_the_shipped_model_does_not_answer_is_listed_with_why(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A fold whose session the shipped model does not answer has notes and
    no rows: the report counts and lists it with why, its notes are saved;
    with no fold answered there are no rows and the report says so."""
    import pyarrow.parquet as pq

    from motorsports_data_notebook.tire_model import validate as va

    ids = ["2026-01-10_a", "2026-01-11_b"]
    prod = SimpleNamespace(
        sessions=pd.DataFrame({"session_id": ids, "date": ["2026-01-10", "2026-01-11"]}),
        raw_laps=pd.DataFrame({"session_id": ids, "lap_num": [1, 1], "lap_time_s": [60.0, 61.0]}),
        conditions={i: "dry" for i in ids},
    )
    monkeypatch.setattr(pg, "load_production", lambda root: prod)
    monkeypatch.setattr(
        va, "_pick_holdout_sessions", lambda *a, fold, **k: [ids[fold]] if fold < 2 else []
    )
    why = "no prediction: no wet fed use: no raw car of the car model has a wet session"

    def fold_of(sid: str, answered: bool) -> tuple[pd.DataFrame, pd.DataFrame]:
        notes = pd.DataFrame(
            {
                "session_id": [sid],
                "car": ["car"],
                "raw_car": ["car"],
                "track": ["t"],
                "condition": ["dry"],
                "source": ["x"],
                "why": ["" if answered else why],
                "use": [0.9 if answered else np.nan],
                "use_wet": [np.nan],
                "out_use": [np.nan],
                "table_status": ["ok" if answered else np.nan],
                "served": [answered],
                "fold_track": ["own"],
                "compound_known": [True],
            }
        )
        if not answered:
            return pd.DataFrame(), notes
        rows = pd.DataFrame(
            {
                "session_id": [sid],
                "lap_num": [1],
                "corner": ["fl"],
                "condition": ["dry"],
                "car": ["car"],
                "track": ["t"],
                "arm": ["served"],
                "resid_bar": [0.01],
                "anchor_kind": ["pit_exit"],
                "compound_known": [True],
            }
        )
        return rows, notes

    answers = {ids[0]: True, ids[1]: False}
    monkeypatch.setattr(
        pg,
        "_run_folds",
        lambda fits, make_labels, **kw: {
            k: fold_of(held[0], answers[held[0]]) for k, held in enumerate(fits)
        },
    )
    rep = pg.check_pressure_holdout(tmp_path, cache_dir=tmp_path, workers=1, leaks=("tracks",))
    (cover,) = [i for i in rep.items if i.name == "Sessions the shipped model answers"]
    assert cover.measured == f"1 of 2; not answered: 1 {why}"
    assert ids[1] in cover.detail and why in cover.detail and ids[0] not in cover.detail
    _, tag = pg.holdout_options(leaks=("tracks",))
    saved = pq.read_table(tmp_path / "pressure_rows" / f"holdout_sessions{tag}.parquet")
    assert sorted(saved.column("session_id").to_pylist()) == ids
    rows = pd.read_parquet(tmp_path / "pressure_rows" / f"holdout_rows{tag}.parquet")
    assert list(rows["session_id"]) == [ids[0]]
    assert any(i.name.startswith("Hot-pressure MAE") for i in rep.items)
    # no session answered: no rows, and the report fails on it
    answers[ids[0]] = False
    rep = pg.check_pressure_holdout(tmp_path, cache_dir=None, workers=1, leaks=("tracks",))
    (cover,) = [i for i in rep.items if i.name == "Sessions the shipped model answers"]
    assert cover.measured.startswith("0 of 2")
    (none,) = [i for i in rep.items if i.name == "Held-out rows of the shipped model"]
    assert not rep.passed and none.passed is False


def test_a_strict_run_without_the_tiles_stops_before_it_starts(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A fresh clone has no elevation tiles: the run stops before it reads
    the dataset, and says how to fetch them."""
    import shutil

    from motorsports_data_notebook.tire_model.heat_frame import default_tracks_dir

    tracks = tmp_path / "tracks"
    tracks.mkdir()
    shutil.copy(default_tracks_dir() / "tsukuba_2000.json", tracks)

    def never(root):  # type: ignore[no-untyped-def]
        raise AssertionError("the run started")

    monkeypatch.setattr(pg, "load_production", never)
    with pytest.raises(pg.StrictInputError, match="just tire-lapsim check-track-truth"):
        pg.check_pressure_holdout(
            tmp_path, tracks_dir=tracks, ground_dir=tmp_path / "gsi", workers=1
        )


def test_a_strict_run_that_simulates_needs_every_build_layout_committed(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A layout with build laps and no committed track would be built from
    every session by the simulation's side: a strict run stops before it
    starts."""
    tracks = tmp_path / "tracks"
    tracks.mkdir()
    (tracks / "here.json").write_text("{}")
    monkeypatch.setattr(pg.trk.TrackModel, "load", staticmethod(lambda path: None))
    monkeypatch.setattr(
        "motorsports_data_notebook.tire_model.lapsim.bank.road_bank", lambda t, g: None
    )
    monkeypatch.setattr(pg.geo, "clean_lap_index", lambda root, cache_dir=None: pd.DataFrame())
    monkeypatch.setattr(
        pg.smp, "build_laps", lambda index: pd.DataFrame({"layout_id": ["here", "nowhere"]})
    )
    kwargs = {"cache_dir": None, "tracks_dir": tracks, "ground_dir": tmp_path / "gsi"}
    with pytest.raises(pg.StrictInputError, match="no committed track for nowhere"):
        pg.check_strict_inputs(tmp_path, **kwargs)
    with pytest.raises(pg.StrictInputError, match="nowhere"):
        pg.check_pressure_holdout(tmp_path, tracks_dir=tracks, ground_dir=tmp_path, workers=1)


# Jobs of the real pool, run in its spawned workers (found there by this module's name).


def _fill_fails(job: tuple) -> int:
    raise RuntimeError("the trace store could not be filled")


def _fill_nothing(job: tuple) -> int:
    return 0


def _sim_nothing(job: tuple) -> str:
    """The simulation's side, loaded by no one: its path, never read."""
    return str(job[-1])


def _fit_slowly(job: tuple) -> tuple:
    import time

    time.sleep(5.0)
    return job[0], {}, 0.0, None, 0.0


def _fit_nothing(job: tuple) -> tuple:
    return job[0], {"fitted_without": list(job[5])}, 0.0, None, 0.0


def _score_labels(job: tuple) -> tuple:
    """A scoring that says which compound labels it was handed."""
    k, ids, labels = job[0], job[5], job[7]
    rows = pd.DataFrame(
        {
            "session_id": list(ids),
            "lap_num": [1] * len(ids),
            "corner": ["fl"] * len(ids),
            "condition": ["dry"] * len(ids),
            "car": ["car"] * len(ids),
            "track": ["t"] * len(ids),
            "arm": ["served"] * len(ids),
            "resid_bar": [0.01] * len(ids),
            "anchor_kind": ["pit_exit"] * len(ids),
            "compound_known": [True] * len(ids),
            "labels_handed": [len(labels)] * len(ids),
        }
    )
    notes = pd.DataFrame(
        {
            "session_id": list(ids),
            "raw_car": ["car"] * len(ids),
            "car": ["car"] * len(ids),
            "track": ["t"] * len(ids),
            "condition": ["dry"] * len(ids),
            "source": ["x"] * len(ids),
            "why": [""] * len(ids),
            "served": [True] * len(ids),
            "fold_track": ["own"] * len(ids),
            "compound_known": [True] * len(ids),
        }
    )
    return k, rows, notes, {}


def test_a_failed_fill_stops_the_run_at_once(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A fill of the trace store failing at the run's start stops the run
    then, not after every fold has been fitted."""
    import time

    monkeypatch.setattr(pg, "_fill_job", _fill_fails)
    monkeypatch.setattr(pg, "_fit_job", _fit_slowly)
    monkeypatch.setattr(pg, "_sim_job", _sim_nothing)
    t0 = time.monotonic()
    with pytest.raises(RuntimeError, match="could not be filled"):
        pg._run_folds(
            [[f"s{k}"] for k in range(40)],
            dict,
            root=tmp_path,
            cache_dir=None,
            tracks_dir=None,
            folds_dir=None,
            split=(),
            heat_frame="tyres",
            workers=2,
            ground_dir=tmp_path / "gsi",
        )
    assert time.monotonic() - t0 < 60  # 40 fits of 5 s on 2 workers would take 100 s


@pytest.mark.parametrize("leaks", [(), ("compounds",)])
def test_a_strict_fold_through_the_real_pool_gets_no_inferred_label(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, leaks: tuple[str, ...]
) -> None:
    """The strict run's folds, scored in the pool's own processes, are
    handed no inferred compound label, and none is inferred; with the
    compounds leaked (the control) they are handed the inferred ones."""
    from motorsports_data_notebook.tire_model import validate as va

    ids = ["2026-01-10_a", "2026-01-11_b", "2026-01-12_c"]
    prod = SimpleNamespace(
        sessions=pd.DataFrame(
            {"session_id": ids, "date": ["2026-01-10", "2026-01-11", "2026-01-12"]}
        ),
        raw_laps=pd.DataFrame({"session_id": ids, "lap_num": [1] * 3, "lap_time_s": [60.0] * 3}),
        conditions={i: "dry" for i in ids},
    )

    inferred: list[Path] = []

    def infer(root):  # type: ignore[no-untyped-def]
        inferred.append(root)
        return {sid: "A052" for sid in ids}

    monkeypatch.setattr(pg, "load_production", lambda root: prod)
    monkeypatch.setattr(va, "_inferred_compound_labels", infer)
    monkeypatch.setattr(
        va, "_pick_holdout_sessions", lambda *a, fold, **k: [ids[fold]] if fold < 3 else []
    )
    monkeypatch.setattr(pg, "check_strict_inputs", lambda *a, **k: None)
    monkeypatch.setattr(pg, "_fill_job", _fill_nothing)
    monkeypatch.setattr(pg, "_fit_job", _fit_nothing)
    monkeypatch.setattr(pg, "_score_job", _score_labels)
    monkeypatch.setattr(pg, "_sim_job", _sim_nothing)
    rep = pg.check_pressure_holdout(
        tmp_path,
        cache_dir=tmp_path,
        workers=2,
        ground_dir=tmp_path,
        leaks=leaks,
    )
    _, tag = pg.holdout_options(leaks=leaks)
    rows = pd.read_parquet(tmp_path / "pressure_rows" / f"holdout_rows{tag}.parquet")
    assert sorted(rows["session_id"]) == ids
    if leaks:
        assert len(inferred) == 1 and (rows["labels_handed"] == len(ids)).all()
        return
    assert not inferred and (rows["labels_handed"] == 0).all()
    # the strict holdout of the shipped model, every session answered
    assert "**The holdout is strict**" in " ".join(rep.notes)
    (cover,) = [i for i in rep.items if i.name == "Sessions the shipped model answers"]
    assert cover.measured == "3 of 3"


#: The modules the fit's keyed modules import that are not in its key, and
#: why a change to one cannot change a fold's fit. A module the fit runs
#: is keyed; the tracks a fold is laid on enter the key by their content.
_FIT_KEY_EXEMPT = {
    "tire_etl/paths.py": "where the dataset's files are; the files are keyed",
    "tire_etl/extract.py": "a type of the extraction, named by the dataset's loader",
    "_util.py": "a lap-time helper of the extraction's re-splitting of laps",
    "tire_model/lapsim/cli.py": "the default directory of the committed tracks",
    "tire_model/lapsim/gates.py": "the report types of frame.py's own gate",
    "tire_model/lapsim/heat.py": "frame.py's own gate (C0) reads its heat series",
    "tire_model/lapsim/holdout.py": "frame.py's own gate reads production's shares",
    "tire_model/sim_entries.py": "simulated entries placed in a model for export: a fit has none",
}

#: Files named in the keyed modules that are not a fit's input.
_FIT_FILES_EXEMPT = {
    "lap_index.parquet": "a cache of numbers made from the keyed dataset files",
    "tire_model.json": "the committed model, written by a full build or read by gates",
    "warmup_table.parquet": "written by a full build",
}


def _package_imports(path: Path, package: Path) -> set[Path]:
    """The modules of the package ``path`` imports, anywhere in it."""
    import ast

    def module(parts: list[str]) -> Path | None:
        where = package.parent.joinpath(*parts)
        if (where / "__init__.py").exists():
            return where / "__init__.py"
        return where.with_suffix(".py") if where.with_suffix(".py").exists() else None

    here = list(path.relative_to(package.parent).with_suffix("").parts[:-1])
    out: set[Path] = set()
    for node in ast.walk(ast.parse(path.read_text())):
        if isinstance(node, ast.ImportFrom):
            base = here[: len(here) - node.level + 1] if node.level else []
            name = base + (node.module.split(".") if node.module else [])
            if name[:1] != [package.name]:
                continue
            for alias in node.names:
                got = module(name + [alias.name]) or module(name)
                if got is not None:
                    out.add(got)
        elif isinstance(node, ast.Import):
            for alias in node.names:
                if alias.name.split(".")[0] == package.name:
                    got = module(alias.name.split("."))
                    if got is not None:
                        out.add(got)
    return out


def test_every_module_a_fold_s_fit_imports_is_in_its_cache_key() -> None:
    """A cached fold is keyed by the bytes of the modules its fit is made
    by: a module those import and the key misses would leave an old fit
    reused after an edit. Every import of a keyed module is keyed or
    exempt for a reason, and every exemption is still imported."""
    package = Path(pg.__file__).resolve().parents[2]
    tire_model = package / "tire_model"
    keyed = {(tire_model / n).resolve() for n in pg._FIT_SOURCES + pg._TYRES_SOURCES}
    assert all(p.exists() for p in keyed)
    imported: set[Path] = set()
    for path in keyed:
        imported |= {p.resolve() for p in _package_imports(path, package)}
    missing = {p.relative_to(package).as_posix() for p in imported - keyed}
    assert missing == set(_FIT_KEY_EXEMPT)


def test_every_file_a_fold_s_fit_names_is_in_its_cache_key() -> None:
    """The dataset's files the fit's modules name (a sidecar such as the
    compound labels the notes give) are keyed, or not an input of a fit."""
    import re

    package = Path(pg.__file__).resolve().parents[2]
    tire_model = package / "tire_model"
    named: set[str] = set()
    for name in pg._FIT_SOURCES + pg._TYRES_SOURCES:
        text = (tire_model / name).read_text()
        named |= set(re.findall(r"\"([A-Za-z0-9_.-]+\.(?:parquet|ya?ml|json|csv))\"", text))
    assert named - set(_FIT_FILES_EXEMPT) <= set(pg._FIT_SIDECARS)
    assert {"notes_matches.parquet", "hot_pressure_targets.yaml"} <= named


def test_a_sidecar_the_fit_reads_is_in_its_signature(tmp_path: Path) -> None:
    before = pg._fit_signature(tmp_path)
    for name in pg._FIT_SIDECARS:
        (tmp_path / name).write_text(name)
        after = pg._fit_signature(tmp_path)
        assert after != before, name
        before = after
