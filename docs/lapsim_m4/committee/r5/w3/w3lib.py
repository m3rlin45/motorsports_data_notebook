"""W3 (round 5): the shape of the hold on Y3's recognisers, and the recogniser without bank and grade / with the circuit unseen.
Y3's code is used as copied (y3lib.py, y3score.py: byte copies of r4/y3/, hashes in the header); its saved simulations and
rules are read from r4/y3/ and never written. Nothing under data/ is edited."""
import sys
from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pandas as pd
from numba import njit

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y3lib as L  # noqa: E402
import y3score as S  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim import bicycle  # noqa: E402

Y3 = L.COMMITTEE / "r4" / "y3"          # read only
CIRCUITS = ["fuji_gp", "sodegaura", "tsukuba_2000"]
COLS = {"A0": list(range(0, 32)), "B": list(range(0, 48)), "N0": list(range(0, 30))}   # N0: A0 without 30 (bank) and 31 (grade)
D_IN = (0.0, 0.2, 0.4)      # ramp width below th_on
N_OFF = (1, 3, 6)           # consecutive fixes under th_off that end a latched hold
BAND = (5.0, 10.0)          # deg/s: a latched hold ends when V1's yaw is within this of the held rate
K_B = (0, 3, 5, 8)          # exit blend, fixes
SHAPE_GRID = np.array([(on, off, n, d, m, b, k) for on, off, n in L.GRID for d in D_IN for m in N_OFF for b in BAND for k in K_B], dtype=float)
SHAPE_NAMES = ["th_on", "th_off", "n_on", "d_in", "n_off", "band", "k_b"]
K_CX = 5                    # Cx: 0.2 s


def y3_point(point, k_b=0):
    """Y3's machine as a point of the shape grid (no ramp, one fix under th_off, band 5), with an optional exit blend."""
    return np.array([point[0], point[1], point[2], 0.0, 1, L.GAP_MIN, k_b], dtype=float)


@njit(cache=True)
def _soft(r, speed, o, cand, p, hv, th_on, th_off, n_on, d_in, n_off, band, k_b, hold_min):
    """Forward state machine for one turn. lo = th_on - d_in. Once the score has been above lo for n_on consecutive candidate
    fixes: above th_on the hold latches (weight 1, reference frozen); otherwise the output is weighted towards the trailing
    reference's held rate by (score - lo) / d_in. A latched hold ends at the first fix whose trailing reference is no longer the
    frozen one, or where the held rate is under hold_min or V1's yaw is within band of it, or where the score has been under
    th_off for n_off consecutive fixes. For k_b fixes after the last latched fix the output is blended from the held rate
    (still scaled by speed) to V1's yaw, weight 1 - j / (k_b + 1) at the j-th fix. Reads fixes up to i only."""
    n = len(r)
    u = np.maximum(speed, 8.0)
    out = r.copy()
    latched = np.zeros(n, np.bool_)
    lo = th_on - d_in
    on = False
    ref, count, under, tail_ref, tail_j = -1, 0, 0, -1, 0
    for i in range(n):
        w_in = 0.0
        if on:
            end = o[i] != ref
            if not end:
                s = 1.0 if hv[i] > 0 else -1.0
                end = abs(hv[i]) < hold_min or s * (hv[i] - r[i]) < band
            if not end:
                under = under + 1 if p[i] < th_off else 0
                end = under >= n_off
            if end:
                on, count, under = False, 0, 0
                if k_b > 0:
                    tail_ref, tail_j = ref, 1
        else:
            count = count + 1 if (cand[i] and p[i] > lo) else 0
            if count >= n_on:
                if p[i] > th_on:
                    on, ref, under, tail_j = True, o[i], 0, 0
                else:
                    w_in = (p[i] - lo) / d_in
        if on:
            out[i] = r[ref] * u[ref] / u[i]
            latched[i] = True
        else:
            base = r[i]
            if tail_j > 0:
                w = 1.0 - tail_j / (k_b + 1.0)
                base = w * (r[tail_ref] * u[tail_ref] / u[i]) + (1.0 - w) * r[i]
                tail_j = tail_j + 1 if tail_j < k_b else 0
            if w_in > 0.0:
                base = w_in * hv[i] + (1.0 - w_in) * base
            out[i] = base
    return out, latched


