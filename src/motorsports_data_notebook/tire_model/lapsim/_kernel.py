"""The solver compiled, where numba is installed: one lane per lap."""

from __future__ import annotations

import math
from contextlib import contextmanager

import numpy as np

try:  # pragma: no cover - which branch runs depends on the environment
    from numba import get_num_threads, njit, prange, set_num_threads  # type: ignore[import-not-found,unused-ignore]

    HAVE_NUMBA = True
except Exception:  # noqa: BLE001 - any failure to import means: not compiled
    HAVE_NUMBA = False
    prange = range  # type: ignore[assignment,misc,unused-ignore]

    def njit(*args, **kwargs):  # type: ignore[no-untyped-def,no-redef]
        """A stand-in that leaves the function as it is."""
        if len(args) == 1 and callable(args[0]) and not kwargs:
            return args[0]
        return lambda fn: fn


@contextmanager
def thread_limit(n):  # type: ignore[no-untyped-def]
    if not HAVE_NUMBA:
        yield
        return
    was = get_num_threads()
    set_num_threads(max(1, min(n, was)))
    try:
        yield
    finally:
        set_num_threads(was)


@njit(cache=True)
def _drive(v, i, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g, drive_share):  # type: ignore[no-untyped-def]
    lat = v * v * kap[i] - gsb[i]  # what the tyres hold: cornering less the bank's share
    a_y = mu * (g * cos[i] + v * v * kv[i])
    room = a_y * a_y - lat * lat
    x = v * inv_dv
    k = int(x)
    p = ptab[k] + (x - k) * (ptab[k + 1] - ptab[k])
    engine = p / v - kc * lat * lat / g
    # the driven axle's share of what is left of the grip
    grip = drive_share * math.sqrt(room) if room > 0.0 else 0.0
    tyre = engine if engine < grip else grip
    return tyre - c * v * v - g * grd[i]


@njit(cache=True)
def _brake(v, i, kap, cos, kv, grd, gsb, mu, mub, c, g, be):  # type: ignore[no-untyped-def]
    load = g * cos[i] + v * v * kv[i]
    a_y = mu * load
    used = abs(v * v * kap[i] - gsb[i]) / a_y if a_y > 0.0 else 1.0
    left = 1.0 - used
    if left < 0.0:
        left = 0.0
    elif be > 0.0:
        left = (1.0 - be) * left + be * math.sqrt(1.0 - used * used)
    return -mub * load * left - c * v * v - g * grd[i]


@njit(cache=True)
def _in_table(lim, ptab, inv_dv, v_start):  # type: ignore[no-untyped-def]
    reach = (ptab.shape[0] - 1) / inv_dv - 5.0
    for i in range(len(lim)):
        if not (0.0 <= lim[i] <= reach):
            return False
    return math.isnan(v_start) or v_start >= 0.0


@njit(cache=True)
def _step_on(  # type: ignore[no-untyped-def]
    v_i,
    i,
    j,
    kap,
    cos,
    kv,
    grd,
    gsb,
    lim,
    ptab,
    inv_dv,
    mu,
    c,
    kc,
    g,
    ds,
    floor,
    rounds,
    tol,
    drive_share,
):
    floor2 = floor * floor
    e_i = v_i * v_i
    f_i = _drive(v_i, i, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g, drive_share)
    v_j = v_i
    moved = 0.0
    for _ in range(rounds):
        e_j = e_i + ds * (
            f_i + _drive(v_j, j, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g, drive_share)
        )
        new = math.sqrt(e_j if e_j > floor2 else floor2)
        moved = abs(new - v_j)
        v_j = new
    if moved < tol:
        return v_j
    lo = floor
    hi = (v_i if v_i > lim[j] else lim[j]) + 5.0
    while hi - lo > tol:
        mid = 0.5 * (lo + hi)
        f_mid = _drive(mid, j, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g, drive_share)
        if mid * mid - e_i - ds * (f_i + f_mid) > 0.0:
            hi = mid
        else:
            lo = mid
    return 0.5 * (lo + hi)


@njit(cache=True)
def _step_back(  # type: ignore[no-untyped-def]
    v_j, i, j, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds, floor, rounds
):
    floor2 = floor * floor
    e_j = v_j * v_j
    b_j = _brake(v_j, j, kap, cos, kv, grd, gsb, mu, mub, c, g, be)
    v_i = v_j
    for _ in range(rounds):
        at = v_i if v_i < lim[i] else lim[i]
        e_i = e_j - ds * (b_j + _brake(at, i, kap, cos, kv, grd, gsb, mu, mub, c, g, be))
        v_i = math.sqrt(e_i if e_i > floor2 else floor2)
    return v_i


