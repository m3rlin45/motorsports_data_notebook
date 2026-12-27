"""Y2 items 4 to 6 and the two wheel-slip kills: driven-wheel slip around the onset of a slide, on one definition, two
calibrations; the reconciliation of numerics's and physics's figures; order of slip and onset; zero check and the difference of
the gear constant between sessions. Definitions: header_frozen.md. No classifier, no model.
    uv run --no-sync python s3_slip.py [--debug]"""
import argparse
import json
import sys
import time
import warnings
import zlib
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y2lib as L

warnings.simplefilter("ignore")
ap = argparse.ArgumentParser(); ap.add_argument("--debug", action="store_true")
DEBUG = ap.parse_args().debug
ids = [x.strip() for x in open(HERE / "dbg_ids.txt")] if DEBUG else None
pd.set_option("display.width", 320); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
t0 = time.monotonic()
W = L.load(ids); B = L.build(W)
MINF = 20 if DEBUG else 500
ALL_DATES = sorted({a.date for a in W}); MULT, DATE_CODE = L.date_draws(ALL_DATES)
KI = {k: L.ratio_i(W, L.fit_dates(W, k), MINF) for k in (1, 2, 3)}
KS = L.ratio_by_session(W)
SLIP = {"i": [L.slip_i(a, KI[a.rot]) for a in W], "ii": [L.slip_ii(a, KS) for a in W], "i pooled": [L.slip_i(a, KI[a.rot], pooled=True) for a in W]}
RESULT = {}
print(f"windows {len(W)}, flagged {len(B.flag)}, long {sum(o.long for o in B.flag)}; loaded in {time.monotonic() - t0:.0f} s", flush=True)


def show(title, table):
    print("\n== " + title)
    if DEBUG:
        t = table if isinstance(table, pd.DataFrame) else pd.DataFrame(table)
        print("   (debug: numbers withheld) shape", t.shape, "| finite cells", int(np.isfinite(t.select_dtypes("number").to_numpy(float)).sum()))
    else:
        print(table.to_string() if isinstance(table, (pd.DataFrame, pd.Series)) else table)


def say(*a):
    if DEBUG:
        print("   (debug: line withheld)")
    else:
        print(*a)


# ---------------------------------------------------------------- the authors' own ratios
def steady(gear, q):
    s = np.ones(len(gear), bool)
    for k in range(1, q + 1):
        s[k:] &= gear[k:] == gear[:-k]; s[:-k] &= gear[:-k] == gear[k:]
    return s


acc = {}
for a in W:
    if a.group == "gripping":
        m = a.valid & (a.thr < 0.3) & (a.brk < 1) & (np.abs(a.lon) < 0.15)
        for g in np.unique(a.gear[m]):
            acc.setdefault((a.date, int(g)), []).append(a.rps[m & (a.gear == g)])
REF_NUM = {k: float(np.median(np.concatenate(v))) for k, v in acc.items() if len(np.concatenate(v)) >= 50}
acc = {}
for a in W:
    m = steady(a.gear, 12) & (a.gear >= 1) & (np.abs(a.lat) < 0.7) & (np.abs(a.lon) < 0.15) & (a.speed > 10) & np.isfinite(a.rpm)
    for g in np.unique(a.gear[m]):
        acc.setdefault((a.sid, int(g)), []).append((a.rpm / a.speed)[m & (a.gear == g)])
REF_PHYS = {k: float(np.median(np.concatenate(v))) for k, v in acc.items() if len(np.concatenate(v)) >= 50}
SLIP["numerics"] = [a.rps / np.array([REF_NUM.get((a.date, int(g)), np.nan) if np.isfinite(g) else np.nan for g in a.gear]) - 1 for a in W]
SLIP["physics"] = [np.where(steady(a.gear, 7), a.rpm / (np.array([REF_PHYS.get((a.sid, int(g)), np.nan) if np.isfinite(g) else np.nan for g in a.gear]) * np.maximum(a.speed, 8)) - 1, np.nan) for a in W]

# ---------------------------------------------------------------- flagged turns and their bases
FL = []
for o in B.flag:
    a = W[o.i]
    base = [(j, mo) for j, m, mo, at, near in L.passes(W, B, o.i, o.on, o.on) if at and not near]
    FL.append(dict(o=o, i=o.i, on=o.on, i0=o.i0, long=o.long, date=a.date, rot=a.rot, base=base))
