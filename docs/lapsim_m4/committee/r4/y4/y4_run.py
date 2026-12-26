"""Y4 driver. Known answer (V1 through the module with s0 = 1e9), then the 48 starts, then one evaluation per fit.

Run from the m4-y4 worktree:  uv run --no-sync python <this file>
One job per (arm, rotation, start) on 6 processes; results are appended to fits.jsonl as they finish and a rerun skips them.
When the 8 starts of a fit are in, the start with the lowest objective is evaluated (eval/<arm>_r<k>.pkl)."""
import json
import pickle
import sys
import time
import traceback
from concurrent.futures import FIRST_COMPLETED, ProcessPoolExecutor, wait
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE))
import y4  # noqa: E402
from y4 import c, h, merit  # noqa: E402

WORKERS = 6
SEED = 814
ROTATIONS = (1, 2, 3)
ARMS = {"Y4-ii": 2, "Y4-i": 1}
T0 = time.monotonic()
V1_ROWS = dict(zip(["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding"], [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]))


def log(*parts):
    print(f"[{time.monotonic() - T0:7.0f} s] " + " ".join(str(p) for p in parts), flush=True)


def evaluate(frame, xs, opt, *, formula=None, detail=True, perturb=True):
    """One row per turn. sse and extreme as harness.evaluate computes them; with detail the simulated yaw and sideslip
    angle at the fixes and the slip and k used; with perturb the four +-10% changes; with formula the formula's sse."""
    rot, cal, s0 = int(opt[7]), int(opt[6]), float(opt[5])
    table = y4.TABLES[rot]
    rows = []
    for r, case in zip(frame.itertuples(), y4.prepare(frame, opt)):
        turn = case.turn
        x6 = np.asarray(xs[case.period], dtype=float)
        row = dict(window_id=r.window_id, date=r.date, circuit=r.circuit, kind=r.kind, period=r.period, sid=r.sid, samples=len(turn.t))
        variants = {"": x6}
        if perturb:
            for index, name in ((0, "ratio"), (4, "front_grip")):
                for factor in (0.9, 1.1):
                    changed = x6.copy()
                    changed[index] *= factor
                    variants[f"_{name}_{factor}"] = changed
        for name, values in variants.items():
            out = y4.run(case, values, opt)
            error = h.yaw_error(case, out)
            row["sse" + name] = float(error @ error)
            row["extreme" + name] = h.is_extreme(out)
            row["nonfinite" + name] = not np.isfinite(out).all()
            if not name and detail:
                row["pred"] = error + turn.yaw
                row["beta"] = np.interp(turn.t, case.grid, np.rad2deg(np.arctan2(out[:, 1], out[:, 0])))
                slip = table.slip[cal][r.window_id]
                row["slip"] = slip
                row["live"] = table.live[cal][r.window_id]
                row["k"] = 1.0 / np.sqrt(1.0 + (slip / s0) ** 2)
        if formula is not None:
            error = h.formula_yaw(turn, formula[case.period]) - turn.yaw
            row["sse_formula"] = float(error @ error)
        rows.append(row)
    return pd.DataFrame(rows)


DEV = y4.load()
FIT, CHECK, FORMULA, DRAW = {}, {}, {}, {}
for k in ROTATIONS:
    FIT[k], CHECK[k] = h.rotation(DEV, k)
    FORMULA[k] = h.formula_fit(FIT[k])
    DRAW[k] = h.draw(FIT[k], 40, SEED)


def fit_job(arm, k, index):
    started = time.monotonic()
    r, sp = y4.fit_start(DRAW[k], ARMS[arm], k, index)
    return dict(fit=f"{arm}/r{k}/{SEED}", arm=arm, rotation=k, start=index, theta=[float(x) for x in r["theta"]], values=r["values"],
                xs={p: [float(v) for v in x] for p, x in r["xs"].items()}, rmse=float(r["rmse"]), cost=float(r["cost"]), nfev=int(r["nfev"]),
                njev=int(r["njev"]), status=int(r["status"]), optimality=float(r["optimality"]), start_theta=[float(x) for x in r["start"]],
                lower=sp["lower"], upper=sp["upper"], layout=sp["layout"], seconds=time.monotonic() - started)


def eval_job(arm, k, best):
    started = time.monotonic()
    xs = {p: np.asarray(x, dtype=float) for p, x in best["xs"].items()}
    opt = y4.options(best["values"]["s0"], ARMS[arm], k)
    check = evaluate(CHECK[k], xs, opt, formula=FORMULA[k])
    train = evaluate(FIT[k], xs, opt, detail=False)
    with open(HERE / "eval" / f"{arm}_r{k}.pkl", "wb") as f:
        pickle.dump(dict(fit=best["fit"], arm=arm, rotation=k, xs=best["xs"], values=best["values"], check=check, train=train), f)
    return arm, k, time.monotonic() - started


