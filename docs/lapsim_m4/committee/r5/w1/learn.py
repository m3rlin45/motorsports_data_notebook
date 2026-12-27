"""W1 step 2. One job = one arm, one rotation, one unit. Y7's learner and settings (lightgbm, seed 814), on Y7's saved feature table.
  R0  Y7's T0 fitted again (rotation 1 only): a check that this script reproduces the saved run.
  P0  T0 without bank, grade, time in window and setup period; circuit seen; Y7's capacity procedure (unit: all).
  PL  placebo with T0 features (another window of the date, another lap, over 100 m away); Y7's procedure (unit: all).
  U0  T0, circuit never seen (unit: the held-out circuit); size and rounds of Y7's T0 for the rotation.
  K0  T0, corner never seen (unit: place group 0, 1, 2); size and rounds of Y7's T0 for the rotation.
  PU  P0's columns, circuit never seen (unit: circuit); size and rounds of P0 for the rotation.
  L2  (added after the header, a check of this script only) Y7's T2 circuit-unseen run fitted again: all 258 columns, T2's
      size and rounds; must reproduce Y7's saved correction.
usage: learn.py ARM ROTATION UNIT THREADS [debug]"""
import json
import sys
import time

import lightgbm as lgb
import numpy as np
import pandas as pd

import w1lib as L

CONFIGS = [dict(num_leaves=15, min_data_in_leaf=2000), dict(num_leaves=63, min_data_in_leaf=500), dict(num_leaves=255, min_data_in_leaf=200)]
BASE = dict(objective="regression", learning_rate=0.1, feature_fraction=0.5, bagging_fraction=0.5, bagging_freq=1, lambda_l2=1.0,
            max_bin=63, seed=L.SEED, deterministic=True, force_row_wise=True, verbose=-1, feature_pre_filter=False)
MAX_ROUNDS, PATIENCE = 1000, 50


def partner_rows(wins, seed=L.SEED):
    """Y7's placebo draw, unchanged."""
    rng = np.random.default_rng(seed)
    src = np.empty(int(wins.samples.sum()), dtype=np.int64)
    fallback = 0
    for _, g in wins.groupby("date", sort=True):
        for i in g.index:
            me = g.loc[i]
            far = np.hypot(g.xm - me.xm, g.ym - me.ym) > 100
            other = (g.sid != me.sid) | (g.lap0 != me.lap0)
            cand = g[far & other]
            if not len(cand):
                fallback += 1
                cand = g[far] if far.any() else g[g.index != i]
            if not len(cand):
                cand = g
            longer = cand[cand.samples >= me.samples]
            pool = longer if len(longer) else cand
            j = pool.loc[rng.choice(pool.index.to_numpy())]
            src[me.row0 : me.row0 + me.samples] = j.row0 + np.arange(me.samples) % j.samples
    return src, fallback


