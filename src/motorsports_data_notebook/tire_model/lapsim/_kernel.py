"""The solver compiled, where numba is installed: one lane per lap.

The statements of :mod:`._tensor` (numpy, the laps as an axis) written
for one lap at a time so that numba can compile them: the same
trapezoidal steps in ``V²``, the same fixed-point rounds and the same
bisection where they do not settle, the same search for u, in the same
order of arithmetic. A batch is the lanes side by side on the machine's
cores (:func:`solve_lanes_parallel`, :func:`drive_lanes_parallel`). Tests
hold the two forms to the same numbers; without numba this module's
functions are plain Python and the solver uses :mod:`._tensor` instead.
"""

from __future__ import annotations

import math

import numpy as np

try:  # pragma: no cover - which branch runs depends on the environment
    from numba import njit, prange  # type: ignore[import-not-found,unused-ignore]

    HAVE_NUMBA = True
except Exception:  # noqa: BLE001 - any failure to import means: not compiled
    HAVE_NUMBA = False
    prange = range  # type: ignore[assignment,misc,unused-ignore]

    def njit(*args, **kwargs):  # type: ignore[no-untyped-def,no-redef]
        """A stand-in that leaves the function as it is."""
        if len(args) == 1 and callable(args[0]) and not kwargs:
            return args[0]
        return lambda fn: fn


@njit(cache=True)
def _drive(v, i, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g):  # type: ignore[no-untyped-def]
    lat = v * v * kap[i] - gsb[i]  # what the tyres hold: cornering less the bank's share
    a_y = mu * (g * cos[i] + v * v * kv[i])
    room = a_y * a_y - lat * lat
    x = v * inv_dv
    k = int(x)
    p = ptab[k] + (x - k) * (ptab[k + 1] - ptab[k])
    engine = p / v - kc * lat * lat / g
    # the driven axle's share of what is left of the grip: the table's last entry
    grip = ptab[ptab.shape[0] - 1] * math.sqrt(room) if room > 0.0 else 0.0
    tyre = engine if engine < grip else grip
    return tyre - c * v * v - g * grd[i]


@njit(cache=True)
def _brake(v, i, kap, cos, kv, grd, gsb, mu, mub, c, g, be):  # type: ignore[no-untyped-def]
    load = g * cos[i] + v * v * kv[i]
    a_y = mu * load
    # of the grip, by cornering
    used = abs(v * v * kap[i] - gsb[i]) / a_y if a_y > 0.0 else 1.0
    left = 1.0 - used
    if left < 0.0:
        left = 0.0
    elif be > 0.0:
        # between the diamond (what the lateral leaves, taken linearly) and
        # the ellipse, ``be`` of the way
        left = (1.0 - be) * left + be * math.sqrt(1.0 - used * used)
    return -mub * load * left - c * v * v - g * grd[i]


@njit(cache=True)
def _in_table(lim, ptab, inv_dv, v_start):  # type: ignore[no-untyped-def]
    """Whether every speed the passes can reach from ``lim`` and ``v_start``
    reads the power table within its bounds: each limit and a given start
    at least zero, and each limit with the 5 m/s over it that a step's
    bisection brackets short of the table's last speed (its last entry is
    not power). NaN fails every comparison, so a NaN fails."""
    reach = (ptab.shape[0] - 2) / inv_dv - 5.0
    for i in range(len(lim)):
        if not (0.0 <= lim[i] <= reach):
            return False
    return math.isnan(v_start) or v_start >= 0.0