#: Past this size :func:`_cannot_lower` does not answer: with every number
#: of the road, the car and the speeds within it no step back can overflow
#: (the largest product it makes is of five of them).
SANE = 1e15


@njit(cache=True)
def _sane_road(kap, grd, kv, cos, gsb, lim, mu, mub, c, be, g, ds, floor, rounds):  # type: ignore[no-untyped-def]
    """Whether the numbers :func:`_cannot_lower` stands on have the signs
    and sizes it needs: every one finite and within :data:`SANE`; the
    grips, the drag, the floor and the limits not negative, ``be`` in
    [0, 1], ``g`` and ``ds`` positive, one round at least."""
    if rounds < 1 or not (0.0 <= be <= 1.0) or not (0.0 < g <= SANE and 0.0 < ds <= SANE):
        return False
    if not (0.0 <= mu <= SANE and 0.0 <= mub <= SANE and 0.0 <= c <= SANE):
        return False
    if not 0.0 <= floor <= SANE:
        return False
    for i in range(len(lim)):
        if not (0.0 <= lim[i] <= SANE and abs(kap[i]) <= SANE and abs(grd[i]) <= SANE):
            return False
        if not (abs(kv[i]) <= SANE and abs(cos[i]) <= SANE and abs(gsb[i]) <= SANE):
            return False
    return True


@njit(cache=True)
def _cannot_lower(v_j, v_i, i, j, kv, cos, grd, lim, g, ds, floor):  # type: ignore[no-untyped-def]
    if not (0.0 <= v_j <= SANE):
        return False
    if not g * cos[j] + v_j * v_j * kv[j] >= 0.0:
        return False
    if kv[i] < 0.0:
        if not g * cos[i] + lim[i] * lim[i] * kv[i] >= 0.0:
            return False
    elif not g * cos[i] >= 0.0:
        return False
    e = v_j * v_j - ds * ((0.0 - g * grd[j]) + (0.0 - g * grd[i]))
    floor2 = floor * floor
    return math.sqrt(e if e > floor2 else floor2) >= v_i


@njit(cache=True)
def passes(  # type: ignore[no-untyped-def]
    kap, grd, kv, cos, gsb, lim, ptab, inv_dv, mu, mub, c, kc, be, g, ds, closed,
    v_start, v_end, floor, rounds, tol, close_tol, close_rounds, drive_share,
):  # fmt: skip
    """Node speeds from the arrays of a profile already turned to start at its slowest apex.
    ``v_start`` and ``v_end`` are NaN where none is given.
    """
    n = len(lim)
    if not _in_table(lim, ptab, inv_dv, v_start):
        return np.full(n, np.nan)
    v = lim.copy()
    if not closed and not math.isnan(v_start):
        v[0] = v_start if v_start < lim[0] else lim[0]
    for _ in range(close_rounds if closed else 1):
        for i in range(n - 1):
            step = _step_on(
                v[i], i, i + 1, kap, cos, kv, grd, gsb, lim, ptab, inv_dv, mu, c, kc, g, ds,
                floor, rounds, tol, drive_share,
            )  # fmt: skip
            v[i + 1] = step if step < lim[i + 1] else lim[i + 1]
        if not closed:
            break
        step = _step_on(
            v[n - 1], n - 1, 0, kap, cos, kv, grd, gsb, lim, ptab, inv_dv, mu, c, kc, g, ds,
            floor, rounds, tol, drive_share,
        )  # fmt: skip
        closing = step if step < lim[0] else lim[0]
        gap = v[0] - closing
        v[0] = closing
        if abs(gap) < close_tol:
            break
    v0 = v[0]
    if closed:
        back = _step_back(
            v[0], n - 1, 0, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds, floor, rounds
        )
        if back < v[n - 1]:
            v[n - 1] = back
    elif not math.isnan(v_end) and v_end < v[n - 1]:
        v[n - 1] = v_end
    sane = closed and _sane_road(kap, grd, kv, cos, gsb, lim, mu, mub, c, be, g, ds, floor, rounds)
    for i in range(n - 2, -1, -1):
        if sane and _cannot_lower(v[i + 1], v[i], i, i + 1, kv, cos, grd, lim, g, ds, floor):
            continue
        back = _step_back(
            v[i + 1], i, i + 1, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds, floor, rounds
        )
        if back < v[i]:
            v[i] = back
    if closed and v[0] != v0:
        back = _step_back(
            v[0], n - 1, 0, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds, floor, rounds
        )
        i = n - 1
        while i >= 0 and back < v[i]:
            v[i] = back
            i -= 1
            if i >= 0:
                back = _step_back(
                    v[i + 1], i, i + 1, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds,
                    floor, rounds,
                )  # fmt: skip
    return v