@njit(cache=True)
def _soft_frame(r, speed, o, cand, p, hv, starts, stops, prm, hold_min):
    out = r.copy()
    latched = np.zeros(len(r), np.bool_)
    for k in range(len(starts)):
        a, b = starts[k], stops[k]
        oo, ll = _soft(r[a:b], speed[a:b], o[a:b] - a, cand[a:b], p[a:b], hv[a:b], prm[0], prm[1], int(prm[2]), prm[3], int(prm[4]), prm[5], int(prm[6]), hold_min)
        out[a:b] = oo
        latched[a:b] = ll
    return out, latched


@njit(cache=True)
def _grid(r, speed, o, cand, p, hv, yaw, starts, stops, grid, hold_min):
    """Per grid point and window: squared error, hold applied (output differs from V1's at any fix), hold latched."""
    m, nw = len(grid), len(starts)
    sse = np.empty((m, nw))
    applied = np.zeros((m, nw), np.bool_)
    latched = np.zeros((m, nw), np.bool_)
    base = np.empty(nw)
    top = np.zeros(nw)
    for k in range(nw):
        a, b = starts[k], stops[k]
        base[k] = np.sum((r[a:b] - yaw[a:b]) ** 2)
        for i in range(a, b):
            if cand[i] and p[i] > top[k]:
                top[k] = p[i]
    for g in range(m):
        prm = grid[g]
        lo = prm[0] - prm[3]
        for k in range(nw):
            if top[k] <= lo:
                sse[g, k] = base[k]
                continue
            a, b = starts[k], stops[k]
            oo, ll = _soft(r[a:b], speed[a:b], o[a:b] - a, cand[a:b], p[a:b], hv[a:b], prm[0], prm[1], int(prm[2]), prm[3], int(prm[4]), prm[5], int(prm[6]), hold_min)
            sse[g, k] = np.sum((oo - yaw[a:b]) ** 2)
            applied[g, k] = (oo != r[a:b]).any()
            latched[g, k] = ll.any()
    return sse, applied, latched


def feats(sim):
    X, cand, hv, o = L.features(sim)
    return dict(X=X, cand=cand, hv=hv, o=o)


def scores(f, model, cols):
    p = np.zeros(len(f["cand"]))
    if model is not None and f["cand"].any():
        p[f["cand"]] = model.predict_proba(f["X"][f["cand"]][:, cols])[:, 1]
    return p


def run_soft(sim, f, p, prm):
    """The shaped hold over every window. Returns output yaw, applied mask (output differs from V1's), latched mask."""
    r = sim["r"]
    if not np.isfinite(prm[0]):
        return r.copy(), np.zeros(len(r), bool), np.zeros(len(r), bool)
    meta = sim["meta"]
    out, latched = _soft_frame(r, sim["speed"], f["o"], f["cand"], p, f["hv"], meta.start.to_numpy(np.int64), meta.stop.to_numpy(np.int64),
                               np.asarray(prm, dtype=float), L.HOLD_MIN)
    return out, out != r, latched


def run_hard(sim, f, p, point):
    """Y3's own machine (y3lib._machine), unchanged."""
    out, held = L.apply_rule(sim, f["o"], f["cand"], p, *point)
    return out, held, held


def subset(sim, keep):
    """The simulated frame restricted to the windows where keep is True (arrays re-concatenated)."""
    keep = np.asarray(keep, dtype=bool)
    meta = sim["meta"][keep].reset_index(drop=True)
    idx = np.concatenate([np.arange(a, b) for a, b in zip(meta.start, meta.stop)]) if len(meta) else np.zeros(0, np.int64)
    n = meta.samples.to_numpy()
    stop = np.cumsum(n)
    meta["start"], meta["stop"] = stop - n, stop
    return dict(meta=meta, **{name: sim[name][idx] for name in L.ARRAYS})


def circuit_of(sim):
    w = L.merit.windows().set_index("window_id")
    return w.loc[sim["meta"].window_id, "circuit"].to_numpy()


