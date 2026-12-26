"""W3 step 2: score every arm on the check dates of the three rotations and save the per-turn table. Usage:
w03_score.py SEED [--arms=A0,A0x,...] [--debug]
Writes out/score_<seed>.pkl and out/points_<seed>.csv. The tables are made by w04_tables.py from that file.
--debug: plumbing on Y3's 200 debug turns with rules built on those turns (rules_debug/), nothing else."""
import sys

import numpy as np
import pandas as pd

import w3lib as W
import w3score as Q
from w3lib import L, S


def debug_rules():
    folder = W.HERE / "rules_debug"
    sim = L.load(W.Y3 / "sim" / "debug.pkl")
    circ = W.circuit_of(sim)
    for name in ("A0", "B", "N0"):
        for hold in ["all"] + W.CIRCUITS:
            path = folder / f"814_r1_{name}_{hold}.pkl"
            if path.exists():
                continue
            rule = W.build(sim if hold == "all" else W.subset(sim, circ != hold), name, 814, shape=name != "N0")
            rule.update(rotation=1, holdout=None if hold == "all" else hold)
            L.save(rule, path)
    return folder


if __name__ == "__main__":
    seed = int(sys.argv[1])
    debug = "--debug" in sys.argv
    arms = next((a.split("=")[1].split(",") for a in sys.argv if a.startswith("--arms=")), Q.ALL_814 if seed == 814 else Q.OTHER)
    arms = ["V1"] + [a for a in arms if a != "V1"]
    if "C" not in arms:
        arms.append("C")
    on = S.onsets()
    folder = debug_rules() if debug else None
    names = sorted({a.rstrip("bxu") for a in arms if a in Q.LEARNED})
    tables, points = [], []
    for k in ((1,) if debug else (1, 2, 3)):
        sim = L.load(W.Y3 / "sim" / ("debug.pkl" if debug else f"{seed}_r{k}_check.pkl"))
        rules = Q.load_rules(seed, k, names, folder)
        y3rules = {n: (L.load(W.Y3 / "rules" / (f"debug_{n}.pkl" if debug else f"{seed}_r{k}_{n}.pkl"))) for n in ("A0", "B") if n in names}
        outs = Q.run_arms(sim, rules, y3rules, on, arms)
        t = Q.window_table(sim, outs, on, [a for a in arms if a in Q.LEARNED])
        saved = L.v1_fit(k, seed)["train" if debug else "check"].set_index("window_id")
        t["sse_saved"] = saved.loc[t.window_id, "sse"].to_numpy()
        t["sse_formula"] = saved.loc[t.window_id, "sse_formula"].to_numpy()
        t["rotation"] = k
        t["circuit"] = W.circuit_of(sim)
        tables.append(t)
        for (name, hold), rule in rules.items():
            row = dict(rotation=k, name=name, holdout=hold, turns=rule["turns"], dates=rule["dates"], candidates=rule["candidates"], positives=rule["positives"],
                       th_on=rule["point"][0], th_off=rule["point"][1], n_on=rule["point"][2], repro=rule.get("repro", np.nan), repro_point=rule.get("repro_point", np.nan))
            if hold == "all" and name in y3rules:
                row.update(y3_th_on=y3rules[name]["point"][0], y3_th_off=y3rules[name]["point"][1], y3_n_on=y3rules[name]["point"][2])
            if "shape_point" in rule:
                row.update({"x_" + n: v for n, v in zip(W.SHAPE_NAMES, rule["shape_point"])}, nesting=rule["nesting"])
                sel = rule["shape_selection"]
                best = sel[(sel[W.SHAPE_NAMES].to_numpy() == rule["shape_point"]).all(axis=1)]
                if len(best):
                    row.update(fit_all_x=float(best["all"].iloc[0]), fit_sliding_x=float(best.sliding.iloc[0]), fit_fire_grip_x=float(best.fire_grip.iloc[0]))
            hs = rule["selection"]
            hb = hs[(hs.th_on == rule["point"][0]) & (hs.th_off == rule["point"][1]) & (hs.n_on == rule["point"][2])]
            if len(hb):
                row.update(fit_all=float(hb["all"].iloc[0]), fit_sliding=float(hb.sliding.iloc[0]), fit_fire_grip=float(hb.fire_grip.iloc[0]))
            row.update(fit_all_V1=rule["base"]["all"], fit_sliding_V1=rule["base"]["sliding"])
            points.append(row)
        print("rotation", k, "done", flush=True)
    table = pd.concat(tables, ignore_index=True)
    tag = "debug" if debug else "score"
    table.to_pickle(W.HERE / "out" / f"{tag}_{seed}.pkl")
    pd.DataFrame(points).to_csv(W.HERE / "out" / f"{tag.replace('score', 'points')}_{seed}.csv", index=False)
    print("saved", len(table), "turns,", table.date.nunique(), "dates, arms", arms)
