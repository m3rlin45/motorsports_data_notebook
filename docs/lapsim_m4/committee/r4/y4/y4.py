"""Y4 (round 4): rear side force and cornering stiffness scaled by measured driven-wheel slip.

    k = 1 / sqrt(1 + (slip / s0)^2),   rear side force = k * (the harness's rear side force)

Scaling the rear's side-force limit and its cornering stiffness by the same k scales the whole side-force curve by k, so the
module multiplies the rear axle's side force by k and leaves everything else as in data/harness.py. The three jitted functions
below are copies of harness._axle, harness._forces and harness._integrate with that one change; controls column 5 (a column of
ones the harness never reads) carries the slip, and the options vector is extended to
    [p, q, split, drag, curve, s0, calibration (1 or 2), rotation (1, 2 or 3)].
install() rebinds harness.run and harness.prepare in this process, so harness.fit and harness.evaluate run this model.
data/harness.py is not edited. With s0 huge, k is exactly 1.0 and the output equals the harness's bit for bit.

Slip (inputs only: engine rpm, the logger's gear channel, speed; pedals only to choose calibration fixes):
    slip = (rpm / speed) / ratio(gear) - 1
    live fix: gear >= 1, rpm > 1500, speed > 8 m/s, a ratio exists, and 0.3 s or more since the gear channel last changed
    other fixes: the slip of the last live fix while that fix is at most 0.3 s old, then 0 (which is V1)
Calibration fixes ("light throttle"): gear >= 1, rpm > 1500, speed > 8, throttle < 0.3, brake < 1 bar,
    |d speed / dt| < 0.15 g, 0.3 s or more after the last gear-channel change and before the next one.
Calibration 1: ratio = median rpm / speed per setup period and gear over the rotation's fit dates (cells of 50 fixes or more;
    else the gear's median over all fit dates; else no ratio).
Calibration 2: ratio = median rpm / speed per session and gear over that session's own development windows (50 fixes or more;
    else the session's median of rpm / speed over calibration 1's ratio, times calibration 1's ratio, if the session has 50
    such fixes; else calibration 1's ratio).
"""
import math
import sys
from pathlib import Path

import numpy as np
from numba import njit

COMMITTEE = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402

G = h.G
HOLD_S = 0.3
RPM_MIN = 1500.0
SPEED_MIN = 8.0
MIN_CELL = 50
S0_OFF = 1e9
S0_LOWER, S0_UPPER = 0.005, 2.0
S0_STARTS = (0.04, 0.12)
REAR_GRIP, REAR_STIFFNESS = 2.0, 35.0
EPS = 1e-9

_h_prepare = h.prepare
_h_run = h.run


def options(s0, cal, rot):
    return np.r_[c.A, float(s0), float(cal), float(rot)]


@njit(cache=True)
def _axle(demand, slip, limit, stiff, curve):
    along = max(-limit, min(limit, demand))
    free = math.sqrt(max(0.0, limit**2 - along**2))
    if not free:
        return along, 0.0
    z = stiff * slip / free
    if curve:
        across = free * z / math.sqrt(math.sqrt(1.0 + z**4))
    else:
        across = free * math.tanh(z)
    return along, across


@njit(cache=True)
def _forces(u, v, yaw, angle, gx, front, rear, geometry, tire, opt, k):
    length, share, height, bias = geometry
    mu_f, cf, mu_r, cr = tire
    p, q, curve = opt[0], opt[1], opt[4] != 0.0
    load = G * min(1.0, max(0.0, share - height * gx))
    rload = G - load
    sf, sr = G * share, G * (1 - share)
    fk = load if p == 1.0 else sf * (load / sf) ** p
    rk = rload if p == 1.0 else sr * (rload / sr) ** p
    fg = load if q == 1.0 else sf * (load / sf) ** q
    rg = rload if q == 1.0 else sr * (rload / sr) ** q
    a, b = length * (1 - share), length * share
    fx, fy = _axle(front, angle - math.atan2(v + a * yaw, u), fg * mu_f, fk * cf, curve)
    rx, ry = _axle(rear, math.atan2(b * yaw - v, u), rg * mu_r, rk * cr, curve)
    ry = ry * k  # Y4: the only change
    c_, s_ = math.cos(angle), math.sin(angle)
    x, y = c_ * fx - s_ * fy, s_ * fx + c_ * fy
    return x + rx, y + ry, a * y - b * ry, x, y, rx, ry


