"""The holdout covers both calibrations and both steering fits."""

from types import SimpleNamespace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import turn_score as score

from .test_turns import _session


def test_speed_diagnostic_weights_fixes_within_a_day_but_dates_equally():
    # One long and one short turn on the first day. The next has only a short one.
    errors = pd.DataFrame(dict(date=[1, 1, 2], samples=[10, 90, 10], speed=[100, 0, 90]))
    assert score._daily(errors, ["speed"]).speed == pytest.approx(2.0)


def test_uneven_yaw_integrals_survive_splitting_a_turn(monkeypatch):
    tire = score.bicycle.Tire(8, 0, 1, 10, 1, 10)
    monkeypatch.setattr(score.turns, "predict", lambda t, *args: np.zeros_like(t))
    monkeypatch.setattr(score.bicycle, "predict", lambda w, *args: np.zeros((len(w.t), 3)))

    def window(t, yaw):
        t = np.array(t, dtype=float)
        w = score.bicycle.Turn(t, t + 30, t, np.array(yaw), "A")
        sig = SimpleNamespace(brake_on=t < 0, lat_acc=np.full_like(t, np.nan))
        row = SimpleNamespace(
            turn=w, sig=sig, car="Inferno 86", date=1, kind="medium", circuit="fuji"
        )
        return score._errors(row, tire, (), ("car",))

    whole = window([10, 11, 14], [0, 2, 2])
    parts = [window([10, 11], [0, 2]), window([11, 14], [2, 2])]
    assert whole["seconds"] == 4
    for key in ["yaw", "simple", "rate", "predicted", "ratio 0.9", "front_grip 1.1"]:
        assert whole[key] == pytest.approx(14)
        assert sum(part[key] for part in parts) == pytest.approx(14)
    for rows in [[whole], parts]:
        _, table = _table(rows)
        assert list(table.loc["pedals", ["yaw", "predicted"]]) == ["1.871", "1.871"]


def test_every_stage_uses_only_other_folds_and_delays_only_the_reference(monkeypatch):
    t = np.arange(11) / 10
    car = "Inferno 86"
    turn = score.bicycle.Turn(t, 30 + t, 12 + t, 50 * t, "A")
    signal = SimpleNamespace(brake_on=t < 0.2, lat_acc=t)
    common = dict(
        turn=turn,
        sig=signal,
        car=car,
        kind="medium",
        circuit="fuji_gp",
        installation=(car, False),
        clock=t,
        raw=t,
    )
    data = pd.DataFrame(
        [
            dict(common, fold=1, date=1, sid="train", delay=0.0, slope=0.8),
            dict(common, fold=2, date=2, sid="held", delay=0.1, slope=1.2, raw=2 * t),
            dict(common, fold=2, date=3, sid="other held", delay=0.1, slope=1.2, raw=3 * t),
        ]
    )

    def fit_bicycle(examples, name, experiment):
        assert experiment is None
        [example] = examples
        np.testing.assert_allclose(example.yaw, t / 0.8)
        return {"A": score.bicycle.Tire(8, 0, 1, 10, 1, 10)}, [1, 1, 1]

    def fit_formula(time, speed, yaw, steer, mu):
        np.testing.assert_allclose(yaw, np.radians(t / 0.8))
        return (1, 1, 0)

    monkeypatch.setattr(score.bicycle, "fit", fit_bicycle)
    monkeypatch.setattr(score.turns, "fit", fit_formula)
    monkeypatch.setattr(score.turns, "predict", lambda *args: np.zeros_like(t))
    monkeypatch.setattr(
        score.bicycle, "predict", lambda *args: np.column_stack([t, np.zeros_like(t), t])
    )
    rows, _ = score._score(data, 2, {})
    assert [row["date"] for row in rows] == [2, 3]
    assert [row["yaw"] for row in rows] == pytest.approx(
        [np.trapezoid((factor * t / 0.8) ** 2, t) for factor in (2, 3)]
    )
    assert np.isnan(rows[0]["predicted"])


def test_windows_carry_the_grip_class_of_every_turn(monkeypatch):
    sig = _session()
    sig.yaw = sig.raw_yaw.copy()
    sig.info["delay"] = 0.0
    spans = list(score.turns.windows(sig))
    row = SimpleNamespace(car="Inferno 86", date="2025-01-01", session_id="s", layout_id="fuji_gp")
    monkeypatch.setattr(score.mw, "day_gears", lambda root, cache: {})
    monkeypatch.setattr(score.turns, "sessions", lambda root, cache_dir: [(row, sig, spans, 0.9)])
    monkeypatch.setattr(score, "under_fixes", lambda geom: (np.zeros(700), np.zeros(700), None))
    rows = list(score._windows(None, None, []))
    assert [r["kind"] for r in rows] == [kind for _, _, kind in spans]
    grips = ["gentle", "medium", "medium", "near limit", "near limit", "gentle"]
    assert [r["grip"] for r in rows] == grips
    assert [r["grip"] for r in rows if r["kind"] != "direction change"] == [
        kind for _, _, kind in spans if kind != "direction change"
    ]


