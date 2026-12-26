"""W2 (round 5): the slide rule in closed form, on top of V1's saved fits and Y3's saved simulations.
Three rules without a learner: RN (numerics E1), RP (physics E2 arm R), R0 (validation E2 arm R0). Shared code: Y3's reference
and held rate, the three forward state machines, the grid sweep on a fit frame, the selection of the fitted numbers, the
truncation test.
Imports byte-identical copies of y3lib.py and y3score.py; reads r4/y3/ and data/ only; writes under r5/w2/ only."""
import sys
from itertools import product
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y3lib as L  # noqa: E402

Y3 = L.COMMITTEE / "r4" / "y3"
DT = L.DT
WIN = L.WIN              # 75 fixes: Y3's trailing window of the reference (3.0 s)
HOLD_MIN = L.HOLD_MIN    # 8 deg/s (Y3; equal to the flag's own yaw limit)
GAP_MIN = L.GAP_MIN      # 5 deg/s (Y3)
UNWIND = 12              # fixes: numerics's trailing 0.48 s
FALL = 3                 # fixes: backward difference of the wheel's demand (0.12 s)
SPEED_LAG = 12           # fixes: backward difference of speed (0.48 s)
STEER_FLAG = 20.0        # deg: the flag's own steering limit (R0)
FLAG_FIXES = 3           # the flag's own length, 0.12 s (frozen in cycle2.md)
U_REF = 25.0             # m/s: the wheel's demand rate is quoted as a steering rate at this speed
FIRE_MAX = L.FIRE_MAX    # 1.25 percent of gripping fit turns (Y3's cap), RN and RP
GRIP_SLACK = L.GRIP_SLACK
INF = float("inf")

# The fitted numbers and their grids (itertools.product in this order; ties go to the first point).
GRIDS = {
    "RN": dict(g_ref=[1.25, 1.2, 1.15, 1.1, 1.0, 0.9, 0.8, 0.6],  # V1's lateral tire g at the reference instant, at least
               unwound=[150.0, 120.0, 100.0, 80.0, 60.0, 50.0, 40.0, 30.0, 20.0],  # deg taken off within the trailing 0.48 s, at least
               raise_per_100=[0.0, 0.25, 0.5, 1.0],              # held rate x (1 + this x deg unwound / 100)
               cap=[1.0, 1.15, 1.3, 1.5],                        # that factor is at most this
               still=[1, 2, 3, 5, 8, 12],                        # fixes: the hold ends when the wheel is no further from the turn than this many fixes before
               clip_fixes=[0, 3, 5, 8, 12, 18, 25]),             # fixes after the hold in which the output may not turn against the turn
    "RP": dict(level=[40.0, 32.0, 24.0, 20.0, 16.0, 12.0, 8.0],  # deg/s: held rate at least
               fall=[INF, 800.0, 400.0, 200.0, 100.0, 50.0],     # deg/s at 25 m/s: demand falling faster than this (INF: sign change only)
               margin=[40.0, 30.0, 20.0, 12.0, 8.0, 5.0],        # deg/s: V1's yaw below the held rate by at least
               slow=[0.0, 0.25, 0.5, 1.0, 2.0, INF],             # m/s: speed may have fallen by at most this over 0.48 s (INF: no speed test)
               n_on=[5, 3, 2, 1]),                               # consecutive fixes before the hold starts
    "R0": dict(length=list(range(1, 26))),                      # fixes: the hold lasts at most this long (0.04 s each)
}
CAPPED = {"RN": True, "RP": True, "R0": False}


def points(arm):
    return np.array(list(product(*GRIDS[arm].values())), dtype=float)


