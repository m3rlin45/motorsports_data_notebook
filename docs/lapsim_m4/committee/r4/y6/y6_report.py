"""Y6 tables from fits.jsonl and eval/. Run from the m4-y6 worktree: uv run --no-sync python <this file> > report_out.txt"""
import json
import sys
from collections import defaultdict
from pathlib import Path

import numpy as np
import pandas as pd

OUT = Path(__file__).parent
sys.path.insert(0, str(OUT))
import y6  # noqa: E402
from y6 import c, h, merit  # noqa: E402

pd.set_option("display.width", 250); pd.set_option("display.max_columns", 60); pd.set_option("display.max_rows", 200)
ROT, SEEDS = (1, 2, 3), (814, 815, 816)
ROWS = ["all", "gentle", "medium", "near limit", "direction change", "gripping", "sliding"]
EXTRA_ROWS = ["runs 0.3 s or more", "runs 0.12 to 0.3 s", "direction change, flagged", "direction change, not flagged"]
VARIANTS = ["", "_ratio_0.9", "_ratio_1.1", "_front_grip_0.9", "_front_grip_1.1"]
W = merit.windows()

results = defaultdict(list)
for line in (OUT / "fits.jsonl").read_text().splitlines():
    r = json.loads(line)
    results[r["fit"]].append(r)
for rs in results.values():
    rs.sort(key=lambda r: r["cost"])
z3 = defaultdict(list)
for line in (y6.COMMITTEE / "r2" / "z3" / "fits.jsonl").read_text().splitlines():
    r = json.loads(line)
    z3[r["fit"]].append(r)


def load(arm, k, seed):
    return pd.read_pickle(OUT / "eval" / f"{arm}_r{k}_{seed}.pkl")


def subset(t, row):
    if row == "all":
        return t
    if row in merit.KINDS:
        return t[t.kind == row]
    if row in ("gripping", "sliding"):
        return t[t.group == row]
    if row == "runs 0.3 s or more":
        return t[t.counter_s >= 0.3 - 1e-9]
    if row == "runs 0.12 to 0.3 s":
        return t[(t.counter_s >= merit.SLIDE_S - 1e-9) & (t.counter_s < 0.3 - 1e-9)]
    if row == "direction change, flagged":
        return t[(t.kind == "direction change") & (t.group == "sliding")]
    if row == "direction change, not flagged":
        return t[(t.kind == "direction change") & (t.group == "gripping")]
    raise KeyError(row)


def figure(sums, columns):
    """sums: per-date sums (samples, yaw2, columns...). The figure for each column."""
    denom = np.sqrt(sums.yaw2 / sums.samples).mean()
    return {col: 100 * float(np.sqrt(sums[col] / sums.samples).mean() / denom) for col in columns}


def boot(t, columns, n=2000, seed=1137):
    """Point figures and 2,000 resamples of the dates for each column; arrays per column."""
    sums = t.groupby("date")[["samples", "yaw2", *columns]].sum()
    rng = np.random.default_rng(seed)
    pick = rng.integers(0, len(sums), size=(n, len(sums)))
    rms = np.sqrt(sums.yaw2 / sums.samples).to_numpy()[pick].mean(axis=1)
    out = {col: 100 * np.sqrt(sums[col] / sums.samples).to_numpy()[pick].mean(axis=1) / rms for col in columns}
    return figure(sums, columns), out


def interval(x):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return f"[{lo:.1f}, {hi:.1f}]"


def interval2(x):
    lo, hi = np.percentile(x, [2.5, 97.5])
    return f"[{lo:+.2f}, {hi:+.2f}]"


def check_table(arm, seed):
    parts = []
    for k in ROT:
        e = load(arm, k, seed)
        t = e["check"].merge(e["trace"].drop(columns=["sse", "date", "kind", "period", "samples", "extreme"]), on="window_id")
        parts.append(t.assign(rotation=k))
    t = pd.concat(parts, ignore_index=True)
    return W[["window_id", "yaw2", "counter_s", "group"]].merge(t, on="window_id", validate="one_to_one")


