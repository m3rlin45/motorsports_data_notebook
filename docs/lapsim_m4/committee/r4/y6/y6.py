"""Y6 (round 4): the path's turn rate as a second fit residual beside the yaw rate.

    import sys; sys.path.insert(0, "<committee>/r4/y6"); import y6
    fits, spec = y6.fit(sample, extra, lam=1.0)                      # rear grip and stiffness free, stiffness bound 150
    fits, spec = y6.fit(sample, extra, lam=0.0, rear_grip=2.0, rear_stiffness=35.0, stiff_upper=45.0)   # V1 again

h.fit hardcodes the yaw residual, so its loop is copied here (residual, weighting, forward-difference Jacobian, least_squares
call and its settings are h.fit's); nothing in data/ is edited. Layout, bounds and starts come from candidate.pinned.

Objective = sum over (date, type) labels of w_label * [ RMSE_yaw + lam * (S_YAW / S_PATH) * RMSE_path ], w as candidate.score_labels.
RMSE_path is over the fixes of the label where the model's path turn rate exists (a full 0.25 s of simulation either side)
and the measured one is finite. With lam = 0 the residual vector is h.fit's, element for element.

Model path turn rate (deg/s): centred difference over SMOOTH_S (0.5 s) of the model's course, heading + atan2(v, u), read off
the 5 ms grid; that is the operation frame.ground_series applies to the GPS course to make lat_g.
Measured path turn rate (deg/s): degrees(lat_g * g / max(speed, 8)), as merit.py forms it. lat_g is a residual only.
"""

import math
import sys
from pathlib import Path

import numpy as np
import pandas as pd

COMMITTEE = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import geometry  # noqa: E402

HALF = geometry.SMOOTH_S / 2.0
G = 9.80665
S_YAW = 6.0   # % of rms yaw that does not repeat between laps, V1's yaw residual (r4/m4-numerics/out_checks6.txt, E2)
S_PATH = 7.6  # the same for gyro minus GPS path rate (E2: 7.3 and 7.8 on its two tolerances)
RATIO = S_YAW / S_PATH
SLIDE_STEER, SLIDE_YAW, FIX_S = 20.0, 8.0, 0.04


def path_measured(turn, lat_g):
    return np.degrees(np.asarray(lat_g, dtype=float) * G / np.maximum(turn.speed, 8.0))


def path_mask(turn, measured):
    t = turn.t
    return np.isfinite(measured) & (t - t[0] >= HALF - 1e-9) & (t[-1] - t >= HALF - 1e-9)


def path_model(case, out):
    """Model path turn rate at the turn's fixes (deg/s); meaningless within HALF of either end (mask those)."""
    course = out[:, 3] + np.arctan2(out[:, 1], out[:, 0])
    t = case.turn.t
    return np.rad2deg((np.interp(t + HALF, case.grid, course) - np.interp(t - HALF, case.grid, course)) / (2.0 * HALF))


def targets(frame, extra):
    """Per turn of the frame: (measured path turn rate, mask of fixes used by the second part)."""
    out = []
    for r in frame.itertuples():
        measured = path_measured(r.turn, extra.lat_g[r.window_id])
        out.append((measured, path_mask(r.turn, measured)))
    return out


def fit(sample, extra, lam=1.0, *, rear_grip=None, rear_stiffness=None, stiff_upper=150.0, starts=None, max_nfev=200,
        opt=c.A, step=0.005):
    """One result per start, best first, and candidate.pinned's spec. Each result: theta, values, xs, rmse (the objective
    divided by the sum of label weights, as h.fit reports it), yaw and path (the two parts, same normalisation, path not
    multiplied by lam * RATIO), cost, nfev, njev, status, optimality, start."""
    from scipy.optimize import least_squares
    from threadpoolctl import threadpool_limits

    names = h.periods(sample)
    spec = c.pinned(names, opt, rear_grip, rear_stiffness, stiff_upper)
    expand, lower, upper = spec["expand"], spec["lower"], spec["upper"]
    starts = spec["starts"] if starts is None else starts
    labels, weights = c.score_labels(sample)
    cases = h.prepare(sample, opt, 0.0, step)
    target = targets(sample, extra)
    groups = {}
    for i, label in enumerate(labels):
        groups.setdefault(label, []).append(i)
    weight = {g: float(weights[g]) for g in groups}
    total = sum(weight.values())
    factor = lam * RATIO
    memo = {}

    def simulate(i, x6, o):
        out = h.run(cases[i], x6, o)
        measured, mask = target[i]
        return h.yaw_error(cases[i], out), (path_model(cases[i], out) - measured)[mask]

    def raw(theta):
        key = theta.tobytes()
        if key not in memo:
            memo.clear()
            xs, o = expand(theta)
            memo[key] = [simulate(i, xs[cs.period], o) for i, cs in enumerate(cases)], xs, o
        return memo[key]

    def weigh(errors, scale_by=1.0):
        out = list(errors)
        for g, members in groups.items():
            e = np.concatenate([errors[i] for i in members])
            if not len(e):
                continue
            scale = math.sqrt(weight[g] * scale_by / (len(e) * math.sqrt(np.mean(e**2) + 1e-12)))
            for i in members:
                out[i] = errors[i] * scale
        return np.concatenate(out)

    def stack(pairs):
        yaw = weigh([p[0] for p in pairs])
        if not factor:
            return yaw
        return np.concatenate([yaw, weigh([p[1] for p in pairs], factor)])

    def residual(theta):
        return stack(raw(theta)[0])

    def jacobian(theta):
        pairs, xs, o = raw(theta)
        base = stack(pairs)
        jac = np.zeros((len(base), len(theta)))
        for k in range(len(theta)):
            trial = theta.copy()
            trial[k] += 1e-6
            xs2, o2 = expand(trial)
            everything = not np.array_equal(o2, o)
            moved = [
                simulate(i, xs2[cs.period], o2)
                if everything or not np.array_equal(xs2[cs.period], xs[cs.period])
                else pairs[i]
                for i, cs in enumerate(cases)
            ]
            jac[:, k] = (stack(moved) - base) / 1e-6
        return jac

    results = []
    for start in starts:
        start = np.asarray(start, dtype=float)
        with threadpool_limits(limits=1, user_api="blas"):
            f = least_squares(residual, start, jac=jacobian, bounds=(lower, upper), x_scale="jac", ftol=1e-5, max_nfev=max_nfev)
        pairs = raw(f.x)[0]
        yaw = float(np.sum(weigh([p[0] for p in pairs]) ** 2) / total)
        path = float(np.sum(weigh([p[1] for p in pairs]) ** 2) / total)
        r = dict(theta=f.x, rmse=float(np.sum(f.fun**2) / total), yaw=yaw, path=path, cost=float(f.cost), nfev=f.nfev,
                 njev=f.njev, status=f.status, optimality=float(f.optimality), start=start)
        r["xs"] = expand(f.x)[0]
        r["values"] = dict(zip(spec["layout"], (float(v) for v in f.x)))
        results.append(r)
    return sorted(results, key=lambda r: r["cost"]), spec


