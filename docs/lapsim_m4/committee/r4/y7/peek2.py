"""Y7 debug check of the feature table on the 200 debug turns (rotation 1's fit frame): shapes, missing values, causality."""
import json, sys
import numpy as np, pandas as pd
import y7lib as L
import features as F
W = L.work(True)
X = np.load(W / "X_r1.npy"); rows = np.load(W / "rows_r1.npy"); wins = pd.read_pickle(W / "wins_r1.pkl"); names = json.loads((W / "names.json").read_text())
print(X.shape, rows.shape, len(wins), len(names), {t: sum(n.startswith(t) for n in names) for t in ("T0", "T1", "T2")})
nanshare = pd.Series(np.isnan(X).mean(0), index=names)
print("features with most missing:"); print(nanshare.sort_values().tail(12).round(3).to_string())
print("non-finite (inf) count", int(np.isinf(X).sum()))
print(pd.DataFrame(X, columns=names).describe().T[["mean", "std", "min", "max"]].iloc[::9].round(3).to_string())
print(wins[["has_rpm", "has_gear", "g_finite", "g_extreme"]].mean().to_dict(), "ref", json.loads((W / "ref_r1.json").read_text()))
# causality: change every input after fix j and check that the feature rows up to j do not move (V1 outputs held as given)
import merit
dev = L.frame(True); ex = merit.extra(); sim = pd.read_pickle(W / "sim_r1.pkl").set_index("window_id")
ref = {float(k): v for k, v in json.loads((W / "ref_r1.json").read_text()).items()}
rng = np.random.default_rng(0); worst = 0.0
import copy
for r in dev.iloc[:20].itertuples():
    turn, e, sm = r.turn, ex.loc[r.window_id], sim.loc[r.window_id]
    n = len(turn.t); j = n // 2
    _, A, _ = F.window(turn, e, sm, ref, 0)
    t2 = copy.deepcopy(turn); e2 = e.copy(); sm2 = sm.copy()
    for obj, fields in ((t2, ("steer", "speed", "bank", "grade")),):
        for f in fields:
            v = getattr(obj, f).copy(); v[j + 1:] += rng.normal(size=n - j - 1) * 5; setattr(obj, f, v)
    for f in ("throttle", "brake", "rpm", "gear"):
        v = np.asarray(e2[f], dtype=float).copy(); v[j + 1:] += rng.normal(size=n - j - 1) * 3; e2[f] = v
    for f in ("pred", "beta", "lat"):
        v = sm2[f].copy(); v[j + 1:] += rng.normal(size=n - j - 1) * 3; sm2[f] = v
    _, B, _ = F.window(t2, e2, sm2, ref, 0)
    a, b = A[: j + 1], B[: j + 1]
    worst = max(worst, float(np.nanmax(np.abs(np.where(np.isnan(a) & np.isnan(b), 0, a - b)))))
    assert (np.isnan(a) == np.isnan(b)).all()
print("largest change of a feature row at or before fix j when every input after j is changed:", worst)