@njit(cache=True)
def _prep(starts, stops, steer, speed, r, gy, win, unwind, fall, lag):
    """Per-fix quantities over a concatenated frame. All read fixes up to i only (within the fix's own window).
    o: Y3's reference fix (largest |V1 yaw x speed| of the trailing win fixes; first one on ties), as a global index.
    s: its sign. h: the held rate, deg/s (signed). gap: s x (h - V1's yaw). gref: |V1's lateral tire g| at the reference.
    top: highest s x steering of the trailing unwind fixes; U: top - s x steering now.
    dfall: fall of s x steering x speed^2 over the last fall fixes, per second. du: speed now minus speed lag fixes ago."""
    n = len(r)
    u = np.maximum(speed, 8.0)
    a = np.radians(r) * u
    o = np.zeros(n, np.int64)
    s = np.zeros(n)
    h = np.zeros(n)
    gap = np.zeros(n)
    gref = np.zeros(n)
    top = np.zeros(n)
    U = np.zeros(n)
    dfall = np.full(n, -np.inf)
    du = np.zeros(n)
    for w in range(len(starts)):
        a0, a1 = starts[w], stops[w]
        for i in range(a0, a1):
            lo = max(a0, i - win)
            best, m = lo, abs(a[lo])
            for j in range(lo + 1, i + 1):
                if abs(a[j]) > m:
                    m, best = abs(a[j]), j
            o[i] = best
            if m == 0.0:
                continue
            sg = 1.0 if a[best] > 0 else -1.0
            s[i] = sg
            h[i] = np.degrees(a[best] / u[i])
            gap[i] = sg * (h[i] - r[i])
            gref[i] = abs(gy[best])
            t = sg * steer[i]
            for j in range(max(a0, i - unwind), i):
                t = max(t, sg * steer[j])
            top[i] = t
            U[i] = t - sg * steer[i]
            if i - fall >= a0:
                dfall[i] = sg * (steer[i - fall] * u[i - fall] ** 2 - steer[i] * u[i] ** 2) / (fall * 0.04)
            du[i] = u[i] - u[max(a0, i - lag)]
    return u, o, s, h, gap, gref, top, U, dfall, du


@njit(cache=True)
def _rn(a0, a1, steer, u, r, o, s, h, gap, gref, top, U, p, win, hold_min, gap_min, out, state):
    """RN on one window (fixes a0 to a1). out is preset to V1's yaw and state to 0. state 1: hold, 2: clip.
    Trigger (in any state but a hold): Y3's candidate fix, V1's lateral tire g at the reference at least n1, the wheel unwound
    by at least n2 deg within the trailing 0.48 s, and the wheel further from the turn than n5 fixes before.
    Hold: Y3's held rate with the reference frozen at the trigger, times min(1 + n3 x deg unwound / 100, n4), deg unwound
    counted from the highest steering of the 0.48 s before the trigger. It ends at the first later fix where the wheel is no
    further from the turn than n5 fixes before (or the frozen reference is more than 3.0 s old).
    Clip: for the next n6 fixes the output is V1's yaw, but not against the turn (zero instead)."""
    n1, n2, n3, n4, n5, n6 = p[0], p[1], p[2], p[3], int(p[4]), int(p[5])
    mode, ref, sg, S0, left = 0, -1, 0.0, 0.0, 0
    for i in range(a0, a1):
        if mode == 1:
            if (sg * (steer[i] - steer[max(a0, i - n5)]) >= 0.0) or (i - ref > win):
                mode, left = 2, n6
        if mode != 1:
            if (s[i] != 0.0 and abs(h[i]) >= hold_min and gap[i] >= gap_min and gref[i] >= n1 and U[i] >= n2
                    and s[i] * (steer[i] - steer[max(a0, i - n5)]) < 0.0):
                mode, ref, sg, S0 = 1, o[i], s[i], top[i]
        if mode == 1:
            wound = S0 - sg * steer[i]
            if wound < 0.0:
                wound = 0.0
            f = 1.0 + n3 * wound / 100.0
            if f > n4:
                f = n4
            out[i] = f * r[ref] * u[ref] / u[i]
            state[i] = 1
        elif mode == 2:
            if left <= 0:
                mode = 0
            else:
                v = sg * r[i]
                out[i] = sg * v if v > 0.0 else 0.0
                state[i] = 2
                left -= 1


@njit(cache=True)
def _rp(a0, a1, steer, u, r, o, s, h, gap, dfall, du, p, u_ref, out, state):
    """RP on one window: Y3's state machine with the rule's truth in place of the classifier's score."""
    p1, p2, p3, p4, n_on = p[0], p[1] * u_ref * u_ref, p[2], p[3], int(p[4])
    on, ref, count = False, -1, 0
    for i in range(a0, a1):
        ind = (s[i] != 0.0 and abs(h[i]) >= p1 and gap[i] >= p3 and (dfall[i] >= p2 or s[i] * steer[i] < 0.0) and du[i] >= -p4)
        if not on:
            count = count + 1 if ind else 0
            if count >= n_on:
                on, ref = True, o[i]
        elif (not ind) or o[i] != ref:
            on, count = False, 0
        if on:
            out[i] = r[ref] * u[ref] / u[i]
            state[i] = 1


