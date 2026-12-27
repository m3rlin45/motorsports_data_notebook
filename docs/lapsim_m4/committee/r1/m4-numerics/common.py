"""Shared helpers for the m4-numerics round-1 checks. Training turns only (committee loader). No optimizer anywhere."""
import sys
import numpy as np, pandas as pd
sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
from loader import train  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import bicycle, turns as formula  # noqa: E402

G = bicycle.G
CAR = "Inferno 86"
GEOM = bicycle.GEOMETRY[CAR]
L, SHARE, HEIGHT, BIAS = GEOM
PERIODS = [f"{CAR} {p}" for p in "ABC"]
D2R = np.pi / 180


def saved(arm, fold):
    t = pd.read_csv("docs/lapsim_m4/M4-balanced.csv", float_precision="round_trip")
    draws = t[(t.arm == "shared") & (t.fold == fold)].window_id.tolist()
    f = t[(t.arm == arm) & (t.fold == fold)]
    best = f.loc[f.training_loss.idxmin()]
    return draws, best.loc["x0":"x9"].to_numpy(float), best, f


class Case:
    def __init__(self, turn, step=0.005):
        self.turn = turn
        self.p = PERIODS.index(turn.period)
        self.grid, self.controls, self.engine = bicycle._inputs(turn, None, step)

    def run(self, x, geometry=GEOM, force=bicycle.forces):
        """x is the 10-vector of bicycle.fit. Returns the raw integrator output on the 5 ms grid."""
        t = self.turn
        self.controls[:, 1] = np.deg2rad(np.interp(self.grid - x[1], t.t, t.steer)) / x[0]
        params = x[4 + 2 * self.p], x[5 + 2 * self.p], x[2], x[3]
        return bicycle._integrate(self.grid, self.controls, self.engine, geometry, params, np.deg2rad(t.yaw[0]), False, force)

    def err(self, x, **kw):
        out = self.run(x, **kw)
        return np.interp(self.turn.t, self.grid, np.rad2deg(out[:, 2])) - self.turn.yaw, bool((np.abs(out[:, 1]) > out[:, 0]).any())


def residual(cases, x, **kw):
    return np.concatenate([c.err(x, **kw)[0] for c in cases])


def rmse(e):
    return float(np.sqrt(np.mean(e**2)))


def per_turn(cases, x, **kw):
    sse, n, ext = [], [], []
    for c in cases:
        e, flag = c.err(x, **kw)
        sse.append(e @ e); n.append(len(e)); ext.append(flag)
    return np.array(sse), np.array(n), np.array(ext)


def steady_law(x, p, r, u, bank=0.0):
    """Steering-wheel degrees the model needs for steady yaw rate r (rad/s) at speed u, no longitudinal force."""
    mu_f, cf, mu_r, cr = x[4 + 2 * p], x[5 + 2 * p], x[2], x[3]
    g = (r * u * np.cos(bank) - G * np.sin(bank)) / G
    af = mu_f / cf * np.arctanh(np.clip(g / mu_f, -0.999999, 0.999999))
    ar = mu_r / cr * np.arctanh(np.clip(g / mu_r, -0.999999, 0.999999))
    return x[0] / D2R * (L * r / u + af - ar)
