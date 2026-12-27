"""W1 step 1. Places for the corner-unseen arm K0. Position (x, y) is used here only, to form the groups; it is never a feature.
A place is one of 12 k-means cells of the positions of all development fixes at a circuit. The cells are ordered by the angle of
their centre about the circuit's centre and dealt 0, 1, 2, 0, 1, 2, ... into three groups. A fit fix is "near" group g when it
lies in one of g's cells or within 30 m of a fix that does. usage: prep.py [debug]"""
import json
import sys

import numpy as np
import pandas as pd
from scipy.cluster.vq import kmeans2
from scipy.spatial import cKDTree

import w1lib as L
import y7lib  # noqa: E402  (read-only: frame)
import merit  # noqa: E402


def main(debug):
    dev = y7lib.frame(debug)
    ex = merit.extra()
    pos, circ = [], []
    for r in dev.itertuples():
        e = ex.loc[r.window_id]
        p = pd.DataFrame(dict(x=np.asarray(e.x, float), y=np.asarray(e.y, float))).replace([np.inf, -np.inf], np.nan).ffill().bfill()
        assert len(p) == len(r.turn.t)
        pos.append(p.to_numpy()); circ.append(np.full(len(p), r.circuit))
    pos, circ = np.concatenate(pos), np.concatenate(circ)
    n = len(pos)
    cell = np.full(n, -1, np.int16); group = np.full(n, -1, np.int8); near = np.zeros((n, 3), bool)
    summary = {"fixes_without_position": int(np.isnan(pos).any(1).sum())}
    pos = np.nan_to_num(pos)
    for c in sorted(set(circ)):
        idx = np.flatnonzero(circ == c)
        P = pos[idx]
        centres, _ = kmeans2(P[::5], L.CELLS, seed=L.SEED, minit="++", iter=50)
        lab = cKDTree(centres).query(P)[1]
        mid = centres.mean(0)
        order = np.argsort(np.arctan2(centres[:, 1] - mid[1], centres[:, 0] - mid[0]))
        g_of = np.empty(L.CELLS, int); g_of[order] = np.arange(L.CELLS) % 3
        cell[idx] = lab; group[idx] = g_of[lab]
        cells = []
        for q in range(L.CELLS):
            m = lab == q
            ext = float(np.hypot(*(P[m].max(0) - P[m].min(0)))) if m.any() else 0.0
            cells.append(dict(cell=q, group=int(g_of[q]), fixes=int(m.sum()), diagonal_m=round(ext, 1)))
        for g in range(3):
            held = P[g_of[lab] == g]
            d = cKDTree(held[::3]).query(P, distance_upper_bound=L.BUFFER_M + 5)[0]
            near[idx, g] = (g_of[lab] == g) | (d <= L.BUFFER_M)
        summary[c] = dict(fixes=int(len(idx)), cells=cells, group_fixes=[int((g_of[lab] == g).sum()) for g in range(3)],
                          near_share=[round(float(near[idx, g].mean()), 3) for g in range(3)])
    out = L.work(debug)
    np.save(out / "fix_group.npy", group); np.save(out / "fix_cell.npy", cell); np.save(out / "fix_near.npy", near)
    (out / "places.json").write_text(json.dumps(summary, indent=1))
    print(json.dumps({k: (v if not isinstance(v, dict) else {kk: vv for kk, vv in v.items() if kk != "cells"}) for k, v in summary.items()}, indent=1))
    for c, v in summary.items():
        if isinstance(v, dict):
            print(c, "cell diagonals (m):", sorted(x["diagonal_m"] for x in v["cells"]))


if __name__ == "__main__":
    main("debug" in sys.argv)
