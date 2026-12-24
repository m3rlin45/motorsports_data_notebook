import numpy as np
import pandas as pd

from motorsports_data_notebook.tire_model.lapsim import blind, car, car_gate

from .test_car_gate import _oval_track, _two_engine_model


def test_held_sessions_include_other_layouts_on_date_and_all_powertrains_on_layout():
    index = car.as_family(
        pd.DataFrame(
            {
                "session_id": list("ABCDE"),
                "car": ["KK-F", "KK-F-V2", "KK-F", "KK-SII", "KK-SII"],
                "layout_id": ["a", "a", "b", "b", "a"],
                "date": ["1", "2", "1", "1", "2"],
            }
        )
    )
    assert blind.held_sessions(index, "date", "KK-F", "1") == {"A", "C", "D"}
    assert blind.held_sessions(index, "layout_id", "KK-F", "a") == {"A", "B"}


def test_controls_keep_use_and_blind_lap_ignores_setup_and_time():
    model = _two_engine_model()
    model.meta["use_ref"] = 0.91
    line = _oval_track()
    date = "2026-10-01"
    drive = car_gate.Drive(
        model,
        shifts={date: 5800.0},
        gears={date: (4.1, 5.5)},
        air=pd.DataFrame({"cf": [1.2], "rho": [1.0]}, index=[""]),
    )
    lap, given = blind.predict(drive, line, "car", date, 75.0)
    other, impossible = blind.predict(car_gate.Drive(model), line, "car", date, 1.0)
    np.testing.assert_array_equal(lap.v_node_ms, other.v_node_ms)
    np.testing.assert_array_equal(lap.use, [0.91] * 3)
    np.testing.assert_allclose(lap.cars.mu_y, model.grip["mu_y"] * np.array([0.9, 1, 1.1]))
    assert lap.lap_time_s[0] > lap.lap_time_s[1] > lap.lap_time_s[2]
    assert given.ok.all() and not impossible.ok.any()
    np.testing.assert_allclose(given.lap_time_s, [75], atol=1e-5)


def test_signed_corner_errors_sample_the_same_nodes_across_the_finish():
    line = _oval_track()
    line.corners = [
        dict(s_in=line.length_m - line.ds_m, s_apex=0, s_out=line.ds_m),
        dict(s_in=2 * line.ds_m, s_apex=3 * line.ds_m, s_out=4 * line.ds_m),
    ]
    delta = np.zeros(line.n)
    delta[[-1, 0, 1, 2, 3, 4]] = [-3, 1, 5, -1, 0, 4]
    np.testing.assert_array_equal(blind.corner_errors(line, delta), [-2, 0.5, 4.5])


def test_given_failure_is_listed_and_blind_time_keeps_the_day(monkeypatch, tmp_path):
    def row(date, lap_error, given_error):
        base = dict(
            kind="date",
            fold=date,
            session_id=date,
            lap_num=1,
            car="car",
            raw_car="car",
            condition="dry",
            track="oval",
            date=date,
            own=True,
            thin=False,
            fallback=False,
            blind=lap_error,
            low=10,
            high=11,
        )
        for c in (*blind.CORNERS, *blind.SPEED):
            base[c] = -lap_error / 100
            base["given_" + c] = given_error
        return base

    days = pd.DataFrame([row("a", 1, 0.02), row("b", 5, np.nan)])
    monkeypatch.setattr(blind, "_part", lambda *args: days)
    report = blind.check_blind(tmp_path, tmp_path, tmp_path, 1)
    assert report.passed
    assert "1/2† | own | 3.00 | 1.00 / 2.00" in report.to_markdown()
    assert "-0.01 / 0.02" in report.to_markdown()
    assert len(blind.score_rows(days, "given_").dropna()) == 7