class Fast:
    """merit's figure for the rows "all" and "gripping" of a frame, from per-window squared errors, many columns at once."""

    def __init__(self, sim):
        w = L.merit.windows().set_index("window_id").loc[sim["meta"].window_id]
        dates = pd.Index(sorted(w.date.astype(str).unique()))
        d = dates.get_indexer(w.date.astype(str))
        self.grip = (w.group == "gripping").to_numpy()
        self.sets = {}
        for name, mask in (("all", np.ones(len(w), bool)), ("gripping", self.grip), ("sliding", ~self.grip)):
            hot = np.zeros((len(w), len(dates)))
            hot[np.flatnonzero(mask), d[mask]] = 1.0
            n = w.samples.to_numpy(dtype=float) @ hot
            y = w.yaw2.to_numpy(dtype=float) @ hot
            present = n > 0
            self.sets[name] = (hot[:, present], n[present], float(np.sqrt(y[present] / n[present]).mean()))

    def pct(self, sse, name):
        hot, n, rms = self.sets[name]
        return 100 * np.sqrt((sse @ hot) / n).mean(axis=-1) / rms


def oof_scores(sim, f, cols, seed, splits=5):
    """Out-of-fold scores on the frame's candidate fixes (folds by date), as y3lib.build_rule makes them."""
    from sklearn.model_selection import GroupKFold

    cand = f["cand"]
    y, wgt, _ = L.labels(sim, f["hv"], cand)
    Xc = f["X"][cand][:, cols]
    dates = np.repeat(sim["meta"].date.astype(str).to_numpy(), sim["meta"].samples.to_numpy())[cand]
    oof = np.zeros(len(y))
    for train, test in GroupKFold(n_splits=splits).split(Xc, y, dates):
        if len(np.unique(y[train])) < 2:
            continue
        oof[test] = L.learner(seed).fit(Xc[train], y[train], sample_weight=wgt[train]).predict_proba(Xc[test])[:, 1]
    p = np.zeros(len(cand))
    p[cand] = oof
    return p, Xc, y, wgt


def select_hard(sim, f, p):
    """Y3's selection on Y3's grid, as in y3lib.build_rule (same calls, same order)."""
    w = L.merit.windows().set_index("window_id")
    grip = (w.loc[sim["meta"].window_id, "group"] == "gripping").to_numpy()
    base = L.merit.merit(L.per_window(sim, sim["r"])).pct
    rows = []
    for th_on, th_off, n_on in L.GRID:
        out, held = L.apply_rule(sim, f["o"], f["cand"], p, th_on, th_off, n_on)
        t = L.per_window(sim, out, held)
        pct = L.merit.merit(t).pct
        rows.append(dict(th_on=th_on, th_off=th_off, n_on=n_on, all=pct["all"], gripping=pct["gripping"], sliding=pct["sliding"],
                         fire_grip=100 * t.fired.to_numpy()[grip].mean(), fire_slide=100 * t.fired.to_numpy()[~grip].mean()))
    sel = pd.DataFrame(rows)
    sel["ok"] = (sel.fire_grip <= L.FIRE_MAX) & (sel.gripping <= base["gripping"] + L.GRIP_SLACK)
    ok = sel[sel.ok].sort_values(["all", "th_on"], ascending=[True, False])
    if len(ok) and ok.iloc[0]["all"] < base["all"]:
        best = ok.iloc[0]
        point = (float(best.th_on), float(best.th_off), int(best.n_on))
    else:
        point = (float("inf"), float("inf"), 1)
    return point, sel, base.to_dict()


def select_shape(sim, f, p, base):
    """The shape grid under Y3's objective and constraints. Hold applied = the output differs from V1's at any fix of the turn."""
    meta = sim["meta"]
    sse, applied, latched = _grid(sim["r"], sim["speed"], f["o"], f["cand"], p, f["hv"], sim["yaw"], meta.start.to_numpy(np.int64),
                                  meta.stop.to_numpy(np.int64), SHAPE_GRID, L.HOLD_MIN)
    fast = Fast(sim)
    sel = pd.DataFrame(SHAPE_GRID, columns=SHAPE_NAMES)
    for name in ("all", "gripping", "sliding"):
        sel[name] = fast.pct(sse, name)
    sel["fire_grip"] = 100 * applied[:, fast.grip].mean(axis=1)
    sel["fire_slide"] = 100 * applied[:, ~fast.grip].mean(axis=1)
    sel["latch_grip"] = 100 * latched[:, fast.grip].mean(axis=1)
    sel["ok"] = (sel.fire_grip <= L.FIRE_MAX) & (sel.gripping <= base["gripping"] + L.GRIP_SLACK)
    ok = sel[sel.ok].sort_values(["all", "th_on", "d_in", "n_off", "band", "k_b"], ascending=[True, False, True, True, True, True], kind="stable")
    if len(ok) and ok.iloc[0]["all"] < base["all"]:
        point = ok.iloc[0][SHAPE_NAMES].to_numpy(dtype=float)
    else:
        point = np.array([np.inf, np.inf, 1, 0.0, 1, L.GAP_MIN, 0])
    return point, sel


