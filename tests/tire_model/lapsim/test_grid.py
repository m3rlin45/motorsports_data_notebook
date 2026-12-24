"""The #1037 grid check, covering every lap in the M2 error budget."""

from __future__ import annotations

import json
from pathlib import Path

import numpy as np
import pytest
from scipy.optimize import brentq

from motorsports_data_notebook.tire_model.lapsim import car, heat, holdout, pace, track
from motorsports_data_notebook.tire_model.lapsim import solver as sv

DATA = Path(__file__).resolve().parents[3] / "data"
CIRCUITS = ("fuji_gp", "tsukuba_2000", "sodegaura")
POWERTRAINS = ("Inferno_86", "KK-F-V2", "KK-F", "KK-SII")
CASES = ("dry", "wet", "dry_export", "wet_export", "out_dry", "out_wet")


@pytest.mark.parametrize("layout", CIRCUITS)
@pytest.mark.parametrize("raw", POWERTRAINS)
@pytest.mark.parametrize("case", CASES)
def test_grid(layout, raw, case, monkeypatch):
    line = track.DrivenLine.load(DATA / "lapsim" / "driven_lines" / f"{layout}.json")
    profile = sv.Profile.from_track(line)
    pit = line.meta["pit"]
    join = pace._join_node(profile, pit)
    entry = json.loads((DATA / "lapsim" / "exports" / f"{raw}__{layout}.json").read_text())
    model = car.CarModel.load(DATA / "lapsim" / "cars" / f"{entry['car'].replace(' ', '_')}.json")
    cars = sv.Cars.of(
        [sv.SolverCar.from_model(model, engine=entry["assumes"]["powertrain"], use_cap=True)]
    )
    share = holdout.share_for(entry["raw_car"], holdout.production_shares(DATA / "tire_dataset"))
    fed = entry["fed"]
    typical = entry["assumes"]["typical_use"]
    use = {
        "dry": typical,
        "wet": typical,
        "dry_export": fed["use"],
        "wet_export": fed["wet"]["use"],
        "out_dry": fed["outlap"]["dry"]["use"],
        "out_wet": fed["outlap"]["wet"]["use"],
    }[case]

    def drive(profile, join, use):
        # The exported wet settings use the dry pace table. For both out-laps,
        # solve the open path and score only through the finish as in production.
        if case.startswith("out_"):
            road = pace._out_profile(profile, join, whole=True)
            part = pace._out_profile(profile, join, whole=False)
            laps = sv.drive_laps(road, cars, use, v_start=pit["v_join_ms"])
            assert laps.ok[0]
            return sv.Steps.from_nodes(part, cars, laps.v_node_ms[:, : part.n]).row(0)
        laps = sv.drive_laps(profile, cars, use, wet=(case == "wet"))
        assert laps.ok[0]
        return laps.steps().row(0)

    coarse = drive(profile, join, use)
    target = float(coarse.lap_time_s)
    fine = profile.refined(8)
    # Power tables are built in the batch; changing spacing here affects
    # every fine-grid solve and stays local to this test.
    monkeypatch.setattr(sv, "POWER_TABLE_DV", sv.POWER_TABLE_DV / 16)
    fine_at_use = drive(fine, join * 8, use)
    time_pct = abs(100 * (target / fine_at_use.lap_time_s - 1.0))

    matched_use = brentq(
        lambda u: drive(fine, join * 8, u).lap_time_s - target,
        use - 0.02,
        use + 0.02,
        xtol=1e-11,
    )
    matched = drive(fine, join * 8, matched_use)
    assert abs(matched.lap_time_s - target) < 1e-6
    heat_pct = np.abs(100 * (heat.sim_heat(coarse, share) / heat.sim_heat(matched, share) - 1.0))
    print(f"{layout}/{raw}/{case} time_pct={time_pct:.6f} heat_pct={heat_pct.max():.6f}")
    assert time_pct <= 0.05
    assert np.all(heat_pct <= 0.25)
