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

        def fit(root, ids):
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
        monkeypatch.setattr(pg, "_fit_signature", lambda root: "changed")
        pg.fold_model(tmp_path, ["a", "b"], tmp_path / "cache")
        assert len(fits) == 3
        files = list((tmp_path / "cache" / "pressure_folds").glob("*.json"))
        assert len(files) == 3 and json.loads(files[0].read_text())
        pg.fold_model(tmp_path, ["a", "b"], None)
        assert len(fits) == 4

    def test_the_fit_signature_follows_the_amedas_cache(self, tmp_path):
        import os

        from tests._timeseries_fixture import empty_telemetry

        empty_telemetry(tmp_path)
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
            lap = (
                sv.drive_laps(sv.Profile.from_track(track), sv.Cars.of([CAR]), [use]).steps().row(0)
            )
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
        rows = self._rows()
        rows.loc[rows["arm"] == "other_day", "d_mbar"] *= rows["date"].map(
            {"d1": 1.0, "d2": 1.0, "d3": 10.0}
        )
        rows = rows[~((rows["arm"] == "sim") & (rows["date"] == "d3"))]
        stints = pg.by_stint(rows)
        att = pg.attain(stints, "sim").iloc[0]
        assert att["days"] == 2 and att["beside_days"] == 2
        assert att["beside"] == 4.0  # d3's 40 mbar is not in it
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


def _held(tmp_path, lap_times: dict[str, float]) -> pg.Held:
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
        neither=False,
        donors={"cars": [], "laps": 0, "days": 0},
        _sim=SimpleNamespace(tracks={"oval": track}),
        _raw_car="car",
    )


@pytest.fixture(scope="module")
def scored(tmp_path_factory):
    from tests._timeseries_fixture import empty_telemetry

    tmp = tmp_path_factory.mktemp("fold")
    empty_telemetry(tmp)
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
        assert d1[d1["form"] == "heat"]["gap"].abs().between(0.005, 0.03).all()

    def test_a_planted_heat_error_is_seen_and_has_its_sign(self, scored):
        _, rows, _, _ = scored
        main = rows[(rows["n"] == 5) & (rows["form"] == "heat")]
        up = main[main["arm"] == "heat_up"]["d_mbar"]
        down = main[main["arm"] == "heat_down"]["d_mbar"]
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
        counts = pg.at_lap(tpms).groupby("arm").size()
        assert (counts == 16).all()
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
        assert chain.lap_time_s == pytest.approx(np.sqrt(t_fast * t_slow), rel=1e-6)
        assert chain.source == "sim_pooled" and len(chain.curve_t) == len(pg.POOL_GRID)
        assert pg.pooled_sim_arms({"one": fast}, {"one": 1.0}, day) == []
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

    def test_mae_and_bias_per_tyre_for_the_served_rows(self):
        got = pg.mae_table(self._rows(), ["car"]).set_index("tyre")
        assert got.loc["all", "rows"] == 9
        assert got.loc["all", "served_mae"] == pytest.approx((8 * 0.02 + 0.5) / 9)
        assert got.loc["all", "served_bias"] == pytest.approx((8 * 0.01 + 0.5) / 9)
        assert got.loc["rr", "served_bias"] == pytest.approx(0.01)
        assert set(got.index) == {"fl", "rr", "all"}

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
    def _rows(self, shift=0.0):
        rows = []
        for sid, car, under_typed, under_lap in (
            ("s1", "KK-F", -0.035, -0.01),
            ("s2", "KK-F", -0.01, 0.004),
            ("s3", "KK-SII", -0.025, -0.002),
        ):
            for lap in (1, 2):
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
                        "arm": "served",
                        "resid_bar": 0.02 + shift,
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
        a, b = self._rows(), self._rows(shift=0.01)
        rep = pg.compare_holdouts(a, b, ("pooled", "split"))
        text = rep.to_markdown()
        assert "MAE 20.000 → 30.000 mbar" in text
        assert "per session +10.00 ± 0.00 (session) / 0.00 (date) mbar" in text
        by_circuit = text.split("**By raw_car and track.**")[1].split("**")[0]
        # 10 mbar worse on both its sessions
        assert "| KK-F | tsukuba | 4 | 20.000 | 30.000 | 20.000 | 30.000 | 2 | 2 | 10.000 |" in (
            by_circuit
        )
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
    item = rep.items[1]
    # se by session: sd 20 / sqrt(3); by date: sums +20 and -20, sqrt(2 / 1 * 800) / 3
    assert (
        f"per session +10.00 ± {20 / np.sqrt(3):.2f} (session) / {40 / 3:.2f} (date)"
        in item.measured
    )
    assert "nearer the logged value on 1 of 3 sessions (2 dates)" in item.measured
    assert "; 0 groups worse" in item.measured  # +10 is inside its uncertainty