order = [i for k in (1, 2, 3) for i, a in enumerate(W) if a.rot == k]      # the order of physics's table
rank = {i: n for n, i in enumerate(order)}
st = np.array([[W[i].x[0], W[i].y[0]] for i in order]); en = np.array([[W[i].x[-1], W[i].y[-1]] for i in order])
circ = np.array([W[i].circuit for i in order]); norun = np.array([W[i].best == 0 for i in order])
rng = np.random.default_rng(0)
for f in sorted(FL, key=lambda f: rank[f["i"]]):
    q = rank[f["i"]]; a = W[f["i"]]; ox, oy = a.x[f["on"]], a.y[f["on"]]
    cand = np.flatnonzero((circ == circ[q]) & norun & (np.hypot(*(st - st[q]).T) < 25) & (np.hypot(*(en - en[q]).T) < 25))
    rng.shuffle(cand)
    got = []
    for c in cand:
        b = W[order[c]]; dist = np.hypot(b.x - ox, b.y - oy); m = int(np.argmin(dist))
        if dist[m] > 6 or np.sign(np.mean(b.yaw[max(0, m - 12):m + 1])) != f["o"].s:
            continue
        got.append((order[c], m))
        if len(got) == 8:
            break
    f["base_phys"] = got
say("flagged turns with a same-place base (item 2's rule at the onset place):", sum(bool(f["base"]) for f in FL), "of", len(FL), "| base passes", sum(len(f["base"]) for f in FL),
    "| physics's base:", sum(bool(f["base_phys"]) for f in FL), "turns,", sum(len(f["base_phys"]) for f in FL), "passes")


def pre_on(slip, i, on):
    return L.nmax(slip[i][max(0, on - 12):on + 1])


def pre_run(slip, i, i0):
    a = W[i]; rel = a.t - a.t[i0]
    return L.nmax(slip[i][(rel >= -1.0) & (rel < 0.2)])


def shares(v, unknown_counts=False):
    v = np.asarray(v, float); known = np.isfinite(v)
    den = len(v) if unknown_counts else known.sum()
    out = {f"over {p}%": 100 * float((v[known] > p / 100).sum()) / den if den else np.nan for p in (5, 8, 10)}
    out.update(n=len(v), known=100 * float(known.mean()) if len(v) else np.nan, median=100 * float(np.median(v[known])) if known.any() else np.nan)
    return out


def per_ref(lists):
    """Mean over reference turns of the share of the turn's own base passes above each threshold (passes with slip known)."""
    out = {}
    for p in (5, 8, 10):
        vals = [float(np.mean(np.asarray(v)[np.isfinite(v)] > p / 100)) for v in lists if np.isfinite(v).any()]
        out[f"over {p}%"] = 100 * float(np.mean(vals)) if vals else np.nan
    allv = np.concatenate([np.asarray(v, float) for v in lists]) if lists else np.zeros(0)
    out.update(n=len(allv), known=100 * float(np.isfinite(allv).mean()) if len(allv) else np.nan, median=100 * float(np.nanmedian(allv)) if np.isfinite(allv).any() else np.nan)
    return out


# ---------------------------------------------------------------- item 4: one definition, three thresholds
def boot_share(vals, dates, p):
    vals = np.asarray(vals, float); code = np.array([DATE_CODE[d] for d in dates]); k = np.isfinite(vals)
    hit = (vals > p / 100) & k
    v = [np.sum(MULT[b][code] * hit) / max(np.sum(MULT[b][code] * k), 1e-12) for b in range(len(MULT))]
    return L.interval(100 * np.array(v))


rows = []
for cal in ("i", "ii", "i pooled"):
    S = SLIP[cal]
    for name, sel in (("runs of 0.3 s or more", True), ("runs of 0.12 to 0.3 s", False)):
        fl = [f for f in FL if f["long"] == sel]
        v = [pre_on(S, f["i"], f["on"]) for f in fl]
        r = dict(calibration=cal, group=name, **shares(v))
        for p in (5, 8, 10):
            lo, hi = boot_share(v, [f["date"] for f in fl], p); r[f"over {p}% interval"] = f"{lo:.0f} to {hi:.0f}"
        rows.append(r)
        for bname, keep in (("same place, any date", lambda f, j: True), ("same place, same check group", lambda f, j: W[j].rot == f["rot"]), ("same place, same day", lambda f, j: W[j].date == f["date"])):
            lists = [[pre_on(S, j, m) for j, m in f["base"] if keep(f, j)] for f in fl]
            lists = [np.array(v_) for v_ in lists if len(v_)]
            rows.append(dict(calibration=cal, group=f"  gripping passes of their places: {bname} (mean over turns)", **per_ref(lists), turns_with_base=len(lists)))
            if bname == "same place, any date":
                rows.append(dict(calibration=cal, group=f"  the same, pooled over passes", **shares(np.concatenate(lists) if lists else [])))