print("=" * 20, "TABLE 1. The fitted rears")
SPECS = {}
def rear_table(arm):
    rows = []
    for seed in SEEDS:
        for k in ROT:
            fid = f"{arm}/r{k}/{seed}"
            rs = results.get(fid, [])
            if len(rs) < 8:
                print("NOT COMPLETE:", fid, len(rs)); continue
            best = rs[0]
            near = [r for r in rs if r["rmse"] <= best["rmse"] * 1.01]
            grip = [r["values"]["rear_grip"] for r in rs]; stiff = [r["values"]["rear_stiffness"] for r in rs]
            gn = [r["values"]["rear_grip"] for r in near]; sn = [r["values"]["rear_stiffness"] for r in near]
            g3 = [r["values"]["rear_grip"] for r in rs[:3]]; s3 = [r["values"]["rear_stiffness"] for r in rs[:3]]
            rows.append(dict(fit=fid, rear_grip=best["values"]["rear_grip"], rear_stiffness=best["values"]["rear_stiffness"], objective=best["rmse"], yaw_part=best["yaw"],
                             path_part=best["path"], bounds=",".join(best["bounds"]) or "-", status=best["status"], nfev=best["nfev"],
                             within_1pct=len(near), at_budget=sum(r["status"] == 0 for r in rs), third_over_best=rs[2]["rmse"] / best["rmse"] - 1,
                             grip_best3=f"{min(g3):.3f}-{max(g3):.3f}", stiff_best3=f"{min(s3):.1f}-{max(s3):.1f}",
                             grip_within1=f"{min(gn):.3f}-{max(gn):.3f}", stiff_within1=f"{min(sn):.1f}-{max(sn):.1f}",
                             grip_all8=f"{min(grip):.3f}-{max(grip):.3f}", stiff_all8=f"{min(stiff):.1f}-{max(stiff):.1f}",
                             starts_at_bound=sum(bool(r["bounds"]) for r in rs)))
    return pd.DataFrame(rows)

rear = {}
for arm in ("Y6", "Y6-0"):
    t = rear[arm] = rear_table(arm)
    print(f"\n{arm}: selected start per fit (bounds: rear grip 0.6 to 2.0, stiffnesses 3 to 150)")
    print(t.round(4).to_string(index=False))
    if len(t):
        s, g = t.rear_stiffness, t.rear_grip
        print(f"{arm} over {len(t)} fits: rear stiffness {s.min():.1f} to {s.max():.1f}, max/min {s.max() / s.min():.3f}, median {s.median():.1f},"
              f" every fit within 15% of the median: {bool(((s / s.median() - 1).abs() <= 0.15).all())} (largest {100 * (s / s.median() - 1).abs().max():.0f}%);"
              f" rear grip {g.min():.3f} to {g.max():.3f}, max - min {g.max() - g.min():.3f}; selected fits with a value at a bound: {int((t.bounds != '-').sum())}")
        for seed in SEEDS:
            d = t[t.fit.str.endswith(str(seed))]
            print(f"   seed {seed}: stiffness {d.rear_stiffness.min():.1f} to {d.rear_stiffness.max():.1f} (max/min {d.rear_stiffness.max() / d.rear_stiffness.min():.2f}), grip {d.rear_grip.min():.3f} to {d.rear_grip.max():.3f}")
        for k in ROT:
            d = t[t.fit.str.contains(f"/r{k}/")]
            print(f"   rotation {k}: stiffness {d.rear_stiffness.min():.1f} to {d.rear_stiffness.max():.1f} (max/min {d.rear_stiffness.max() / d.rear_stiffness.min():.2f}), grip {d.rear_grip.min():.3f} to {d.rear_grip.max():.3f}")