def _scorecard_rows() -> pd.DataFrame:
    """A saved run: two circuits, eight dates at each, four tires; every residual its own."""
    rng = np.random.default_rng(0)
    rows = [
        {
            "session_id": f"2026-0{m}-{day:02d}_a",
            "lap_num": lap,
            "corner": tire,
            "fold": day % 2,
            "track": track,
            "raw_car": ("KK-F", "KK-SII")[day % 2],
            "condition": "dry",
            "arm": "served",
            "P_anchor_bar": 1.5,
            "t_start_c": 30.0,
            "n_flying": lap,
            "g2_used": 0.5,
            "t_used_s": 60.0 * lap,
            "P_hot_obs_bar": rng.uniform(1.6, 1.9),
            "resid_bar": rng.uniform(0.02, 0.05),
        }
        for m, track in ((1, "tsukuba"), (2, "fuji"))
        for day in range(1, 9)
        for lap in (1, 2)
        for tire in TYRES
    ]
    return pd.DataFrame(rows).assign(revision="abc123")


def _compare(tmp_path: Path, a: pd.DataFrame, b: pd.DataFrame, **score) -> tuple[int, str]:
    """The command on two saved runs: its exit code and report. ``score`` changes b's."""
    from motorsports_data_notebook.tire_model.lapsim import cli

    out = tmp_path / "cache" / "pressure_rows"
    out.mkdir(parents=True, exist_ok=True)
    for tag, rows, change in (("a", a, {}), ("b", b, score)):
        options = {"score": {**pg.HOT_PRESSURE, **change}}
        pg._save_with_options(rows, out / f"holdout_rows__{tag}.parquet", options)
    code = cli.main(
        ["--workspace", str(tmp_path), "compare-pressure-holdouts", "--a", "__a", "--b", "__b"]
    )
    return code, (tmp_path / "reports" / "FHC_pressure_holdout_compare.md").read_text()


def test_a_run_against_itself_is_zero_in_every_group(tmp_path: Path) -> None:
    a = _scorecard_rows()
    code, text = _compare(tmp_path, a, a.sample(frac=1.0, random_state=1))  # paired by ID
    assert code == 0 and "128 paired" in text and "of code abc123 and abc123" in text
    assert "per session +0.00 ± 0.00 (session) / 0.00 (date) mbar" in text
    assert "; 0 groups worse" in text
    header = next(line for line in text.splitlines() if line.startswith("| rows | a_mae"))
    after = len(header.split("|")) - header.split("|").index(" mean ")
    groups = [r for r in text.splitlines() if r.endswith(("| False |", "| True |"))]
    assert len(groups) == 1 + (2 + 2 + 1 + 4) + (2 + 4 + 16)
    assert {r.split("|")[-after].strip() for r in groups} == {"0.000"}


@pytest.mark.parametrize("column, value", [("corner", "rl"), ("track", "fuji")])
def test_a_regression_the_average_hides_is_named(tmp_path: Path, column: str, value: str) -> None:
    a = _scorecard_rows()
    hit = a[column] == value
    # 9 mbar worse there and better elsewhere by as much as keeps the average below zero
    b = a.assign(resid_bar=a["resid_bar"] + np.where(hit, 0.009, -0.010 * hit.sum() / (~hit).sum()))
    _, text = _compare(tmp_path, a, b)
    worse = text.split(" groups worse: ")[1].split(" |")[0].split(", ")
    assert value in worse and "every row" not in worse
    assert all(value in group.split() for group in worse)


def test_rows_not_in_both_runs_are_counted_apart_and_not_scored(tmp_path: Path) -> None:
    a = _scorecard_rows()
    b = a.copy()
    b.loc[0, "resid_bar"] = np.nan  # failed in b
    a.loc[1, "resid_bar"] = np.nan  # failed in a
    b.loc[2, "lap_num"] = 9  # lost, and another added
    b.loc[2, "resid_bar"] = 5.0
    _, text = _compare(tmp_path, a, b)
    assert "1 added, 1 lost, 0 failed in both, 1 failed in a, 1 failed in b, 125 paired" in text
    assert "per session +0.00 ± 0.00 (session)" in text


