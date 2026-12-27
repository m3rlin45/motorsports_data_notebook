"""Y3 scoring: the arms on a simulated frame, the oracle, the confusion tables and the split of the oracle's gain."""
import numpy as np
import pandas as pd

import y3lib as L

ARMS = ["V1", "A0", "A1", "B", "C", "Cpk"]
SPAN = 0.5  # s: a hit is a hold (or a flagged run of the output yaw) within this of the measured flagged run


def onsets():
    """physics's measured onsets (r4/m4-physics/onsets.pkl): on, pk, i0, i1 per flagged window. Measured signals only."""
    return pd.read_pickle(L.COMMITTEE / "r4" / "m4-physics" / "onsets.pkl").set_index("window_id")[["on", "pk", "i0", "i1", "dur", "s"]]


def run_arms(sim, rules, on):
    """Output yaw and held mask of every arm on one simulated frame. rules: {arm: rule} for A0, A1, B (may be empty)."""
    r, u = sim["r"], np.maximum(sim["speed"], 8.0)
    outs = {"V1": (r, np.zeros(len(r), bool))}
    for arm, rule in rules.items():
        out, held, *_ = L.score_rule(sim, rule)
        outs[arm] = (out, held)
    for name in ("C", "Cpk"):
        outs[name] = (r.copy(), np.zeros(len(r), bool))
    for m in sim["meta"].itertuples():
        if m.window_id not in on.index:
            continue
        f = on.loc[m.window_id]
        o, pk, i1 = m.start + int(f.on), m.start + int(f.pk), m.start + int(f.i1)
        for name, end in (("C", max(pk, i1)), ("Cpk", pk)):
            sl = slice(o, end + 1)
            outs[name][0][sl] = r[o] * u[o] / u[sl]
            outs[name][1][sl] = True
    return outs


def window_table(sim, outs, on):
    """One row per window: squared error per arm, fired, the measured run, hit / onset timing, the flag applied to each
    output, and the pieces of the oracle's gain."""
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
        seg = outs["C"][1][sl]
        if flagged:
            lo, hi = tt[i0] - SPAN - 1e-9, tt[i1] + SPAN + 1e-9
            near = (tt >= lo) & (tt <= hi)
            if m.window_id in on.index:
                row["t_onset_to_run"] = float(tt[i0] - tt[int(on.loc[m.window_id].on)])
        for arm, (out, held) in outs.items():
            o, hd = out[sl], held[sl]
            e = (o - y) ** 2
            row["sse_" + arm] = float(e.sum())
            row["fired_" + arm] = bool(hd.any())
            row["held_n_" + arm] = int(hd.sum())
            j0, j1, d = L.flag_run(st, o)
            row["simflag_" + arm] = bool(d >= L.merit.SLIDE_S - 1e-9)
            if flagged:
                row["hit_" + arm] = bool((hd & near).any())
                if row["hit_" + arm]:
                    k = int(np.flatnonzero(hd & near)[0])
                    while k > 0 and hd[k - 1]:
                        k -= 1
                    row["lead_" + arm] = float(tt[k] - tt[i0])              # first held fix of that hold minus the run's start
                    if "t_onset_to_run" in row:
                        row["late_" + arm] = row["lead_" + arm] + row["t_onset_to_run"]  # minus the measured onset
                row["simhit_" + arm] = bool(row["simflag_" + arm] and tt[j0] <= hi and tt[j1] >= lo)
                if row["simhit_" + arm]:
                    row["simlead_" + arm] = float(tt[j0] - tt[i0])
                if arm in ("A0", "A1", "B"):
                    # the oracle's gain inside its segment, by what the arm did there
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
                    # the oracle started only at the arm's first held fix
                    late = e_v1.copy()
                    if len(idx):
                        part = seg & (np.arange(len(y)) >= idx[0])
                        late[part] = e_c[part]
                    row["sse_Clate_" + arm] = float(late.sum())
        rows.append(row)
    return pd.DataFrame(rows)


def gate(table, arms):
    """Model minus formula, deg/s: per-date RMSE difference averaged over dates, per type; direction changes with and
    without flagged turns."""
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    flagged = (w.group == "sliding").to_numpy()
    out = {}
    for arm in arms:
        p = L.h.paired(table, "sse_" + arm, "sse_formula")["mean"]
        row = {k: p[k] for k in L.h.KINDS}
        dc = (table.kind == "direction change").to_numpy()
        row["direction change, flagged"] = L.h.paired(table[dc & flagged], "sse_" + arm, "sse_formula")["mean"]["direction change"]
        row["direction change, unflagged"] = L.h.paired(table[dc & ~flagged], "sse_" + arm, "sse_formula")["mean"]["direction change"]
        out[arm] = row
    return pd.DataFrame(out).T