@njit(cache=True)
def _r0(a0, a1, steer, h, p, steer_flag, hold_min, flag_fixes, out, state):
    """R0 on one window: the flag's own test with the held rate in place of the gyro. The hold starts at the fix where the
    run has lasted the flag's 0.12 s and lasts while the run lasts, for at most the fitted length."""
    most = int(p[0])
    run = 0
    for i in range(a0, a1):
        if abs(steer[i]) > steer_flag and abs(h[i]) > hold_min and steer[i] * h[i] < 0.0:
            run += 1
        else:
            run = 0
        if run >= flag_fixes and run < flag_fixes + most:
            out[i] = h[i]
            state[i] = 1


@njit(cache=True)
def _apply(code, starts, stops, steer, u, r, yaw, o, s, h, gap, gref, top, U, dfall, du, p, win, hold_min, gap_min, u_ref, steer_flag):
    out = r.copy()
    state = np.zeros(len(r), np.int8)
    for w in range(len(starts)):
        if code == 0:
            _rn(starts[w], stops[w], steer, u, r, o, s, h, gap, gref, top, U, p, win, hold_min, gap_min, out, state)
        elif code == 1:
            _rp(starts[w], stops[w], steer, u, r, o, s, h, gap, dfall, du, p, u_ref, out, state)
        else:
            _r0(starts[w], stops[w], steer, h, p, steer_flag, hold_min, FLAG_FIXES, out, state)
    return out, state


@njit(cache=True)
def _sweep(code, pts, wins, starts, stops, date_of, grip_of, n_dates, steer, u, r, yaw, o, s, h, gap, gref, top, U, dfall, du,
           win, hold_min, gap_min, u_ref, steer_flag):
    """For every grid point: change of the squared-error sum per date (all turns, gripping turns) and the number of gripping
    and flagged turns per date in which the rule is active. Only the windows in wins can change."""
    dsse = np.zeros((len(pts), n_dates, 2))
    fired = np.zeros((len(pts), n_dates, 2))
    out = r.copy()
    state = np.zeros(len(r), np.int8)
    for q in range(len(pts)):
        p = pts[q]
        for w in wins:
            a0, a1 = starts[w], stops[w]
            if code == 0:
                _rn(a0, a1, steer, u, r, o, s, h, gap, gref, top, U, p, win, hold_min, gap_min, out, state)
            elif code == 1:
                _rp(a0, a1, steer, u, r, o, s, h, gap, dfall, du, p, u_ref, out, state)
            else:
                _r0(a0, a1, steer, h, p, steer_flag, hold_min, FLAG_FIXES, out, state)
            d, act = 0.0, False
            for i in range(a0, a1):
                if state[i] != 0:
                    act = True
                    d += (out[i] - yaw[i]) ** 2 - (r[i] - yaw[i]) ** 2
                    out[i] = r[i]
                    state[i] = 0
            if act:
                k = date_of[w]
                dsse[q, k, 0] += d
                if grip_of[w]:
                    dsse[q, k, 1] += d
                    fired[q, k, 0] += 1
                else:
                    fired[q, k, 1] += 1
    return dsse, fired


CODE = {"RN": 0, "RP": 1, "R0": 2}


