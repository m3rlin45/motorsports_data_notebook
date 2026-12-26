"""Z2 analysis: reads raw/*.pkl written by driver.py, prints every table of the report; CSVs go to tables/."""
import pickle
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import driver as d  # noqa: E402  (loads frames and draws; runs nothing)
import numpy as np  # noqa: E402
import pandas as pd  # noqa: E402

h, c = d.h, d.c
TAB = HERE / "tables"
TAB.mkdir(exist_ok=True)
pd.set_option("display.width", 260, "display.max_columns", 60, "display.max_rows", 600)
KINDS = h.KINDS + ["all"]
SHORT = {"Inferno 86 A": "A", "Inferno 86 B": "B", "Inferno 86 C": "C"}
EXT = ["extreme", "extreme_ratio_0.9", "extreme_ratio_1.1", "extreme_front_grip_0.9", "extreme_front_grip_1.1"]


def have(*key):
    return (d.RAW / (d.name_of(key) + ".pkl")).exists()


def get(*key):
    return pickle.loads((d.RAW / (d.name_of(key) + ".pkl")).read_bytes())


def group(prefix, tags):
    got = [get(*prefix, t) for t in tags if have(*prefix, t)]
    return sorted(got, key=lambda r: r["cost"]) if len(got) == len(tags) else None


def starts_table(fits, label):
    spec = dict(layout=fits[0]["layout"], lower=fits[0]["lower"], upper=fits[0]["upper"])
    t = pd.DataFrame([dict(rank=i, objective=f["rmse"], nfev=f["nfev"], status=f["status"], **f["values"]) for i, f in enumerate(fits)])
    print(f"\n{label}: starts (status 0 = stopped at budget)")
    print(t.round(4).to_string(index=False))
    info = dict(bounds=c.bounds_hit(fits[0]["theta"], spec))
    if len(fits) >= 3:
        info.update(reaching=c.reaching(fits), best_three={k: round(v, 4) for k, v in c.spread(fits)["best_three"].items()},
                    within_1pct={k: round(v, 4) for k, v in c.spread(fits)["within_1pct"].items()})
    print("  ", info)
    t.to_csv(TAB / (label.replace(" ", "_").replace(",", "").replace("(", "").replace(")", "") + ".csv"), index=False)
    return info


def draw_stats(table, sample):
    t = table[table.window_id.isin(set(sample.window_id))]
    pooled = float(np.sqrt(t.sse.sum() / t.samples.sum()))
    g = t.assign(date=t.date.astype(str)).groupby(["kind", "date"])[["sse", "samples"]].sum()
    objective = float(np.sqrt(g.sse / g.samples).groupby("kind").mean().mean())
    return pooled, objective


def ext_counts(t):
    out = {x.replace("extreme_", "").replace("extreme", "fit"): int(t[x].sum()) for x in EXT}
    sse = [x for x in t if x.startswith("sse") and x != "sse_formula"]
    out["nonfinite"] = int(t.nonfinite.sum()) + int((~np.isfinite(t[sse])).any(axis=1).sum())
    return out


def ext_by_drop(t):
    bins = pd.cut(t.speed_drop, [-1, 10, 15, 20, 1e9], labels=["0-10", "10-15", "15-20", "over 20"])
    return {str(i): [int(v) for v in r] for i, r in t.groupby(bins, observed=False)[EXT].sum().iterrows()}


def margin(t):
    return (h.per_date(t, "sse") - h.per_date(t, "sse_formula")).dropna()


def summarize(diff):
    g = diff.groupby("kind")
    out = pd.DataFrame(dict(mean=g.mean(), sd=g.std(), dates=g.size()))
    out["se"] = out.sd / np.sqrt(out.dates)
    return out.reindex(KINDS)


