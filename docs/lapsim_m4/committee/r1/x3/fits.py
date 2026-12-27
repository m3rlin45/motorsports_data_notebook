"""X3 parts (b), (c), (d) with the control and the p = q = 0.5 reference: all fits and their evaluations.
One process per start (6 at a time). Results accumulate in out/fits.pkl; evaluation tables in out/tables/.
Run from the worktree: uv run --no-sync python <this file> [workers] [minutes]."""
import pickle
import sys
import time
from itertools import product
from multiprocessing import get_context

import numpy as np

from x3lib import A_OPT, K57, OUT, RATIOS, h

WORKERS = int(sys.argv[1]) if len(sys.argv) > 1 else 6
LIMIT = 60.0 * float(sys.argv[2]) if len(sys.argv) > 2 else 1e9  # no new batch of fits is started after this many seconds
T0 = time.monotonic()
LAWS = {"shipped": h.SHIPPED, "half": A_OPT}  # "half": p = q = 0.5
LO_FIXED, HI_FIXED = [0.0, 0.6, 3.0] + [0.6, 3.0] * 3, [0.3, 2.0, 45.0] + [2.0, 45.0] * 3
LO_TWO, HI_TWO = [0.0, 0.6, 3.0, 0.6, 0.6, 0.6], [0.3, 2.0, 45.0, 2.0, 2.0, 2.0]

df = h.dev()
NAMES = h.periods(df)
ROT = {}
for k in (1, 2, 3):
    fit_df, check_df = h.rotation(df, k)
    drop = np.array([h.speed_drop(t) for t in fit_df.turn])
    pool_c = fit_df[drop <= 15].reset_index(drop=True)
    ROT[k] = dict(fit=fit_df, check=check_df, S=h.draw(fit_df, 20, 814), Sc=h.draw(pool_c, 20, 814), formula=h.formula_fit(fit_df),
                  removed=int((drop > 15).sum()))
    assert h.periods(ROT[k]["S"]) == NAMES and h.periods(ROT[k]["Sc"]) == NAMES
    print("rotation", k, "fit", len(fit_df), "check", len(check_df), "S", len(ROT[k]["S"]), "pool for (c)", len(pool_c), "removed", ROT[k]["removed"],
          "S turns with drop over 15:", int(sum(h.speed_drop(t) > 15 for t in ROT[k]["S"].turn)), flush=True)
A = pickle.load(open(OUT / "a.pkl", "rb"))


def expander(spec):
    opt = LAWS[spec["law"]]
    if spec["mode"] == "std":
        return lambda theta: (h.expand_standard(theta, NAMES), opt)
    if spec["mode"] == "fixed":
        ratio = spec["ratio"]
        return lambda theta: ({p: np.r_[ratio, theta[:3], theta[3 + 2 * i : 5 + 2 * i]] for i, p in enumerate(NAMES)}, opt)
    ratio, K = spec["ratio"], spec["K"]  # two-stage: theta = delay, rear grip, rear stiffness, front grips

    def expand(theta):
        return {p: np.r_[ratio, theta[:3], theta[3 + i], 1.0 / (K[i] / (K57 * ratio) + 1.0 / theta[2])] for i, p in enumerate(NAMES)}, opt

    return expand


def run_fit(spec):
    sample = ROT[spec["rot"]][spec["sample"]]
    began = time.monotonic()
    if spec["mode"] == "std":
        res = h.fit(sample, LAWS[spec["law"]], starts=[spec["start"]])[0]
    else:
        lower, upper = (LO_FIXED, HI_FIXED) if spec["mode"] == "fixed" else (LO_TWO, HI_TWO)
        res = h.fit(sample, LAWS[spec["law"]], starts=[spec["start"]], expand=expander(spec), lower=lower, upper=upper)[0]
    res.update(spec=spec, seconds=time.monotonic() - began)
    return res


def run_eval(job):
    group, spec, theta, frame = job
    xs, opt = expander(spec)(np.asarray(theta, dtype=float))
    r = ROT[spec["rot"]]
    began = time.monotonic()
    table = h.evaluate(r[frame], xs, opt, formula=r["formula"] if frame == "check" else None)
    table.to_pickle(OUT / "tables" / f"{group.replace('/', '_')}_{frame}.pkl")
    return group, frame, time.monotonic() - began


def spec_of(rot, law, mode, start, sample="S", ratio=None, K=None, tag=""):
    return dict(rot=rot, law=law, mode=mode, start=np.asarray(start, dtype=float), sample=sample, ratio=ratio, K=K, tag=tag)


def group_of(spec):
    if spec["mode"] == "std":
        return f"r{spec['rot']}/" + ("c" if spec["sample"] == "Sc" else "control" if spec["law"] == "shipped" else "A0")
    if spec["mode"] == "fixed":
        return f"r{spec['rot']}/b/{spec['law']}/{spec['ratio']}"
    return f"r{spec['rot']}/d/{spec['law']}"