@njit(cache=True)
def open_peaks(v, ds, tau, closed, out):  # type: ignore[no-untyped-def]
    """``v`` with every speed peak cut flat where it is ``tau`` seconds long, into ``out``."""
    n = len(v)
    steps = n if closed else n - 1
    dt = np.empty(n)  # from each node to the next
    for k in range(n):
        j = k + 1 if k + 1 < n else 0
        dt[k] = ds / (0.5 * (v[k] + v[j]))
    low = np.empty(n)
    for i in range(n):
        m = v[i]
        acc = 0.0
        k = i
        for _ in range(steps):
            if not closed and k == n - 1:
                break
            j = k + 1 if k + 1 < n else 0
            if acc + dt[k] <= tau:
                acc += dt[k]
                k = j
                if v[k] < m:
                    m = v[k]
            else:
                end = v[k] + (tau - acc) / dt[k] * (v[j] - v[k])
                if end < m:
                    m = end
                break
        low[i] = m
    first = v[0]  # the lowest speed from an open profile's start to each node
    for i in range(n):
        if v[i] < first:
            first = v[i]
        m = low[i]
        acc = 0.0
        k = i
        for _ in range(steps):
            if not closed and k == 0:
                # the windows that begin before an open profile's start hold
                # only what is in it: the start is not a peak to be cut
                if first > m:
                    m = first
                break
            j = k - 1 if k > 0 else n - 1
            if acc + dt[j] <= tau:
                acc += dt[j]
                k = j
                if low[k] > m:
                    m = low[k]
            else:
                end = low[k] + (tau - acc) / dt[j] * (low[j] - low[k])
                if end > m:
                    m = end
                break
        out[i] = m if m < v[i] else v[i]


@njit(cache=True)
def nearest_vertex(xr, yr, x, y, centre, half, last):  # type: ignore[no-untyped-def]
    out = np.empty(len(x), np.int64)
    for i in range(len(x)):
        first = centre[i] - half
        if first < 0:
            first = 0
        elif first > last:
            first = last
        best = first
        best_d = np.inf
        for k in range(-half, half + 1):
            c = centre[i] + k
            if c < 0:
                c = 0
            elif c > last:
                c = last
            dx = x[i] - xr[c]
            dy = y[i] - yr[c]
            d = dx * dx + dy * dy
            if d < best_d:
                best_d = d
                best = c
        out[i] = best
    return out


@njit(cache=True)
def sorted_bounds(key, query, right):  # type: ignore[no-untyped-def]
    """``np.searchsorted(key, query, side)`` where both are sorted: one
    walk along the two instead of a binary search per query."""
    n = len(key)
    out = np.empty(len(query), np.int64)
    j = 0
    for i in range(len(query)):
        q = query[i]
        if right:
            while j < n and key[j] <= q:
                j += 1
        else:
            while j < n and key[j] < q:
                j += 1
        out[i] = j
    return out


INV_DV, G, V_MAX, FLOOR, STEP_TOL, CLOSE_TOL, ROUNDS, CLOSE_ROUNDS, U_MIN, U_MAX, U_TOL = range(11)
BRENT_RTOL = 4.0 * 2.220446049250313e-16
BRENT_MAXITER = 100


@njit(cache=True)
def lap_nodes(u, capped, lane, out):  # type: ignore[no-untyped-def]
    """Drive one row of a batch and return its lap time."""
    road, ptab, nums, cst, closed = lane
    kap, grd, kv, cos, gsb = road
    ds, v_start, v_end, mu_y, mu_b, w, c, kc, be, ons, cap, _, own_brake, drive_share = nums
    if capped and u > cap:
        mu = mu_y * cap * w
        mub = min(mu_b * u, own_brake * cap) * w
    else:
        mu = mu_y * u * w
        mub = mu_b * u * w
    n = len(kap)
    g = cst[G]
    v_max = cst[V_MAX]
    floor2 = cst[FLOOR] * cst[FLOOR]
    lim = np.empty(n)
    start = 0
    for i in range(n):
        den = kap[i] - mu * kv[i]
        v2 = (mu * g * cos[i] + gsb[i]) / den if den > 1e-9 else v_max * v_max
        if v2 < floor2:
            v2 = floor2
        top = math.sqrt(v2)
        if top > v_max:
            top = v_max
        lim[i] = top
        if closed and top < lim[start]:
            start = i
    # Rotate the entire road to the lowest apex, preserving the pass order.
    road_r = np.empty((5, n))
    lim_r = np.empty(n)
    for i in range(n):
        k = i + start
        if k >= n:
            k -= n
        road_r[0, i], road_r[1, i], road_r[2, i] = kap[k], grd[k], kv[k]
        road_r[3, i], road_r[4, i], lim_r[i] = cos[k], gsb[k], lim[k]
    v = passes(
        road_r[0], road_r[1], road_r[2], road_r[3], road_r[4], lim_r, ptab,
        cst[INV_DV], mu, mub, c, kc, be, g, ds, closed, v_start, v_end, cst[FLOOR],
        int(cst[ROUNDS]), cst[STEP_TOL], cst[CLOSE_TOL], int(cst[CLOSE_ROUNDS]), drive_share,
    )  # fmt: skip
    if ons > 0.0:
        flat = np.empty(n)
        open_peaks(v, ds, ons, closed, flat)
        v = flat
    for i in range(n):
        k = i + start
        out[k if k < n else k - n] = v[i]
    t = 0.0
    for i in range(n if closed else n - 1):
        j = i + 1 if i + 1 < n else 0
        t += ds / (0.5 * (out[i] + out[j]))
    return t