class Frame:
    """A simulated frame of Y3 (sim/<seed>_r<k>_<part>.pkl) with the per-fix quantities the rules read."""

    def __init__(self, sim):
        self.sim, self.meta = sim, sim["meta"]
        self.starts = self.meta.start.to_numpy(dtype=np.int64)
        self.stops = self.meta.stop.to_numpy(dtype=np.int64)
        self.steer, self.r, self.yaw = sim["steer"], sim["r"], sim["yaw"]
        (self.u, self.o, self.s, self.h, self.gap, self.gref, self.top, self.U, self.dfall, self.du) = _prep(
            self.starts, self.stops, sim["steer"], sim["speed"], sim["r"], sim["gy"], WIN, UNWIND, FALL, SPEED_LAG)
        w = L.merit.windows().set_index("window_id").loc[self.meta.window_id]
        self.grip = (w.group == "gripping").to_numpy()
        self.circuit = w.circuit.to_numpy()
        self.dates = np.array(sorted(self.meta.date.astype(str).unique()))
        self.date_of = pd.Index(self.dates).get_indexer(self.meta.date.astype(str)).astype(np.int64)
        self.date_circuit = np.array([self.circuit[self.date_of == k][0] for k in range(len(self.dates))])
        e2 = (self.r - self.yaw) ** 2
        self.base = np.add.reduceat(e2, self.starts)
        self.yaw2 = np.add.reduceat(self.yaw ** 2, self.starts)
        self.samples = (self.stops - self.starts).astype(float)

    def _args(self):
        return (self.steer, self.u, self.r, self.yaw, self.o, self.s, self.h, self.gap, self.gref, self.top, self.U, self.dfall, self.du)

    def apply(self, arm, p):
        """Output yaw and the state per fix (0: V1's yaw, 1: hold, 2: clip) of one rule. p None or non-finite first number: never fires."""
        if p is None:
            return self.r.copy(), np.zeros(len(self.r), np.int8)
        return _apply(CODE[arm], self.starts, self.stops, *self._args(), np.asarray(p, dtype=float), WIN, HOLD_MIN, GAP_MIN, U_REF, STEER_FLAG)

    def loosest(self, arm):
        """Windows in which the rule could be active at any grid point (a superset is enough)."""
        g = GRIDS[arm]
        if arm == "RN":
            f = (self.s != 0) & (np.abs(self.h) >= HOLD_MIN) & (self.gap >= GAP_MIN) & (self.gref >= min(g["g_ref"])) & (self.U >= min(g["unwound"]))
        elif arm == "RP":
            f = (self.s != 0) & (np.abs(self.h) >= min(g["level"])) & (self.gap >= min(g["margin"]))
        else:
            f = (np.abs(self.steer) > STEER_FLAG) & (np.abs(self.h) > HOLD_MIN) & (self.steer * self.h < 0)
        return np.flatnonzero(np.add.reduceat(f.astype(np.int64), self.starts) > 0).astype(np.int64)

    def sweep(self, arm, pts):
        return _sweep(CODE[arm], pts, self.loosest(arm), self.starts, self.stops, self.date_of, self.grip, len(self.dates), *self._args(),
                      WIN, HOLD_MIN, GAP_MIN, U_REF, STEER_FLAG)

    def date_sums(self):
        """Per date: samples, yaw2, base squared error for all turns [.., 0] and gripping turns [.., 1]; gripping and flagged turn counts."""
        nd = len(self.dates)
        a = np.zeros((nd, 3, 2))
        turns = np.zeros((nd, 2))
        for col, v in enumerate((self.samples, self.yaw2, self.base)):
            np.add.at(a[:, col, 0], self.date_of, v)
            np.add.at(a[:, col, 1], self.date_of[self.grip], v[self.grip])
        np.add.at(turns[:, 0], self.date_of[self.grip], 1.0)
        np.add.at(turns[:, 1], self.date_of[~self.grip], 1.0)
        return a, turns


def pct(samples, yaw2, sse):
    """merit's figure from per-date sums (dates along the first axis; dates without a fix are left out)."""
    present = samples > 0
    n = np.where(present, samples, 1.0)
    rmse = np.sqrt(np.maximum(sse, 0.0) / n)
    rms = np.sqrt(yaw2 / n)
    return 100 * (rmse * present).sum(0) / (rms * present).sum(0)


