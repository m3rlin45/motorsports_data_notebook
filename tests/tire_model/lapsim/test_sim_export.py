"""The committed export of the simulated laps (lapsim/sim_export.py)."""

from __future__ import annotations

import json
from dataclasses import replace
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pytest

from motorsports_data_notebook.tire_model.lapsim import car as cm
from motorsports_data_notebook.tire_model.lapsim import car_gate as cg
from motorsports_data_notebook.tire_model.lapsim import pace
from motorsports_data_notebook.tire_model.lapsim import pressure_gate as pg
from motorsports_data_notebook.tire_model.lapsim import sim_export as sx

from .test_car_gate import _model, _oval_track
from .test_holdout import SHARE
from .test_pace import _ranged


@pytest.fixture(scope="module")
def export():
    track = _oval_track()
    track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
    exp = pace.build_table(_ranged(_model(), oval=(0.80, 0.97)), track).laps_export(
        {"commit": "abc"}
    )
    exp.raw_car = "KK-F"
    exp.fed = {"use": 0.9, "from": "the raw car's sessions at this layout", "sessions": 4}
    return exp


class TestWriteAndLoad:
    def test_the_export_comes_back_as_it_was_written(self, export, tmp_path: Path) -> None:
        sx.write_exports({("KK-F", "oval"): export}, tmp_path, [], {"commit": "abc"})
        (got,), index = sx.load_exports(tmp_path)
        assert got.raw_car == "KK-F" and got.fed == export.fed
        np.testing.assert_array_equal(got.heat_knots(SHARE), export.heat_knots(SHARE))
        assert got.lap_time_at(0.9) == export.lap_time_at(0.9)
        assert index["files"] == [
            {"raw_car": "KK-F", "layout_id": "oval", "file": "KK-F__oval.json"}
        ]
        assert index["attribution"] == sx.ATTRIBUTION and "国土地理院" in index["attribution"]["ja"]

    def test_a_file_no_longer_made_is_removed(self, export, tmp_path: Path) -> None:
        (tmp_path / "Old_car__oval.json").write_text("{}")
        sx.write_exports({("KK-F", "oval"): export}, tmp_path, [], {})
        assert sorted(p.name for p in tmp_path.iterdir()) == ["KK-F__oval.json", "index.json"]

    def test_no_index_is_no_export(self, tmp_path: Path) -> None:
        assert sx.load_exports(tmp_path) == ([], {})

    def test_the_index_is_plain_json(self, export, tmp_path: Path) -> None:
        path = sx.write_exports({("Inferno 86", "oval"): export}, tmp_path, [{"x": 1}], {})
        data = json.loads(path.read_text())
        assert data["files"][0]["file"] == "Inferno_86__oval.json" and data["notes"] == [{"x": 1}]


class TestPowertrain:
    def test_the_latest_powertrain_of_each_raw_car(self) -> None:
        assert sx.latest_powertrain("Inferno 86", "2026-11-27") == "second engine"
        assert sx.latest_powertrain("KK-F-V2", "2026-11-27") == "KK-F-V2"
        assert sx.latest_powertrain("KK-F", "2026-11-27") == "KK-F"


class TestRounded:
    def test_seven_digits_and_once_is_enough(self, export) -> None:
        got = export.rounded(7)
        v = float(export.flying[3].v_ms[5])
        assert got.flying[3].v_ms[5] == float(f"{v:.7g}")
        again = got.rounded(7)
        np.testing.assert_array_equal(again.heat_knots(SHARE), got.heat_knots(SHARE))
        assert again.lap_time_at(0.9) == got.lap_time_at(0.9)
        assert got.fed == {**export.fed, "use": 0.9}

    def test_the_wet_fed_use_is_rounded_with_the_rest(self, export) -> None:
        exp = replace(export, fed={**export.fed, "wet": {"use": 0.612345678, "sessions": 2}})
        assert exp.rounded(7).fed["wet"] == {"use": 0.6123457, "sessions": 2}

    def test_the_committed_json_reads_back_bit_for_bit(self, export, tmp_path: Path) -> None:
        got = export.rounded(7)
        sx.write_exports({("KK-F", "oval"): got}, tmp_path, [], {})
        (back,), _ = sx.load_exports(tmp_path)
        np.testing.assert_array_equal(back.heat_knots(SHARE), got.heat_knots(SHARE))
        np.testing.assert_array_equal(back.use, got.use)

    def test_rounding_moves_the_heat_by_less_than_a_millionth(self, export) -> None:
        a, b = export.heat_knots(SHARE), export.rounded(7).heat_knots(SHARE)
        assert np.abs(b / a - 1.0).max() < 1e-6


