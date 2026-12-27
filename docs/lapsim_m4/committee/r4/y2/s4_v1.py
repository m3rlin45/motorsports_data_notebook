"""Y2 item 7 (the second half of numerics's kill): does driven-wheel slip explain any of V1's residual within throttle and
lateral-g bands, date-blocked? V1's saved round-2 fits are re-simulated on the check dates (no fit) and must reproduce the
chair's seven rows. The corrected rows are a diagnostic (the bands use lateral g), not an arm. Definitions: header_frozen.md.
    uv run --no-sync python s4_v1.py [--debug]"""
import argparse
import json
import sys
import time
import warnings
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))


def one(job):
    k, ids = job
    import y2lib as L
    import candidate as c
    import harness as h

    e = pd.read_pickle(L.C / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    _, check = h.rotation(h.dev(), k)
    if ids is not None:
        check = check[check.window_id.isin(set(ids))].reset_index(drop=True)
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        out = h.run(case, np.asarray(e["xs"][case.period], dtype=float), c.A)
        rows.append((r.window_id, np.interp(case.turn.t, case.grid, np.rad2deg(out[:, 2]))))
    return rows


if __name__ == "__main__":
    import y2lib as L
    import merit

    warnings.simplefilter("ignore")
    ap = argparse.ArgumentParser(); ap.add_argument("--debug", action="store_true")
    DEBUG = ap.parse_args().debug
    ids = [x.strip() for x in open(HERE / "dbg_ids.txt")] if DEBUG else None
    pd.set_option("display.width", 320); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
    t0 = time.monotonic()
    path = HERE / ("v1_pred_debug.pkl" if DEBUG else "v1_pred.pkl")
    if path.exists():
        PRED = pd.read_pickle(path)
    else:
        with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
            PRED = dict(r for part in pool.map(one, [(k, ids) for k in (1, 2, 3)]) for r in part)
        pd.to_pickle(PRED, path)
    print(f"V1 re-simulated on {len(PRED)} windows in {time.monotonic() - t0:.0f} s", flush=True)
    W = L.load(ids)
    MINF = 20 if DEBUG else 500
    ALL_DATES = sorted({a.date for a in W}); MULT, DATE_CODE = L.date_draws(ALL_DATES)
    KI = {k: L.ratio_i(W, L.fit_dates(W, k), MINF) for k in (1, 2, 3)}
    KS = L.ratio_by_session(W)
    wm = merit.windows()
    wm = wm[wm.window_id.isin({a.wid for a in W})]

    def hold(x):
        return "(debug: numbers withheld)" if DEBUG else x

    def rows_of(table, column="sse"):
        """The seven rows of the figure, then the two run-length rows and direction changes with and without flagged turns."""
        m = merit.merit(table, column)
        t = wm.merge(table[["window_id", column]], on="window_id", validate="one_to_one")
        extra = {"runs of 0.3 s or more": t[t.counter_s >= 0.3 - 1e-9], "runs of 0.12 to 0.3 s": t[(t.counter_s >= 0.12 - 1e-9) & (t.counter_s < 0.3 - 1e-9)],
                 "direction change, unflagged": t[(t.kind == "direction change") & (t.group == "gripping")], "direction change, flagged": t[(t.kind == "direction change") & (t.group == "sliding")]}
        out = m[["pct", "turns", "dates"]].copy()
        out["pooled"] = np.nan
        for name, sub in extra.items():
            if len(sub):
                o = merit._one(sub, column)
                out.loc[name] = [o["pct"], o["turns"], o["dates"], 100 * np.sqrt(sub[column].sum() / sub.yaw2.sum())]
        return out

    SETS = {"all": lambda t: t.kind == t.kind, "gentle": lambda t: t.kind == "gentle", "medium": lambda t: t.kind == "medium", "near limit": lambda t: t.kind == "near limit",
            "direction change": lambda t: t.kind == "direction change", "gripping": lambda t: t.group == "gripping", "sliding": lambda t: t.group == "sliding",
            "runs of 0.3 s or more": lambda t: t.counter_s >= 0.3 - 1e-9, "runs of 0.12 to 0.3 s": lambda t: (t.counter_s >= 0.12 - 1e-9) & (t.counter_s < 0.3 - 1e-9),
            "direction change, unflagged": lambda t: (t.kind == "direction change") & (t.group == "gripping")}

    def figure(t, column, w=None):
        s = t.groupby("date")[["samples", "yaw2", column]].sum()
        ww = np.ones(len(s)) if w is None else w[[DATE_CODE[d] for d in s.index]]
        return 100 * float(np.sum(ww * np.sqrt(s[column] / s.samples))) / float(np.sum(ww * np.sqrt(s.yaw2 / s.samples)))

    def paired(table, a, b):
        """Row by row: figure(a) minus figure(b) with a 95% interval from resampling dates."""
        t = wm.merge(table, on="window_id", validate="one_to_one")
        out = []
        for name, sel in SETS.items():
            sub = t[sel(t)]
            if not len(sub):
                continue
            s = sub.groupby("date")[["samples", "yaw2", a, b]].sum()
            code = np.array([DATE_CODE[d] for d in s.index])
            ra, rb, rms = np.sqrt(s[a] / s.samples).to_numpy(), np.sqrt(s[b] / s.samples).to_numpy(), np.sqrt(s.yaw2 / s.samples).to_numpy()
            d = np.array([100 * (np.sum(MULT[k][code] * ra) - np.sum(MULT[k][code] * rb)) / max(np.sum(MULT[k][code] * rms), 1e-12) for k in range(len(MULT))])
            lev = np.array([100 * np.sum(MULT[k][code] * ra) / max(np.sum(MULT[k][code] * rms), 1e-12) for k in range(len(MULT))])
            out.append(dict(row=name, turns=len(sub), dates=sub.date.nunique(), a=figure(sub, a), a_lo=L.interval(lev)[0], a_hi=L.interval(lev)[1], b=figure(sub, b), difference=figure(sub, a) - figure(sub, b),
                            lo=L.interval(d)[0], hi=L.interval(d)[1]))
        return pd.DataFrame(out)

    yaw = {a.wid: a.yaw for a in W}
    base_table = pd.DataFrame(dict(window_id=[a.wid for a in W if a.wid in PRED], sse=[float(((PRED[a.wid] - a.yaw) ** 2).sum()) for a in W if a.wid in PRED]))
    v1 = rows_of(base_table)
    print("\n== V1 re-simulated (must reproduce 17.2 / 11.4 / 11.2 / 12.9 / 24.7 / 12.4 / 40.4)"); print(hold(v1.round(2).to_string()))
    if not DEBUG:
        got = [round(float(v1.pct[k]), 1) for k in ("all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding")]
        assert got == [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4], got
        saved = pd.read_pickle(L.C / "chair_target_dc.pkl").set_index("window_id").sse
        print("largest relative difference from the chair's saved per-turn squared errors:", float(np.max(np.abs(base_table.set_index("window_id").sse / saved.loc[base_table.window_id].to_numpy() - 1))))

    # ---------------------------------------------------------------- fixes
    WW = [a for a in W if a.wid in PRED]
    n = np.array([a.n for a in WW]); win = np.repeat(np.arange(len(WW)), n)
    cat = lambda f: np.concatenate([f(a) for a in WW])
    pred, yawv = np.concatenate([PRED[a.wid] for a in WW]), cat(lambda a: a.yaw)
    over = np.abs(pred) - np.abs(yawv)
    thr, lat = cat(lambda a: a.thr), np.abs(cat(lambda a: a.lat))
    rot = np.repeat([a.rot for a in WW], n); date = np.repeat([DATE_CODE[a.date] for a in WW], n); grip = np.repeat([a.group == "gripping" for a in WW], n)
    tb = np.digitize(thr, [0.2, 0.6]); lb = np.digitize(lat, [0.4, 0.8, 1.1]); cell = 4 * tb + lb
    ok_band = np.isfinite(thr) & np.isfinite(lat)
    slips = {"ii": cat(lambda a: L.slip_ii(a, KS)), "i": cat(lambda a: L.slip_i(a, KI[a.rot]))}
    TB, LB = ["throttle under 0.2", "0.2 to 0.6", "over 0.6"], ["|lat g| under 0.4", "0.4 to 0.8", "0.8 to 1.1", "over 1.1"]
    RESULT, corr = {}, {}

    def blocked(fitmask, x, known):
        """Out-of-group predictions of 'over' per fix: band mean only, and band mean plus a line in slip. Fit on fitmask fixes of
        the other two check groups."""
        pb, pf = np.full(len(over), np.nan), np.full(len(over), np.nan)
        for g in (1, 2, 3):
            for c in range(12):
                tr = fitmask & known & (rot != g) & (cell == c); te = known & (rot == g) & (cell == c)
                if not te.any():
                    continue
                if tr.sum() < 200:
                    pb[te] = 0.0; pf[te] = 0.0
                    continue
                mean = over[tr].mean(); pb[te] = mean
                xc = x[tr] - x[tr].mean(); den = float(xc @ xc)
                slope = float(xc @ (over[tr] - mean)) / den if den > 0 else 0.0
                pf[te] = mean + slope * (x[te] - x[tr].mean())
        return pb, pf

    lines, cells = [], []
    for cal, slip in slips.items():
        known = np.isfinite(slip) & ok_band
        x = np.clip(slip, -0.10, 0.20)
        for setname, setmask in (("fixes of gripping turns", grip), ("fixes of all turns", np.ones(len(over), bool))):
            pb, pf = blocked(grip, x, known)
            m = known & setmask & np.isfinite(pb)
            eb, ef = (over - pb) ** 2, (over - pf) ** 2
            sb, sf = np.bincount(date[m], eb[m], minlength=len(ALL_DATES)), np.bincount(date[m], ef[m], minlength=len(ALL_DATES))
            s0 = np.bincount(date[m], over[m] ** 2, minlength=len(ALL_DATES))
            E = 1 - sf.sum() / sb.sum()
            draws = np.array([1 - (MULT[k] @ sf) / max(MULT[k] @ sb, 1e-12) for k in range(len(MULT))])
            lo, hi = L.interval(draws)
            lines.append(dict(calibration=cal, fixes=setname, n=int(m.sum()), share_of_set=100 * float(m.sum()) / float(setmask.sum()), explained_pct=100 * E, lo=100 * lo, hi=100 * hi,
                              band_means_alone_pct=100 * (1 - sb.sum() / s0.sum()), fires="yes" if lo <= 0 else "no", judged=(cal == "ii" and setname == "fixes of gripping turns")))
            if setname == "fixes of gripping turns":
                for c in range(12):
                    mc = m & (cell == c)
                    if mc.sum() < 200:
                        continue
                    xc = x[mc] - x[mc].mean()
                    cells.append(dict(calibration=cal, throttle=TB[c // 4], lat=LB[c % 4], fixes=int(mc.sum()), mean_over=float(over[mc].mean()),
                                      slope_deg_s_per_10pct_slip=float(xc @ (over[mc] - over[mc].mean()) / (xc @ xc)) / 10 if float(xc @ xc) > 0 else np.nan,
                                      explained_pct=100 * (1 - ef[mc].sum() / eb[mc].sum()), share_above_5pct_slip=100 * float((slip[mc] > 0.05).mean())))
                # diagnostic rows: V1's prediction corrected by the out-of-group band mean, and by band mean plus slip, where slip is known
                for tag, p in (("band", pb), ("slip", pf)):
                    c_ = np.where(known & np.isfinite(p), p, 0.0)
                    e2 = (np.sign(pred) * (np.abs(pred) - c_) - yawv) ** 2
                    corr[f"{tag} {cal}"] = np.bincount(win, e2, minlength=len(WW))
    LT = pd.DataFrame(lines); CT = pd.DataFrame(cells)
    print("\n== Item 7. Share of the squared residual |V1| - |gyro| left by the band means that a line in slip removes, date-blocked (fit on the other two check groups); interval over dates")
    print(hold(LT.round(2).to_string(index=False)))
    print("\n== Item 7 by band (gripping turns; slope: change of |V1| - |gyro| in deg/s per 10 points of slip, all groups together)")
    print(hold(CT.round(2).to_string(index=False)))
    RESULT["item7"] = LT.to_dict("records"); RESULT["item7_cells"] = CT.to_dict("records")
    table = base_table.copy()
    for k, v in corr.items():
        table[k] = v
    for cal in ("ii", "i"):
        print(f"\n== Diagnostic rows, calibration ({cal}): V1 corrected by band means, and by band means plus slip (not an arm: the bands use lateral g)")
        r = pd.DataFrame({"V1": rows_of(table).pct, "band means": rows_of(table, f"band {cal}").pct, "band means + slip": rows_of(table, f"slip {cal}").pct, "turns": rows_of(table).turns, "dates": rows_of(table).dates,
                          "V1 pooled": rows_of(table).get("pooled")})
        print(hold(r.round(2).to_string()))
        p1, p2 = paired(table, f"slip {cal}", f"band {cal}"), paired(table, f"slip {cal}", "sse")
        print("paired per date, band means + slip minus band means:"); print(hold(p1.round(2).to_string(index=False)))
        print("paired per date, band means + slip minus V1:"); print(hold(p2.round(2).to_string(index=False)))
        RESULT[f"rows {cal}"] = r.reset_index().to_dict("records"); RESULT[f"paired slip-band {cal}"] = p1.to_dict("records"); RESULT[f"paired slip-V1 {cal}"] = p2.to_dict("records")
    RESULT["v1"] = v1.reset_index().to_dict("records")
    if not DEBUG:
        json.dump(RESULT, open(HERE / "results_v1.json", "w"), indent=1, default=lambda o: o.tolist() if hasattr(o, "tolist") else str(o))
    print(f"\ndone in {time.monotonic() - t0:.0f} s")