@njit(cache=True)
def _step_on(  # type: ignore[no-untyped-def]
    v_i, i, j, kap, cos, kv, grd, gsb, lim, ptab, inv_dv, mu, c, kc, g, ds, floor, rounds, tol
):
    floor2 = floor * floor
    e_i = v_i * v_i
    f_i = _drive(v_i, i, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g)
    v_j = v_i
    moved = 0.0
    for _ in range(rounds):
        e_j = e_i + ds * (f_i + _drive(v_j, j, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g))
        new = math.sqrt(e_j if e_j > floor2 else floor2)
        moved = abs(new - v_j)
        v_j = new
    if moved < tol:
        return v_j
    lo = floor
    hi = (v_i if v_i > lim[j] else lim[j]) + 5.0
    while hi - lo > tol:
        mid = 0.5 * (lo + hi)
        f_mid = _drive(mid, j, kap, cos, kv, grd, gsb, ptab, inv_dv, mu, c, kc, g)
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
    """Whether :func:`_step_back` from node j at ``v_j`` comes out at
    ``v_i`` or above at node i, told without taking the step (on a road
    and a car :func:`_sane_road` passed).

    Each round of the step is ``sqrt(max(v_j² − ds·(b_j + b_i), floor²))``
    with b_j :func:`_brake` at j and b_i at i at a speed up to ``lim[i]``.
    Where the load on the tyres is not negative a brake is its tyres' part
    and the drag, neither of which is positive, less the grade's part: at
    most ``0 − g·grd``, as rounded. Every operation of a round is rounded
    monotonically and the bound below is made of the same ones, so every
    round, the last among them, is at least the bound. The loads are made
    as :func:`_brake` makes them: at j at ``v_j``, at i at ``lim[i]`` where
    the load falls with speed (``kv < 0``) and at no speed otherwise."""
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
    kap,
    grd,
    kv,
    cos,
    gsb,
    lim,
    ptab,
    inv_dv,
    mu,
    mub,
    c,
    kc,
    be,
    g,
    ds,
    closed,
    v_start,
    v_end,
    floor,
    rounds,
    tol,
    close_tol,
    close_rounds,
):
    """Node speeds from the arrays of a profile already turned to start at
    its slowest apex. ``v_start`` and ``v_end`` are NaN where none is
    given.

    The track's arrays are as :func:`.solver._road` makes them. On a flat
    road ``kap`` is ``|κ|``, ``kv`` the vertical curvature, ``cos`` the
    grade's cosine and ``gsb`` zero. On a road leaning into the turn by
    the angle b they are ``|κ|·cos b``, ``κ_v + |κ|·sin b``,
    ``cos θ·cos b`` and ``g·sin b``: the tyres then hold
    ``V²·kap − gsb`` sideways under the load ``g·cos + V²·kv``, and the
    statements are the flat road's with those two read so.

    A limit that is not a speed the power table covers (NaN, infinite,
    negative, or within 5 m/s of the table's end, where a step's bracket
    would read past it), or a negative ``v_start``, gives NaN at every
    node: the lap fails as a NaN lap time does, and no speed indexes the
    table outside its bounds."""
    n = len(lim)
    if not _in_table(lim, ptab, inv_dv, v_start):
        return np.full(n, np.nan)
    v = lim.copy()
    if closed:
        for _ in range(close_rounds):
            for i in range(n - 1):
                step = _step_on(
                    v[i],
                    i,
                    i + 1,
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
                )
                v[i + 1] = step if step < lim[i + 1] else lim[i + 1]
            step = _step_on(
                v[n - 1],
                n - 1,
                0,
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
            )
            closing = step if step < lim[0] else lim[0]
            gap = v[0] - closing
            v[0] = closing
            if abs(gap) < close_tol:
                break
        # The pass back, twice over. A node's step back is a function of the
        # node after it (and of the road) alone, so a node the second pass
        # leaves as the first made it steps back as the first pass did, which
        # lowers nothing: the second pass ends at the first node it does not
        # lower, and is the first again (nothing) where the first left v[0].
        v0 = v[0]
        back = _step_back(
            v[0], n - 1, 0, kap, cos, kv, grd, gsb, lim, mu, mub, c, g, be, ds, floor, rounds
        )
        if back < v[n - 1]:
            v[n - 1] = back
        sane = _sane_road(kap, grd, kv, cos, gsb, lim, mu, mub, c, be, g, ds, floor, rounds)
        for i in range(n - 2, -1, -1):
            if sane and _cannot_lower(v[i + 1], v[i], i, i + 1, kv, cos, grd, lim, g, ds, floor):
                continue
            back = _step_back(
                v[i + 1],
                i,
                i + 1,
                kap,
                cos,
                kv,
                grd,
                gsb,
                lim,
                mu,
                mub,
                c,
                g,
                be,
                ds,
                floor,
                rounds,
            )
            if back < v[i]:
                v[i] = back
        if v[0] != v0:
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
    else:
        if not math.isnan(v_start):
            v[0] = v_start if v_start < lim[0] else lim[0]
        for i in range(n - 1):
            step = _step_on(
                v[i],
                i,
                i + 1,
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
            )
            v[i + 1] = step if step < lim[i + 1] else lim[i + 1]
        if not math.isnan(v_end) and v_end < v[n - 1]:
            v[n - 1] = v_end
        for i in range(n - 2, -1, -1):
            back = _step_back(
                v[i + 1],
                i,
                i + 1,
                kap,
                cos,
                kv,
                grd,
                gsb,
                lim,
                mu,
                mub,
                c,
                g,
                be,
                ds,
                floor,
                rounds,
            )
            if back < v[i]:
                v[i] = back
    return v


