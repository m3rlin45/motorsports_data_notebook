"""Y1 (round 4): shared code. Repeat passes of the same piece of track: mapping, input distances, per-pair sums, the figure on
a subset of fixes. Imports the frozen harness; edits nothing under data/. Set Y1_DEBUG=1 for the 200-turn debugging subset
(rotation 1's fit frame only), which writes under debug/."""
import math
import os
import sys
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
sys.path.insert(0, str(ROOT / "data"))
import harness as h  # noqa: E402
import merit  # noqa: E402

DEBUG = os.environ.get("Y1_DEBUG") == "1"
OUT = HERE / "debug" if DEBUG else HERE
OUT.mkdir(exist_ok=True)

RUNGS = (0.20, 0.15, 0.10, 0.07, 0.05)
SPEED_SHARE = 0.5          # speed (and rpm) tolerance = SPEED_SHARE * rung, as a share of the mean over the overlap
BRAKE_FULL = 50.0          # bar; brake tolerance = rung * BRAKE_FULL
LATERAL = 3.0              # m, largest distance from the partner's path
MARGIN = 6.0               # m, kept clear at both ends of the partner's window (room for the alignment shift)
SHIFTS = np.arange(-6.0, 6.01, 0.5)
LEAD_N = 25                # fixes of lead-in (1.00 s at 25 Hz): matched, not scored
MIN_SCORED_N = 13          # fixes (0.5 s)
KEEP = 0.20                # pairs are stored when the steering mismatch is within the loosest rung
ROT = {f: k for k, fs in h.GROUPS.items() for f in fs}
BOOT, BOOT_SEED = 2000, 814
MIN_PAIRS, MIN_DATES = (20, 2) if DEBUG else (200, 15)


def frame():
    """Development windows; with Y1_DEBUG=1 at most 200 turns of rotation 1's fit frame (sodegaura, setup B, three dates)."""
    dev = h.dev()
    if DEBUG:
        fit_df, _ = h.rotation(dev, 1)
        sub = fit_df[(fit_df.circuit == "sodegaura") & (fit_df.period == "Inferno 86 B")]
        sub = sub.assign(t0=[x.t[0] for x in sub.turn]).sort_values(["date", "sid", "t0"])
        parts = [g.head(n) for n, (_, g) in zip((66, 67, 67), sub.groupby("date", sort=True))]
        dev = pd.concat(parts).drop(columns="t0").reset_index(drop=True)
        assert len(dev) <= 200
    return dev


class Pass:
    __slots__ = ("i", "wid", "date", "sid", "circuit", "period", "kind", "rot", "n", "steer", "speed", "yaw", "thr", "brk", "gear",
                 "rpm", "x", "y", "s", "srms", "pred", "form", "box")


def passes(dev, pred):
    """One Pass per window. pred: DataFrame indexed by window_id with columns pred and form, each an array (3, samples):
    V1's simulated yaw and the formula's yaw under the parameters of rotations 1, 2, 3."""
    ex = merit.extra()
    out = []
    for i, r in enumerate(dev.itertuples()):
        turn, e, p = r.turn, ex.loc[r.window_id], Pass()
        p.i, p.wid, p.date, p.sid, p.circuit, p.period, p.kind, p.rot = i, r.window_id, r.date, r.sid, r.circuit, r.period, r.kind, ROT[r.fold]
        p.n = len(turn.t)
        p.steer, p.speed, p.yaw = (np.asarray(v, dtype=float) for v in (turn.steer, turn.speed, turn.yaw))
        p.thr, p.brk, p.gear, p.rpm, p.x, p.y = (np.asarray(e[c], dtype=float) for c in ("throttle", "brake", "gear", "rpm", "x", "y"))
        p.s = np.concatenate([[0.0], np.cumsum(0.5 * (p.speed[1:] + p.speed[:-1]) * np.diff(turn.t))])
        p.srms = float(np.sqrt(np.mean(p.steer ** 2)))
        p.pred, p.form = pred.pred[r.window_id], pred.form[r.window_id]
        p.box = (p.x.min(), p.x.max(), p.y.min(), p.y.max())
        out.append(p)
    return out


@njit(cache=True)
def project(ax, ay, bx, by):
    """For every fix of a: fractional index on b's path of the nearest point, and the distance to it."""
    na, nb = len(ax), len(bx)
    f, d = np.empty(na), np.empty(na)
    for i in range(na):
        best, k = 1e18, 0
        for j in range(nb):
            q = (ax[i] - bx[j]) ** 2 + (ay[i] - by[j]) ** 2
            if q < best:
                best, k = q, j
        bd, bf = math.sqrt(best), float(k)
        for lo in (k - 1, k):
            if lo < 0 or lo > nb - 2:
                continue
            sx, sy = bx[lo + 1] - bx[lo], by[lo + 1] - by[lo]
            den = sx * sx + sy * sy
            u = 0.0 if den < 1e-9 else ((ax[i] - bx[lo]) * sx + (ay[i] - by[lo]) * sy) / den
            u = min(1.0, max(0.0, u))
            dd = math.hypot(ax[i] - bx[lo] - u * sx, ay[i] - by[lo] - u * sy)
            if dd < bd:
                bd, bf = dd, lo + u
        f[i], d[i] = bf, bd
    return f, d


def longest_run(ok):
    best, lo, start = 0, 0, None
    for k, v in enumerate(np.append(ok, False)):
        if v and start is None:
            start = k
        elif not v and start is not None:
            if k - start > best:
                best, lo = k - start, start
            start = None
    return lo, lo + best


