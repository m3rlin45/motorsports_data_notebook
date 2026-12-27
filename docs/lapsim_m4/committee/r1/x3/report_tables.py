"""X3: compact tables for the report from out/summary.pkl."""
import pickle

import numpy as np
import pandas as pd

from x3lib import OUT, h

pd.set_option("display.width", 250)
pd.set_option("display.max_rows", 500)
pd.set_option("display.max_columns", 60)
S = pickle.load(open(OUT / "summary.pkl", "rb"))
info, ev = S["info"], S["ev"]


def bias(g, kind, setup, what="bias"):
    b = ev[g]["bias"]
    return float(b[(b.column == "steady_sum") & (b.kind == kind) & (b.setup == setup)][what].iloc[0])


rows = []
for name in ("control", "A0", "c", "d/shipped", "d/half", "b/shipped/14.0", "b/shipped/15.5", "b/half/15.5"):
    for k in (1, 2, 3):
        g = f"r{k}/{name}"
        i, e = info[g], ev[g]
        x = i["x"]
        ec, ef = e["ext_check"][0], e["ext_fit"][0]
        rows.append(dict(fit=name, rot=k, loss=i["rmse"], agree=i["agree"], budget=i["budget"], ratio=x[0], delay=x[1], rg=x[2], rs=x[3], fgA=x[4], fsA=x[5], fgB=x[6], fsB=x[7], fgC=x[8], fsC=x[9],
                         hits=",".join(s.replace("rear ", "r").replace("front ", "f").replace("stiffness", "s").replace("grip", "g") for s in i["hits"]),
                         **{f"chk {kind[:4]}": e["daily"].sse[kind] for kind in h.KINDS}, **{f"frm {kind[:4]}": e["daily"].sse_formula[kind] for kind in h.KINDS},
                         gA=bias(g, "gentle", "A"), gA_se=bias(g, "gentle", "A", "se"), gB=bias(g, "gentle", "B"), gB_se=bias(g, "gentle", "B", "se"), gC=bias(g, "gentle", "C"),
                         g_all=bias(g, "gentle", "all"), g_se=bias(g, "gentle", "all", "se"), m_all=bias(g, "medium", "all"), n_all=bias(g, "near limit", "all"), n_se=bias(g, "near limit", "all", "se"),
                         d_all=bias(g, "direction change", "all"),
                         xf=int(ef["extreme"]), xf_r09=int(ef["extreme_ratio_0.9"]), xf_r11=int(ef["extreme_ratio_1.1"]), xf_g09=int(ef["extreme_front_grip_0.9"]), xf_g11=int(ef["extreme_front_grip_1.1"]),
                         xc=int(ec["extreme"]), xc_r09=int(ec["extreme_ratio_0.9"]), xc_r11=int(ec["extreme_ratio_1.1"]), xc_g09=int(ec["extreme_front_grip_0.9"]), xc_g11=int(ec["extreme_front_grip_1.1"]),
                         nonfinite=e["nonfinite"]))
t = pd.DataFrame(rows)
print(t.round(3).to_string(index=False))
print("\nmeans over rotations")
print(t.drop(columns=["rot", "hits", "agree"]).groupby("fit", sort=False).mean().round(3).to_string())
print("\nextremes by speed-drop bin at the fit, fit frame then check frame (count / windows)")
for name in ("control", "A0", "c", "d/shipped", "d/half"):
    for k in (1, 2, 3):
        e = ev[f"r{k}/{name}"]
        print(name, k, "fit", {b: f"{int(r['sum'])}/{int(r['size'])}" for b, r in e["ext_fit"][1].iterrows()}, "check", {b: f"{int(r['sum'])}/{int(r['size'])}" for b, r in e["ext_check"][1].iterrows()})
print("\nany nonfinite anywhere:", sum(e["nonfinite"] for e in ev.values()), "; all sums finite:", all(e["finite_sums"] for e in ev.values()), "; groups evaluated:", len(ev), "of", len(info))
print("groups with a start at the budget:", {g: i["budget"] for g, i in info.items() if i["budget"]})
print("(b) points whose two starts differ by more than 1%:", {g: [round(v, 4) for v in i["values"]] for g, i in info.items() if "/b/" in g and i["values"][-1] > 1.01 * i["values"][0]})
print("(b) points at bounds:", {g: i["hits"] for g, i in info.items() if "/b/" in g and set(i["hits"]) - {"rear grip", "rear stiffness"}})
print("(b) extremes with any 10% perturbation, max over points: fit frame", max(int(ev[g]["ext_fit"][0].max()) for g in ev if "/b/" in g), "check", max(int(ev[g]["ext_check"][0].max()) for g in ev if "/b/" in g))
P = S["profile"]
print("\nnumerics clauses, shipped law")
for k in (1, 2, 3):
    s = P[(P.law == "shipped") & (P.rot == k)].set_index("point")
    lowest = s.loss.min()
    print(k, "loss 14 -> 15.5: %+.2f%%" % (100 * (s.loss["15.5"] / s.loss["14.0"] - 1)), "| gentle check RMSE 14 -> 15.5: %.3f -> %.3f = %+.2f%%" % (s["chk gentle"]["14.0"], s["chk gentle"]["15.5"], 100 * (s["chk gentle"]["15.5"] / s["chk gentle"]["14.0"] - 1)),
          "| gentle bias at 15.5: %+.3f se %.3f" % (s.bias_gentle["15.5"], s.se["15.5"]), "| loss at 15.5 over lowest (%.4f at %s): %+.2f%%" % (lowest, s.loss.idxmin(), 100 * (s.loss["15.5"] / lowest - 1)))
print("\nphysics clause: medium + near-limit RMSE on S, % over the free fit")
for law, ref in (("shipped", "control"), ("half", "A0")):
    for k in (1, 2, 3):
        s = P[(P.law == law) & (P.rot == k)].set_index("point")
        print(law, k, {r: round(100 * (s.mid[r] / s.mid[ref] - 1), 2) for r in ("15.0", "15.5", "16.0", "16.5", "17.0")}, "free ratio", round(s.ratio[ref], 3))
print("\npooled paired differences (27 check dates), mean / se / mean+2se / per-rotation means")
for name in ["control vs formula", "A0 vs formula", "A0 vs control", "(c) vs control", "(c) vs formula", "(d) shipped vs control", "(d) shipped vs formula", "(d) half vs A0", "(d) half vs control",
             "(d) half vs formula", "(b) shipped ratio 15.5 vs control", "(b) shipped ratio 15.5 vs formula", "(b) shipped ratio 16.5 vs control", "(b) half ratio 15.5 vs A0", "(b) half ratio 15.5 vs formula"]:
    print(name)
    print(S["pooled"][name].round(3).to_string())
