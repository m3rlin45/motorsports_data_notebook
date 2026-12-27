"""Y2 items 1 to 3: is the onset of a slide in the inputs? Classifier on causal lead-in features, held out by check group
(three rotations) and by circuit. Definitions: header_frozen.md. Run from the worktree:
    uv run --no-sync --with scikit-learn python s2_classify.py [--debug]
--debug: the 200 debugging turns only (rotation 1's fit frame); prints shapes and counts, no recall and no area under the curve."""
import argparse
import json
import sys
import time
import warnings
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y2lib as L

ap = argparse.ArgumentParser(); ap.add_argument("--debug", action="store_true"); ap.add_argument("--workers", type=int, default=4)
args = ap.parse_args()
DEBUG = args.debug
ids = [x.strip() for x in open(HERE / "dbg_ids.txt")] if DEBUG else None
t0 = time.monotonic()
W = L.load(ids)
B = L.build(W)
KS = L.ratio_by_session(W)
SII = [L.slip_ii(a, KS) for a in W]
ALL_DATES = sorted({a.date for a in W})
MULT, DATE_CODE = L.date_draws(ALL_DATES)
n_long = sum(o.long for o in B.flag); n_short = len(B.flag) - n_long
print(f"windows {len(W)}, dates {len(ALL_DATES)}, flagged {len(B.flag)}, runs of 0.3 s or more {n_long}, shorter {n_short}; loaded in {time.monotonic() - t0:.0f} s", flush=True)
if not DEBUG:
    assert (n_long, n_short, len(W), len(ALL_DATES)) == (136, 252, 7668, 27)

ARMS = {
    "TW (control: time in window only)": ["TW_"],
    "T0": ["T0_"],
    "T0 + throttle": ["T0_", "TH_"],
    "T0 + brake": ["T0_", "BR_"],
    "T0 + gear": ["T0_", "GE_"],
    "T1": ["T0_", "TH_", "BR_", "GE_"],
    "T0 + gear + rpm": ["T0_", "GE_", "RP_", "SLi_"],
    "T2": ["T0_", "TH_", "BR_", "GE_", "RP_", "SLi_"],
    "T2 (calibration ii)": ["T0_", "TH_", "BR_", "GE_", "RP_", "SLii_"],
    "TX (diagnostic: T2 + measured motion)": ["T0_", "TH_", "BR_", "GE_", "RP_", "SLi_", "TX_"],
}
TIERS = ["T0", "T1", "T2"]
GRID = [(4, 100), (4, 300), (8, 100), (8, 300)]


def make_set(which, off):
    """Positives (decision fix = onset - off) and their same-place passes."""
    pos, pairs = [], []
    for o in B.flag:
        if (which == "long") != o.long:
            continue
        a = W[o.i]; d = o.on - off
        usable = L.MIN_HIST <= d <= a.n - 1
        pos.append(dict(i=o.i, d=d, on=o.on, usable=usable))
        if not usable:
            continue
        for j, m, mo, at, near in L.passes(W, B, o.i, d, o.on):
            if not near and m >= L.MIN_HIST:
                pairs.append((o.i, d, j, m))
    neg = L.dedupe([(j, m) for _, _, j, m in pairs])
    return pos, neg, pairs


