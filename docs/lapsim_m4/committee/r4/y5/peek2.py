"""Y5, before the header: what the saved V1 files hold (no new score)."""
import sys, pickle
from pathlib import Path
import numpy as np, pandas as pd
COMMITTEE = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(COMMITTEE / "data"))
import merit
pd.set_option("display.width", 220)
e = pd.read_pickle(COMMITTEE / "r2/z3/eval/V1_r1_814.pkl")
print(e.keys(), e["xs"]); print(e["check"].columns.tolist(), len(e["check"]), len(e["train"]))
dc = pd.read_pickle(COMMITTEE / "chair_target_dc.pkl")
print(type(dc), getattr(dc, "columns", None), len(dc))
w = merit.windows(); print(w.columns.tolist(), len(w), w.group.value_counts().to_dict(), (w.counter_s >= 0.3 - 1e-9).sum(), ((w.counter_s >= 0.12 - 1e-9) & (w.counter_s < 0.3 - 1e-9)).sum(), (w.counter_s >= 0.3).sum(), (w.counter_s >= 0.12).sum())
print(sorted(w.counter_s.unique())[:12])
ex = merit.extra()
print("has_gear", ex.has_gear.value_counts().to_dict(), "has_rpm", ex.has_rpm.value_counts().to_dict(), "throttle_channel", ex.throttle_channel.value_counts().to_dict(), "brake_channel", ex.brake_channel.value_counts().to_dict())
bad = {n: int(sum((a is None) or (not np.isfinite(np.asarray(a, float)).all()) for a in ex[n])) for n in ("throttle", "brake", "gear", "rpm", "lat_g", "long_g")}
print("windows with a missing or nonfinite value", bad, "of", len(ex))
