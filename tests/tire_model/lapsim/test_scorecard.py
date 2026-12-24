from __future__ import annotations

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model.lapsim import pressure_gate as pg
from motorsports_data_notebook.tire_model.lapsim import scorecard


def _pressure() -> pd.DataFrame:
    return pd.DataFrame(
        dict(
            fold=0,
            session_id=f"{date}_{track}",
            lap_num=1,
            condition="dry",
            track=track,
            raw_car="car",
            corner=tyre,
            arm="served",
            resid_bar=0.02,
        )
        for date in ("2026-01-01", "2026-01-02")
        for track in ("a", "b")
        for tyre in ("fl", "fr")
    )


@pytest.mark.parametrize("dim", ["corner", "track"])
def test_regression_hidden_by_flat_pooled_mae(dim: str):
    before = _pressure()
    after = before.assign(
        resid_bar=before.resid_bar + np.where(before[dim] == before[dim].iloc[0], 0.001, -0.001)
    )
    assert after.resid_bar.abs().mean() == pytest.approx(before.resid_bar.abs().mean())
    report = pg.compare_holdouts(before, after, ("before", "after"))
    items = {it.name: it for it in report.items}
    assert items["metric=pressure_mbar"].passed
    assert not items[f"metric=pressure_mbar / {dim}={before[dim].iloc[0]}"].passed
    assert not report.passed


def test_pairing_is_by_id_and_reports_added_lost_failed_rows():
    before = _pressure()
    after = before.iloc[1:].copy()
    added = before.iloc[[0]].assign(lap_num=2)
    after = pd.concat([after, added], ignore_index=True)
    after.loc[0, "resid_bar"] = np.nan
    report = pg.compare_holdouts(before, after, ("before", "after"))
    by = {it.name: it for it in report.items}
    for name in ("Added", "Lost", "Failed in b", "Newly failed"):
        assert by[name].measured == "1"
        assert "2026-01-01" in by[name].detail
    assert by["Finite paired rows"].measured == "6"
    assert not report.passed
    with pytest.raises(ValueError, match="duplicate"):
        pg.compare_holdouts(before, pd.concat([before, before]), ("a", "b"))


def test_self_comparison_has_exact_zero_and_leaked_target_is_rejected():
    rows = _pressure()
    same = pg.compare_holdouts(rows, rows.iloc[::-1], ("a", "b"))
    assert same.passed
    assert all("Δ +0 ± 0" in i.measured for i in same.items if i.name.startswith("metric="))
    with pytest.raises(ValueError, match="own target"):
        pg.compare_holdouts(rows, rows.assign(score_inputs="weather,hot_pressure"), ("a", "b"))


def test_lap_rows_keep_fold_regime_and_failures():
    from .test_heat_match import _laps, _obs
    from motorsports_data_notebook.tire_model.lapsim import heat_match as hm

    obs = _obs(np.random.default_rng(4), "test", "2026-01-01", 4)
    laps = pd.concat([_laps(obs, "day"), _laps(obs, "layout")], ignore_index=True).assign(
        S1=0.5, raw_car="raw", condition="wet"
    )
    laps.loc[1, "sim_q_fl"] = np.nan
    heat = hm.errors(laps, obs)
    rows = scorecard.lap_rows(laps, heat)
    assert len(rows) == len(laps) * 5
    assert rows.raw_car.eq("raw").all() and rows.condition.eq("wet").all()
    assert rows[rows.metric == "heat_log_ratio"].corner.nunique() == 4
    assert rows[rows.residual.isna()].corner.tolist() == ["fl"]
    assert scorecard.compare(rows, rows, ("a", "a"), scorecard.LAP_LIMITS).passed
    after = rows.assign(residual=rows.residual + np.where(rows.metric == "speed_rmse_ms", 0.5, 0))
    assert not scorecard.compare(rows, after, ("a", "b"), scorecard.LAP_LIMITS).passed


def test_lap_cli_writes_a_failing_report_for_a_regression(tmp_path):
    from motorsports_data_notebook.tire_model.lapsim.cli import main

    saved = tmp_path / "cache" / "lap_rows"
    rows = _pressure().assign(
        date=lambda f: f.session_id.str[:10],
        corner="lap",
        lap_num=lambda f: f.groupby("session_id").cumcount(),
        metric="speed_rmse_ms",
        residual=0.5,
        target="speed",
        inputs="lap_time",
    )
    scorecard.save_rows(rows, saved / "holdout_rows__before.parquet")
    scorecard.save_rows(rows.assign(residual=1.0), saved / "holdout_rows.parquet")
    assert (
        main(
            ["--workspace", str(tmp_path), "compare-pressure-holdouts", "--lap", "--a", "__before"]
        )
        == 1
    )
    report = tmp_path / "reports" / "FHC_pressure_holdout_compare__lap.md"
    assert "Overall: **FAIL**" in report.read_text()
    assert "Δ ≤ 0.4" in report.read_text()
