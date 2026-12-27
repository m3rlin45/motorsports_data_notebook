
"""Shared helpers for the m4-physics round-1 checks. Training fold data only."""
import sys
import numpy as np, pandas as pd
sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
from loader import train  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import bicycle, turns  # noqa: E402

G = bicycle.G
CAR = "Inferno 86"
L, SHARE, H, BIAS = bicycle.GEOMETRY[CAR]
A, B = L * (1 - SHARE), L * SHARE
DOCS = "/home/dev/worktrees/motorsports_data_notebook/m4-base/docs/lapsim_m4/"
PERIODS = ["Inferno 86 A", "Inferno 86 B", "Inferno 86 C"]


def selected(arm, fold):
    b = pd.read_csv(DOCS + "M4-balanced.csv")
    s = b[(b.arm == arm) & (b.fold == fold)].sort_values("training_loss").iloc[0]
    return np.array([s[f"x{i}"] for i in range(10)])


def shared_ids(fold):
    b = pd.read_csv(DOCS + "M4-balanced.csv")
    return list(b[(b.arm == "shared") & (b.fold == fold)].window_id)


def tires(x, fourth=False):
    return {p: bicycle.Tire(x[0], x[1], x[2], x[3], x[4 + 2 * i], x[5 + 2 * i], fourth) for i, p in enumerate(PERIODS)}


def sim(turn, tire):
    """yaw deg/s at logged times, extreme flag (|v|>u at any 5 ms step), max |beta| deg."""
    t, state, _ = bicycle.simulate(turn, tire, CAR)
    yaw = np.interp(turn.t, t, np.rad2deg(state[:, 2]))
    return yaw, bool(np.any(np.abs(state[:, 1]) > state[:, 0])), float(np.degrees(np.max(np.abs(np.arctan2(state[:, 1], state[:, 0])))))


def effort_of(turn):
    grade = np.zeros_like(turn.t) if turn.grade is None else turn.grade
    return np.gradient(turn.speed, turn.t) + G * grade


def steady_law_yaw(turn, tire, effort=None):
    """Closed-form steady state of bicycle._forces (yaw accel = 0, v-dot = 0, small angles, front force not rotated):
    steer/ratio = L r/u + alpha_f - alpha_r, each axle carrying its static share of the tire lateral force.
    Returns yaw in deg/s at the logged times (delayed steering as in simulate)."""
    t, u = turn.t, turn.speed
    bank = np.zeros_like(t) if turn.bank is None else turn.bank
    eff = effort_of(turn) if effort is None else effort
    gx = eff / G
    drive, loss = np.maximum(0, eff), np.maximum(0, -eff)
    fx, rx = -BIAS * loss, drive - (1 - BIAS) * loss
    lf = G * np.clip(SHARE - H * gx, 0, 1)
    lr = G - lf
    free_f = np.sqrt(np.maximum(0, (lf * tire.front_grip) ** 2 - np.clip(fx, -lf * tire.front_grip, lf * tire.front_grip) ** 2))
    free_r = np.sqrt(np.maximum(0, (lr * tire.rear_grip) ** 2 - np.clip(rx, -lr * tire.rear_grip, lr * tire.rear_grip) ** 2))
    delta = np.deg2rad(np.interp(t - tire.delay, t, turn.steer)) / tire.ratio

    def need(r):
        ay = u * r * np.cos(bank) - G * np.sin(bank)
        zf = np.arctanh(np.clip(SHARE * ay / np.maximum(free_f, 1e-9), -0.999999, 0.999999))
        zr = np.arctanh(np.clip((1 - SHARE) * ay / np.maximum(free_r, 1e-9), -0.999999, 0.999999))
        af = zf * free_f / (lf * tire.front_stiffness)
        ar = zr * free_r / (lr * tire.rear_stiffness)
        return L * r / u + af - ar

    # Search only below the first axle to saturate (the law is monotone there); beyond it there is no steady state.
    cap = 0.999999 * np.minimum(free_f / SHARE, free_r / (1 - SHARE))
    to_r = lambda ay: (ay + G * np.sin(bank)) / (u * np.cos(bank))
    lo, hi = -np.ones(len(t)), np.ones(len(t))
    for _ in range(40):
        mid = (lo + hi) / 2
        low = need(to_r(mid * cap)) < delta
        lo, hi = np.where(low, mid, lo), np.where(low, hi, mid)
    return np.rad2deg(to_r((lo + hi) / 2 * cap))


def formula_params(df):
    out = {}
    mu = turns.MU[CAR]
    for p in PERIODS:
        ex = [w for w in df.turn if w.period == p]
        f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in ex]
        t, speed, yaw, steer = map(np.concatenate, zip(*f))
        out[p] = (mu, *turns.fit(t, speed, yaw, steer, mu))
    return out


def formula_yaw(turn, par):
    return np.degrees(turns.predict(turn.t, turn.speed, turn.steer, np.radians(turn.yaw[0]), *par))
