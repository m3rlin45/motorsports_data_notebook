"""W1 look after the scores: the truncation cuts that changed most, and the check that this round's held-out branch reproduces Y7's."""
import numpy as np
import pandas as pd

import w1lib as L

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
t = pd.concat([pd.read_pickle(p) for p in sorted(L.work(False).glob("trunc_r*.pkl"))], ignore_index=True)
c = ["set", "rotation", "circuit", "samples", "cut", "flagged", "B_T0v_before", "B_T0v_at", "B_worst_before", "B_v1_before_deg_s", "B_v1_at_deg_s", "A_v1_at_deg_s", "B_U0_before_deg_s", "B_K0_before_deg_s", "B_P0_before_deg_s"]
print("cuts with the largest change of V1's outputs before the cut fix, reading B")
print(t.sort_values("B_T0v_before", ascending=False)[c].head(6).round(4).to_string(index=False))
print("\ncuts with the largest change of the learner's output before the cut fix, reading B")
print(t.sort_values("B_U0_before_deg_s", ascending=False)[c].head(6).round(4).to_string(index=False))
for r in ("A", "B"):
    print(f"reading {r}: V1's yaw rate before the cut fix moved by over 0.001 deg/s in {int((t[r + '_v1_before_deg_s'] > 1e-3).sum())} cuts, over 0.01 in {int((t[r + '_v1_before_deg_s'] > 1e-2).sum())}, of {len(t)};"
          f" at the cut fix over 0.01 in {int((t[r + '_v1_at_deg_s'] > 1e-2).sum())}, over 0.1 in {int((t[r + '_v1_at_deg_s'] > 0.1).sum())}")
    for arm in ("U0", "K0", "P0"):
        b, a = t[f"{r}_{arm}_before_deg_s"], t[f"{r}_{arm}_at_deg_s"]
        print(f"   {arm}: learner's correction before the cut fix moved by over 0.1 deg/s in {int((b > 0.1).sum())} cuts, over 1 in {int((b > 1).sum())}; at the cut fix over 0.1 in {int((a > 0.1).sum())}, over 1 in {int((a > 1).sum())}")
exact = int(((t.B_T0v_before == 0) & (t.B_T0v_at == 0)).sum())
print("cuts with V1's outputs exactly unchanged under B:", exact, "of", len(t))
p = L.work(False) / "pred_L2_r1_fuji_gp.npz"
if p.exists():
    z = np.load(p)
    old = np.load(L.src(False) / "pred_loco_r1.npy")[z["rows"]]
    print(f"\nL2 (Y7's T2 circuit-unseen run fitted again by r5/w1/learn.py, rotation 1, fuji_gp): largest |correction - Y7's saved correction| {np.abs(z['corr'] - old).max():.3g} deg/s over {len(old)} fixes")
