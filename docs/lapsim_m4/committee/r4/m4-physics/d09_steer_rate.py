"""m4-physics, round 4. Gripping turns: V1's error while the steering moves fast, split by whether the wheel is being
wound on or wound off (turn-signed). Reads samples.pkl. Diagnostic."""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
sys.path.insert(0, str(HERE.parent.parent / "data"))
import merit

pd.set_option("display.width", 250)
t = pd.read_pickle(HERE / "samples.pkl").join(merit.windows().set_index("window_id")[["group"]], on="window_id")
t = t[t.group == "gripping"]
e = np.concatenate([(r.pred - r.yaw).astype(float) for r in t.itertuples()]); yaw = np.concatenate(list(t.yaw)).astype(float)
sr = np.concatenate([np.gradient(r.steer.astype(float), r.t.astype(float)) for r in t.itertuples()]); steer = np.concatenate(list(t.steer)).astype(float)
s = np.sign(yaw)
d = pd.DataFrame(dict(e2=e**2, es=e * s, on=sr * s, steer=steer * s, yaw=yaw * s))
d["band"] = pd.cut(d.on, [-1e5, -150, -60, -20, 20, 60, 150, 1e5], labels=["off > 150", "off 60-150", "off 20-60", "held", "on 20-60", "on 60-150", "on > 150"])
g = d.groupby("band", observed=True).agg(fixes=("e2", "size"), sse=("e2", "sum"), bias=("es", "mean"), rms=("e2", lambda v: np.sqrt(v.mean())), steer=("steer", "median"), yaw=("yaw", "median"))
g["fixes %"] = 100 * g.fixes / len(d); g["sse %"] = 100 * g.sse / d.e2.sum()
print("gripping turns; steering rate signed by the direction of the measured yaw (on = towards more lock into the turn); bias + = model turns more")
print(g[["fixes %", "sse %", "bias", "rms", "steer", "yaw"]].round(2).to_string())
