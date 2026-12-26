"""Y1 (round 4), step 3. Tables from pairs.pkl: the floor by rung, row, pool and tier; the reading rule; coverage; tiers on the same
reference windows; sensitivities; the grid. No pair is selected on yaw or on the flag; rows come from the reference pass."""
import math

import numpy as np
import pandas as pd

import y1lib as L

pd.set_option("display.width", 320); pd.set_option("display.max_columns", 80); pd.set_option("display.max_rows", 400)
SQ2 = math.sqrt(2)
dev = L.frame()
w = L.merit.windows().set_index("window_id")
W = pd.DataFrame(dict(wid=dev.window_id, date=dev.date, kind=dev.kind, period=dev.period, circuit=dev.circuit, samples=dev.samples,
                      group=dev.window_id.map(w.group).to_numpy(), counter_s=dev.window_id.map(w.counter_s).to_numpy()))
long_ = W.counter_s >= 0.3 - 1e-9
flag = W.group == "sliding"
ROWS = {"all": W.index >= 0, **{k: W.kind == k for k in L.merit.KINDS}, "gripping": ~flag, "sliding": flag,
        "runs of 0.3 s or more": long_, "runs of 0.12 to 0.3 s": flag & ~long_,
        "direction change, unflagged": (W.kind == "direction change") & ~flag, "direction change, flagged": (W.kind == "direction change") & flag,
        "gripping gentle": (W.kind == "gentle") & ~flag, "gripping medium": (W.kind == "medium") & ~flag, "gripping near limit": (W.kind == "near limit") & ~flag}
ROWS = {k: np.asarray(v) for k, v in ROWS.items()}
READ = ["gripping gentle", "gripping medium", "gripping near limit", "direction change, unflagged", "gripping"]
p = pd.read_pickle(L.OUT / "pairs.pkl")
p["date"] = W.date.to_numpy()[p.i]
p["lo"], p["hi"] = np.minimum(p.i, p.j), np.maximum(p.i, p.j)
POOLS = {"other date": ~p.same_date, "other date, fit dates only": ~p.same_date & p.fit_date, "same date": p.same_date}
CRIT = {"steering": ("dsteer", 1.0), "speed": ("dspeed", L.SPEED_SHARE), "throttle": ("dthr", 1.0), "brake": ("dbrk", 1.0), "gear": ("dgear", 1.0), "rpm": ("drpm", L.SPEED_SHARE)}
TIERS = {1: ["steering", "speed"], 2: ["steering", "speed", "throttle", "brake"], 3: ["steering", "speed", "throttle", "brake", "gear", "rpm"]}
for sfx in ("", "0"):
    for tier, names in TIERS.items():
        need = np.max([p[CRIT[c][0] + sfx] / CRIT[c][1] for c in names], axis=0)   # the loosest share any criterion needs
        p[f"rung{tier}{sfx}"] = [min((r for r in L.RUNGS if v <= r), default=np.nan) for v in need]


MIN_SHARE = 0.6   # the overlap must hold 60% of the reference window's fixes


def take(pool, tier, rung, sfx="", band=False, share=MIN_SHARE):
    r = p[f"rung{tier}{sfx}"]
    return p[POOLS[pool] & (p.share_ov >= share) & ((r == rung) if band else (r <= rung))]


def sums(q, scoring="L1", sfx=""):
    """Per-date sums, every reference window weighted once (1 / its number of partners in q). Returns dates and the array."""
    wgt = 1.0 / q.groupby("i").i.transform("size")
    cols = [f"{k}_{scoring}{sfx}" for k in L.SUMS]
    s = q[cols].mul(wgt, axis=0).groupby(q.date).sum()
    return list(s.index), s.to_numpy()


