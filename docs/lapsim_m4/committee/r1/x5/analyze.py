"""X5 analysis: reads raw/*.pkl written by driver.py and prints every table of the report to stdout; CSVs go to tables/."""
import pickle
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import driver as d  # noqa: E402  (loads the same frames, draws and expand functions; does not run anything)
import numpy as np  # noqa: E402
import pandas as pd  # noqa: E402

h = d.h
TAB = HERE / "tables"
TAB.mkdir(exist_ok=True)
pd.set_option("display.width", 250, "display.max_columns", 40, "display.max_rows", 500)
KINDS = h.KINDS
PC = ["ratio", "delay", "rear_grip", "rear_stiff", "fgA", "fsA", "fgB", "fsB", "fgC", "fsC"]
P2 = ["ratio", "delay_A", "delay_BC", "rear_grip", "rear_stiff", "fgA", "fsA", "fgB", "fsB", "fgC", "fsC"]
PP = ["ratio", "delay", "rear_grip", "fgA", "fsA", "fgB", "fsB", "fgC", "fsC"]
LOWC, UPC = h.LOWER + [0.6, 3.0] * 3, h.UPPER + [2.0, 45.0] * 3
SHORT = {"Inferno 86 A": "A", "Inferno 86 B": "B", "Inferno 86 C": "C"}


def get(*key):
    return pickle.loads((d.RAW / (d.name_of(key) + ".pkl")).read_bytes())


def rmse(t, by, col="sse"):
    g = t.groupby(by)[["samples", col]].sum()
    return np.sqrt(g[col] / g.samples)


def starts_table(fits, names, lower, upper, label):
    fits = sorted(fits, key=lambda r: r["cost"])
    rows = [dict(rank=i, loss=f["rmse"], nfev=f["nfev"], status=f["status"], **dict(zip(names, f["theta"]))) for i, f in enumerate(fits)]
    t = pd.DataFrame(rows)
    print(f"\n{label}: all eight starts (status 0 = stopped at budget)")
    print(t.round(4).to_string(index=False))
    three = np.array([f["theta"] for f in fits[:3]])
    print("best three agree within 1%:", h.agreement(fits), "| third/best - 1 = %.5f%%" % (100 * (fits[2]["rmse"] / fits[0]["rmse"] - 1)),
          "| eight-start range of loss %.4f" % (t.loss.max() - t.loss.min()))
    print("spread (max - min) over best three:", dict(zip(names, np.round(three.max(0) - three.min(0), 4))))
    print("within 0.5% of a bound:", [names[i] for i in h.at_bounds(fits[0]["theta"], lower, upper)])
    return fits, t


def extremes_block(t, label):
    cols = [c for c in t if c.startswith("extreme")]
    counts = t[cols].sum().astype(int).to_dict()
    bins = pd.cut(t.speed_drop, [-1, 10, 15, 20, 1e9], labels=["0-10", "10-15", "15-20", "over 20"])
    by = t.groupby(bins, observed=False)[["extreme", "extreme_front_grip_1.1"]].sum().astype(int)
    by["turns"] = t.groupby(bins, observed=False).size()
    sse = [c for c in t if c.startswith("sse") and c != "sse_formula"]
    bad = int(t.nonfinite.sum()) + int((~np.isfinite(t[sse])).any(axis=1).sum())
    print(f"{label}: turns {len(t)} extremes {counts} nonfinite {bad}")
    print("   by speed drop (nominal / front grip +10% / turns):", {str(i): (int(r.extreme), int(r["extreme_front_grip_1.1"]), int(r.turns)) for i, r in by.iterrows()})
    return counts, bad


def date_bias(t, col="steady_sum"):
    g = t.groupby(["kind", "period", "date"])[[col, "steady_n"]].sum()
    g = g[g.steady_n > 0]
    return (g[col] / g.steady_n).rename("bias")


def bias_table(t, col="steady_sum"):
    b = date_bias(t, col).reset_index()
    b["period"] = b.period.map(SHORT)
    both = pd.concat([b, b.assign(period="all")])
    g = both.groupby(["kind", "period"]).bias
    out = pd.DataFrame(dict(mean=g.mean(), se=g.std() / np.sqrt(g.size()), dates=g.size()))
    return out


def date_diff(a, b, col_a="sse", col_b="sse"):
    return (h.per_date(a, col_a) - h.per_date(b, col_b)).dropna()