class Design:
    """Examples (positives then negatives), the pair anchors, features for every distinct anchor."""

    def __init__(self, which, off, by="rot"):
        self.which, self.off, self.by = which, off, by
        self.pos_all, neg, pairs = make_set(which, off)
        pos = [(p["i"], p["d"]) for p in self.pos_all if p["usable"]]
        anchors = list(dict.fromkeys(pos + neg + [(j, m) for _, _, j, m in pairs]))
        row = {a: k for k, a in enumerate(anchors)}
        F, HR, HG, HS = [], [], [], []
        for i, d in anchors:
            f, hr, hg, hs = L.features(W[i], d, SII[i])
            F.append(f); HR.append(hr); HG.append(hg); HS.append(hs)
        self.X = pd.DataFrame(F)
        self.HR, self.HG = np.array(HR), np.where(np.isfinite(np.array(HG)), np.array(HG), 0).astype(int).clip(0, 7)
        sii = L.slip_features(np.array(HS)); sii.columns = [c.replace("SL_", "SLii_") for c in sii.columns]
        self.X = pd.concat([self.X, sii], axis=1)
        self.win = np.array([i for i, _ in anchors]); self.fix = np.array([d for _, d in anchors])
        self.date = np.array([DATE_CODE[W[i].date] for i in self.win])
        self.rot = np.array([W[i].rot for i in self.win]); self.circuit = np.array([W[i].circuit for i in self.win])
        self.ex = np.array([row[a] for a in pos + neg])                   # example rows: positives first
        self.y = np.r_[np.ones(len(pos), int), np.zeros(len(neg), int)]
        self.pair_pos = np.array([row[(i, d)] for i, d, _, _ in pairs], int) if pairs else np.zeros(0, int)
        self.pair_neg = np.array([row[(j, m)] for _, _, j, m in pairs], int) if pairs else np.zeros(0, int)
        self.n_pos_all = len(self.pos_all)

    def group(self):
        return self.rot if self.by == "rot" else self.circuit

    def matrix(self, g):
        """Features with calibration (i) taken from the dates outside held-out group g."""
        dates = {a.date for a in W if (a.rot if self.by == "rot" else a.circuit) != g}
        K = L.ratio_i(W, dates, min_fixes=20 if DEBUG else 500)
        Kex = np.array([K[W[i].period] for i in self.win])
        si = L.slip_features(self.HR / np.take_along_axis(Kex, self.HG, axis=1) - 1); si.columns = [c.replace("SL_", "SLi_") for c in si.columns]
        return pd.concat([self.X, si], axis=1)


def auc(s_pos, s_neg):
    if not len(s_pos) or not len(s_neg):
        return np.nan, 0
    sn = np.sort(s_neg)
    lo, hi = np.searchsorted(sn, s_pos, "left"), np.searchsorted(sn, s_pos, "right")
    return float(np.mean(lo + 0.5 * (hi - lo)) / len(sn)), len(s_pos) * len(s_neg)


def learner(kind, cfg):
    if kind == "hgb":
        from sklearn.ensemble import HistGradientBoostingClassifier
        return HistGradientBoostingClassifier(max_leaf_nodes=cfg[0], max_iter=cfg[1], learning_rate=0.05, min_samples_leaf=20,
                                              l2_regularization=1.0, class_weight="balanced", early_stopping=False, random_state=L.SEED)
    from sklearn.impute import SimpleImputer
    from sklearn.linear_model import LogisticRegression
    from sklearn.pipeline import make_pipeline
    from sklearn.preprocessing import StandardScaler
    return make_pipeline(SimpleImputer(strategy="median", add_indicator=True), StandardScaler(), LogisticRegression(C=1.0, class_weight="balanced", max_iter=5000))


JOBS = {}


def job(key):
    """One arm, one held-out group: capacity by inner split of the training groups, then the fit on all of them."""
    name, cols, g, kind = JOBS[key]["spec"]
    D, y = JOBS[key]["design"], JOBS[key]["y"]
    ex = JOBS[key]["ex"]
    M = D.matrix(g)
    use = [c for c in M.columns if any(c.startswith(p) for p in cols)]
    Xall = M[use].to_numpy(float)
    grp = D.group()[ex]
    tr, te = grp != g, grp == g
    Xe = Xall[ex]
    out = dict(key=key, g=g, config=None, inner_auc=None, n_features=len(use))
    if y[tr].sum() == 0 or (y[tr] == 0).sum() == 0 or te.sum() == 0:
        return out
    inner = sorted(set(grp[tr].tolist()))
    best, oof_best = None, None
    grid = GRID if kind == "hgb" else [None]
    with warnings.catch_warnings():
        warnings.simplefilter("ignore")
        if kind == "hgb":
            for cfg in grid:
                oof = np.full(len(y), np.nan); num = den = 0.0
                for v in inner:
                    a, b = tr & (grp != v), tr & (grp == v)
                    if y[a].sum() == 0 or (y[a] == 0).sum() == 0 or b.sum() == 0:
                        continue
                    oof[b] = learner(kind, cfg).fit(Xe[a], y[a]).predict_proba(Xe[b])[:, 1]
                    val, pairs = auc(oof[b][y[b] == 1], oof[b][y[b] == 0])
                    if pairs:
                        num += val * pairs; den += pairs
                score = num / den if den else -1.0
                if best is None or score > best[0] + 1e-12:
                    best, oof_best = (score, cfg), oof
            cfg = best[1]; out["inner_auc"] = best[0]; out["oof"] = oof_best
        else:
            cfg = None
        model = learner(kind, cfg).fit(Xe[tr], y[tr])
        out["config"] = cfg
        out["score_test"] = model.predict_proba(Xe[te])[:, 1]
        pm = (D.group()[D.pair_pos] == g) & (D.group()[D.pair_neg] == g)
        out["pair_idx"] = np.flatnonzero(pm)
        out["pair_score"] = model.predict_proba(Xall[D.pair_neg[pm]])[:, 1] if pm.any() else np.zeros(0)
    return out