print("\nBeside them, Z3's selected fits on the same draws: V2 (rear grip 2.0, stiffness free to 150), V3 (stiffness 35, grip free), V1 objective")
rows = []
for seed in SEEDS:
    for k in ROT:
        v2 = min(z3[f"V2/r{k}/{seed}"], key=lambda r: r["cost"]); v3 = min(z3[f"V3/r{k}/{seed}"], key=lambda r: r["cost"]); v1 = min(z3[f"V1/r{k}/{seed}"], key=lambda r: r["cost"])
        rows.append(dict(draw=f"r{k}/{seed}", V2_rear_stiffness=v2["values"]["rear_stiffness"], V2_objective=v2["rmse"], V3_rear_grip=v3["values"]["rear_grip"], V3_objective=v3["rmse"], V1_objective=v1["rmse"]))
t = pd.DataFrame(rows); print(t.round(4).to_string(index=False))
print(f"V2 stiffness max/min {t.V2_rear_stiffness.max() / t.V2_rear_stiffness.min():.2f}; V3 grip max - min {t.V3_rear_grip.max() - t.V3_rear_grip.min():.3f}")
print("\nGate fits (lambda 0, rear pinned 2.0 / 35 = V1), seed 814: yaw part and path part of the objective on the fit draw")
for k in ROT:
    b = results[f"gate/r{k}/814"][0]
    y = results.get(f"Y6/r{k}/814", [None])[0]
    print(f"  rotation {k}: V1 yaw {b['yaw']:.4f} path {b['path']:.4f}" + (f" | Y6 yaw {y['yaw']:.4f} ({100 * (y['yaw'] / b['yaw'] - 1):+.2f}%) path {y['path']:.4f} ({100 * (y['path'] / b['path'] - 1):+.2f}%)" if y else ""))

print("\nAll starts of every Y6 and Y6-0 fit (objective, rear grip, rear stiffness, ratio, delay, nfev, status, bounds), best first")
for arm in ("Y6", "Y6-0"):
    for seed in SEEDS:
        for k in ROT:
            fid = f"{arm}/r{k}/{seed}"
            for r in results.get(fid, []):
                v = r["values"]
                print(f"  {fid} start {r['start']}: {r['rmse']:.4f} (yaw {r['yaw']:.4f} path {r['path']:.4f}) grip {v['rear_grip']:.3f} stiffness {v['rear_stiffness']:.1f} ratio {v['ratio']:.3f} delay {v['delay']:.4f} nfev {r['nfev']} status {r['status']} {r['bounds']}")

print("\n" + "=" * 20, "TABLE 7. Other fitted values, selected fits (Y6 | Y6-0 | V1 saved)")
for seed in SEEDS:
    for k in ROT:
        v1 = min(z3[f"V1/r{k}/{seed}"], key=lambda r: r["cost"])["values"]
        for arm in ("Y6", "Y6-0"):
            rs = results.get(f"{arm}/r{k}/{seed}")
            if rs:
                print(f"  {arm}/r{k}/{seed}:", {a: round(b, 3) for a, b in rs[0]["values"].items()})
        print(f"  V1/r{k}/{seed}:", {a: round(b, 3) for a, b in v1.items()})

done = [seed for seed in SEEDS if all((OUT / "eval" / f"Y6_r{k}_{seed}.pkl").exists() for k in ROT)]
tables = {(arm, seed): check_table(arm, seed) for seed in done for arm in ("Y6", "V1")}