def _turns():
    """A training fold of 0.8 gyro slope and a held fold; steering against the turn in two rows."""
    t = np.arange(26) * 0.04
    car = "Inferno 86"
    signal = SimpleNamespace(brake_on=t < 0.2, lat_acc=np.full(26, np.nan))
    flat = np.full(26, 4.5)  # 5.625 deg/s after the fold's calibration: past 5 only then

    def row(sid, fold, steer, raw, kind="medium", grip="medium"):
        turn = score.bicycle.Turn(t, 30 + t, steer, raw, "A")
        where = dict(car=car, circuit="fuji_gp", installation=(car, False), date=fold, fold=fold)
        calibration = dict(delay=0.0, slope=0.8 if fold == 1 else 1.2, clock=t, raw=raw)
        return dict(where, **calibration, sid=sid, turn=turn, sig=signal, kind=kind, grip=grip)

    swing = np.where(t < 0.5, 40.0, -40.0)
    return pd.DataFrame(
        [
            row("train", 1, np.full(26, 12.0), flat),
            row("train slide", 1, np.full(26, -40.0), flat),
            row("held slide", 2, np.full(26, -40.0), flat, "near limit", "near limit"),
            row(
                "held one way", 2, swing, np.where(t < 0.5, 8.0, -1.0), "direction change", "gentle"
            ),
            row("held both ways", 2, swing, np.where(t < 0.5, 8.0, -8.0), "direction change"),
            row("held", 2, np.full(26, 12.0), flat),
        ]
    )


def test_measured_classes_use_the_folds_yaw_and_slides_are_scored_but_never_fitted(monkeypatch):
    data = _turns()
    fitted = []

    def fit_bicycle(examples, name, experiment):
        fitted.append([w.steer[0] for w in examples])
        return {"A": score.bicycle.Tire(8, 0, 1, 10, 1, 10)}, [1, 1, 1]

    def fit_formula(time, speed, yaw, steer, mu):
        fitted.append(list(np.unique(steer)))
        return (1, 1, 0)

    zero = np.zeros(26)
    monkeypatch.setattr(score.bicycle, "fit", fit_bicycle)
    monkeypatch.setattr(score.turns, "fit", fit_formula)
    monkeypatch.setattr(score.turns, "predict", lambda *args: zero)
    monkeypatch.setattr(score.bicycle, "predict", lambda *args: np.column_stack([zero] * 3))

    rows, _ = score._score(data, 2, {}, None, "measured")
    assert fitted == [[12.0], [12.0]]
    assert [row["kind"] for row in rows] == ["slide", "gentle", "direction change", "medium"]
    assert rows[0]["rate"] == pytest.approx(5.625**2)
    assert rows[0]["yaw"] == pytest.approx(rows[0]["rate"])
    train, held = score._split(data, 2, "measured")
    assert list(train.sid) == ["train"]
    assert list(held.sid) == ["held slide", "held one way", "held both ways", "held"]
    # Scoring the other fold calibrates with 1.2: 3.75 deg/s is no slide, and all four are fitted.
    train, held = score._split(data, 1, "measured")
    assert list(train.kind) == ["near limit", "gentle", "direction change", "medium"]
    assert list(held.kind) == ["medium", "medium"]

    # Without the option every row keeps its class and is fitted.
    fitted.clear()
    rows, _ = score._score(data, 2, {})
    assert fitted == [[12.0, -40.0], [-40.0, 12.0]]
    assert [row["kind"] for row in rows] == list(data.kind[2:])
    train, held = score._split(data, 2)
    assert list(train.sid) == ["train", "train slide"]
    assert list(train.kind) + list(held.kind) == list(data.kind)
    np.testing.assert_allclose(train.turn.iloc[1].yaw, 5.625)


def _scored(**values):
    """One held turn's yaw integrals over ten seconds."""
    row = dict(date=1, kind="medium", car="Inferno 86", circuit="fuji_gp", braking=False)
    row.update(
        seconds=10, samples=10, yaw=10.0, simple=40.0, rate=1000.0, heading=0.0, lat=np.nan, fixes=0
    )
    row.update(predicted=np.nan, speed=np.nan)
    row.update({f"{field} {k}": 10.0 for field in ("ratio", "front_grip") for k in (0.9, 1.1)})
    return dict(row, **values)