@njit(cache=True)
def open_peaks(v, ds, tau, closed, out):  # type: ignore[no-untyped-def]
    """``v`` with every speed peak cut flat where it is ``tau`` seconds
    long, into ``out``.

    Between full drive and full braking the car coasts for a while: the
    driver's foot goes from one pedal to the other and the brake builds.
    A lap that does this has a flat top ``tau`` long on each of its speed
    peaks: it leaves the drive curve early and joins the same braking
    curve. That is the opening of the speed trace by a window of ``tau``
    in time: the lowest speed in the ``tau`` after each node, then the
    highest of those in the ``tau`` before it. Minima are left as they
    are, and a peak already flatter than ``tau`` is too. A window's end
    falls between two nodes and is read linearly there, so the result
    moves smoothly with the lap. An open profile's ends are not peaks:
    a window reaching past either holds only what is inside.
    """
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


# ------------------------------------------------- the track's own geometry


@njit(cache=True)
def nearest_vertex(xr, yr, x, y, centre, half, last):  # type: ignore[no-untyped-def]
    """For each point ``(x, y)`` the vertex of the line ``(xr, yr)`` nearest
    to it among those within ``half`` of ``centre`` (clipped to
    ``0..last``); the first of equals, as ``argmin`` has it."""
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
def drop_onto(xr, yr, seg, sr, x, y, near, last):  # type: ignore[no-untyped-def]
    """The drop of :func:`.track.project_onto` once its nearest vertex
    ``near`` of each point is found: the point dropped onto the two
    segments meeting there (the segment from ``near − 1`` first, both
    clipped to ``0..last − 1``), the nearer kept (the first where they are
    as near). Its statements, one point at a time, in their order of
    arithmetic; the segments are finite. ``(along, offset)``."""
    m = len(x)
    best_s = np.full(m, np.nan)
    best_off = np.full(m, np.nan)
    for i in range(m):
        best_d = np.inf
        for step in range(2):
            first = near[i] - 1 + step
            if first < 0:
                first = 0
            elif first > last - 1:
                first = last - 1
            ax = xr[first]
            ay = yr[first]
            tx = xr[first + 1] - ax
            ty = yr[first + 1] - ay
            length = seg[first]
            if length < 1e-9:
                length = 1e-9
            tx = tx / length
            ty = ty / length
            along = (x[i] - ax) * tx + (y[i] - ay) * ty
            if along < 0.0:
                along = 0.0
            if along > length:
                along = length
            px = ax + along * tx
            py = ay + along * ty
            dist = math.hypot(x[i] - px, y[i] - py)
            off = (x[i] - px) * ty - (y[i] - py) * tx
            if dist < best_d:
                best_d = dist
                best_s[i] = sr[first] + along
                best_off[i] = off
    return best_s, best_off