@njit(cache=True)
def _miss(u, target, lane, out, capped=False):  # type: ignore[no-untyped-def]
    return lap_nodes(u, capped, lane, out) - target


@njit(cache=True)
def _bisect_u(target, lane, out):  # type: ignore[no-untyped-def]
    cst = lane[3]
    lo, hi = cst[U_MIN], cst[U_MAX]
    f_lo = _miss(lo, target, lane, out)
    f_hi = _miss(hi, target, lane, out)
    if not (f_hi <= 0.0 <= f_lo):
        return np.nan, False
    while hi - lo > cst[U_TOL]:
        mid = 0.5 * (lo + hi)
        if _miss(mid, target, lane, out) > 0.0:
            lo = mid
        else:
            hi = mid
    return 0.5 * (lo + hi), True


@njit(cache=True)
def _bracket(guess, cst):  # type: ignore[no-untyped-def]
    return max(guess * 0.94, cst[U_MIN]), min(guess * 1.06, cst[U_MAX])


@njit(cache=True)
def bracket_times(guess, lane, out):  # type: ignore[no-untyped-def]
    if not math.isfinite(guess):
        return np.nan, np.nan
    lo, hi = _bracket(guess, lane[3])
    return lap_nodes(lo, False, lane, out), lap_nodes(hi, False, lane, out)


@njit(cache=True)
def _search_u(target, guess, t_lo, t_hi, lane, out):  # type: ignore[no-untyped-def]
    if not (math.isfinite(target) and math.isfinite(guess)):
        return _bisect_u(target, lane, out)
    cst = lane[3]
    u_min = cst[U_MIN]
    u_max = cst[U_MAX]
    lo, hi = _bracket(guess, cst)
    f_lo = t_lo - target
    f_hi = t_hi - target
    for _ in range(8):
        if f_lo >= 0.0 >= f_hi:
            break
        if f_lo < 0.0:
            if lo <= u_min:
                return np.nan, False
            hi, f_hi = lo, f_lo
            lo = max(lo * 0.85, u_min)
            f_lo = _miss(lo, target, lane, out)
        else:
            if hi >= u_max:
                return np.nan, False
            lo, f_lo = hi, f_hi
            hi = min(hi * 1.15, u_max)
            f_hi = _miss(hi, target, lane, out)
    if not (f_lo >= 0.0 >= f_hi):
        return _bisect_u(target, lane, out)
    return _brent(lo, hi, f_lo, f_hi, target, lane, out, False), True


