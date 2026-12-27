"""Chair. Extra measured channels for the development turns only (27 dates): data/dev_extra.pkl.

Run from the m4-base worktree root. One row per development window, arrays on the turn's own clock (same length as turn.t).
"""
import sys
from pathlib import Path

import numpy as np
import pandas as pd

sys.path.insert(0, "scripts")
import resume_m4  # noqa: E402
from motorsports_data_notebook.tire_etl.paths import default_dataset_root  # noqa: E402
from motorsports_data_notebook.tire_model.lapsim.cli import default_workspace  # noqa: E402

out = Path(sys.argv[1])
sys.path.insert(0, str(out / "data"))
import harness as h  # noqa: E402

dev = h.dev()
ids = set(dev.window_id)
data = resume_m4.windows(default_dataset_root(), default_workspace() / "cache")
data = data[data.window_id.isin(ids)]
assert len(data) == len(ids), (len(data), len(ids))
rows = []
for r in data.itertuples():
    sig, turn = r.sig, r.turn
    g = sig.geom
    a = int(np.searchsorted(g.t, turn.t[0]))
    n = len(turn.t)
    assert np.allclose(g.t[a:a + n], turn.t), r.window_id
    sl = slice(a, a + n)
    def take(x):
        return None if x is None else np.asarray(x[sl], dtype=float)
    rows.append(dict(window_id=r.window_id, date=r.date, sid=r.sid, kind=r.kind,
                     lat_g=take(sig.lat_g), long_g=take(sig.long_g), throttle=take(sig.throttle), brake=take(sig.brake),
                     rpm=take(sig.rpm), gear=take(sig.gear), lat_acc=take(sig.lat_acc), long_acc=take(sig.long_acc),
                     lat_tyre=take(sig.lat_tyre), x=take(g.x), y=take(g.y), course=take(g.course), lap=take(g.lap_num),
                     lat_g_doppler=take(g.lat_g_doppler), lat_g_position=take(g.lat_g_position),
                     raw_yaw=take(sig.raw_yaw), session_start=float(g.t[0]),
                     throttle_channel=sig.info.get("throttle_channel", ""), brake_channel=sig.info.get("brake_channel", ""),
                     has_rpm=bool(sig.info.get("has_rpm", False)), has_gear=bool(sig.info.get("has_gear", False)), mu=sig.info.get("mu")))
extra = pd.DataFrame(rows)
assert set(extra.date) == set(dev.date) and extra.window_id.is_unique
extra.to_pickle(out / "data" / "dev_extra.pkl")
print(len(extra), "windows", extra.date.nunique(), "dates")
for c in ("lat_g", "long_g", "throttle", "brake", "rpm", "gear", "lat_acc", "long_acc", "course", "lat_g_doppler", "lat_g_position"):
    have = extra[c].map(lambda v: v is not None and bool(np.isfinite(v).mean() > 0.9))
    print(f"{c}: present in {int(have.sum())} windows, {extra.date[have].nunique()} dates")
print(extra.throttle_channel.value_counts().to_dict(), extra.brake_channel.value_counts().to_dict(), extra.has_rpm.mean(), extra.has_gear.mean())
