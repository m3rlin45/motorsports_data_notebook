"""F3: as F2, with the classes of rule D1 (direction change by yaw reversal) in the draw's cells. Usage: f3_run.py ROTATION SEED"""
import pandas as pd
import pickle, sys, time
from pathlib import Path
import numpy as np
COMMITTEE = Path("/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee")
sys.path.insert(0, str(COMMITTEE / "data"))
import candidate as c
import harness as h
import merit
k, seed = int(sys.argv[1]), int(sys.argv[2])
t0 = time.monotonic()
df = h.dev()
df["kind"] = df.window_id.map(pd.read_pickle(COMMITTEE / "r6" / "f3" / "classes.pkl").D1).to_numpy()
assert df.kind.notna().all()
fit, check = h.rotation(df, k)
S = pd.read_pickle(COMMITTEE / "r6" / "recut_S.pkl").set_index("window_id").S
slide = fit.window_id.map(S).to_numpy().astype(bool)
clean = fit[~slide]
print(f"r{k} seed {seed}: fit frame {len(fit)} turns, {int(slide.sum())} flagged removed, {len(clean)} left", flush=True)
formula = h.formula_fit(clean)
sample = h.draw(clean, 40, seed)
print("draw", len(sample), "turns", sample.groupby(["kind", "period"]).size().to_dict(), flush=True)
fits, spec = c.fit(sample, c.A, loss="score", workers=8, rear_grip=2.0, rear_stiffness=35.0)
best = min(fits, key=lambda r: r["cost"])
print("objectives", [round(float(r["rmse"]), 4) for r in fits], "values", {a: round(float(b), 3) for a, b in best["values"].items()}, flush=True)
xs = {p: np.asarray(x, dtype=float) for p, x in best["xs"].items()}
out = dict(fit=f"F3/r{k}/{seed}", values=best["values"], xs={p: list(x) for p, x in xs.items()}, objectives=[float(r["rmse"]) for r in fits],
           check=h.evaluate(check, xs, c.A, formula=formula), train=h.evaluate(clean, xs, c.A, formula=formula))
with open(COMMITTEE / "r6" / "f3" / "eval" / f"F3_r{k}_{seed}.pkl", "wb") as f:
    pickle.dump(out, f)
print(f"done {time.monotonic() - t0:.0f} s", flush=True)