def run(design, arms, y=None, ex=None, kind="hgb", label=""):
    """Scores for every example as a held-out example. Returns {arm: dict(score, oof thresholds, pair scores, configs)}."""
    y = design.y if y is None else y
    ex = design.ex if ex is None else ex
    groups = sorted(set(design.group()[ex].tolist()))
    keys = []
    for name in arms:
        for g in groups:
            key = (label, design.which, design.off, design.by, name, g, kind)
            JOBS[key] = dict(spec=(name, ARMS[name], g, kind), design=design, y=y, ex=ex); keys.append(key)
    with get_context("fork").Pool(args.workers) as pool:
        res = pool.map(job, keys, chunksize=1)
    out = {}
    grp = design.group()[ex]
    for name in arms:
        score = np.full(len(y), np.nan); thr_fit = {}; configs = {}; pair_score = np.full(len(design.pair_neg), np.nan)
        for r in res:
            if r["key"][4] != name or r["config"] is None and kind == "hgb":
                continue
            if "score_test" not in r:
                continue
            g = r["g"]; score[grp == g] = r["score_test"]; configs[str(g)] = r["config"]
            pair_score[r["pair_idx"]] = r["pair_score"]
            if kind == "hgb":
                o = r["oof"]; neg = np.sort(o[(y == 0) & np.isfinite(o)])[::-1]
                thr_fit[g] = float(neg[min(int(np.floor(0.02 * len(neg))), len(neg) - 1)]) if len(neg) else np.nan
        out[name] = dict(score=score, thr_fit=thr_fit, configs=configs, pair_score=pair_score)
    return out


class Roc:
    """Recall at a 2% false-alarm rate (threshold per held-out group from that group's negatives) and the area under the curve
    (pairs within a group), pooled over groups, with date weights."""

    def __init__(self, score, y, grp, date):
        self.parts = []
        for g in sorted(set(grp.tolist())):
            m = (grp == g) & np.isfinite(score)
            sp, sn = score[m & (y == 1)], score[m & (y == 0)]
            dp, dn = date[m & (y == 1)], date[m & (y == 0)]
            if not len(sn):
                continue
            order = np.argsort(-sn, kind="stable"); asc = order[::-1]
            sa = sn[asc]
            self.parts.append(dict(sp=sp, dp=dp, sd=sn[order], dd=dn[order], da=dn[asc], lo=np.searchsorted(sa, sp, "left"), hi=np.searchsorted(sa, sp, "right")))

    def value(self, w=None):
        hits = wp = num = den = 0.0
        for p in self.parts:
            wn = np.ones(len(p["sd"])) if w is None else w[p["dd"]]
            wpos = np.ones(len(p["sp"])) if w is None else w[p["dp"]]
            Wn, Wp = wn.sum(), wpos.sum()
            if Wn <= 0:
                continue
            cw = np.cumsum(wn)
            k = min(int(np.searchsorted(cw, 0.02 * Wn, side="right")), len(cw) - 1)
            thr = p["sd"][k]
            hits += float((wpos * (p["sp"] > thr)).sum()); wp += Wp
            wa = np.ones(len(p["da"])) if w is None else w[p["da"]]
            ca = np.concatenate([[0.0], np.cumsum(wa)])
            num += float((wpos * (ca[p["lo"]] + 0.5 * (ca[p["hi"]] - ca[p["lo"]]))).sum()); den += Wp * Wn
        return (hits / wp if wp else np.nan), (num / den if den else np.nan), hits, wp

    def boot(self):
        v = np.array([self.value(MULT[b])[:2] for b in range(len(MULT))])
        return v[:, 0], v[:, 1]