def summarize(diff):
    g = diff.groupby("kind")
    out = pd.DataFrame(dict(mean=g.mean(), sd=g.std(), dates=g.size(), below=g.apply(lambda x: float((x < 0).mean()))))
    out["se"] = out.sd / np.sqrt(out.dates)
    out["mean_over_se"] = out["mean"] / out.se
    return out.reindex(KINDS + ["all"])


all_fits = []
verdict = {}
pooled = dict(model_formula_ctrl=[], model_formula_two=[], two_ctrl=[], gentle_bias=[], prof=[])
profile_rows = []
scan_rows = []

for k in (1, 2, 3):
    R = d.ROT[k]
    names = R["names"]
    draw_ids = set(R["draw"].window_id)
    print("\n" + "=" * 110 + f"\nROTATION {k}: fit frame {len(R['fit'])} turns / {R['fit'].date.nunique()} dates, check {len(R['check'])} turns / {R['check'].date.nunique()} dates, draw {len(R['draw'])}")
    ctrl, tc = starts_table([get("control", k, i) for i in range(8)], PC, LOWC, UPC, f"R{k} control")
    two, tt = starts_table([get("two", k, i) for i in range(8)], P2, d.LOW2, d.UP2, f"R{k} two-delay")
    tc.assign(arm="control", rotation=k).to_csv(TAB / f"starts_control_r{k}.csv", index=False)
    tt.assign(arm="two", rotation=k).to_csv(TAB / f"starts_two_r{k}.csv", index=False)
    cb, tb = ctrl[0], two[0]
    bc = [PC[i] for i in h.at_bounds(cb["theta"], LOWC, UPC)]
    bt = [P2[i] for i in h.at_bounds(tb["theta"], d.LOW2, d.UP2)]

    # ---- scan
    scan = get("scan", k)
    scan["period"] = scan.period.map(SHORT)
    scan["in_draw"] = scan.window_id.isin(draw_ids)
    print(f"\nR{k} delay scan at the control fit (control delay {cb['theta'][1]:.4f} s); nonfinite {int(scan.nonfinite.sum())}, extreme turn-delays {int(scan.extreme.sum())}")
    best = {}
    for label, part in (("draw", scan[scan.in_draw]), ("fit frame", scan)):
        both = pd.concat([part, part.assign(kind="all")])
        table = rmse(both, ["period", "kind", "delay"]).unstack("delay")
        table.to_csv(TAB / f"scan_r{k}_{label.replace(' ', '_')}.csv")
        print(f"  {label}: pooled RMSE (deg/s) by setup and type against delay (s)")
        print(table.round(3).to_string())
        for (period, kind), row in table.iterrows():
            y = row.to_numpy() ** 2
            i = int(np.argmin(y))
            delays = row.index.to_numpy()
            edge = i in (0, len(y) - 1)
            para = np.nan if edge else delays[i] + 0.02 * 0.5 * (y[i - 1] - y[i + 1]) / (y[i - 1] - 2 * y[i] + y[i + 1])
            at_ctrl = float(np.interp(cb["theta"][1], delays, row.to_numpy()))
            best[(label, period, kind)] = (float(delays[i]), para, edge, float(row.iloc[i]), at_ctrl)
            scan_rows.append(dict(rotation=k, turns=label, period=period, kind=kind, best_delay=float(delays[i]), parabola=para, at_edge=edge,
                                  rmse_at_best=float(row.iloc[i]), rmse_at_control_delay_interp=at_ctrl))
        print(f"  {label}: best delay by setup (grid, parabola, edge):", {p: best[(label, p, 'all')][:3] for p in "ABC"})
    gap = best[("draw", "A", "all")][0] - best[("draw", "C", "all")][0]
    gap_frame = best[("fit frame", "A", "all")][0] - best[("fit frame", "C", "all")][0]

    # ---- training RMSE by setup: control against two-delay
    ef = {arm: get("eval", arm, k, "fit") for arm in ("control", "two")}
    ec = {arm: get("eval", arm, k, "check") for arm in ("control", "two")}
    train = {}
    for label in ("draw", "fit frame"):
        rows = {}
        for arm in ("control", "two"):
            t = ef[arm] if label == "fit frame" else ef[arm][ef[arm].window_id.isin(draw_ids)]
            t = t.assign(period=t.period.map(SHORT))
            both = pd.concat([t, t.assign(kind="all")])
            both = pd.concat([both, both.assign(period="all")])
            rows[arm] = rmse(both, ["period", "kind"])
        tab = pd.DataFrame(rows)
        tab["fall_pct"] = 100 * (1 - tab.two / tab.control)
        train[label] = tab
        tab.to_csv(TAB / f"train_rmse_r{k}_{label.replace(' ', '_')}.csv")
        print(f"\nR{k} training RMSE (deg/s) on the {label}, control against two-delay, fall in %")
        print(tab.unstack("kind").round(3).to_string())
    assert abs(train["draw"].loc[("all", "all"), "control"] - cb["rmse"]) < 1e-6 and abs(train["draw"].loc[("all", "all"), "two"] - tb["rmse"]) < 1e-6
    fall_a = train["draw"].loc[("A", "all"), "fall_pct"]
    fall_a_frame = train["fit frame"].loc[("A", "all"), "fall_pct"]

    # ---- extremes
    print(f"\nR{k} extremes (|sideways speed| > forward speed) and nonfinite")
    ext = {}
    for arm in ("control", "two"):
        ext[arm, "draw"] = extremes_block(ef[arm][ef[arm].window_id.isin(draw_ids)], f"  {arm} draw")
        ext[arm, "fit"] = extremes_block(ef[arm], f"  {arm} fit frame")
        ext[arm, "check"] = extremes_block(ec[arm], f"  {arm} check")

    # ---- steady bias on check dates
    print(f"\nR{k} steady bias on check dates (deg/s, predicted minus measured, mean over dates, se, dates)")
    bt_tab = pd.concat({"control": bias_table(ec["control"]), "two": bias_table(ec["two"]), "formula": bias_table(ec["control"], "steady_sum_formula")}, axis=1)
    bt_tab.to_csv(TAB / f"steady_bias_r{k}.csv")
    print(bt_tab.round(3).to_string())
    gb = (date_bias(ec["two"]) - date_bias(ec["control"])).dropna().loc["gentle"].reset_index()
    gb["rotation"] = k
    pooled["gentle_bias"].append(gb)
    gm, gse = gb.bias.mean(), gb.bias.std() / np.sqrt(len(gb))
    print(f"  gentle steady bias, two-delay minus control, per date: mean {gm:+.4f} se {gse:.4f} dates {len(gb)} |mean|/se {abs(gm) / gse:.2f}")
    print("   by setup:", {SHORT[p]: (round(g.bias.mean(), 4), round(g.bias.std() / np.sqrt(len(g)), 4), len(g)) for p, g in gb.groupby("period")})

    # ---- check RMSE
    print(f"\nR{k} check-date yaw RMSE (deg/s), dates averaged equally")
    day = h.daily(ec["control"]).rename(columns={"sse": "control", "sse_formula": "formula"})
    day.insert(1, "two", h.daily(ec["two"])["sse"])
    print(day.round(3).to_string())
    for name, a, b, ca, cb_ in (("model_formula_ctrl", ec["control"], ec["control"], "sse", "sse_formula"), ("model_formula_two", ec["two"], ec["two"], "sse", "sse_formula"),
                                ("two_ctrl", ec["two"], ec["control"], "sse", "sse")):
        diff = date_diff(a, b, ca, cb_)
        pooled[name].append(diff)
        print(f"  per-date paired difference {name}:")
        print(summarize(diff).round(4).to_string())
    pd.concat([h.per_date(ec["control"]).rename("control"), h.per_date(ec["two"]).rename("two"), h.per_date(ec["control"], "sse_formula").rename("formula")], axis=1).to_csv(TAB / f"check_per_date_r{k}.csv")

    verdict[k] = dict(gap_AC_draw=gap, gap_AC_frame=gap_frame, best_draw={p: best[("draw", p, "all")][:3] for p in "ABC"},
                      fitted_delays=(tb["theta"][1], tb["theta"][2]), fitted_gap=tb["theta"][1] - tb["theta"][2], control_delay=cb["theta"][1],
                      fall_A_draw=fall_a, fall_A_frame=fall_a_frame, fall_all_draw=train["draw"].loc[("all", "all"), "fall_pct"],
                      bounds_control=bc, bounds_two=bt, gentle_bias_diff=(gm, gse, len(gb)), loss_control=cb["rmse"], loss_two=tb["rmse"])

    # ---- (ii) profile
    print(f"\nR{k} rear-stiffness profile (5 ms), two starts per point; front stiffness bound 150")
    mins_draw = np.array([t.speed.min() for t in R["draw"].turn])
    mins_fit = np.array([t.speed.min() for t in R["fit"].turn])
    mins_check = np.array([t.speed.min() for t in R["check"].turn])
    ctrl_check = ec["control"]
    for c in d.CS:
        pair = {s: get("prof", k, c, s) for s in ("s1", "s2")}
        top = min(pair.values(), key=lambda r: r["cost"])
        xs = d.expand_prof(k, c)(top["theta"])[0]
        e_fit, e_check = get("eval", f"prof{c:g}", k, "fit"), get("eval", f"prof{c:g}", k, "check")
        e_draw = e_fit[e_fit.window_id.isin(draw_ids)]
        assert abs(np.sqrt(e_draw.sse.sum() / e_draw.samples.sum()) - top["rmse"]) < 1e-6
        fine = h.evaluate(R["draw"], xs, h.SHIPPED, perturb=False, step=0.0025)
        sse_cols = [x for x in e_fit if x.startswith("sse") and x != "sse_formula"]
        row = dict(rotation=k, rear_stiff=c, loss=top["rmse"], loss_s1=pair["s1"]["rmse"], loss_s2=pair["s2"]["rmse"], nfev_s1=pair["s1"]["nfev"], nfev_s2=pair["s2"]["nfev"],
                   status_s1=pair["s1"]["status"], status_s2=pair["s2"]["status"], **dict(zip(PP, top["theta"])),
                   at_bound=",".join(PP[i] for i in h.at_bounds(top["theta"], d.LOWP, d.UPP)),
                   loss_2p5ms_norefit=float(np.sqrt(fine.sse.sum() / fine.samples.sum())),
                   ext_draw=int(e_draw.extreme.sum()), ext_fit=int(e_fit.extreme.sum()), ext_fit_fg11=int(e_fit["extreme_front_grip_1.1"].sum()),
                   ext_fit_fg09=int(e_fit["extreme_front_grip_0.9"].sum()), ext_fit_r09=int(e_fit["extreme_ratio_0.9"].sum()), ext_fit_r11=int(e_fit["extreme_ratio_1.1"].sum()),
                   ext_check=int(e_check.extreme.sum()), ext_check_fg11=int(e_check["extreme_front_grip_1.1"].sum()),
                   ext_check_fg09=int(e_check["extreme_front_grip_0.9"].sum()), ext_check_r09=int(e_check["extreme_ratio_0.9"].sum()), ext_check_r11=int(e_check["extreme_ratio_1.1"].sum()),
                   nonfinite=int(e_fit.nonfinite.sum() + e_check.nonfinite.sum() + fine.nonfinite.sum() + (~np.isfinite(e_fit[sse_cols])).any(axis=1).sum() + (~np.isfinite(e_check[sse_cols])).any(axis=1).sum()),
                   slow_draw=int((mins_draw < c / 40.8).sum()), slow_fit=int((mins_fit < c / 40.8).sum()), slow_check=int((mins_check < c / 40.8).sum()),
                   slow_front=int((np.r_[mins_fit, mins_check] < max(top["theta"][4::2]) / 40.8).sum()))
        day = h.daily(e_check)
        for kind in KINDS + ["all"]:
            row["check_" + kind.replace(" ", "_")] = day.loc[kind, "sse"]
        diff = date_diff(e_check, ctrl_check)
        s = summarize(diff)
        for kind in KINDS + ["all"]:
            row["dctrl_" + kind.replace(" ", "_")] = s.loc[kind, "mean"]
            row["dctrl_se_" + kind.replace(" ", "_")] = s.loc[kind, "se"]
        gbias = bias_table(e_check)
        row["gentle_bias_check"] = gbias.loc[("gentle", "all"), "mean"]
        row["gentle_bias_se"] = gbias.loc[("gentle", "all"), "se"]
        pooled["prof"].append(diff.rename("diff").reset_index().assign(rear_stiff=c, rotation=k))
        for s_ in ("s1", "s2"):
            rp = d.RAW / (d.name_of(("rep", k, c, s_)) + ".pkl")
            if rp.exists():
                r = pickle.loads(rp.read_bytes())
                row["rep_" + s_] = r["rmse"]
                row["rep_nfev_" + s_] = r["nfev"]
                row["rep_status_" + s_] = r["status"]
                row["rep_theta_" + s_] = np.round(r["theta"], 3).tolist()
        if "rep_s1" in row:
            row["rep_loss"] = min(row["rep_s1"], row["rep_s2"])
        profile_rows.append(row)