def runs(flag):
    """(first index, length) of every run of True."""
    edges = np.flatnonzero(np.diff(np.concatenate([[0], flag.astype(np.int8), [0]])))
    return [(int(a), int(b - a)) for a, b in zip(edges[::2], edges[1::2])]


def counter(steer, yaw):
    """The frozen flag's condition per fix (merit.counter_run), for a measured or a simulated yaw."""
    return (np.abs(steer) > SLIDE_STEER) & (np.abs(yaw) > SLIDE_YAW) & (np.sign(steer) != np.sign(yaw))


def trace(frame, xs, extra, opt=c.A):
    """One row per turn at the given values: yaw squared error (as h.evaluate's sse), the path part, sideslip-rate sums,
    largest simulated sideslip, and the frozen flag applied to the simulated yaw against the measured one."""
    rows = []
    for r, case in zip(frame.itertuples(), h.prepare(frame, opt)):
        turn = case.turn
        t = turn.t
        out = h.run(case, np.asarray(xs[case.period], dtype=float), opt)
        sim = np.interp(t, case.grid, np.rad2deg(out[:, 2]))
        error = sim - turn.yaw
        measured = path_measured(turn, extra.lat_g[r.window_id])
        mask = path_mask(turn, measured)
        model = path_model(case, out)
        beta = np.interp(t, case.grid, np.rad2deg(np.arctan2(out[:, 1], out[:, 0])))
        row = dict(window_id=r.window_id, date=r.date, kind=r.kind, period=r.period, samples=len(t), sse=float(error @ error),
                   extreme=h.is_extreme(out), beta_max=float(np.abs(beta).max()), path_n=int(mask.sum()))
        e = (model - measured)[mask]
        row["path_sse"] = float(e @ e)
        row["path_yaw2"] = float(turn.yaw[mask] @ turn.yaw[mask])
        row["yaw_sse_masked"] = float(error[mask] @ error[mask])
        # sideslip rate, kept as yaw minus path on both sides (numerics B4): a, model path = yaw + gradient of sideslip at the fixes
        ok = np.isfinite(measured)
        slip_measured = (turn.yaw - measured)[ok]
        slip_model = -np.gradient(beta, t)[ok]
        row.update(a_n=int(ok.sum()), a_meas2=float(slip_measured @ slip_measured), a_model2=float(slip_model @ slip_model),
                   a_cross=float(slip_model @ slip_measured), a_sse=float((slip_model - slip_measured) @ (slip_model - slip_measured)))
        # b, the same with the model's path through the 0.5 s centred difference, on the fixes of the second part
        slip_measured = (turn.yaw - measured)[mask]
        slip_model = (sim - model)[mask]
        row.update(b_meas2=float(slip_measured @ slip_measured), b_model2=float(slip_model @ slip_model),
                   b_cross=float(slip_model @ slip_measured), b_sse=float((slip_model - slip_measured) @ (slip_model - slip_measured)))
        # the frozen flag on measured and on simulated yaw
        real = runs(counter(turn.steer, turn.yaw))
        mine = [(a, n) for a, n in runs(counter(turn.steer, sim)) if n * FIX_S >= merit.SLIDE_S - 1e-9]
        row["sim_counter_s"] = max((n for _, n in runs(counter(turn.steer, sim))), default=0) * FIX_S
        row["sim_flag"] = bool(mine)
        row["meas_counter_s"] = max((n for _, n in real), default=0) * FIX_S
        row["onset_error"] = np.nan
        if real and mine:
            a0 = max(real, key=lambda an: (an[1], -an[0]))[0]          # first of the longest measured runs
            gaps = [float(t[a] - t[a0]) for a, _ in mine]
            row["onset_error"] = min(gaps, key=abs)
        rows.append(row)
    return pd.DataFrame(rows)