@pytest.mark.parametrize(
    "change, score, why",
    [
        ({}, {"inputs": ["t_start_c", "P_hot_obs_bar"]}, "P_hot_obs_bar is its own target"),
        ({"g2_used": "P_hot_obs_bar"}, {}, "g2_used is its own target"),  # under another name
        ({}, {"target": "t_used_s", "inputs": []}, "do not score the same thing"),
        ({"lap_num": "fold"}, {}, "two rows of one fold"),
    ],
)
def test_a_score_that_cannot_be_trusted_is_refused(
    tmp_path: Path, capsys: pytest.CaptureFixture, change: dict, score: dict, why: str
) -> None:
    a = _scorecard_rows()
    with pytest.raises(SystemExit):
        _compare(tmp_path, a, a.assign(**{k: a[v] for k, v in change.items()}), **score)
    assert why in capsys.readouterr().err


def test_a_run_saved_before_the_scorecard_is_refused(tmp_path: Path) -> None:
    path = tmp_path / "holdout_rows__old.parquet"
    pg._save_with_options(_scorecard_rows(), path, pg.holdout_options()[0])
    with pytest.raises(ValueError, match="holdout_rows__old.parquet .* run its holdout again"):
        pg.read_holdout(path)


# ------------------------------------------------------------ draws of the folds


def test_clustered_standard_error_by_hand() -> None:
    values = pd.Series([1.0, 2.0, 3.0, 4.0])
    alone = pg._clustered_se(values, pd.Series(["a", "b", "c", "d"]))
    assert alone == pytest.approx(np.std(values, ddof=1) / 2.0)
    assert pg._clustered_se(values, pd.Series(["a", "a", "b", "b"])) == pytest.approx(1.0)
    assert np.isnan(pg._clustered_se(values, pd.Series(["a"] * 4)))


def test_a_run_s_tag_tells_its_options_apart() -> None:
    options, tag = pg.holdout_options()
    assert tag == ""  # the plain standing run keeps its file names
    assert options["draws"] == [[0, 2]] and options["arms"] == ["served"]
    assert pg.holdout_options(split=("KK-F", "KK-F-V2"))[1] == "__split-KK-F+KK-F-V2"
    assert pg.holdout_options(fastest=0.25)[1] == "__fast25"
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
        pg.holdout_options(leaks=("tracks",))[1],
        pg.holdout_options(leaks=("tracks", "cars"))[1],
        "",
    }
    assert len(tags) == 10  # every one its own files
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
    every = null.loc[(2, "every session")]
    assert every["pairs"] == 3 and every["sessions"] == 2
    assert every["sd"] == pytest.approx(np.std([4.0, -1.5, -5.5], ddof=1))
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
    assert pg.mae_table(rows, []).iloc[-1]["rows"] == len(rows)


def test_noise_floor_ignores_other_arms_in_saved_rows() -> None:
    served = _draw_rows()
    older = served.assign(arm="calculator", resid_bar=0.5)
    rows = pd.concat([served, older], ignore_index=True)
    floor = pg.noise_floor(rows)
    alone = pg.noise_floor(served)
    for key, table in floor.items():
        pd.testing.assert_frame_equal(table, alone[key])


def test_workers_read_the_simulation_one_process_loaded(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    loads: list[str] = []

    def fake_sim(root, **kwargs):  # type: ignore[no-untyped-def]
        loads.append(str(root))
        return {"tables": np.arange(5.0), "root": str(root)}

    monkeypatch.setattr(pg, "load_sim", fake_sim)
    monkeypatch.setattr(pg, "load_production", lambda root: "prod")
    monkeypatch.setattr(pg, "_WORKER", {})
    monkeypatch.setattr(pg.geo, "_index_signature", lambda root: "sig")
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


def test_the_floor_is_on_the_sessions_of_every_draw() -> None:
    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

    served = _draw_rows()
    served = served[served["n_per_bucket"] == 2]
    # a third session scored by draw 0 only: left out of the floor, and counted
    extra = served[(served["draw"] == 0) & (served["session_id"] == "d")].assign(
        session_id="e", resid_bar=0.5
    )
    rows = pd.concat([served, extra], ignore_index=True)
    rows = rows[~((rows["draw"] == 1) & (rows["session_id"] == "w"))]
    floor = pg.noise_floor(rows)
    draws = floor["draws"].set_index("draw")
    assert draws.loc[0, "total"] == pytest.approx(15.0)
    cover = floor["coverage"].iloc[0]
    assert cover[["sessions_some_draw", "sessions_every_draw", "left_out"]].tolist() == [3, 1, 2]
    rep = GateReport("FH_draws", "test")
    pg.report_noise_floor(rep, rows)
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
        )
    assert time.monotonic() - t0 < 120