@njit(cache=True)
def grid_nearest(xn, yn, x0, y0, cell, nx, ny, start, items, x, y, rings, near_tie):  # type: ignore[no-untyped-def]
    """The node of ``(xn, yn)`` nearest each point (squared distance
    ``dx·dx + dy·dy``), from the nodes binned on a grid of ``cell``-sided
    squares from ``(x0, y0)`` (``items[start[c]:start[c + 1]]`` are cell
    ``c``'s, ``c = row·nx + column``): rings of cells around the point's
    own until every node not looked at is further than the nearest by more
    than ``near_tie`` relatively, every node where that takes more than
    ``rings`` rings. ``(node, unsure)``: unsure where another node is
    within ``near_tie`` of the nearest, relatively."""
    m = len(x)
    out = np.empty(m, np.int64)
    unsure = np.zeros(m, np.bool_)
    for i in range(m):
        px = x[i]
        py = y[i]
        cx = int(math.floor((px - x0) / cell))
        cy = int(math.floor((py - y0) / cell))
        best = -1
        best_d = np.inf
        second = np.inf
        found = False
        if -rings <= cx < nx + rings and -rings <= cy < ny + rings:
            for r in range(rings + 1):
                for gy in range(cy - r, cy + r + 1):
                    if gy < 0 or gy >= ny:
                        continue
                    edge = gy == cy - r or gy == cy + r
                    gx = cx - r
                    while gx <= cx + r:
                        if 0 <= gx < nx:
                            c = gy * nx + gx
                            for k in range(start[c], start[c + 1]):
                                j = items[k]
                                dx = px - xn[j]
                                dy = py - yn[j]
                                d = dx * dx + dy * dy
                                if d < best_d:
                                    second = best_d
                                    best_d = d
                                    best = j
                                elif d < second:
                                    second = d
                        if edge or r == 0:
                            gx += 1
                        else:
                            gx += 2 * r
                # a node not looked at yet is in a ring past r: r cells away at least
                bound = r * cell - 1e-6
                if best >= 0 and bound > 0.0 and best_d * (1.0 + near_tie) < bound * bound:
                    found = True
                    break
        if not found:
            best = -1
            best_d = np.inf
            second = np.inf
            for j in range(len(xn)):
                dx = px - xn[j]
                dy = py - yn[j]
                d = dx * dx + dy * dy
                if d < best_d:
                    second = best_d
                    best_d = d
                    best = j
                elif d < second:
                    second = d
        out[i] = best
        unsure[i] = not (second > best_d * (1.0 + near_tie))
    return out, unsure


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


# --------------------------------------------------------- a batch of laps
#
# A lane is one lap: its own car (grip, drag, power table), its own pace
# knob or its own lap time to be met. The lanes share the track and nothing
# else, so they run side by side on the machine's cores.

#: Where the constants sit in the ``cst`` array the batch functions take.
INV_DV, G, DS, V_MAX, FLOOR, STEP_TOL, CLOSE_TOL, ROUNDS, CLOSE_ROUNDS, U_MIN, U_MAX, U_TOL = range(
    12
)
#: Brent's method as scipy runs it: its default ``rtol`` and ``maxiter``.
BRENT_RTOL = 4.0 * 2.220446049250313e-16
BRENT_MAXITER = 100
OK, NO_ROOT = 0, 1


