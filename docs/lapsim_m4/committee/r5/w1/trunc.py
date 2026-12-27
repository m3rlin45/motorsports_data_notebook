"""W1 truncation test (validation E1; rulings 6 and 9). Check dates, all three tiers. For a cut fix j of a window, the inputs are
cut, V1 (the rotation's saved fit) is simulated again on the cut inputs, Y7's features are built again from the cut inputs and
compared with the saved table at fixes 0..j.
  reading A: every input ends at fix j.
  reading B: speed and the fix clock are known one fix further (j+1), as the shipped effort uses them; every other input at fix
             j+1 is replaced by a wrong value.
  control:   the whole window built again (must equal the saved table).
Cuts per rotation: 100 fixes drawn at random from all check fixes, and 34 more inside slides (flagged check turns, from 1 s
before the opposite lock to its end). The learner's own output is compared too, where a model was saved (U0, K0, P0).
usage: trunc.py ROTATION [debug] | trunc.py report [debug]"""
import dataclasses
import json
import sys
from types import SimpleNamespace

import numpy as np
import pandas as pd

import w1lib as L
import y7lib
import features as F7  # Y7's feature builder, imported unchanged

N_RANDOM, N_SLIDE = 100, 34
GROUPS = {"T0": "T0 other than V1's outputs", "T0v": "T0, V1's outputs (yaw rate, sideslip, lateral tyre g)", "T1": "T1 (pedals, gear)", "T2": "T2 (rpm, ratio, slip)"}
TOL_V1 = 0.02  # reading B's allowance on V1's outputs (integration grid), relative, same scale as TOL
TOL = 1e-4  # a change is counted when |new - saved| > TOL * max(1, |saved|), or when one is missing and the other is not


def cut_turn(turn, m):
    n = len(turn.t)
    kw = {f.name: getattr(turn, f.name)[:m].copy() for f in dataclasses.fields(turn)
          if isinstance(getattr(turn, f.name), np.ndarray) and len(getattr(turn, f.name)) == n}
    return dataclasses.replace(turn, **kw)


def cut_extra(e, m):
    f = lambda v: np.asarray(v, dtype=float)[:m].copy()
    return SimpleNamespace(throttle=f(e.throttle), brake=f(e.brake), gear=f(e.gear), rpm=f(e.rpm), has_gear=bool(e.has_gear), has_rpm=bool(e.has_rpm))


def spoil(turn, e):
    """Reading B: wrong values at the last kept fix for everything but speed and the clock."""
    turn.steer[-1] += 40.0
    turn.yaw[-1] += 30.0
    if turn.bank is not None:
        turn.bank[-1] += 0.05
    if turn.grade is not None:
        turn.grade[-1] += 0.05
    e.throttle[-1] = 1.0 - e.throttle[-1]
    e.brake[-1] += 20.0
    e.gear[-1] += 1.0
    e.rpm[-1] *= 1.3


def build(turn, e, x, ref, code):
    import candidate as c
    import harness as h

    case = h.prepare(pd.DataFrame({"turn": [turn]}), c.A)[0]
    out = h.run(case, x, c.A)
    on_fix = lambda col: np.interp(turn.t, case.grid, col)
    sm = SimpleNamespace(pred=on_fix(np.rad2deg(out[:, 2])), beta=on_fix(np.rad2deg(np.arctan2(out[:, 1], out[:, 0]))), lat=on_fix(out[:, 6]))
    names, X, s = F7.window(turn, e, sm, ref, code)
    return X, s, sm.pred


def changed(new, old):
    """Relative change per cell; inf where exactly one side is missing."""
    both = np.isnan(new) & np.isnan(old)
    one = np.isnan(new) ^ np.isnan(old)
    d = np.abs(new.astype(np.float64) - old.astype(np.float64)) / np.maximum(1.0, np.abs(old.astype(np.float64)))
    return np.where(both, 0.0, np.where(one, np.inf, d))


