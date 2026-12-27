"""Y5 driver. Run from the m4-y5 worktree:  uv run --no-sync python <this file> gates
                                              uv run --no-sync python <this file> fit A B --seeds 814
Six worker processes. One job per (arm, rotation, seed, start): m.fit(sample, arm, starts=[that start], workers=1), the same
computation per start as h.fit with all eight. Results go to fits.jsonl as they finish; when the eight starts of a fit are in,
the start with the lowest objective is evaluated on the rotation's check frame and fit frame (eval/<arm>_r<k>_<seed>.pkl), with
the predicted yaw of every check fix kept.

gates: (1) V1's saved values through this module on the three check frames against the saved tables; (2) this module's fit with
no new value on rotation 1, seed 814, against candidate.py's reference (2.6119 on 8 of 8 starts, ratio 15.71). Writes gates.json.
fit refuses to start unless gates.json says both passed.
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

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y5model as m  # noqa: E402
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402

m.install()
WORKERS = 6
ROTATIONS = (1, 2, 3)
T0 = time.monotonic()
SAVED = m.COMMITTEE / "r2" / "z3" / "eval"


def log(*parts):
    print(f"[{time.monotonic() - T0:7.0f} s] " + " ".join(str(p) for p in parts), flush=True)


df = h.dev()
FIT, CHECK, FORMULA, DRAWS = {}, {}, {}, {}
for k in ROTATIONS:
    FIT[k], CHECK[k] = h.rotation(df, k)
    FORMULA[k] = h.formula_fit(FIT[k])


def draw(k, seed):
    if (k, seed) not in DRAWS:
        DRAWS[(k, seed)] = h.draw(FIT[k], 40, seed)
    return DRAWS[(k, seed)]


def fid_of(arm, k, seed):
    return f"{arm}/r{k}/{seed}"


def parse(fid):
    arm, rot, seed = fid.split("/")
    return arm, int(rot[1:]), int(seed)


def record(fid, index, r, seconds):
    return dict(fit=fid, start=index, theta=[float(x) for x in r["theta"]], values=r["values"],
                xs={p: [float(v) for v in x] for p, x in r["xs"].items()}, opt=[float(v) for v in r["opt"]], rmse=float(r["rmse"]),
                cost=float(r["cost"]), nfev=int(r["nfev"]), njev=int(r["njev"]), status=int(r["status"]),
                optimality=float(r["optimality"]), start_theta=[float(x) for x in r["start"]], seconds=seconds)


def fit_job(fid, index):
    arm, k, seed = parse(fid)
    started = time.monotonic()
    sample = draw(k, seed)
    spec = m.spec(h.periods(sample), arm)
    fits, _ = m.fit(sample, arm, starts=[spec["starts"][index]], workers=1)
    return record(fid, index, fits[0], time.monotonic() - started)


def predictions(frame, xs, opt):
    rows = []
    for r, case in zip(frame.itertuples(), h.prepare(frame, opt)):
        turn = case.turn
        out = h.run(case, xs[case.period], opt)
        rows.append(dict(window_id=r.window_id,
                         pred=np.interp(turn.t, case.grid, np.rad2deg(out[:, 2])).astype(np.float32),
                         beta=np.interp(turn.t, case.grid, np.rad2deg(np.arctan2(out[:, 1], out[:, 0]))).astype(np.float32),
                         rear_fx=np.interp(turn.t, case.grid, out[:, 12]).astype(np.float32),
                         front_fx=np.interp(turn.t, case.grid, out[:, 10]).astype(np.float32)))
    return pd.DataFrame(rows)


def eval_job(fid, xs, opt, part):
    arm, k, seed = parse(fid)
    started = time.monotonic()
    xs = {p: np.asarray(x, dtype=float) for p, x in xs.items()}
    opt = np.asarray(opt, dtype=float)
    out = dict(fit=fid, part=part, xs={p: list(x) for p, x in xs.items()}, opt=list(opt))
    if part == "check":
        out["check"] = h.evaluate(CHECK[k], xs, opt, formula=FORMULA[k])
        out["pred"] = predictions(CHECK[k], xs, opt)
    else:
        out["train"] = h.evaluate(FIT[k], xs, opt, formula=FORMULA[k])
    (HERE / "eval").mkdir(exist_ok=True)
    with open(HERE / "eval" / f"{arm}_r{k}_{seed}_{part}.pkl", "wb") as f:
        pickle.dump(out, f)
    return fid, part, time.monotonic() - started


def gates():
    result = dict(gate1={}, gate2={})
    jobs = {}
    with ProcessPoolExecutor(3, mp_context=get_context("fork")) as pool:
        for k in ROTATIONS:
            saved = pd.read_pickle(SAVED / f"V1_r{k}_814.pkl")
            jobs[k] = (saved, pool.submit(eval_job, fid_of("V1", k, 814), saved["xs"], m.NEUTRAL, "check"))
        tables = []
        for k, (saved, future) in jobs.items():
            future.result()
            mine = pd.read_pickle(HERE / "eval" / f"V1_r{k}_814_check.pkl")["check"]
            old = saved["check"]
            same_turns = list(mine.window_id) == list(old.window_id)
            columns = [col for col in old if col.startswith(("sse", "extreme", "steady_sum")) or col == "nonfinite"]
            worst = {col: float(np.max(np.abs(mine[col].astype(float) - old[col].astype(float)))) for col in columns}
            result["gate1"][f"r{k}"] = dict(same_turns=same_turns, turns=len(mine), max_abs_difference=max(worst.values()),
                                           identical=all(v == 0.0 for v in worst.values()))
            log("gate 1 rotation", k, result["gate1"][f"r{k}"])
            tables.append(mine)
    rows = merit.merit(pd.concat(tables))
    got = [round(float(v), 1) for v in rows.pct]
    want = [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]
    result["gate1"]["rows"] = dict(zip(rows.index, (float(v) for v in rows.pct)))
    result["gate1"]["passed"] = bool(got == want and all(result["gate1"][f"r{k}"]["identical"] for k in ROTATIONS))
    log("gate 1 rows", got, "expected", want, "passed", result["gate1"]["passed"])
    print(rows.round(3).to_string(), flush=True)

    started = time.monotonic()
    fits, spec = m.fit(draw(1, 814), "V1", workers=WORKERS)
    with open(HERE / "fits.jsonl", "a") as f:
        for r in fits:
            index = next(i for i, s in enumerate(spec["starts"]) if np.array_equal(s, r["start"]))
            f.write(json.dumps(record("V1/r1/814", index, r, time.monotonic() - started)) + "\n")
    objectives = [round(r["rmse"], 4) for r in fits]
    ratio = float(fits[0]["values"]["ratio"])
    result["gate2"] = dict(objectives=objectives, ratio=ratio, seconds=time.monotonic() - started,
                           passed=bool(all(o == 2.6119 for o in objectives) and round(ratio, 2) == 15.71))
    log("gate 2", result["gate2"])
    (HERE / "gates.json").write_text(json.dumps(result, indent=1))
    log("GATES", "passed" if result["gate1"]["passed"] and result["gate2"]["passed"] else "FAILED")


def fit(arms, seeds):
    state = json.loads((HERE / "gates.json").read_text())
    if not (state["gate1"]["passed"] and state["gate2"]["passed"]):
        log("gates not passed; nothing is run")
        return
    if any("bias" in m.ARMS[a] for a in arms):
        m._channels()
    wanted = [fid_of(arm, k, seed) for arm in arms for seed in seeds for k in ROTATIONS]
    for seed in seeds:
        for k in ROTATIONS:
            d = draw(k, seed)
            log("draw rotation", k, "seed", seed, "turns", len(d), "dates", d.date.nunique(), "periods", h.periods(d))
    results = defaultdict(list)
    path = HERE / "fits.jsonl"
    if path.exists():
        for line in path.read_text().splitlines():
            r = json.loads(line)
            results[r["fit"]].append(r)
    pending = deque()
    for fid in wanted:
        done = {r["start"] for r in results[fid]}
        pending.extend(("fit", fid, i) for i in range(8) if i not in done)
        if len(done) == 8:
            best = min(results[fid], key=lambda r: r["cost"])
            for part in ("check", "train"):
                arm, k, seed = parse(fid)
                if not (HERE / "eval" / f"{arm}_r{k}_{seed}_{part}.pkl").exists():
                    pending.append(("eval", fid, best["xs"], best["opt"], part))
    inflight = {}
    with ProcessPoolExecutor(WORKERS, mp_context=get_context("fork")) as pool, open(path, "a") as f:
        while pending or inflight:
            while pending and len(inflight) < WORKERS:
                job = pending.popleft()
                future = pool.submit(fit_job, job[1], job[2]) if job[0] == "fit" else pool.submit(eval_job, *job[1:])
                inflight[future] = job
            done, _ = wait(inflight, return_when=FIRST_COMPLETED)
            for future in done:
                job = inflight.pop(future)
                try:
                    out = future.result()
                except Exception:
                    log("ERROR in", job[:3], traceback.format_exc())
                    continue
                if job[0] == "fit":
                    f.write(json.dumps(out) + "\n")
                    f.flush()
                    results[out["fit"]].append(out)
                    log("fit", out["fit"], "start", out["start"], f"obj {out['rmse']:.4f} nfev {out['nfev']} status {out['status']}",
                        f"{out['seconds']:.0f} s", {name: round(v, 3) for name, v in out["values"].items()})
                    if len(results[out["fit"]]) == 8:
                        best = min(results[out["fit"]], key=lambda r: r["cost"])
                        for part in ("train", "check"):
                            pending.appendleft(("eval", out["fit"], best["xs"], best["opt"], part))
                else:
                    log("evaluated", out[0], out[1], f"{out[2]:.0f} s")
    log("DONE", wanted)


if __name__ == "__main__":
    if sys.argv[1] == "gates":
        gates()
    elif sys.argv[1] == "fit":
        cut = sys.argv.index("--seeds")
        fit(sys.argv[2:cut], [int(s) for s in sys.argv[cut + 1:]])
