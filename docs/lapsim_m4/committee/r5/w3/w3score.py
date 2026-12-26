"""W3 scoring: every arm's output on one simulated check frame, and the per-turn table (y3score.window_table generalised to
arms with an applied mask and a latched mask)."""
import numpy as np
import pandas as pd

import w3lib as W
from w3lib import L, S

SPAN = S.SPAN
LEARNED = ["A0", "A0b", "A0x", "N0", "N0u", "A0u", "A0xu", "B", "Bb", "Bx", "Bu", "Bxu"]
ALL_814 = ["V1"] + LEARNED + ["C", "Cx"]
OTHER = ["V1", "A0", "A0b", "A0x", "N0", "N0u", "C", "Cx"]


def load_rules(seed, k, names, folder=None):
    folder = folder or (W.HERE / "rules")
    out = {}
    for name in names:
        for hold in ["all"] + W.CIRCUITS:
            path = folder / f"{seed}_r{k}_{name}_{hold}.pkl"
            if path.exists():
                out[(name, hold)] = L.load(path)
    return out


def run_arms(sim, rules, y3rules, on, arms):
    """arms -> (output yaw, applied mask, latched mask). rules: {(name, 'all' | circuit): rule of w02_build}; y3rules: Y3's saved
    rules for A0 and B (their saved operating point is the arm's)."""
    r = sim["r"]
    f = W.feats(sim)
    circ = np.repeat(W.circuit_of(sim), sim["meta"].samples.to_numpy())
    none = np.zeros(len(r), bool)
    outs = {"V1": (r, none, none)}
    p = {key: W.scores(f, rule["model"], rule["columns"]) for key, rule in rules.items()}

    def unseen(name, shaped):
        out, ap, la = r.copy(), none.copy(), none.copy()
        for c in W.CIRCUITS:
            rule = rules[(name, c)]
            o, a, l = W.run_soft(sim, f, p[(name, c)], rule["shape_point"]) if shaped else W.run_hard(sim, f, p[(name, c)], rule["point"])
            m = circ == c
            out[m], ap[m], la[m] = o[m], a[m], l[m]
        return out, ap, la

    for base in ("A0", "B"):
        if base in arms:
            point = y3rules[base]["point"]
            outs[base] = W.run_soft(sim, f, p[(base, "all")], W.y3_point(point))
            o_y3, h_y3 = L.apply_rule(sim, f["o"], f["cand"], p[(base, "all")], *point)
            if not (np.array_equal(o_y3, outs[base][0]) and np.array_equal(h_y3, outs[base][2])):
                raise RuntimeError(f"{base}: the nested point does not reproduce y3lib's machine")
        if base + "b" in arms:
            outs[base + "b"] = W.run_soft(sim, f, p[(base, "all")], W.y3_point(y3rules[base]["point"], W.K_CX))
        if base + "x" in arms:
            outs[base + "x"] = W.run_soft(sim, f, p[(base, "all")], rules[(base, "all")]["shape_point"])
        if base + "u" in arms:
            outs[base + "u"] = unseen(base, False)
        if base + "xu" in arms:
            outs[base + "xu"] = unseen(base, True)
    if "N0" in arms:
        outs["N0"] = W.run_hard(sim, f, p[("N0", "all")], rules[("N0", "all")]["point"])
    if "N0u" in arms:
        outs["N0u"] = unseen("N0", False)
    if "C" in arms:
        outs["C"] = W.oracle(sim, on, 0)
    if "Cx" in arms:
        outs["Cx"] = W.oracle(sim, on, W.K_CX)
    return {a: outs[a] for a in arms}


def window_table(sim, outs, on, split):
    """One row per window: squared error per arm, hold applied / latched, the measured run, hit and timing, the flag applied to
    each output, and (arms in split) the pieces of the oracle's gain. As y3score.window_table; "held" there is "applied" here."""
    yaw, steer, t = sim["yaw"], sim["steer"], sim["t"]
    rows = []
    for m in sim["meta"].itertuples():
        sl = slice(m.start, m.stop)
        y, st, tt = yaw[sl], steer[sl], t[sl]
        i0, i1, dur = L.flag_run(st, y)
        row = dict(window_id=m.window_id, date=m.date, kind=m.kind, period=m.period, samples=m.samples, run_s=dur, i0=i0, i1=i1)
        flagged = dur >= L.merit.SLIDE_S - 1e-9
        e_v1 = (outs["V1"][0][sl] - y) ** 2
        e_c = (outs["C"][0][sl] - y) ** 2
        seg = outs["C"][2][sl]
        if flagged:
            lo, hi = tt[i0] - SPAN - 1e-9, tt[i1] + SPAN + 1e-9
            near = (tt >= lo) & (tt <= hi)
            if m.window_id in on.index:
                row["t_onset_to_run"] = float(tt[i0] - tt[int(on.loc[m.window_id].on)])
        for arm, (out, applied, latched) in outs.items():
            o, hd, la = out[sl], applied[sl], latched[sl]
            e = (o - y) ** 2
            row["sse_" + arm] = float(e.sum())
            row["fired_" + arm] = bool(hd.any())
            row["latched_" + arm] = bool(la.any())
            row["held_n_" + arm] = int(hd.sum())
            row["latched_n_" + arm] = int(la.sum())
            j0, j1, d = L.flag_run(st, o)
            row["simflag_" + arm] = bool(d >= L.merit.SLIDE_S - 1e-9)
            if flagged:
                row["hit_" + arm] = bool((hd & near).any())
                if row["hit_" + arm]:
                    k = int(np.flatnonzero(hd & near)[0])
                    while k > 0 and hd[k - 1]:
                        k -= 1
                    row["lead_" + arm] = float(tt[k] - tt[i0])
                    if "t_onset_to_run" in row:
                        row["late_" + arm] = row["lead_" + arm] + row["t_onset_to_run"]
                    last = int(np.flatnonzero(hd & near)[-1])
                    row["exit_" + arm] = float(tt[last] - tt[i1])            # last applied fix near the run minus the run's last fix
                row["simhit_" + arm] = bool(row["simflag_" + arm] and tt[j0] <= hi and tt[j1] >= lo)
                if row["simhit_" + arm]:
                    row["simlead_" + arm] = float(tt[j0] - tt[i0])
                if arm in split:
                    gain = e_v1 - e_c
                    idx = np.flatnonzero(hd)
                    before = np.zeros(len(y), bool); after = np.zeros(len(y), bool)
                    if len(idx):
                        before[: idx[0]] = True; after[idx[-1] + 1:] = True
                    else:
                        before[:] = True
                    row["oracle_gain_" + arm] = float(gain[seg].sum())
                    row["captured_" + arm] = float((e_v1 - e)[seg & hd].sum())
                    row["value_loss_" + arm] = float((e - e_c)[seg & hd].sum())
                    row["lost_late_" + arm] = float(gain[seg & ~hd & before].sum())
                    row["lost_early_" + arm] = float(gain[seg & ~hd & after].sum())
                    row["lost_gap_" + arm] = float(gain[seg & ~hd & ~before & ~after].sum())
                    row["outside_" + arm] = float((e_v1 - e)[~seg & hd].sum())
                    row["after_seg_" + arm] = float((e_v1 - e)[~seg & (np.arange(len(y)) > (np.flatnonzero(seg)[-1] if seg.any() else len(y)))].sum())
                    late = e_v1.copy()
                    if len(idx):
                        part = seg & (np.arange(len(y)) >= idx[0])
                        late[part] = e_c[part]
                    row["sse_Clate_" + arm] = float(late.sum())
        rows.append(row)
    return pd.DataFrame(rows)
