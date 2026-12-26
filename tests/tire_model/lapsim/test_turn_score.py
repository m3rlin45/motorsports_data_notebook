"""The holdout covers both calibrations and both steering fits."""

from types import SimpleNamespace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import turn_score as score


def test_whole_turns_weight_fixes_within_a_day_but_dates_equally():
    # One long and one short turn on the first day. The next has only a short one.
    errors = pd.DataFrame(dict(date=[1, 1, 2], samples=[10, 90, 10], yaw=[100, 0, 90]))
    assert score._daily(errors, ["yaw"]).yaw == pytest.approx(2.0)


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
        [np.sum((factor * t / 0.8) ** 2) for factor in (2, 3)]
    )
    assert np.isnan(rows[0]["predicted"])
