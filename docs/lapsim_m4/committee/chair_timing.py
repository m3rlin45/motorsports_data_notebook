
import sys, time
sys.path.insert(0, "/home/dev/worktrees/motorsports_data_notebook/m4-base/workspace/lapsim/m4/committee/data")
from loader import train
from motorsports_data_notebook.tire_model.lapsim import bicycle
import numpy as np
df = train(0)
t0 = time.monotonic()
tires, losses = bicycle.fit(list(df.turn), "Inferno 86", "stable")
print("fit seconds", round(time.monotonic() - t0, 1))
print("losses", np.round(losses, 4))
print({k: [round(float(x), 4) for x in (v.ratio, v.delay, v.rear_grip, v.rear_stiffness, v.front_grip, v.front_stiffness)] for k, v in tires.items()})