def _car():
    model = _ranged(_model(), oval=(0.80, 0.97))
    model.car = model.raw_car = "KK-F"
    model.meta["fit_at_utc"] = "2026-12-12T00:00:00+00:00"
    model.power["a_ft_by_v"] = [[20.0, 0.123456789], [30.0, 0.0987654321]]
    return model


class TestCars:
    def test_numbers_to_seven_digits_through_dicts_and_lists(self) -> None:
        got = sx.sig_json({"a": [1.23456789, {"b": 2}], "c": True, "d": "x", "e": None}, 7)
        assert got == {"a": [1.234568, {"b": 2}], "c": True, "d": "x", "e": None}

    def test_a_car_file_is_the_model_rounded_with_the_runs_made(self, tmp_path: Path) -> None:
        model = _car()
        sx.write_cars({"KK-F": model}, {}, tmp_path, {"commit": "abc"})
        data = json.loads((tmp_path / "KK-F.json").read_text())
        assert data["made"] == {"commit": "abc"} and data["exports"] == []
        assert "fit_at_utc" not in data["meta"]
        assert data["power"]["a_ft_by_v"] == [[20.0, 0.1234568], [30.0, 0.09876543]]
        cars, index = sx.load_cars(tmp_path)
        back = cars["KK-F"]
        assert back.grip == model.grip and back.meta["use_range"] == model.meta["use_range"]
        assert index["files"][0]["file"] == "KK-F.json" and index["made"] == {"commit": "abc"}
        assert list(data) == sorted(data)  # keys sorted: a retrain's diff is the parameters'

    def test_a_car_no_longer_made_is_removed(self, tmp_path: Path) -> None:
        (tmp_path / "Old_car.json").write_text("{}")
        sx.write_cars({"KK-F": _car()}, {}, tmp_path, {})
        assert sorted(p.name for p in tmp_path.iterdir()) == ["KK-F.json", "index.json"]

    def test_no_index_is_no_car(self, tmp_path: Path) -> None:
        assert sx.load_cars(tmp_path) == ({}, {})

    def test_export_entries_writes_the_car_each_export_is_made_from(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        """One car (family) for its two raw cars, in the same run as the
        export and with its ``made``."""
        model = _car()
        track = _oval_track()
        track.meta["pit"] = {"s_join_m": 400.0, "v_join_ms": 15.0, "rolling_s": 20.0, "n": 12}
        tracks_dir = tmp_path / "tracks"
        tracks_dir.mkdir()
        (tracks_dir / "oval.json").write_text("{}")
        made = {"at_utc": "2026-12-12T00:00:00+00:00", "commit": "abc", "dataset_sessions": 3}
        sim = SimpleNamespace(tracks={"oval": track}, full={"KK-F": None})
        own = {"use": 0.9, "layouts": {"oval": {"use": 0.9, "sessions": 4}}}
        wet = {"use": 0.6, "layouts": {"oval": {"use": 0.62, "sessions": 2}}}
        carried = {"use": 0.6, "layouts": {}, "from": ["KK-F"]}
        # the KK-F's logged out-laps: dry at this layout and another, none in the wet
        outs = {"dry": {"oval": {"use": 0.7, "sessions": 5}, "long": {"use": 0.74, "sessions": 3}}}
        fed = {
            "KK-F": {**own, "wet": wet, "outlap": outs},
            "KK-F-V2": {**own, "wet": carried, "outlap": {}},
        }
        monkeypatch.setattr(pg, "load_sim", lambda *a, **k: sim)
        monkeypatch.setattr(
            pg, "held_out_drive", lambda *a: (SimpleNamespace(model=model), fed, None)
        )
        monkeypatch.setattr(cg, "use_range", lambda *a, **k: {})
        monkeypatch.setattr(sx, "_made", lambda root: made)
        rep = sx.export_entries(
            tmp_path, cache_dir=None, tracks_dir=tracks_dir, folds_dir=None,
            out_dir=tmp_path / "exports",
        )  # fmt: skip
        cars, index = sx.load_cars(tmp_path / "cars")
        exports, ex_index = sx.load_exports(tmp_path / "exports")
        assert sorted(cars) == ["KK-F"] and index["made"] == ex_index["made"] == made
        assert index["files"] == [
            {
                "car": "KK-F",
                "file": "KK-F.json",
                "raw_cars": ["KK-F", "KK-F-V2"],
                "exports": ["KK-F-V2__oval.json", "KK-F__oval.json"],
            }
        ]
        data = json.loads((tmp_path / "cars" / "KK-F.json").read_text())
        assert data["made"] == made and data["exports"] == index["files"][0]["exports"]
        assert all(exp.made == made and exp.car == "KK-F" for exp in exports)
        assert cars["KK-F"].grip == model.grip
        # each export carries its raw car's wet fed use, and where it is from
        by_car = {exp.raw_car: exp.fed["wet"] for exp in exports}
        assert by_car["KK-F"]["use"] == 0.62 and by_car["KK-F"]["sessions"] == 2
        assert by_car["KK-F-V2"]["use"] == 0.6 and "KK-F" in by_car["KK-F-V2"]["from"]
        # and its out-lap use per condition, the layout's own where it has out-laps there
        # (#377), with the out-lap driven at it
        own_car, other = (next(e for e in exports if e.raw_car == c) for c in ("KK-F", "KK-F-V2"))
        assert own_car.fed["outlap"]["dry"]["use"] == 0.7
        assert own_car.fed["outlap"]["dry"]["layouts"] == ["oval"]
        assert own_car.fed["outlap"]["dry"]["kind"] == "layout"
        assert own_car.fed["outlap"]["wet"] == {"from": sx.NO_OUT_USE}
        assert sorted(own_car.warm_up) == ["dry"] and own_car.warm_up["dry"][0] == 0.7
        assert other.fed["outlap"]["dry"]["use"] == 0.7 and "KK-F" in (
            other.fed["outlap"]["dry"]["from"]
        )
        assert other.fed["outlap"]["dry"]["kind"] == "model"
        assert other.fed["outlap"]["wet"] == {"from": sx.NO_OUT_USE}
        (rep_rows,) = [n for n in rep.notes if n.startswith("**Made.**")]
        assert "out_use_dry" in rep_rows and "out_part_dry_s" in rep_rows


class TestWetFed:
    WET = {
        "use": 0.58,
        "layouts": {"a": {"use": 0.5, "sessions": 4}, "b": {"use": 0.66, "sessions": 5}},
    }

    def test_the_layouts_own_where_the_raw_car_has_run_it_in_the_wet(self) -> None:
        got = sx.wet_fed(self.WET, "a")
        assert got["use"] == 0.5 and got["sessions"] == 4 and got["layouts"] == ["a", "b"]
        assert "at this layout" in got["from"]

    def test_else_the_median_over_its_wet_layouts(self) -> None:
        got = sx.wet_fed(self.WET, "c")
        assert got["use"] == 0.58 and got["sessions"] == 0 and "median" in got["from"]

    def test_else_the_car_models(self) -> None:
        got = sx.wet_fed({"use": 0.7, "layouts": {}, "from": ["KK-F"]}, "a")
        assert got == {
            "use": 0.7,
            "from": "the car model's raw cars with wet sessions (KK-F)",
            "sessions": 0,
            "layouts": [],
        }


def _committed() -> tuple[dict, dict, dict[str, dict]]:
    """The committed export's index, the committed cars and their index,
    and each committed export file's ``car``, ``made``, ``assumes`` and
    ``support`` (no solve); skipped where nothing is committed."""
    cars, index = sx.load_cars(sx.default_cars())
    ex_index = json.loads((sx.default_exports() / sx.INDEX).read_text())
    if not cars:
        pytest.skip("no committed car models")
    files = {}
    for f in ex_index["files"]:
        data = json.loads((sx.default_exports() / f["file"]).read_text())
        files[f["file"]] = {k: data[k] for k in ("car", "made", "assumes", "support", "layout_id")}
    return ex_index, {"cars": cars, "index": index}, files


class TestCommitted:
    def test_every_committed_export_has_its_car_model_with_the_same_made(self) -> None:
        ex_index, got, files = _committed()
        index = got["index"]
        assert index["made"] == ex_index["made"]
        by_file = {f["file"]: f for f in index["files"]}
        assert sorted(f for c in index["files"] for f in c["exports"]) == sorted(files)
        for name, exp in files.items():
            car = by_file[sx.car_file_name(exp["car"])]
            assert name in car["exports"] and exp["made"] == ex_index["made"]
            data = json.loads((sx.default_cars() / car["file"]).read_text())
            assert data["made"] == exp["made"] and data["exports"] == car["exports"]

    def test_a_committed_car_is_what_its_exports_assume(self) -> None:
        """Each committed car loads and gives its exports' assumptions and
        support as they were made (the laps themselves are the solver's:
        ``lapsim export-entries`` remakes them)."""
        _, got, files = _committed()
        for exp in files.values():
            model = got["cars"][exp["car"]]
            assumes = {**pace.assumed_car(model, exp["assumes"]["powertrain"])[1], "bank": True}
            assert assumes == exp["assumes"]
            assert (
                sx.sig_json(pace.support_of(model, exp["layout_id"]), sx.DIGITS) == exp["support"]
            )
            assert isinstance(model, cm.CarModel)
