"""Y7 step 3. One arm of the learner, three rotations. Gradient-boosted trees (lightgbm) from the causal feature table to a target
per fix. Capacity (tree size and number of rounds) is fixed on an inner split of the rotation's fit dates (its two date groups,
each validated on the other), then one fit on all fit dates, then one prediction of the check dates.
usage: learn.py ARM ROTATION THREADS [debug]     ARM: T0 T1 T2 (target: V1's residual) | placebo | loco | c1 | c4"""
import json
import sys
import time

import lightgbm as lgb
import numpy as np
import pandas as pd

import y7lib as L

CONFIGS = [dict(num_leaves=15, min_data_in_leaf=2000), dict(num_leaves=63, min_data_in_leaf=500), dict(num_leaves=255, min_data_in_leaf=200)]
BASE = dict(objective="regression", learning_rate=0.1, feature_fraction=0.5, bagging_fraction=0.5, bagging_freq=1, lambda_l2=1.0,
            max_bin=63, seed=L.SEED, deterministic=True, force_row_wise=True, verbose=-1, feature_pre_filter=False)
MAX_ROUNDS, PATIENCE = 1000, 50
TIER = dict(T0=("T0",), T1=("T0", "T1"), T2=("T0", "T1", "T2"), placebo=("T0", "T1", "T2"), loco=("T0", "T1", "T2"), c1=("T0",), c4=("T0",))


def partner_rows(wins, seed=L.SEED):
    """Placebo: for every window, the rows of another window of the same date, on another lap and more than 100 m away
    (lap and position are used to build the control only), aligned by time since the window start."""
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


def run(arm, k, debug):
    W = L.work(debug)
    names = json.loads((W / "names.json").read_text())
    cols = np.array([i for i, n in enumerate(names) if n.split(".")[0] in TIER[arm]])
    X = np.load(W / f"X_r{k}.npy")
    rows = np.load(W / f"rows_r{k}.npy")
    wins = pd.read_pickle(W / f"wins_r{k}.pkl")
    win = rows[:, 0].astype(int)
    yaw, v1, s = rows[:, 3], rows[:, 4], rows[:, 5]
    grp = wins.grp.to_numpy()[win]
    use = np.ones(len(rows), bool)
    info = dict(arm=arm, rotation=k, features=int(len(cols)))
    if arm == "c1":
        y = s * (rows[:, 6] - v1)
    elif arm == "c4":
        y = s * (rows[:, 7] - v1)
        use = (wins.g_finite & ~wins.g_extreme).to_numpy()[win] & np.isfinite(y)
        y = np.where(use, y, 0.0)
    elif arm == "placebo":
        src, fallback = partner_rows(wins)
        info["partner_fallbacks"] = fallback
        X = X[src]
        s = s[src]
        y = s * (yaw - v1)
    else:
        y = s * (yaw - v1)
    check = (grp == k) & use
    thin = rows[:, 1].astype(int) % 2 == 0  # fit dates: every second fix (12.5 Hz); check dates: every fix
    parts = [np.flatnonzero((grp == g) & use & thin) for g in sorted(set(grp)) if g != k]
    fit_rows = np.concatenate(parts)
    started = time.monotonic()

    def data(r, ref=None):
        return lgb.Dataset(X[r][:, cols], label=y[r], reference=ref, free_raw_data=False, params=dict(max_bin=BASE["max_bin"], feature_pre_filter=False))

    if arm == "loco":
        chosen = json.loads((W / f"log_T2_r{k}.json").read_text())["chosen"]
        pred = np.full(len(rows), np.nan, dtype=np.float32)
        circuit = wins.circuit.to_numpy()[win]
        info["circuits"] = {}
        for c in sorted(set(circuit[check])):
            tr = fit_rows[circuit[fit_rows] != c]
            te = np.flatnonzero(check & (circuit == c))
            model = lgb.train({**BASE, **chosen["config"]}, data(tr), num_boost_round=chosen["rounds"])
            pred[te] = model.predict(X[te][:, cols]) * s[te]
            info["circuits"][c] = dict(train_rows=int(len(tr)), train_dates=int(wins.date[np.unique(win[tr])].nunique()), check_rows=int(len(te)))
    else:
        trials = []
        sets = []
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
                    inner_removed=1 - best["inner_mse"] / zero)
        del sets
        model = lgb.train({**BASE, **best["config"]}, data(fit_rows), num_boost_round=best["rounds"])
        te = np.flatnonzero(check)
        pred = np.full(len(rows), np.nan, dtype=np.float32)
        pred[te] = model.predict(X[te][:, cols]) * s[te]
        gain = pd.Series(model.feature_importance("gain"), index=[names[i] for i in cols]).sort_values(ascending=False)
        info["top_features"] = {n: round(float(v / gain.sum()), 4) for n, v in gain.head(25).items()}
        info["gain_by_tier"] = {t: round(float(gain[[n for n in gain.index if n.startswith(t)]].sum() / gain.sum()), 4) for t in ("T0", "T1", "T2")}
    info.update(fit_rows=int(len(fit_rows)), check_rows=int(check.sum()), seconds=round(time.monotonic() - started, 1))
    np.save(W / f"pred_{arm}_r{k}.npy", pred)  # correction to V1's yaw rate in deg/s on check fixes, NaN elsewhere
    (W / f"log_{arm}_r{k}.json").write_text(json.dumps(info, indent=1))
    return info


if __name__ == "__main__":
    arm, k, threads = sys.argv[1], int(sys.argv[2]), int(sys.argv[3])
    BASE["num_threads"] = threads
    info = run(arm, k, "debug" in sys.argv)
    print(arm, k, {key: info[key] for key in ("features", "fit_rows", "check_rows", "seconds") if key in info}, info.get("chosen"),
          "inner removed", None if "inner_removed" not in info else round(info["inner_removed"], 3), flush=True)