def _table(data, classes=None):
    fits = pd.DataFrame([dict(car="Inferno 86", fold=0, best=1.0, second=1.0, tires="")])
    report = score._report(pd.DataFrame(data), fits, classes)
    head, _, *body = [
        [cell.strip() for cell in line.strip("|").split("|")]
        for line in report.notes[0].splitlines()
    ]
    return report, pd.DataFrame(body, columns=head).set_index("group")


def test_a_slide_row_is_reported_and_leaves_the_gate_as_it_was():
    kinds = ["gentle", "medium", "near limit", "direction change"]
    four = [_scored(kind=kind) for kind in kinds]
    slide = _scored(kind="slide", yaw=4000.0, simple=10.0)
    for rows, score_ in [(four, "passed"), (four[:3], "failed")]:
        report, table = _table(rows)
        assert report.score == score_
        with_slide, both = _table(rows + [slide], "measured")
        assert with_slide.score == score_
        assert both.result["slide"] == ""
        assert both.yaw["slide"] == "20.000"
        assert (
            both.result[both.result != ""].to_dict() == table.result[table.result != ""].to_dict()
        )
        for column in ["turns", "dates", "yaw", "simple", "yaw %", "simple %", "result"]:
            assert list(both[column][kinds[: len(rows)]]) == list(table[column][kinds[: len(rows)]])
    # A class beyond 0.25 deg/s of the formula still fails, slide or no slide.
    four[1] = _scored(kind="medium", yaw=10 * 2.26**2)
    assert _table(four)[0].score == _table(four + [slide], "measured")[0].score == "failed"
    four[1] = _scored(kind="medium", yaw=10 * 2.25**2)
    assert _table(four)[0].score == _table(four + [slide], "measured")[0].score == "passed"


def test_errors_as_a_percentage_of_the_measured_turn_rate():
    # Pool four, six and thirty seconds over two dates, with a further ten seconds of slide.
    rows = [
        _scored(date=1, seconds=4, yaw=30.0, simple=2.0, rate=300.0),
        _scored(date=1, seconds=6, yaw=10.0, simple=8.0, rate=700.0),
        _scored(date=2, seconds=30, yaw=360.0, simple=90.0, rate=4000.0),
        _scored(date=2, kind="slide", yaw=920.0, simple=410.0, rate=14000.0),
    ]
    _, table = _table(rows, "measured")
    assert list(table.columns[:9]) == [
        "car",
        "turns",
        "dates",
        "seconds",
        "yaw",
        "simple",
        "yaw %",
        "simple %",
        "result",
    ]
    shown = table[["turns", "dates", "yaw", "simple", "yaw %", "simple %", "result"]]
    assert float(table.loc["medium", "seconds"]) == 40
    medium = [f"{100 * np.sqrt(v / 5000):.3f}" for v in (400, 100)]
    assert list(shown.loc["medium"]) == ["3", "2", "3.162", "1.581", *medium, "failed"]
    assert list(shown.loc["all without slides"]) == list(shown.loc["medium"])[:-1] + [""]
    pooled = [f"{100 * np.sqrt(v / 19000):.3f}" for v in (1320, 510)]
    assert list(shown.loc["all"]) == ["4", "2", "5.138", "3.194", *pooled, ""]
    slide = [f"{100 * np.sqrt(sums / 14000.0):.3f}" for sums in (920.0, 410.0)]
    assert list(shown.loc["slide"]) == ["1", "1", "9.592", "6.403", *slide, ""]
    assert slide == ["25.635", "17.113"]
    # Rows of other measures describe their own turns: all of them here, none under braking.
    assert list(shown.loc["fuji_gp"]) == list(shown.loc["all"])
    assert list(table.loc["heading", ["yaw %", "simple %"]]) == pooled
    assert list(table.loc["braking", ["yaw %", "simple %"]]) == ["", ""]

    _, default = _table(rows[:3])
    assert "all without slides" not in default.index
    assert list(default.loc["all"][shown.columns]) == list(shown.loc["medium"])[:-1] + [""]


def test_measured_classes_and_experiments_keep_their_own_report_and_fits():
    assert score._names() == ("", "turn_fits.csv")
    assert score._names("stable") == ("__stable", "turn_fits_stable.csv")
    assert score._names(None, "measured") == ("__measured", "turn_fits_measured.csv")
    assert score._names("curve", "measured") == (
        "__curve_measured",
        "turn_fits_curve_measured.csv",
    )
    assert len({score._names(*pair) for pair in [(), ("stable",), (None, "measured")]}) == 3
    with pytest.raises(ValueError, match="unknown turn classes"):
        score.check_turns(None, None, None, 1, classes="estimated")