@njit(cache=True)
def _integrate(grid, controls, geometry, tire, yaw, opt):
    """harness._integrate with the rear side force scaled by k(slip); slip is controls column 5, s0 is opt[5]."""
    length, share, height, bias = geometry
    inertia = length**2 * share * (1 - share)
    by_load, drag = opt[2] != 0.0, opt[3]
    s0 = opt[5]
    state = np.zeros(6)
    state[0], state[2] = controls[0, 0], yaw
    result = np.empty((len(grid), 14))
    initial = np.empty(6)
    for i in range(len(grid)):
        dt = grid[i + 1] - grid[i] if i + 1 < len(grid) else 0.0
        for stage in range(2):
            speed, steer, bank, grade, opening, slip, loss = controls[i + stage]
            k = 1.0 / math.sqrt(1.0 + (slip / s0) ** 2)
            state[0] = speed
            u, v, r, heading, x, y = state
            drive = max(0.0, opening)
            if by_load:
                gx = (drive - loss - drag * u**2) / G
                fb = min(1.0, max(0.0, share - height * gx))
                front = -fb * loss
                rear = drive - (1 - fb) * loss
            else:
                front = -bias * loss
                rear = drive - (1 - bias) * loss
                gx = (front + rear - drag * u**2) / G
            fx, fy, moment, xf, yf, xr, yr = _forces(u, v, r, steer, gx, front, rear, geometry, tire, opt, k)
            gy = fy / G
            c_, s_ = math.cos(heading), math.sin(heading)
            rate = (
                fx - drag * u**2 - G * grade + r * v,
                (fy + G * math.sin(bank)) / math.cos(bank) - r * u,
                moment / inertia,
                r,
                u * c_ - v * s_,
                u * s_ + v * c_,
            )
            if stage == 0:
                result[i, :6] = state
                result[i, 6:] = gy, fx, fy, moment, xf, yf, xr, yr
                if not dt:
                    break
                for j in range(6):
                    initial[j] = state[j]
                    state[j] += dt * rate[j]
            else:
                for j in range(6):
                    state[j] = (initial[j] + state[j] + dt * rate[j]) / 2
    return result


# ---------------------------------------------------------------------------------------------------------------- slip

def _since_change(gear, t):
    """Seconds since the gear channel last changed (inf before the first change seen in the window), and seconds until
    the next change (inf after the last). The second is used for calibration fixes only, never for the slip signal."""
    n = len(gear)
    change = np.flatnonzero(gear[1:] != gear[:-1]) + 1
    since = np.full(n, np.inf)
    until = np.full(n, np.inf)
    for j in change:
        since[j:] = t[j:] - t[j]
    for j in change[::-1]:
        until[:j] = t[j] - t[:j]
    return since, until


def channels(turn, e):
    gear = np.round(np.asarray(e.gear, dtype=float))
    gear = np.where(np.isfinite(gear), gear, 0.0).astype(int)
    rpm = np.asarray(e.rpm, dtype=float)
    speed = np.asarray(turn.speed, dtype=float)
    since, until = _since_change(gear, turn.t)
    base = (gear >= 1) & np.isfinite(rpm) & (rpm > RPM_MIN) & (speed > SPEED_MIN)
    rho = np.where(base, rpm / np.where(speed > 0, speed, 1.0), np.nan)
    settled = base & (since >= HOLD_S - EPS)
    acc = np.gradient(speed, turn.t) / G
    light = settled & (until >= HOLD_S - EPS) & (np.asarray(e.throttle) < 0.3) & (np.asarray(e.brake) < 1.0) & (np.abs(acc) < 0.15)
    return dict(gear=gear, rho=rho, settled=settled, light=light)


