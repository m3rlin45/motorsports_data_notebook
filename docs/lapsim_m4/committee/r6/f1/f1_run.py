"""F1: V1's recipe with flagged turns removed from the fit frame. Usage: f1_run.py ROTATION SEED"""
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
fit, check = h.rotation(df, k)
w = merit.windows().set_index("window_id")
slide = fit.window_id.map(w.counter_s).to_numpy() >= merit.SLIDE_S
clean = fit[~slide]
print(f"r{k} seed {seed}: fit frame {len(fit)} turns, {int(slide.sum())} flagged removed, {len(clean)} left", flush=True)
formula = h.formula_fit(clean)
sample = h.draw(clean, 40, seed)
print("draw", len(sample), "turns", sample.groupby(["kind", "period"]).size().to_dict(), flush=True)
fits, spec = c.fit(sample, c.A, loss="score", workers=8, rear_grip=2.0, rear_stiffness=35.0)
best = min(fits, key=lambda r: r["cost"])
print("objectives", [round(float(r["rmse"]), 4) for r in fits], "values", {a: round(float(b), 3) for a, b in best["values"].items()}, flush=True)
xs = {p: np.asarray(x, dtype=float) for p, x in best["xs"].items()}
out = dict(fit=f"F1/r{k}/{seed}", values=best["values"], xs={p: list(x) for p, x in xs.items()}, objectives=[float(r["rmse"]) for r in fits],
           check=h.evaluate(check, xs, c.A, formula=formula), train=h.evaluate(clean, xs, c.A, formula=formula))
with open(COMMITTEE / "r6" / "f1" / "eval" / f"F1_r{k}_{seed}.pkl", "wb") as f:
    pickle.dump(out, f)
print(f"done {time.monotonic() - t0:.0f} s", flush=True)
