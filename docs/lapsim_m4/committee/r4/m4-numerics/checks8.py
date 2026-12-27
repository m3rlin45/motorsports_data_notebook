
"""m4-numerics, round 4. Read-only: where V1's error sits on gripping turns, by longitudinal phase, lateral g, steering rate
and rear wheel slip (definition as in checks7). signed = mean of |model| - |gyro| in deg/s (negative: the model turns less)."""
from pathlib import Path
import numpy as np
import pandas as pd
import harness as h, merit

HERE = Path(__file__).parent
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 100)
dev = h.dev().set_index("window_id")
w = merit.windows().set_index("window_id")
ex = merit.extra()
pred = pd.read_pickle(HERE / "v1_pred.pkl").set_index("window_id")

def ratio(wid):
    t, e = dev.turn[wid], ex.loc[wid]
    gear = np.round(e.gear)
    ok = np.isfinite(e.rpm) & np.isfinite(gear) & (gear >= 1) & (t.speed > 8) & (e.rpm > 1500)
    for i in np.nonzero(np.concatenate([[False], np.diff(gear) != 0]))[0]:
        ok[max(0, i - 8):i + 9] = False
    return np.where(ok, e.rpm / t.speed, np.nan), gear, ok
ref = {}; store = {}
grip = [x for x in pred.index if w.group[x] == "gripping"]
for wid in grip:
    store[wid] = ratio(wid); e = ex.loc[wid]; rho, gear, ok = store[wid]
    m = ok & (e.throttle < 0.3) & (e.brake < 1) & (np.abs(e.long_g) < 0.15)
    for gval in np.unique(gear[m]):
        ref.setdefault((dev.date[wid], int(gval)), []).extend(rho[m & (gear == gval)].tolist())
ref = {k: float(np.median(v)) for k, v in ref.items() if len(v) >= 50}
parts = []
for wid in grip:
    t, e = dev.turn[wid], ex.loc[wid]; p = pred.pred[wid]
    rho, gear, ok = store[wid]
    base = np.array([ref.get((dev.date[wid], int(g)), np.nan) if np.isfinite(g) else np.nan for g in gear])
    parts.append(pd.DataFrame(dict(err=p - t.yaw, yaw=t.yaw, over=np.abs(p) - np.abs(t.yaw), lat=np.abs(e.lat_g), lon=e.long_g, thr=e.throttle, brk=e.brake,
                                   srate=np.abs(np.gradient(t.steer, t.t)), slip=rho / base - 1, kind=dev.kind[wid], speed=t.speed)))
f = pd.concat(parts, ignore_index=True)
tot = float((f.err ** 2).sum())
def show(by, title):
    g = f.groupby(by, observed=True).apply(lambda d: pd.Series(dict(fixes=100 * len(d) / len(f), sse_share=100 * (d.err ** 2).sum() / tot, pct=100 * np.sqrt((d.err ** 2).sum() / (d.yaw ** 2).sum()),
                                                                    rmse=np.sqrt((d.err ** 2).mean()), signed=d.over.mean(), gain=(d.err * d.yaw).sum() / (d.yaw ** 2).sum() + 1)))
    print("\n" + title); print(g.round(2).to_string())
f["phase"] = np.select([f.brk > 5, (f.brk > 1) | (f.lon < -0.15), f.thr > 0.6, f.thr > 0.2], ["1 brake over 5 bar", "2 light brake or decel", "5 throttle over 0.6", "4 part throttle"], "3 coast")
f["latband"] = pd.cut(f.lat, [0, 0.4, 0.8, 1.1, 9]); f["rateband"] = pd.cut(f.srate, [0, 20, 60, 150, 1e9]); f["slipband"] = pd.cut(f.slip, [-9, -0.02, 0.02, 0.05, 0.1, 9])
print("gripping fixes", len(f), "| rms error", round(float(np.sqrt((f.err ** 2).mean())), 2))
show("phase", "G1. by longitudinal phase (gain = regression slope of model on gyro)")
show("latband", "G2. by |lateral g|")
show("rateband", "G3. by |steering rate| deg/s")
show(["phase", "latband"], "G4. phase x lateral g")
show("slipband", "G5. by rear wheel slip (all gripping fixes with a valid slip)")
show(["slipband", "latband"], "G6. slip x lateral g")
f["fast"] = np.where(f.srate > 60, "steering rate over 60", "under 60"); f["slipping"] = np.where(f.slip.abs() > 0.02, "slip over 2%", np.where(f.slip.notna(), "slip within 2%", "no slip value"))
show(["fast", "slipping"], "G7. steering rate x wheel slip")
f["longi"] = np.where(f.phase == "3 coast", "coast", "brake or throttle")
show(["fast", "longi"], "G8. steering rate x coast")

f["thrband"] = pd.cut(f.thr, [-1, 0.2, 0.6, 2], labels=["throttle under 0.2", "0.2 to 0.6", "over 0.6"])
f["slip3"] = pd.cut(f.slip, [-9, -0.02, 0.02, 0.05, 9], labels=["under -2%", "within 2%", "2 to 5%", "over 5%"])
show(["thrband", "slip3"], "G9. throttle x wheel slip, fixes above 0.8 lateral g only" ) if False else None
hi = f[f.lat > 0.8]
g9 = hi.groupby(["thrband", "slip3"], observed=True).apply(lambda d: pd.Series(dict(fixes=100 * len(d) / len(f), sse_share=100 * (d.err ** 2).sum() / tot, pct=100 * np.sqrt((d.err ** 2).sum() / (d.yaw ** 2).sum()), signed=d.over.mean(), gain=(d.err * d.yaw).sum() / (d.yaw ** 2).sum() + 1)))
print("\nG9. throttle x wheel slip, gripping fixes above 0.8 lateral g (shares are of all gripping fixes and squared error)"); print(g9.round(2).to_string())
