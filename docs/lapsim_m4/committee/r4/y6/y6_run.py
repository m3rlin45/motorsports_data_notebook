"""Y6 driver. Gates, then Y6 (two-part loss, free rear) on rotations 1 to 3 by seeds 814 to 816, then the control Y6-0.

Run from the m4-y6 worktree:  uv run --no-sync python <this file>
One job per (fit, start), 4 processes. Results go to fits.jsonl as they finish; when the eight starts of a fit are in, its
selected start (lowest objective) is evaluated (eval/<fit>.pkl). A rerun skips what is already in fits.jsonl and eval/.
"""

import json
import pickle
import sys
import time
import traceback
from collections import defaultdict, deque
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, wait
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

OUT = Path(__file__).parent
sys.path.insert(0, str(OUT))
import y6  # noqa: E402
from y6 import c, h, merit  # noqa: E402

WORKERS = 4
T0 = time.monotonic()
ROTATIONS = (1, 2, 3)
SEEDS = (814, 815, 816)
PINNED = dict(rear_grip=2.0, rear_stiffness=35.0, stiff_upper=45.0)
ARMS = {  # arm -> (lambda, keywords of y6.fit)
    "gate": (0.0, PINNED),
    "Y6": (1.0, dict(stiff_upper=150.0)),
    "Y6-0": (0.0, dict(stiff_upper=150.0)),
}
TARGET = dict(zip(["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding"], [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]))


def log(*parts):
    print(f"[{time.monotonic() - T0:7.0f} s] " + " ".join(str(p) for p in parts), flush=True)


df = h.dev()
EXTRA = merit.extra()
FIT, CHECK, FORMULA, DRAWS = {}, {}, {}, {}
for k in ROTATIONS:
    FIT[k], CHECK[k] = h.rotation(df, k)
    FORMULA[k] = h.formula_fit(FIT[k])
    for seed in SEEDS:
        DRAWS[(k, seed)] = h.draw(FIT[k], 40, seed)

SPEC = {f"gate/r{k}/814": ("gate", k, 814) for k in ROTATIONS}
for arm in ("Y6", "Y6-0"):
    for seed in SEEDS:
        for k in ROTATIONS:
            SPEC[f"{arm}/r{k}/{seed}"] = (arm, k, seed)