prof = pd.DataFrame(profile_rows)
prof.to_csv(TAB / "profile.csv", index=False)
pd.DataFrame(scan_rows).to_csv(TAB / "scan_best.csv", index=False)
print("\n" + "=" * 110 + "\nPROFILE (ii), all rotations")
base_cols = ["rotation", "rear_stiff", "loss", "loss_s1", "loss_s2", "nfev_s1", "nfev_s2", "status_s1", "status_s2"] + PP + ["at_bound"]
print(prof[base_cols].round(4).to_string(index=False))
print(prof[["rotation", "rear_stiff", "loss", "loss_2p5ms_norefit"] + [c for c in prof if c.startswith("rep_") and "theta" not in c]].round(4).to_string(index=False))
if "rep_theta_s1" in prof:
    print(prof.dropna(subset=["rep_loss"])[["rotation", "rear_stiff", "rep_theta_s1", "rep_theta_s2"]].to_string(index=False))
print(prof[["rotation", "rear_stiff"] + [c for c in prof if c.startswith("ext_")] + ["nonfinite", "slow_draw", "slow_fit", "slow_check", "slow_front"]].to_string(index=False))
print(prof[["rotation", "rear_stiff"] + [c for c in prof if c.startswith("check_")] + ["gentle_bias_check", "gentle_bias_se"]].round(3).to_string(index=False))
print(prof[["rotation", "rear_stiff"] + [c for c in prof if c.startswith("dctrl_")]].round(3).to_string(index=False))

