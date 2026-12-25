from types import SimpleNamespace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import replay_score as score

from .test_samples import DT, _signals


def test_shift_extensions_stay_in_the_block_and_hold_one_upshift():
    rows = pd.DataFrame([dict(kind="shift", start_ms=2000, end_ms=2200)])
    gear = np.ones(100)
    gear[51:55], gear[55:] = 0, 2
    sig = _signals(100, gear=gear, throttle=np.ones(100))
    [(kind, run, _)] = score._windows(sig, rows)
    assert kind == "shift"
    assert run.geom.t[[0, -1]] == pytest.approx([1.0, 3.2])
    sig.gear[78:] = 3
    assert not list(score._windows(sig, rows))
    sig.gear[78:] = 2
    sig.geom.seg[:30] = 1
    block = list(score.mw._blocks(sig))[-1]
    assert not list(score._windows(block, rows))


def test_score_only_to_the_first_corner():
    sig = _signals(80, gear=np.ones(80), throttle=np.ones(80))
    sig.lat_g[20] = -0.15
    car = score.SolverCar(1.0, 1.0, 80.0, 0.0, gear_numbers=(1,), gears=(5.0,))
    w = SimpleNamespace(sig=sig, kind="pull", prior=2.0)
    [row] = score._scores(car, w, 0.1, 0.1, -1.0)
    assert row["point"] == "0.5"
    assert row["guess"] == pytest.approx(1.0)
    assert row["bias"] == pytest.approx(np.sqrt(40**2 + 80) - 40, abs=0.001)


def test_each_date_gets_one_vote_even_when_one_day_supplies_most_runs():
    scores = pd.DataFrame(
        dict(
            car="KK-SII",
            circuit="fuji_gp",
            kind="pull",
            point="2",
            status="ok",
            mae=1.0,
            guess=[3.0] * 18 + [0.5, 0.5],
            date=[1] * 18 + [2, 3],
            bias=0.1,
            low=2.0,
            high=0.9,
        )
    )
    assert "does not beat" in score._summary(scores)
    scores["guess"] = 3.0
    assert "| beats |" in score._summary(scores)
    assert "beats" not in score._summary(scores.iloc[1:])
    scores["date"] = [1] * 10 + [2] * 10
    assert "beats" not in score._summary(scores)
    scores["date"] = range(len(scores))
    scores["car"], scores["kind"] = "KK-F", "shift"
    assert "no lift" in score._summary(scores)


def test_constants_and_braking_guess_exclude_every_date_in_the_test_fold(monkeypatch):
    from motorsports_data_notebook.tire_model.lapsim import car_gate

    car = score.SolverCar(1.0, 1.0, 80.0, 0.0, gear_numbers=(1,), gears=(5.0,))
    monkeypatch.setattr(score.SolverCar, "from_model", lambda *args, **kwargs: car)
    drive = car_gate.Drive(SimpleNamespace(power={"engines": {"E": {"gear_sets": []}}}))
    training = _signals(
        50, gear=np.ones(50), speed=40 - np.arange(50) * DT, long_g=np.full(50, -0.1)
    )
    stop = _signals(
        50,
        gear=np.ones(50),
        speed=40 - np.arange(50) * DT * 2,
        long_g=np.full(50, -0.2),
        brake=np.full(50, 10.0),
        brake_on=np.ones(50, bool),
    )
    rows = []
    for day, fold in [(1, 0), (2, 1), (3, 1)]:
        for kind, sig in (("braking", stop), ("coast", training)):
            rows.append(
                dict(
                    sid=str(day),
                    car="A",
                    engine="E",
                    gears={},
                    profile_name="logger",
                    layout_id="x",
                    date=day,
                    fold=fold,
                    kind=kind,
                    sig=sig,
                )
            )
    data = pd.DataFrame(rows)
    before = list(score._fold(drive, data, 1))
    assert len(before) == 4 and all(r["status"] == "ok" for r in before)
    other = data.date == 2
    for i in data.index[other]:
        data.at[i, "sig"] = _signals(
            50,
            gear=np.ones(50),
            speed=40 - np.arange(50) * DT * 4,
            long_g=np.full(50, -0.45),
            brake=np.full(50, 5.0),
            brake_on=np.ones(50, bool),
        )
    after = list(score._fold(drive, data, 1))
    assert [r for r in before if r["date"] == 3] == [r for r in after if r["date"] == 3]
    data.loc[other, "profile_name"] = "new logger"
    assert all(r["status"] == "no fit" for r in score._fold(drive, data, 1) if r["date"] == 2)