def cell(q, row, scoring="L1", sfx=""):
    q = q[ROWS[row][q.i]]
    out = dict(pairs=int(len(q[["lo", "hi"]].drop_duplicates())), ordered=len(q), windows=int(q.i.nunique()), dates=int(q.date.nunique()),
               cover=100 * q.i.nunique() / max(int(ROWS[row].sum()), 1))
    if not len(q):
        return out
    _, S = sums(q, scoring, sfx)
    out["cover_fixes"] = 100 * S[:, 0].sum() / W.samples[ROWS[row]].sum()
    out.update({k: float(v) for k, v in L.figure(S).items()})
    ci, _ = L.boot(S)
    for k in ("partner", "floor", "floor_v1", "floor_formula", "floor_transfer", "v1", "partner_minus_v1", "floor_minus_v1"):
        out[k + "_lo"], out[k + "_hi"] = ci[k]
    out["holds"] = out["pairs"] >= L.MIN_PAIRS and out["dates"] >= L.MIN_DATES
    return out


def table(pool, tier, rows, scoring="L1", sfx="", band=False, share=MIN_SHARE):
    out = []
    for rung in L.RUNGS:
        q = take(pool, tier, rung, sfx, band, share)
        for row in rows:
            out.append(dict(pool=pool, tier=tier, scoring=scoring, shift="none" if sfx else "steering", kind="band" if band else "rung", min_share=share, rung=int(round(100 * rung)), row=row,
                            **cell(q, row, scoring, sfx)))
    return pd.DataFrame(out)


SHOW = ["rung", "pairs", "windows", "dates", "cover", "cover_fixes", "partner", "partner_lo", "partner_hi", "floor", "floor_lo", "floor_hi", "bias_v1", "floor_v1", "floor_v1_lo", "floor_v1_hi",
        "bias_formula", "floor_formula", "floor_transfer", "v1", "v1_lo", "v1_hi", "partner_minus_v1", "partner_minus_v1_lo", "partner_minus_v1_hi", "partner_pooled", "v1_pooled", "clipped_v1", "holds"]


def show(t, title):
    print("\n==", title)
    for row, g in t.groupby("row", sort=False):
        print("--", row, "| windows in the row:", int(ROWS[row].sum()))
        print(g[[c for c in SHOW if c in g]].round(2).to_string(index=False))


def reading(t, v1_whole=None):
    """Validation's rule, per row of t (one pool, tier, scoring): the two tightest rungs that hold 200 pairs on 15 dates."""
    out = []
    for row, g in t.groupby("row", sort=False):
        g = g[g.holds.fillna(False).astype(bool)].sort_values("rung")
        r = dict(row=row, rungs_holding=",".join(str(x) for x in g.rung))
        if len(g) < 2:
            r["reading"] = "open (fewer than two rungs hold)"
        else:
            a, b = g.iloc[0], g.iloc[1]
            r.update(rung_a=a.rung, rung_b=b.rung, floor_a=a.floor, floor_b=b.floor, corrected_a=a.floor_v1, corrected_b=b.floor_v1, formula_a=a.floor_formula, formula_b=b.floor_formula,
                     change_uncorrected=abs(a.floor - b.floor), change_corrected=abs(a.floor_v1 - b.floor_v1),
                     spread_a=max(a.floor, a.floor_v1, a.floor_formula) - min(a.floor, a.floor_v1, a.floor_formula),
                     spread_b=max(b.floor, b.floor_v1, b.floor_formula) - min(b.floor, b.floor_v1, b.floor_formula), v1_a=a.v1, v1_b=b.v1)
            flat = r["change_uncorrected"] < 0.3 and r["change_corrected"] < 0.3
            failed = max(r["spread_a"], r["spread_b"]) > 0.5
            r["reading"] = "open (the three correctors differ by more than 0.5: the test has failed for that row)" if failed else ("plateau" if flat else "open (no plateau)")
            value, at = min((x[k], x.v1) for x in (a, b) for k in ("floor", "floor_v1", "floor_formula"))
            r["smallest"] = value
            if v1_whole is not None:
                r["v1_row"] = v1_whole[row]
                r["smallest_in_grid_units"] = min(v1_whole[row] * x[k] / x.v1 for x in (a, b) for k in ("floor", "floor_v1", "floor_formula"))
                r["floor_a_grid"], r["corrected_a_grid"] = v1_whole[row] * a.floor / a.v1, v1_whole[row] * a.floor_v1 / a.v1
        out.append(r)
    return pd.DataFrame(out)


