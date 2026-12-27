"""Corrections and one extra check (fold 0, sample arm, training turns only).
A. Cross-draw transfer WITHOUT touching either fold's held-out dates: only turns whose own fold is neither 0 nor 3.
   (run4.py evaluated each fit on the other fold's whole 96, which includes the fit's own held-out dates. Those numbers are void.)
B. Sign-aligned steady yaw error binned by inferred longitudinal effort: does the balance shift with load transfer as the model says?
C. Rear against front grip requirement on braking samples only."""
import numpy as np, pandas as pd
from common import *
pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
df = train(0).reset_index(drop=True); df["p"] = df.period.str[-1]
draws0, x0, _, _ = saved("sample", 0)
draws3, x3, _, _ = saved("sample", 3)

# --- A
ok = df[~df.fold.isin([0, 3])]
assert not set(ok.fold) & {0, 3}
a0 = ok[ok.window_id.isin(draws0)]; c0 = [Case(t) for t in a0.turn]
print(f"A. fold-0 draw restricted to dates outside folds 0 and 3: {len(a0)} of 96 turns; fold-0 fit {rmse(residual(c0, x0)):.3f}, fold-3 fit {rmse(residual(c0, x3)):.3f}, extreme at fold-3 fit {sum(c.err(x3)[1] for c in c0)}")
df3 = train(3); ok3 = df3[~df3.fold.isin([0, 3])]
a3 = ok3[ok3.window_id.isin(draws3)]; c3 = [Case(t) for t in a3.turn]
print(f"   fold-3 draw restricted the same way: {len(a3)} of 96 turns; fold-3 fit {rmse(residual(c3, x3)):.3f}, fold-0 fit {rmse(residual(c3, x0)):.3f}, extreme at fold-3 fit {sum(c.err(x3)[1] for c in c3)}, at fold-0 fit {sum(c.err(x0)[1] for c in c3)}")
del df3
rng = np.random.default_rng(1137)
idx = np.concatenate([rng.choice(g.index, min(40, len(g)), replace=False) for _, g in df.groupby(["p", "kind"])])
S = df.loc[idx]; S = S[~S.fold.isin([0, 3])]; cs = [Case(t) for t in S.turn]
rk = np.repeat(S.kind.to_numpy(), [len(c.turn.t) for c in cs])
for label, xx in [("fold-0 fit", x0), ("fold-3 fit", x3)]:
    e = residual(cs, xx)
    print(f"   the 480 restricted the same way ({len(S)} turns): {label} pooled {rmse(e):.3f} extreme {sum(c.err(xx)[1] for c in cs)}", {k[:4]: round(rmse(e[rk == k]), 3) for k in np.unique(rk)})

# --- B and C on all training turns of fold 0
form = {}
for p in PERIODS:
    ex = [w for w in df.turn if w.period == p]
    f = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in ex]
    tt, sp, yw, st = map(np.concatenate, zip(*f)); form[p] = (1.283, *formula.fit(tt, sp, yw, st, 1.283))
x90 = x0.copy(); x90[3] = 90.0
for p in range(3): x90[5 + 2 * p] = 1 / (1 / x0[5 + 2 * p] - 1 / x0[3] + 1 / 90.0)
print("B. compliance sums (deg/g at the steering wheel): front, rear at saved fit", [round(x0[0] / D2R / x0[5 + 2 * p], 1) for p in range(3)], round(x0[0] / D2R / x0[3], 1), "| with rear 90:", [round(x90[0] / D2R / x90[5 + 2 * p], 1) for p in range(3)], round(x90[0] / D2R / 90, 1))
rows = []
for r in df.itertuples():
    w = r.turn; c = Case(w)
    grade = np.zeros_like(w.t) if w.grade is None else w.grade; bank = np.zeros_like(w.t) if w.bank is None else w.bank
    eff = (np.gradient(w.speed, w.t) + G * grade) / G
    s = np.sign(w.yaw)
    steady = (w.t >= w.t[0] + 0.5) & (w.t <= w.t[-1] - 0.5) & (np.abs(np.gradient(w.steer, w.t)) < 20)
    guess = np.degrees(formula.predict(w.t, w.speed, w.steer, np.radians(w.yaw[0]), *form[w.period]))
    lat = (np.radians(w.yaw) * w.speed * np.cos(bank) - G * np.sin(bank)) / G
    loss = np.maximum(0, -eff); drive = np.maximum(0, eff)
    front, rear = -BIAS * loss, drive - (1 - BIAS) * loss
    lf = np.clip(SHARE - HEIGHT * (front + rear), 0, 1); lr = 1 - lf
    need_r = np.hypot(rear, (1 - SHARE) * lat) / np.maximum(lr, 1e-6); need_f = np.hypot(front, SHARE * lat) / np.maximum(lf, 1e-6)
    rows.append(pd.DataFrame(dict(kind=r.kind, steady=steady, eff=eff, g=np.abs(np.radians(w.yaw) * w.speed / G), yaw=np.abs(w.yaw),
                                  m45=c.err(x0)[0] * s, m90=c.err(x90)[0] * s, simple=(guess - w.yaw) * s, need_r=need_r, need_f=need_f)))
a = pd.concat(rows, ignore_index=True)
st = a[a.steady & (a.g > 0.3) & (a.g < 0.9)]
st = st.assign(ebin=pd.cut(st.eff, [-2, -0.6, -0.4, -0.2, -0.1, 0.1, 0.2, 0.4, 2]))
t = st.groupby("ebin", observed=True)[["m45", "m90", "simple", "yaw", "g"]].mean().round(3); t["n"] = st.groupby("ebin", observed=True).size()
print("   steady samples with 0.3 < |lateral g| < 0.9, sign-aligned mean yaw error (deg/s) by inferred longitudinal effort (g): saved fit (rear 45), rear 90 at same K, formula")
print(t.to_string())
for name in ["m45", "m90", "simple"]:
    sl = np.polyfit(st.eff, st[name], 1)[0]; print(f"   slope of aligned error against effort, {name}: {sl:.2f} deg/s per g")
print("C. samples with inferred braking above 0.2 g: rear requirement exceeds front in %.3f of %d samples; median rear/front ratio %.3f. Samples with drive above 0.1 g: %.3f of %d; coasting |effort| < 0.1 g: %.3f of %d" % (
    (a.need_r > a.need_f)[a.eff < -0.2].mean(), int((a.eff < -0.2).sum()), (a.need_r / a.need_f)[a.eff < -0.2].median(),
    (a.need_r > a.need_f)[a.eff > 0.1].mean(), int((a.eff > 0.1).sum()), (a.need_r > a.need_f)[a.eff.abs() < 0.1].mean(), int((a.eff.abs() < 0.1).sum())))
b = a[a.eff < -0.2]
print("   braking samples: quantiles of rear requirement", b.need_r.quantile([.5, .9, .99]).round(3).tolist(), "front", b.need_f.quantile([.5, .9, .99]).round(3).tolist())
