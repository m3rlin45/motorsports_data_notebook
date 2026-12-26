"""Y3 (round 4): held-limit rule on top of V1's saved fits. Shared code: re-simulation of V1, the causal features, the
hold state machine, the fit-date recogniser and the scoring helpers. Imports the frozen harness; edits nothing under data/."""
import pickle
import sys
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit

HERE = Path(__file__).resolve().parent
COMMITTEE = HERE.parent.parent
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402

DT = 0.04
WIN = 75            # trailing window of the reference, fixes (3.0 s)
AHEAD = 25          # arm B: steering read up to 25 fixes (1.0 s) ahead
HOLD_MIN = 8.0      # deg/s: the held rate must be at least this
GAP_MIN = 5.0       # deg/s: the held rate must exceed V1's yaw by this, towards the reference
W_FLOOR = 25.0      # (deg/s)^2: floor of the per-fix loss weight
G = h.G
SHARE = h.GEO[1]
ARRAYS = ["t", "speed", "steer", "yaw", "bank", "grade", "r", "v", "gy", "fyf", "fxr", "fyr", "thr"]
NAMES = ["ref_latg", "age", "sr", "habs", "gap", "sd0", "sd3", "sd6", "sd12", "sd25", "sd_o", "sd_min_o", "sd_max_win", "opp_run",
         "opp_total", "t_since_pos", "u", "u_o", "du12", "sb", "sb_o", "fyf", "fyr", "fyf_o", "fyr_o", "fxr", "fxr_o", "util_f_o",
         "sr_min_o", "dsr3", "sbank", "grade",
         "thr0", "thr6", "thr12", "thr25", "thr_o", "thr_mean_o",
         "sdp3", "sdp6", "sdp9", "sdp12", "sdp18", "sdp25", "sd_min_ahead", "sd_max_ahead", "t_to_pos", "opp_frac_ahead"]
COLUMNS = {"A0": list(range(0, 32)), "A1": list(range(0, 38)), "B": list(range(0, 48))}
GRID = [(on, off, n) for on in (0.5, 0.6, 0.7, 0.8, 0.9, 0.95, 0.98, 0.99, 0.995, 0.998, 0.999) for off in (on, round(on - 0.2, 3)) for n in (1, 3)]
FIRE_MAX = 1.25     # percent of gripping fit turns in which the hold may be applied, at selection
GRIP_SLACK = 0.1    # gripping row on fit dates may not exceed V1's by more than this, at selection
LEARNER = dict(max_iter=300, learning_rate=0.05, max_leaf_nodes=15, min_samples_leaf=100, l2_regularization=1.0, early_stopping=False)