def build(sim, name, seed, model=None, shape=True, log=print):
    """One recogniser on one fit frame: out-of-fold scores, Y3's operating point, the shape's point, and the final learner
    (model= a saved Y3 learner to keep instead of fitting it again)."""
    cols = COLS[name]
    f = feats(sim)
    p, Xc, y, wgt = oof_scores(sim, f, cols, seed)
    point, sel, base = select_hard(sim, f, p)
    out = dict(name=name, seed=seed, columns=cols, point=point, selection=sel, base=base, candidates=int(len(y)), positives=int(y.sum()),
               turns=len(sim["meta"]), dates=int(sim["meta"].date.nunique()))
    if shape:
        out["shape_point"], out["shape_selection"] = select_shape(sim, f, p, base)
        nested = out["shape_selection"]
        nested = nested[(nested.d_in == 0) & (nested.n_off == 1) & (nested.band == L.GAP_MIN) & (nested.k_b == 0)].reset_index(drop=True)
        out["nesting"] = float(np.abs(nested[["all", "gripping", "sliding", "fire_grip", "fire_slide"]].to_numpy() - sel[["all", "gripping", "sliding", "fire_grip", "fire_slide"]].to_numpy()).max())
    out["model"] = model if model is not None else (L.learner(seed).fit(Xc, y, sample_weight=wgt) if len(np.unique(y)) == 2 else None)
    log(f"{name}: turns {out['turns']}, dates {out['dates']}, candidate fixes {len(y)}, positive {int(y.sum())}, point {point}"
        + (f", shape {np.round(out['shape_point'], 3).tolist()}, nesting difference {out['nesting']:.1e}" if shape else ""))
    return out


def oracle(sim, on, k_b):
    """Y3's oracle C (hold from the measured onset to the end of the opposite lock), with the exit blend over k_b fixes."""
    r, u = sim["r"], np.maximum(sim["speed"], 8.0)
    out, held = r.copy(), np.zeros(len(r), bool)
    for m in sim["meta"].itertuples():
        if m.window_id not in on.index:
            continue
        f = on.loc[m.window_id]
        o, end = m.start + int(f.on), m.start + int(max(f.pk, f.i1))
        hold = r[o] * u[o] / u[m.start:m.stop]
        out[o:end + 1] = hold[o - m.start:end + 1 - m.start]
        held[o:end + 1] = True
        for j in range(1, k_b + 1):
            i = end + j
            if i >= m.stop:
                break
            w = 1.0 - j / (k_b + 1.0)
            out[i] = w * hold[i - m.start] + (1.0 - w) * r[i]
    return out, out != r, held


def simulate_turn(turn, x6, thr, last=None, same_grid=False):
    """V1 on one turn, as y3lib.simulate does it. last= the last fix kept: the turn's inputs are cut there before the simulation.
    The harness lays its integration grid from the first to the last time of the turn it is given, so on a cut turn the step
    changes a little. same_grid=True keeps the full turn's grid points up to the cut (harness.prepare's lines, copied, with
    that grid); nothing else differs."""
    c, h = L.c, L.h
    t_full = turn.t
    if last is not None:
        cut = slice(0, last + 1)
        turn = bicycle.Turn(t=turn.t[cut], speed=turn.speed[cut], steer=turn.steer[cut], yaw=turn.yaw[cut], period=turn.period,
                            bank=None if turn.bank is None else turn.bank[cut], grade=None if turn.grade is None else turn.grade[cut])
        thr = np.asarray(thr, dtype=float)[cut]
    if same_grid and last is not None:
        t = turn.t
        grid = np.linspace(t_full[0], t_full[-1], max(1, round((t_full[-1] - t_full[0]) / 0.005)) + 1)
        grid = grid[grid <= t[-1]]
        bank = np.zeros_like(t) if turn.bank is None else turn.bank
        grade = np.zeros_like(t) if turn.grade is None else turn.grade
        effort = h.effort_of(turn, 0.0) + c.A[3] * turn.speed**2
        columns = (turn.speed, turn.steer, bank, grade, effort, np.ones_like(t), np.maximum(0, -effort))
        case = h.Case(turn, turn.period, grid, np.column_stack([np.interp(grid, t, x) for x in columns]))
    else:
        case = h.prepare(SimpleNamespace(turn=[turn]), c.A)[0]
    x6 = np.asarray(x6, dtype=float).copy()
    out = h.run(case, x6, c.A)
    n = len(turn.t)
    data = dict(t=turn.t - turn.t[0], speed=turn.speed, steer=turn.steer, yaw=turn.yaw,
                bank=np.zeros(n) if turn.bank is None else turn.bank, grade=np.zeros(n) if turn.grade is None else turn.grade,
                r=np.interp(turn.t, case.grid, np.rad2deg(out[:, 2])), thr=np.asarray(thr, dtype=float))
    for name, col in (("v", 1), ("gy", 6), ("fyf", 11), ("fxr", 12), ("fyr", 13)):
        data[name] = np.interp(turn.t, case.grid, out[:, col])
    return {k: np.asarray(v, dtype=float) for k, v in data.items()}, float(x6[4])