def run(arm, k, unit, debug):
    W = L.work(debug)
    names, X, rows, wins = L.load(k, debug)
    cols = np.arange(len(names)) if arm == "L2" else L.columns(names, arm)
    win = rows[:, 0].astype(int)
    yaw, v1, s = rows[:, 3], rows[:, 4], rows[:, 5]
    grp = wins.grp.to_numpy()[win]
    circuit = wins.circuit.to_numpy()[win]
    info = dict(arm=arm, rotation=k, unit=unit, features=int(len(cols)))
    take = np.arange(len(rows))  # feature row used for each row (the placebo redirects it)
    if arm == "PL":
        take, fallback = partner_rows(wins)
        info["partner_fallbacks"] = fallback
        s = s[take]
    y = s * (yaw - v1)
    check = grp == k
    thin = rows[:, 1].astype(int) % 2 == 0
    parts = [np.flatnonzero((grp == g) & thin) for g in sorted(set(grp)) if g != k]
    fit_rows = np.concatenate(parts)
    started = time.monotonic()

    def feats(r):
        r = take[r]
        order = np.argsort(r, kind="stable")
        out = np.empty((len(r), len(cols)), np.float32)
        out[order] = np.asarray(X[r[order]])[:, cols]
        return out

    def data(r, ref=None):
        return lgb.Dataset(feats(r), label=y[r], reference=ref, free_raw_data=False, params=dict(max_bin=BASE["max_bin"], feature_pre_filter=False))

    if arm in ("U0", "K0", "PU", "L2"):
        if arm == "L2":
            chosen = json.loads((L.src(debug) / f"log_T2_r{k}.json").read_text())["chosen"]
        elif arm == "PU":
            chosen = json.loads((W / f"log_P0_r{k}_all.json").read_text())["chosen"]
        else:
            chosen = json.loads((L.src(debug) / f"log_T0_r{k}.json").read_text())["chosen"]
        if arm == "K0":
            g = int(unit)
            near = np.load(W / "fix_near.npy", mmap_mode="r")[:, g]
            group = np.load(W / "fix_group.npy")
            tr = fit_rows[~np.asarray(near[fit_rows])]
            te = np.flatnonzero(check & (group == g))
        else:
            tr = fit_rows[circuit[fit_rows] != unit]
            te = np.flatnonzero(check & (circuit == unit))
        info.update(chosen=chosen, train_rows=int(len(tr)), train_dates=int(wins.date[np.unique(win[tr])].nunique()) if len(tr) else 0,
                    train_windows=int(len(np.unique(win[tr]))), fit_rows_all=int(len(fit_rows)), check_rows=int(len(te)))
        if len(te) and len(tr):
            model = lgb.train({**BASE, **chosen["config"]}, data(tr), num_boost_round=chosen["rounds"])
            corr = model.predict(feats(te)) * s[te]
            model.save_model(str(W / f"model_{arm}_r{k}_{unit}.txt"))
        else:
            corr = np.zeros(len(te))
    else:
        trials, sets = [], []
        for a, b in ((0, 1), (1, 0)):
            tr = data(parts[a])
            sets.append((tr, data(parts[b], tr), len(parts[b])))
        for config in CONFIGS:
            its, sse = [], 0.0
            for tr, va, n in sets:
                model = lgb.train({**BASE, **config}, tr, num_boost_round=MAX_ROUNDS, valid_sets=[va],
                                  callbacks=[lgb.early_stopping(PATIENCE, verbose=False)])
                its.append(int(model.best_iteration or MAX_ROUNDS))
                sse += float(model.best_score["valid_0"]["l2"]) * n
            trials.append(dict(config=config, best_iterations=its, inner_mse=sse / len(fit_rows), rounds=max(1, int(round(np.mean(its))))))
        zero = float(np.mean(y[fit_rows] ** 2))
        best = min(trials, key=lambda t: t["inner_mse"])
        info.update(trials=trials, chosen=dict(config=best["config"], rounds=best["rounds"]), inner_mse_zero=zero,
                    inner_removed=1 - best["inner_mse"] / zero, train_rows=int(len(fit_rows)))
        del sets
        model = lgb.train({**BASE, **best["config"]}, data(fit_rows), num_boost_round=best["rounds"])
        te = np.flatnonzero(check)
        corr = model.predict(feats(te)) * s[te]
        if arm == "P0":
            model.save_model(str(W / f"model_{arm}_r{k}_{unit}.txt"))
        gain = pd.Series(model.feature_importance("gain"), index=[names[i] for i in cols]).sort_values(ascending=False)
        info["top_features"] = {n: round(float(v / gain.sum()), 4) for n, v in gain.head(25).items()}
        info["check_rows"] = int(len(te))
    info["seconds"] = round(time.monotonic() - started, 1)
    np.savez(W / f"pred_{arm}_r{k}_{unit}.npz", rows=te, corr=corr.astype(np.float32))  # correction to V1's yaw rate, deg/s
    (W / f"log_{arm}_r{k}_{unit}.json").write_text(json.dumps(info, indent=1))
    return info


if __name__ == "__main__":
    arm, k, unit, threads = sys.argv[1], int(sys.argv[2]), sys.argv[3], int(sys.argv[4])
    BASE["num_threads"] = threads
    info = run(arm, k, unit, "debug" in sys.argv)
    print(arm, k, unit, {key: info[key] for key in ("features", "train_rows", "check_rows", "seconds") if key in info}, info.get("chosen"),
          "inner removed", None if "inner_removed" not in info else round(info["inner_removed"], 3), flush=True)