def select(frame, arm, pts, dsse, fired, use=None):
    """The fitted numbers of one arm from a fit frame's sweep. use: boolean mask over the frame's dates (None: all).
    RN and RP (Y3's rule): lowest all-turns figure among points active in at most FIRE_MAX percent of gripping turns with the
    gripping row not above V1's by more than GRIP_SLACK. R0: lowest all-turns figure. First point in grid order on ties.
    If no point qualifies or none is below V1's all-turns figure, the arm never fires (point None)."""
    a, turns = frame.date_sums()
    use = np.ones(len(frame.dates), bool) if use is None else use
    a, turns, dsse, fired = a[use], turns[use], dsse[:, use], fired[:, use]
    base_all, base_grip = pct(a[:, 0, 0], a[:, 1, 0], a[:, 2, 0]), pct(a[:, 0, 1], a[:, 1, 1], a[:, 2, 1])
    alls = np.array([pct(a[:, 0, 0], a[:, 1, 0], a[:, 2, 0] + d[:, 0]) for d in dsse])
    grips = np.array([pct(a[:, 0, 1], a[:, 1, 1], a[:, 2, 1] + d[:, 1]) for d in dsse])
    fire_grip = 100 * fired[:, :, 0].sum(1) / turns[:, 0].sum()
    fire_slide = 100 * fired[:, :, 1].sum(1) / max(turns[:, 1].sum(), 1.0)
    table = pd.DataFrame(pts, columns=list(GRIDS[arm]))
    table["all"], table["gripping"], table["fire_grip"], table["fire_slide"] = alls, grips, fire_grip, fire_slide
    ok = np.ones(len(pts), bool)
    if CAPPED[arm]:
        ok = (fire_grip <= FIRE_MAX) & (grips <= base_grip + GRIP_SLACK)
    table["ok"] = ok
    point = None
    if ok.any():
        best = int(np.flatnonzero(ok)[np.argmin(alls[ok])])
        if alls[best] < base_all:
            point = [float(v) for v in pts[best]]
    return dict(arm=arm, point=point, base_all=float(base_all), base_grip=float(base_grip), table=table,
                dates=[str(d) for d in frame.dates[use]], qualifying=int(ok.sum()))


def chosen_row(sel):
    if sel["point"] is None:
        return None
    t = sel["table"]
    m = np.ones(len(t), bool)
    for name, v in zip(GRIDS[sel["arm"]], sel["point"]):
        m &= (t[name].to_numpy() == v)
    return t[m].iloc[0]


def per_window(frame, out, state):
    t = frame.meta[["window_id", "date", "kind", "period", "samples"]].copy()
    t["sse"] = np.add.reduceat((out - frame.yaw) ** 2, frame.starts)
    t["fired"] = np.add.reduceat((state != 0).astype(np.int64), frame.starts) > 0
    return t


def load_frame(seed, k, part, name=None):
    tag = f"{seed}_r{k}_{part}" + (f"_{name}" if name else "")
    return Frame(L.load(Y3 / "sim" / f"{tag}.pkl"))


def resim(turn, x6, window_id="cut", date="cut", kind="", period=""):
    """V1 re-simulated on one turn with the frozen harness (no fit): a one-window sim in Y3's layout (the arrays the rules read)."""
    c, h = L.c, L.h
    case = h.prepare(pd.DataFrame({"turn": [turn]}), c.A)[0]
    out = h.run(case, np.asarray(x6, dtype=float), c.A)
    n = len(turn.t)
    sim = dict(t=turn.t - turn.t[0], speed=np.asarray(turn.speed, float), steer=np.asarray(turn.steer, float), yaw=np.asarray(turn.yaw, float),
               r=np.interp(turn.t, case.grid, np.rad2deg(out[:, 2])), gy=np.interp(turn.t, case.grid, out[:, 6]))
    sim["meta"] = pd.DataFrame([dict(window_id=window_id, date=date, kind=kind, period=period, samples=n, start=0, stop=n)])
    return sim


def cut_turn(turn, i):
    """The turn with every input cut after fix i (fixes 0 to i kept)."""
    from dataclasses import replace
    return replace(turn, t=turn.t[: i + 1], speed=turn.speed[: i + 1], steer=turn.steer[: i + 1], yaw=turn.yaw[: i + 1],
                   bank=None if turn.bank is None else turn.bank[: i + 1], grade=None if turn.grade is None else turn.grade[: i + 1])


