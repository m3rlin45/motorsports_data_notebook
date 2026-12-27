"""Y2, added after the header: how far apart are the three session-level gear constants (physics's steady low-g median,
numerics's light-throttle median per date, calibration (ii))? Supports one sentence of the reconciliation. No scored number."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y2lib as L
W = L.load()
KS = L.ratio_by_session(W)


def steady(gear, q):
    s = np.ones(len(gear), bool)
    for k in range(1, q + 1):
        s[k:] &= gear[k:] == gear[:-k]; s[:-k] &= gear[:-k] == gear[k:]
    return s


acc, num = {}, {}
for a in W:
    m = steady(a.gear, 12) & (a.gear >= 1) & (np.abs(a.lat) < 0.7) & (np.abs(a.lon) < 0.15) & (a.speed > 10) & np.isfinite(a.rpm)
    for g in np.unique(a.gear[m]):
        acc.setdefault((a.sid, int(g)), []).append((a.rpm / a.speed)[m & (a.gear == g)])
    if a.group == "gripping":
        m = a.valid & (a.thr < 0.3) & (a.brk < 1) & (np.abs(a.lon) < 0.15)
        for g in np.unique(a.gear[m]):
            num.setdefault((a.date, int(g)), []).append(a.rps[m & (a.gear == g)])
PH = {k: float(np.median(np.concatenate(v))) for k, v in acc.items() if len(np.concatenate(v)) >= 50}
NU = {k: float(np.median(np.concatenate(v))) for k, v in num.items() if len(np.concatenate(v)) >= 50}
date_of = {a.sid: a.date for a in W}
rows = [dict(sid=s, gear=g, phys_vs_ii=100 * (PH[(s, g)] / k - 1), num_vs_ii=100 * (NU[(date_of[s], g)] / k - 1) if (date_of[s], g) in NU else np.nan) for (s, g), (k, n) in KS.items() if (s, g) in PH]
d = pd.DataFrame(rows)
print("session-gear cells", len(d))
for c in ("phys_vs_ii", "num_vs_ii"):
    print(c, "% : median", round(d[c].median(), 2), "| quartiles", d[c].quantile([.25, .75]).round(2).tolist(), "| 5 to 95%", d[c].quantile([.05, .95]).round(2).tolist())
print(d.groupby("gear")[["phys_vs_ii", "num_vs_ii"]].median().round(2).to_string())

# step 5 of the ladder split in two: the turns physics's rule keeps, and the ratio's value on those turns
B = L.build(W)
SN = [a.rps / np.array([NU.get((a.date, int(g)), np.nan) if np.isfinite(g) else np.nan for g in a.gear]) - 1 for a in W]
SP = [np.where(steady(a.gear, 7), a.rpm / (np.array([PH.get((a.sid, int(g)), np.nan) if np.isfinite(g) else np.nan for g in a.gear]) * np.maximum(a.speed, 8)) - 1, np.nan) for a in W]
pre = lambda S, o: L.nmax(S[o.i][max(0, o.on - 12):o.on + 1])
long = [o for o in B.flag if o.long]
vn = np.array([pre(SN, o) for o in long]); vp = np.array([pre(SP, o) for o in long])
both = np.isfinite(vn) & np.isfinite(vp)
sh = lambda v: [round(100 * float(np.mean(v > t)), 1) for t in (0.05, 0.08, 0.10)]
print("\nlong runs: slip known with numerics's rule", int(np.isfinite(vn).sum()), "| with physics's rule", int(np.isfinite(vp).sum()), "| both", int(both.sum()))
print("above 5 / 8 / 10%: numerics's ratio, all known", sh(vn[np.isfinite(vn)]), "| numerics's ratio on the turns physics keeps", sh(vn[both]), "| physics's ratio on the same turns", sh(vp[both]))
print("physics minus numerics, largest slip of the half second, on the same turns (points): median", round(100 * float(np.median(vp[both] - vn[both])), 2), "| quartiles", (100 * np.quantile(vp[both] - vn[both], [.25, .75])).round(2).tolist())
print("gear at onset of the long runs:", pd.Series([int(W[o.i].gear[o.on]) for o in long]).value_counts().sort_index().to_dict())