print("\nProfile relative to each rotation's point at 45 and to its minimum (%), 5 ms refit / 2.5 ms no refit / 2.5 ms refit")
for k, g in prof.groupby("rotation"):
    g = g.set_index("rear_stiff")
    out = pd.DataFrame({"vs45_pct": 100 * (g.loss / g.loss[45.0] - 1), "vs_min_pct": 100 * (g.loss / g.loss.min() - 1),
                        "fine_vs_min_pct": 100 * (g.loss_2p5ms_norefit / g.loss_2p5ms_norefit.min() - 1),
                        "fine_minus_5ms": g.loss_2p5ms_norefit - g.loss})
    if "rep_loss" in g:
        out["rep_minus_5ms"] = g.rep_loss - g.loss
    print(f"rotation {k}: control loss {verdict[k]['loss_control']:.4f}; argmin {g.loss.idxmin():g}; 2.5 ms no-refit argmin {g.loss_2p5ms_norefit.idxmin():g}")
    print(out.round(3).to_string())
    verdict[k].update(argmin=float(g.loss.idxmin()), rise250_pct=float(100 * (g.loss[250.0] / g.loss.min() - 1)), l200_vs_45_pct=float(100 * (g.loss[200.0] / g.loss[45.0] - 1)),
                      falling_200_250=bool(g.loss[250.0] < g.loss[200.0]), argmin_fine=float(g.loss_2p5ms_norefit.idxmin()),
                      rise250_fine_pct=float(100 * (g.loss_2p5ms_norefit[250.0] / g.loss_2p5ms_norefit.min() - 1)))

