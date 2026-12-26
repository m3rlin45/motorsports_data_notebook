"""W1, numerics E2 step 1 (no new fit for T0): where in a slide the learner's removal sits. Flagged check turns only. Onset is
Y2's (r4/y2/y2lib.onset: measured sideslip rate, a label). The unwinding fix is the first fix at or after onset where the steering,
signed in the direction of the turn, is 10 deg or more below its highest value since onset. Phases of a flagged turn:
  0 before onset | 1 onset to the unwinding fix | 2 unwinding fix to the start of the opposite lock | 3 opposite lock | 4 after it.
Removal = 1 - sum of the arm's squared error / sum of V1's squared error over the fixes of the phase, pooled over turns.
usage: phase.py [debug]"""
import sys

import numpy as np
import pandas as pd

import w1lib as L

sys.path.insert(0, str(L.C / "r4" / "y2"))
import y2lib  # noqa: E402  (Y2's onset, imported unchanged)

NAMES = {0: "0 before onset", 1: "1 onset to unwinding fix", 2: "2 unwinding fix to start of lock", 3: "3 opposite lock", 4: "4 after the lock"}
SETS = {"0a more than 1 s before onset": None, "0b the 1 s before onset": None, **{v: (k,) for k, v in NAMES.items()},
        "2+3 unwinding fix to end of lock": (2, 3), "1+2+3 onset to end of lock": (1, 2, 3), "whole flagged turn": (0, 1, 2, 3, 4)}


def unwinding(a, o, ref):
    st = o.s * a.steer[o.on:]
    top = np.maximum.accumulate(st) if ref == "peak" else np.full(len(st), st[0])
    hit = np.flatnonzero(st <= top - L.UNWIND_DEG)
    return o.on + int(hit[0]) if len(hit) else a.n


def label(a, o, ref):
    i = np.arange(a.n)
    u = unwinding(a, o, ref)
    ph = np.where(i > o.i1, 4, np.where(i < o.on, 0, np.where(i < u, 1, np.where(i < o.i0, 2, 3))))
    return ph, u