def test_a_fold_runs_its_linear_algebra_on_one_thread() -> None:
    from threadpoolctl import threadpool_info  # type: ignore[import-untyped]

    with pg.one_blas_thread():
        blas = [i for i in threadpool_info() if i["user_api"] == "blas"]
        assert blas and all(i["num_threads"] == 1 for i in blas)


def _index_of(sessions: list[tuple[str, str, str]]) -> pd.DataFrame:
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
    other = pg.ch.car_only(some.tables, "Inferno 86").speed_laps
    assert set(other["session_id"]) == {"s8"}


class TestUsableCpus:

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
        if not hasattr(os, "sched_getaffinity"):
            pytest.skip("this platform has no CPU affinity")
        monkeypatch.delattr(pg.os, "process_cpu_count", raising=False)
        none = tmp_path / "none"
        assert pg.usable_cpus(tmp_path, none) == len(os.sched_getaffinity(0))
        monkeypatch.delattr(pg.os, "sched_getaffinity")
        assert pg.usable_cpus(tmp_path, none) == (os.cpu_count() or 1)


@pytest.mark.parametrize("leaks", [("tracks",), ("compounds", "tracks")])
def test_a_run_of_draws_reports_its_floor_under_its_own_tag(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, leaks: tuple[str, ...]
) -> None:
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
        leaks=leaks,
    )
    _, tag = pg.holdout_options(n_per_bucket=1, draws=draws, leaks=leaks)
    assert rep.tag == tag and tag.startswith("__draws__leak-")
    saved = tmp_path / "pressure_rows" / f"holdout_rows{tag}.parquet"
    meta = json.loads(pq.read_schema(saved).metadata[b"holdout.options"])
    assert meta["draws"] == [[0, 1], [1, 1], [2, 1]] and meta["arms"] == ["served"]
    got = pd.read_parquet(saved)
    assert sorted(got["draw"].unique()) == [0, 1, 2] and set(got["arm"]) == {"served"}
    assert got["revision"].notna().all()
    # a compound inferred from the held-out tires is the target among the inputs
    assert ("P_hot_obs_bar" in meta["score"]["inputs"]) == ("compounds" in leaks)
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


def test_a_strict_run_that_simulates_needs_every_build_layout_committed(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A layout with build laps and no committed track would be built from
    every session by the simulation's side: a strict run stops before it
    starts."""
    tracks = tmp_path / "tracks"
    tracks.mkdir()
    (tracks / "here.json").write_text("{}")
    monkeypatch.setattr(pg.geo, "clean_lap_index", lambda root, cache_dir=None: pd.DataFrame())
    monkeypatch.setattr(
        pg.smp, "build_laps", lambda index: pd.DataFrame({"layout_id": ["here", "nowhere"]})
    )
    kwargs = {"cache_dir": None, "tracks_dir": tracks}
    with pytest.raises(pg.StrictInputError, match="no committed track for nowhere"):
        pg.check_strict_inputs(tmp_path, **kwargs)
    with pytest.raises(pg.StrictInputError, match="nowhere"):
        pg.check_pressure_holdout(tmp_path, tracks_dir=tracks, workers=1)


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
        )
    assert time.monotonic() - t0 < 60  # 40 fits of 5 s on 2 workers would take 100 s


@pytest.mark.parametrize("leaks", [(), ("compounds",)])
def test_a_strict_fold_through_the_real_pool_gets_no_inferred_label(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, leaks: tuple[str, ...]
) -> None:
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

_FIT_FILES_EXEMPT = {
    **dict.fromkeys(
        (
            "recordings.parquet",
            "laps.parquet",
            "verdicts.parquet",
            "catalog.parquet",
            "channels.yaml",
            "profiles.yaml",
            "builtin_profiles.yaml",
        ),
        "covered by the telemetry fingerprint in _index_signature",
    ),
    "lap_index.parquet": "a cache of numbers made from the keyed dataset files",
    "tire_model.json": "the committed model, written by a full build or read by gates",
    "warmup_table.parquet": "written by a full build",
}


def _package_imports(path: Path, package: Path) -> set[Path]:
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
    from tests._timeseries_fixture import empty_telemetry

    empty_telemetry(tmp_path)
    before = pg._fit_signature(tmp_path)
    for name in pg._FIT_SIDECARS:
        (tmp_path / name).write_text(name)
        after = pg._fit_signature(tmp_path)
        assert after != before, name
        before = after