def whole_rows(sse, column):
    """merit.py's rows and the extra rows from whole-window squared errors, by the replica in y1lib.figure."""
    t = W.assign(v=sse[column].reindex(W.wid).to_numpy(), yaw2=w.yaw2.reindex(W.wid).to_numpy())
    out = {}
    for row, mask in ROWS.items():
        d = t[mask].groupby("date")[["samples", "yaw2", "v"]].sum()
        S = np.zeros((len(d), len(L.SUMS))); S[:, 0], S[:, 1], S[:, 6] = d.samples, d.yaw2, d.v
        f = L.figure(S); ci, _ = L.boot(S, ("v1",))
        out[row] = dict(pct=float(f["v1"]), lo=ci["v1"][0], hi=ci["v1"][1], pooled=float(f["v1_pooled"]), turns=int(mask.sum()), dates=len(d))
    return pd.DataFrame(out).T


print("pairs kept", len(p), "| windows", len(W), "| dates", W.date.nunique())
print("alignment shift (m), quantiles 5/25/50/75/95:", np.quantile(p.delta, [.05, .25, .5, .75, .95]), "| at the -6 or +6 m end:", float((p.delta.abs() >= 6).mean().round(3)))
print("overlap as a share of the reference window, quantiles 5/25/50/75/95:", np.quantile(p.share_ov, [.05, .25, .5, .75, .95]).round(2))
V1W = None
if not L.DEBUG:
    sse = pd.read_pickle(L.OUT / "v1_check.pkl").set_index("window_id")
    print("\n== V1 re-simulated, whole windows, check dates. merit.merit:")
    print(L.merit.merit(sse.reset_index()).round(2).to_string())
    for name, col in (("V1", "sse"), ("formula", "sse_formula")):
        t = whole_rows(sse, col)
        print(f"== {name}: replica of the figure (y1lib.figure), with the extra rows, 5 to 95% over dates, pooled value, turns, dates"); print(t.round(2).to_string())
        if name == "V1":
            V1W = t.pct.to_dict()
            m = L.merit.merit(sse.reset_index()).pct
            print("largest |replica - merit.merit| over the seven rows:", float(max(abs(V1W[k] - m[k]) for k in m.index)))

# which criterion drops pairs
print("\n== ordered pairs by criterion (other date; steering within the rung, then each further criterion alone and in sequence)")
rows = []
for sfx in ("", "0"):
    for rung in L.RUNGS:
        q = p[POOLS["other date"] & (p["dsteer" + sfx] <= rung)]
        r = dict(shift="none" if sfx else "steering", rung=int(round(100 * rung)), steering=len(q), **{"steering, overlap 60%": int((q.share_ov >= MIN_SHARE).sum())})
        q = q[q.share_ov >= MIN_SHARE]
        keep = np.ones(len(q), bool)
        for c in list(CRIT)[1:]:
            ok = (q[CRIT[c][0] + sfx] <= CRIT[c][1] * rung).to_numpy()
            keep &= ok
            r[c + " alone"], r["through " + c] = int(ok.sum()), int(keep.sum())
        rows.append(r)
print(pd.DataFrame(rows).to_string(index=False))