T4 = pd.DataFrame(rows)
show("Item 4. Largest driven-wheel slip in the half second before onset (13 fixes ending at onset): share of turns above 5, 8, 10% (of turns with slip known)", T4.round(1))
RESULT["item4"] = T4.to_dict("records")


# ---------------------------------------------------------------- the kills
def strat_auc(fl, value, base_value, keep):
    """Mean over turns of the share of the turn's own base passes with a lower value (ties half). Returns point, draws, turns."""
    per, dates = [], []
    for f in fl:
        v = value(f)
        b = np.array([base_value(f, j, m) for j, m in f["base"] if keep(f, j)], float)
        b = b[np.isfinite(b)]
        if np.isfinite(v) and len(b):
            per.append(float(np.mean((v > b) + 0.5 * (v == b)))); dates.append(DATE_CODE[f["date"]])
    per, dates = np.array(per), np.array(dates, int)
    if not len(per):
        return np.nan, np.full(len(MULT), np.nan), 0
    draws = np.array([np.sum(MULT[b][dates] * per) / max(np.sum(MULT[b][dates]), 1e-12) for b in range(len(MULT))])
    return float(per.mean()), draws, len(per)


def pooled_auc(fl, value, base_value, keep):
    v = np.array([value(f) for f in fl], float); v = v[np.isfinite(v)]
    seen, b = set(), []
    for f in fl:
        for j, m in f["base"]:
            if keep(f, j) and (j, m // 13) not in seen:
                seen.add((j, m // 13)); b.append(base_value(f, j, m))
    b = np.array(b, float); b = np.sort(b[np.isfinite(b)])
    if not len(v) or not len(b):
        return np.nan
    lo, hi = np.searchsorted(b, v, "left"), np.searchsorted(b, v, "right")
    return float(np.mean(lo + 0.5 * (hi - lo)) / len(b))


LONG = [f for f in FL if f["long"]]
kill = []
for cal in ("ii", "i"):
    S = SLIP[cal]
    val = lambda f, S=S: pre_on(S, f["i"], f["on"]); bval = lambda f, j, m, S=S: pre_on(S, j, m)
    a, d, n = strat_auc(LONG, val, bval, lambda f, j: W[j].date == f["date"])
    kill.append(dict(kill="numerics: slip, same place, same day", calibration=cal, turns=n, auc=a, lo=L.interval(d)[0], hi=L.interval(d)[1],
                     pooled_auc=pooled_auc(LONG, val, bval, lambda f, j: W[j].date == f["date"]), fires="yes" if a < 0.75 else "no", judged=cal == "ii"))
for cal in ("i", "ii"):
    S = SLIP[cal]
    keep = lambda f, j: W[j].rot == f["rot"]
    # both areas on the same turns and passes: slip known
    val = lambda f, S=S: pre_on(S, f["i"], f["on"]); bval = lambda f, j, m, S=S: pre_on(S, j, m)
    sval = lambda f, S=S: W[f["i"]].speed[f["on"]] if np.isfinite(pre_on(S, f["i"], f["on"])) else np.nan
    sbval = lambda f, j, m, S=S: W[j].speed[m] if np.isfinite(pre_on(S, j, m)) else np.nan
    a, d, n = strat_auc(LONG, val, bval, keep)
    a2, d2, n2 = strat_auc(LONG, sval, sbval, keep)
    v = np.array([val(f) for f in LONG], float); codes = [f["date"] for f in LONG]
    lists = [np.array([bval(f, j, m) for j, m in f["base"] if keep(f, j)], float) for f in LONG]
    lists = [x for x in lists if len(x)]
    share, base_share = shares(v)["over 8%"], per_ref(lists)["over 8%"]
    limb1 = share < 2 * base_share; limb2 = a <= a2
    kill.append(dict(kill="physics: share above 8% against twice the base (same place, same check group)", calibration=cal, turns=int(np.isfinite(v).sum()), slides=share, base=base_share,
                     ratio=share / base_share if base_share else np.inf, fires="yes" if limb1 else "no", judged=cal == "i"))
    kill.append(dict(kill="physics: area for slip against area for speed at the same place", calibration=cal, turns=n, auc=a, lo=L.interval(d)[0], hi=L.interval(d)[1], auc_speed=a2,
                     difference=a - a2, diff_lo=L.interval(d - d2)[0], diff_hi=L.interval(d - d2)[1], fires="yes" if limb2 else "no", judged=cal == "i"))
    kill.append(dict(kill="physics: either limb", calibration=cal, fires="yes" if (limb1 or limb2) else "no", judged=cal == "i"))
KT = pd.DataFrame(kill)
show("Wheel-slip kills (largest slip in the half second before onset, runs of 0.3 s or more)", KT.round(3))
RESULT["kills"] = KT.to_dict("records")
# the same areas for the short runs and for other-date bases (context, not a kill)
ctx = []
for cal in ("ii", "i"):
    S = SLIP[cal]
    val = lambda f, S=S: pre_on(S, f["i"], f["on"]); bval = lambda f, j, m, S=S: pre_on(S, j, m)
    for name, fl in (("runs of 0.3 s or more", LONG), ("runs of 0.12 to 0.3 s", [f for f in FL if not f["long"]])):
        for bname, keep in (("same day", lambda f, j: W[j].date == f["date"]), ("same check group", lambda f, j: W[j].rot == f["rot"]), ("any date", lambda f, j: True), ("other dates", lambda f, j: W[j].date != f["date"])):
            a, d, n = strat_auc(fl, val, bval, keep)
            ctx.append(dict(calibration=cal, turns=name, base=bname, n=n, auc_slip=a, lo=L.interval(d)[0], hi=L.interval(d)[1],
                            auc_speed=strat_auc(fl, lambda f: W[f["i"]].speed[f["on"]], lambda f, j, m: W[j].speed[m], keep)[0],
                            auc_throttle=strat_auc(fl, lambda f: float(np.mean(W[f["i"]].thr[max(0, f["on"] - 12):f["on"] + 1])), lambda f, j, m: float(np.mean(W[j].thr[max(0, m - 12):m + 1])), keep)[0]))
CT = pd.DataFrame(ctx)
show("Context: within-place area under the curve of slip, speed at the place and mean throttle of the half second, by base", CT.round(3))
RESULT["auc_context"] = CT.to_dict("records")

# ---------------------------------------------------------------- reconciliation ladder
lad = []
SN, SP = SLIP["numerics"], SLIP["physics"]
slid = [f for f in FL]
grip_nd = [i for i, a in enumerate(W) if a.group == "gripping" and a.kind in ("near limit", "direction change")]
rnd = {}
for i in grip_nd:
    a = W[i]
    if a.n > 40:
        rnd[i] = int(np.random.default_rng(zlib.crc32(a.wid.encode())).integers(0, a.n - 30))


def lrow(step, slide_val, base_vals, unknown_counts, base_is_lists=False):
    r = dict(step=step)
    for name, sel in (("long", True), ("short", False)):
        s = shares([slide_val(f) for f in FL if f["long"] == sel], unknown_counts)
        r.update({f"{name} >{p}%": s[f"over {p}%"] for p in (5, 8, 10)}); r[f"{name} known"] = s["known"]
    b = base_vals()
    s = shares(b, unknown_counts)
    r.update({f"base >{p}%": s[f"over {p}%"] for p in (5, 8, 10)}); r["base passes"] = s["n"]
    return r


lad.append(lrow("1 numerics's own: second before the run (-1.0 to +0.2 s), ratio per date and gear at light throttle, base a random 1.2 s of gripping near-limit and direction-change turns, unknown counted as not above",
                lambda f: pre_run(SN, f["i"], f["i0"]), lambda: [L.nmax(SN[i][a0:a0 + 30]) for i, a0 in rnd.items()], True))
lad.append(lrow("2 as 1, shares of turns with slip known", lambda f: pre_run(SN, f["i"], f["i0"]), lambda: [L.nmax(SN[i][a0:a0 + 30]) for i, a0 in rnd.items()], False))
lad.append(lrow("3 window: half second before onset (base: the first 0.52 s of the same random stretch)", lambda f: pre_on(SN, f["i"], f["on"]), lambda: [L.nmax(SN[i][a0:a0 + 13]) for i, a0 in rnd.items()], False))
lad.append(lrow("4 base: gripping passes of the long runs' places, any date (pooled over passes)", lambda f: pre_on(SN, f["i"], f["on"]), lambda: [pre_on(SN, j, m) for f in LONG for j, m in f["base"]], False))
lad.append(lrow("5 ratio: physics's (per session and gear, steady low-g fixes)", lambda f: pre_on(SP, f["i"], f["on"]), lambda: [pre_on(SP, j, m) for f in LONG for j, m in f["base"]], False))
lad.append(lrow("6 base: physics's (up to eight passes of the same corner with no opposite-lock run) = physics's own", lambda f: pre_on(SP, f["i"], f["on"]) if f["base_phys"] else np.nan,
                lambda: [pre_on(SP, j, m) for f in LONG for j, m in f["base_phys"]], False))
lad.append(lrow("7 as 4 with calibration (ii)", lambda f: pre_on(SLIP["ii"], f["i"], f["on"]), lambda: [pre_on(SLIP["ii"], j, m) for f in LONG for j, m in f["base"]], False))
lad.append(lrow("8 as 4 with calibration (i)", lambda f: pre_on(SLIP["i"], f["i"], f["on"]), lambda: [pre_on(SLIP["i"], j, m) for f in LONG for j, m in f["base"]], False))
LT = pd.DataFrame(lad).set_index("step")
show("Reconciliation ladder (shares in %; 'base' in steps 4 to 8 belongs to the runs of 0.3 s or more)", LT.round(1).T)
RESULT["ladder"] = LT.reset_index().to_dict("records")

# ---------------------------------------------------------------- item 5: order of slip and onset
REL = np.arange(-25, 13); BIN = np.floor((REL + 25) / 2.5).astype(int)      # 15 bins of 0.1 s from -1.0 s


def profile(S, i, on):
    out = np.full(15, np.nan); a = W[i]; idx = on + REL; ok = (idx >= 0) & (idx < a.n)
    v = np.full(len(REL), np.nan); v[ok] = S[i][idx[ok]]
    for b in range(15):
        x = v[BIN == b]; x = x[np.isfinite(x)]
        if len(x):
            out[b] = x.mean()
    return out, v


def cross(v, th):
    k = np.flatnonzero(np.isfinite(v) & (v > th))
    if not np.isfinite(v).any():
        return "unknown"
    if not len(k):
        return "never"
    r = REL[k[0]]
    return "before -0.25 s" if r <= -7 else ("within 0.25 s of onset" if r <= 6 else "after +0.25 s")


prof = {}
edges = [f"{-1.0 + 0.1 * b:+.1f}" for b in range(15)]
for cal in ("ii", "i"):
    S = SLIP[cal]
    for name, sel in (("long", True), ("short", False)):
        fl = [f for f in FL if f["long"] == sel]
        P = np.array([profile(S, f["i"], f["on"])[0] for f in fl])
        prof[f"{name}, slip median % ({cal})"] = 100 * np.nanmedian(P, axis=0)
        if cal == "ii":
            prof[f"{name}, share above 5% ({cal})"] = 100 * np.nanmean(np.where(np.isfinite(P), P > 0.05, np.nan), axis=0)
            prof[f"{name}, turns with slip known"] = np.isfinite(P).sum(axis=0)
            ref = np.nanmean(P[:, :2], axis=1, keepdims=True)
            prof[f"{name}, slip minus the turn's own level at -1.0 to -0.8 s, median %"] = 100 * np.nanmedian(P - ref, axis=0)
            PB = np.array([np.nanmedian(np.array([profile(S, j, m)[0] for j, m in f["base"]]), axis=0) for f in fl if f["base"]])
            prof[f"{name}: gripping passes of the same places, slip median % ({cal})"] = 100 * np.nanmedian(PB, axis=0)
            TH = np.array([[np.nanmean(np.where((f["on"] + REL >= 0) & (f["on"] + REL < W[f["i"]].n), W[f["i"]].thr[np.clip(f["on"] + REL, 0, W[f["i"]].n - 1)], np.nan)[BIN == b]) for b in range(15)] for f in fl])
            prof[f"{name}, throttle median"] = np.nanmedian(TH, axis=0)
PT = pd.DataFrame(prof, index=edges).T
show("Item 5. By 0.1 s step from 1 s before onset to 0.5 s after (column: start of the step, s from onset)", PT.round(2))
RESULT["profile"] = PT.reset_index().to_dict("records")
cr = []
for cal in ("ii", "i"):
    S = SLIP[cal]
    for th in (0.05, 0.08):
        for name, sel in (("long", True), ("short", False)):
            fl = [f for f in FL if f["long"] == sel]
            c = pd.Series([cross(profile(S, f["i"], f["on"])[1], th) for f in fl]).value_counts(normalize=True)
            bl = [pd.Series([cross(profile(S, j, m)[1], th) for j, m in f["base"]]).value_counts(normalize=True) for f in fl if f["base"]]
            bm = pd.DataFrame(bl).fillna(0).mean()
            for k in ("before -0.25 s", "within 0.25 s of onset", "after +0.25 s", "never", "unknown"):
                cr.append(dict(calibration=cal, threshold=f"{100 * th:.0f}%", turns=name, first_above=k, share=100 * float(c.get(k, 0)), same_place_gripping=100 * float(bm.get(k, 0))))
CR = pd.DataFrame(cr)
show("Item 5. When slip first passes the threshold, between 1 s before onset and 0.5 s after (% of turns; base: mean over turns of their same-place gripping passes)",
     CR.pivot_table(index=["calibration", "threshold", "first_above"], columns="turns", values=["share", "same_place_gripping"], sort=False).round(1))
RESULT["crossing"] = CR.to_dict("records")
# the label's resolution: onset recomputed with the accelerometer in place of GPS lateral g
dd = np.array([L.onset(W[f["i"]], W[f["i"]].lat_acc).on - f["on"] for f in FL]) * L.DT
dl = np.array([L.onset(W[f["i"]], W[f["i"]].lat_acc).on - f["on"] for f in LONG]) * L.DT
say("\nLabel resolution: onset with the accelerometer's lateral g minus onset with GPS lateral g (s). All flagged: quantiles 5/25/50/75/95 %", np.quantile(dd, [.05, .25, .5, .75, .95]).round(2).tolist(),
    "| within 0.12 s:", round(100 * float(np.mean(np.abs(dd) <= 0.121))), "% | within 0.25 s:", round(100 * float(np.mean(np.abs(dd) <= 0.25))), "% | runs of 0.3 s or more: quantiles", np.quantile(dl, [.05, .25, .5, .75, .95]).round(2).tolist(),
    "| within 0.25 s:", round(100 * float(np.mean(np.abs(dl) <= 0.25))), "%")
RESULT["label_resolution"] = dict(all=np.quantile(dd, [.05, .25, .5, .75, .95]).tolist(), long=np.quantile(dl, [.05, .25, .5, .75, .95]).tolist(), within_025_all=float(np.mean(np.abs(dd) <= 0.25)), within_025_long=float(np.mean(np.abs(dl) <= 0.25)))
lead = np.array([(W[f["i"]].t[f["i0"]] - W[f["i"]].t[f["on"]]) for f in LONG])
say("Runs of 0.3 s or more: onset to the start of the opposite lock (s), quartiles", np.quantile(lead, [.25, .5, .75]).round(2).tolist(), "| onset under 0.84 s into the window (no usable lead-in):", int(sum(f["on"] - 8 < L.MIN_HIST for f in LONG)))

# ---------------------------------------------------------------- item 6: zero check and the difference between sessions
sess = {}
for i, a in enumerate(W):
    sess.setdefault(a.sid, []).append(i)
K0, K1 = L.ratio_by_session(W, part=0), L.ratio_by_session(W, part=1)
zr = []
for sid, idx in sess.items():
    a0 = W[idx[0]]
    r = dict(sid=sid, date=a0.date, period=a0.period, circuit=a0.circuit, rot=a0.rot, cal_fixes=int(sum(W[i].cal.sum() for i in idx)))
    for cal in ("i", "i pooled", "ii"):
        v = np.concatenate([SLIP[cal][i][W[i].cal] for i in idx]); v = v[np.isfinite(v)]
        r[f"zero {cal}"] = 100 * float(np.median(v)) if len(v) >= 50 else np.nan
    h = []
    for part, K in ((0, K0), (1, K1)):          # ratio from one half of the session's windows, zero read on the other half
        v = np.concatenate([L.slip_ii(W[i], K)[W[i].cal] for n, i in enumerate(idx) if n % 2 != part] or [np.zeros(0)]); v = v[np.isfinite(v)]
        if len(v) >= 50:
            h.append(100 * float(np.median(v)))
    r["zero ii split-half"] = float(np.mean(h)) if h else np.nan
    zr.append(r)
Z = pd.DataFrame(zr)
zs = []
for c in ("zero i", "zero i pooled", "zero ii", "zero ii split-half"):
    v = Z[c].dropna()
    zs.append(dict(calibration=c, sessions=len(v), median=v.median(), p5=v.quantile(.05), p95=v.quantile(.95), min=v.min(), max=v.max(), sd=v.std(), beyond_2=100 * float((v.abs() > 2).mean()), beyond_5=100 * float((v.abs() > 5).mean())))
ZS = pd.DataFrame(zs)
show("Item 6. Zero check per check session: median slip (%) on the session's light-throttle calibration fixes", ZS.round(2))
show("   the same by setup period (median over sessions, and the range)", Z.groupby("period")[["zero i", "zero i pooled", "zero ii split-half"]].agg(["median", "min", "max", "count"]).round(2))
Z.to_csv(HERE / ("zero_check_debug.csv" if DEBUG else "zero_check.csv"), index=False)
RESULT["zero"] = ZS.to_dict("records")
# difference of the constant between sessions
KA = L.ratio_by_session(W, min_fixes=200)
allK = L.ratio_i(W, set(ALL_DATES), MINF)
kr = []
for (sid, g), (k, n) in KA.items():
    a0 = W[sess[sid][0]]
    v = np.concatenate([W[i].rps[W[i].cal & (W[i].gear == g)] for i in sess[sid]])
    h0, h1 = K0.get((sid, g)), K1.get((sid, g))
    kr.append(dict(sid=sid, gear=g, date=a0.date, period=a0.period, circuit=a0.circuit, n=n, k=k, rel_period=100 * (k / allK[a0.period][g] - 1), rel_all=100 * (k / allK[None][g] - 1),
                   scatter_5_95=100 * float(np.quantile(v, .95) - np.quantile(v, .05)) / k, half=100 * (h0[0] - h1[0]) / k / 2 if h0 and h1 else np.nan))
KR = pd.DataFrame(kr)
if len(KR):
    KR["date_mean"] = KR.groupby(["date", "gear"]).rel_period.transform("mean"); KR["n_in_date"] = KR.groupby(["date", "gear"]).rel_period.transform("size")
    within = KR[KR.n_in_date >= 2]
    bs = dict(cells=len(KR), sessions=KR.sid.nunique(),
              sd_between_sessions_within_period=KR.rel_period.std(), p5=KR.rel_period.quantile(.05), p95=KR.rel_period.quantile(.95), min=KR.rel_period.min(), max=KR.rel_period.max(),
              sd_ignoring_period=KR.rel_all.std(), p5_ignoring_period=KR.rel_all.quantile(.05), p95_ignoring_period=KR.rel_all.quantile(.95),
              sd_between_dates=KR.groupby(["date", "gear"]).rel_period.mean().std(), sd_within_date=float(np.sqrt(((within.rel_period - within.date_mean) ** 2).sum() / max(len(within) - within.groupby(["date", "gear"]).ngroups, 1))),
              sd_split_half_noise=KR.half.std(), scatter_inside_session_gear_5_95_median=KR.scatter_5_95.median())
    show("Item 6. The gear constant (rpm over speed at light throttle) by session and gear, % from the period-and-gear median over all development dates", pd.Series(bs).round(2))
    show("   by period and gear: median over sessions of the session's rpm over speed", KR.groupby(["gear", "period"]).k.agg(["median", "count"]).round(2))
    show("   by gear: sd between sessions within period (%)", KR.groupby("gear").rel_period.agg(["std", "count"]).round(2))
    RESULT["between_sessions"] = bs
    KR.to_csv(HERE / ("gear_constant_debug.csv" if DEBUG else "gear_constant.csv"), index=False)
cov = {cal: 100 * float(np.mean(np.concatenate([np.isfinite(SLIP[cal][i]) for i in range(len(W))]))) for cal in ("i", "ii", "i pooled", "numerics", "physics")}
say("\nShare of fixes with slip known (%):", {k: round(v, 1) for k, v in cov.items()})
if not DEBUG:
    json.dump(RESULT, open(HERE / "results_slip.json", "w"), indent=1, default=lambda o: o.tolist() if hasattr(o, "tolist") else str(o))
print(f"\ndone in {time.monotonic() - t0:.0f} s")