def pooled_line(parts):
    """parts: list of per-rotation series indexed (kind, date). Returns frame: pooled mean, se, and rotation means."""
    s = summarize(pd.concat(parts))
    for i, p in enumerate(parts):
        s[f"R{i + 1}"] = p.groupby("kind").mean().reindex(KINDS)
    return s[["mean", "se", "dates"] + [f"R{i + 1}" for i in range(len(parts))]]


def date_bias(t, col="steady_sum"):
    g = t.groupby(["kind", "period", "date"])[[col, "steady_n"]].sum()
    g = g[g.steady_n > 0]
    return (g[col] / g.steady_n).rename("bias")


def bias_table(t, col="steady_sum"):
    b = date_bias(t, col).reset_index()
    b["period"] = b.period.map(SHORT)
    b2 = pd.concat([b, b.assign(period="all")])
    g = b2.groupby(["kind", "period"]).bias
    return pd.DataFrame(dict(mean=g.mean(), se=g.std() / np.sqrt(g.size()), dates=g.size()))


def describe(tag, k, top, sample, rows, extra=None):
    """Common per-solution row: objective, parameters, bounds, pooled RMSE, extremes, check RMSE, margins, gentle bias."""
    if not (have("eval", tag, k, "fit") and have("eval", tag, k, "check")):
        return None
    ef, ec = get("eval", tag, k, "fit"), get("eval", tag, k, "check")
    pooled, objective = draw_stats(ef, sample)
    spec = dict(layout=top["layout"], lower=top["lower"], upper=top["upper"])
    x = top["xs"]
    names = sorted(x)
    row = dict(tag=tag, rotation=k, objective=top["rmse"], objective_recomputed=objective, pooled_draw=pooled, ratio=x[names[0]][0], delay=x[names[0]][1],
               rear_grip=x[names[0]][2], rear_stiff=x[names[0]][3], **{f"fg{SHORT[n]}": x[n][4] for n in names}, **{f"fs{SHORT[n]}": x[n][5] for n in names},
               bounds=",".join(c.bounds_hit(top["theta"], spec)), nfev=top["nfev"], status=top["status"])
    row.update({"fitx_" + a: b for a, b in ext_counts(ef).items()})
    row.update({"chkx_" + a: b for a, b in ext_counts(ec).items()})
    day = h.daily(ec)
    mg = summarize(margin(ec))
    for kind in KINDS:
        row["rmse_" + kind.replace(" ", "_")] = day.loc[kind, "sse"]
        row["margin_" + kind.replace(" ", "_")] = mg.loc[kind, "mean"]
        row["margin_se_" + kind.replace(" ", "_")] = mg.loc[kind, "se"]
    gb = bias_table(ec)
    row["gentle_bias"], row["gentle_bias_se"] = gb.loc[("gentle", "all"), "mean"], gb.loc[("gentle", "all"), "se"]
    if extra:
        row.update(extra)
    rows.append(row)
    return ef, ec


print("CONTROLS")
std = group(("std",), range(8))
print("round-1 standard fit R1:", [round(f["rmse"], 4) for f in std], np.round(std[0]["theta"][:4], 3))

