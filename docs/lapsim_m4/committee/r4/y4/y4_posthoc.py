"""Y4, added after the results (not in the frozen header): where the cut is deep, turn by turn, from the saved evaluations.
No new simulation. Also V1's own objective on the same fit samples (r2/z3/fits.jsonl) beside Y4's."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE))
import y4  # noqa: E402
from y4 import h, merit  # noqa: E402

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
ROT = (1, 2, 3)
T = {a: pd.concat([pd.read_pickle(HERE / "eval" / f"{a}_r{k}.pkl")["check"].assign(rotation=k) for k in ROT], ignore_index=True) for a in ("V1", "Y4-i", "Y4-ii")}
W = merit.windows().set_index("window_id")
TURN = h.dev().set_index("window_id").turn
ids = T["V1"].window_id.to_numpy()
meta = W.loc[ids].reset_index()


def onset(turn):
    counter = (np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8) & (np.sign(turn.steer) != np.sign(turn.yaw))
    best = run = 0; end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return end - best + 1


for a in ("Y4-ii", "Y4-i"):
    t = T[a]
    kmin = np.array([x.min() for x in t.k])
    ratio = t.sse.to_numpy() / T["V1"].sse.to_numpy()
    print(f"\nP1. {a}: turns by the smallest k in the turn; figure's form and pooled value, V1 against {a}; turns whose squared error falls or rises by 20% or more")
    for g in ("sliding", "gripping"):
        for name, lo, hi in (("under 0.55", 0, 0.55), ("0.55 to 0.7", 0.55, 0.7), ("0.7 to 0.9", 0.7, 0.9), ("0.9 or more", 0.9, 9)):
            m = ((meta.group == g) & (kmin >= lo) & (kmin < hi)).to_numpy()
            if not m.any():
                print(f"   {g}, smallest k {name}: 0 turns"); continue
            v = merit._one(meta[m].assign(sse=T["V1"].sse.to_numpy()[m]), "sse")["pct"]; y = merit._one(meta[m].assign(sse=t.sse.to_numpy()[m]), "sse")["pct"]
            pv = 100 * np.sqrt(T["V1"].sse.to_numpy()[m].sum() / meta.yaw2.to_numpy()[m].sum()); py = 100 * np.sqrt(t.sse.to_numpy()[m].sum() / meta.yaw2.to_numpy()[m].sum())
            print(f"   {g}, smallest k {name}: {int(m.sum())} turns (runs of 0.3 s or more: {int((m & (meta.counter_s >= 0.3 - 1e-9).to_numpy()).sum())}); V1 {v:.1f} (pooled {pv:.1f}); {a} {y:.1f} (pooled {py:.1f}); better by 20%: {int((ratio[m] <= 0.8).sum())}, worse by 20%: {int((ratio[m] >= 1.2).sum())}")
    sl = (meta.group == "sliding").to_numpy()
    print(f"   all sliding turns: better by 20%: {int((ratio[sl] <= 0.8).sum())}, worse by 20%: {int((ratio[sl] >= 1.2).sum())}; gripping: better {int((ratio[~sl] <= 0.8).sum())}, worse {int((ratio[~sl] >= 1.2).sum())} of {int((~sl).sum())}")
    bmax = np.array([np.abs(b).max() for b in t.beta])
    big = np.flatnonzero(bmax > 10)
    print(f"   turns with simulated sideslip above 10 deg: {len(big)}; group {meta.group[big].value_counts().to_dict()}; squared error over V1's, each: {np.round(np.sort(ratio[big]), 2)}; their share of {a}'s sliding squared error: {100 * t.sse.to_numpy()[big].sum() / t.sse.to_numpy()[sl].sum():.1f}% (V1: {100 * T['V1'].sse.to_numpy()[big].sum() / T['V1'].sse.to_numpy()[sl].sum():.1f}%)")
    m = sl.copy(); m[big] = False
    print(f"   sliding row without those turns: V1 {merit._one(meta[m].assign(sse=T['V1'].sse.to_numpy()[m]), 'sse')['pct']:.2f}, {a} {merit._one(meta[m].assign(sse=t.sse.to_numpy()[m]), 'sse')['pct']:.2f} ({int(m.sum())} turns)")
    # k around the measured onset of the long runs
    rec = []
    for i in np.flatnonzero((meta.counter_s >= 0.3 - 1e-9).to_numpy()):
        turn = TURN[ids[i]]; s = onset(turn)
        w = (turn.t >= turn.t[s] - 1.0 - 1e-9) & (turn.t <= turn.t[s] + 0.5 + 1e-9)
        rec.append(float(t.k[i][w].min()))
    rec = np.array(rec)
    print(f"   runs of 0.3 s or more: smallest k from 1 s before to 0.5 s after the measured onset: quartiles {np.round(np.quantile(rec, [.25, .5, .75]), 3)}; under 0.7: {int((rec < 0.7).sum())}, under 0.55: {int((rec < 0.55).sum())} of {len(rec)}; rear grip x k at the median: {2.0 * np.median(rec):.2f}")

print("\nP2. objective on the fit sample (score loss): V1's saved fit against Y4's starts")
v1 = {}
for line in (y4.COMMITTEE / "r2" / "z3" / "fits.jsonl").read_text().splitlines():
    r = json.loads(line)
    if r["fit"].startswith("V1/") and r["fit"].endswith("/814"):
        v1.setdefault(r["fit"], []).append(r["rmse"])
mine = {}
for line in (HERE / "fits.jsonl").read_text().splitlines():
    r = json.loads(line)
    mine.setdefault((r["arm"], r["rotation"]), []).append(r)
for k in ROT:
    base = min(v1[f"V1/r{k}/814"])
    for a in ("Y4-ii", "Y4-i"):
        g = sorted(mine[(a, k)], key=lambda r: r["rmse"])
        low = [r for r in g if r["start_theta"][2] == 0.04]; high = [r for r in g if r["start_theta"][2] == 0.12]
        print(f"   r{k} {a}: V1 {base:.4f}; selected {g[0]['rmse']:.4f} ({100 * (g[0]['rmse'] / base - 1):+.1f}%), s0 {g[0]['values']['s0']:.3f}; starts from s0 0.12 end at s0 {min(r['values']['s0'] for r in high):.3f} to {max(r['values']['s0'] for r in high):.3f}, objective {min(r['rmse'] for r in high):.3f} to {max(r['rmse'] for r in high):.3f}; "
              f"from 0.04: s0 {min(r['values']['s0'] for r in low):.3f} to {max(r['values']['s0'] for r in low):.3f}, objective {min(r['rmse'] for r in low):.3f} to {max(r['rmse'] for r in low):.3f}; starts above V1's objective: {sum(r['rmse'] > base for r in g)} of 8")

print("\nP3. the kill's gain with a bootstrap over the 27 dates (2,000 resamples, rng 4): gripping turns, live fixes, calibration (ii)'s slip over +2%")
dates = np.array(sorted(meta.date.unique())); di = meta.date.map({d: i for i, d in enumerate(dates)}).to_numpy()
num = {a: np.zeros(len(dates)) for a in T}; den = np.zeros(len(dates))
for i in np.flatnonzero((meta.group == "gripping").to_numpy()):
    m = T["Y4-ii"].live[i] & (T["Y4-ii"].slip[i] > 0.02)
    if not m.any():
        continue
    gyro = TURN[ids[i]].yaw[m]
    den[di[i]] += float(gyro @ gyro)
    for a in T:
        num[a][di[i]] += float(T[a].pred[i][m] @ gyro)
draws = np.random.default_rng(4).integers(0, len(dates), size=(2000, len(dates)))
boot = {a: num[a][draws].sum(axis=1) / den[draws].sum(axis=1) for a in T}
for a in T:
    lo, hi = np.percentile(boot[a], [2.5, 97.5])
    line = f"   {a}: gain {num[a].sum() / den.sum():.4f} ({lo:.4f} to {hi:.4f}); resamples below 0.95: {100 * (boot[a] < 0.95).mean():.1f}%"
    if a != "V1":
        dlo, dhi = np.percentile(boot[a] - boot["V1"], [2.5, 97.5])
        line += f"; minus V1 {num[a].sum() / den.sum() - num['V1'].sum() / den.sum():+.4f} ({dlo:+.4f} to {dhi:+.4f})"
    print(line)
print("   per-date gain, Y4-ii: dates below 0.95:", int((num["Y4-ii"] / den < 0.95).sum()), "of", len(dates), "| V1:", int((num["V1"] / den < 0.95).sum()))

print("\nP4. V1's extremes on its fit frames, from the saved round-2 evaluations (r2/z3/eval/V1_r{k}_814.pkl, 'train'), gripping / sliding")
out = {}
n = {"gripping": 0, "sliding": 0}
for k in ROT:
    tr = pd.read_pickle(y4.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")["train"]
    g = W.group.loc[tr.window_id].to_numpy()
    for grp in n:
        n[grp] += int((g == grp).sum())
    for col in [c_ for c_ in tr if c_.startswith("extreme")]:
        o = out.setdefault(col, {"gripping": 0, "sliding": 0})
        for grp in o:
            o[grp] += int(tr[col].to_numpy()[g == grp].sum())
    print(f"   r{k}: nonfinite {int(tr.nonfinite.sum())}, turns {len(tr)}")
print("   turns", n, "|", out)