@njit(cache=True)
def lap_nodes(kap, grd, kv, cos, gsb, ptab, mu, mub, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """Node speeds of one closed lap into ``out`` (in the profile's own
    order) and its lap time: the cornering limit, the turn to the slowest
    apex and :func:`passes`, as :func:`.solver._passes` does them."""
    n = len(kap)
    g = cst[G]
    v_max = cst[V_MAX]
    floor2 = cst[FLOOR] * cst[FLOOR]
    lim = np.empty(n)
    start = 0
    for i in range(n):
        den = kap[i] - mu * kv[i]
        v2 = (mu * g * cos[i] + gsb[i]) / den if den > 1e-9 else v_max * v_max
        if v2 < floor2:  # a road leaning out by more than the grip holds
            v2 = floor2
        top = math.sqrt(v2)
        if top > v_max:
            top = v_max
        lim[i] = top
        if top < lim[start]:
            start = i
    kap_r = np.empty(n)
    grd_r = np.empty(n)
    kv_r = np.empty(n)
    cos_r = np.empty(n)
    gsb_r = np.empty(n)
    lim_r = np.empty(n)
    for i in range(n):
        k = i + start
        if k >= n:
            k -= n
        kap_r[i] = kap[k]
        grd_r[i] = grd[k]
        kv_r[i] = kv[k]
        cos_r[i] = cos[k]
        gsb_r[i] = gsb[k]
        lim_r[i] = lim[k]
    v = passes(
        kap_r, grd_r, kv_r, cos_r, gsb_r, lim_r, ptab, cst[INV_DV], mu, mub, c, kc, be, g, cst[DS],
        True, np.nan, np.nan, cst[FLOOR], int(cst[ROUNDS]), cst[STEP_TOL], cst[CLOSE_TOL],
        int(cst[CLOSE_ROUNDS]),
    )  # fmt: skip
    if ons > 0.0:
        flat = np.empty(n)
        open_peaks(v, cst[DS], ons, True, flat)
        v = flat
    for i in range(n):
        k = i + start
        if k >= n:
            k -= n
        out[k] = v[i]
    t = 0.0
    for i in range(n):
        j = i + 1 if i + 1 < n else 0
        t += cst[DS] / (0.5 * (out[i] + out[j]))
    return t


@njit(cache=True)
def _miss(u, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    return (
        lap_nodes(
            kap, grd, kv, cos, gsb, ptab, mu_y * u * w, mu_b * u * w, c, kc, be, ons, cst, out
        )
        - target
    )


@njit(cache=True)
def _bisect_u(target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """:func:`.solver.solve_u`: bisection over the whole range of u."""
    lo = cst[U_MIN]
    hi = cst[U_MAX]
    f_lo = _miss(lo, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out)
    f_hi = _miss(hi, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out)
    if not (f_hi <= 0.0 <= f_lo):
        return np.nan, NO_ROOT
    while hi - lo > cst[U_TOL]:
        mid = 0.5 * (lo + hi)
        if (
            _miss(
                mid, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
            )
            > 0.0
        ):
            lo = mid
        else:
            hi = mid
    return 0.5 * (lo + hi), OK


@njit(cache=True)
def _bracket(guess, cst):  # type: ignore[no-untyped-def]
    """The two ends of the first bracket :func:`_solve_u` opens around a
    finite ``guess``."""
    lo = guess * 0.94
    if lo < cst[U_MIN]:
        lo = cst[U_MIN]
    hi = guess * 1.06
    if hi > cst[U_MAX]:
        hi = cst[U_MAX]
    return lo, hi


@njit(cache=True)
def bracket_times(guess, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """The lap times at the two ends of the first bracket around ``guess``
    (:func:`_bracket`), driven as :func:`_solve_u` drives them; NaN for a
    guess that is not finite, which opens no bracket. They are the car's
    and the guess's, not the lap time's: lanes of one car and one guess
    share them (:func:`solve_lanes`)."""
    if not math.isfinite(guess):
        return np.nan, np.nan
    lo, hi = _bracket(guess, cst)
    t_lo = lap_nodes(
        kap, grd, kv, cos, gsb, ptab, mu_y * lo * w, mu_b * lo * w, c, kc, be, ons, cst, out
    )
    t_hi = lap_nodes(
        kap, grd, kv, cos, gsb, ptab, mu_y * hi * w, mu_b * hi * w, c, kc, be, ons, cst, out
    )
    return t_lo, t_hi


@njit(cache=True)
def _solve_u(target, guess, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """:func:`.solver.solve_u_near`: a bracket opened around the guess and
    widened until it holds the lap time, then Brent's method (scipy's
    ``brentq``, statement for statement)."""
    if not (math.isfinite(target) and math.isfinite(guess)):
        return _bisect_u(
            target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
        )
    t_lo, t_hi = bracket_times(
        guess, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
    )
    return _search_u(
        target, guess, t_lo, t_hi, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons,
        cst, out,
    )  # fmt: skip


@njit(cache=True)
def _search_u(target, guess, t_lo, t_hi, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """:func:`_solve_u` from the lap times at its first bracket's two ends
    (:func:`bracket_times`)."""
    if not (math.isfinite(target) and math.isfinite(guess)):
        return _bisect_u(
            target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
        )
    u_min = cst[U_MIN]
    u_max = cst[U_MAX]
    lo, hi = _bracket(guess, cst)
    f_lo = t_lo - target  # what _miss makes of each end
    f_hi = t_hi - target
    for _ in range(8):
        if f_lo >= 0.0 >= f_hi:
            break
        if f_lo < 0.0:  # the lap is slower than the bracket's slow end
            if lo <= u_min:
                return np.nan, NO_ROOT
            hi = lo
            f_hi = f_lo
            lo = lo * 0.85
            if lo < u_min:
                lo = u_min
            f_lo = _miss(
                lo, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
            )
        else:
            if hi >= u_max:
                return np.nan, NO_ROOT
            lo = hi
            f_lo = f_hi
            hi = hi * 1.15
            if hi > u_max:
                hi = u_max
            f_hi = _miss(
                hi, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
            )
    if not (f_lo >= 0.0 >= f_hi):
        return _bisect_u(
            target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
        )
    if f_lo == 0.0:
        return lo, OK
    if f_hi == 0.0:
        return hi, OK
    xtol = cst[U_TOL]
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
        fcur = _miss(
            xcur, target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
        )
    return xcur, OK


@njit(cache=True)
def solve_lane(target, guess, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out):  # type: ignore[no-untyped-def]
    """The u at which one lane laps in ``target`` and its status; the
    lap's node speeds at that u are left in ``out`` (NaN without a root)."""
    t_lo, t_hi = bracket_times(
        guess, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
    )
    return _lane(
        target, guess, t_lo, t_hi, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons,
        cst, out, True,
    )  # fmt: skip


@njit(cache=True)
def _lane(target, guess, t_lo, t_hi, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out, nodes):  # type: ignore[no-untyped-def]
    """:func:`solve_lane` from its first bracket's lap times; with
    ``nodes`` False the lap is not driven again at the u found and
    ``out`` holds whatever the search left in it."""
    if math.isfinite(target) and math.isfinite(guess):
        u, status = _search_u(
            target, guess, t_lo, t_hi, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be,
            ons, cst, out,
        )  # fmt: skip
    else:
        u, status = _bisect_u(
            target, kap, grd, kv, cos, gsb, ptab, mu_y, mu_b, w, c, kc, be, ons, cst, out
        )
    if nodes:
        if status == OK:
            lap_nodes(
                kap, grd, kv, cos, gsb, ptab, mu_y * u * w, mu_b * u * w, c, kc, be, ons, cst, out
            )
        else:
            out[:] = np.nan
    return u, status


@njit(cache=True)
def solve_lanes(target, guess, group, first, nodes, kap, grd, kv, cos, gsb, ptabs, which, mu_y, mu_b, w, c, kc, be, ons, cst):  # type: ignore[no-untyped-def]
    """:func:`solve_lane` for every lane, one after the other, the first
    bracket's two laps driven once for each group of lanes of one car and
    one guess (``group``: each lane's; ``first``: a lane of each group;
    :func:`bracket_times`). Without ``nodes`` no lap is driven at the u
    found and ``v`` has no rows."""
    lanes = len(target)
    n = len(kap)
    t_lo = np.empty(len(first))
    t_hi = np.empty(len(first))
    out = np.empty(n)
    for k in range(len(first)):
        b = first[k]
        t_lo[k], t_hi[k] = bracket_times(
            guess[b], kap, grd, kv, cos, gsb, ptabs[which[b]], mu_y[b], mu_b[b], w[b], c[b],
            kc[b], be[b], ons[b], cst, out,
        )  # fmt: skip
    u = np.empty(lanes)
    status = np.empty(lanes, np.int64)
    v = np.empty((lanes if nodes else 0, n))
    for b in range(lanes):
        got = _lane(
            target[b], guess[b], t_lo[group[b]], t_hi[group[b]], kap, grd, kv, cos, gsb,
            ptabs[which[b]], mu_y[b], mu_b[b], w[b], c[b], kc[b], be[b], ons[b], cst,
            v[b] if nodes else out, nodes,
        )  # fmt: skip
        u[b] = got[0]
        status[b] = got[1]
    return u, status, v


@njit(cache=True, parallel=True)
def solve_lanes_parallel(target, guess, group, first, nodes, kap, grd, kv, cos, gsb, ptabs, which, mu_y, mu_b, w, c, kc, be, ons, cst):  # type: ignore[no-untyped-def]
    """:func:`solve_lanes` with the groups' brackets, then the lanes,
    spread over the cores."""
    lanes = len(target)
    n = len(kap)
    t_lo = np.empty(len(first))
    t_hi = np.empty(len(first))
    for k in prange(len(first)):
        b = first[k]
        got = bracket_times(
            guess[b], kap, grd, kv, cos, gsb, ptabs[which[b]], mu_y[b], mu_b[b], w[b], c[b],
            kc[b], be[b], ons[b], cst, np.empty(n),
        )  # fmt: skip
        t_lo[k] = got[0]
        t_hi[k] = got[1]
    u = np.empty(lanes)
    status = np.empty(lanes, np.int64)
    v = np.empty((lanes if nodes else 0, n))
    for b in prange(lanes):
        got = _lane(
            target[b], guess[b], t_lo[group[b]], t_hi[group[b]], kap, grd, kv, cos, gsb,
            ptabs[which[b]], mu_y[b], mu_b[b], w[b], c[b], kc[b], be[b], ons[b], cst,
            v[b] if nodes else np.empty(n), nodes,
        )  # fmt: skip
        u[b] = got[0]
        status[b] = got[1]
    return u, status, v


@njit(cache=True)
def drive_lanes(u, kap, grd, kv, cos, gsb, ptabs, which, mu_y, mu_b, w, c, kc, be, ons, cst):  # type: ignore[no-untyped-def]
    """Node speeds and lap time of every lane at its own ``u``."""
    lanes = len(u)
    t = np.empty(lanes)
    v = np.empty((lanes, len(kap)))
    for b in range(lanes):
        t[b] = lap_nodes(
            kap, grd, kv, cos, gsb, ptabs[which[b]], mu_y[b] * u[b] * w[b], mu_b[b] * u[b] * w[b],
            c[b], kc[b], be[b], ons[b], cst, v[b],
        )  # fmt: skip
    return t, v


@njit(cache=True, parallel=True)
def drive_lanes_parallel(u, kap, grd, kv, cos, gsb, ptabs, which, mu_y, mu_b, w, c, kc, be, ons, cst):  # type: ignore[no-untyped-def]
    """:func:`drive_lanes` with the lanes spread over the cores."""
    lanes = len(u)
    t = np.empty(lanes)
    v = np.empty((lanes, len(kap)))
    for b in prange(lanes):
        t[b] = lap_nodes(
            kap, grd, kv, cos, gsb, ptabs[which[b]], mu_y[b] * u[b] * w[b], mu_b[b] * u[b] * w[b],
            c[b], kc[b], be[b], ons[b], cst, v[b],
        )  # fmt: skip
    return t, v


__all__ = [
    "HAVE_NUMBA",
    "bracket_times",
    "drive_lanes",
    "drive_lanes_parallel",
    "lap_nodes",
    "nearest_vertex",
    "open_peaks",
    "passes",
    "solve_lane",
    "sorted_bounds",
    "solve_lanes",
    "solve_lanes_parallel",
]
