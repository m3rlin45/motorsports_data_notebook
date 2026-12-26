"""Y3: the report's tables in markdown, from out/score_814.pkl and its bootstrap file (no new computation of arms)."""
import numpy as np
import pandas as pd

import y3lib as L
import y3score as S

t = pd.read_pickle(L.HERE / "out" / "score_814.pkl")
arms = ["V1", "A0", "A1", "B", "C", "Cpk"]
rows = L.ROWS + L.EXTRA_ROWS
figs = {a: L.figure(t.rename(columns={"sse_" + a: "sse"})) for a in arms}
bs = pd.read_csv(L.HERE / "out" / "score_814_bootstrap.csv").set_index(["row", "arm"])


def md(header, lines):
    print("| " + " | ".join(header) + " |"); print("|" + "|".join(["---"] + ["---:"] * (len(header) - 1)) + "|")
    for line in lines:
        print("| " + " | ".join(str(x) for x in line) + " |")
    print()


print("T1"); md(["Row", "Turns", "Dates"] + arms, [[r, int(figs["V1"].turns[r]), int(figs["V1"].dates[r])] + [f"{figs[a].pct[r]:.1f}" for a in arms] for r in rows])
print("T1 pooled"); md(["Row"] + arms, [[r] + [f"{figs[a].pooled[r]:.1f}" for a in arms] for r in rows])
print("T2 levels"); md(["Row"] + arms[:5], [[r] + [f"{bs.loc[(r, a), 'level']:.1f} ({bs.loc[(r, a), 'lo']:.1f} to {bs.loc[(r, a), 'hi']:.1f})" for a in arms[:5]] for r in rows])
print("T2 diffs"); md(["Row"] + arms[1:5], [[r] + [f"{bs.loc[(r, a), 'diff']:+.2f} ({bs.loc[(r, a), 'dlo']:+.2f} to {bs.loc[(r, a), 'dhi']:+.2f})" for a in arms[1:5]] for r in rows])
gaps = {}
for a, b in (("A1", "A0"), ("B", "A1")):
    g = L.bootstrap(t, ["sse_" + b, "sse_" + a], base="sse_" + b)
    gaps[(a, b)] = g[g.arm == a].set_index("row")
print("T2 gaps"); md(["Row", "A1 minus A0 (throttle)", "B minus A1 (steering 1 s ahead)"],
                     [[r] + [f"{gaps[k].loc[r, 'diff']:+.2f} ({gaps[k].loc[r, 'dlo']:+.2f} to {gaps[k].loc[r, 'dhi']:+.2f})" for k in (("A1", "A0"), ("B", "A1"))] for r in rows])
g = S.gate(t, arms)
print("T3"); md(["Arm"] + list(g.columns), [[a] + [f"{v:+.2f}" for v in g.loc[a]] for a in arms])
w = L.merit.windows().set_index("window_id").loc[t.window_id]
slide = (w.group == "sliding").to_numpy()
print("false alarms by kind (gripping turns with a hold):")
for a in ("A0", "A1", "B"):
    f = t["fired_" + a].to_numpy() & ~slide
    print(a, t.kind[f].value_counts().to_dict(), "| of them with a measured run under 0.12 s but above 0:", int((w.counter_s.to_numpy()[f] > 0).sum()),
          "| held fixes per false alarm, median", float(t.loc[f, "held_n_" + a].median()), "| net squared error change on them, share of V1's on gripping turns, %:",
          round(100 * float((t.loc[f, "sse_" + a] - t.loc[f, "sse_V1"]).sum() / t.loc[~slide, "sse_V1"].sum()), 2))
print("held fixes, % of all fixes:", {a: round(100 * t["held_n_" + a].sum() / t.samples.sum(), 2) for a in ("A0", "A1", "B", "C")})
print("flagged turns better by 20% / worse by 25% against V1:", {a: (int((t.loc[slide, "sse_" + a] < 0.8 * t.loc[slide, "sse_V1"]).sum()), int((t.loc[slide, "sse_" + a] > 1.25 * t.loc[slide, "sse_V1"]).sum())) for a in ("A0", "A1", "B", "C")})