def main(debug):
    fix, wins, _ = L.assemble(debug)
    arms = [a for a in ["T0", "U0", "K0", "P0", "PU", "loco7"] if fix[a].notna().all()]
    if debug:
        arms = [a for a in ["T0", "U0", "K0", "P0"] if fix[a].notna().any()]
    W = y2lib.load(list(wins.window_id) if debug else None)
    by_id = {a.wid: a for a in W}
    parts, turns = [], []
    for w in wins.itertuples():
        a = by_id[w.window_id]
        if a.best < y2lib.FLAG_FIX:
            continue
        assert abs(a.best * 0.04 - w.run_s) < 1e-9
        o = y2lib.onset(a)
        g = fix[fix.win == w.win] if debug else None
        turns.append(dict(window_id=w.window_id, win=w.win, date=w.date, rotation=w.rotation, long=a.best >= y2lib.LONG_FIX, on=o.on, i0=o.i0, i1=o.i1, n=a.n,
                          u_peak=unwinding(a, o, "peak"), u_onset=unwinding(a, o, "onset"), steer_on=float(o.s * a.steer[o.on])))
        ph, _ = label(a, o, "peak")
        ph2, _ = label(a, o, "onset")
        parts.append(pd.DataFrame(dict(win=w.win, fix=np.arange(a.n), ph=ph, ph_alt=ph2, to_on=(np.arange(a.n) - o.on) * y2lib.DT)))
    T = pd.DataFrame(turns)
    P = pd.concat(parts, ignore_index=True).merge(fix, on=["win", "fix"], how="left").merge(wins[["win", "date"]], on="win")
    P = P.merge(T[["win", "long"]], on="win")
    P["V1"] = (P.v1 - P.yaw) ** 2
    for a in arms:
        P["e_" + a] = (P.v1 + P[a] - P.yaw) ** 2
    lines = []

    def say(*x):
        line = " ".join(str(v) for v in x); print(line); lines.append(line)

    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
    q = lambda v: f"{np.median(v):.2f} ({np.quantile(v, 0.25):.2f} to {np.quantile(v, 0.75):.2f})"
    say(f"flagged check turns {len(T)} (runs of 0.3 s or more: {int(T.long.sum())}), dates {T.date.nunique()}, fixes {len(P)}; arms {arms}")
    for ref in ("peak", "onset"):
        u = T["u_" + ref]
        say(f"  unwinding reference '{'highest steering since onset' if ref == 'peak' else 'steering at onset'}': onset to unwinding fix, s: {q((np.minimum(u, T.i1 + 1) - T.on) * 0.04)};"
            f" unwinding fix to start of lock, s: {q((T.i0 - np.minimum(u, T.i0)) * 0.04)}; turns with no unwinding fix before the lock starts {int((u >= T.i0).sum())},"
            f" none by the end of the lock {int((u > T.i1).sum())}; turns with onset at or after the start of the lock {int((T.on >= T.i0).sum())}, after its end {int((T.on > T.i1).sum())}")
    say(f"  onset to start of lock, s: {q((T.i0 - T.on) * 0.04)}; lock, s: {q((T.i1 - T.i0 + 1) * 0.04)}; steering at onset in the turn's direction, deg: {q(T.steer_on)}")

    def removal(d, cols):
        """Removal per arm, % of V1's squared error, with a bootstrap over dates of the ratio of sums."""
        g = d.groupby("date")[["V1", *cols]].sum()
        v, e = g.V1.to_numpy(), g[cols].to_numpy()
        point = 100 * (1 - e.sum(0) / v.sum())
        rng = np.random.default_rng(L.SEED)
        draws = rng.integers(0, len(g), size=(L.B, len(g)))
        res = 100 * (1 - e[draws].sum(1) / v[draws].sum(1)[:, None])
        return point, np.percentile(res, [2.5, 97.5], axis=0)

    def table(d, col, title):
        say("\n" + title)
        tot = d.V1.sum()
        out = []
        for name, phs in SETS.items():
            if phs is None:
                m = (d[col] == 0) & ((d.to_on < -1.0) if name.startswith("0a") else (d.to_on >= -1.0))
            else:
                m = d[col].isin(phs)
            s = d[m]
            if not len(s):
                continue
            point, (lo, hi) = removal(s, ["e_" + a for a in arms])
            row = dict(phase=name, turns=s.win.nunique(), fixes_pct=100 * len(s) / len(d), v1_sq_error_pct=100 * s.V1.sum() / tot, v1_rms=np.sqrt(s.V1.mean()))
            for j, a in enumerate(arms):
                row[f"removed by {a} %"] = f"{point[j]:.1f} [{lo[j]:.1f}, {hi[j]:.1f}]"
            out.append(row)
        say(pd.DataFrame(out).round(1).to_string(index=False))
        return pd.DataFrame(out).set_index("phase")

    main_t = table(P, "ph", "== P1. Removal of V1's squared error by phase, flagged check turns (unwinding measured from the highest steering since onset)")
    table(P, "ph_alt", "== P2. The same with the unwinding measured from the steering at onset (sensitivity)")
    table(P[P.long], "ph", "== P3. Runs of 0.3 s or more")
    table(P[~P.long], "ph", "== P4. Runs of 0.12 to 0.3 s")
    for k, d in P.groupby("rotation"):
        table(d, "ph", f"== P5. Rotation {k}")
    say("\n== Numerics's prediction (1) and kill, read on Y7's saved T0 (P1; point value, interval beside)")
    if "T0" in arms:
        one = main_t.loc[NAMES[1], "removed by T0 %"]; rest = main_t.loc["2+3 unwinding fix to end of lock", "removed by T0 %"]
        a, b = float(one.split()[0]), float(rest.split()[0])
        say(f"  onset to the unwinding fix: {one} (predicted under 50; kill over 70) | unwinding fix to the end of the lock: {rest} (predicted over 80)")
        say(f"  prediction (1): {'holds' if a < 50 and b > 80 else 'misses'} (first part {'holds' if a < 50 else 'misses'}, second part {'holds' if b > 80 else 'misses'}); kill: {'FIRES' if a > 70 else 'does not fire'}")
    (L.HERE / ("out_phase_debug.txt" if debug else "out_phase.txt")).write_text("\n".join(lines) + "\n")


if __name__ == "__main__":
    main("debug" in sys.argv)
