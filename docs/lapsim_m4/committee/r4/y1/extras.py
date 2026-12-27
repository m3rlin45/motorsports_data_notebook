"""Y1 (round 4). Descriptive additions made after the header was frozen (listed as such in the report): where the alignment shift
ends up, which windows can never be a reference, where the rung-10 pairs come from, differences against V1 with intervals, and the
grid row for the residual-transfer value. Nothing here changes a number of analyse.py."""
import numpy as np
import pandas as pd

import y1lib as L

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60)
dev = L.frame()
w = L.merit.windows().set_index("window_id")
grip = (dev.window_id.map(w.group) == "gripping").to_numpy()
p = pd.read_pickle(L.OUT / "pairs.pkl")
p["date"] = dev.date.to_numpy()[p.i]
main = p[~p.same_date & (p.share_ov >= 0.6) & grip[p.i]]
print("== main case (other date, tier 1, gripping reference, overlap 60%+): alignment shift")
rows = []
for r in L.RUNGS:
    q = main[(main.dsteer <= r) & (main.dspeed <= r / 2)]
    rows.append(dict(rung=int(round(100 * r)), ordered_pairs=len(q), at_an_end=round(float((q.delta.abs() >= 6).mean()), 3), abs_shift_median=float(q.delta.abs().median()),
                     off_path_median_m=round(float(q.off.median()), 2), overlap_share_median=round(float(q.share_ov.median()), 2), overlap_fixes_median=float(q.n_ov.median()),
                     partner_in_fit_dates=round(float(q.fit_date.mean()), 3)))
print(pd.DataFrame(rows).to_string(index=False))
print("\n== windows that can never be a reference")
short = dev.samples < L.LEAD_N + L.MIN_SCORED_N
per = dev.groupby(["circuit", "period"]).date.transform("nunique")
print("shorter than 38 fixes:", int(short.sum()), "of", len(dev), "| by type", dev[short].kind.value_counts().to_dict(), "| gripping", int((short & grip).sum()))
print("on a date with no other date in the same circuit and setup period:", int((per == 1).sum()), "windows on", dev[per == 1].date.nunique(), "dates")
print("\n== where the pairs of the main case come from, gripping")
dd = dev.set_index(dev.index)
for r in (0.15, 0.10, 0.07):
    q = main[(main.dsteer <= r) & (main.dspeed <= r / 2)]
    g = q.assign(circuit=dev.circuit.to_numpy()[q.i], period=dev.period.to_numpy()[q.i]).groupby(["circuit", "period"]).agg(ordered_pairs=("i", "size"), windows=("i", "nunique"), dates=("date", "nunique"))
    print(f"rung {int(round(100 * r))}%"); print(g.to_string())
print("\n== differences against V1 on the same fixes, paired by date, 5 to 95% over 2,000 resamples of dates (other date, tier 1, 60% overlap)")
cols = [f"{k}_L1" for k in L.SUMS]
rows = []
for name, mask in (("gripping", grip),):
    for r in L.RUNGS:
        q = main[(main.dsteer <= r) & (main.dspeed <= r / 2)]
        wgt = 1.0 / q.groupby("i").i.transform("size")
        S = q[cols].mul(wgt, axis=0).groupby(q.date).sum().to_numpy()
        f = L.figure(S); _, b = L.boot(S)
        row = dict(row=name, rung=int(round(100 * r)), dates=len(S))
        for key in ("partner", "floor", "floor_v1", "floor_formula", "floor_transfer"):
            d = b[key] - b["v1"]
            row[key + " - V1"] = f"{float(f[key] - f['v1']):+.2f} [{np.percentile(d, 5):+.2f}, {np.percentile(d, 95):+.2f}]"
        row["floor / V1"] = round(float(f["floor"] / f["v1"]), 3); row["corrected / V1"] = round(float(f["floor_v1"] / f["v1"]), 3); row["transfer / V1"] = round(float(f["floor_transfer"] / f["v1"]), 3)
        rows.append(row)
print(pd.DataFrame(rows).to_string(index=False))
# the grid row for the residual-transfer value and for each rung's values (grid units = 12.37 x value / V1 on the same fixes)
sse = pd.read_pickle(L.OUT / "v1_check.pkl").set_index("window_id")
t = pd.DataFrame(dict(date=dev.date, samples=dev.samples, sse=sse.sse.reindex(dev.window_id).to_numpy(), yaw2=w.yaw2.reindex(dev.window_id).to_numpy()))
flag = ~grip


def M(d, col="v"):
    s = d.groupby("date")[["samples", "yaw2", col]].sum()
    return 100 * np.sqrt(s[col] / s.samples).mean() / np.sqrt(s.yaw2 / s.samples).mean()


cur_g, cur_s = M(t[grip], "sse"), M(t[flag], "sse")
all_turns = lambda g, s: M(t.assign(v=t.sse * np.where(flag, (s / cur_s) ** 2, (g / cur_g) ** 2)))  # noqa: E731


def need(g, target):
    if all_turns(g, 0.0) > target:
        return float("nan")
    a, b = 0.0, 80.0
    for _ in range(50):
        mid = (a + b) / 2
        a, b = (mid, b) if all_turns(g, mid) <= target else (a, mid)
    return a


print("\n== the grid for each estimate of the gripping level, by rung (grid units; none is a plateau)")
tab = pd.read_csv(L.OUT / "tables.csv")
m = tab[(tab.pool == "other date") & (tab.tier == 1) & (tab.scoring == "L1") & (tab["shift"] == "steering") & (tab.kind == "rung") & (tab.min_share == 0.6) & (tab.row == "gripping")]
rows = []
for r in m.itertuples():
    for key in ("floor", "floor_transfer", "floor_v1", "floor_formula"):
        g = cur_g * getattr(r, key) / r.v1
        rows.append(dict(rung=r.rung, holds=r.holds, estimate=key, raw=round(getattr(r, key), 2), v1_same_fixes=round(r.v1, 2), grid_units=round(g, 2), all_with_sliding_as_V1=round(all_turns(g, cur_s), 2),
                         all_with_sliding_zero=round(all_turns(g, 0.0), 2), **{f"sliding needed for {k}": round(need(g, k), 1) for k in (14, 12, 10)}))
print(pd.DataFrame(rows).to_string(index=False))
