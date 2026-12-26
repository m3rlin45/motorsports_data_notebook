
"""m4-numerics, round 4. Read-only: rear wheel slip from engine rpm and gear against GPS speed, around the start of the
measured slides, with a base rate from gripping turns. slip = (rpm / speed) / (that date's median rpm / speed in the same gear
on gripping fixes with throttle under 0.3 and no braking) - 1. Fixes within 0.3 s of a gear change are left out."""
from pathlib import Path
import zlib
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()

def ratio(wid):
    t, e = dev.turn[wid], ex.loc[wid]
    if e.rpm is None or e.gear is None:
        return None
    gear = np.round(e.gear)
    ok = np.isfinite(e.rpm) & np.isfinite(gear) & (gear >= 1) & (t.speed > 8) & (e.rpm > 1500)
    change = np.concatenate([[False], np.diff(gear) != 0])
    for i in np.nonzero(change)[0]:
        ok[max(0, i - 8):i + 9] = False
    return np.where(ok, e.rpm / t.speed, np.nan), gear, ok

# per date and gear: reference ratio from gripping fixes at light throttle
ref = {}
store = {}
for wid in dev.index:
    r = ratio(wid)
    if r is None:
        continue
    store[wid] = r
    if w.group[wid] != "gripping":
        continue
    e = ex.loc[wid]; rho, gear, ok = r
    m = ok & (e.throttle < 0.3) & (e.brake < 1) & (np.abs(e.long_g) < 0.15)
    for gval in np.unique(gear[m]):
        ref.setdefault((dev.date[wid], int(gval)), []).extend(rho[m & (gear == gval)].tolist())
ref = {k: float(np.median(v)) for k, v in ref.items() if len(v) >= 50}
print("reference ratios:", len(ref), "date-gear cells; example", list(ref.items())[:4])

def slip(wid):
    rho, gear, ok = store[wid]
    base = np.array([ref.get((dev.date[wid], int(g)), np.nan) if np.isfinite(g) else np.nan for g in gear])
    return rho / base - 1

def run_bounds(t):
    counter = (np.abs(t.steer) > 20) & (np.abs(t.yaw) > 8) & (np.sign(t.steer) != np.sign(t.yaw))
    best = run = 0; end = -1
    for i, f in enumerate(counter):
        run = run + 1 if f else 0
        if run > best:
            best, end = run, i
    return end - best + 1, end

edges = [-3, -2, -1.5, -1, -0.5, 0, 0.5, 1, 2]
rows = []
for wid in w.index[w.group == "sliding"]:
    if wid not in store:
        continue
    t, e = dev.turn[wid], ex.loc[wid]; a, b = run_bounds(t); s = slip(wid); rel = t.t - t.t[a]
    row = dict(window_id=wid, run_s=(b - a + 1) * 0.04)
    for i in range(len(edges) - 1):
        m = (rel >= edges[i]) & (rel < edges[i + 1])
        row[f"slip_{edges[i]}"] = float(np.nanmax(s[m])) if np.isfinite(s[m]).any() else np.nan
        row[f"thr_{edges[i]}"] = float(np.nanmean(e.throttle[m])) if m.any() else np.nan
        row[f"brk_{edges[i]}"] = float(np.nanmean(e.brake[m])) if m.any() else np.nan
        row[f"lat_{edges[i]}"] = float(np.nanmean(np.abs(e.lat_g[m]))) if m.any() else np.nan
        row[f"lon_{edges[i]}"] = float(np.nanmean(e.long_g[m])) if m.any() else np.nan
    pre = (rel >= -1.0) & (rel < 0.2)
    row["slip_pre"] = float(np.nanmax(s[pre])) if np.isfinite(s[pre]).any() else np.nan
    row["thr_pre"] = float(np.nanmax(e.throttle[pre])) if pre.any() else np.nan
    row["brk_pre"] = float(np.nanmax(e.brake[pre])) if pre.any() else np.nan
    rows.append(row)
s = pd.DataFrame(rows)
print("\nF1. sliding turns with rpm and gear:", len(s), "of", int((w.group == "sliding").sum()))
print("   by time relative to the start of the opposing run: median of the largest wheel slip in the bin, share above 5% and 10%, mean throttle, mean brake bar, mean |lat g|, mean long g")
for i in range(len(edges) - 1):
    c = s[f"slip_{edges[i]}"]
    print(f"   {edges[i]:>5} to {edges[i+1]:<4}: slip median {c.median():+.3f}, over 5%: {100 * (c > 0.05).mean():.0f}%, over 10%: {100 * (c > 0.10).mean():.0f}%, throttle {s[f'thr_{edges[i]}'].mean():.2f}, brake {s[f'brk_{edges[i]}'].mean():.1f}, lat {s[f'lat_{edges[i]}'].mean():.2f}, long {s[f'lon_{edges[i]}'].mean():+.2f} (n {c.notna().sum()})")
for name, m in (("runs of 0.3 s or more", s.run_s >= 0.3), ("runs of 0.12 to 0.3 s", s.run_s < 0.3)):
    d = s[m]
    print(f"   {name}: {len(d)}; largest slip in the second before the run: median {d.slip_pre.median():+.3f}; over 5%: {100 * (d.slip_pre > 0.05).mean():.0f}%; over 10%: {100 * (d.slip_pre > 0.10).mean():.0f}%; brake above 5 bar in that second: {100 * (d.brk_pre > 5).mean():.0f}%; throttle above 0.5: {100 * (d.thr_pre > 0.5).mean():.0f}%")
# base rate: gripping near-limit and direction-change turns: largest slip in any 1.2 s stretch = just the window maximum, and per-fix shares at throttle
tot = np.zeros(4); win = []
for wid in w.index[(w.group == "gripping") & w.kind.isin(["near limit", "direction change"])]:
    if wid not in store:
        continue
    e = ex.loc[wid]; sl = slip(wid); m = np.isfinite(sl) & (e.throttle > 0.3) & (np.abs(e.lat_g) > 0.8)
    tot += [m.sum(), (sl[m] > 0.05).sum(), (sl[m] > 0.10).sum(), 0]
    # the largest slip in a random 1.2 s stretch of the window
    n = len(sl)
    if n > 40:
        a = np.random.default_rng(zlib.crc32(wid.encode())).integers(0, n - 30)
        seg = sl[a:a + 30]
        win.append(float(np.nanmax(seg)) if np.isfinite(seg).any() else np.nan)
win = pd.Series(win)
print(f"\nF2. base rate, gripping near-limit and direction-change turns: fixes on throttle above 0.3 and over 0.8 lateral g: {int(tot[0])}; slip over 5%: {100 * tot[1] / tot[0]:.1f}%; over 10%: {100 * tot[2] / tot[0]:.1f}%")
print(f"   largest slip in a random 1.2 s stretch: median {win.median():+.3f}; over 5%: {100 * (win > 0.05).mean():.0f}%; over 10%: {100 * (win > 0.10).mean():.0f}% (n {win.notna().sum()})")
