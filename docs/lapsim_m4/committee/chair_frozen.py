"""Chair only: the frozen candidate's fit procedure and the freeze rule's fit-side checks.

Shared by chair_stage1.py (outer-fold fits, no scores), chair_stage2.py (the single held-out read) and chair_chrono.py.
The candidate is read from r3/candidate.json, written and hashed at the freeze.
"""
import json
import sys
from pathlib import Path

import numpy as np

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE / "data"))

import candidate as c  # noqa: E402
import harness as h  # noqa: E402

NAMES = ("ratio", "delay", "rear_grip", "rear_stiffness", "front_grip", "front_stiffness")


def spec():
    return json.loads((HERE / "r3" / "candidate.json").read_text())


def procedure(train, workers=8):
    s = spec()
    opt = h.options(p=s["p"], q=s["q"])
    sample = h.draw(train, s["per_cell"], s["seed"])
    fits, layout = c.fit(sample, opt, loss=s["loss"], rear_grip=s["rear_grip"], rear_stiffness=s["rear_stiffness"],
                         stiff_upper=s["stiff_upper"], max_nfev=s["max_nfev"], workers=workers)
    return fits, layout, opt


def _inside(ranges):
    limit = lambda k: 0.010 if k == "delay" else 0.01 if k in ("objective", "ratio") else 0.03  # noqa: E731
    return {k: v for k, v in ranges.items() if v > limit(k)}


def checks(fits, layout, opt, train):
    """Items 2, 3 (training frame), 4 and 6 of r2/freeze-rule.md for one fit. Returns a flat dict; "ok" is the verdict."""
    best = fits[0]
    spread = c.spread(fits)
    reach = c.reaching(fits)
    screen = c.screen(train, best["xs"], opt)
    out = dict(objective=best["rmse"], third=fits[2]["rmse"], within_1pct=reach["within"], at_budget=reach["at_budget"],
               best_at_budget=bool(best["status"] == 0), bounds=",".join(c.bounds_hit(best["theta"], layout)),
               spread_best_three=json.dumps({k: round(v, 4) for k, v in _inside(spread["best_three"]).items()}),
               spread_within_1pct=json.dumps({k: round(v, 4) for k, v in _inside(spread["within_1pct"]).items()}),
               **{k: v for k, v in screen.items() if k != "turns"})
    values = best["values"]
    rigid = False
    if "rear_stiffness" in values:
        fronts = [v for k, v in values.items() if k.startswith("front_stiffness")]
        rigid = values["rear_stiffness"] >= 81 or values["rear_stiffness"] >= 2 * min(fronts)
    out["rigid"] = bool(rigid)
    out["item2"] = out["bounds"] == ""
    out["item3"] = all(v == 0 for k, v in screen.items() if k != "turns")
    out["item4"] = (not out["best_at_budget"] and not _inside(spread["best_three"]) and not _inside(spread["within_1pct"])
                    and reach["within"] >= 4)
    out["item6"] = not rigid
    out["ok"] = bool(out["item2"] and out["item3"] and out["item4"] and out["item6"])
    for period, x in best["xs"].items():
        out.update({f"{period[-1]}_{k}": float(v) for k, v in zip(NAMES, x)})
    return out
