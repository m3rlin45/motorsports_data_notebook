"""W1 look: second-largest move of V1's yaw rate before the cut fix under reading B."""
import pandas as pd
import w1lib as L
t = pd.concat([pd.read_pickle(p) for p in sorted(L.work(False).glob("trunc_r*.pkl"))], ignore_index=True)
print(t.sort_values("B_v1_before_deg_s", ascending=False)[["set", "rotation", "circuit", "cut", "B_v1_before_deg_s", "B_T0v_before", "A_v1_before_deg_s", "A_T0v_before"]].head(5).round(4).to_string(index=False))
print("B relative change of V1's outputs before the cut fix, sorted:", t.B_T0v_before.sort_values(ascending=False).head(4).round(4).tolist())