def hold(t, live_value, live):
    """The causal slip: the live value where live, else the last live value while it is at most HOLD_S old, else 0."""
    out = np.zeros(len(t))
    last_t, last_v = -np.inf, 0.0
    for i in range(len(t)):
        if live[i]:
            last_t, last_v = t[i], live_value[i]
            out[i] = last_v
        elif t[i] - last_t <= HOLD_S + EPS:
            out[i] = last_v
    return out


class Slip:
    """Slip tables for one rotation: .slip[cal][window_id] (causal slip per fix), .live[cal][window_id] (bool per fix)."""

    def __init__(self, dev, extra, rot):
        self.rot = rot
        fit_df, check_df = h.rotation(dev, rot)
        fit_dates = set(fit_df.date)
        ch = {r.window_id: channels(r.turn, extra.loc[r.window_id]) for r in dev.itertuples()}
        self.ch = ch
        # calibration 1: per (period, gear) on fit dates; fallback per gear on fit dates
        cells, gears = {}, {}
        for r in dev.itertuples():
            if r.date not in fit_dates:
                continue
            d = ch[r.window_id]
            m = d["light"]
            for g in np.unique(d["gear"][m]):
                values = d["rho"][m & (d["gear"] == g)]
                cells.setdefault((r.period, int(g)), []).append(values)
                gears.setdefault(int(g), []).append(values)
        self.n1 = {key: int(sum(len(v) for v in vs)) for key, vs in cells.items()}
        self.ratio1_cell = {key: float(np.median(np.concatenate(vs))) for key, vs in cells.items() if self.n1[key] >= MIN_CELL}
        self.ratio1_gear = {g: float(np.median(np.concatenate(vs))) for g, vs in gears.items() if sum(len(v) for v in vs) >= MIN_CELL}
        # calibration 2: per (session, gear) on the session's own windows; fallback session constant times calibration 1
        cells2, rel = {}, {}
        for r in dev.itertuples():
            d = ch[r.window_id]
            m = d["light"]
            for g in np.unique(d["gear"][m]):
                values = d["rho"][m & (d["gear"] == g)]
                cells2.setdefault((r.sid, int(g)), []).append(values)
                base = self.ratio1(r.period, int(g))
                if np.isfinite(base):
                    rel.setdefault(r.sid, []).append(values / base)
        self.n2 = {key: int(sum(len(v) for v in vs)) for key, vs in cells2.items()}
        self.ratio2_cell = {key: float(np.median(np.concatenate(vs))) for key, vs in cells2.items() if self.n2[key] >= MIN_CELL}
        self.session_constant = {s: float(np.median(np.concatenate(vs))) for s, vs in rel.items() if sum(len(v) for v in vs) >= MIN_CELL}
        self.slip, self.live, self.source = {1: {}, 2: {}}, {1: {}, 2: {}}, {1: {}, 2: {}}
        for r in dev.itertuples():
            d = ch[r.window_id]
            for cal in (1, 2):
                ratio, source = self._ratios(cal, r.period, r.sid, d["gear"])
                live = d["settled"] & np.isfinite(ratio)
                value = np.where(live, d["rho"] / np.where(live, ratio, 1.0) - 1.0, 0.0)
                self.slip[cal][r.window_id] = hold(r.turn.t, value, live)
                self.live[cal][r.window_id] = live
                self.source[cal][r.window_id] = source

    def ratio1(self, period, gear):
        if (period, gear) in self.ratio1_cell:
            return self.ratio1_cell[(period, gear)]
        return self.ratio1_gear.get(gear, np.nan)

    def ratio2(self, period, sid, gear):
        if (sid, gear) in self.ratio2_cell:
            return self.ratio2_cell[(sid, gear)], 0
        base = self.ratio1(period, gear)
        if sid in self.session_constant:
            return self.session_constant[sid] * base, 1
        return base, 2

    def _ratios(self, cal, period, sid, gear):
        """Per fix: the ratio, and its source (calibration 1: 0 period and gear, 1 gear only; calibration 2: 0 session and
        gear, 1 session constant, 2 calibration 1; -1 none)."""
        ratio = np.full(len(gear), np.nan)
        source = np.full(len(gear), -1)
        for g in np.unique(gear):
            if g < 1:
                continue
            if cal == 1:
                value = self.ratio1(period, int(g))
                src = 0 if (period, int(g)) in self.ratio1_cell else 1
            else:
                value, src = self.ratio2(period, sid, int(g))
            if np.isfinite(value):
                ratio[gear == g] = value
                source[gear == g] = src
        return ratio, source


