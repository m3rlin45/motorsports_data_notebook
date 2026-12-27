"""W2 debugging before the header (200 debug turns of rotation 1's fit frame only): what the rules' own quantities look
like where the wheel goes opposite to V1's reference, split by whether the measured yaw stayed with the reference (a slide's
opposite lock) or followed the wheel (a real change of direction). Measured yaw is used here as a label on fit turns."""
import numpy as np
import pandas as pd
import w2lib as W
L = W.L
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
fr = W.Frame(L.load(W.Y3 / "sim" / "debug.pkl"))
sim = fr.sim
rows = []
for wi, m in enumerate(fr.meta.itertuples()):
    a0, a1 = m.start, m.stop
    x = fr.s[a0:a1] * fr.steer[a0:a1]
    i = 1
    while i < a1 - a0:
        g = a0 + i
        if x[i] < -20 and x[i - 1] >= -20 and fr.s[g] != 0 and abs(fr.h[g]) >= 8:
            sg, ref = fr.s[g], fr.o[g]
            j = i
            while j < a1 - a0 and sg * fr.steer[a0 + j] < -20 and j - i < 75:
                j += 1
            seg = slice(g, a0 + j)
            ym = sg * fr.yaw[seg]
            lab = int((ym > 8).sum() >= 3)             # measured yaw still with the reference for 0.12 s of the lock
            k = max(a0, g - 12)
            rows.append(dict(win=wi, grip=bool(fr.grip[wi]), i=i, lock_s=(j - i) * 0.04, slide=lab, gref=fr.gref[g], h=abs(fr.h[g]), gap=fr.gap[g],
                             U=fr.U[g], rate3=sg * (fr.steer[g - 3] - fr.steer[g]) / 0.12 if g - 3 >= a0 else np.nan,
                             top=fr.top[g], age=(g - ref) * 0.04, du=fr.du[g], u=fr.u[g], v1=sg * fr.r[g],
                             peak_opp=float(-(sg * fr.steer[seg]).min()),
                             gain=float(((fr.r[seg] - fr.yaw[seg]) ** 2 - (fr.r[ref] * fr.u[ref] / fr.u[seg] - fr.yaw[seg]) ** 2).sum())))
            i = j
        i += 1
e = pd.DataFrame(rows)
print("events (wheel passes 20 deg opposite to the reference, held rate at least 8):", len(e), "| measured yaw stayed with the reference:", int(e.slide.sum()),
      "| in gripping turns:", int(e.grip.sum()), "of which labelled slide", int((e.grip & (e.slide == 1)).sum()))
for col in ("lock_s", "gref", "h", "gap", "U", "rate3", "top", "age", "du", "u", "v1", "peak_opp", "gain"):
    q = e.groupby("slide")[col].quantile([.1, .25, .5, .75, .9]).unstack().round(2)
    print(col); print(q.to_string())
print("gain of holding through the lock, (deg/s)^2 fixes: slide events", round(e.gain[e.slide == 1].sum()), "others", round(e.gain[e.slide == 0].sum()))
# one-number and two-number separations: share of slide gain kept against the loss taken
for name, col, ths, sign in (("U >=", "U", [20, 40, 60, 80, 100, 120, 150], 1), ("rate3 >=", "rate3", [100, 200, 300, 400, 600, 800], 1), ("gref >=", "gref", [.6, .8, .9, 1.0, 1.1, 1.2], 1),
                             ("du >=", "du", [-2, -1, -.5, -.25, 0, .25], 1), ("age <=", "age", [0.3, 0.5, 0.75, 1.0, 1.5, 2.0], -1), ("top >=", "top", [20, 40, 60, 80], 1), ("v1 >=", "v1", [-10, -5, 0, 5, 10], 1)):
    out = []
    for th in ths:
        keep = (sign * e[col] >= sign * th)
        out.append((th, int((keep & (e.slide == 1)).sum()), int((keep & (e.slide == 0)).sum()), round(e.gain[keep & (e.slide == 1)].sum()), round(e.gain[keep & (e.slide == 0)].sum())))
    print(name, "(threshold, slide events kept, other events kept, gain kept, loss taken):", out)