everything = []
ALLROWS = list(ROWS)
for pool in POOLS:
    for tier in TIERS:
        if pool == "other date, fit dates only" and tier > 1:
            continue
        t = table(pool, tier, ALLROWS)
        everything.append(t)
        if tier == 1:
            show(t, f"{pool}, tier 1 (steering and speed), scored after 1 s of lead-in, cumulative rungs")
        else:
            show(t[t.row.isin(["gripping"])], f"{pool}, tier {tier} ({', '.join(TIERS[tier])}), scored after 1 s of lead-in, cumulative rungs")
        rd = reading(t[t.row.isin(READ + ["sliding", "runs of 0.3 s or more", "runs of 0.12 to 0.3 s"])], V1W)
        rd.insert(0, "tier", tier); rd.insert(0, "pool", pool)
        print(f"\n== reading rule, {pool}, tier {tier}"); print(rd.round(2).to_string(index=False))
        rd.to_csv(L.OUT / f"reading_{pool.replace(' ', '_').replace(',', '')}_tier{tier}.csv", index=False)
        cov = t.pivot(index="row", columns="rung", values="cover").reindex(ALLROWS)
        if tier == 1:
            print(f"\n== coverage, % of the row's windows with a partner, {pool}, tier 1"); print(cov.round(1).to_string())
            both = (cov.loc["gripping"] >= 80) & (cov.loc["sliding"] >= 80)
            print("all-turns figure allowed (gripping and sliding rows both at 80% of their windows or more):", both.to_dict())
bands = table("other date", 1, READ, band=True); everything.append(bands)
show(bands, "other date, tier 1, disjoint bands (pairs whose tightest rung is this one)")
bands_s = table("same date", 1, ["gripping"], band=True); everything.append(bands_s)
show(bands_s, "same date, tier 1, disjoint bands, gripping")
# sensitivities
t = table("other date", 1, READ, scoring="L0"); everything.append(t)
show(t, "sensitivity: other date, tier 1, every overlap fix scored (no lead-in left out)")
print(reading(t, V1W).round(2).to_string(index=False))
t = table("other date", 1, READ, sfx="0"); everything.append(t)
show(t[t.row == "gripping"], "sensitivity: other date, tier 1, no alignment shift, gripping")
print(reading(t, V1W).round(2).to_string(index=False))
t = table("other date", 1, READ, share=0.0); everything.append(t)
show(t[t.row == "gripping"], "sensitivity: other date, tier 1, any overlap of 1.5 s or more (no 60% rule), gripping")
print(reading(t, V1W).round(2).to_string(index=False))
pd.concat(everything, ignore_index=True).to_csv(L.OUT / "tables.csv", index=False)

# tiers on the same reference windows
print("\n== tiers on the same reference windows (windows with a partner in the higher tier; their partners in the lower tier against their partners in the higher)")
rows = []
for pool in ("other date", "same date"):
    for lo_t, hi_t in ((1, 2), (2, 3), (1, 3)):
        for rung in L.RUNGS:
            for row in ("gripping", "gripping gentle", "gripping medium", "gripping near limit", "direction change, unflagged"):
                hi_q = take(pool, hi_t, rung); hi_q = hi_q[ROWS[row][hi_q.i]]
                if not len(hi_q):
                    continue
                lo_q = take(pool, lo_t, rung); lo_q = lo_q[lo_q.i.isin(hi_q.i)]
                (d1, S1), (d2, S2) = sums(lo_q), sums(hi_q)
                assert d1 == d2
                f1, f2 = L.figure(S1), L.figure(S2)
                _, b1 = L.boot(S1); _, b2 = L.boot(S2)
                r = dict(pool=pool, tiers=f"{lo_t} to {hi_t}", rung=int(round(100 * rung)), row=row, windows=int(hi_q.i.nunique()), dates=len(d1), pairs_lower=int(len(lo_q[["lo", "hi"]].drop_duplicates())),
                         pairs_higher=int(len(hi_q[["lo", "hi"]].drop_duplicates())))
                r["holds"] = r["pairs_higher"] >= L.MIN_PAIRS and r["dates"] >= L.MIN_DATES
                for k in ("floor", "floor_v1"):
                    diff = b2[k] - b1[k]
                    r[k + "_lower"], r[k + "_higher"], r[k + "_change"] = float(f1[k]), float(f2[k]), float(f2[k] - f1[k])
                    r[k + "_change_lo"], r[k + "_change_hi"] = float(np.percentile(diff, 5)), float(np.percentile(diff, 95))
                r["v1_lower"], r["v1_higher"] = float(f1["v1"]), float(f2["v1"])
                rows.append(r)
