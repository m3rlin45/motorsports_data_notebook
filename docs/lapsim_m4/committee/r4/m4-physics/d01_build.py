"""m4-physics, round 4. Read-only diagnostic table: V1's saved fits re-simulated on the development check dates,
with the extra measured channels, one record per window. No fit. Run from the m4-base worktree root with uv run --no-sync.
Writes r4/m4-physics/samples.pkl (derived; can be deleted)."""
import sys
from concurrent.futures import ProcessPoolExecutor
from multiprocessing import get_context
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).parent
COMMITTEE = HERE.parent.parent
sys.path.insert(0, str(COMMITTEE / "data"))


def one(k):
    import candidate as c
    import harness as h
    import merit

    e = pd.read_pickle(COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")
    _, check = h.rotation(h.dev(), k)
    extra = merit.extra()
    rows = []
    for r, case in zip(check.itertuples(), h.prepare(check, c.A)):
        turn = case.turn
        x6 = np.asarray(e["xs"][case.period], dtype=float)
        out = h.run(case, x6, c.A)
        f = lambda col: np.interp(turn.t, case.grid, out[:, col]).astype(np.float32)
        x = extra.loc[r.window_id]
        g = lambda name: None if x[name] is None else np.asarray(x[name], dtype=np.float32)
        rows.append(dict(window_id=r.window_id, rot=k, date=r.date, sid=r.sid, circuit=r.circuit, kind=r.kind, period=r.period,
                         t=(turn.t - turn.t[0]).astype(np.float32), speed=turn.speed.astype(np.float32), steer=turn.steer.astype(np.float32),
                         yaw=turn.yaw.astype(np.float32), bank=None if turn.bank is None else turn.bank.astype(np.float32),
                         grade=None if turn.grade is None else turn.grade.astype(np.float32),
                         effort=h.effort_of(turn).astype(np.float32), pred=np.rad2deg(f(2)), mv=f(1), mfyf=f(11), mfxr=f(12), mfyr=f(13),
                         lat_g=g("lat_g"), long_g=g("long_g"), throttle=g("throttle"), brake=g("brake"), rpm=g("rpm"), gear=g("gear"),
                         lat_acc=g("lat_acc"), px=g("x"), py=g("y"), lap=g("lap"), ratio=x6[0], delay=x6[1], fgrip=x6[4], fstiff=x6[5]))
    return pd.DataFrame(rows)


if __name__ == "__main__":
    with ProcessPoolExecutor(3, mp_context=get_context("spawn")) as pool:
        t = pd.concat(list(pool.map(one, (1, 2, 3))), ignore_index=True)
    t.to_pickle(HERE / "samples.pkl")
    import merit
    sse = t.assign(sse=[float(((p - y) ** 2).sum()) for p, y in zip(t.pred, t.yaw)])
    pd.set_option("display.width", 200)
    print(len(t), "windows", t.date.nunique(), "dates")
    print(merit.merit(sse).round(2).to_string())
    for c in ("lat_g", "long_g", "throttle", "brake", "rpm", "gear", "bank", "grade", "px"):
        print(c, "present in", int(t[c].map(lambda v: v is not None and bool(np.isfinite(v).mean() > 0.9)).sum()))
