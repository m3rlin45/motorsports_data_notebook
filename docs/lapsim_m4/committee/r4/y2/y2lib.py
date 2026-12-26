"""Y2 library (round 4): onset of a slide from measured sideslip rate (a label), same-place passes, driven-wheel slip, causal
lead-in features. Development data only; nothing here reads chair_only/. Definitions are those of r4/y2/header_frozen.md."""
import sys
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pandas as pd
from scipy.spatial import cKDTree

HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "data"))
G = 9.80665
DT = 0.04
MIN_HIST = 13      # fixes of the window before the decision fix (0.52 s)
RADIUS = 6.0       # m, "same place"
SEED = 814
NBOOT = 2000
ROT_OF_FOLD = {0: 1, 1: 1, 6: 1, 2: 2, 3: 2, 4: 3, 8: 3}
LONG_FIX, FLAG_FIX = 8, 3   # 0.3 s or more is 8 fixes or more; the frozen flag (0.12 s) is 3 fixes


def prep(a):
    a.n = len(a.t)
    c = (np.abs(a.steer) > 20) & (np.abs(a.yaw) > 8) & (np.sign(a.steer) != np.sign(a.yaw))
    d = np.diff(np.concatenate([[0], c.astype(int), [0]]))
    s, e = np.flatnonzero(d == 1), np.flatnonzero(d == -1)
    a.runs = [(int(i), int(j - i)) for i, j in zip(s, e)]
    a.best = max([n for _, n in a.runs], default=0)
    gear = a.gear
    change = np.flatnonzero(np.concatenate([[False], np.diff(gear) != 0]))
    near8 = np.zeros(a.n, bool); near12 = np.zeros(a.n, bool)
    for i in change:
        near8[max(0, i - 8):i + 9] = True; near12[max(0, i - 12):i + 13] = True
    a.valid = np.isfinite(a.rpm) & np.isfinite(gear) & (gear >= 1) & (a.speed > 8) & (a.rpm > 1500) & ~near8
    a.rps = np.where(a.valid, a.rpm / np.maximum(a.speed, 1.0), np.nan)
    acc = np.gradient(a.speed, a.t) / G
    a.cal = a.valid & ~near12 & (a.thr < 0.3) & (a.brk < 1.0) & (np.abs(acc) < 0.15) & (a.speed > 10)
    return a


def load(ids=None):
    """One record per development window, in the order of harness.dev()."""
    import harness as h
    import merit

    dev = h.dev()
    w = merit.windows().set_index("window_id")
    ex = merit.extra()
    if ids is not None:
        dev = dev[dev.window_id.isin(set(ids))].reset_index(drop=True)
    f = lambda v: np.asarray(v, dtype=float)
    out = []
    for r in dev.itertuples():
        t, e = r.turn, ex.loc[r.window_id]
        a = SimpleNamespace(wid=r.window_id, date=r.date, sid=r.sid, circuit=r.circuit, period=r.period, kind=r.kind, fold=int(r.fold),
                            rot=ROT_OF_FOLD[int(r.fold)], counter_s=float(w.counter_s[r.window_id]), group=str(w.group[r.window_id]),
                            t=f(t.t), speed=f(t.speed), steer=f(t.steer), yaw=f(t.yaw), bank=f(t.bank), grade=f(t.grade),
                            lat=f(e.lat_g), lon=f(e.long_g), lat_acc=f(e.lat_acc), thr=f(e.throttle), brk=f(e.brake), rpm=f(e.rpm),
                            gear=np.round(f(e.gear)), x=f(e.x), y=f(e.y))
        out.append(prep(a))
    return out