print("\n" + "=" * 110 + "\nPOOLED OVER THE THREE ROTATIONS (each of the 27 dates is a check date once)")
for name in ("model_formula_ctrl", "model_formula_two", "two_ctrl"):
    parts = pooled[name]
    print(f"per-date paired difference {name}: pooled, then sign of the mean per rotation")
    s = summarize(pd.concat(parts))
    s["signs"] = ["".join("+" if p.loc[kind].mean() > 0 else "-" for p in parts) for kind in s.index]
    print(s.round(4).to_string())
gb = pd.concat(pooled["gentle_bias"])
print("gentle steady bias two-delay minus control, pooled: mean %+.4f se %.4f dates %d; per-rotation means %s" % (
    gb.bias.mean(), gb.bias.std() / np.sqrt(len(gb)), len(gb), gb.groupby("rotation").bias.mean().round(4).to_dict()))
pp = pd.concat(pooled["prof"])
print("profile point minus control, per-date paired difference of check RMSE, pooled over rotations: mean (se)")
g = pp.groupby(["rear_stiff", "kind"])["diff"]
tab = (g.mean().round(3).astype(str) + " (" + (g.std() / np.sqrt(g.size())).round(3).astype(str) + ")").unstack("kind")[KINDS + ["all"]]
print(tab.to_string())
signs = pp.groupby(["rear_stiff", "kind", "rotation"])["diff"].mean().unstack("rotation")
print((signs > 0).sum(axis=1).unstack("kind")[KINDS + ["all"]].rename_axis("rotations with a positive mean").to_string())

print("\n" + "=" * 110 + "\nVERDICT INPUTS")
for k, v in verdict.items():
    print(k, {a: (np.round(b, 4).tolist() if isinstance(b, (tuple, float, np.floating)) else b) for a, b in v.items()})
