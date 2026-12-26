"""W2 debugging before the header: structure of Y3's saved debug simulation (200 turns of rotation 1's fit frame) only."""
import sys
from pathlib import Path
import numpy as np, pandas as pd
HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y3lib as L
Y3 = L.COMMITTEE / "r4" / "y3"
sim = L.load(Y3 / "sim" / "debug.pkl")
meta = sim["meta"]
print({k: (v.shape if hasattr(v, "shape") else type(v)) for k, v in sim.items()})
print(meta.head().to_string())
w = L.merit.windows().set_index("window_id").loc[meta.window_id]
print(w.columns.tolist())
print(w.group.value_counts().to_dict(), w.kind.value_counts().to_dict(), w.circuit.value_counts().to_dict())
print("samples per turn quantiles", meta.samples.quantile([0, .25, .5, .75, 1]).tolist())
ids = (HERE / "debug_ids.txt").read_text().split("\n")
print(len(ids), set(ids) == set(meta.window_id))
print("mu_f", meta.mu_f.unique(), "gy range", np.abs(sim["gy"]).max(), "fyf/g max", np.abs(sim["fyf"]).max() / L.G, "fyr/g max", np.abs(sim["fyr"]).max() / L.G)