def onset(a, lat=None):
    """Physics's onset (d06_onset.py), for a flagged window. lat: the lateral-g series of the label (default GPS lat_g)."""
    lat = a.lat if lat is None else lat
    best, run, end = 0, 0, -1
    c = (np.abs(a.steer) > 20) & (np.abs(a.yaw) > 8) & (np.sign(a.steer) != np.sign(a.yaw))
    for j, flag in enumerate(c):
        run = run + 1 if flag else 0
        if run > best:
            best, end = run, j
    i0, i1 = end - best + 1, end
    u = np.maximum(a.speed, 8)
    rate = a.yaw - np.degrees(lat * G / u)
    beta = np.concatenate([[0.0], np.cumsum(0.5 * (rate[1:] + rate[:-1]) * np.diff(a.t))])
    s = float(np.sign(np.mean(a.yaw[i0:i1 + 1])))
    bs = s * beta
    lo_, hi_ = max(0, i0 - 12), min(a.n - 1, i1 + 5)
    pk = lo_ + int(np.argmax(bs[lo_:hi_ + 1]))
    lo0 = max(0, pk - 50)
    lo = lo0 + int(np.argmin(bs[lo0:pk + 1]))
    swing = float(bs[pk] - bs[lo])
    below = np.flatnonzero(bs[lo:pk + 1] - bs[lo] < 0.15 * swing)
    on = lo + (int(below[-1]) if len(below) else 0)
    return SimpleNamespace(i0=i0, i1=i1, best=best, s=s, pk=pk, lo=lo, on=on, swing=swing)


def build(W):
    """Onsets of the flagged windows, flagged intervals per session, a position tree per circuit."""
    flag = []
    R = {}
    for i, a in enumerate(W):
        for j, n in a.runs:
            if n >= FLAG_FIX:
                R.setdefault(a.sid, []).append((a.t[j], a.t[j + n - 1]))
        if a.best >= FLAG_FIX:
            o = onset(a); o.i = i; o.long = a.best >= LONG_FIX
            flag.append(o)
            R.setdefault(a.sid, []).append((a.t[o.on], a.t[o.i1]))
    R = {k: np.array(v) for k, v in R.items()}
    T = {}
    for c in sorted({a.circuit for a in W}):
        idx = [i for i, a in enumerate(W) if a.circuit == c]
        pts = np.concatenate([np.column_stack([W[i].x, W[i].y]) for i in idx])
        owner = np.concatenate([np.full(W[i].n, i) for i in idx]); fix = np.concatenate([np.arange(W[i].n) for i in idx])
        ok = np.isfinite(pts).all(1)
        T[c] = (cKDTree(pts[ok]), owner[ok], fix[ok])
    return SimpleNamespace(flag=flag, R=R, T=T)


def flagged_near(R, sid, t0, within=1.0):
    r = R.get(sid)
    return r is not None and bool(np.any((r[:, 0] <= t0 + within) & (r[:, 1] >= t0 - within)))


def heading(a, m):
    lo, hi = max(m - 3, 0), min(m + 3, a.n - 1)
    v = np.array([a.x[hi] - a.x[lo], a.y[hi] - a.y[lo]])
    n = float(np.hypot(*v))
    return v / n if n > 0 else v


def passes(W, B, i, d, on):
    """Other windows passing within RADIUS of window i's fix d, same direction. One row per window:
    (j, m, mo, at_onset_place, flagged within 1 s of the onset place). m: its fix nearest to the place of fix d; mo: nearest to
    the place of fix on."""
    a = W[i]
    P, Po, v = (a.x[d], a.y[d]), (a.x[on], a.y[on]), heading(a, d)
    tree, owner, fix = B.T[a.circuit]
    hit = np.asarray(tree.query_ball_point(P, RADIUS), dtype=int)
    out = []
    if not len(hit):
        return out
    ow, fx = owner[hit], fix[hit]
    for j in np.unique(ow):
        if j == i:
            continue
        b = W[j]
        cand = fx[ow == j]
        dist = np.hypot(b.x[cand] - P[0], b.y[cand] - P[1])
        m = int(cand[np.argmin(dist)])
        if float(heading(b, m) @ v) <= 0.5:
            continue
        lo, hi = max(0, m - 40), min(b.n, m + 41)
        do = np.hypot(b.x[lo:hi] - Po[0], b.y[lo:hi] - Po[1])
        mo = lo + int(np.argmin(do))
        at = bool(do.min() <= RADIUS)
        t_o = b.t[mo] if at else b.t[m] + (on - d) * DT
        out.append((int(j), m, mo, at, flagged_near(B.R, b.sid, t_o)))
    return out