tables = {}   # (tag, k) -> check table
rows_i, rows_iii, rows_p, rows_pf, rows_rep = [], [], [], [], []
ref = {}
for k in (1, 2, 3):
    R = d.ROT[k]
    S = R["draws"][814]
    print("\n" + "=" * 120 + f"\nROTATION {k}: fit frame {len(R['fit'])} / {R['fit'].date.nunique()} dates, check {len(R['check'])} / {R['check'].date.nunique()} dates, draw {len(S)}")
    fits = group(("ref", k), range(8))
    if fits:
        ref[k] = fits[0]
        info = starts_table(fits, f"R{k} reference (all free)")
        got = describe("ref", k, fits[0], S, rows_i, dict(arm="ref", reaching=str(info.get("reaching"))))
        if got:
            tables["ref", k] = got[1]
            print("   extremes by speed drop [fit, r0.9, r1.1, fg0.9, fg1.1]: fit frame", ext_by_drop(got[0]), "check", ext_by_drop(got[1]))
            bias_table(got[1]).to_csv(TAB / f"steady_bias_ref_r{k}.csv")
    for g in d.GRIPS:
        fits = group(("g", k, g), range(8) if g == 2.0 else ("s1", "s2"))
        if not fits:
            continue
        info = starts_table(fits, f"R{k} (i) rear grip {g:g}, rear stiffness 35")
        got = describe(f"g{g:g}", k, fits[0], S, rows_i, dict(arm=f"g{g:g}", reaching=str(info.get("reaching")), start_gap=fits[-1]["rmse"] / fits[0]["rmse"] - 1))
        if got:
            tables[f"g{g:g}", k] = got[1]
            print("   extremes by speed drop [fit, r0.9, r1.1, fg0.9, fg1.1]: fit frame", ext_by_drop(got[0]), "check", ext_by_drop(got[1]))
            if g == 2.0:
                bt = pd.concat({"model": bias_table(got[1]), "formula": bias_table(got[1], "steady_sum_formula")}, axis=1)
                bt.to_csv(TAB / f"steady_bias_g2_r{k}.csv")
                print(f"R{k} steady bias on check dates at rear grip 2.0 (mean over dates, se, dates)")
                print(bt.round(3).to_string())
                print(f"R{k} check RMSE at rear grip 2.0")
                print(h.daily(got[1]).round(3).to_string())
                print(summarize(margin(got[1])).round(4).to_string())
                pd.concat([h.per_date(got[1]).rename("model"), h.per_date(got[1], "sse_formula").rename("formula")], axis=1).to_csv(TAB / f"check_per_date_g2_r{k}.csv")
    for seed in d.SEEDS:
        fits = group(("iii", k, seed), range(8))
        if not fits:
            continue
        info = starts_table(fits, f"R{k} (iii) seed {seed}, rear grip 2.0, stiffness bounds 150")
        got = describe(f"iii{seed}", k, fits[0], R["draws"][seed], rows_iii, dict(seed=seed, reaching=str(info.get("reaching")), best_three=str(info.get("best_three")),
                       rear_stiff_range_within_1pct=str([round(min(f["values"]["rear_stiffness"] for f in fits if f["rmse"] <= 1.01 * fits[0]["rmse"]), 2),
                                                         round(max(f["values"]["rear_stiffness"] for f in fits if f["rmse"] <= 1.01 * fits[0]["rmse"]), 2)])))
        if got:
            tables[f"iii{seed}", k] = got[1]
    for x in d.CS:
        for kind, rows in (("p", rows_p), ("pf", rows_pf), ("rep", rows_rep)):
            fits = group((kind, k, x), ("s1", "s2"))
            if not fits:
                continue
            both = {s: get(kind, k, x, s) for s in ("s1", "s2")}
            got = describe(f"{kind}{x:g}", k, fits[0], S, rows, dict(c=x, obj_s1=both["s1"]["rmse"], obj_s2=both["s2"]["rmse"], nfev_s1=both["s1"]["nfev"], nfev_s2=both["s2"]["nfev"],
                           status_s1=both["s1"]["status"], status_s2=both["s2"]["status"]))
            if got:
                tables[f"{kind}{x:g}", k] = got[1]

P = lambda rows: pd.DataFrame(rows)  # noqa: E731
base = ["rotation", "objective", "pooled_draw", "ratio", "delay", "rear_grip", "rear_stiff", "fgA", "fsA", "fgB", "fsB", "fgC", "fsC", "bounds", "nfev", "status"]
xcols = [f"{f}x_{n}" for f in ("fit", "chk") for n in ("fit", "ratio_0.9", "ratio_1.1", "front_grip_0.9", "front_grip_1.1", "nonfinite")]
mcols = [f"{a}_{kind.replace(' ', '_')}" for kind in KINDS for a in ("rmse", "margin", "margin_se")]


