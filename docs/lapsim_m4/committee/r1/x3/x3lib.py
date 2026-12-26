"""Shared code of experiment X3 (r1/exp-x3.md). Development training turns only, through the committee harness."""
import math
import sys
from pathlib import Path

import numpy as np
import pandas as pd
from numba import njit

DATA = "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data"
sys.path.insert(0, DATA)
import harness as h  # noqa: E402

OUT = Path(__file__).parent / "out"
OUT.mkdir(exist_ok=True)
(OUT / "tables").mkdir(exist_ok=True)
G = h.G
L, SHARE, H, BIAS = h.GEO
K57 = 180.0 / math.pi
MUR, CR = 2.0, 45.0  # rear held in part (a)
KINDS = h.KINDS
A_OPT = h.options(p=0.5, q=0.5)
RATIOS = [13.0, 14.0, 15.0, 15.5, 16.0, 16.5, 17.0, 18.0]


def steady_arrays(frame, names):
    """Steady samples (h.steady_mask) of every turn of the frame, as flat arrays."""
    cols = {k: [] for k in ("steer", "u", "yaw", "eff", "bank", "per", "row")}
    for i, turn in enumerate(frame.turn):
        m = h.steady_mask(turn)
        n = int(m.sum())
        if not n:
            continue
        cols["steer"].append(turn.steer[m])
        cols["u"].append(turn.speed[m])
        cols["yaw"].append(turn.yaw[m])
        cols["eff"].append(h.effort_of(turn)[m])
        cols["bank"].append((np.zeros_like(turn.t) if turn.bank is None else turn.bank)[m])
        cols["per"].append(np.full(n, names.index(turn.period)))
        cols["row"].append(np.full(n, i))
    s = {k: np.concatenate(v) for k, v in cols.items()}
    s["per"] = s["per"].astype(np.int64)
    s["date"] = frame.date.to_numpy()[s["row"]]
    s["kind"] = frame.kind.to_numpy()[s["row"]]
    s["sign"] = np.sign(s["yaw"])
    s["latg"] = s["u"] * np.radians(s["yaw"]) / G
    for k in ("steer", "u", "yaw", "eff", "bank"):
        s[k] = np.ascontiguousarray(s[k], dtype=float)
    return s


@njit(cache=True)
def flat_yaw(steer, u, per, ratio, muf, cf, mur, cr):
    """Yaw rate (deg/s) of the flat no-braking steady law at the given steering (deg) and speed.
    steer = ratio*57.3*[L*r/u + (muf/cf)*atanh(g/muf) - (mur/cr)*atanh(g/mur)], g = u*r/G. ratio, muf, cf are per setup."""
    out = np.empty(len(steer))
    for i in range(len(steer)):
        j = per[i]
        scale = ratio[j] * K57
        a = L * G / u[i] ** 2
        mf, c = muf[j], cf[j]
        lim = min(mf, mur) * 0.999999
        target = steer[i]
        lo, hi = -lim, lim
        top = scale * (a * lim + mf / c * math.atanh(lim / mf) - mur / cr * math.atanh(lim / mur))
        if target >= top:
            g = lim
        elif target <= -top:
            g = -lim
        else:
            g = target / (scale * (a + 1.0 / c - 1.0 / cr))
            if g <= lo or g >= hi:
                g = 0.0
            for _ in range(80):
                value = scale * (a * g + mf / c * math.atanh(g / mf) - mur / cr * math.atanh(g / mur)) - target
                if value > 0:
                    hi = g
                else:
                    lo = g
                slope = scale * (a + 1.0 / (c * (1.0 - (g / mf) ** 2)) - 1.0 / (cr * (1.0 - (g / mur) ** 2)))
                new = g - value / slope if slope > 0 else 0.5 * (lo + hi)
                if not (lo < new < hi):
                    new = 0.5 * (lo + hi)
                done = abs(new - g) < 1e-11
                g = new
                if done:
                    break
        out[i] = math.degrees(g * G / u[i])
    return out


