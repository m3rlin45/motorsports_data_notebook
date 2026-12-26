
"""m4-numerics, round 5. Read-only. Placebo for twins.py: how soon do two gripping passes with the same matched lead-in differ
in steering by chance, against a sliding pass and a gripping pass? Same places, same anchors (the onset place of each long run)."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "r4" / "y2")); sys.path.insert(0, str(C / "data"))
import y2lib as L
W = L.load(); B = L.build(W)
K = 38; H = 26
rng = np.random.default_rng(814)
def seg(a, m, n):
    return a.steer[m - n:m + 1], a.speed[m - n:m + 1]
def match(a, ma, b, mb, tol_s, tol_u):
    n = min(K, ma, mb)
    if n < 20:
        return False
    sa, ua = seg(a, ma, n); sb, ub = seg(b, mb, n)
    return np.sqrt(np.mean((sa - sb) ** 2)) / max(np.sqrt(np.mean(sa ** 2)), 1e-9) < tol_s and np.mean(np.abs(ua - ub)) / np.mean(ua) < tol_u
def gap(a, ma, b, mb):
    h = min(a.n - ma, b.n - mb, H)
    g = np.full(H, np.nan); y = np.full(H, np.nan); t = np.full(H, np.nan)
    g[:h] = np.abs(a.steer[ma:ma + h] - b.steer[mb:mb + h]); y[:h] = np.abs(a.yaw[ma:ma + h] - b.yaw[mb:mb + h]); t[:h] = np.abs(a.thr[ma:ma + h] - b.thr[mb:mb + h])
    return g, y, t
for tol_s, tol_u in ((0.10, 0.03), (0.15, 0.03)):
    SG, GG, SGy, GGy, SGt, GGt, own = [], [], [], [], [], [], []
    for o in B.flag:
        if not o.long or o.on < 20:
            continue
        a = W[o.i]
        tw = [(j, m) for j, m, mo, at, flg in L.passes(W, B, o.i, o.on, o.on) if not flg and match(a, o.on, W[j], m, tol_s, tol_u)]
        if not tw:
            continue
        for j, m in tw:
            g, y, t = gap(a, o.on, W[j], m); SG.append(g); SGy.append(y); SGt.append(t); own.append(a.wid)
        if len(tw) >= 2:
            order = rng.permutation(len(tw))
            for p in range(0, len(order) - 1, 2):
                (j1, m1), (j2, m2) = tw[order[p]], tw[order[p + 1]]
                if match(W[j1], m1, W[j2], m2, tol_s, tol_u):
                    g, y, t = gap(W[j1], m1, W[j2], m2); GG.append(g); GGy.append(y); GGt.append(t)
    SG, GG, SGy, GGy, SGt, GGt = map(np.array, (SG, GG, SGy, GGy, SGt, GGt))
    wts = pd.Series(own).map(1 / pd.Series(own).value_counts()).values     # each slide weighted once
    print(f"\nlead-in match steering {int(tol_s * 100)}%, speed {int(tol_u * 100)}%: slide-grip pairs {len(SG)} ({len(set(own))} slides), grip-grip pairs {len(GG)}")
    print("   time after the onset place, s | share of pairs whose steering has differed by 20 deg (30 deg) for two fixes by then: slide-grip (each slide once) / grip-grip | by 30 deg | median |yaw difference| deg/s: slide-grip / grip-grip | throttle differs by 0.3: slide-grip / grip-grip")
    def cum(G, thr, w=None):
        two = (G[:, :-1] > thr) & (G[:, 1:] > thr)
        first = np.where(two.any(1), two.argmax(1), 10 ** 6)
        return lambda k: float(np.average(first <= k, weights=w))
    for thr_pair in ((20, 30),):
        c1, c2 = cum(SG, thr_pair[0], wts), cum(GG, thr_pair[0]); c3, c4 = cum(SG, thr_pair[1], wts), cum(GG, thr_pair[1]); c5, c6 = cum(SGt, 0.3, wts), cum(GGt, 0.3)
        for k in (0, 2, 4, 6, 8, 12, 16, 20, 24):
            print(f"   {k * L.DT:.2f} | {100 * c1(k):.0f} / {100 * c2(k):.0f} | {100 * c3(k):.0f} / {100 * c4(k):.0f} | {np.nanmedian(SGy[:, k]):.1f} / {np.nanmedian(GGy[:, k]):.1f} | {100 * c5(k):.0f} / {100 * c6(k):.0f}")
    # steering difference as a detector: threshold on the grip-grip distribution at each time (2% and 10% exceed), share of slide-grip pairs above
    print("   steering difference of the pair at each time: share of slide-grip pairs above the grip-grip 98th (90th) percentile")
    for k in (0, 4, 8, 12, 16, 20, 24):
        q98, q90 = np.nanquantile(GG[:, k], [.98, .90]); ok = np.isfinite(SG[:, k])
        print(f"   {k * L.DT:.2f} s: {100 * np.average(SG[ok, k] > q98, weights=wts[ok]):.0f}% ({100 * np.average(SG[ok, k] > q90, weights=wts[ok]):.0f}%) | grip-grip 98th percentile {q98:.0f} deg")