def summarize(design, res, y=None, ex=None, tag=""):
    """Table rows per arm and the bootstrap draws (for paired differences)."""
    y = design.y if y is None else y
    ex = design.ex if ex is None else ex
    grp, date, fix = design.group()[ex], design.date[ex], design.fix[ex]
    rows, draws = [], {}
    n_unusable = design.n_pos_all - int((design.y == 1).sum())
    for name, r in res.items():
        s = r["score"]
        roc = Roc(s, y, grp, date)
        rec, a, hits, wp = roc.value()
        br, ba = roc.boot()
        draws[name] = (br, ba)
        full = fix >= 38
        rf, af, _, wpf = Roc(s[full], y[full], grp[full], date[full]).value() if full.any() else (np.nan, np.nan, 0, 0)
        # threshold set on fit dates (inner out-of-fold scores): realised false alarms and recall on check dates
        fa = hit2 = nn = 0
        for g, thr in r["thr_fit"].items():
            m = (grp == g) & np.isfinite(s)
            fa += int((s[m & (y == 0)] > thr).sum()); nn += int((m & (y == 0)).sum()); hit2 += int((s[m & (y == 1)] > thr).sum())
        # within place: each positive against its own same-place passes of the same held-out group
        strat, sw = np.nan, None
        if tag == "" and len(design.pair_neg):
            ps = r["pair_score"]; okp = np.isfinite(ps)
            pos_rows = design.ex[design.y == 1]; srow = dict(zip(pos_rows.tolist(), s[: len(pos_rows)].tolist()))
            df = pd.DataFrame(dict(p=design.pair_pos[okp], s=ps[okp]))
            df["sp"] = df.p.map(srow)
            df = df[np.isfinite(df.sp)]
            df["win"] = (df.sp > df.s) + 0.5 * (df.sp == df.s)
            per = df.groupby("p").win.mean()
            if len(per):
                strat = float(per.mean()); dp = design.date[per.index.to_numpy()]
                sw = np.array([np.sum(MULT[b][dp] * per.to_numpy()) / max(np.sum(MULT[b][dp]), 1e-12) for b in range(len(MULT))])
                draws[name] = (br, ba, sw)
        rows.append(dict(arm=name, positives=int(wp), unusable=n_unusable, negatives=int((y == 0).sum()), hits=int(hits), recall=rec, recall_lo=L.interval(br)[0], recall_hi=L.interval(br)[1],
                         recall_all=hits / (wp + n_unusable) if wp + n_unusable else np.nan, auc=a, auc_lo=L.interval(ba)[0], auc_hi=L.interval(ba)[1],
                         auc_place=strat, auc_place_lo=L.interval(sw)[0] if sw is not None else np.nan, auc_place_hi=L.interval(sw)[1] if sw is not None else np.nan,
                         recall_full_history=rf, auc_full_history=af, positives_full_history=int(wpf),
                         fit_threshold_false_alarm=fa / nn if nn else np.nan, fit_threshold_recall=hit2 / wp if wp else np.nan, configs=r["configs"]))
    return pd.DataFrame(rows), draws


def show(title, table, cols=None):
    print("\n== " + title)
    if DEBUG:
        print("   (debug: numbers withheld) rows", len(table), "| positives", table.positives.tolist()[:3], "| negatives", table.negatives.tolist()[:3])
        return
    t = table.copy()
    for c in t.columns:
        if c.startswith(("recall", "fit_threshold")):
            t[c] = (100 * t[c]).round(1)
        elif c.startswith("auc"):
            t[c] = t[c].round(3)
    print(t[cols or [c for c in t.columns if c != "configs"]].to_string(index=False))