def dedupe(anchors):
    """anchors: iterable of (window, fix). One per window and 0.5 s: greedy groups from the first fix, the lower median kept."""
    by = {}
    for j, m in anchors:
        by.setdefault(j, set()).add(m)
    out = []
    for j in sorted(by):
        ms = sorted(by[j]); grp = [ms[0]]
        for m in ms[1:]:
            if m - grp[0] > 12:
                out.append((j, grp[(len(grp) - 1) // 2])); grp = [m]
            else:
                grp.append(m)
        out.append((j, grp[(len(grp) - 1) // 2]))
    return out


# ---------------------------------------------------------------- driven-wheel slip
def ratio_i(W, dates, min_fixes=500):
    """Calibration (i): median rpm over speed per setup period and gear on the calibration fixes of the given dates.
    Returns {period: array by gear}, and under key None the same per gear over all periods. A period-gear cell with under
    min_fixes calibration fixes takes the per-gear value."""
    acc = {}
    for a in W:
        if a.date in dates and a.cal.any():
            for g in np.unique(a.gear[a.cal]):
                v = a.rps[a.cal & (a.gear == g)]
                acc.setdefault((a.period, int(g)), []).append(v); acc.setdefault((None, int(g)), []).append(v)
    periods = sorted({a.period for a in W})
    K = {p: np.full(8, np.nan) for p in periods + [None]}
    for (p, g), v in acc.items():
        v = np.concatenate(v)
        if len(v) >= min_fixes and 0 < g < 8:
            K[p][g] = np.median(v)
    for p in periods:
        K[p] = np.where(np.isfinite(K[p]), K[p], K[None])
    return K


def ratio_by_session(W, min_fixes=50, part=None):
    """Calibration (ii): median rpm over speed per session and gear on that session's own calibration fixes.
    part: None, or 0 / 1 to use every other window of the session (split-half zero check)."""
    acc, count = {}, {}
    for a in W:
        k = count.get(a.sid, 0); count[a.sid] = k + 1
        if part is not None and k % 2 != part:
            continue
        if a.cal.any():
            for g in np.unique(a.gear[a.cal]):
                acc.setdefault((a.sid, int(g)), []).append(a.rps[a.cal & (a.gear == g)])
    out = {}
    for key, v in acc.items():
        v = np.concatenate(v)
        if len(v) >= min_fixes:
            out[key] = (float(np.median(v)), len(v))
    return out


def slip_i(a, K, pooled=False):
    g = np.where(np.isfinite(a.gear), a.gear, 0).astype(int).clip(0, 7)
    return a.rps / K[None if pooled else a.period][g] - 1


def slip_ii(a, Ks):
    k = np.array([Ks.get((a.sid, int(g)), (np.nan,))[0] if np.isfinite(g) else np.nan for g in np.unique(a.gear)])
    lut = dict(zip(np.unique(a.gear).tolist(), k))
    return a.rps / np.array([lut.get(g, np.nan) for g in a.gear.tolist()]) - 1


def fit_dates(W, rot):
    return {a.date for a in W if a.rot != rot}


def nmax(v):
    v = v[np.isfinite(v)]
    return float(v.max()) if len(v) else np.nan


# ---------------------------------------------------------------- causal lead-in features
LAGS = (0, 3, 6, 12, 25, 38)
HIST = 26  # fixes kept for slip statistics (d-25 .. d)


def features(a, d, sii=None):
    """Features at decision fix d from fixes 0..d of the window only. Lagged values hold the window's first fix when the lag
    reaches before the window; running statistics use the fixes available. Signed by the steering of the last 0.5 s."""
    s = float(np.sign(np.mean(a.steer[max(d - 12, 0):d + 1]))) or 1.0
    L = lambda v, k: v[max(d - k, 0)]
    st, sp = s * a.steer, a.speed
    ay = sp ** 2 * st / 1000.0
    f = {}
    for k in LAGS:
        f[f"T0_steer_l{k}"] = L(st, k)
    for k in (0, 6, 12, 25, 38):
        f[f"T0_speed_l{k}"] = L(sp, k)
    for k in (3, 6, 12):
        f[f"T0_dsteer_{k}"] = (st[d] - L(st, k)) / (k * DT)
    for k in (6, 12, 25):
        f[f"T0_acc_{k}"] = (sp[d] - L(sp, k)) / (k * DT * G)
    for k in (0, 12):
        f[f"T0_bank_l{k}"] = s * L(a.bank, k); f[f"T0_grade_l{k}"] = L(a.grade, k)
    for k in (0, 6, 12):
        f[f"T0_aykin_l{k}"] = L(ay, k)
    for k in (12, 25, 38):
        f[f"T0_steer_mean_{k}"] = float(st[max(d - k, 0):d + 1].mean())
    seg = st[max(d - 25, 0):d + 1]
    f["T0_steer_max_25"], f["T0_steer_min_25"], f["T0_steer_std_25"] = float(seg.max()), float(seg.min()), float(seg.std())
    f["T0_aykin_max_25"] = float(ay[max(d - 25, 0):d + 1].max())
    for k in LAGS:
        f[f"TH_thr_l{k}"] = L(a.thr, k)
    for k in (6, 12):
        f[f"TH_dthr_{k}"] = (a.thr[d] - L(a.thr, k)) / (k * DT)
    for k in (12, 25):
        f[f"TH_thr_mean_{k}"] = float(a.thr[max(d - k, 0):d + 1].mean())
    f["TH_thr_max_25"] = float(a.thr[max(d - 25, 0):d + 1].max())
    for k in (0, 6, 12, 25):
        f[f"BR_brk_l{k}"] = L(a.brk, k)
    for k in (12, 25, 38):
        f[f"BR_brk_max_{k}"] = float(a.brk[max(d - k, 0):d + 1].max())
    for k in (0, 12, 25):
        f[f"GE_gear_l{k}"] = L(a.gear, k)
    for k in (12, 25):
        g = a.gear[max(d - k, 0):d + 1]
        f[f"GE_changed_{k}"] = float(np.any(g != g[-1]))
    for k in (0, 6, 12):
        f[f"RP_rpm_l{k}"] = L(a.rpm, k); f[f"RP_rps_l{k}"] = L(a.rpm, k) / max(L(sp, k), 8.0)
    # diagnostic only (never an allowed tier): measured motion up to the decision fix
    rate = a.yaw - np.degrees(a.lat * G / np.maximum(sp, 8))
    for k in (0, 6, 12):
        f[f"TX_yaw_l{k}"] = s * L(a.yaw, k); f[f"TX_lat_l{k}"] = s * L(a.lat, k); f[f"TX_ssrate_l{k}"] = s * L(rate, k)
    for k in (12, 25):
        f[f"TX_dbeta_{k}"] = s * float(np.sum(rate[max(d - k, 0):d + 1]) * DT)
    f["TW_t_in"] = d * DT
    idx = np.maximum(d - np.arange(HIST - 1, -1, -1), 0)
    seen = (d - np.arange(HIST - 1, -1, -1)) >= 0
    h_rps = np.where(seen, a.rps[idx], np.nan); h_gear = a.gear[idx]
    h_sii = np.where(seen, sii[idx], np.nan) if sii is not None else np.full(HIST, np.nan)
    return f, h_rps, h_gear, h_sii


def slip_features(S):
    """S: (examples, HIST) slip history ending at the decision fix (NaN: unknown). Lags that reach before the window are NaN."""
    import warnings
    out = {}
    with warnings.catch_warnings():
        warnings.simplefilter("ignore")
        for k in (0, 3, 6, 12):
            out[f"SL_slip_l{k}"] = S[:, HIST - 1 - k]
        out["SL_slip_max_12"] = np.nanmax(S[:, HIST - 13:], axis=1)
        out["SL_slip_max_25"] = np.nanmax(S, axis=1)
        out["SL_slip_mean_12"] = np.nanmean(S[:, HIST - 13:], axis=1)
        out["SL_dslip_6"] = S[:, HIST - 1] - S[:, HIST - 7]
    return pd.DataFrame(out)


# ---------------------------------------------------------------- bootstrap over dates
def date_draws(universe, n=NBOOT, seed=SEED):
    """(n, dates) multiplicities from resampling the dates of the universe with replacement; the same draws for every table."""
    rng = np.random.default_rng(seed)
    u = sorted(set(universe))
    draws = rng.integers(0, len(u), size=(n, len(u)))
    mult = np.zeros((n, len(u)))
    for b in range(n):
        mult[b] = np.bincount(draws[b], minlength=len(u))
    return mult, {d: k for k, d in enumerate(u)}


def interval(v):
    v = np.asarray(v, float); v = v[np.isfinite(v)]
    return (float(np.quantile(v, 0.025)), float(np.quantile(v, 0.975))) if len(v) else (np.nan, np.nan)
