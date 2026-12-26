"""Y5, descriptive tables beside the report (nothing here is a score): V1's saved values and objectives beside the arms';
how much deceleration arm A's rule moves; how far arm B's fitted k scales the rear stiffness, by regime."""
import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y5model as m  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402

pd.set_option("display.width", 250, "display.max_columns", 80)
G = h.G
records = [json.loads(line) for line in (HERE / "fits.jsonl").read_text().splitlines()]
z3 = pd.read_csv(m.COMMITTEE / "r2" / "z3" / "summary.csv").set_index("fit")
rows = []
for k in (1, 2, 3):
    saved = pd.read_pickle(m.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")["xs"]
    base = dict(arm="V1 (saved)", rotation=k, objective=z3.objective[f"V1/r{k}/814"], ratio=saved["Inferno 86 A"][0], delay=saved["Inferno 86 A"][1],
                **{f"front_grip_{p[-1]}": saved[p][4] for p in sorted(saved)}, **{f"front_stiffness_{p[-1]}": saved[p][5] for p in sorted(saved)})
    rows.append(base)
    for arm in ("A", "B"):
        best = min((r for r in records if r["fit"] == f"{arm}/r{k}/814"), key=lambda r: r["cost"])
        row = dict(arm=arm, rotation=k, objective=best["rmse"], **best["values"])
        row["objective_vs_V1_pct"] = 100 * (best["rmse"] / base["objective"] - 1)
        for p in "ABC":
            row[f"front_grip_{p}_vs_V1_pct"] = 100 * (row[f"front_grip_{p}"] / base[f"front_grip_{p}"] - 1)
        rows.append(row)
print("== Fitted values and fit-sample objective beside V1's saved fits (seed 814)")
print(pd.DataFrame(rows).round(4).to_string(index=False))

dev = h.dev().set_index("window_id")
extra = m._channels()
w = merit.windows().set_index("window_id")
acc = {key: 0.0 for key in ("fixes", "brake_fix", "engine_fix", "body_fix", "drive_fix", "brake", "engine", "body")}
for wid, turn in dev.turn.items():
    demand, brake, engine, body = m.book(turn, *extra[wid])
    acc["fixes"] += len(demand); acc["drive_fix"] += int((demand >= 0).sum())
    for name, part in (("brake", brake), ("engine", engine), ("body", body)):
        acc[name] += float(part.sum()); acc[name + "_fix"] += int((part > 0).sum())
total = acc["brake"] + acc["engine"] + acc["body"]
print("\n== Arm A's booking over the", len(dev), "development turns: share of fixes / share of the tires' deceleration (after drag)")
print(f"drive (T >= 0): {100 * acc['drive_fix'] / acc['fixes']:.1f}% of fixes")
for name, label in (("brake", "brake pressed: split by the bias"), ("engine", "no brake, off throttle, in gear: rear"), ("body", "no brake, on throttle or gear 0: body")):
    print(f"{label}: {100 * acc[name + '_fix'] / acc['fixes']:.1f}% of fixes, {100 * acc[name] / total:.1f}% of deceleration")

print("\n== Arm B: rear stiffness scale 1 / (1 + k |Fx rear| / rear load) at the fitted k, gripping check turns, from the saved rear force and V1's load rule")
ex = merit.extra()
parts = []
for k in (1, 2, 3):
    e = pd.read_pickle(HERE / "eval" / f"B_r{k}_814_check.pkl")
    kk = e["opt"][5]
    for r in e["pred"].itertuples():
        if w.group[r.window_id] != "gripping":
            continue
        turn = dev.turn[r.window_id]
        gx = h.effort_of(turn) / G
        rload = G - G * np.clip(h.GEO[1] - h.GEO[2] * gx, 0, 1)
        use = np.abs(r.rear_fx.astype(float)) / rload
        parts.append(pd.DataFrame(dict(scale=1 / (1 + kk * use), use=use, lat=np.abs(np.asarray(ex.lat_g[r.window_id], float)), lon=np.asarray(ex.long_g[r.window_id], float))))
f = pd.concat(parts, ignore_index=True)
f["latb"] = pd.cut(f.lat, [0, 0.3, 0.6, 0.9, 1.1, 2]); f["lonb"] = pd.cut(f.lon, [-2, -0.6, -0.3, -0.1, 0.1, 0.25, 2])
print("mean |Fx rear| / rear load:"); print(f.groupby(["latb", "lonb"], observed=True).use.mean().unstack("lonb").round(2).to_string())
print("mean scale:"); print(f.groupby(["latb", "lonb"], observed=True).scale.mean().unstack("lonb").round(3).to_string())
