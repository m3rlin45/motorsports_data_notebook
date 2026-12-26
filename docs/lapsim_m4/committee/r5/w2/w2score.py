"""W2 scoring helpers: the arms on a simulated frame, the per-turn table, what each rule does where A0 holds."""
import json

import numpy as np
import pandas as pd

import w2lib as W
import y3score as S

L = W.L
RULES = ["RN", "RP", "R0"]
EXPECT_V1 = [17.2, 11.4, 11.2, 12.9, 24.7, 12.4, 40.4]
EXPECT_A0 = [16.1, 11.4, 11.2, 12.8, 22.3, 12.4, 35.9]


def load_rule(seed, k, arm):
    return json.loads((W.HERE / "rules" / f"{seed}_r{k}_{arm}.json").read_text())


def outputs(frame, points, a0, on):
    """{arm: (output yaw, active mask)} for V1, A0 (given as (out, held)), the three rules and the oracle C; and the states."""
    outs = S.run_arms(frame.sim, {}, on)          # V1, C, Cpk
    outs.pop("Cpk")
    outs["A0"] = a0
    states = {}
    for arm in RULES:
        out, state = frame.apply(arm, points[arm])
        outs[arm] = (out, state != 0)
        states[arm] = state
    return {a: outs[a] for a in ["V1", "A0"] + RULES + ["C"]}, states


def window_table(frame, outs, states, on):
    """Y3's per-turn table (squared error, fired, hit and onset timing, the flag applied to each output) for every arm, plus for
    the three rules the split of the oracle's gain as Y3 made it for A0, and hold / clip fix counts."""
    sim = frame.sim
    t = S.window_table(sim, outs, on)
    w = L.merit.windows().set_index("window_id").loc[t.window_id]
    flagged = (w.group == "sliding").to_numpy()
    yaw = sim["yaw"]
    extra = []
    for q, m in enumerate(frame.meta.itertuples()):
        sl = slice(m.start, m.stop)
        y = yaw[sl]
        row = {}
        for arm in RULES:
            row["hold_n_" + arm] = int((states[arm][sl] == 1).sum())
            row["clip_n_" + arm] = int((states[arm][sl] == 2).sum())
        if flagged[q]:
            e_v1 = (outs["V1"][0][sl] - y) ** 2
            e_c = (outs["C"][0][sl] - y) ** 2
            seg = outs["C"][1][sl]
            gain = e_v1 - e_c
            for arm in RULES:
                o, hd = outs[arm][0][sl], outs[arm][1][sl]
                e = (o - y) ** 2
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
        extra.append(row)
    return pd.concat([t, pd.DataFrame(extra)], axis=1)


def at_a0_hold(frame, outs, table, points):
    """For flagged turns that A0 hits: the rules' own quantities at A0's first held fix near the measured run, and the largest
    unwinding within the 0.48 s windows that end in the 0.5 s before that fix."""
    sim = frame.sim
    rows = []
    held = outs["A0"][1]
    for q, m in enumerate(frame.meta.itertuples()):
        if not bool(table["hit_A0"].iloc[q] is True or table["hit_A0"].iloc[q] == 1):
            continue
        a0 = m.start
        tt = sim["t"][a0:m.stop]
        i0, i1 = int(table.i0.iloc[q]), int(table.i1.iloc[q])
        near = (tt >= tt[i0] - S.SPAN - 1e-9) & (tt <= tt[i1] + S.SPAN + 1e-9)
        k = int(np.flatnonzero(held[a0:m.stop] & near)[0])
        while k > 0 and held[a0 + k - 1]:
            k -= 1
        g = a0 + k
        lo = max(a0, g - 12)
        rows.append(dict(window_id=m.window_id, gref=frame.gref[g], U=frame.U[g], U_before=float(frame.U[lo:g + 1].max()), h=abs(frame.h[g]), gap=frame.gap[g],
                         fall=frame.dfall[g] / W.U_REF ** 2, opposite=bool(frame.s[g] * frame.steer[g] < 0), du=frame.du[g],
                         moving=float(frame.s[g] * (frame.steer[g] - frame.steer[max(a0, g - 3)])),
                         r0_test=bool(abs(frame.steer[g]) > W.STEER_FLAG and abs(frame.h[g]) > W.HOLD_MIN and frame.steer[g] * frame.h[g] < 0)))
    return pd.DataFrame(rows)