def differences(title, draws, table, pairs_):
    print("\n== " + title + " (paired over the same date resamples; point, 2.5%, 97.5%)")
    out = []
    point = table.set_index("arm")
    for a, b in pairs_:
        if a not in draws or b not in draws:
            continue
        dr, da = draws[a][0] - draws[b][0], draws[a][1] - draws[b][1]
        out.append(dict(difference=f"{a} minus {b}", recall=100 * (point.recall[a] - point.recall[b]), recall_lo=100 * L.interval(dr)[0], recall_hi=100 * L.interval(dr)[1],
                        auc=point.auc[a] - point.auc[b], auc_lo=L.interval(da)[0], auc_hi=L.interval(da)[1]))
    d = pd.DataFrame(out)
    if not DEBUG and len(d):
        print(d.round(3).to_string(index=False))
    return d


RESULT = {}
pd.set_option("display.width", 320); pd.set_option("display.max_columns", 60); pd.set_option("display.max_colwidth", 60)

# ------------------------------------------------------------------ primary: runs of 0.3 s or more, 0.32 s before onset
D = Design("long", 8)
pos_usable = int(D.y.sum())
print(f"primary set: positives {D.n_pos_all}, usable {pos_usable}, negatives {int((D.y == 0).sum())}, same-place pairs {len(D.pair_neg)}, features {D.X.shape[1]}", flush=True)
by_rot = pd.DataFrame(dict(rot=D.rot[D.ex], y=D.y, circuit=D.circuit[D.ex], full=D.fix[D.ex] >= 38))
print("examples by check group:\n", by_rot.groupby(["rot", "y"]).size().unstack(fill_value=0).to_string())
print("examples by circuit:\n", by_rot.groupby(["circuit", "y"]).size().unstack(fill_value=0).to_string())
print("with the full 1.52 s of history:", by_rot.groupby("y").full.mean().round(3).to_dict())
res = run(D, list(ARMS))
tab, draws = summarize(D, res)
show("Primary. Runs of 0.3 s or more, decision 0.32 s before onset, held out by check group (HGB, capacity by inner split)", tab)
print("capacity chosen (leaves, iterations) by held-out group:", {r.arm: r.configs for r in tab.itertuples()} if not DEBUG else "(debug)")
dif = differences("Differences between arms", draws, tab, [("T1", "T0"), ("T2", "T1"), ("T2", "T0"), ("T0 + throttle", "T0"), ("T0 + brake", "T0"), ("T0 + gear", "T0"),
                                                         ("T0 + gear + rpm", "T0 + gear"), ("T2 (calibration ii)", "T2"), ("TX (diagnostic: T2 + measured motion)", "T2"), ("T0", "TW (control: time in window only)")])
RESULT["primary"] = tab.to_dict("records"); RESULT["primary_differences"] = dif.to_dict("records")
pd.to_pickle(dict(design=dict(win=D.win, fix=D.fix, ex=D.ex, y=D.y, pair_pos=D.pair_pos, pair_neg=D.pair_neg, wid=[W[i].wid for i in D.win]), res=res), HERE / ("scores_primary_debug.pkl" if DEBUG else "scores_primary.pkl"))

# second learner (a check on the learner, never the verdict)
res_l = run(D, TIERS, kind="logit")
tab_l, _ = summarize(D, res_l)
show("Check on the learner: logistic regression, same examples and splits", tab_l, ["arm", "positives", "negatives", "hits", "recall", "recall_lo", "recall_hi", "auc", "auc_lo", "auc_hi", "auc_place"])
RESULT["logistic"] = tab_l.to_dict("records")

# ------------------------------------------------------------------ controls on the same examples
rng = np.random.default_rng(L.SEED)
Xp = D.X.iloc[D.ex]
z = np.maximum(Xp["TH_thr_l0"].to_numpy() - Xp["TH_thr_l12"].to_numpy(), 0) * np.abs(Xp["T0_aykin_l0"].to_numpy())
k = int(D.y.sum())
y_plant = np.zeros(len(D.y), int); y_plant[np.argsort(-z, kind="stable")[:k]] = 1
res_p = run(D, ["T0", "T1"], y=y_plant, label="planted")
tab_p, _ = summarize(D, res_p, y=y_plant, tag="planted")
show("Control, known answer: planted label = the top (same number as real positives) of throttle rise over 0.48 s x |speed^2 x steering|", tab_p,
     ["arm", "positives", "negatives", "hits", "recall", "recall_lo", "recall_hi", "auc"])
