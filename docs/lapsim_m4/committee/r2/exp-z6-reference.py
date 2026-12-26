"""Z6: default-path reference. Run with "save" before the patch and "compare" after it; every array must be bit-identical.

    cd <worktree> && uv run python <this file> save|compare

Covers bicycle.simulate in recorded-speed mode on development turns and in pedal mode on the tests' synthetic cases, with
Tire.fourth_power both ways, and bicycle.fit (shipped, "stable", "curve") on a small draw, including str(tires) as
turn_score writes it to turn_fits.csv.
"""

import sys
from dataclasses import replace
from pathlib import Path

import numpy as np

DATA = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data"
sys.path.insert(0, DATA)
sys.path.insert(0, str(Path.cwd()))

from loader import train  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import bicycle as b  # noqa: E402
from tests.tire_model.lapsim.test_bicycle import turn  # noqa: E402
from tests.tire_model.lapsim.test_replay import CAR, _window  # noqa: E402
from tests.tire_model.lapsim.test_samples import _signals  # noqa: E402

NAME = "Inferno 86"
X6 = (15.7, 0.065, 2.0, 35.0, 1.3, 27.0)
TEST = (13.0, 0.05, 1.2, 14.0, 1.13, 13.0)
STORE = Path.cwd() / "workspace" / "z6" / "reference.npz"


def collect():
    out = {}
    df = train(5)
    df = df[df.fold != 9].reset_index(drop=True)
    probe = df.iloc[:: max(1, len(df) // 60)]
    for curve in (False, True):
        for i, w in zip(probe.index, probe.turn):
            m = b.simulate(w, b.Tire(*X6, curve), NAME)
            out[f"speed/{curve}/{i}"] = np.hstack([m.state, m.forces])
            out[f"predict/{curve}/{i}"] = b.predict(w, b.Tire(*X6, curve), NAME)
        # Pedal mode: the cases of test_limits.
        for braking in (True, False):
            sig = _signals(5, gear=np.full(5, 2.0))
            sig.brake_on[:] = braking
            sig.brake[:] = 100 if braking else 0
            sig.throttle[:] = 0 if braking else 1
            sig.geom.t[:] = np.arange(len(sig.gear)) * 0.005
            for speed in np.arange(9.0, 86.0):
                case = turn(speed, 450, n=len(sig.gear))
                m = b.simulate(case, b.Tire(*TEST, curve), NAME, (CAR, sig, 0.5, 1.0))
                out[f"pedal/{curve}/{braking}/{speed}"] = np.hstack([m.state, m.forces])
        # Pedal mode: the case of test_m3_controls_only, with steering added so that the tires work.
        sig = _window()
        case = turn(40, n=len(sig.geom.t))
        sig.geom.t[:] = case.t
        sig.throttle[45:] = 0
        sig.brake_on[54:] = True
        sig.brake[54:] = 4
        sig.grade = sig.geom.t * 0.02
        car = replace(CAR, curve_rpm=(5000.0, 9000.0), curve_p=(80.0, 110.0), c_drag=0.001, k_corner_drag=1.0)
        for steer in (0.0, 25.0):
            case = turn(40, steer, n=len(sig.geom.t))
            m = b.simulate(case, b.Tire(*TEST, curve), NAME, (car, sig, 0.5, 1.0))
            out[f"m3/{curve}/{steer}"] = np.hstack([m.state, m.forces])
    # The fit: three turns per setup and turn type, the shortest first so that it stays quick.
    picked = []
    for _, cell in sorted(df.groupby(["period", "kind"]), key=lambda kv: kv[0]):
        picked += list(cell.sort_values(["samples", "window_id"]).index[:3])
    turns = list(df.loc[picked].turn)
    for experiment in (None, "stable", "curve"):
        tires, losses = b.fit(turns, NAME, experiment)
        out[f"fit/{experiment}/losses"] = np.asarray(losses)
        for period, tire in tires.items():
            fields = (tire.ratio, tire.delay, tire.rear_grip, tire.rear_stiffness, tire.front_grip, tire.front_stiffness)
            out[f"fit/{experiment}/{period}"] = np.array([*fields, float(tire.fourth_power)])
        out[f"fit/{experiment}/str"] = np.frombuffer(str(tires).encode(), dtype=np.uint8)
    return out


if __name__ == "__main__":
    got = collect()
    if sys.argv[1] == "save":
        STORE.parent.mkdir(parents=True, exist_ok=True)
        np.savez(STORE, **got)
        print(f"saved {len(got)} arrays to {STORE}")
    else:
        saved = np.load(STORE)
        assert sorted(saved.files) == sorted(got), "different set of arrays"
        different = [k for k in got if not np.array_equal(saved[k], got[k], equal_nan=True)]
        groups = {}
        for k in got:
            groups[k.split("/")[0]] = groups.get(k.split("/")[0], 0) + 1
        print(f"{len(got)} arrays compared ({groups}); not bit-identical: {len(different)} {different[:10]}")
        print(f"all finite: {all(np.isfinite(v).all() for v in got.values())}")
        sys.exit(1 if different else 0)