def full_yaw(s, ratio, muf, cf, mur=MUR, cr=CR):
    """Physics' quasi-steady helper (r1/m4-physics/common.py steady_law_yaw), copied and vectorized over samples:
    the model's own braking split, load transfer (shipped load law) and bank; steering not delayed. ratio scalar; muf, cf per setup."""
    u, bank, eff = s["u"], s["bank"], s["eff"]
    muf, cf = np.asarray(muf)[s["per"]], np.asarray(cf)[s["per"]]
    gx = eff / G
    drive, loss = np.maximum(0, eff), np.maximum(0, -eff)
    fx, rx = -BIAS * loss, drive - (1 - BIAS) * loss
    lf = G * np.clip(SHARE - H * gx, 0, 1)
    lr = G - lf
    free_f = np.sqrt(np.maximum(0, (lf * muf) ** 2 - np.clip(fx, -lf * muf, lf * muf) ** 2))
    free_r = np.sqrt(np.maximum(0, (lr * mur) ** 2 - np.clip(rx, -lr * mur, lr * mur) ** 2))
    delta = np.deg2rad(s["steer"]) / ratio
    cb, sb = np.cos(bank), np.sin(bank)

    def need(r):
        ay = u * r * cb - G * sb
        zf = np.arctanh(np.clip(SHARE * ay / np.maximum(free_f, 1e-9), -0.999999, 0.999999))
        zr = np.arctanh(np.clip((1 - SHARE) * ay / np.maximum(free_r, 1e-9), -0.999999, 0.999999))
        return L * r / u + zf * free_f / np.maximum(lf * cf, 1e-9) - zr * free_r / (lr * cr)

    cap = 0.999999 * np.minimum(free_f / SHARE, free_r / (1 - SHARE))
    lo, hi = -np.ones(len(u)), np.ones(len(u))
    for _ in range(40):
        mid = (lo + hi) / 2
        low = need((mid * cap + G * sb) / (u * cb)) < delta
        lo, hi = np.where(low, mid, lo), np.where(low, hi, mid)
    return np.rad2deg(((lo + hi) / 2 * cap + G * sb) / (u * cb))


def bias_table(s, pred, names):
    """Steady bias by turn type and setup: mean within date, then mean and standard error over dates (deg/s)."""
    frame = pd.DataFrame(dict(err=(pred - s["yaw"]) * s["sign"], date=s["date"], kind=s["kind"], setup=np.asarray(names)[s["per"]]))
    rows = []
    for (kind, setup), g in list(frame.groupby(["kind", "setup"])) + [((k, "all"), g) for k, g in frame.groupby("kind")]:
        by_date = g.groupby("date").err.mean()
        rows.append(dict(kind=kind, setup=setup[-1] if setup != "all" else "all", bias=by_date.mean(),
                         se=by_date.std(ddof=1) / math.sqrt(len(by_date)) if len(by_date) > 1 else float("nan"),
                         dates=len(by_date), samples=len(g)))
    return pd.DataFrame(rows)


def table_bias(table):
    """The same date-averaged steady bias from an h.evaluate table (replay)."""
    rows = []
    both = pd.concat([table, table.assign(period="all")])
    for column in [c for c in ("steady_sum", "steady_sum_formula") if c in table]:
        for (kind, setup), g in both.groupby(["kind", "period"]):
            d = g.groupby("date")[[column, "steady_n"]].sum()
            d = d[d.steady_n > 0]
            by_date = d[column] / d.steady_n
            rows.append(dict(column=column, kind=kind, setup=setup[-1] if setup != "all" else "all", bias=by_date.mean(),
                             se=by_date.std(ddof=1) / math.sqrt(len(by_date)) if len(by_date) > 1 else float("nan"), dates=len(by_date)))
    return pd.DataFrame(rows)


def understeer(ratio, cf, cr=CR):
    return K57 * ratio * (1.0 / cf - 1.0 / cr)