def v1_fit(k, seed):
    return pd.read_pickle(COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_{seed}.pkl")


def simulate(frame, xs, extra, factor=None):
    """Re-simulate V1 on a frame. factor = (index into x6, multiplier) for the 10% checks. Returns meta (one row per window)
    and concatenated per-fix arrays; meta.start / meta.stop index them."""
    cols = {name: [] for name in ARRAYS}
    rows, start = [], 0
    for row, case in zip(frame.itertuples(), h.prepare(frame, c.A)):
        turn = case.turn
        x6 = np.asarray(xs[case.period], dtype=float).copy()
        if factor is not None:
            x6[factor[0]] *= factor[1]
        out = h.run(case, x6, c.A)
        err = h.yaw_error(case, out)
        n = len(turn.t)
        thr = extra.at[row.window_id, "throttle"]
        thr = np.full(n, np.nan) if thr is None else np.asarray(thr, dtype=float)
        if len(thr) != n:
            raise ValueError("throttle not on the turn's clock")
        data = dict(t=turn.t - turn.t[0], speed=turn.speed, steer=turn.steer, yaw=turn.yaw,
                    bank=np.zeros(n) if turn.bank is None else turn.bank, grade=np.zeros(n) if turn.grade is None else turn.grade,
                    r=np.interp(turn.t, case.grid, np.rad2deg(out[:, 2])), thr=thr)
        for name, col in (("v", 1), ("gy", 6), ("fyf", 11), ("fxr", 12), ("fyr", 13)):
            data[name] = np.interp(turn.t, case.grid, out[:, col])
        for name in ARRAYS:
            cols[name].append(np.asarray(data[name], dtype=float))
        rows.append(dict(window_id=row.window_id, date=row.date, kind=row.kind, period=row.period, samples=n, sse=float(err @ err),
                         extreme=h.is_extreme(out), nonfinite=not np.isfinite(out).all(), mu_f=float(x6[4]), start=start, stop=start + n))
        start += n
    return dict(meta=pd.DataFrame(rows), **{name: np.concatenate(v) for name, v in cols.items()})


@njit(cache=True)
def _features(steer, speed, r, v, fyf, fxr, fyr, bank, grade, thr, mu_f, share, g, win, ahead, hold_min, gap_min):
    """One turn. Returns X (candidate fixes filled, others NaN), cand, the held rate h (deg/s) and the reference fix o.
    Columns 0-37 read fixes up to i only; columns 38-47 read the steering up to i + ahead."""
    n = len(r)
    X = np.full((n, 48), np.nan)
    u = np.maximum(speed, 8.0)
    a = np.radians(r) * u
    o = np.zeros(n, np.int64)
    hv = np.zeros(n)
    cand = np.zeros(n, np.bool_)
    for i in range(n):
        lo = max(0, i - win)
        best, m = lo, abs(a[lo])
        for j in range(lo + 1, i + 1):
            if abs(a[j]) > m:
                m, best = abs(a[j]), j
        o[i] = best
        if m == 0.0:
            continue
        s = 1.0 if a[best] > 0 else -1.0
        hold = np.degrees(a[best] / u[i])
        hv[i] = hold
        gap = s * (hold - r[i])
        if abs(hold) < hold_min or gap < gap_min:
            continue
        cand[i] = True
        x = X[i]
        x[0] = m / g
        x[1] = (i - best) * 0.04
        x[2] = s * r[i]
        x[3] = abs(hold)
        x[4] = gap
        x[5] = s * steer[i]
        for q, lag in enumerate((3, 6, 12, 25)):
            if i - lag >= 0:
                x[6 + q] = s * steer[i - lag]
        x[10] = s * steer[best]
        lowest, low_r, count, tsum = s * steer[best], s * r[best], 0, 0.0
        for j in range(best, i + 1):
            lowest = min(lowest, s * steer[j])
            low_r = min(low_r, s * r[j])
            if s * steer[j] < -20.0:
                count += 1
            tsum += thr[j]
        x[11] = lowest
        x[14] = count * 0.04
        x[28] = low_r
        x[37] = tsum / (i - best + 1)
        top = s * steer[lo]
        for j in range(lo, i + 1):
            top = max(top, s * steer[j])
        x[12] = top
        run = 0
        j = i
        while j >= lo and s * steer[j] < -20.0:
            run += 1
            j -= 1
        x[13] = run * 0.04
        since = 0
        j = i
        while j >= lo and s * steer[j] <= 0.0:
            since += 1
            j -= 1
        x[15] = since * 0.04
        x[16] = u[i]
        x[17] = u[best]
        if i - 12 >= 0:
            x[18] = u[i] - u[i - 12]
        x[19] = s * np.degrees(np.arctan2(v[i], u[i]))
        x[20] = s * np.degrees(np.arctan2(v[best], u[best]))
        x[21] = s * fyf[i] / g
        x[22] = s * fyr[i] / g
        x[23] = s * fyf[best] / g
        x[24] = s * fyr[best] / g
        x[25] = fxr[i] / g
        x[26] = fxr[best] / g
        x[27] = abs(fyf[best]) / (g * share * mu_f)
        if i - 3 >= 0:
            x[29] = s * (r[i] - r[i - 3]) / 0.12
        x[30] = s * bank[i]
        x[31] = grade[i]
        x[32] = thr[i]
        for q, lag in enumerate((6, 12, 25)):
            if i - lag >= 0:
                x[33 + q] = thr[i - lag]
        x[36] = thr[best]
        for q, lead in enumerate((3, 6, 9, 12, 18, 25)):
            if lead <= ahead and i + lead < n:
                x[38 + q] = s * steer[i + lead]
        last = min(n - 1, i + ahead)
        if last > i:
            lo_a, hi_a, opp, first = s * steer[i + 1], s * steer[i + 1], 0, -1
            for j in range(i + 1, last + 1):
                lo_a = min(lo_a, s * steer[j])
                hi_a = max(hi_a, s * steer[j])
                if s * steer[j] < -20.0:
                    opp += 1
                if first < 0 and s * steer[j] > 0.0:
                    first = j - i
            x[44] = lo_a
            x[45] = hi_a
            x[46] = (first if first > 0 else ahead + 1) * 0.04
            x[47] = opp / (last - i)
    return X, cand, hv, o


@njit(cache=True)
def _machine(r, speed, o, cand, p, th_on, th_off, n_on):
    """Forward state machine for one turn. The hold starts at the fix where the score has been above th_on for n_on
    consecutive candidate fixes; the reference fix is frozen there; it ends at the first fix that is not a candidate
    (V1 within GAP_MIN of the held rate, or the held rate under HOLD_MIN), or scores under th_off, or whose trailing
    reference is no longer the frozen one. Outside a hold the output is V1's simulated yaw."""
    n = len(r)
    u = np.maximum(speed, 8.0)
    out = r.copy()
    held = np.zeros(n, np.bool_)
    on, ref, count = False, -1, 0
    for i in range(n):
        if not on:
            count = count + 1 if (cand[i] and p[i] > th_on) else 0
            if count >= n_on:
                on, ref = True, o[i]
        elif (not cand[i]) or p[i] < th_off or o[i] != ref:
            on, count = False, 0
        if on:
            out[i] = r[ref] * u[ref] / u[i]
            held[i] = True
    return out, held


def features(sim, ahead=AHEAD):
    """Per-fix features for every window of a simulated frame (concatenated, same indexing as the sim's arrays).
    o is returned as an index into the concatenated arrays."""
    n = len(sim["r"])
    X = np.full((n, 48), np.nan)
    cand = np.zeros(n, bool)
    hv = np.zeros(n)
    o = np.zeros(n, np.int64)
    for m in sim["meta"].itertuples():
        sl = slice(m.start, m.stop)
        X[sl], cand[sl], hv[sl], oo = _features(sim["steer"][sl], sim["speed"][sl], sim["r"][sl], sim["v"][sl], sim["fyf"][sl],
                                                sim["fxr"][sl], sim["fyr"][sl], sim["bank"][sl], sim["grade"][sl], sim["thr"][sl],
                                                m.mu_f, SHARE, G, WIN, ahead, HOLD_MIN, GAP_MIN)
        o[sl] = oo + m.start
    return X, cand, hv, o


def apply_rule(sim, o, cand, p, th_on, th_off, n_on):
    """Run the state machine over every window. Returns the output yaw and the held mask (concatenated)."""
    out = sim["r"].copy()
    held = np.zeros(len(out), bool)
    if not np.isfinite(th_on):
        return out, held
    for m in sim["meta"].itertuples():
        sl = slice(m.start, m.stop)
        out[sl], held[sl] = _machine(sim["r"][sl], sim["speed"][sl], o[sl] - m.start, cand[sl], p[sl], th_on, th_off, n_on)
    return out, held


def per_window(sim, out, held=None):
    """Squared-error sum per window of an output yaw, and whether a hold was applied at any fix."""
    e2 = (out - sim["yaw"]) ** 2
    starts = sim["meta"].start.to_numpy()
    table = sim["meta"][["window_id", "date", "kind", "period", "samples"]].copy()
    table["sse"] = np.add.reduceat(e2, starts)
    if held is not None:
        table["fired"] = np.add.reduceat(held.astype(np.int64), starts) > 0
    return table


def learner(seed):
    from sklearn.ensemble import HistGradientBoostingClassifier

    return HistGradientBoostingClassifier(random_state=seed, **LEARNER)


def labels(sim, hv, cand):
    """Fit dates only. Label 1: the held rate is closer to the measured yaw than V1's and the turn carries the measured
    flag. Weight: |difference of squared errors|, floored."""
    w = merit.windows().set_index("window_id")
    flagged = np.repeat((w.loc[sim["meta"].window_id, "group"] == "sliding").to_numpy(), sim["meta"].samples.to_numpy())
    b = (sim["r"] - sim["yaw"]) ** 2 - (hv - sim["yaw"]) ** 2
    return ((b > 0) & flagged)[cand].astype(int), np.maximum(np.abs(b), W_FLOOR)[cand], b


def build_rule(sim, arm, seed, splits=5, log=print):
    """The recogniser of one arm on one rotation's fit frame: out-of-fold scores (folds by date), the operating point
    from GRID, and the final learner on every candidate fix of the frame."""
    from sklearn.model_selection import GroupKFold

    X, cand, hv, o = features(sim)
    cols = COLUMNS[arm]
    y, wgt, _ = labels(sim, hv, cand)
    Xc = X[cand][:, cols]
    dates = np.repeat(sim["meta"].date.astype(str).to_numpy(), sim["meta"].samples.to_numpy())[cand]
    oof = np.zeros(len(y))
    for train, test in GroupKFold(n_splits=splits).split(Xc, y, dates):
        if len(np.unique(y[train])) < 2:
            continue
        oof[test] = learner(seed).fit(Xc[train], y[train], sample_weight=wgt[train]).predict_proba(Xc[test])[:, 1]
    p = np.zeros(len(cand))
    p[cand] = oof
    w = merit.windows().set_index("window_id")
    grip = (w.loc[sim["meta"].window_id, "group"] == "gripping").to_numpy()
    base = merit.merit(per_window(sim, sim["r"])).pct
    rows = []
    for th_on, th_off, n_on in GRID:
        out, held = apply_rule(sim, o, cand, p, th_on, th_off, n_on)
        t = per_window(sim, out, held)
        pct = merit.merit(t).pct
        rows.append(dict(th_on=th_on, th_off=th_off, n_on=n_on, all=pct["all"], gripping=pct["gripping"], sliding=pct["sliding"],
                         fire_grip=100 * t.fired.to_numpy()[grip].mean(), fire_slide=100 * t.fired.to_numpy()[~grip].mean()))
    sel = pd.DataFrame(rows)
    sel["ok"] = (sel.fire_grip <= FIRE_MAX) & (sel.gripping <= base["gripping"] + GRIP_SLACK)
    ok = sel[sel.ok].sort_values(["all", "th_on"], ascending=[True, False])
    if len(ok) and ok.iloc[0]["all"] < base["all"]:
        best = ok.iloc[0]
        point = (float(best.th_on), float(best.th_off), int(best.n_on))
    else:
        point = (float("inf"), float("inf"), 1)
    model = learner(seed).fit(Xc, y, sample_weight=wgt) if len(np.unique(y)) == 2 else None
    log(f"{arm}: candidate fixes {len(y)} of {len(cand)}, positive {int(y.sum())}, operating point {point}; fit-date V1 all "
        f"{base['all']:.2f} gripping {base['gripping']:.2f} sliding {base['sliding']:.2f}")
    return dict(arm=arm, seed=seed, model=model, point=point, selection=sel, base=base.to_dict(), columns=cols,
                candidates=int(len(y)), positives=int(y.sum()))


def score_rule(sim, rule):
    """Apply a frozen rule to a simulated frame. Returns output yaw, held mask, scores, and the feature pass."""
    X, cand, hv, o = features(sim)
    p = np.zeros(len(cand))
    if rule["model"] is not None and cand.any():
        p[cand] = rule["model"].predict_proba(X[cand][:, rule["columns"]])[:, 1]
    out, held = apply_rule(sim, o, cand, p, *rule["point"])
    return out, held, p, cand, hv, o


# ---------------------------------------------------------------- scoring helpers
ROWS = ["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding"]
EXTRA_ROWS = ["runs 0.3 s or more", "runs 0.12 to 0.3 s", "direction change, flagged", "direction change, unflagged"]


def row_masks(w):
    """Boolean masks over merit.windows() rows for the seven rows and the four extra rows."""
    m = {"all": np.ones(len(w), bool)}
    for kind in merit.KINDS:
        m[kind] = (w.kind == kind).to_numpy()
    m["gripping"] = (w.group == "gripping").to_numpy()
    m["sliding"] = (w.group == "sliding").to_numpy()
    m["runs 0.3 s or more"] = (w.counter_s >= 0.3 - 1e-9).to_numpy()
    m["runs 0.12 to 0.3 s"] = ((w.counter_s >= merit.SLIDE_S) & (w.counter_s < 0.3 - 1e-9)).to_numpy()
    m["direction change, flagged"] = m["direction change"] & m["sliding"]
    m["direction change, unflagged"] = m["direction change"] & m["gripping"]
    return m


def figure(table, column="sse"):
    """The seven rows from merit.merit, plus the extra rows (merit.merit on the subset, row "all"), each with turns, dates
    and the pooled value (100 * sqrt(sum of squared error / sum of squared measured yaw))."""
    w = merit.windows()
    w = w[w.window_id.isin(table.window_id)].reset_index(drop=True)
    t = w.merge(table[["window_id", column]], on="window_id", validate="one_to_one")
    seven = merit.merit(table, column)
    masks = row_masks(t)
    rows = {}
    for name in ROWS + EXTRA_ROWS:
        sub = t[masks[name]]
        if name in ROWS:
            pct, turns, dates = seven.pct[name], seven.turns[name], seven.dates[name]
        else:
            one = merit.merit(sub[["window_id", column]], column).loc["all"]
            pct, turns, dates = one.pct, one.turns, one.dates
        rows[name] = dict(pct=float(pct), turns=int(turns), dates=int(dates), pooled=float(100 * np.sqrt(sub[column].sum() / sub.yaw2.sum())))
    return pd.DataFrame(rows).T


def date_sums(table, columns):
    """Per row and date: samples, yaw2 and each squared-error column, for the bootstrap. Returns dates and
    {row: array (dates, 2 + len(columns))} with zeros where a date has no turn of the row."""
    w = merit.windows()
    t = w.merge(table[["window_id"] + list(columns)], on="window_id", validate="one_to_one")
    dates = np.array(sorted(t.date.astype(str).unique()))
    index = pd.Index(dates)
    d = index.get_indexer(t.date.astype(str))
    masks = row_masks(t)
    sums = {}
    for name in ROWS + EXTRA_ROWS:
        a = np.zeros((len(dates), 2 + len(columns)))
        sel = masks[name]
        for q, col in enumerate(["samples", "yaw2"] + list(columns)):
            np.add.at(a[:, q], d[sel], t[col].to_numpy(dtype=float)[sel])
        sums[name] = a
    return dates, sums


def pct_of(a, counts=None):
    """merit's figure from per-date sums a (dates, 2 + k), with optional resampling counts per date. One value per column."""
    present = a[:, 0] > 0
    wts = present.astype(float) if counts is None else counts * present
    if wts.sum() == 0:
        return np.full(a.shape[1] - 2, np.nan)
    n = np.where(present, a[:, 0], 1.0)
    rmse = np.sqrt(a[:, 2:] / n[:, None])
    rms = np.sqrt(a[:, 1] / n)
    return 100 * (wts @ rmse / wts.sum()) / (wts @ rms / wts.sum())


def bootstrap(table, columns, base="sse_V1", resamples=2000, seed=814):
    """Levels and paired differences against base, by row, with 95% intervals from resampling dates."""
    dates, sums = date_sums(table, columns)
    rng = np.random.default_rng(seed)
    draws = rng.multinomial(len(dates), np.full(len(dates), 1 / len(dates)), size=resamples).astype(float)
    b = list(columns).index(base)
    out = []
    for name, a in sums.items():
        point = pct_of(a)
        boot = np.array([pct_of(a, cnt) for cnt in draws])
        for q, col in enumerate(columns):
            lo, hi = np.nanpercentile(boot[:, q], [2.5, 97.5])
            dlo, dhi = np.nanpercentile(boot[:, q] - boot[:, b], [2.5, 97.5])
            out.append(dict(row=name, arm=col.replace("sse_", ""), level=point[q], lo=lo, hi=hi, diff=point[q] - point[b], dlo=dlo, dhi=dhi))
    return pd.DataFrame(out)


def flag_run(steer, yaw):
    """merit.counter_run's longest run, with its first and last fix (-1, -1 when there is none)."""
    counter = (np.abs(steer) > 20) & (np.abs(yaw) > 8) & (np.sign(steer) != np.sign(yaw))
    best = run = 0
    end = -1
    for j, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, j
    return (end - best + 1, end, best * DT) if best else (-1, -1, 0.0)


def save(obj, path):
    path.parent.mkdir(parents=True, exist_ok=True)
    with open(path, "wb") as f:
        pickle.dump(obj, f, protocol=4)


def load(path):
    with open(path, "rb") as f:
        return pickle.load(f)
