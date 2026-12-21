"""Fit the surveyed reference line with piecewise-quadratic curvature, piecewise-parabolic elevation
and piecewise-linear bank. Downweight edge measurements at openings.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Any

import numpy as np

LINE_ORDER = 3
LINE_MU = 3000.0
LINE_K0 = 0.0002
LINE_EPS = 1e-7
LINE_ROUNDS = 4
LINE_IRLS = 60
LINE_WEAK = 0.05
LINE_WEAK_REACH = 10
Z_MU = 2.0
Z_EPS = 1e-6
CS_MU = 0.2
CS_EPS = 1e-6
PROFILE_IRLS = 60


def _diff(n: int, order: int, *, closed: bool) -> Any:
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


def chord_geometry(
    x: np.ndarray, y: np.ndarray, *, closed: bool
) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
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
    """Fit a smooth line to a measured one (its points about ``ds`` apart, closed or open) and return
    it every ``ds`` from the measured line's first point.
    """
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
    """``(heading, kappa)`` at the stations of a smooth line spaced ``h`` apart by arc length,
    consistent with its chords: between two stations the line is a clothoid (curvature linear in
    ``s``) whose mean direction is the chord's.
    """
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


@dataclass
class Profiles:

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
