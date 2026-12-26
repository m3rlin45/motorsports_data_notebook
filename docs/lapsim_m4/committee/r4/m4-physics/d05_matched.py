"""m4-physics, round 4. Pilot of a ceiling test: matched passes of the same corner.
For each check-date window W, find passes of the same corner (same circuit and setup period, start, middle and end within a few
metres) whose allowed inputs (steering, speed, throttle) are closest, map them onto W by track position, and predict
    yaw_W = V1_W + mean over the k matched passes of (measured yaw - V1)        ("residual transfer")
Two pools: passes on the other two check groups' dates (cross-date), and other passes on W's own date (same-day; an oracle with
more information than any model can have). Diagnostic only: position and other passes' yaw are never model inputs. No fit."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
K = 3
SCALE = dict(steer=10.0, speed=1.0, throttle=0.15)


def coarse(x, n=16):
    return np.interp(np.linspace(0, 1, n), np.linspace(0, 1, len(x)), x)


def work(circuit):
    t = pd.read_pickle(HERE / "samples.pkl")
    t = t[t.circuit == circuit].reset_index(drop=True)
    n = len(t)
    start = np.array([[r.px[0], r.py[0]] for r in t.itertuples()]); end = np.array([[r.px[-1], r.py[-1]] for r in t.itertuples()])
    mid = np.array([[r.px[len(r.px) // 2], r.py[len(r.py) // 2]] for r in t.itertuples()])
    feat = np.array([np.concatenate([coarse(r.steer) / SCALE["steer"], coarse(r.speed) / SCALE["speed"], coarse(r.throttle) / SCALE["throttle"]]) for r in t.itertuples()])
    lap0 = np.array([float(np.nanmedian(r.lap)) for r in t.itertuples()])
    date, sid, period, rot = t.date.astype(str).to_numpy(), t.sid.to_numpy(), t.period.to_numpy(), t.rot.to_numpy()
    rows = []
    for i in range(n):
        r = t.iloc[i]
        near = (period == period[i]) & (np.hypot(*(start - start[i]).T) < 20) & (np.hypot(*(end - end[i]).T) < 20) & (np.hypot(*(mid - mid[i]).T) < 12)
        near[i] = False
        y, p = r.yaw.astype(float), r.pred.astype(float)
        row = dict(window_id=r.window_id, samples=len(y), sse=float((p - y) @ (p - y)))
        for pool, mask in (("cross", near & (rot != rot[i])), ("same", near & (date == date[i]) & ((sid != sid[i]) | (np.abs(lap0 - lap0[i]) >= 1)))):
            cand = np.flatnonzero(mask)
            row[f"n_{pool}"] = len(cand)
            best = []
            if len(cand):
                d0 = np.sqrt(((feat[cand] - feat[i]) ** 2).mean(axis=1))
                for j in cand[np.argsort(d0)[:12]]:
                    c = t.iloc[j]
                    dist = np.hypot(r.px[:, None] - c.px[None, :], r.py[:, None] - c.py[None, :])
                    m = dist.argmin(axis=1)
                    if (dist[np.arange(len(m)), m] < 5).mean() < 0.9:
                        continue
                    d = np.sqrt(np.mean(((r.steer - c.steer[m]) / SCALE["steer"]) ** 2 + ((r.speed - c.speed[m]) / SCALE["speed"]) ** 2 + ((r.throttle - c.throttle[m]) / SCALE["throttle"]) ** 2) / 3)
                    best.append((d, (c.yaw[m] - c.pred[m]).astype(float), c.yaw[m].astype(float)))
            best.sort(key=lambda b: b[0])
            for kk in (1, K):
                use = best[:kk]
                if len(use) == kk:
                    q = p + np.mean([b[1] for b in use], axis=0)
                    row[f"sse_{pool}{kk}"] = float((q - y) @ (q - y)); row[f"d_{pool}{kk}"] = float(np.mean([b[0] for b in use]))
                    if kk == K:
                        q2 = np.mean([b[2] for b in use], axis=0)
                        row[f"sse_{pool}_plain"] = float((q2 - y) @ (q2 - y))
                        res = np.array([b[1] for b in use]); row[f"spread_{pool}"] = float(((res - res.mean(axis=0)) ** 2).sum() / (kk - 1))
                else:
                    row[f"sse_{pool}{kk}"] = np.nan; row[f"d_{pool}{kk}"] = np.nan
        rows.append(row)
    return pd.DataFrame(rows)


if __name__ == "__main__":
    import merit
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        m = pd.concat(list(pool.map(work, ("fuji_gp", "sodegaura", "tsukuba_2000"))), ignore_index=True)
    m.to_pickle(HERE / "matched.pkl")
    w = merit.windows().set_index("window_id")
    m = m.join(w[["group", "kind"]], on="window_id")
    print("windows", len(m), "| candidates per window, median: cross", m.n_cross.median(), "same", m.n_same.median())
    out = {"V1": merit.merit(m).pct}
    for col in ("sse_cross1", f"sse_cross{K}", "sse_cross_plain", "sse_same1", f"sse_same{K}", "sse_same_plain"):
        have = m[col].notna()
        print(f"{col}: matched {int(have.sum())} windows ({100 * have.mean():.0f}%); gripping {100 * have[m.group == 'gripping'].mean():.0f}%, sliding {100 * have[m.group == 'sliding'].mean():.0f}%; median input distance {m[col.replace('sse_', 'd_')].median() if col.replace('sse_', 'd_') in m else float('nan'):.2f}")
        out[col + " (V1 where unmatched)"] = merit.merit(m.assign(v=m[col].fillna(m.sse)), "v").pct
        sub = m[have]
        out[col + " (matched only)"] = merit.merit(sub.assign(v=sub[col]), "v").pct
        out["V1 on those"] = merit.merit(sub).pct
    print(pd.DataFrame(out).T.round(1).to_string())
    # does the transfer get better as the inputs get closer? sliding and gripping near-limit turns, cross-date, k = 1
    for name, x in (("sliding", m[m.group == "sliding"]), ("gripping near limit", m[(m.group == "gripping") & (m.kind == "near limit")])):
        x = x[x.sse_cross1.notna()]
        x = x.assign(q=pd.qcut(x.d_cross1, 4, labels=False))
        g = x.groupby("q").agg(turns=("sse", "size"), d=("d_cross1", "median"), v1=("sse", "sum"), tr=("sse_cross1", "sum"), n=("samples", "sum"))
        g["V1 rmse"] = np.sqrt(g.v1 / g.n); g["transfer rmse"] = np.sqrt(g.tr / g.n)
        print(name, "by quartile of input distance to the nearest cross-date pass:"); print(g[["turns", "d", "V1 rmse", "transfer rmse"]].round(2).to_string())