tiers = pd.DataFrame(rows)
tiers.to_csv(L.OUT / "tiers.csv", index=False)
print(tiers.round(2).to_string(index=False))

# the grid (arithmetic on V1's per-window squared errors, as r4/m4-validation/levels.py and zero_slide.py do)
if not L.DEBUG:
    t = W.assign(sse=sse.sse.reindex(W.wid).to_numpy(), yaw2=w.yaw2.reindex(W.wid).to_numpy())

    def M(d, col="v"):
        s = d.groupby("date")[["samples", "yaw2", col]].sum()
        return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()

    cur_g, cur_s = M(t[~flag.to_numpy()], "sse"), M(t[flag.to_numpy()], "sse")

    def all_turns(g, s):
        return M(t.assign(v=t.sse * np.where(flag, (s / cur_s) ** 2, (g / cur_g) ** 2)))

    def sliding_needed(g, target):
        if all_turns(g, 0.0) > target:
            return float("nan")
        a, b = 0.0, 80.0
        for _ in range(50):
            mid = (a + b) / 2
            a, b = (mid, b) if all_turns(g, mid) <= target else (a, mid)
        return a
    print(f"\n== the grid. V1 gripping {cur_g:.2f}, sliding {cur_s:.2f}; all turns {all_turns(cur_g, cur_s):.2f}")
    rd = reading(table("other date", 1, READ + ["sliding"]), V1W)
    g_row = rd[rd.row == "gripping"].iloc[0]
    levels = {"V1 today": cur_g, "closing level for 10 (10.7)": 10.7}
    if "floor_a_grid" in g_row and np.isfinite(g_row.get("floor_a_grid", np.nan)):
        levels[f"uncorrected at the tightest rung that holds ({int(g_row.rung_a)}%), grid units"] = g_row.floor_a_grid
        levels[f"corrected at the tightest rung that holds ({int(g_row.rung_a)}%), grid units"] = g_row.corrected_a_grid
        levels["smallest of the three over the two rungs, grid units"] = g_row.smallest_in_grid_units
    out = []
    for name, g in levels.items():
        out.append(dict(gripping=name, level=g, **{f"sliding {s:g}": all_turns(g, s) for s in (cur_s, 30, 25, 20, 15, 10, 0)},
                        **{f"sliding needed for {m}": sliding_needed(g, m) for m in (14, 12, 10)}))
    print(pd.DataFrame(out).round(2).to_string(index=False))
    # plateaus by type put in the grid, every row without a plateau at zero error
    scale = np.zeros(len(t))
    used = {}
    for row in ("gripping gentle", "gripping medium", "gripping near limit", "direction change, unflagged"):
        r = rd[rd.row == row].iloc[0]
        if r.reading == "plateau":
            used[row] = r.smallest_in_grid_units
            scale[ROWS[row]] = (r.smallest_in_grid_units / V1W[row]) ** 2
    print("plateaus by type put in the grid (rows without a plateau at zero error):", used, "| all turns", round(M(t.assign(v=t.sse * scale)), 2) if used else "0.00 (no row has a plateau)")
    g = rd[rd.row == "gripping"].iloc[0]
    if g.reading == "plateau":
        print(f"gripping plateau {g.smallest_in_grid_units:.2f} in grid units, flagged turns at zero error: all turns {all_turns(g.smallest_in_grid_units, 0.0):.2f}")
    else:
        print("gripping row has no plateau: it enters the grid at zero error; no milestone is closed by it")