def saved_v1(k, seed):
    return pd.read_pickle(y6.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_{seed}.pkl")


def fit_job(fid, index):
    arm, k, seed = SPEC[fid]
    lam, kw = ARMS[arm]
    started = time.monotonic()
    sample = DRAWS[(k, seed)]
    spec = c.pinned(h.periods(sample), c.A, kw.get("rear_grip"), kw.get("rear_stiffness"), kw["stiff_upper"])
    fits, spec = y6.fit(sample, EXTRA, lam, starts=[spec["starts"][index]], **kw)
    r = fits[0]
    return dict(fit=fid, start=index, theta=[float(x) for x in r["theta"]], values=r["values"],
                xs={p: [float(v) for v in x] for p, x in r["xs"].items()}, rmse=r["rmse"], yaw=r["yaw"], path=r["path"],
                cost=r["cost"], nfev=int(r["nfev"]), njev=int(r["njev"]), status=int(r["status"]), optimality=r["optimality"],
                start_theta=[float(x) for x in r["start"]], bounds=c.bounds_hit(r["theta"], spec), seconds=time.monotonic() - started)


def eval_job(fid, xs):
    """Check frame: h.evaluate (squared errors, +-10%, formula) and y6.trace. Fit frame: h.evaluate. Y6-0: fit frame only."""
    arm, k, seed = SPEC.get(fid) or ("V1", int(fid.split("/")[1][1:]), int(fid.split("/")[2]))
    started = time.monotonic()
    xs = {p: np.asarray(x, dtype=float) for p, x in xs.items()}
    out = dict(fit=fid, xs={p: list(x) for p, x in xs.items()})
    if arm != "Y6-0":
        out["check"] = h.evaluate(CHECK[k], xs, c.A, formula=FORMULA[k])
        out["trace"] = y6.trace(CHECK[k], xs, EXTRA)
        assert np.array_equal(out["check"].sse.to_numpy(), out["trace"].sse.to_numpy()), fid
    if arm != "V1":
        out["train"] = h.evaluate(FIT[k], xs, c.A)
    with open(OUT / "eval" / (fid.replace("/", "_") + ".pkl"), "wb") as f:
        pickle.dump(out, f)
    return fid, time.monotonic() - started


def pct(table, column="sse"):
    return 100 * float(np.sqrt(table[column].sum() / table.yaw2.sum()))


def gate_a():
    w = merit.windows()
    parts = [pd.read_pickle(OUT / "eval" / f"V1_r{k}_814.pkl") for k in ROTATIONS]
    check = pd.concat([p["check"] for p in parts], ignore_index=True)
    tr = pd.concat([p["trace"] for p in parts], ignore_index=True)
    same = all(np.array_equal(p["check"].sse.to_numpy(), saved_v1(k, 814)["check"].sse.to_numpy()) for k, p in zip(ROTATIONS, parts))
    rows = merit.merit(check).pct
    ok = all(round(float(rows[name]), 1) == value for name, value in TARGET.items())
    log("gate (a): rows", {name: round(float(rows[name]), 2) for name in TARGET}, "| reproduces the seven:", ok, "| squared errors identical to Z3's saved table:", same)
    t = w.merge(check[["window_id", "sse"]], on="window_id").merge(tr.drop(columns=["sse", "date", "kind", "period", "samples"]), on="window_id")
    long = merit._one(t[t.counter_s >= 0.3 - 1e-9], "sse"); plain = merit._one(t[(t.kind == "direction change") & (t.group == "gripping")], "sse")
    grip = t[t.group == "gripping"]
    log("gate (a), subset code on V1: runs of 0.3 s or more", round(long["pct"], 1), f"({long['turns']} turns; published 55.9, 136);",
        "direction changes without the flag", round(plain["pct"], 1), "(13.3); sliding pooled", round(pct(t[t.group == "sliding"]), 1), "(42.9);",
        "sideslip share on gripping turns", round(1 - grip.a_sse.sum() / grip.a_meas2.sum(), 3), "(0.147), gain", round(grip.a_cross.sum() / grip.a_model2.sum(), 2), "(1.01)")
    log("gate (a): measured run length equals merit's counter_s:", bool(np.allclose(t.meas_counter_s, t.counter_s)), "| turns", len(t), "| V1 simulated flags", int(t.sim_flag.sum()))
    return ok and same


def gate_b(results):
    ok = True
    for k in ROTATIONS:
        rs = results[f"gate/r{k}/814"]
        best = min(rs, key=lambda r: r["cost"])
        saved = saved_v1(k, 814)["xs"]
        gap = max(float(np.max(np.abs(np.asarray(best["xs"][p]) / np.asarray(saved[p], dtype=float) - 1))) for p in saved)
        line = [round(r["rmse"], 4) for r in sorted(rs, key=lambda r: r["start"])]
        log(f"gate (b) rotation {k}: objectives by start {line}; ratio {best['values']['ratio']:.4f}; largest relative gap to the saved V1 values {gap:.2e}")
        ok &= gap <= 1e-6
        if k == 1:
            ok &= all(v == 2.6119 for v in line) and round(best["values"]["ratio"], 2) == 15.71
    log("gate (b) passed:", bool(ok))
    return bool(ok)


def run(pending, results, fits_file):
    inflight = {}
    with ProcessPoolExecutor(WORKERS, mp_context=get_context("fork")) as pool:
        while pending or inflight:
            while pending and len(inflight) < WORKERS:
                job = pending.popleft()
                inflight[pool.submit(fit_job if job[0] == "fit" else eval_job, job[1], job[2])] = job
            done, _ = wait(inflight, return_when=FIRST_COMPLETED)
            for future in done:
                job = inflight.pop(future)
                try:
                    out = future.result()
                except Exception:
                    log("ERROR in", job[:2], traceback.format_exc())
                    continue
                if job[0] == "fit":
                    fits_file.write(json.dumps(out) + "\n")
                    fits_file.flush()
                    results[out["fit"]].append(out)
                    log("fit", out["fit"], "start", out["start"], f"obj {out['rmse']:.4f} yaw {out['yaw']:.4f} path {out['path']:.4f} nfev {out['nfev']} status {out['status']}",
                        f"{out['seconds']:.0f} s", {k: round(v, 3) for k, v in list(out["values"].items())[:4]}, "bounds", out["bounds"])
                    if len(results[out["fit"]]) == 8 and not out["fit"].startswith("gate"):
                        pending.appendleft(("eval", out["fit"], min(results[out["fit"]], key=lambda r: r["cost"])["xs"]))
                else:
                    log("evaluated", out[0], f"{out[1]:.0f} s")


def fit_jobs(fids, results):
    jobs = deque()
    for fid in fids:
        have = {r["start"] for r in results[fid]}
        jobs.extend(("fit", fid, i) for i in range(8) if i not in have)
        if len(have) == 8 and not fid.startswith("gate") and not (OUT / "eval" / (fid.replace("/", "_") + ".pkl")).exists():
            jobs.append(("eval", fid, min(results[fid], key=lambda r: r["cost"])["xs"]))
    return jobs


def main():
    (OUT / "eval").mkdir(exist_ok=True)
    for k in ROTATIONS:
        log("rotation", k, "fit frame", len(FIT[k]), "turns", FIT[k].date.nunique(), "dates; check frame", len(CHECK[k]), "turns", CHECK[k].date.nunique(), "dates")
    draws = {f"r{k}/{seed}": dict(window_id=[str(w) for w in frame.window_id], date=[str(d) for d in frame.date], kind=list(frame.kind), period=list(frame.period))
             for (k, seed), frame in DRAWS.items()}
    (OUT / "draws.json").write_text(json.dumps(draws))
    z3 = json.loads((y6.COMMITTEE / "r2" / "z3" / "draws.json").read_text())
    log("draws equal Z3's:", all(draws[f"r{k}/{seed}"]["window_id"] == z3[f"A/r{k}/{seed}"]["window_id"] for k in ROTATIONS for seed in SEEDS),
        "| turns per draw", sorted({len(d["window_id"]) for d in draws.values()}))
    results = defaultdict(list)
    fits_path = OUT / "fits.jsonl"
    if fits_path.exists():
        for line in fits_path.read_text().splitlines():
            r = json.loads(line)
            results[r["fit"]].append(r)
    with open(fits_path, "a") as f:
        v1 = deque(("eval", f"V1/r{k}/814", saved_v1(k, 814)["xs"]) for k in ROTATIONS if not (OUT / "eval" / f"V1_r{k}_814.pkl").exists())
        run(v1, results, f)
        if not gate_a():
            log("GATE (a) FAILED; nothing else is run")
            return
        run(fit_jobs([f"gate/r{k}/814" for k in ROTATIONS], results), results, f)
        if not gate_b(results):
            log("GATE (b) FAILED; nothing else is run")
            return
        rest = deque(("eval", f"V1/r{k}/{seed}", saved_v1(k, seed)["xs"]) for seed in SEEDS[1:] for k in ROTATIONS
                     if not (OUT / "eval" / f"V1_r{k}_{seed}.pkl").exists())
        rest.extend(fit_jobs([fid for fid in SPEC if fid.startswith("Y6/")], results))
        rest.extend(fit_jobs([fid for fid in SPEC if fid.startswith("Y6-0/")], results))
        run(rest, results, f)
    log("DONE")


if __name__ == "__main__":
    main()