RESULT["planted"] = tab_p.to_dict("records")
# placebo: each positive replaced by one of its own same-place passes, drawn at random
by_pos = {}
for p_, n_ in zip(D.pair_pos.tolist(), D.pair_neg.tolist()):
    by_pos.setdefault(p_, []).append(n_)
pos_rows = D.ex[D.y == 1].tolist(); neg_rows = D.ex[D.y == 0].tolist()
drawn = [int(rng.choice(by_pos[p_])) for p_ in pos_rows if p_ in by_pos]
taken = {(int(D.win[r]), int(D.fix[r])) for r in drawn}
keep_neg = [r for r in neg_rows if not any(wn == int(D.win[r]) and abs(fx - int(D.fix[r])) <= 12 for wn, fx in taken)]
ex_pl = np.array(drawn + keep_neg); y_pl = np.r_[np.ones(len(drawn), int), np.zeros(len(keep_neg), int)]
res_pl = run(D, TIERS, y=y_pl, ex=ex_pl, label="placebo")
tab_pl, _ = summarize(D, res_pl, y=y_pl, ex=ex_pl, tag="placebo")
show("Control, placebo: each positive replaced by one of its own same-place gripping passes (what the place alone gives)", tab_pl,
     ["arm", "positives", "negatives", "hits", "recall", "recall_lo", "recall_hi", "auc", "auc_lo", "auc_hi"])
RESULT["placebo"] = tab_pl.to_dict("records")

# ------------------------------------------------------------------ held out by circuit
Dc = Design("long", 8, by="circuit")
res_c = run(Dc, ["TW (control: time in window only)", "T0", "T1", "T2", "T2 (calibration ii)", "TX (diagnostic: T2 + measured motion)"])
tab_c, draws_c = summarize(Dc, res_c)
show("Held out by circuit (train on two circuits, score the third)", tab_c)
dif_c = differences("Differences between arms, held out by circuit", draws_c, tab_c, [("T1", "T0"), ("T2", "T1"), ("T2", "T0")])
if not DEBUG:
    for name in TIERS:
        s = res_c[name]["score"]; grp = Dc.group()[Dc.ex]
        parts = []
        for g in sorted(set(grp.tolist())):
            m = grp == g; v = Roc(s[m], Dc.y[m], grp[m], Dc.date[Dc.ex][m]).value()
            parts.append(f"{g}: {int(v[2])} of {int(v[3])} at 2%, area {v[1]:.3f}")
        print(f"   {name} by held-out circuit: " + "; ".join(parts))
RESULT["circuit"] = tab_c.to_dict("records"); RESULT["circuit_differences"] = dif_c.to_dict("records")

# ------------------------------------------------------------------ secondary: the 252 shorter runs
Ds = Design("short", 8)
res_s = run(Ds, TIERS)
tab_s, draws_s = summarize(Ds, res_s)
show("Secondary. Runs of 0.12 to 0.3 s (own same-place negatives), held out by check group", tab_s)
RESULT["short"] = tab_s.to_dict("records")
# the long-run classifier's view of the short runs is not computed (one classifier per positive set)

# ------------------------------------------------------------------ secondary: decision time relative to onset
RESULT["offsets"] = {}
for off, label in ((15, "0.60 s before onset"), (0, "at onset"), (-8, "0.32 s after onset")):
    Do = Design("long", off)
    res_o = run(Do, TIERS)
    tab_o, _ = summarize(Do, res_o)
    show(f"Secondary. Runs of 0.3 s or more, decision {label}", tab_o, ["arm", "positives", "unusable", "negatives", "hits", "recall", "recall_lo", "recall_hi", "recall_all", "auc", "auc_lo", "auc_hi", "auc_place"])
    RESULT["offsets"][label] = tab_o.to_dict("records")

if not DEBUG:
    json.dump(RESULT, open(HERE / "results_classify.json", "w"), indent=1, default=lambda o: o.tolist() if hasattr(o, "tolist") else str(o))
print(f"\ndone in {time.monotonic() - t0:.0f} s")