print("\n" + "=" * 20, "TABLE 2. Rows on check dates (three rotations together), Y6 against V1 on the same seed and turns; bootstrap over dates, 2,000 resamples, 95%")
diffs = defaultdict(dict)
for seed in done:
    a, b = tables[("Y6", seed)], tables[("V1", seed)]
    assert list(a.window_id) == list(b.window_id)
    t = a.assign(sse_v1=b.sse.to_numpy())
    m = merit.merit(a[["window_id", "sse"]]).pct; mv = merit.merit(b[["window_id", "sse"]]).pct
    rows = []
    for row in ROWS + EXTRA_ROWS:
        d = subset(t, row)
        point, bs = boot(d, ["sse", "sse_v1"])
        if row in ROWS:
            assert abs(point["sse"] - m[row]) < 1e-9 and abs(point["sse_v1"] - mv[row]) < 1e-9
        diff = bs["sse"] - bs["sse_v1"]
        diffs[seed][row] = point["sse"] - point["sse_v1"]
        rows.append({"row": row, "turns": len(d), "dates": d.date.nunique(), "V1": round(point["sse_v1"], 2), "V1 95%": interval(bs["sse_v1"]), "Y6": round(point["sse"], 2),
                     "Y6 95%": interval(bs["sse"]), "Y6 - V1": round(point["sse"] - point["sse_v1"], 3), "diff 95%": interval2(diff), "boot se": round(float(diff.std()), 3),
                     "V1 pooled": round(100 * float(np.sqrt(d.sse_v1.sum() / d.yaw2.sum())), 1), "Y6 pooled": round(100 * float(np.sqrt(d.sse.sum() / d.yaw2.sum())), 1)})
    print(f"\nseed {seed}"); print(pd.DataFrame(rows).to_string(index=False))
if done:
    d = pd.DataFrame(diffs)
    d["mean of seeds"] = d.mean(axis=1)
    print("\nY6 - V1 by seed and the mean of the seeds run:"); print(d.round(3).to_string())
    for seed in done:
        worst = d[seed][ROWS]
        print(f"K2 on seed {seed}: worst of the seven rows {worst.idxmax()} {worst.max():+.3f}; rows above +0.2: {list(worst[worst > 0.2].index)}; fired: {bool((worst > 0.2).any())}")
    worst = d["mean of seeds"][ROWS]
    print(f"K2 reading on the mean of seeds: worst {worst.idxmax()} {worst.max():+.3f}; rows above +0.2: {list(worst[worst > 0.2].index)}")

print("\n" + "=" * 20, "TABLE 3. Gate: per-date RMSE, model minus formula, deg/s, over the dates of the three rotations; limit +0.25")
def margins(t, column="sse"):
    rows = []
    for row in merit.KINDS + ["direction change, flagged", "direction change, not flagged"]:
        d = subset(t, row)
        sums = d.groupby("date")[["samples", column, "sse_formula"]].sum()
        diff = np.sqrt(sums[column] / sums.samples) - np.sqrt(sums.sse_formula / sums.samples)
        rows.append({"type": row, "dates": len(diff), "margin": diff.mean(), "se": diff.std() / np.sqrt(len(diff)), "margin + 2 se": diff.mean() + 2 * diff.std() / np.sqrt(len(diff)),
                     "within +0.25": bool(diff.mean() <= 0.25), "model": np.sqrt(sums[column] / sums.samples).mean(), "formula": np.sqrt(sums.sse_formula / sums.samples).mean()})
    return pd.DataFrame(rows)
for seed in done:
    for arm in ("Y6", "V1"):
        print(f"\n{arm}, seed {seed}"); print(margins(tables[(arm, seed)]).round(3).to_string(index=False))

print("\n" + "=" * 20, "TABLE 4. Simulated |sideways speed| > forward speed: turns, at the fit and with ratio or front grip changed by 10%, by group")
group = W.set_index("window_id").group
rows = []
for seed in SEEDS:
    for k in ROT:
        for arm in ("Y6", "Y6-0"):
            path = OUT / "eval" / f"{arm}_r{k}_{seed}.pkl"
            if not path.exists():
                continue
            e = pd.read_pickle(path)
            for frame in ("check", "train"):
                if frame not in e:
                    continue
                t = e[frame]; g = t.window_id.map(group)
                for name in ("gripping", "sliding"):
                    d = t[g == name]
                    rows.append(dict(fit=f"{arm}/r{k}/{seed}", frame="fit" if frame == "train" else "check", group=name, turns=len(d), nonfinite=int(d.nonfinite.sum()),
                                     **{("at fit" if not v else v[1:]): int(d["extreme" + v].sum()) for v in VARIANTS}))