def confusion(table, arms):
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    long_ = slide & (w.counter_s >= 0.3 - 1e-9).to_numpy()
    rows, sims = [], []
    q = lambda s: "" if not len(s.dropna()) else "/".join(f"{v:+.2f}" for v in s.dropna().quantile([.25, .5, .75]))
    nan = pd.Series(np.nan, index=table.index)
    for arm in arms:
        hit = table.get("hit_" + arm, pd.Series(False, index=table.index)).fillna(False).to_numpy(dtype=bool)
        fired = table["fired_" + arm].to_numpy()
        rows.append(dict(arm=arm, sliding=int(slide.sum()), hit=int(hit[slide].sum()), miss=int((slide & ~hit).sum()),
                         fired_off_target=int((slide & ~hit & fired).sum()), long_runs=int(long_.sum()), long_hit=int(hit[long_].sum()),
                         short_hit=int(hit[slide & ~long_].sum()), gripping=int((~slide).sum()), false_alarm=int(fired[~slide].sum()),
                         false_alarm_pct=100 * fired[~slide].mean(),
                         first_hold_minus_run_start=q(table.get("lead_" + arm, nan)[slide]),
                         first_hold_minus_onset=q(table.get("late_" + arm, nan)[slide]),
                         long_first_hold_minus_onset=q(table.get("late_" + arm, nan)[long_])))
        sh = table.get("simhit_" + arm, pd.Series(False, index=table.index)).fillna(False).to_numpy(dtype=bool)
        sf = table["simflag_" + arm].to_numpy()
        sims.append(dict(arm=arm, sliding=int(slide.sum()), hit=int(sh[slide].sum()), miss=int((slide & ~sh).sum()), long_hit=int(sh[long_].sum()),
                         gripping=int((~slide).sum()), false_alarm=int(sf[~slide].sum()), false_alarm_pct=100 * sf[~slide].mean(),
                         run_start_error=q(table.get("simlead_" + arm, nan)[slide])))
    return pd.DataFrame(rows).set_index("arm"), pd.DataFrame(sims).set_index("arm")


def limits(table, arms):
    """Where the oracle's gain goes, as percent of the oracle's gain over its segments (flagged turns), and the cost on
    gripping turns in the same unit."""
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    out = {}
    for arm in arms:
        s = table[slide]
        total = s["oracle_gain_" + arm].sum()
        hit = s["hit_" + arm].fillna(False).to_numpy(dtype=bool)
        pc = lambda v: 100 * float(v) / total
        out[arm] = {
            "oracle gain, (deg/s)^2 fixes": total,
            "captured while held, %": pc(s["captured_" + arm].sum()),
            "held but other value, %": pc(s["value_loss_" + arm].sum()),
            "lost: turns missed, %": pc(s.loc[~hit, ["lost_late_" + arm, "lost_early_" + arm, "lost_gap_" + arm]].sum().sum()),
            "lost: hit, before first hold, %": pc(s.loc[hit, "lost_late_" + arm].sum()),
            "lost: hit, after last hold, %": pc(s.loc[hit, "lost_early_" + arm].sum()),
            "lost: hit, between holds, %": pc(s.loc[hit, "lost_gap_" + arm].sum()),
            "holds outside the oracle's segment (gain +), %": pc(s["outside_" + arm].sum()),
            "arm's net gain on flagged turns, %": pc((s.sse_V1 - s["sse_" + arm]).sum()),
            "gripping turns, net change of squared error (cost +), %": pc((table.loc[~slide, "sse_" + arm] - table.loc[~slide, "sse_V1"]).sum()),
        }
    return pd.DataFrame(out)


def counterfactuals(table, arms):
    """Figure rows for: the arm; the arm with gripping turns as V1; the oracle on the arm's hit turns only; the oracle on
    the hit turns from the arm's first held fix."""
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    rows = {}
    for arm in arms:
        hit = table.get("hit_" + arm, pd.Series(False, index=table.index)).fillna(False).to_numpy(dtype=bool)
        variants = {
            f"{arm}": table["sse_" + arm],
            f"{arm}, gripping turns as V1": table["sse_" + arm].where(slide, table.sse_V1),
            f"{arm}, flagged turns as V1": table["sse_" + arm].where(~slide, table.sse_V1),
            f"oracle on {arm}'s hit turns only": table.sse_C.where(hit, table.sse_V1),
            f"oracle on {arm}'s hit turns from its first held fix": table["sse_Clate_" + arm].where(hit, table.sse_V1),
        }
        for name, col in variants.items():
            rows[name] = L.merit.merit(pd.DataFrame({"window_id": table.window_id, "v": col.to_numpy()}), "v").pct
    return pd.DataFrame(rows).T[L.ROWS]