def run(k, debug):
    import lightgbm as lgb
    import merit

    W = L.work(debug)
    names, X, rows, wins = L.load(k, debug)
    dev = y7lib.frame(debug)
    assert list(dev.window_id) == list(wins.window_id)
    ex = merit.extra()
    xs = pd.read_pickle(L.C / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")["xs"]
    ref = {float(g): v for g, v in json.loads((L.src(debug) / f"ref_r{k}.json").read_text()).items()}
    codes = {name: i for i, name in enumerate(sorted(dev.period.unique()))}
    v1cols = np.array([n.startswith(("T0.v1yaw", "T0.v1beta", "T0.v1lat")) for n in names])
    tier = np.where(v1cols, "T0v", np.array([n.split(".")[0] for n in names]))  # T0v: V1's outputs; T0: the rest of T0
    group = np.load(W / "fix_group.npy")
    rng = np.random.default_rng(L.SEED + k)
    check = wins[wins.grp == k] if not debug else wins
    # the random cuts: uniform over check fixes that have a fix before and a fix after
    pool = np.concatenate([np.column_stack([np.full(n - 2, i), np.arange(1, n - 1)]) for i, n in zip(check.index, check.samples) if n >= 3])
    cuts = [("random", int(i), int(j)) for i, j in pool[rng.choice(len(pool), N_RANDOM, replace=False)]]
    fl = check[(check.run_s >= 0.12 - 1e-9) & (check.samples >= 3)]
    for i in rng.choice(fl.index.to_numpy(), min(N_SLIDE, len(fl)), replace=len(fl) < N_SLIDE):
        w = fl.loc[i]
        lo, hi = max(1, int(w.run_i) - 25), min(int(w.samples) - 2, int(w.run_i + round(w.run_s / 0.04) - 1))
        cuts.append(("slide", int(i), int(rng.integers(lo, max(lo, hi) + 1))))
    models = {}

    def model(arm, unit):
        p = W / f"model_{arm}_r{k}_{unit}.txt"
        if (arm, unit) not in models:
            models[arm, unit] = lgb.Booster(model_file=str(p)) if p.exists() else None
        return models[arm, unit]

    out = []
    for kind, i, j in cuts:
        w = wins.loc[i]
        turn, e = dev.turn[i], ex.loc[w.window_id]
        saved = np.asarray(X[w.row0 : w.row0 + w.samples])
        s_saved = rows[w.row0 : w.row0 + w.samples, 5]
        x = np.asarray(xs[turn.period], dtype=float)
        code = codes[w.period]
        rec = dict(set=kind, rotation=k, window_id=w.window_id, circuit=w.circuit, samples=int(w.samples), cut=j, flagged=bool(w.run_s >= 0.12 - 1e-9))
        Xf, sf, pf = build(cut_turn(turn, w.samples), cut_extra(e, w.samples), x, ref, code)
        rec["control_max"] = float(changed(Xf, saved).max())
        for reading in ("A", "B"):
            m = j + 1 if reading == "A" else j + 2
            tc, ec = cut_turn(turn, m), cut_extra(e, m)
            if reading == "B":
                spoil(tc, ec)
            Xc, sc, pc = build(tc, ec, x, ref, code)
            d = changed(Xc[: j + 1], saved[: j + 1])
            for t in GROUPS:
                cols = tier == t
                rec[f"{reading}_{t}_before"] = float(d[:j, cols].max()) if j else 0.0
                rec[f"{reading}_{t}_at"] = float(d[j, cols].max())
            rec[f"{reading}_v1out_at"] = float(d[j, v1cols].max())
            rec[f"{reading}_v1out_before"] = float(d[:j, v1cols].max())
            rec[f"{reading}_worst_at"] = names[int(np.argmax(d[j]))]
            rec[f"{reading}_worst_before"] = names[int(np.argmax(d[:j].max(0)))]
            rec[f"{reading}_sign_flips_before"] = int((sc[:j] != s_saved[:j]).sum())
            rec[f"{reading}_sign_flip_at"] = bool(sc[j] != s_saved[j])
            rec[f"{reading}_v1_at_deg_s"] = float(abs(pc[j] - pf[j]))
            rec[f"{reading}_v1_before_deg_s"] = float(np.abs(pc[:j] - pf[:j]).max())
            for arm, unit in (("U0", w.circuit), ("K0", str(int(group[w.row0 + j]))), ("P0", "all")):
                mo = model(arm, unit)
                if mo is None:
                    continue
                cols = L.columns(names, arm)
                a = mo.predict(Xc[: j + 1][:, cols]) * sc[: j + 1]
                b = mo.predict(saved[: j + 1][:, cols]) * s_saved[: j + 1]
                rec[f"{reading}_{arm}_before_deg_s"] = float(np.abs(a[:j] - b[:j]).max())
                rec[f"{reading}_{arm}_at_deg_s"] = float(abs(a[j] - b[j]))
                rec[f"{arm}_size_at_deg_s"] = float(abs(b[j]))
        out.append(rec)
    pd.DataFrame(out).to_pickle(W / f"trunc_r{k}.pkl")
    print("rotation", k, "cuts", len(out), flush=True)


def report(debug):
    W = L.work(debug)
    t = pd.concat([pd.read_pickle(p) for p in sorted(W.glob("trunc_r*.pkl"))], ignore_index=True)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 80)
    lines = []

    def say(*a):
        line = " ".join(str(x) for x in a); print(line); lines.append(line)

    say(f"cuts {len(t)}: random {int((t.set == 'random').sum())}, in slides {int((t.set == 'slide').sum())}; windows {t.window_id.nunique()};"
        f" cut fix: median {int(t.cut.median())}, range {t.cut.min()} to {t.cut.max()}; random cuts on flagged turns {int(((t.set == 'random') & t.flagged).sum())}")
    say(f"control (whole window built again against the saved table): cuts with any change over {TOL:g}: {int((t.control_max > TOL).sum())}; largest {t.control_max.max():.3g}")
    for name, d in (("300 random fixes", t[t.set == "random"]), ("cuts inside slides", t[t.set == "slide"])):
        say(f"\n== {name} ({len(d)} cuts): cuts with a changed feature (relative change over {TOL:g}), and the largest relative change")
        rows = []
        for reading in ("A", "B"):
            for tr, label in GROUPS.items():
                for where in ("before", "at"):
                    v = d[f"{reading}_{tr}_{where}"]
                    rows.append(dict(reading=reading, columns=label, fixes="before the cut fix" if where == "before" else "at the cut fix", cuts_changed=int((v > TOL).sum()),
                                     over_0_02=int((v > TOL_V1).sum()), exact_zero=int((v == 0).sum()), largest=float(v.max()), median=float(v.median())))
        say(pd.DataFrame(rows).to_string(index=False, float_format=lambda x: f"{x:.3g}"))
        for reading in ("A", "B"):
            say(f"  reading {reading}: V1's outputs change at the cut fix in {int((d[reading + '_v1out_at'] > TOL).sum())} cuts and before it in {int((d[reading + '_v1out_before'] > TOL).sum())};"
                f" V1's yaw rate at the cut fix moves by median {d[reading + '_v1_at_deg_s'].median():.3g}, 95th percentile {d[reading + '_v1_at_deg_s'].quantile(0.95):.3g}, largest {d[reading + '_v1_at_deg_s'].max():.3g} deg/s"
                f" (before the cut fix: largest {d[reading + '_v1_before_deg_s'].max():.3g}); sign of V1's yaw flips at the cut fix in {int(d[reading + '_sign_flip_at'].sum())} cuts, before it in {int((d[reading + '_sign_flips_before'] > 0).sum())}")
            say(f"    most changed feature at the cut fix (count of cuts): {d.loc[d[[reading + '_T0_at', reading + '_T0v_at']].max(axis=1) > TOL, reading + '_worst_at'].value_counts().head(5).to_dict()}")
            say(f"    most changed feature before the cut fix: {d.loc[d[[reading + '_T0_before', reading + '_T0v_before', reading + '_T1_before', reading + '_T2_before']].max(axis=1) > TOL, reading + '_worst_before'].value_counts().head(5).to_dict()}")
            for arm in ("U0", "K0", "P0"):
                if f"{reading}_{arm}_at_deg_s" in d:
                    a, b = d[f"{reading}_{arm}_at_deg_s"].dropna(), d[f"{reading}_{arm}_before_deg_s"].dropna()
                    say(f"    learner output {arm} ({len(a)} cuts): change at the cut fix median {a.median():.3g}, 95th percentile {a.quantile(0.95):.3g}, largest {a.max():.3g} deg/s"
                        f" (size of the correction there: median {d[arm + '_size_at_deg_s'].median():.3g}); before the cut fix largest {b.max():.3g} deg/s, cuts over 0.01 deg/s: {int((b > 0.01).sum())}")
    say("\n== Verdicts as fixed in the header (both sets of cuts together)")
    every = [f"{r}_{g}_{w}" for r in ("A",) for g in GROUPS for w in ("before", "at")]
    a_fail = int((t[every].max(axis=1) > TOL).sum())
    say(f"  as written (reading A, every column, fixes 0 to the cut fix, no change over {TOL:g}): {'PASS' if a_fail == 0 else 'FAIL'} ({a_fail} of {len(t)} cuts changed)")
    a_before = int((t[[c for c in every if c.endswith('before')]].max(axis=1) > TOL_V1).sum()) + int((t[[f"A_{g}_before" for g in ("T0", "T1", "T2")]].max(axis=1) > TOL).sum())
    say(f"  reading A at the fixes before the cut fix only, with B's allowances: cuts failing {a_before}")
    b_other = int((t[[f"B_{g}_{w}" for g in ("T0", "T1", "T2") for w in ("before", "at")]].max(axis=1) > TOL).sum())
    b_v1 = int((t[["B_T0v_before", "B_T0v_at"]].max(axis=1) > TOL_V1).sum())
    flips = int((t.B_sign_flips_before > 0).sum() + t.B_sign_flip_at.sum())
    say(f"  with the shipped effort excepted (reading B; columns other than V1's outputs unchanged over {TOL:g}; V1's outputs within {TOL_V1:g}): "
        f"{'PASS' if b_other + b_v1 == 0 else 'FAIL'} (cuts with another column changed {b_other}; cuts with V1's outputs beyond the allowance {b_v1}; cuts with a sign flip {flips})")
    (L.HERE / ("out_trunc_debug.txt" if debug else "out_trunc.txt")).write_text("\n".join(lines) + "\n")


if __name__ == "__main__":
    debug = "debug" in sys.argv
    if sys.argv[1] == "report":
        report(debug)
    else:
        run(int(sys.argv[1]), debug)