SUMS = ("n", "y2", "ep", "ev", "ef", "ert", "e1", "ef1")


def evaluate(a, b):
    """Reference pass a against partner b. None when there is no usable overlap or the steering mismatch is beyond the loosest
    rung with and without the alignment shift. The partner is chosen on position and inputs only: yaw enters the sums, never a test."""
    f, d = project(a.x, a.y, b.x, b.y)
    sb = np.interp(f, np.arange(b.n), b.s)
    lo, hi = longest_run((d < LATERAL) & (sb >= MARGIN) & (sb <= b.s[-1] - MARGIN))
    if hi - lo < LEAD_N + MIN_SCORED_N:
        return None
    sb = sb[lo:hi]
    if np.any(np.diff(sb) < -1.0):
        return None
    sl = slice(lo, hi)
    steer_a = a.steer[sl]
    miss = np.array([np.mean((steer_a - np.interp(sb + delta, b.s, b.steer)) ** 2) for delta in SHIFTS])
    best = float(SHIFTS[int(np.argmin(miss))])
    zero = float(np.sqrt(miss[len(SHIFTS) // 2])) / a.srms
    if min(float(np.sqrt(miss.min())) / a.srms, zero) > KEEP:
        return None
    k = a.rot - 1
    row = dict(i=a.i, j=b.i, n_ov=hi - lo, share_ov=(hi - lo) / a.n, off=float(d[sl].mean()), delta=best)
    va, fa, ya = a.pred[k][sl], a.form[k][sl], a.yaw[sl]
    vmean, rmean = float(a.speed[sl].mean()), float(a.rpm[sl].mean())
    for sfx, delta in (("", best), ("0", 0.0)):
        at = sb + delta
        g = lambda v: np.interp(at, b.s, v)  # noqa: E731
        near = np.clip(np.searchsorted(b.s, at), 1, b.n - 1)
        near = np.where(at - b.s[near - 1] < b.s[near] - at, near - 1, near)
        row["dsteer" + sfx] = float(np.sqrt(np.mean((steer_a - g(b.steer)) ** 2))) / a.srms
        row["dspeed" + sfx] = float(np.sqrt(np.mean((a.speed[sl] - g(b.speed)) ** 2))) / vmean
        row["dthr" + sfx] = float(np.sqrt(np.mean((a.thr[sl] - g(b.thr)) ** 2)))
        row["dbrk" + sfx] = float(np.sqrt(np.mean((a.brk[sl] - g(b.brk)) ** 2))) / BRAKE_FULL
        row["dgear" + sfx] = float(np.mean(a.gear[sl] != b.gear[near]))
        row["drpm" + sfx] = float(np.sqrt(np.mean((a.rpm[sl] - g(b.rpm)) ** 2))) / max(rmean, 1.0)
        yb, vb, fb = g(b.yaw), g(b.pred[k]), g(b.form[k])
        for name, cut in (("L1", LEAD_N), ("L0", 0)):
            c = slice(cut, None)
            terms = (float(hi - lo - cut), ya[c] @ ya[c], np.sum((ya[c] - yb[c]) ** 2), np.sum((va[c] - vb[c]) ** 2), np.sum((fa[c] - fb[c]) ** 2),
                     np.sum(((ya[c] - va[c]) - (yb[c] - vb[c])) ** 2), np.sum((ya[c] - va[c]) ** 2), np.sum((ya[c] - fa[c]) ** 2))
            for key, value in zip(SUMS, terms):
                row[f"{key}_{name}{sfx}"] = float(value)
    return row


def figure(S):
    """The figure of data/merit.py from per-date sums. S[..., date, q] with q in the order of SUMS. Returns a dict of values in
    percent of the measured turn rate on the same fixes (date mean of RMSE over date mean of the measured RMS)."""
    n = S[..., 0]
    den = np.sqrt(S[..., 1] / n).mean(-1)
    m = lambda v: 100 * np.sqrt(v / n).mean(-1) / den  # noqa: E731
    ep, ev, ef = S[..., 2], S[..., 3], S[..., 4]
    return dict(partner=m(ep), floor=m(ep) / math.sqrt(2), bias_v1=m(ev) / math.sqrt(2), bias_formula=m(ef) / math.sqrt(2),
                floor_v1=m(np.maximum(ep - ev, 0) / 2), floor_formula=m(np.maximum(ep - ef, 0) / 2), floor_transfer=m(S[..., 5] / 2),
                v1=m(S[..., 6]), formula=m(S[..., 7]), clipped_v1=(ep < ev).sum(-1), clipped_formula=(ep < ef).sum(-1),
                partner_minus_v1=m(ep) - m(S[..., 6]), floor_minus_v1=m(ep) / math.sqrt(2) - m(S[..., 6]),
                partner_pooled=100 * np.sqrt(ep.sum(-1) / S[..., 1].sum(-1)), v1_pooled=100 * np.sqrt(S[..., 6].sum(-1) / S[..., 1].sum(-1)))


def boot(S, keys=None):
    """5th and 95th percentiles over BOOT resamples of the dates (rows of S), same resamples for every call with as many dates."""
    rng = np.random.default_rng(BOOT_SEED)
    pick = rng.integers(0, len(S), (BOOT, len(S)))
    vals = figure(S[pick])
    return {k: (float(np.percentile(v, 5)), float(np.percentile(v, 95))) for k, v in vals.items() if keys is None or k in keys}, vals