DONE = pickle.load(open(OUT / "fits.pkl", "rb")) if (OUT / "fits.pkl").exists() else dict(fits=[], evals=[])


def batch(pool, specs, evals):
    """Run fit starts and evaluation jobs together; skip what an earlier run already saved."""
    have = {(group_of(f["spec"]), f["spec"]["tag"]) for f in DONE["fits"]}
    specs = [s for s in specs if (group_of(s), s["tag"]) not in have]
    evals = [e for e in evals if (e[0], e[3]) not in {(g, fr) for g, fr, _ in DONE["evals"]}]
    print(f"[{time.monotonic() - T0:6.0f}s] batch: {len(specs)} fit starts, {len(evals)} evaluations", flush=True)
    pending = [pool.apply_async(run_fit, (s,)) for s in specs] + [pool.apply_async(run_eval, (e,)) for e in evals]
    for p in pending:
        r = p.get()
        if isinstance(r, dict):
            DONE["fits"].append(r)
            print(f"[{time.monotonic() - T0:6.0f}s] {group_of(r['spec'])} {r['spec']['tag']}: rmse {r['rmse']:.4f} nfev {r['nfev']} status {r['status']} "
                  f"{r['seconds']:.0f}s theta {np.round(r['theta'], 3)}", flush=True)
        else:
            DONE["evals"].append(r)
        pickle.dump(DONE, open(OUT / "fits.pkl", "wb"))


def best(group):
    return min((f for f in DONE["fits"] if group_of(f["spec"]) == group), key=lambda f: f["cost"])


def evals_for(groups):
    return [(g, best(g)["spec"], best(g)["theta"], frame) for g in groups for frame in ("check", "fit")]


if __name__ == "__main__":
    stable = h.stable_starts(3)
    pickle.dump({k: dict(S=list(ROT[k]["S"].window_id), Sc=list(ROT[k]["Sc"].window_id), removed=ROT[k]["removed"]) for k in ROT}, open(OUT / "samples.pkl", "wb"))
    with get_context("fork").Pool(WORKERS) as pool:
        # controls and p = q = 0.5 references
        free = [spec_of(k, law, "std", s, tag=f"start{i}") for k in (1, 2, 3) for law in LAWS for i, s in enumerate(stable)]
        batch(pool, free, [])
        f = best("r1/control")
        print("ROTATION 1 CONTROL:", round(f["rmse"], 4), np.round(f["theta"], 4), "all starts:",
              sorted(round(x["rmse"], 4) for x in DONE["fits"] if group_of(x["spec"]) == "r1/control"), flush=True)
        groups_free = [f"r{k}/{name}" for k in (1, 2, 3) for name in ("control", "A0")]
        # (b) ratio profile
        prof = []
        for k, (law, name), ratio in product((1, 2, 3), (("shipped", "control"), ("half", "A0")), RATIOS):
            warm = np.clip(best(f"r{k}/{name}")["theta"][1:], np.array(LO_FIXED) + 1e-9, np.array(HI_FIXED) - 1e-9)
            grid = np.r_[0.075, 1.9, 40.0, [h.MU, 30.0] * 3]
            prof += [spec_of(k, law, "fixed", warm, ratio=ratio, tag="W"), spec_of(k, law, "fixed", grid, ratio=ratio, tag="G")]
        if time.monotonic() - T0 < LIMIT:
            batch(pool, prof, evals_for(groups_free))
        groups_b = sorted({group_of(s) for s in prof} & {group_of(f["spec"]) for f in DONE["fits"]})
        # (c) pool without the windows with a speed drop over 15 m/s; (d) two-stage
        part_c = [spec_of(k, "shipped", "std", s, sample="Sc", tag=f"start{i}") for k in (1, 2, 3) for i, s in enumerate(stable)]
        part_d = []
        for k, law in product((1, 2, 3), LAWS):
            a = A["rotations"][k]["primary"]
            for i, (rear, stiff, grips) in enumerate(product([1.6, 1.9], [25.0, 40.0], [[h.MU] * 3, list(np.clip(a["muf"], 0.6 + 1e-6, 2.0 - 1e-6))])):
                part_d.append(spec_of(k, law, "two", np.r_[0.075, rear, stiff, grips], ratio=float(a["ratio"][0]), K=[float(x) for x in a["K"]], tag=f"start{i}"))
        if time.monotonic() - T0 < LIMIT:
            batch(pool, part_c + part_d, evals_for(groups_b))
        else:
            batch(pool, [], evals_for(groups_b))
        rest = sorted({group_of(s) for s in part_c + part_d} & {group_of(f["spec"]) for f in DONE["fits"]})
        batch(pool, [], evals_for(rest))
    print(f"wall {time.monotonic() - T0:.0f} s", flush=True)