def show(title, frame, lead):
    if frame.empty:
        print("\n" + title + ": nothing run")
        return
    print("\n" + "=" * 120 + "\n" + title)
    print(frame[lead + base].round(4).to_string(index=False))
    print(frame[lead + ["rotation"] + xcols].to_string(index=False))
    print(frame[lead + ["rotation"] + mcols + ["gentle_bias", "gentle_bias_se"]].round(3).to_string(index=False))
    assert (frame.objective - frame.objective_recomputed).abs().max() < 1e-6, (frame.objective - frame.objective_recomputed).abs().max()


def diff_table(a, b, label):
    parts = [(h.per_date(tables[a, k]) - h.per_date(tables[b, k])).dropna() for k in (1, 2, 3) if (a, k) in tables and (b, k) in tables]
    if len(parts) < 3:
        print(label, ": incomplete")
        return None
    t = pooled_line(parts)
    print(f"{label}: per-date paired difference of check RMSE, pooled mean, se, dates, rotation means")
    print(t.round(4).to_string())
    return t


fi = P(rows_i)
show("(i) REFERENCE AND REAR-GRIP SWEEP (rear stiffness 35)", fi, ["arm", "reaching"] if not fi.empty else [])
fi.to_csv(TAB / "part_i.csv", index=False)
print("\n(i) margins pooled over 27 check dates by arm")
for arm in ["ref"] + [f"g{g:g}" for g in d.GRIPS]:
    parts = [margin(tables[arm, k]) for k in (1, 2, 3) if (arm, k) in tables]
    if len(parts) == 3:
        t = pooled_line(parts)
        t["mean_plus_2se"] = t["mean"] + 2 * t.se
        print(arm)
        print(t.round(4).to_string())
        t.to_csv(TAB / f"margins_{arm}.csv")
print("\n(i) differences between arms")
D = {}
for a, b in (("g2.5", "g1.8"), ("g2.2", "g1.8"), ("g2", "g1.8"), ("g2.2", "g2"), ("g2", "ref"), ("g1.6", "g2"), ("g2.5", "g2")):
    D[a, b] = diff_table(a, b, f"{a} minus {b}")
if not fi.empty:
    o = fi.pivot(index="rotation", columns="arm", values="objective")
    print("\n(i) objective by arm and rotation, and relative to the reference (%)")
    print(o.round(4).to_string())
    print((100 * (o.div(o["ref"], axis=0) - 1)).round(3).to_string())
    print("(i) pooled RMSE on the draw by arm")
    print(fi.pivot(index="rotation", columns="arm", values="pooled_draw").round(4).to_string())

f3 = P(rows_iii)
show("(iii) REAR GRIP 2.0, REAR STIFFNESS FITTED, STIFFNESS BOUNDS 150", f3, ["seed", "reaching", "rear_stiff_range_within_1pct"] if not f3.empty else [])
if not f3.empty:
    f3["min_front"] = f3[["fsA", "fsB", "fsC"]].min(axis=1)
    f3["rear_over_min_front"] = f3.rear_stiff / f3.min_front
    print(f3[["rotation", "seed", "objective", "rear_stiff", "fsA", "fsB", "fsC", "rear_over_min_front", "ratio", "best_three"]].round(3).to_string(index=False))
    f3.to_csv(TAB / "part_iii.csv", index=False)
    for seed in d.SEEDS:
        parts = [margin(tables[f"iii{seed}", k]) for k in (1, 2, 3) if (f"iii{seed}", k) in tables]
        if len(parts) == 3:
            print(f"(iii) seed {seed}: margins pooled over 27 check dates")
            print(pooled_line(parts).round(4).to_string())
    diff_table("iii814", "g2", "(iii) seed 814 minus (i) rear grip 2.0 / stiffness 35")

