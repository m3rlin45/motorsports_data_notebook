"""The surveyed tables' smooth reference line and smooth profiles.

The survey's centre line is the middle of two measured edges, so it wanders
where an edge does: by a centimetre or two along a straight, by up to 30 cm
where a pit lane's opening was bridged by construction. Differentiated a
metre apart it gives curvature noise of 1e-3 /m (a lap simulated on that is
slower by a quarter of a percent), and its heights are the ground model
sampled at a point. No fixed-width filter suits both a straight and Dunlop
(13 m in radius): one that quietens the straight flattens the corner.

So the line and the profiles are fitted, not filtered, by ℓ1 trend
filtering (Kim, Koh, Boyd and Gorinevsky 2009) solved by reweighted least
squares:

* **The line** (:func:`fit_line`): a lateral correction to the measured
  line whose curvature has a sparse third difference, so that the
  curvature is piecewise quadratic with a continuous slope (a straight, a
  clothoid and an arc are its special cases). A sparse *second* difference
  (piecewise linear, as a road is laid out) leaves a kink in the slope at
  every knot, and a line offset from the reference by metres then has to
  carry that kink in its ``d''``: a smooth line driven 6 m inside the
  reference read back 1e-4 /m rms of curvature noise and a lap 0.1 % slow,
  against 2e-5 /m and 0.01 % with order 3. The ℓ1 weight is divided by
  ``1 + κ̄/κ₀`` (``κ̄`` the line's ``|κ|`` averaged over ± 10 m): the
  curvature is regularised relative to the corner's, which is what a lap's
  speed answers to (``V²`` goes as ``1/κ``), so a straight stays straight
  and a hairpin keeps its apex. Stations where the measured line is a
  construction (an opening's carried edge, a bridged edge) pull with a low
  weight. The stations' heading and curvature are those of a clothoid
  between each two stations whose mean direction is the chord's
  (:func:`station_geometry`), so position, heading and curvature agree.
* **The height** (:func:`fit_profile`, order 3): piecewise parabolic, a
  vertical curve of constant ``z''`` between knots.
* **The cross-slope** (order 2): piecewise linear, as a superelevation runs
  off.

The systems are banded (cyclic for a closed line) and solved with
``scipy.sparse`` in a second or so: this runs where the survey is built,
never in the browser; the table it writes is read with numpy alone
(:mod:`.survey_path`).
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any

import numpy as np

#: :func:`fit_line`: the order of the curvature's difference that is made
#: sparse (3: the curvature is piecewise quadratic, its slope continuous),
#: its ℓ1 weight (per station), the curvature at which that weight is halved
#: (1/m), the floor of a reweighting, the rounds of re-linearisation and of
#: reweighting.
LINE_ORDER = 3
LINE_MU = 3000.0
LINE_K0 = 0.0002
LINE_EPS = 1e-7
LINE_ROUNDS = 4
LINE_IRLS = 60
#: The weight of a station where the measured line is a construction, and
#: how far either side of one it holds (stations).
LINE_WEAK = 0.05
LINE_WEAK_REACH = 10
#: :func:`fit_profile`: the ℓ1 weights and floors of the height (third
#: difference) and of the cross-slope (second difference), the rounds.
Z_MU = 2.0
Z_EPS = 1e-6
CS_MU = 0.2
CS_EPS = 1e-6
PROFILE_IRLS = 60


def _diff(n: int, order: int, *, closed: bool) -> Any:
    """The ``order``-th difference as a sparse matrix: ``n × n``, cyclic and
    centred (even orders) when closed; the ``n − order`` interior rows when
    open."""
    import scipy.sparse as sp

    coef = {1: [-1.0, 1.0], 2: [1.0, -2.0, 1.0], 3: [-1.0, 3.0, -3.0, 1.0]}[order]
    if closed:
        shift = -(order // 2)
        rows = np.repeat(np.arange(n), len(coef))
        cols = (rows + np.tile(np.arange(len(coef)) + shift, n)) % n
        return sp.csr_matrix((np.tile(coef, n), (rows, cols)), shape=(n, n))
    m = n - order
    rows = np.repeat(np.arange(m), len(coef))
    cols = rows + np.tile(np.arange(len(coef)), m)
    return sp.csr_matrix((np.tile(coef, m), (rows, cols)), shape=(m, n))


def _irls(
    w: np.ndarray,
    y: np.ndarray,
    q_mat: Any,
    q0: np.ndarray,
    mu: float,
    rel: np.ndarray,
    eps: float,
    rounds: int,
) -> np.ndarray:
    """``x`` minimising ``Σ wᵢ(xᵢ − yᵢ)² + mu·Σ relⱼ·|q0ⱼ + (Q x)ⱼ|`` by
    reweighted least squares, the floor of each reweighting lowered from
    1e-4 to ``eps`` over the first rounds (a continuation, which keeps the
    first rounds from locking onto the noise)."""
    import scipy.sparse as sp
    from scipy.sparse.linalg import splu

    wd = sp.diags(w)
    x = np.zeros(len(y))
    for it in range(rounds):
        q = q0 + q_mat @ x
        wq = rel / np.maximum(np.abs(q), max(eps, 1e-4 * 0.7**it))
        a = (wd + mu * (q_mat.T @ sp.diags(wq) @ q_mat)).tocsc()
        x = splu(a).solve(w * y - mu * (q_mat.T @ (wq * q0)))
    return np.asarray(x)


def trend_filter(
    y: np.ndarray,
    order: int,
    mu: float,
    *,
    closed: bool,
    eps: float,
    weights: np.ndarray | None = None,
    rounds: int = PROFILE_IRLS,
) -> np.ndarray:
    """ℓ1 trend filtering of samples a unit apart: ``x`` minimising
    ``Σ wᵢ(xᵢ − yᵢ)² + mu·Σ |(Dᵏ x)ⱼ|``, ``k = order`` (1: piecewise
    constant, 2: piecewise linear, 3: piecewise quadratic). ``NaN`` samples
    have no weight."""
    y = np.asarray(y, float)
    w = np.ones(len(y)) if weights is None else np.asarray(weights, float).copy()
    w[~np.isfinite(y)] = 0.0
    w = np.maximum(w, 1e-9)
    yy = np.where(np.isfinite(y), y, 0.0)
    d = _diff(len(y), order, closed=closed)
    return _irls(w, yy, d, np.zeros(d.shape[0]), mu, np.ones(d.shape[0]), eps, rounds)


# ------------------------------------------------------------------ the line


def chord_geometry(
    x: np.ndarray, y: np.ndarray, *, closed: bool
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    """``(kappa, heading, seg)`` of a polyline: the curvature at each point
    from the turn between its two chords over their mean length (positive
    turning left; 0 at an open line's ends), the heading (rad,
    counter-clockwise from east, unwrapped) of the chord between its two
    neighbours (one-sided at an open line's ends) and the chords' lengths
    (to the next point; a closed line's last is back to the first)."""
    x, y = np.asarray(x, float), np.asarray(y, float)
    if closed:
        sx, sy = np.roll(x, -1) - x, np.roll(y, -1) - y
        seg = np.hypot(sx, sy)
        a = np.arctan2(sy, sx)
        turn = (a - np.roll(a, 1) + np.pi) % (2 * np.pi) - np.pi
        k = turn / (0.5 * (seg + np.roll(seg, 1)))
        th = np.arctan2(np.roll(y, -1) - np.roll(y, 1), np.roll(x, -1) - np.roll(x, 1))
        return k, np.unwrap(th), seg
    sx, sy = np.diff(x), np.diff(y)
    seg = np.hypot(sx, sy)
    a = np.arctan2(sy, sx)
    turn = (np.diff(a) + np.pi) % (2 * np.pi) - np.pi
    k = np.r_[0.0, turn / (0.5 * (seg[1:] + seg[:-1])), 0.0]
    th = np.unwrap(np.arctan2(np.gradient(y), np.gradient(x)))
    return k, th, seg


def hermite_resample(
    x: np.ndarray, y: np.ndarray, ds: float, *, closed: bool
) -> tuple[np.ndarray, np.ndarray, float]:
    """A smooth polyline as points evenly spaced by arc length, about
    ``ds`` apart, from its first point (closed: the closing point not
    repeated; open: both ends kept): cubic Hermite between the points with
    the chords' headings as tangents, each chord's arc length taken as
    ``c·(1 + (κc)²/24)``. ``(x, y, length)``."""
    x, y = np.asarray(x, float), np.asarray(y, float)
    k, th, seg = chord_geometry(x, y, closed=closed)
    if not closed:
        k[0], k[-1] = k[1], k[-2]
    k_next = np.roll(k, -1) if closed else np.r_[k[1:], k[-1]]
    kk = (0.5 * (k + k_next))[: len(seg)]
    arc = seg * (1.0 + (kk * seg) ** 2 / 24.0)
    cum = np.r_[0.0, np.cumsum(arc)]
    length = float(cum[-1])
    m = max(2, int(round(length / ds)))
    q = np.arange(m) * (length / m) if closed else np.linspace(0.0, length, m + 1)
    i = np.clip(np.searchsorted(cum, q, side="right") - 1, 0, len(seg) - 1)
    t = (q - cum[i]) / arc[i]
    j = (i + 1) % len(x)
    tx, ty = np.cos(th), np.sin(th)
    h00 = 2 * t**3 - 3 * t**2 + 1
    h10 = t**3 - 2 * t**2 + t
    h01 = -2 * t**3 + 3 * t**2
    h11 = t**3 - t**2
    c = seg[i]
    xo = h00 * x[i] + h10 * c * tx[i] + h01 * x[j] + h11 * c * tx[j]
    yo = h00 * y[i] + h10 * c * ty[i] + h01 * y[j] + h11 * c * ty[j]
    return xo, yo, length


def _along(
    bx: np.ndarray,
    by: np.ndarray,
    px: np.ndarray,
    py: np.ndarray,
    values: list[np.ndarray],
    s_b: np.ndarray,
    *,
    ordered: bool = False,
    closed: bool,
) -> list[np.ndarray]:
    """Per-point values (``None``: the points' signed offsets, left
    positive) read at the base's stations ``s_b`` by the points' feet."""
    from .survey import project_closed

    ps, pd = project_closed(bx, by, px, py, closed=closed, ordered=ordered)
    order = np.argsort(ps)
    ps = ps[order]
    out = []
    for v in values:
        vv = (pd if v is None else np.asarray(v, float))[order]
        if closed:
            length = float(np.hypot(np.diff(np.r_[bx, bx[:1]]), np.diff(np.r_[by, by[:1]])).sum())
            out.append(np.interp(s_b, np.r_[ps - length, ps, ps + length], np.tile(vv, 3)))
        else:
            out.append(np.interp(s_b, ps, vv))
    return out


@dataclass
class SmoothLine:
    """A fitted line at stations evenly spaced by arc length (``s``, the
    step ``h``; closed: the closing station not repeated): position,
    heading (rad, counter-clockwise from east, unwrapped), curvature in the
    lap simulation's sign (``kappa``: positive in a **right** turn) and the
    measured line's offset from it at each station (``residual_m``,
    positive left)."""

    x: np.ndarray
    y: np.ndarray
    s: np.ndarray
    h: float
    heading: np.ndarray
    kappa: np.ndarray
    closed: bool
    residual_m: np.ndarray
    meta: dict[str, Any] = field(default_factory=dict)

    @property
    def length_m(self) -> float:
        return float(self.h * len(self.s)) if self.closed else float(self.s[-1])


def fit_line(
    x: np.ndarray,
    y: np.ndarray,
    *,
    closed: bool = True,
    ds: float = 1.0,
    weights: np.ndarray | None = None,
    mu: float = LINE_MU,
    k0: float = LINE_K0,
    eps: float = LINE_EPS,
    rounds: int = LINE_ROUNDS,
    irls: int = LINE_IRLS,
    order: int = LINE_ORDER,
    ordered: bool = False,
) -> SmoothLine:
    """Fit a smooth line to a measured one (its points about ``ds`` apart,
    closed or open) and return it every ``ds`` from the measured line's
    first point.

    Each round takes a base (first the measured line over ± 3 m; then the
    last fit), its left normals ``n`` and chord curvature ``κ_b``, and the
    measured line's offset ``r`` from it. The fitted line is ``b + e·n``,
    whose curvature to first order in ``e`` is ``κ_b + e'' + κ_b²·e``;
    ``e`` minimises ``Σ wᵢ(eᵢ − rᵢ)² + mu·Σ |Δᵏκ|ⱼ / (1 + κ̄ⱼ/k0)``
    (``k = order``; :func:`_irls`), and the line is put back evenly spaced
    (:func:`hermite_resample`). The rounds leave ``e`` at a millimetre or
    less, so the stored curvature is the line's own
    (:func:`station_geometry`, from its chords).
    ``weights`` are per measured point; an open line's ends stay at the
    measured line's."""
    import scipy.sparse as sp

    from .survey import moving_mean_closed
    from .survey_pit import moving_mean_open

    x0 = np.asarray(x, float)
    y0 = np.asarray(y, float)
    w0 = np.ones(len(x0)) if weights is None else np.asarray(weights, float)
    bx, by, _ = hermite_resample(x0, y0, ds, closed=closed)
    half = max(1, int(round(3.0 / ds)))
    smooth = moving_mean_closed if closed else moving_mean_open
    bx, by = smooth(bx, half), smooth(by, half)
    if not closed:
        bx[0], by[0], bx[-1], by[-1] = x0[0], y0[0], x0[-1], y0[-1]
    bx, by, length = hermite_resample(bx, by, ds, closed=closed)
    last = float("inf")
    for _ in range(rounds):
        n = len(bx)
        kb, th, seg = chord_geometry(bx, by, closed=closed)
        h = float(seg.mean())
        s_b = np.r_[0.0, np.cumsum(seg)[: n - 1]]
        r, w = _along(bx, by, x0, y0, [None, w0], s_b, closed=closed, ordered=ordered)  # type: ignore[list-item]
        kbar = _smooth_abs(kb, closed=closed)
        d2 = _diff(n, 2, closed=closed)
        dq = _diff(n, order, closed=closed)
        if closed:
            k_mat = (d2 / h**2 + sp.diags(kb**2)).tocsr()
            rel = 1.0 / (1.0 + kbar / k0)
        else:
            pad = sp.csr_matrix((1, n))
            k_mat = (sp.vstack([pad, d2, pad]) / h**2 + sp.diags(kb**2)).tocsr()
            rel = 1.0 / (1.0 + kbar[order // 2 : order // 2 + n - order] / k0)
        q_mat = (dq @ k_mat).tocsr()
        q0 = dq @ kb
        if not closed:  # the ends stay where they are
            w = w.copy()
            w[0] = w[-1] = 1e6
            r = r.copy()
            r[0] = r[-1] = 0.0
        e = _irls(w, r, q_mat, q0, mu, rel, eps, irls)
        bx, by = bx - np.sin(th) * e, by + np.cos(th) * e
        bx, by, length = hermite_resample(bx, by, ds, closed=closed)
        last = float(np.abs(e).max())
    n = len(bx)
    h = length / n if closed else length / (n - 1)
    th, kap = station_geometry(bx, by, h, closed=closed)
    s = np.arange(n) * h
    (resid,) = _along(bx, by, x0, y0, [None], s, closed=closed, ordered=ordered)  # type: ignore[list-item]
    return SmoothLine(
        x=bx,
        y=by,
        s=s,
        h=h,
        heading=th,
        kappa=kap,
        closed=closed,
        residual_m=resid,
        meta={"mu": mu, "k0": k0, "eps": eps, "order": order, "last_correction_m": last},
    )


def station_geometry(
    x: np.ndarray, y: np.ndarray, h: float, *, closed: bool
) -> tuple[np.ndarray, np.ndarray]:
    """``(heading, kappa)`` at the stations of a smooth line spaced ``h``
    apart by arc length, consistent with its chords: between two stations
    the line is a clothoid (curvature linear in ``s``) whose mean direction
    is the chord's. The chords' turns ``τᵢ`` then fix the curvatures by
    ``(κᵢ₋₁ + 4κᵢ + κᵢ₊₁)/6 = τᵢ/h`` (cyclic when closed; an open line's
    end curvatures equal their neighbours') and each heading is its chord's
    direction less ``h(2κᵢ + κᵢ₊₁)/6``. ``kappa`` is in the lap simulation's
    sign (positive turning right), ``heading`` mathematical and unwrapped.
    :meth:`.survey_path.SurveyTrack.reference` rebuilds the line between
    stations from these and lands on the next station to a micrometre."""
    import scipy.sparse as sp
    from scipy.sparse.linalg import spsolve

    x, y = np.asarray(x, float), np.asarray(y, float)
    n = len(x)
    if closed:
        a = np.unwrap(np.arctan2(np.roll(y, -1) - y, np.roll(x, -1) - x))
        turn = (a - np.roll(a, 1) + np.pi) % (2 * np.pi) - np.pi
        m = sp.diags(
            [np.full(n, 4.0), np.ones(n - 1), np.ones(n - 1), [1.0], [1.0]],
            [0, 1, -1, n - 1, -(n - 1)],
            format="csc",
        )
        km = spsolve(m / 6.0, turn / h)
        heading = a - h * (2 * km + np.roll(km, -1)) / 6.0
        return np.unwrap(heading), -np.asarray(km)
    a = np.unwrap(np.arctan2(np.diff(y), np.diff(x)))
    turn = np.diff(a)
    # interior rows i = 1..n-2; the ends are tied to their neighbours
    main = np.full(n, 4.0)
    upper = np.ones(n - 1)
    lower = np.ones(n - 1)
    main[0], upper[0] = 1.0, -1.0
    main[-1], lower[-1] = 1.0, -1.0
    m = sp.diags([main / 6.0, upper / 6.0, lower / 6.0], [0, 1, -1], format="csc")
    rhs = np.r_[0.0, turn / h, 0.0]
    km = np.asarray(spsolve(m, rhs))
    heading = np.empty(n)
    heading[:-1] = a - h * (2 * km[:-1] + km[1:]) / 6.0
    heading[-1] = heading[-2] + h * (km[-2] + km[-1]) / 2.0
    return heading, -km


def _smooth_abs(k: np.ndarray, *, closed: bool, half: int = 10) -> np.ndarray:
    """``|κ|`` averaged over ± ``half`` stations (the corner's curvature
    the regularisation is relative to), after a mean over ± 4."""
    from .survey import moving_mean_closed
    from .survey_pit import moving_mean_open

    mean = moving_mean_closed if closed else moving_mean_open
    return np.asarray(mean(np.abs(mean(k, 4)), half))


def grown(mask: np.ndarray, reach: int, *, closed: bool) -> np.ndarray:
    """``mask`` grown by ``reach`` stations either way (round the lap when
    closed)."""
    m = np.asarray(mask, bool)
    if reach <= 0:
        return m.copy()
    if closed:
        ext = np.r_[m[-reach:], m, m[:reach]].astype(float)
        return np.asarray(np.convolve(ext, np.ones(2 * reach + 1), "valid") > 0)
    return np.asarray(np.convolve(m.astype(float), np.ones(2 * reach + 1), "same") > 0)


# ------------------------------------------------------------------ profiles


@dataclass
class Profiles:
    """Smooth profiles along a line at its stations (step ``h``): the
    height (m), the grade ``dz/ds``, the vertical curvature ``d²z/ds²``
    (1/m; positive in a sag), the cross-slope (rise per metre to the left),
    the bank ``atan`` of it (rad, positive where the left side is higher)
    and the twist ``d(bank)/ds`` (rad/m)."""

    z: np.ndarray
    grade: np.ndarray
    kappa_v: np.ndarray
    cross_slope: np.ndarray
    bank: np.ndarray
    twist: np.ndarray


def _d1(v: np.ndarray, h: float, *, closed: bool) -> np.ndarray:
    if closed:
        return np.asarray((np.roll(v, -1) - np.roll(v, 1)) / (2 * h))
    return np.asarray(np.gradient(v, h))


def fit_profile(
    z: np.ndarray,
    cross: np.ndarray,
    h: float,
    *,
    closed: bool,
    weights: np.ndarray | None = None,
    z_mu: float = Z_MU,
    cs_mu: float = CS_MU,
) -> Profiles:
    """The height (piecewise parabolic) and the cross-slope (piecewise
    linear) fitted to a line's measured ones (:func:`trend_filter`), with
    their derivatives. ``NaN`` samples have no weight."""
    zf = trend_filter(z, 3, z_mu, closed=closed, eps=Z_EPS, weights=weights)
    cf = trend_filter(cross, 2, cs_mu, closed=closed, eps=CS_EPS, weights=weights)
    grade = _d1(zf, h, closed=closed)
    if closed:
        kv = (np.roll(zf, -1) - 2 * zf + np.roll(zf, 1)) / h**2
    else:
        kv = np.gradient(grade, h)
    bank = np.arctan(cf)
    return Profiles(
        z=zf,
        grade=grade,
        kappa_v=np.asarray(kv),
        cross_slope=cf,
        bank=bank,
        twist=_d1(bank, h, closed=closed),
    )
