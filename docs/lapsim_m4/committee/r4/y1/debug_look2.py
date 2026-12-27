"""Y1 debugging (200 turns of rotation 1's fit frame): the steering mismatch as a function of the alignment shift. Inputs only."""
import numpy as np, pandas as pd
import y1lib as L
pd.set_option("display.width", 250)
dev = L.frame()
P = L.passes(dev, pd.read_pickle(L.OUT / "pred.pkl").set_index("window_id"))
p = pd.read_pickle(L.OUT / "pairs.pkl")
for name, q in (("tier 1 at 20%", p[(p.dsteer <= .2) & (p.dspeed <= .1)]), ("tier 1 at 15%", p[(p.dsteer <= .15) & (p.dspeed <= .075)]), ("tier 1 at 15%, overlap 60%+", p[(p.dsteer <= .15) & (p.dspeed <= .075) & (p.share_ov >= .6)])):
    print(name, len(q), "delta quantiles", np.quantile(q.delta, [.05, .25, .5, .75, .95]), "at an end", round(float((q.delta.abs() >= 6).mean()), 2), "| by same_date", q.groupby("same_date").delta.agg(["mean", "std", "size"]).round(2).to_dict("index"))
q = p[(p.dsteer <= .15) & (p.dspeed <= .075)].sample(12, random_state=1)
wide = np.arange(-15, 15.01, 1.0)
for r in q.itertuples():
    a, b = P[r.i], P[r.j]
    f, d = L.project(a.x, a.y, b.x, b.y)
    sb = np.interp(f, np.arange(b.n), b.s)
    lo, hi = L.longest_run((d < L.LATERAL) & (sb >= 15) & (sb <= b.s[-1] - 15))
    if hi - lo < 30:
        print("short with the wide margin"); continue
    miss = np.array([np.sqrt(np.mean((a.steer[lo:hi] - np.interp(sb[lo:hi] + dl, b.s, b.steer)) ** 2)) for dl in wide]) / a.srms
    print(f"delta {r.delta:+.1f} same_date {r.same_date} same_sid {r.same_sid} n {hi - lo} share {r.share_ov:.2f} off {r.off:.2f} | mismatch at -15..15 step 3:", miss[::3].round(3), "| best", wide[miss.argmin()])
