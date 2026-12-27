"""Y7 step 2. The feature table, one row per fix, per rotation. Every feature at time t is built from samples at or before t
(zero-order hold on the fix clock), except V1's own simulated outputs, which use the shipped effort (a centred difference of
speed over one fix). Never used: gyro, accelerometers, lateral g, course, x, y, lap, turn type, flag, session, circuit.
Signed quantities are multiplied by s(t) = the sign of V1's simulated yaw rate at t, and the target too (mirror symmetry);
s itself is a feature. usage: features.py [debug]"""
import json
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context

import numpy as np
import pandas as pd

import y7lib as L


def lag_indices(t):
    out = []
    for lag in L.LAGS:
        idx = np.searchsorted(t, t - lag + 1e-6, "right") - 1
        out.append((np.maximum(idx, 0), (t - lag) >= t[0] - 1e-6))
    return out


def lagged(x, lags, sign=None):
    cols = []
    for idx, ok in lags:
        v = np.where(ok, x[idx], np.nan)
        cols.append(v if sign is None else v * sign)
    return cols


def back(x, t, lags, which):
    """Backward difference quotient over the listed lag positions (index into L.LAGS)."""
    cols = []
    for j in which:
        idx, ok = lags[j]
        dt = np.maximum(t - t[idx], 1e-3)
        cols.append(np.where(ok & (idx < np.arange(len(t))), (x - x[idx]) / dt, np.nan))
    return cols


def since(event, t):
    """Seconds since the last fix where event was true (NaN before the first)."""
    last = np.maximum.accumulate(np.where(event, t, -np.inf))
    return np.where(np.isfinite(last), t - last, np.nan)


def roll(x, n, how):
    return getattr(pd.Series(x).rolling(n + 1, min_periods=1), how)().to_numpy()


def light(e, turn):
    """Fit-date fixes used for the reference rpm/speed of a gear: light throttle, no brake, no gear change within 0.3 s."""
    gear = np.asarray(e.gear, dtype=float)
    change = np.r_[False, gear[1:] != gear[:-1]]
    near = np.convolve(change.astype(float), np.ones(15), "same") > 0
    return (gear > 0) & (e.throttle >= 0.05) & (e.throttle <= 0.4) & (e.brake < 0.5) & ~near & (e.rpm > 500) & (turn.speed > 5)


def window(turn, e, sim, ref, period_code):
    t = turn.t
    n = len(t)
    steer, speed = turn.steer, turn.speed
    bank = np.zeros(n) if turn.bank is None else turn.bank
    grade = np.zeros(n) if turn.grade is None else turn.grade
    p = sim.pred
    s = np.where(p < 0, -1.0, 1.0)
    lags = lag_indices(t)
    F = {}

    def put(prefix, cols, names):
        for c, name in zip(cols, names):
            F[f"{prefix}.{name}"] = c

    lagnames = [f"{int(round(lag * 100)):03d}" for lag in L.LAGS]
    # T0: steering, speed, bank, grade, and V1's own outputs (functions of those and of the first yaw sample)
    put("T0", lagged(steer, lags, s), [f"steer_{x}" for x in lagnames])
    put("T0", lagged(speed, lags), [f"speed_{x}" for x in lagnames])
    put("T0", lagged(bank, lags, s), [f"bank_{x}" for x in lagnames])
    put("T0", lagged(grade, lags), [f"grade_{x}" for x in lagnames])
    put("T0", lagged(p, lags, s), [f"v1yaw_{x}" for x in lagnames])
    put("T0", lagged(sim.beta, lags, s), [f"v1beta_{x}" for x in lagnames])
    put("T0", lagged(sim.lat, lags, s), [f"v1lat_{x}" for x in lagnames])
    F["T0.tau"] = t - t[0]
    F["T0.s"] = s
    F["T0.period"] = np.full(n, float(period_code))
    put("T0", back(speed, t, lags, (1, 5, 8, 11)), ["acc_004", "acc_020", "acc_048", "acc_100"])
    put("T0", [c * s for c in back(steer, t, lags, (1, 3, 6))], ["steerrate_004", "steerrate_012", "steerrate_028"])
    for j in (0, 5, 8, 11):
        idx, ok = lags[j]
        F[f"T0.steer_speed_{lagnames[j]}"] = np.where(ok, steer[idx] * speed[idx], np.nan) * s
        F[f"T0.steer_speed2_{lagnames[j]}"] = np.where(ok, steer[idx] * speed[idx] ** 2, np.nan) * s
    rate = np.abs(np.r_[0.0, np.diff(steer) / np.maximum(np.diff(t), 1e-3)])
    for sec, m in L.ROLL:
        tag = f"{int(round(sec * 100)):03d}"
        hi, lo = roll(steer, m, "max"), roll(steer, m, "min")
        F[f"T0.steer_max_{tag}"] = np.where(s > 0, hi, -lo)
        F[f"T0.steer_min_{tag}"] = np.where(s > 0, lo, -hi)
        F[f"T0.steerrate_max_{tag}"] = roll(rate, m, "max")
    F["T0.since_steer_sign"] = since(np.r_[False, np.sign(steer[1:]) * np.sign(steer[:-1]) < 0], t)
    # T1: throttle, brake pressure, gear
    throttle, brake = np.asarray(e.throttle, dtype=float), np.asarray(e.brake, dtype=float)
    gear = np.asarray(e.gear, dtype=float) if e.has_gear else np.full(n, np.nan)
    put("T1", lagged(throttle, lags), [f"throttle_{x}" for x in lagnames])
    put("T1", lagged(brake, lags), [f"brake_{x}" for x in lagnames])
    put("T1", lagged(gear, lags), [f"gear_{x}" for x in lagnames])
    put("T1", back(throttle, t, lags, (1, 5)), ["throttlerate_004", "throttlerate_020"])
    put("T1", back(brake, t, lags, (1, 5)), ["brakerate_004", "brakerate_020"])
    for sec, m in L.ROLL:
        tag = f"{int(round(sec * 100)):03d}"
        F[f"T1.throttle_max_{tag}"] = roll(throttle, m, "max")
        F[f"T1.throttle_min_{tag}"] = roll(throttle, m, "min")
        F[f"T1.brake_max_{tag}"] = roll(brake, m, "max")
    F["T1.since_gear_change"] = since(np.r_[False, gear[1:] != gear[:-1]] & np.isfinite(gear), t) if e.has_gear else np.full(n, np.nan)
    # T2: engine rpm (with gear and speed: driveline ratio and driven-wheel slip)
    if e.has_rpm:
        rpm = np.asarray(e.rpm, dtype=float)
        ratio = np.log(np.maximum(rpm, 1.0) / np.maximum(speed, 1.0))
        base = np.array([ref.get(g, np.nan) for g in gear])
        slip = np.exp(ratio - base) - 1.0
    else:
        rpm = ratio = slip = np.full(n, np.nan)
    put("T2", lagged(rpm, lags), [f"rpm_{x}" for x in lagnames])
    put("T2", lagged(ratio, lags), [f"logratio_{x}" for x in lagnames])
    put("T2", lagged(slip, lags), [f"slip_{x}" for x in lagnames])
    put("T2", back(rpm, t, lags, (1, 5)), ["rpmrate_004", "rpmrate_020"])
    put("T2", [c for c in back(ratio, t, lags, (5, 8, 11))], ["logratiorate_020", "logratiorate_048", "logratiorate_100"])
    for sec, m in L.ROLL:
        tag = f"{int(round(sec * 100)):03d}"
        top = roll(np.nan_to_num(slip, nan=-9.0), m, "max")
        F[f"T2.slip_max_{tag}"] = np.where(top < -8, np.nan, top)
    names = list(F)
    return names, np.column_stack([F[k] for k in names]).astype(np.float32), s


