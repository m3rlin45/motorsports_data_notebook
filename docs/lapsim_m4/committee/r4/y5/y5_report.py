"""Y5 tables. Run from the m4-y5 worktree:  uv run --no-sync python <this file> V1            (gate 3: the table code on V1 alone)
                                              uv run --no-sync python <this file> V1 A B [--seed 814]
Reads fits.jsonl and eval/*.pkl (written by y5_run.py) and V1's saved fit-frame tables (r2/z3/eval). Prints every table of the
header and writes kills_<seed>.json. Measured lat_g, long_g, rpm and gear are used as diagnostics and labels only."""

import json
import sys
from pathlib import Path

import numpy as np
import pandas as pd

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import y5model as m  # noqa: E402
import candidate as c  # noqa: E402
import harness as h  # noqa: E402
import merit  # noqa: E402

pd.set_option("display.width", 250, "display.max_columns", 80, "display.max_rows", 400)
args = sys.argv[1:]
SEED = 814
if "--seed" in args:
    SEED = int(args[args.index("--seed") + 1])
    args = args[: args.index("--seed")]
ARMS = args
ROTATIONS = (1, 2, 3)
PERTURB = ["ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]
ROT_OF_FOLD = {fold: k for k, folds in h.GROUPS.items() for fold in folds}

W = merit.windows()
W["rotation"] = W.fold.map(ROT_OF_FOLD)
W["dc"] = np.where(W.kind != "direction change", "", np.where(W.group == "sliding", "flagged", "unflagged"))
SUBSETS = {
    "all": np.ones(len(W), bool), **{kind: (W.kind == kind).to_numpy() for kind in merit.KINDS},
    "gripping": (W.group == "gripping").to_numpy(), "sliding": (W.group == "sliding").to_numpy(),
    "runs of 0.3 s or more": (W.counter_s >= 0.3 - 1e-9).to_numpy(),
    "runs of 0.12 to 0.3 s": ((W.counter_s >= 0.12 - 1e-9) & (W.counter_s < 0.3 - 1e-9)).to_numpy(),
    "direction change, flagged": (W.dc == "flagged").to_numpy(), "direction change, unflagged": (W.dc == "unflagged").to_numpy(),
}


def seed_of(arm):
    return 814 if arm == "V1" else SEED


def load(arm):
    seed = seed_of(arm)
    check, pred, train = [], [], []
    for k in ROTATIONS:
        e = pd.read_pickle(HERE / "eval" / f"{arm}_r{k}_{seed}_check.pkl")
        check.append(e["check"].assign(rotation=k))
        pred.append(e["pred"])
        if arm == "V1":
            train.append(pd.read_pickle(m.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_814.pkl")["train"].assign(rotation=k))
        else:
            train.append(pd.read_pickle(HERE / "eval" / f"{arm}_r{k}_{seed}_train.pkl")["train"].assign(rotation=k))
    return dict(check=pd.concat(check, ignore_index=True), pred=pd.concat(pred, ignore_index=True).set_index("window_id"),
                train=pd.concat(train, ignore_index=True))


DATA = {arm: load(arm) for arm in ARMS}
KILL = {}

# ---------------------------------------------------------------- 1. rows against V1


def per_date(table, mask, column="sse"):
    t = W[mask].merge(table[["window_id", column]], on="window_id", validate="one_to_one")
    sums = t.groupby("date")[["samples", "yaw2", column]].sum()
    return np.sqrt(sums[column] / sums.samples), np.sqrt(sums.yaw2 / sums.samples), t


def figure(rmse, rms):
    return 100 * float(rmse.mean()) / float(rms.mean())


print(f"== 1. Rows against V1 (check dates of the three rotations; seed {SEED}; intervals: 2,000 resamples of dates, 2.5 to 97.5%)")
rows = []
for name, mask in SUBSETS.items():
    base_rmse, base_rms, base_t = per_date(DATA["V1"]["check"], mask)
    index = np.random.default_rng(814).integers(0, len(base_rmse), (2000, len(base_rmse)))
    base_boot = 100 * base_rmse.to_numpy()[index].mean(1) / base_rms.to_numpy()[index].mean(1)
    for arm in ARMS:
        rmse, rms, t = per_date(DATA[arm]["check"], mask)
        assert list(rmse.index) == list(base_rmse.index)
        one = merit._one(t, "sse")
        boot = 100 * rmse.to_numpy()[index].mean(1) / rms.to_numpy()[index].mean(1)
        diff = rmse - base_rmse
        row = dict(row=name, arm=arm, turns=one["turns"], dates=one["dates"], figure=one["pct"], lo=np.percentile(boot, 2.5), hi=np.percentile(boot, 97.5),
                   pooled=100 * np.sqrt(t.sse.sum() / t.yaw2.sum()), minus_V1=one["pct"] - figure(base_rmse, base_rms),
                   d_lo=np.percentile(boot - base_boot, 2.5), d_hi=np.percentile(boot - base_boot, 97.5),
                   rmse_diff=diff.mean(), rmse_diff_se=diff.sem(), dates_below=float((diff < 0).mean()))
        for k in ROTATIONS:
            tk = t[t.rotation == k]
            row[f"r{k}"] = merit._one(tk, "sse")["pct"] if len(tk) else np.nan
        rows.append(row)
rows = pd.DataFrame(rows)
print(rows.round(3).to_string(index=False))
rows.to_csv(HERE / f"rows_{SEED}.csv", index=False)
for arm in ARMS:
    official = merit.merit(DATA[arm]["check"])
    mine = rows[rows.arm == arm].set_index("row").figure
    assert np.allclose(official.pct.to_numpy(), mine.reindex(official.index).to_numpy()), "subset rows differ from merit.merit"
    print(arm, "merit.merit:", " / ".join(f"{v:.2f}" for v in official.pct), "| turns scored", official.attrs["turns_scored"])
ROW = {(r.row, r.arm): r.figure for r in rows.itertuples()}

# ---------------------------------------------------------------- 2. the gate
print("\n== 2. Gate: per-date RMSE, model minus formula (deg/s), mean over the dates having the type; limit +0.25")
gate = []
GATE_SETS = {kind: SUBSETS[kind] for kind in merit.KINDS} | {key: SUBSETS[key] for key in ("direction change, flagged", "direction change, unflagged")}
for arm in ARMS:
    for name, mask in GATE_SETS.items():
        t = W[mask].merge(DATA[arm]["check"][["window_id", "sse", "sse_formula"]], on="window_id", validate="one_to_one")
        sums = t.groupby(["rotation", "date"])[["samples", "sse", "sse_formula"]].sum()
        diff = np.sqrt(sums.sse / sums.samples) - np.sqrt(sums.sse_formula / sums.samples)
        row = dict(arm=arm, type=name, dates=len(diff), model=float(np.sqrt(sums.sse / sums.samples).mean()), formula=float(np.sqrt(sums.sse_formula / sums.samples).mean()),
                   margin=diff.mean(), se=diff.sem(), within=bool(diff.mean() <= 0.25))
        for k in ROTATIONS:
            row[f"r{k}"] = diff.xs(k, level="rotation").mean() if k in diff.index.get_level_values("rotation") else np.nan
        gate.append(row)
gate = pd.DataFrame(gate)
print(gate.round(3).to_string(index=False))
gate.to_csv(HERE / f"gate_{SEED}.csv", index=False)

# ---------------------------------------------------------------- 3. fits
print("\n== 3. Fits")
records = [json.loads(line) for line in (HERE / "fits.jsonl").read_text().splitlines()]
by_fit = {}
for r in records:
    by_fit.setdefault(r["fit"], []).append(r)
fit_rows, start_rows = [], []
for arm in ARMS:
    for k in ROTATIONS:
        fid = f"{arm}/r{k}/{seed_of(arm)}"
        group = sorted(by_fit.get(fid, []), key=lambda r: r["cost"])
        if len(group) != 8:
            if arm != "V1":
                print("INCOMPLETE", fid, len(group))
            continue
        for g in group:
            g["theta"] = np.array(g["theta"])
            start_rows.append(dict(fit=fid, start=g["start"], objective=g["rmse"], nfev=g["nfev"], status=g["status"], **g["values"]))
        best = group[0]
        spec = m.spec(sorted(best["xs"]), arm)
        near = [g for g in group if g["rmse"] <= best["rmse"] * 1.01]
        spread = c.spread(group)
        row = dict(fit=fid, objective=best["rmse"], nfev=best["nfev"], status=best["status"], within_1pct=len(near),
                   at_budget=sum(g["status"] == 0 for g in group), worst_objective=group[-1]["rmse"],
                   bounds=" ".join(m.bounds_hit(best["theta"], spec)) or "none", **best["values"],
                   best3_objective_range=spread["best_three"]["objective"], seconds=sum(g["seconds"] for g in group))
        for name in m.ARMS[arm]:
            row[f"{name}_all8"] = f"{min(g['values'][name] for g in group):.3f} to {max(g['values'][name] for g in group):.3f}"
            row[f"{name}_within1pct"] = f"{min(g['values'][name] for g in near):.3f} to {max(g['values'][name] for g in near):.3f}"
            row[f"{name}_best3_rel_range"] = spread["best_three"][name]
        others = [n for n in spread["within_1pct"] if n not in ("objective", "delay")]
        row["within1pct_max_rel_range"] = max(spread["within_1pct"][n] for n in others)
        row["within1pct_delay_range"] = spread["within_1pct"]["delay"]
        fit_rows.append(row)
if fit_rows:
    print(pd.DataFrame(fit_rows).round(4).to_string(index=False))
    starts = pd.DataFrame(start_rows)
    print("all starts:"); print(starts.round(4).to_string(index=False))
    pd.DataFrame(fit_rows).to_csv(HERE / f"fits_{SEED}.csv", index=False)

# ---------------------------------------------------------------- 4. extremes
print("\n== 4. Extremes (simulated |sideways speed| > forward speed) and nonfinite output, by frame and measured group")
ext = []
for arm in ARMS:
    for frame in ("check", "train"):
        t = DATA[arm][frame].merge(W[["window_id", "group"]], on="window_id", validate="many_to_one")  # a window is in two fit frames
        for (k, group), g in t.groupby(["rotation", "group"]):
            ext.append(dict(arm=arm, frame="fit" if frame == "train" else frame, rotation=k, group=group, turns=len(g), at_fit=int(g.extreme.sum()),
                            **{name: int(g["extreme_" + name].sum()) for name in PERTURB}, nonfinite=int(g.nonfinite.sum())))
ext = pd.DataFrame(ext)
print(ext.to_string(index=False))
print("totals:"); print(ext.groupby(["arm", "frame", "group"])[["turns", "at_fit"] + PERTURB + ["nonfinite"]].sum().to_string())
ext.to_csv(HERE / f"extremes_{SEED}.csv", index=False)
print("rows at ratio and front grip changed by 10% (check frames, no refit); a sliding row moving by more than 3 is a fit on a cliff:")
cliff = []
for arm in ARMS:
    base = merit.merit(DATA[arm]["check"]).pct
    for name in PERTURB:
        moved = merit.merit(DATA[arm]["check"], "sse_" + name).pct
        cliff.append(dict(arm=arm, change=name, all=moved["all"], gripping=moved["gripping"], sliding=moved["sliding"], sliding_move=moved["sliding"] - base["sliding"],
                          cliff=bool(abs(moved["sliding"] - base["sliding"]) > 3)))
print(pd.DataFrame(cliff).round(2).to_string(index=False))

# ---------------------------------------------------------------- per-fix frame
dev = h.dev().set_index("window_id")
extra = merit.extra()
group_of = W.set_index("window_id").group
counter_of = W.set_index("window_id").counter_s
order = list(DATA["V1"]["check"].window_id)


def runs(mask):
    """(start index, length) of every run of True."""
    edge = np.diff(np.concatenate([[0], mask.astype(np.int8), [0]]))
    starts, ends = np.flatnonzero(edge == 1), np.flatnonzero(edge == -1)
    return list(zip(starts, ends - starts))


# ---------------------------------------------------------------- 5. the frozen flag on the simulated yaw
print("\n== 5. Frozen flag (|steering| > 20 deg, |yaw| > 8 deg/s, opposite signs, run of 0.12 s or more) on the simulated yaw against the measured flag")
conf = []
for arm in ARMS:
    pred = DATA[arm]["pred"].pred
    count = dict(hit=0, miss_run_elsewhere=0, miss_no_run=0, false_alarm=0, gripping=0, sliding=0, hit_long=0, long=0)
    errors = []
    for wid in order:
        turn = dev.turn[wid]
        measured = [r for r in runs((np.abs(turn.steer) > 20) & (np.abs(turn.yaw) > 8) & (np.sign(turn.steer) != np.sign(turn.yaw))) if r[1] >= 3]
        p = pred[wid].astype(float)
        simulated = [r for r in runs((np.abs(turn.steer) > 20) & (np.abs(p) > 8) & (np.sign(turn.steer) != np.sign(p))) if r[1] >= 3]
        assert bool(measured) == (group_of[wid] == "sliding")
        count[group_of[wid]] += 1
        if not measured:
            count["false_alarm"] += bool(simulated)
            continue
        long = counter_of[wid] >= 0.3 - 1e-9
        count["long"] += long
        start = turn.t[max(measured, key=lambda r: r[1])[0]]
        gaps = [turn.t[s] - start for s, _ in simulated]
        if gaps and min(abs(g) for g in gaps) <= 0.5 + 1e-9:
            count["hit"] += 1
            count["hit_long"] += long
            errors.append(min(gaps, key=abs))
        elif gaps:
            count["miss_run_elsewhere"] += 1
        else:
            count["miss_no_run"] += 1
    q = np.percentile(errors, [25, 50, 75]) if errors else [np.nan] * 3
    conf.append(dict(arm=arm, sliding_turns=count["sliding"], hit=count["hit"], miss_simulated_run_elsewhere=count["miss_run_elsewhere"], miss_no_simulated_run=count["miss_no_run"],
                     hit_of_runs_0p3_or_more=f"{count['hit_long']} of {count['long']}", gripping_turns=count["gripping"], false_alarm=count["false_alarm"],
                     false_alarm_pct=100 * count["false_alarm"] / count["gripping"], onset_error_q25=q[0], onset_error_median=q[1], onset_error_q75=q[2]))
print(pd.DataFrame(conf).round(3).to_string(index=False))

# ---------------------------------------------------------------- 6. bias tables (gripping turns)
grip = [wid for wid in order if group_of[wid] == "gripping"]


def ratio(wid):  # checks8.py
    t, e = dev.turn[wid], extra.loc[wid]
    gear = np.round(e.gear)
    ok = np.isfinite(e.rpm) & np.isfinite(gear) & (gear >= 1) & (t.speed > 8) & (e.rpm > 1500)
    for i in np.nonzero(np.concatenate([[False], np.diff(gear) != 0]))[0]:
        ok[max(0, i - 8):i + 9] = False
    return np.where(ok, e.rpm / t.speed, np.nan), gear, ok


ref, store = {}, {}
for wid in grip:
    store[wid] = ratio(wid)
    e = extra.loc[wid]
    rho, gear, ok = store[wid]
    light = ok & (e.throttle < 0.3) & (e.brake < 1) & (np.abs(e.long_g) < 0.15)
    for value in np.unique(gear[light]):
        ref.setdefault((dev.date[wid], int(value)), []).extend(rho[light & (gear == value)].tolist())
ref = {key: float(np.median(v)) for key, v in ref.items() if len(v) >= 50}
parts = []
for wid in grip:
    t, e = dev.turn[wid], extra.loc[wid]
    rho, gear, ok = store[wid]
    base = np.array([ref.get((dev.date[wid], int(g)), np.nan) if np.isfinite(g) else np.nan for g in gear])
    part = dict(yaw=t.yaw, lat=np.asarray(e.lat_g, float), lon=np.asarray(e.long_g, float), thr=np.asarray(e.throttle, float), brk=np.asarray(e.brake, float),
                srate=np.abs(np.gradient(t.steer, t.t)), slip=rho / base - 1)
    for arm in ARMS:
        part[arm] = DATA[arm]["pred"].pred[wid].astype(float) - t.yaw
    parts.append(pd.DataFrame(part))
f = pd.concat(parts, ignore_index=True)
f["alat"] = f.lat.abs()
f["phase"] = np.select([f.brk > 5, (f.brk > 1) | (f.lon < -0.15), f.thr > 0.6, f.thr > 0.2], ["1 brake over 5 bar", "2 light brake or decel", "5 throttle over 0.6", "4 part throttle"], "3 coast")
f["latband"] = pd.cut(f.alat, [0, 0.4, 0.8, 1.1, 9])
f["fast"] = np.where(f.srate > 60, "steering rate over 60", "under 60")
f["slipping"] = np.where(f.slip.abs() > 0.02, "slip over 2%", np.where(f.slip.notna(), "slip within 2%", "no slip value"))
print(f"\n== 6a. Numerics's cuts (checks8.py), gripping turns: {len(f)} fixes. Per arm: share of that arm's gripping squared error, % of rms yaw, gain = sum(model x gyro) / sum(gyro^2)")


def cuts(by):
    out = {}
    for arm in ARMS:
        total = float((f[arm] ** 2).sum())
        g = f.groupby(by, observed=True)
        table = pd.DataFrame({"fixes%": 100 * g.size() / len(f)})
        table[f"{arm} sse%"] = 100 * g[arm].apply(lambda e: (e**2).sum()) / total
        table[f"{arm} pct"] = 100 * np.sqrt(g[arm].apply(lambda e: (e**2).sum()) / g.yaw.apply(lambda y: (y**2).sum()))
        table[f"{arm} gain"] = g.apply(lambda d: (d[arm] * d.yaw).sum() / (d.yaw**2).sum() + 1, include_groups=False)
        out[arm] = table
    merged = out[ARMS[0]]
    for arm in ARMS[1:]:
        merged = merged.join(out[arm].drop(columns="fixes%"))
    return merged


for arm in ARMS:
    print(arm, "gripping rms error", round(float(np.sqrt((f[arm] ** 2).mean())), 3))
tables = {"phase": cuts("phase"), "lateral g": cuts("latband"), "phase x lateral g": cuts(["phase", "latband"]), "steering rate x wheel slip": cuts(["fast", "slipping"])}
for title, table in tables.items():
    print(f"-- by {title}"); print(table.round(2).to_string())
    table.to_csv(HERE / f"cuts_{title.replace(' ', '_')}_{SEED}.csv")
hard = f[(f.brk > 5) & (f.alat > 0.8)]
print("-- A's kill cut: brake over 5 bar and |lat_g| above 0.8, gripping fixes:", len(hard))
for arm in ARMS:
    gain = float((hard[arm] * hard.yaw).sum() / (hard.yaw**2).sum() + 1)
    bands = {str(band): float((d[arm] * d.yaw).sum() / (d.yaw**2).sum() + 1) for band, d in hard.groupby("latband", observed=True)}
    print(f"   {arm}: gain {gain:.4f}; by band {({k: round(v, 4) for k, v in bands.items()})}")
    KILL.setdefault(arm, {})["gain_brake5_lat0.8"] = gain
    KILL[arm]["gain_bands"] = bands

print("\n== 6b. Physics's table A (d03_grip.py): turn-signed mean error, (model - gyro) x sign(lat_g), deg/s, gripping turns, by |lat_g| and long_g")
f["es"] = np.sign(f.lat)
f["latb"] = pd.cut(f.alat, [0, 0.3, 0.6, 0.9, 1.1, 2])
f["lonb"] = pd.cut(f.lon, [-2, -0.6, -0.3, -0.1, 0.1, 0.25, 2])
g = f.groupby(["latb", "lonb"], observed=True)
print("share of fixes, %:"); print((100 * g.size() / len(f)).unstack("lonb").round(2).to_string())
for arm in ARMS:
    signed = (f[arm] * f.es).groupby([f.latb, f.lonb], observed=True).mean().unstack("lonb")
    print(f"{arm}: bias"); print(signed.round(2).to_string())
    signed.to_csv(HERE / f"bias_{arm}_{SEED}.csv")
    cell = f[(f.alat > 0.9) & (f.alat <= 1.1) & (f.lon > 0.25)]
    KILL[arm]["bias_lat0.9-1.1_long0.25"] = float((cell[arm] * cell.es).mean())
    KILL[arm]["bias_fixes"] = len(cell)
    print(f"   {arm}: bias at |lat_g| 0.9 to 1.1 and long_g above 0.25: {KILL[arm]['bias_lat0.9-1.1_long0.25']:.3f} deg/s over {len(cell)} fixes")

# ---------------------------------------------------------------- kills
print("\n== Kills (header's readings; unrounded)")
for arm in ARMS:
    KILL[arm]["rows"] = {name: ROW[(name, arm)] for name in SUBSETS}
    total = DATA[arm]["check"]["extreme_front_grip_1.1"].sum() + DATA[arm]["train"]["extreme_front_grip_1.1"].sum()
    KILL[arm]["extremes_front_grip_1.1_check_and_fit"] = int(total)
v1 = KILL["V1"]
if "A" in ARMS or "AB" in ARMS:
    for arm in [a for a in ("A", "AB") if a in ARMS]:
        a = KILL[arm]
        a["kill_gain_below_0.95"] = bool(a["gain_brake5_lat0.8"] < 0.95)
        a["gripping_gain_over_V1"] = v1["rows"]["gripping"] - a["rows"]["gripping"]
        a["kill_gripping_under_0.3"] = bool(a["gripping_gain_over_V1"] < 0.3)
        print(f"{arm} (A's kill): gain {a['gain_brake5_lat0.8']:.4f} (V1 {v1['gain_brake5_lat0.8']:.4f}) below 0.95: {a['kill_gain_below_0.95']}; "
              f"gripping V1 {v1['rows']['gripping']:.3f} minus arm {a['rows']['gripping']:.3f} = {a['gripping_gain_over_V1']:.3f}, under 0.3: {a['kill_gripping_under_0.3']}")
for arm in [a for a in ("B", "AB") if a in ARMS]:
    b = KILL[arm]
    b["kill_bias_not_halved"] = bool(abs(b["bias_lat0.9-1.1_long0.25"]) > 1.43)
    b["gentle_change"] = b["rows"]["gentle"] - v1["rows"]["gentle"]
    b["medium_change"] = b["rows"]["medium"] - v1["rows"]["medium"]
    b["kill_gentle_or_medium"] = bool(b["gentle_change"] >= 0.2 or b["medium_change"] >= 0.2)
    b["kill_extreme"] = bool(b["extremes_front_grip_1.1_check_and_fit"] > 0)
    print(f"{arm} (B's kill): bias {b['bias_lat0.9-1.1_long0.25']:.3f} (V1 {v1['bias_lat0.9-1.1_long0.25']:.3f}) beyond 1.43: {b['kill_bias_not_halved']}; gentle {b['gentle_change']:+.3f}, "
          f"medium {b['medium_change']:+.3f}, either at or above +0.2: {b['kill_gentle_or_medium']}; extremes at front grip x 1.1 (check and fit frames): "
          f"{b['extremes_front_grip_1.1_check_and_fit']}, any: {b['kill_extreme']}")
print("V1 reference for gate 3: bias", round(v1["bias_lat0.9-1.1_long0.25"], 3), "(physics -2.85); gain by band", {k: round(x, 3) for k, x in v1["gain_bands"].items()}, "(numerics 0.94, 0.92)")
(HERE / f"kills_{SEED}.json").write_text(json.dumps(KILL, indent=1))