def one_turn(arr, mu_f, model, cols, prm, hard=False, ahead=L.AHEAD):
    """Features, scores and the machine on one turn's arrays. Returns output yaw, latched mask, scores."""
    X, cand, hv, o = L._features(arr["steer"], arr["speed"], arr["r"], arr["v"], arr["fyf"], arr["fxr"], arr["fyr"], arr["bank"], arr["grade"],
                                 arr["thr"], mu_f, L.SHARE, L.G, L.WIN, ahead, L.HOLD_MIN, L.GAP_MIN)
    p = np.zeros(len(cand))
    if model is not None and cand.any():
        p[cand] = model.predict_proba(X[cand][:, cols])[:, 1]
    if hard:
        out, held = L._machine(arr["r"], arr["speed"], o, cand, p, prm[0], prm[1], int(prm[2]))
    else:
        out, held = _soft(arr["r"], arr["speed"], o, cand, p, hv, prm[0], prm[1], int(prm[2]), prm[3], int(prm[4]), prm[5], int(prm[6]), L.HOLD_MIN)
    return out, held, p


SIM_AHEAD = 2   # V1's state at fix c reads the recorded speed up to fix c + 2 (centred difference of speed; 0.005 s grid interpolated onto the fixes)


def truncation(turn, x6, thr, full, mu_f, c, model, cols, prm, hard=False, read_ahead=False):
    """One cut at fix c, the output up to c against the full run. Form 1: V1's arrays as given, cut at c. Form 2: V1 re-simulated on
    the turn's inputs cut after fix c + SIM_AHEAD, on the full turn's integration grid. Form 3 (reported, not a criterion): the
    same cut, with the grid the harness lays on the cut turn. read_ahead (arm B): the steering stays known to c + AHEAD.
    Returns per form (largest |difference| of the output up to c, latched mask unchanged up to c), and per re-simulation the
    largest difference of V1's state up to c."""
    names = ("steer", "speed", "r", "v", "fyf", "fxr", "fyr", "bank", "grade", "thr")
    state = ("r", "v", "fyf", "fxr", "fyr")
    out_full, held_full, _ = one_turn(full, mu_f, model, cols, prm, hard)
    n = len(full["r"])
    last = min(n - 1, c + SIM_AHEAD)
    same, _ = simulate_turn(turn, x6, thr, last=last, same_grid=True)
    own, _ = simulate_turn(turn, x6, thr, last=last)
    result = {"state2": float(max(np.abs(same[k][:c + 1] - full[k][:c + 1]).max() for k in state)),
              "state3": float(max(np.abs(own[k][:c + 1] - full[k][:c + 1]).max() for k in state))}
    for form, src, known in ((1, full, c), (2, same, last), (3, own, last)):
        m = max(known + 1, min(n, c + 1 + L.AHEAD)) if read_ahead else known + 1
        arr = {}
        for k in names:
            arr[k] = full[k][:m].copy() if k == "steer" else np.r_[src[k][:known + 1], np.full(m - known - 1, 1e6)]
        out, held, _ = one_turn(arr, mu_f, model, cols, prm, hard)
        result[form] = (float(np.abs(out[:c + 1] - out_full[:c + 1]).max()), bool(np.array_equal(held[:c + 1], held_full[:c + 1])))
    return result