def known_answer():
    """V1's saved fits through the module with s0 = 1e9: the saved per-turn squared errors and the seven rows."""
    y4.install()
    tables, worst = [], 0.0
    for k in ROTATIONS:
        saved = pd.read_pickle(y4.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
        xs = {p: np.asarray(x, dtype=float) for p, x in saved["xs"].items()}
        for cal in (2, 1):
            check = evaluate(CHECK[k], xs, y4.options(y4.S0_OFF, cal, k), formula=FORMULA[k], perturb=(cal == 2))
            ref = saved["check"].set_index("window_id").loc[check.window_id]
            worst = max(worst, float(np.max(np.abs(check.sse.to_numpy() - ref.sse.to_numpy()))),
                        float(np.max(np.abs(check.sse_formula.to_numpy() - ref.sse_formula.to_numpy()))))
            if cal == 2:
                for name in ("ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"):
                    worst = max(worst, float(np.max(np.abs(check["sse_" + name].to_numpy() - ref["sse_" + name].to_numpy()))))
                    assert (check["extreme_" + name].to_numpy() == ref["extreme_" + name].to_numpy()).all()
                with open(HERE / "eval" / f"V1_r{k}.pkl", "wb") as f:
                    pickle.dump(dict(fit=f"V1/r{k}/814", arm="V1", rotation=k, xs=saved["xs"], check=check), f)
                tables.append(check)
        log("known answer, rotation", k, "turns", len(CHECK[k]), "largest |sse - saved sse| so far", worst)
    rows = merit.merit(pd.concat(tables, ignore_index=True))
    print(rows.round(2).to_string(), flush=True)
    ok = worst == 0.0 and all(round(float(rows.pct[name]), 1) == value for name, value in V1_ROWS.items())
    log("KNOWN ANSWER", "PASSED" if ok else "FAILED", "| largest difference", worst, "| rows", {n: round(float(rows.pct[n]), 2) for n in V1_ROWS})
    return ok


def main():
    (HERE / "eval").mkdir(exist_ok=True)
    for k in ROTATIONS:
        log("rotation", k, "fit frame", len(FIT[k]), "turns", FIT[k].date.nunique(), "dates; check frame", len(CHECK[k]), "turns",
            CHECK[k].date.nunique(), "dates; draw", len(DRAW[k]), "turns")
    (HERE / "draws.json").write_text(json.dumps({f"r{k}": [str(w) for w in DRAW[k].window_id] for k in ROTATIONS}))
    if not known_answer():
        log("nothing else is run")
        return
    fits_path = HERE / "fits.jsonl"
    results = {}
    if fits_path.exists():
        for line in fits_path.read_text().splitlines():
            r = json.loads(line)
            results.setdefault((r["arm"], r["rotation"]), {})[r["start"]] = r
    todo = [(arm, k, i) for arm in ARMS for k in ROTATIONS for i in range(8) if i not in results.get((arm, k), {})]
    log("starts to run:", len(todo), "| already in fits.jsonl:", sum(len(v) for v in results.values()))
    inflight = {}
    with ProcessPoolExecutor(WORKERS, mp_context=get_context("fork")) as pool, open(fits_path, "a") as f:
        def maybe_eval(arm, k):
            if len(results.get((arm, k), {})) == 8 and not (HERE / "eval" / f"{arm}_r{k}.pkl").exists():
                best = min(results[(arm, k)].values(), key=lambda r: r["cost"])
                inflight[pool.submit(eval_job, arm, k, best)] = ("eval", arm, k)
        for arm in ARMS:
            for k in ROTATIONS:
                maybe_eval(arm, k)
        for job in todo:
            inflight[pool.submit(fit_job, *job)] = ("fit", *job)
        while inflight:
            done, _ = wait(inflight, return_when=FIRST_COMPLETED)
            for future in done:
                job = inflight.pop(future)
                try:
                    out = future.result()
                except Exception:
                    log("ERROR in", job, traceback.format_exc())
                    continue
                if job[0] == "fit":
                    f.write(json.dumps(out) + "\n")
                    f.flush()
                    results.setdefault((out["arm"], out["rotation"]), {})[out["start"]] = out
                    log("fit", out["fit"], "start", out["start"], f"obj {out['rmse']:.4f} nfev {out['nfev']} status {out['status']}",
                        f"{out['seconds']:.0f} s", {n: round(v, 4) for n, v in list(out["values"].items())[:3]})
                    maybe_eval(out["arm"], out["rotation"])
                else:
                    log("evaluated", out[0], "rotation", out[1], f"{out[2]:.0f} s")
    log("DONE")


if __name__ == "__main__":
    main()
