"""W2 step 2: the fitted numbers of RN, RP and R0 from each rotation's fit frame (Y3's saved simulation of V1's saved fit).
Usage: s02_fit.py SEED [--workers=6] [--skip=RP] (an arm whose own kill fired on seed 814 is not run on the other seeds). Reads no check frame. Writes rules/<seed>_r<k>_<arm>.json, rules/<seed>.sha256,
out/sweep_<seed>_r<k>_<arm>.pkl (every grid point's fit-frame figures). With seed 814 also the numbers for the circuit-unseen
run: the same selection on the fit dates of the other circuits."""
import hashlib
import json
import sys
import time
from multiprocessing import get_context

import numpy as np
import pandas as pd

import w2lib as W

L = W.L
PARTS = {"RN": 4, "RP": 1, "R0": 1}


def job(args):
    seed, k, arm, part = args
    fr = W.load_frame(seed, k, "fit")
    pts = W.points(arm)
    idx = np.arange(len(pts))[part::PARTS[arm]]
    started = time.monotonic()
    dsse, fired = fr.sweep(arm, pts[idx])
    return k, arm, idx, dsse, fired, time.monotonic() - started


def row_of(sel):
    r = W.chosen_row(sel)
    return None if r is None else {c: (bool(r[c]) if c == "ok" else float(r[c])) for c in r.index}