ext = pd.DataFrame(rows)
if len(ext):
    print(ext.to_string(index=False))
    ext["arm"] = ext.fit.str.split("/").str[0]; ext["seed"] = ext.fit.str.split("/").str[2]
    print("\nsums over the three rotations:"); print(ext.groupby(["arm", "seed", "frame", "group"])[["turns", "nonfinite", "at fit", "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]].sum().to_string())
    y = ext[ext.arm == "Y6"].groupby("fit")[["at fit", "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1"]].sum()
    yg = ext[(ext.arm == "Y6") & (ext.group == "gripping")].groupby("fit")["front_grip_1.1"].sum()
    print(f"Y6 fits with an extreme at the fit: {int((y['at fit'] > 0).sum())} of {len(y)}; with an extreme on a gripping turn at front grip +10%: {int((yg > 0).sum())} of {len(yg)}; with any extreme at +-10%: {int((y.drop(columns='at fit').sum(axis=1) > 0).sum())}")
print("V1 saved tables (Z3), check and fit frames, extremes at the fit or at +-10%:",
      {seed: int(sum(pd.read_pickle(y6.COMMITTEE / "r2" / "z3" / "eval" / f"V1_r{k}_{seed}.pkl")[f][["extreme" + v for v in VARIANTS]].to_numpy().sum() for k in ROT for f in ("check", "train"))) for seed in SEEDS})
print("\nCliff check: sliding and gripping rows of the figure with ratio or front grip changed by 10% (no refit); move = changed minus at the fit")
for seed in done:
    for arm in ("Y6", "V1"):
        t = tables[(arm, seed)]
        line = {}
        for v in VARIANTS:
            m = merit.merit(t[["window_id", "sse" + v]], "sse" + v).pct
            line[v[1:] or "at fit"] = (round(float(m["sliding"]), 1), round(float(m["gripping"]), 1), round(float(m["all"]), 1))
        base = line["at fit"][0]
        moves = {name: round(val[0] - base, 1) for name, val in line.items() if name != "at fit"}
        print(f"  {arm} seed {seed}: (sliding, gripping, all) {line}; sliding moves {moves}; cliff (any above 3): {any(abs(x) > 3 for x in moves.values())}")

print("\n" + "=" * 20, "TABLE 5. The frozen flag applied to the simulated yaw, against the measured flag (check dates)")
for seed in done:
    for arm in ("Y6", "V1"):
        t = tables[(arm, seed)]
        s, g = t[t.group == "sliding"], t[t.group == "gripping"]
        hit = s.sim_flag & (s.onset_error.abs() <= 0.5 + 1e-9)
        long = s.counter_s >= 0.3 - 1e-9
        err = s.onset_error[hit]
        q = [round(float(x), 2) for x in np.percentile(err, [25, 50, 75])] if len(err) else []
        print(f"  {arm} seed {seed}: measured sliding turns {len(s)}: hit {int(hit.sum())}, miss {int((~hit).sum())} (of them simulated run elsewhere in the window {int((s.sim_flag & ~hit).sum())});"
              f" runs of 0.3 s or more {int(long.sum())}: hit {int((hit & long).sum())}; gripping turns {len(g)}: false alarms {int(g.sim_flag.sum())};"
              f" onset error of hits, quartiles (s) {q}; largest simulated sideslip (deg), median / 99% / max: gripping {g.beta_max.median():.1f} / {g.beta_max.quantile(.99):.1f} / {g.beta_max.max():.1f},"
              f" sliding {s.beta_max.median():.1f} / {s.beta_max.quantile(.99):.1f} / {s.beta_max.max():.1f}; turns above 8 deg: gripping {int((g.beta_max > 8).sum())}, sliding {int((s.beta_max > 8).sum())}")

print("\n" + "=" * 20, "TABLE 6. Sideslip rate (yaw minus path rate) and the path part, check dates")
for seed in done:
    for arm in ("Y6", "V1"):
        t = tables[(arm, seed)]
        for name in ("gripping", "sliding"):
            d = t[t.group == name]
            print(f"  {arm} seed {seed} {name}: (a) share {1 - d.a_sse.sum() / d.a_meas2.sum():+.3f}, gain of measured on model {d.a_cross.sum() / d.a_model2.sum():.2f}, correlation {d.a_cross.sum() / np.sqrt(d.a_model2.sum() * d.a_meas2.sum()):.2f},"
                  f" model rms {np.sqrt(d.a_model2.sum() / d.a_n.sum()):.2f}, measured rms {np.sqrt(d.a_meas2.sum() / d.a_n.sum()):.2f} deg/s |"
                  f" (b) share {1 - d.b_sse.sum() / d.b_meas2.sum():+.3f}, gain {d.b_cross.sum() / d.b_model2.sum():.2f}, correlation {d.b_cross.sum() / np.sqrt(d.b_model2.sum() * d.b_meas2.sum()):.2f},"
                  f" model rms {np.sqrt(d.b_model2.sum() / d.path_n.sum()):.2f}, measured rms {np.sqrt(d.b_meas2.sum() / d.path_n.sum()):.2f} |"
                  f" path part: rms error {np.sqrt(d.path_sse.sum() / d.path_n.sum()):.3f} deg/s = {100 * np.sqrt(d.path_sse.sum() / d.path_yaw2.sum()):.2f}% of rms yaw; yaw on the same fixes {np.sqrt(d.yaw_sse_masked.sum() / d.path_n.sum()):.3f} deg/s = {100 * np.sqrt(d.yaw_sse_masked.sum() / d.path_yaw2.sum()):.2f}%")

print("\n" + "=" * 20, "VERDICTS (readings of header_frozen.md)")
t = rear.get("Y6", pd.DataFrame())
if len(t) == 9:
    s, g = t.rear_stiffness, t.rear_grip
    print(f"numerics, rear stiffness max/min at or below 1.15: {s.max() / s.min():.3f} -> {'met' if s.max() / s.min() <= 1.15 else 'missed'}; rear grip max - min at or below 0.1: {g.max() - g.min():.3f} -> {'met' if g.max() - g.min() <= 0.1 else 'missed'};"
          f" selected fits with a rear value at a bound: {int(t.bounds.str.contains('rear').sum())}")
    print(f"K1 (max/min above 1.5): {s.max() / s.min():.3f} -> {'FIRED' if s.max() / s.min() > 1.5 else 'not fired'}")
    print(f"experimenter: stiffness all in 20 to 45: {bool(s.between(20, 45).all())}; max/min in 1.15 to 1.4: {bool(1.15 <= s.max() / s.min() <= 1.4)}; grip all in 1.35 to 1.65: {bool(g.between(1.35, 1.65).all())}; grip range in 0.1 to 0.25: {bool(0.1 <= g.max() - g.min() <= 0.25)};"
          f" fits with 8 of 8 starts within 1%: {int((t.within_1pct == 8).sum())} of 9")
if 814 in done:
    a = tables[("Y6", 814)]; m = merit.merit(a[["window_id", "sse"]]).pct
    print("rows, seed 814:", {row: round(float(m[row]), 2) for row in ROWS})
    print(f"numerics, gripping in 11.9 to 12.1: {m['gripping']:.2f} -> {'met' if 11.85 <= m['gripping'] < 12.15 else 'missed'}; direction change in 23.7 to 24.3: {m['direction change']:.2f} -> {'met' if 23.7 <= m['direction change'] <= 24.3 else 'missed'}")
t0 = rear.get("Y6-0", pd.DataFrame())
if len(t0):
    print(f"Y6-0 ({len(t0)} fits): stiffness max/min {t0.rear_stiffness.max() / t0.rear_stiffness.min():.3f}; grip {t0.rear_grip.min():.3f} to {t0.rear_grip.max():.3f}")
