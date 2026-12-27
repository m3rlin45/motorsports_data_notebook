
"""m4-numerics, round 5. Read-only pilot, all 27 development dates, nothing fitted.
(1) Delayed perfect follower: on flagged turns the output is V1 until onset + d, then the measured yaw up to the end of the
    opposite lock (the oracle segment of Y3), V1 after it. Figure rows by d.
(2) Lead-in twins: for each run of 0.3 s or more, other passes of the same place whose steering and speed over the 1.5 s before
    the onset place match. Share of such passes that also slide; time after onset until the steering (or throttle) of the two
    passes differs; squared yaw difference accumulated until then (no function of those inputs can tell the passes apart before).
Uses r4/y2/y2lib.py (onset, same-place passes) and r4/m4-numerics/v1_pred.pkl (V1 re-simulated, check dates)."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "r4" / "y2")); sys.path.insert(0, str(C / "data"))
import y2lib as L
import merit

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
W = L.load(); B = L.build(W)
pred = pd.read_pickle(C / "r4" / "m4-numerics" / "v1_pred.pkl").set_index("window_id").pred
idx = {a.wid: i for i, a in enumerate(W)}
v1sse = pd.Series({a.wid: float(((pred[a.wid] - a.yaw) ** 2).sum()) for a in W})
grip = [a.wid for a in W if a.group == "gripping"]; slide = [a.wid for a in W if a.group == "sliding"]
rows = lambda s: merit.merit(pd.DataFrame(dict(window_id=s.index, sse=s.values))).pct
print("V1:", {k: round(float(v), 2) for k, v in rows(v1sse).items()})
flag = {W[o.i].wid: o for o in B.flag}
print("flagged", len(flag), "long", sum(o.long for o in B.flag))

def follower(d_s, only=None, hold_to="lock"):
    s = v1sse.copy(); k = int(round(d_s / L.DT))
    for wid, o in flag.items():
        if only is not None and wid not in only:
            continue
        a = W[o.i]; e = pred[wid] - a.yaw
        lo = o.on + k; hi = o.i1 + 1 if hold_to == "lock" else a.n
        if lo < hi:
            e = e.copy(); e[lo:hi] = 0.0
        s[wid] = float(e @ e)
    return s
print("\nT1. delayed perfect follower (measured yaw from onset + d to the end of the opposite lock; V1 elsewhere). all (sliding) [runs 0.3 s or more]")
longs = [wid for wid, o in flag.items() if o.long]
def longrow(s):
    w = merit.windows().set_index("window_id"); t = pd.DataFrame(dict(window_id=longs, sse=s[longs].values))
    t["date"] = w.date[longs].values; t["yaw2"] = w.yaw2[longs].values; t["n"] = w.samples[longs].values
    g = t.groupby("date").sum(numeric_only=True)
    return 100 * np.sqrt(g.sse / g.n).mean() / np.sqrt(g.yaw2 / g.n).mean()
print("   V1 long runs (replica):", round(longrow(v1sse), 1))
tab = {}
for g in (12.4, 11.0, 10.0, 9.0, 8.0, 7.0):
    row = {}
    for d in (0.0, 0.16, 0.32, 0.48, 0.64, 0.80, 1.00):
        s = follower(d); s[grip] *= (g / 12.37) ** 2
        m = rows(s); row[f"{d:.2f} s"] = f"{m['all']:.1f} ({m['sliding']:.0f})" + (f" [{longrow(s):.0f}]" if g == 12.4 else "")
    tab[f"gripping {g}"] = row
print(pd.DataFrame(tab).T.to_string())
print("   the same with the follower kept to the end of the window (d = 0, 0.32, 0.64):", [f"{rows(follower(d, hold_to='end'))['sliding']:.1f}" for d in (0.0, 0.32, 0.64)])
print("   onset to first fix of the opposite lock, s, quartiles (long runs):", np.round(np.quantile([(o.i0 - o.on) * L.DT for o in B.flag if o.long], [.25, .5, .75]), 2),
      "| all flagged:", np.round(np.quantile([(o.i0 - o.on) * L.DT for o in B.flag], [.25, .5, .75]), 2))

# ---------------------------------------------------------------- lead-in twins
K = 38
def twin_rows(o):
    a = W[o.i]; out = []
    if o.on < 20:
        return out
    for j, m, mo, at, flg in L.passes(W, B, o.i, o.on, o.on):
        b = W[j]; n = min(K, o.on, m)
        if n < 20:
            continue
        sa, sb = a.steer[o.on - n:o.on + 1], b.steer[m - n:m + 1]
        ua, ub = a.speed[o.on - n:o.on + 1], b.speed[m - n:m + 1]
        ta, tb = a.thr[o.on - n:o.on + 1], b.thr[m - n:m + 1]
        rms = float(np.sqrt(np.mean(sa ** 2)))
        ds = float(np.sqrt(np.mean((sa - sb) ** 2))); du = float(np.mean(np.abs(ua - ub)) / np.mean(ua)); dt = float(np.sqrt(np.mean((ta - tb) ** 2)))
        h = min(a.n - o.on, b.n - m)                      # fixes available from onset on, both passes
        gs = np.abs(a.steer[o.on:o.on + h] - b.steer[m:m + h]); gt = np.abs(a.thr[o.on:o.on + h] - b.thr[m:m + h])
        dy2 = (a.yaw[o.on:o.on + h] - b.yaw[m:m + h]) ** 2
        def first(mask):
            two = mask[:-1] & mask[1:]
            return int(np.argmax(two)) if two.any() else h
        rec = dict(wid=a.wid, date=a.date, other=b.wid, same_day=b.date == a.date, flagged=bool(flg), ds=ds / max(rms, 1e-9), ds_deg=ds, rms=rms, du=du, dt=dt, h=h,
                   lead_dy=float(np.sqrt(np.mean((a.yaw[o.on - n:o.on + 1] - b.yaw[m - n:m + 1]) ** 2))))
        for name, thr_deg in (("10", 10.0), ("20", 20.0)):
            k0 = first(gs > thr_deg); k1 = min(k0, first(gt > 0.3))
            rec[f"k{name}"] = k0; rec[f"kT1_{name}"] = k1; rec[f"cens{name}"] = k0 >= h
            rec[f"d2_{name}"] = float(dy2[:k0].sum()); rec[f"d2T1_{name}"] = float(dy2[:k1].sum())
        rec["lock"] = o.i0 - o.on
        out.append(rec)
    return out
T = pd.DataFrame([r for o in B.flag if o.long for r in twin_rows(o)])
T.to_pickle(HERE / "twins.pkl")
print("\nT2. same-place passes of the", T.wid.nunique(), "long runs with a usable lead-in:", len(T), "| flagged near the place:", int(T.flagged.sum()))
for tol_s, tol_u, tol_t, label in ((0.10, 0.03, 9, "steering 10%, speed 3%"), (0.15, 0.03, 9, "steering 15%, speed 3%"), (0.20, 0.04, 9, "steering 20%, speed 4%"),
                                   (0.15, 0.03, 0.15, "steering 15%, speed 3%, throttle 0.15"), (0.20, 0.04, 0.15, "steering 20%, speed 4%, throttle 0.15")):
    M = T[(T.ds < tol_s) & (T.du < tol_u) & (T.dt < tol_t)]
    if not len(M):
        print("  ", label, ": none"); continue
    G = M[~M.flagged]
    per = G.groupby("wid")
    print(f"\n   lead-in match: {label}: {len(M)} passes for {M.wid.nunique()} of {T.wid.nunique()} slides on {M.date.nunique()} dates; of the matched passes {100 * M.flagged.mean():.1f}% slide too"
          f" (mean over slides of that share: {100 * M.groupby('wid').flagged.mean().mean():.1f}%); lead-in steering difference {G.ds_deg.median():.1f} deg rms, yaw difference in the lead-in {G.lead_dy.median():.1f} deg/s rms")
    for name in ("10", "20"):
        for tier, kc, dc in (("T0 steering", f"k{name}", f"d2_{name}"), ("T1 steering or throttle", f"kT1_{name}", f"d2T1_{name}")):
            kmed = per[kc].median() * L.DT; d2 = per[dc].mean()
            share = (d2 / v1sse[d2.index]).clip(upper=5)
            s = v1sse.copy(); s[slide] = 0.0; s[d2.index] = d2.values; sl0 = rows(s)["sliding"]; lr = longrow(s)
            s2 = v1sse.copy(); s2[d2.index] = np.minimum(d2.values, v1sse[d2.index].values); 
            print(f"      differs by {name} deg, {tier}: time after onset until the passes differ, s: quartiles over slides {np.round(np.quantile(kmed, [.25, .5, .75]), 2)}"
                  f" (opposite lock starts at {np.round(np.median(per['lock'].median() * L.DT), 2)}); squared yaw difference until then / V1's squared error of the turn: median {share.median():.2f}, pooled {d2.sum() / v1sse[d2.index].sum():.2f};"
                  f" sliding row with only that error on these {len(d2)} turns and zero on every other flagged turn: {sl0:.1f}; runs 0.3 s or more: {lr:.1f}")