def one(job):
    k, debug = job
    import merit

    dev = L.frame(debug)
    ex = merit.extra()
    sim = pd.read_pickle(L.work(debug) / f"sim_r{k}.pkl").set_index("window_id")
    # reference rpm/speed per gear from the rotation's fit dates
    pile = {}
    for r in dev[dev.grp != k].itertuples():
        e = ex.loc[r.window_id]
        if not (e.has_rpm and e.has_gear):
            continue
        ok = light(e, r.turn)
        ratio = np.log(np.maximum(e.rpm, 1.0) / np.maximum(r.turn.speed, 1.0))
        for g in np.unique(e.gear[ok]):
            pile.setdefault(float(g), []).append(ratio[ok & (e.gear == g)])
    ref = {g: float(np.median(np.concatenate(v))) for g, v in pile.items() if sum(map(len, v)) >= 200}
    codes = {name: i for i, name in enumerate(sorted(dev.period.unique()))}
    blocks, meta, wins, names = [], [], [], None
    row0 = 0
    for i, r in enumerate(dev.itertuples()):
        turn, e, sm = r.turn, ex.loc[r.window_id], sim.loc[r.window_id]
        names, X, s = window(turn, e, sm, ref, codes[r.period])
        n = len(turn.t)
        blocks.append(X)
        meta.append(np.column_stack([np.full(n, i), np.arange(n), turn.t - turn.t[0], turn.yaw, sm.pred, s, sm.pred_k, sm.pred_g]))
        run_s, run_i = L.run_of(turn.steer, turn.yaw)
        wins.append(dict(window_id=r.window_id, sid=r.sid, date=r.date, circuit=r.circuit, period=r.period, kind=r.kind, grp=r.grp, samples=n, row0=row0,
                         has_rpm=bool(e.has_rpm), has_gear=bool(e.has_gear), lap0=float(np.asarray(e.lap)[0]), xm=float(np.mean(e.x)), ym=float(np.mean(e.y)),
                         run_s=run_s, run_i=run_i, v1_finite=sm.finite, v1_extreme=sm.extreme, g_finite=sm.g_finite, g_extreme=sm.g_extreme,
                         g_beta_max=sm.g_beta_max, g_run_s=sm.g_run_s, g_run_i=sm.g_run_i))
        row0 += n
    out = L.work(debug)
    np.save(out / f"X_r{k}.npy", np.concatenate(blocks))
    np.save(out / f"rows_r{k}.npy", np.concatenate(meta))  # columns: win, fix, tau, yaw, v1, s, v1 at stiffness 25, v1 at grip 1.35
    pd.DataFrame(wins).to_pickle(out / f"wins_r{k}.pkl")
    (out / "names.json").write_text(json.dumps(names))
    (out / f"ref_r{k}.json").write_text(json.dumps(ref))
    return k, row0, len(names), ref


if __name__ == "__main__":
    debug = "debug" in sys.argv
    jobs = [(k, debug) for k in ((1,) if debug else (1, 2, 3))]
    with ProcessPoolExecutor(min(3, len(jobs)), mp_context=get_context("spawn")) as pool:
        for res in pool.map(one, jobs):
            print(res)