@njit(cache=True)
def _brent(lo, hi, f_lo, f_hi, target, lane, out, capped):  # type: ignore[no-untyped-def]
    if f_lo == 0.0:
        return lo
    if f_hi == 0.0:
        return hi
    xtol = lane[3][U_TOL]
    xpre = lo
    xcur = hi
    fpre = f_lo
    fcur = f_hi
    xblk = 0.0
    fblk = 0.0
    spre = 0.0
    scur = 0.0
    for _ in range(BRENT_MAXITER):
        if fpre != 0.0 and fcur != 0.0 and ((fpre < 0.0) != (fcur < 0.0)):
            xblk = xpre
            fblk = fpre
            spre = xcur - xpre
            scur = spre
        if abs(fblk) < abs(fcur):
            xpre = xcur
            xcur = xblk
            xblk = xpre
            fpre = fcur
            fcur = fblk
            fblk = fpre
        delta = (xtol + BRENT_RTOL * abs(xcur)) / 2.0
        sbis = (xblk - xcur) / 2.0
        if fcur == 0.0 or abs(sbis) < delta:
            break
        if abs(spre) > delta and abs(fcur) < abs(fpre):
            if xpre == xblk:  # interpolate
                stry = -fcur * (xcur - xpre) / (fcur - fpre)
            else:  # extrapolate
                dpre = (fpre - fcur) / (xpre - xcur)
                dblk = (fblk - fcur) / (xblk - xcur)
                stry = -fcur * (fblk * dblk - fpre * dpre) / (dblk * dpre * (fblk - fpre))
            bound = 3.0 * abs(sbis) - delta
            if abs(spre) < bound:
                bound = abs(spre)
            if 2.0 * abs(stry) < bound:
                spre = scur
                scur = stry
            else:
                spre = sbis
                scur = sbis
        else:
            spre = sbis
            scur = sbis
        xpre = xcur
        fpre = fcur
        if abs(scur) > delta:
            xcur += scur
        else:
            xcur += delta if sbis > 0.0 else -delta
        fcur = _miss(xcur, target, lane, out, capped)
    return xcur


@njit(cache=True)
def _solve_capped(target, lane, out):  # type: ignore[no-untyped-def]
    nums = lane[2]
    lo = nums[10]
    hi = lo / nums[11] if nums[11] > 0.0 else lo
    if not hi > lo:
        return np.nan, False
    f_hi = _miss(hi, target, lane, out, True)
    if not f_hi <= 0.0:
        return np.nan, False
    f_lo = _miss(lo, target, lane, out, True)
    if f_lo <= 0.0:
        return lo, True
    return _brent(lo, hi, f_lo, f_hi, target, lane, out, True), True


@njit(cache=True)
def _row(a, i):  # type: ignore[no-untyped-def]
    return a[0 if len(a) == 1 else i]


@njit(cache=True)
def _lane_input(b, road, ptabs, line, which, params, cst, closed):  # type: ignore[no-untyped-def]
    i = line[b]
    curvature, grd, vertical = _row(road[0], i), _row(road[1], i), _row(road[2], i)
    banked = len(road[3]) > 0
    bank = _row(road[3], i) if banked else np.empty(0)
    terms = np.empty((4, len(curvature)))
    for j in range(len(curvature)):
        kap = abs(curvature[j])
        lean = bank[j] * (1.0 if curvature[j] >= 0.0 else -1.0) if banked else 0.0
        sin, cos = math.sin(lean), math.cos(lean)
        terms[0, j] = kap * cos
        terms[1, j] = vertical[j] + kap * sin
        terms[2, j] = 1.0 / math.sqrt(1.0 + grd[j] * grd[j]) * cos
        terms[3, j] = cst[G] * sin
    return (
        (terms[0], grd, terms[1], terms[2], terms[3]),
        ptabs[which[b]], params[b], cst, closed,
    )  # fmt: skip


@njit(cache=True, parallel=True)
def solve_lanes(target, guess, group, first, nodes, road, ptabs, line, which, params, cst, closed):  # type: ignore[no-untyped-def]
    lanes, n = len(target), road[0].shape[-1]
    t_lo, t_hi = np.empty(len(first)), np.empty(len(first))
    for k in prange(len(first)):
        lane = _lane_input(first[k], road, ptabs, line, which, params, cst, closed)
        t_lo[k], t_hi[k] = bracket_times(guess[first[k]], lane, np.empty(n))
    u, ok = np.empty(lanes), np.empty(lanes, np.bool_)
    v = np.empty((lanes if nodes else 0, n))
    for b in prange(lanes):
        lane = _lane_input(b, road, ptabs, line, which, params, cst, closed)
        out = v[b] if nodes else np.empty(n)
        got, good = _search_u(target[b], guess[b], t_lo[group[b]], t_hi[group[b]], lane, out)
        if good and got > params[b, 10]:
            got, good = _solve_capped(target[b], lane, out)
        u[b], ok[b] = got, good
        if nodes:
            if good:
                lap_nodes(got, True, lane, out)
            else:
                out[:] = np.nan
    return u, ok, v


@njit(cache=True, parallel=True)
def drive_lanes(u, nodes, road, ptabs, line, which, params, cst, closed):  # type: ignore[no-untyped-def]
    n = road[0].shape[-1]
    t, v = np.empty(len(u)), np.empty((len(u) if nodes else 0, n))
    for b in prange(len(u)):
        lane = _lane_input(b, road, ptabs, line, which, params, cst, closed)
        t[b] = lap_nodes(u[b], True, lane, v[b] if nodes else np.empty(n))
    return t, v
