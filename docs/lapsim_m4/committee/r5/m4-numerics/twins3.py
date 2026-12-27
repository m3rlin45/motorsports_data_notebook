
"""m4-numerics, round 5. Read-only pilot. (1) Does Y3's onset equal the one used here? (2) Among other passes of the same place
whose steering and speed match a long run's from 1.5 s before the onset place to t after it, what share slide too? Tolerance
ladder. (3) Signed differences of the sliding pass against its gripping lead-in twins (is the slide faster, more steered, more
throttle before onset?)."""
import sys
from pathlib import Path
import numpy as np
import pandas as pd
HERE = Path(__file__).resolve().parent
C = HERE.parents[1]
sys.path.insert(0, str(C / "r4" / "y2")); sys.path.insert(0, str(C / "data"))
import y2lib as L
W = L.load(); B = L.build(W)
sc = pd.read_pickle(C / "r4" / "y3" / "out" / "score_814.pkl").set_index("window_id")
d = np.array([sc.t_onset_to_run[W[o.i].wid] - (o.i0 - o.on) * L.DT for o in B.flag])
print("onset to run start, mine minus Y3's, s: largest |difference|", float(np.nanmax(np.abs(d))), "| equal on", int(np.sum(np.abs(d) < 1e-9)), "of", len(d))
K = 38
recs = []
for o in B.flag:
    if not o.long or o.on < 20:
        continue
    a = W[o.i]
    for j, m, mo, at, flg in L.passes(W, B, o.i, o.on, o.on):
        b = W[j]; n = min(K, o.on, m)
        if n < 20:
            continue
        r = dict(wid=a.wid, flagged=bool(flg))
        lead = slice(o.on - n, o.on + 1), slice(m - n, m + 1)
        rms = max(float(np.sqrt(np.mean(a.steer[lead[0]] ** 2))), 1e-9)
        r["sgn_speed"] = float(np.mean(a.speed[lead[0]] - b.speed[lead[1]]) / np.mean(a.speed[lead[0]]))
        r["sgn_steer"] = float(np.mean(o.s * (a.steer[lead[0]] - b.steer[lead[1]])) / rms)
        r["sgn_thr"] = float(np.mean(a.thr[lead[0]][-13:] - b.thr[lead[1]][-13:]))
        for t in (0, 4, 8, 12, 16):
            if o.on + t >= a.n or m + t >= b.n:
                r[f"ds{t}"] = np.nan; r[f"du{t}"] = np.nan; continue
            sa, sb = a.steer[o.on - n:o.on + t + 1], b.steer[m - n:m + t + 1]; ua, ub = a.speed[o.on - n:o.on + t + 1], b.speed[m - n:m + t + 1]
            r[f"ds{t}"] = float(np.sqrt(np.mean((sa - sb) ** 2)) / max(float(np.sqrt(np.mean(sa ** 2))), 1e-9)); r[f"du{t}"] = float(np.mean(np.abs(ua - ub)) / np.mean(ua))
        recs.append(r)
T = pd.DataFrame(recs)
print("passes", len(T), "| base share flagged near the place: %.1f%%" % (100 * T.flagged.mean()), "| mean over slides: %.1f%%" % (100 * T.groupby("wid").flagged.mean().mean()))
print("\nshare of matched passes that slide too, by how far the match runs past the onset place (pooled over passes; mean over slides; matched passes; slides with a match)")
for tol_s, tol_u in ((0.20, 0.04), (0.15, 0.03), (0.10, 0.03), (0.10, 0.015), (0.07, 0.015)):
    line = []
    for t in (0, 4, 8, 12, 16):
        M = T[(T[f"ds{t}"] < tol_s) & (T[f"du{t}"] < tol_u)]
        line.append(f"+{t * L.DT:.2f} s: {100 * M.flagged.mean():.0f}% / {100 * M.groupby('wid').flagged.mean().mean():.0f}% ({len(M)}; {M.wid.nunique()})" if len(M) else f"+{t * L.DT:.2f} s: none")
    print(f"   steering {int(tol_s * 100)}%, speed {tol_u * 100:.1f}%: " + " | ".join(line))
G = T[(T.ds0 < 0.15) & (T.du0 < 0.03) & ~T.flagged]; per = G.groupby("wid")[["sgn_speed", "sgn_steer", "sgn_thr"]].mean()
print("\nsliding pass minus its gripping lead-in twins (steering 15%, speed 3%), mean over", len(per), "slides: speed %+.2f%% (share of slides faster: %.0f%%), steering %+.1f%% of rms, throttle in the last 0.5 s %+.3f (share with more throttle: %.0f%%)"
      % (100 * per.sgn_speed.mean(), 100 * (per.sgn_speed > 0).mean(), 100 * per.sgn_steer.mean(), per.sgn_thr.mean(), 100 * (per.sgn_thr > 0).mean()))
A = T[~T.flagged].groupby("wid")[["sgn_speed", "sgn_steer", "sgn_thr"]].mean()
print("the same against every gripping pass of the place (no lead-in match), %d slides: speed %+.2f%% (faster: %.0f%%), steering %+.1f%%, throttle %+.3f (more: %.0f%%)"
      % (len(A), 100 * A.sgn_speed.mean(), 100 * (A.sgn_speed > 0).mean(), 100 * A.sgn_steer.mean(), A.sgn_thr.mean(), 100 * (A.sgn_thr > 0).mean()))