TABLES = {}  # rotation -> Slip


def load(dev=None, rotations=(1, 2, 3)):
    dev = h.dev() if dev is None else dev
    extra = merit.extra()
    for rot in rotations:
        if rot not in TABLES:
            TABLES[rot] = Slip(dev, extra, rot)
    return dev


# ------------------------------------------------------------------------------------------- harness hooks and the fit

def prepare(frame, opt=h.SHIPPED, smooth=0.0, step=0.005):
    cases = _h_prepare(frame, opt, smooth, step)
    if len(opt) > 5:
        table = TABLES[int(opt[7])].slip[int(opt[6])]
        for case, wid in zip(cases, frame.window_id):
            case.controls[:, 5] = np.interp(case.grid, case.turn.t, table[wid])
            case.window_id = wid
    return cases


def run(case, x6, opt=h.SHIPPED):
    if len(opt) <= 5:
        return _h_run(case, x6, opt)
    turn = case.turn
    case.controls[:, 1] = np.deg2rad(np.interp(case.grid - x6[1], turn.t, turn.steer)) / x6[0]
    tire = (float(x6[4]), float(x6[5]), float(x6[2]), float(x6[3]))
    return _integrate(case.grid, case.controls, h.GEO, tire, float(np.deg2rad(turn.yaw[0])), opt)


def install():
    h.prepare = prepare
    h.run = run


def spec(names, cal, rot):
    """V1's fit (rear grip 2.0 and rear stiffness 35 pinned, candidate.pinned's eight starts) with one more value, s0."""
    count = len(names)
    layout = ["ratio", "delay", "s0"] + [f"front_{kind}_{name[-1]}" for name in names for kind in ("grip", "stiffness")]

    def expand(theta):
        xs = {name: np.array([theta[0], theta[1], REAR_GRIP, REAR_STIFFNESS, theta[3 + 2 * i], theta[4 + 2 * i]])
              for i, name in enumerate(names)}
        return xs, options(theta[2], cal, rot)

    v1 = c.pinned(names, c.A, REAR_GRIP, REAR_STIFFNESS)
    starts = []
    for index, s in enumerate(v1["starts"]):
        parity = ((index >> 2) + (index >> 1) + index) & 1  # the three two-level axes of V1's grid
        starts.append(np.r_[s[:2], S0_STARTS[parity], s[2:]])
    lower = v1["lower"][:2] + [S0_LOWER] + v1["lower"][2:]
    upper = v1["upper"][:2] + [S0_UPPER] + v1["upper"][2:]
    return dict(expand=expand, starts=starts, lower=lower, upper=upper, layout=layout, v1=v1)


def fit_start(sample, cal, rot, index, max_nfev=200):
    """One start of the Y4 fit: V1's procedure (score loss) with s0 added. Returns the harness's result with xs and values."""
    install()
    sp = spec(h.periods(sample), cal, rot)
    labels, weights = c.score_labels(sample)
    r = h.fit(sample, options(S0_OFF, cal, rot), starts=[sp["starts"][index]], expand=sp["expand"], lower=sp["lower"],
              upper=sp["upper"], labels=labels, weights=weights, max_nfev=max_nfev, workers=1)[0]
    r["xs"] = sp["expand"](r["theta"])[0]
    r["values"] = dict(zip(sp["layout"], (float(v) for v in r["theta"])))
    return r, sp
