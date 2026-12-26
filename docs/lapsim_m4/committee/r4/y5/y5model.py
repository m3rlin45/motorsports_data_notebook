"""Y5 model module (round 4): two switches on top of the committee harness, both off by default.

    import y5model as m
    m.install()                      # h.prepare and h.run now point at this module (h.fit, h.evaluate, c.screen use them)
    opt = m.options(k=0.0, booking=False, bias=h.GEO[3])   # neutral: the harness's own arithmetic, c.A
    spec = m.spec(names, "B")        # V1's layout (rear grip 2.0, rear stiffness 35 pinned) plus the arm's new value(s)

Copied from data/harness.py and changed: _forces (one branch for k), _integrate (one branch for booking), prepare (extra control
columns), run (calls this module's _integrate). h._axle is used as it is. Nothing in data/ is edited.

Arm B, "k": rear cornering stiffness is divided by (1 + k * |rear longitudinal force| / rear axle load), both per unit mass, the
force after the grip cap, the load as the harness computes it (static share plus transfer). k = 0 skips the branch. The grip cap
and the friction circle are untouched.

Arm A, "booking" with one fitted "bias". Per fix, T = d(speed)/dt + g * grade + CAR_DRAG * speed^2 is what the tires must supply
(drag goes to the body through the harness's own drag switch). T >= 0 is rear drive, as in V1. Of a negative T:
    brake pressure > 0                                -> brake force, bias to the front axle, 1 - bias to the rear;
    brake pressure = 0, throttle < 0.05, gear >= 1    -> engine braking, all to the rear axle;
    otherwise (on throttle, or gear 0)                -> to the body: no tire force, but it still counts in the load transfer.
The three parts are formed on the turn's clock from that fix's brake, throttle and gear, then interpolated to the 5 ms grid like
every other input. booking off skips all of it and uses the geometry's fixed bias, as the harness does.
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

G = h.G
OFF_THROTTLE = 0.05
BOUNDS = {"k": (0.0, 3.0), "bias": (0.30, 0.95)}
START = {"k": (0.2, 0.8), "bias": (0.55, 0.75)}
ARMS = {"V1": (), "A": ("bias",), "B": ("k",), "AB": ("k", "bias")}
_HARNESS_PREPARE, _HARNESS_RUN = h.prepare, h.run
_EXTRA = None


def options(k=0.0, booking=False, bias=None):
    """c.A (load exponents 0.5) with the two switches appended: [p, q, split, drag, curve, k, booking, bias]."""
    opt = np.concatenate([c.A, [k, float(booking), h.GEO[3] if bias is None else bias]])
    if booking:
        opt[3] = h.CAR_DRAG
    return opt


NEUTRAL = options()


@njit(cache=True)
def _forces(u, v, yaw, angle, gx, front, rear, geometry, tire, opt):
    length, share, height, bias = geometry
    mu_f, cf, mu_r, cr = tire
    p, q, curve = opt[0], opt[1], opt[4] != 0.0
    k = opt[5]
    load = G * min(1.0, max(0.0, share - height * gx))
    rload = G - load
    sf, sr = G * share, G * (1 - share)
    fk = load if p == 1.0 else sf * (load / sf) ** p
    rk = rload if p == 1.0 else sr * (rload / sr) ** p
    fg = load if q == 1.0 else sf * (load / sf) ** q
    rg = rload if q == 1.0 else sr * (rload / sr) ** q
    a, b = length * (1 - share), length * share
    fx, fy = h._axle(front, angle - math.atan2(v + a * yaw, u), fg * mu_f, fk * cf, curve)
    rear_stiffness = rk * cr
    if k != 0.0:
        cap = rg * mu_r
        along = max(-cap, min(cap, rear))
        rear_stiffness = rear_stiffness / (1.0 + k * abs(along) / max(rload, 1e-9))
    rx, ry = h._axle(rear, math.atan2(b * yaw - v, u), rg * mu_r, rear_stiffness, curve)
    cs, sn = math.cos(angle), math.sin(angle)
    x, y = cs * fx - sn * fy, sn * fx + cs * fy
    return x + rx, y + ry, a * y - b * ry, x, y, rx, ry


@njit(cache=True)
def _integrate(grid, controls, geometry, tire, yaw, opt):
    """harness._integrate with the booking branch. Control columns: speed, steer, bank, grade, opening, (unused), brake or whole
    loss, engine-braking loss, body loss. Columns out as in the harness."""
    length, share, height, bias = geometry
    inertia = length**2 * share * (1 - share)
    by_load, drag = opt[2] != 0.0, opt[3]
    booking = opt[6] != 0.0
    state = np.zeros(6)
    state[0], state[2] = controls[0, 0], yaw
    result = np.empty((len(grid), 14))
    initial = np.empty(6)
    for i in range(len(grid)):
        dt = grid[i + 1] - grid[i] if i + 1 < len(grid) else 0.0
        for stage in range(2):
            row = controls[i + stage]
            speed, steer, bank, grade, opening, loss = row[0], row[1], row[2], row[3], row[4], row[6]
            state[0] = speed
            u, v, r, heading, x, y = state
            drive = max(0.0, opening)
            if booking:
                front = -opt[7] * loss
                rear = drive - (1 - opt[7]) * loss - row[7]
                gx = (front + rear - row[8] - drag * u**2) / G
            elif by_load:
                gx = (drive - loss - drag * u**2) / G
                fb = min(1.0, max(0.0, share - height * gx))
                front = -fb * loss
                rear = drive - (1 - fb) * loss
            else:
                front = -bias * loss
                rear = drive - (1 - bias) * loss
                gx = (front + rear - drag * u**2) / G
            fx, fy, moment, xf, yf, xr, yr = _forces(u, v, r, steer, gx, front, rear, geometry, tire, opt)
            gy = fy / G
            cs, sn = math.cos(heading), math.sin(heading)
            rate = (
                fx - drag * u**2 - G * grade + r * v,
                (fy + G * math.sin(bank)) / math.cos(bank) - r * u,
                moment / inertia,
                r,
                u * cs - v * sn,
                u * sn + v * cs,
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


def _channels():
    global _EXTRA
    if _EXTRA is None:
        import merit

        e = merit.extra()
        _EXTRA = {w: (np.asarray(t, float), np.asarray(b, float), np.asarray(g, float))
                  for w, t, b, g in zip(e.index, e.throttle, e.brake, e.gear)}
    return _EXTRA


def book(turn, throttle, brake, gear, drag=h.CAR_DRAG):
    """Per fix: (T, brake loss, engine-braking loss, body loss), all per unit mass, the three losses >= 0 and summing to max(0, -T)."""
    demand = h.effort_of(turn) + drag * turn.speed**2
    loss = np.maximum(0, -demand)
    pressed = brake > 0
    engine = ~pressed & (throttle < OFF_THROTTLE) & (np.round(gear) >= 1)
    return demand, loss * pressed, loss * engine, loss * (~pressed & ~engine)


def prepare(frame, opt=NEUTRAL, smooth=0.0, step=0.005):
    opt = np.asarray(opt, dtype=float)
    booking = len(opt) > 5 and opt[6] != 0.0
    if booking and (smooth or opt[2] != 0.0 or opt[3] != h.CAR_DRAG):
        raise ValueError("booking runs with drag = CAR_DRAG, no smoothing and the fixed-split branch")
    extra = _channels() if booking else None
    cases = []
    for window_id, turn in zip(frame.window_id, frame.turn):
        t = turn.t
        grid = np.linspace(t[0], t[-1], max(1, round((t[-1] - t[0]) / step)) + 1)
        bank = np.zeros_like(t) if turn.bank is None else turn.bank
        grade = np.zeros_like(t) if turn.grade is None else turn.grade
        if booking:
            throttle, brake, gear = extra[window_id]
            if not (len(throttle) == len(brake) == len(gear) == len(t)):
                raise ValueError("driver channels are not on the turn's clock")
            demand, brake_loss, engine_loss, body_loss = book(turn, throttle, brake, gear, opt[3])
            columns = (turn.speed, turn.steer, bank, grade, demand, np.ones_like(t), brake_loss, engine_loss, body_loss)
        else:
            effort = h.effort_of(turn, smooth) + opt[3] * turn.speed**2
            columns = (turn.speed, turn.steer, bank, grade, effort, np.ones_like(t), np.maximum(0, -effort), np.zeros_like(t), np.zeros_like(t))
        controls = np.column_stack([np.interp(grid, t, x) for x in columns])
        if not np.isfinite(controls).all() or not np.isfinite(turn.yaw[0]):
            raise ValueError("missing turn input")
        cases.append(h.Case(turn, turn.period, grid, controls))
    return cases


def _full(opt):
    opt = np.asarray(opt, dtype=float)
    return opt if len(opt) == 8 else np.concatenate([opt, [0.0, 0.0, h.GEO[3]]])


def run(case, x6, opt=NEUTRAL):
    turn = case.turn
    case.controls[:, 1] = np.deg2rad(np.interp(case.grid - x6[1], turn.t, turn.steer)) / x6[0]
    tire = (float(x6[4]), float(x6[5]), float(x6[2]), float(x6[3]))
    return _integrate(case.grid, case.controls, h.GEO, tire, float(np.deg2rad(turn.yaw[0])), _full(opt))


def install():
    h.prepare, h.run = prepare, run


def uninstall():
    h.prepare, h.run = _HARNESS_PREPARE, _HARNESS_RUN


def spec(names, arm):
    """V1's fit layout (ratio, delay, front grip and stiffness per setup; rear grip 2.0 and rear stiffness 35 pinned) with the
    arm's new values appended, one each for all setups. Eight starts: V1's grid (ratio 12 / 16, delay 0.05 / 0.10, front grip
    1.15 / 1.40); k starts at 0.2 or 0.8 by the parity of the three grid indices, bias at 0.55 or 0.75 by the parity of the
    ratio and delay indices (of all three in arm A, where it is the only new value)."""
    base = c.pinned(names, c.A, rear_grip=2.0, rear_stiffness=35.0)
    new = ARMS[arm]
    n0 = len(base["layout"])

    def expand(theta):
        xs, _ = base["expand"](theta[:n0])
        values = dict(zip(new, theta[n0:]))
        return xs, options(k=values.get("k", 0.0), booking="bias" in values, bias=values.get("bias"))

    starts = []
    for i, start in enumerate(base["starts"]):
        ratio_i, delay_i, grip_i = i >> 2, (i >> 1) & 1, i & 1
        pick = {"k": (ratio_i + delay_i + grip_i) % 2, "bias": (ratio_i + delay_i + (grip_i if arm == "A" else 0)) % 2}
        starts.append(np.concatenate([start, [START[name][pick[name]] for name in new]]))
    return dict(expand=expand, starts=starts, lower=base["lower"] + [BOUNDS[name][0] for name in new],
                upper=base["upper"] + [BOUNDS[name][1] for name in new], layout=base["layout"] + list(new), arm=arm)


def fit(sample, arm, *, starts=None, max_nfev=200, workers=1):
    """c.fit's call of h.fit (score loss, same tolerances), on this module's spec. install() must have been called."""
    s = spec(h.periods(sample), arm)
    labels, weights = c.score_labels(sample)
    fits = h.fit(sample, options(booking="bias" in ARMS[arm]), starts=s["starts"] if starts is None else starts, expand=s["expand"],
                 lower=s["lower"], upper=s["upper"], labels=labels, weights=weights, max_nfev=max_nfev, workers=workers, step=0.005)
    for f in fits:
        f["xs"], f["opt"] = s["expand"](f["theta"])
        f["values"] = dict(zip(s["layout"], (float(v) for v in f["theta"])))
    return fits, s


def bounds_hit(theta, s):
    """Names of fitted values within 0.5% of a bound (h.at_bounds), plus k below 0.01 (h.at_bounds cannot see a bound at zero)."""
    hit = [s["layout"][i] for i in h.at_bounds(theta, s["lower"], s["upper"])]
    if "k" in s["layout"] and theta[s["layout"].index("k")] < 0.01 and "k" not in hit:
        hit.append("k")
    return hit