def truncation(frame, turns, xs, rules, picks, cuts_per_turn, rng, tol=1e-3):
    """Truncation test. frame: a Frame of Y3's saved simulation; turns: {window_id: Turn}; xs: V1's {period: x6};
    rules: {arm: point}; picks: window positions in the frame. For each cut fix c:
    (a) Y3's saved V1 arrays cut after c, rules recomputed: output and state must be identical at every fix up to c.
    (b) the turn's inputs cut after c, V1 re-simulated, rules recomputed: V1's yaw and each rule's output within tol and the
        state identical at every fix up to c - 1 (the shipped effort is a centred difference of speed over one fix)."""
    full = {arm: frame.apply(arm, p) for arm, p in rules.items()}
    res = dict(cuts=0, a_fail={a: 0 for a in rules}, b_state={a: 0 for a in rules}, b_out={a: 0 for a in rules}, b_v1=0, v1_max=0.0,
               out_max={a: 0.0 for a in rules}, active_before_cut={a: 0 for a in rules})
    for q in picks:
        m = frame.meta.iloc[q]
        a0, n = int(m.start), int(m.samples)
        for c in rng.integers(5, n, cuts_per_turn):
            res["cuts"] += 1
            sl = slice(a0, a0 + c + 1)
            cut = {k: frame.sim[k][sl] for k in ("steer", "speed", "r", "gy", "yaw")}
            cut["meta"] = pd.DataFrame([dict(window_id=m.window_id, date=m.date, kind=m.kind, period=m.period, samples=c + 1, start=0, stop=c + 1)])
            fa = Frame(cut)
            turn = turns[m.window_id]
            fb = Frame(resim(cut_turn(turn, c), xs[turn.period], m.window_id, m.date, m.kind, m.period))
            dv = float(np.max(np.abs(fb.r[:c] - frame.r[a0:a0 + c])))
            res["v1_max"] = max(res["v1_max"], dv)
            res["b_v1"] += dv > tol
            for arm, p in rules.items():
                o_full, s_full = full[arm][0][sl], full[arm][1][sl]
                oa, sa = fa.apply(arm, p)
                res["a_fail"][arm] += not (np.array_equal(oa, o_full) and np.array_equal(sa, s_full))
                ob, sb = fb.apply(arm, p)
                res["b_state"][arm] += not np.array_equal(sb[:c], s_full[:c])
                d = float(np.max(np.abs(ob[:c] - o_full[:c])))
                res["out_max"][arm] = max(res["out_max"][arm], d)
                res["b_out"][arm] += d > tol
                res["active_before_cut"][arm] += bool((s_full[:c] != 0).any())
    return res


@njit(cache=True)
def _r0_min_sse(starts, stops, wins, steer, h, r, yaw, need, steer_flag, hold_min):
    """Fit-date diagnostic only (the other reading of R0's length: the run must have lasted need fixes, then the hold lasts
    while the run lasts). Change of the squared-error sum per window in wins."""
    d = np.zeros(len(wins))
    for q in range(len(wins)):
        run = 0
        for i in range(starts[wins[q]], stops[wins[q]]):
            if abs(steer[i]) > steer_flag and abs(h[i]) > hold_min and steer[i] * h[i] < 0.0:
                run += 1
            else:
                run = 0
            if run >= need:
                d[q] += (h[i] - yaw[i]) ** 2 - (r[i] - yaw[i]) ** 2
    return d


def r0_min_table(frame):
    """All-turns and gripping figures on a fit frame for R0's other reading, by minimum run length (fixes)."""
    a, _ = frame.date_sums()
    wins = frame.loosest("R0")
    rows = []
    for need in (1, 2, 3, 5, 8, 12, 18, 25):
        d = _r0_min_sse(frame.starts, frame.stops, wins, frame.steer, frame.h, frame.r, frame.yaw, need, STEER_FLAG, HOLD_MIN)
        add = np.zeros((len(frame.dates), 2))
        np.add.at(add[:, 0], frame.date_of[wins], d)
        g = frame.grip[wins]
        np.add.at(add[:, 1], frame.date_of[wins][g], d[g])
        rows.append(dict(min_fixes=need, all=float(pct(a[:, 0, 0], a[:, 1, 0], a[:, 2, 0] + add[:, 0])), gripping=float(pct(a[:, 0, 1], a[:, 1, 1], a[:, 2, 1] + add[:, 1])),
                         turns_changed=int((d != 0).sum())))
    return pd.DataFrame(rows)