fp, fpf, frep = P(rows_p), P(rows_pf), P(rows_rep)
lead = ["c", "obj_s1", "obj_s2", "nfev_s1", "nfev_s2", "status_s1", "status_s2"]
show("(ii) REAR-STIFFNESS PROFILE, REAR GRIP 2.0", fp, lead if not fp.empty else [])
show("(ii) REAR GRIP FITTED", fpf, lead if not fpf.empty else [])
show("(ii) 2.5 ms REPEATS", frep, lead if not frep.empty else [])
for name, frame in (("part_ii_profile", fp), ("part_ii_grip_fitted", fpf), ("part_ii_2p5ms", frep)):
    frame.to_csv(TAB / f"{name}.csv", index=False)
verdict = {}
if not fp.empty:
    print("\n(ii) objective relative to the lowest and to 35 (%), pooled RMSE on the draw relative to its lowest (%)")
    for k, g in fp.groupby("rotation"):
        g = g.set_index("c")
        out = pd.DataFrame({"objective": g.objective, "vs_lowest_pct": 100 * (g.objective / g.objective.min() - 1), "vs_35_pct": 100 * (g.objective / g.objective.get(35.0, np.nan) - 1),
                            "pooled_draw": g.pooled_draw, "pooled_vs_lowest_pct": 100 * (g.pooled_draw / g.pooled_draw.min() - 1)})
        if not fpf.empty:
            q = fpf[fpf.rotation == k].set_index("c")
            out["free_grip_objective"], out["free_grip_rear_grip"], out["free_grip_pooled"] = q.objective, q.rear_grip, q.pooled_draw
        if not frep.empty:
            q = frep[frep.rotation == k].set_index("c")
            out["objective_2p5ms"] = q.objective
        print(f"rotation {k}: lowest at {g.objective.idxmin():g} ({len(g)} of 8 points)")
        print(out.round(4).to_string())
        mid = [x for x in (30.0, 35.0, 45.0, 60.0) if x in g.index]
        verdict[k] = dict(points=len(g), lowest=float(g.objective.idxmin()), range_30_60_pct=float(100 * (g.objective[mid].max() / g.objective[mid].min() - 1)),
                          range_25_60_pct=float(100 * (g.objective[[x for x in [25.0] + mid if x in g.index]].max() / g.objective[[x for x in [25.0] + mid if x in g.index]].min() - 1)),
                          worst_30_60_vs_lowest_pct=float(100 * (g.objective[mid].max() / g.objective.min() - 1)),
                          at130_vs_35_pct=float(100 * (g.objective.get(130.0, np.nan) / g.objective.get(35.0, np.nan) - 1)),
                          at20_vs_lowest_pct=float(100 * (g.objective.get(20.0, np.nan) / g.objective.min() - 1)),
                          at130_vs_lowest_pct=float(100 * (g.objective.get(130.0, np.nan) / g.objective.min() - 1)))
    print("\n(ii) check margins by type, pooled over 27 dates, by rear stiffness (rear grip 2.0)")
    for x in d.CS:
        parts = [margin(tables[f"p{x:g}", k]) for k in (1, 2, 3) if (f"p{x:g}", k) in tables]
        if len(parts) == 3:
            print(f"rear stiffness {x:g}")
            print(pooled_line(parts).round(4).to_string())
    for x in d.CS:
        if x != 35.0:
            diff_table(f"p{x:g}", "p35", f"(ii) {x:g} minus 35")
    for x in d.CFREE:
        diff_table(f"pf{x:g}", f"p{x:g}", f"(ii) rear grip fitted minus rear grip 2.0 at {x:g}")
print("\nVERDICT INPUTS (ii)")
for k, v in verdict.items():
    print(k, {a: round(b, 4) for a, b in v.items()})
print("\nnot run:", (HERE / "not_run.json").read_text() if (HERE / "not_run.json").exists() else "driver still running or no file")