def limits(table, arms):
    """Y3's T5a for any arm: where the oracle's gain goes, percent of the oracle's gain inside its segments."""
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    out = {}
    for arm in arms:
        s = table[slide]
        total = s["oracle_gain_" + arm].sum()
        hit = s["hit_" + arm].fillna(False).to_numpy(dtype=bool)
        pc = lambda v: 100 * float(v) / total  # noqa: E731
        out[arm] = {
            "captured while active, %": pc(s["captured_" + arm].sum()),
            "active but other value, %": pc(s["value_loss_" + arm].sum()),
            "lost: turns missed, %": pc(s.loc[~hit, ["lost_late_" + arm, "lost_early_" + arm, "lost_gap_" + arm]].sum().sum()),
            "lost: hit, before first hold, %": pc(s.loc[hit, "lost_late_" + arm].sum()),
            "lost: hit, after last hold, %": pc(s.loc[hit, "lost_early_" + arm].sum()),
            "lost: hit, between holds, %": pc(s.loc[hit, "lost_gap_" + arm].sum()),
            "active outside the oracle's segment (gain +), %": pc(s["outside_" + arm].sum()),
            "arm's net gain on flagged turns, %": pc((s.sse_V1 - s["sse_" + arm]).sum()),
            "gripping turns, net change of squared error (cost +), %": pc((table.loc[~slide, "sse_" + arm] - table.loc[~slide, "sse_V1"]).sum()),
        }
    return pd.DataFrame(out)


def against_a0(table, arm):
    """Flagged turns by who hits them, and what A0's gain on the turns only A0 hits is worth in rows."""
    w = L.merit.windows().set_index("window_id").loc[table.window_id]
    slide = (w.group == "sliding").to_numpy()
    long_ = slide & (w.counter_s >= 0.3 - 1e-9).to_numpy()
    ha = table["hit_A0"].fillna(False).to_numpy(dtype=bool)
    hr = table["hit_" + arm].fillna(False).to_numpy(dtype=bool)
    gain_a0 = (table.sse_V1 - table.sse_A0).to_numpy()
    gain_r = (table.sse_V1 - table["sse_" + arm]).to_numpy()
    rows = {}
    for name, mask in (("both hit", ha & hr), ("A0 only", ha & ~hr), ("rule only", ~ha & hr), ("neither", ~ha & ~hr)):
        mk = slide & mask
        rows[name] = dict(turns=int(mk.sum()), long_runs=int((mk & long_).sum()), short_runs=int((mk & ~long_).sum()),
                          dir_change=int((mk & (table.kind == "direction change").to_numpy()).sum()),
                          a0_gain_share=100 * gain_a0[mk].sum() / gain_a0[slide].sum(),
                          rule_gain_share_of_a0=100 * gain_r[mk].sum() / gain_a0[slide].sum(),
                          median_run_s=float(np.median(w.counter_s.to_numpy()[mk])) if mk.any() else np.nan)
    cf = {}
    for name, col in ((arm, table["sse_" + arm]), (f"{arm}, with A0's error on the turns only A0 hits", table["sse_" + arm].where(~(slide & ha & ~hr), table.sse_A0)),
                      (f"{arm}, with A0's error on every flagged turn A0 hits", table["sse_" + arm].where(~(slide & ha), table.sse_A0)),
                      ("A0", table.sse_A0)):
        cf[name] = L.merit.merit(pd.DataFrame({"window_id": table.window_id, "v": col.to_numpy()}), "v").pct
    return pd.DataFrame(rows).T, pd.DataFrame(cf).T[L.ROWS]