if __name__ == "__main__":
    seed = int(sys.argv[1])
    workers = next((int(a.split("=")[1]) for a in sys.argv if a.startswith("--workers=")), 6)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
    skip = next((a.split("=")[1].split(",") for a in sys.argv if a.startswith("--skip=")), [])
    ARMS = [a for a in ("RN", "RP", "R0") if a not in skip]
    jobs = [(seed, k, arm, part) for arm in ARMS for k in (1, 2, 3) for part in range(PARTS[arm])]
    got = {}
    started = time.monotonic()
    with get_context("spawn").Pool(workers) as pool:
        for k, arm, idx, dsse, fired, secs in pool.imap_unordered(job, jobs):
            got.setdefault((k, arm), []).append((idx, dsse, fired))
            print(f"sweep rotation {k} {arm}: {len(idx)} points in {secs:.0f} s", flush=True)
    print(f"sweeps done in {time.monotonic() - started:.0f} s")
    for k in (1, 2, 3):
        fr = W.load_frame(seed, k, "fit")
        w = L.merit.windows().set_index("window_id").loc[fr.meta.window_id]
        print(f"\n===== rotation {k}: fit frame {len(fr.meta)} turns, {len(fr.dates)} dates, gripping {int(fr.grip.sum())}, flagged {int((~fr.grip).sum())};"
              f" dates by circuit {pd.Series(fr.date_circuit).value_counts().to_dict()}")
        for arm in ARMS:
            pts = W.points(arm)
            dsse = np.zeros((len(pts), len(fr.dates), 2)); fired = np.zeros((len(pts), len(fr.dates), 2))
            for idx, d, f in got[(k, arm)]:
                dsse[idx], fired[idx] = d, f
            sel = W.select(fr, arm, pts, dsse, fired)
            table = sel["table"]
            a, _ = fr.date_sums()
            table["sliding"] = [W.pct(a[:, 0, 0] - a[:, 0, 1], a[:, 1, 0] - a[:, 1, 1], a[:, 2, 0] - a[:, 2, 1] + d[:, 0] - d[:, 1]) for d in dsse]
            base_slide = float(W.pct(a[:, 0, 0] - a[:, 0, 1], a[:, 1, 0] - a[:, 1, 1], a[:, 2, 0] - a[:, 2, 1]))
            table.to_pickle(W.HERE / "out" / f"sweep_{seed}_r{k}_{arm}.pkl")
            names = list(W.GRIDS[arm])
            rule = dict(arm=arm, seed=seed, rotation=k, names=names, point=sel["point"], base_all=sel["base_all"], base_grip=sel["base_grip"], base_slide=base_slide,
                        chosen=row_of(sel), qualifying=sel["qualifying"], points=len(pts), fit_dates=sel["dates"])
            if sel["point"] is not None:
                rule["at_grid_edge"] = [n for n, v in zip(names, sel["point"]) if v in (W.GRIDS[arm][n][0], W.GRIDS[arm][n][-1])]
                out, state = fr.apply(arm, sel["point"])
                m = L.merit.merit(W.per_window(fr, out, state)).pct
                rule["merit_check"] = dict(all=float(m["all"]), gripping=float(m["gripping"]), sliding=float(m["sliding"]))
                if abs(m["all"] - rule["chosen"]["all"]) > 1e-9:
                    raise RuntimeError("the sweep's figure differs from merit.merit")
            if seed == 814:
                rule["unseen"] = {}
                for c in sorted(set(fr.date_circuit)):
                    use = fr.date_circuit != c
                    s2 = W.select(fr, arm, pts, dsse, fired, use)
                    rule["unseen"][c] = dict(point=s2["point"], fit_dates=len(s2["dates"]), base_all=s2["base_all"], chosen=row_of(s2))
            (W.HERE / "rules" / f"{seed}_r{k}_{arm}.json").write_text(json.dumps(rule, indent=1))
            print(f"\n== rotation {k} {arm}: fitted numbers {dict(zip(names, sel['point'])) if sel['point'] else 'none: the arm never fires'}")
            print(f"   fit dates, V1: all {sel['base_all']:.2f} gripping {sel['base_grip']:.2f} sliding {base_slide:.2f}; points {len(pts)}, qualifying {sel['qualifying']};"
                  f" points below V1 on all turns {int((table['all'] < sel['base_all']).sum())}, of which qualifying {int(((table['all'] < sel['base_all']) & table.ok).sum())}")
            if rule["chosen"]:
                print("   chosen:", {c: round(v, 3) if isinstance(v, float) else v for c, v in rule["chosen"].items()}, "| at a grid edge:", rule["at_grid_edge"])
            print("   lowest all-turns figure of any point (no cap):"); print(table.sort_values("all").head(3).round(3).to_string())
            if W.CAPPED[arm]:
                print("   lowest among qualifying points:"); print(table[table.ok].sort_values("all").head(5).round(3).to_string())
                for cap in (2.0, 5.0):
                    q = table[(table.fire_grip <= cap) & (table.gripping <= sel["base_grip"] + W.GRIP_SLACK)]
                    if len(q):
                        print(f"   fit-date diagnostic, cap at {cap}% instead of {W.FIRE_MAX}%:", q.sort_values("all").head(1).round(3).to_dict("records")[0])
            if arm == "RN" and sel["point"] is not None:
                p = dict(zip(names, sel["point"]))
                for label, change in (("value not raised (raise 0, cap 1)", dict(raise_per_100=0.0, cap=1.0)), ("no clip (clip_fixes 0)", dict(clip_fixes=0.0))):
                    q = {**p, **change}
                    m = np.ones(len(table), bool)
                    for n in names:
                        m &= table[n].to_numpy() == q[n]
                    r = table[m].iloc[0]
                    print(f"   fit-date diagnostic, {label}: all {r['all']:.3f} gripping {r['gripping']:.3f} sliding {r['sliding']:.3f} active in gripping {r['fire_grip']:.2f}% flagged {r['fire_slide']:.1f}%")
            if arm == "R0":
                print("   whole table (length in fixes of 0.04 s):"); print(table.round(3).to_string())
                print("   fit-date diagnostic, the other reading (the run must have lasted min_fixes; the hold then lasts while the run lasts):")
                print(W.r0_min_table(fr).round(3).to_string())
            if seed == 814:
                print("   circuit unseen:", {c: (v["point"], v["fit_dates"]) for c, v in rule["unseen"].items()})
    with open(W.HERE / "rules" / f"{seed}.sha256", "w") as f:
        for k in (1, 2, 3):
            for arm in ARMS:
                name = f"{seed}_r{k}_{arm}.json"
                f.write(hashlib.sha256((W.HERE / "rules" / name).read_bytes()).hexdigest() + "  " + name + "\n")
    print(open(W.HERE / "rules" / f"{seed}.sha256").read())
