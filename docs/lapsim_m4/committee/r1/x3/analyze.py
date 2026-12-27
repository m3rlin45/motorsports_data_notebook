"""X3: tables for the report from out/a.pkl, out/fits.pkl and out/tables/. Prints everything; writes out/summary.pkl."""
import pickle
import sys

import numpy as np
import pandas as pd

from x3lib import K57, OUT, RATIOS, h, table_bias

pd.set_option("display.width", 250)
pd.set_option("display.max_rows", 500)
pd.set_option("display.max_columns", 40)
NAMES = ["Inferno 86 A", "Inferno 86 B", "Inferno 86 C"]
PN = ["ratio", "delay", "rear grip", "rear stiffness", "front grip A", "front stiffness A", "front grip B", "front stiffness B", "front grip C", "front stiffness C"]
LOWER, UPPER = h.LOWER + [0.6, 3.0] * 3, h.UPPER + [2.0, 45.0] * 3
A = pickle.load(open(OUT / "a.pkl", "rb"))
D = pickle.load(open(OUT / "fits.pkl", "rb"))
SAMPLES = pickle.load(open(OUT / "samples.pkl", "rb"))


def group_of(spec):
    if spec["mode"] == "std":
        return f"r{spec['rot']}/" + ("c" if spec["sample"] == "Sc" else "control" if spec["law"] == "shipped" else "A0")
    if spec["mode"] == "fixed":
        return f"r{spec['rot']}/b/{spec['law']}/{spec['ratio']}"
    return f"r{spec['rot']}/d/{spec['law']}"


def full(spec, theta):
    theta = np.asarray(theta, dtype=float)
    if spec["mode"] == "std":
        return theta
    if spec["mode"] == "fixed":
        return np.r_[spec["ratio"], theta]
    ratio, K = spec["ratio"], spec["K"]
    cf = [1.0 / (K[i] / (K57 * ratio) + 1.0 / theta[2]) for i in range(3)]
    return np.r_[ratio, theta[:3], theta[3], cf[0], theta[4], cf[1], theta[5], cf[2]]


def table(group, frame):
    path = OUT / "tables" / f"{group.replace('/', '_')}_{frame}.pkl"
    return pd.read_pickle(path) if path.exists() else None


def sample_rmse(tab, ids, kinds=None):
    t = tab[tab.window_id.isin(ids)]
    if kinds is not None:
        t = t[t.kind.isin(kinds)]
    return float(np.sqrt(t.sse.sum() / t.samples.sum()))


groups = {}
for f in D["fits"]:
    groups.setdefault(group_of(f["spec"]), []).append(f)
info = {}
print("=================== ALL STARTS ===================")
for g in sorted(groups):
    fits = sorted(groups[g], key=lambda f: f["cost"])
    best = fits[0]
    spec = best["spec"]
    x = full(spec, best["theta"])
    free = [i for i in range(10) if not (spec["mode"] != "std" and i == 0) and not (spec["mode"] == "two" and i in (5, 7, 9))]
    hits = [PN[i] for i in h.at_bounds(x, LOWER, UPPER) if i in free]
    tied_out = [PN[i] for i in (5, 7, 9) if spec["mode"] == "two" and not (3.0 <= x[i] <= 45.0)]
    values = sorted(f["rmse"] for f in fits)
    agree = len(values) >= 3 and values[2] <= 1.01 * values[0]
    top = np.array([full(f["spec"], f["theta"]) for f in fits[:3]])
    spread = top.max(0) - top.min(0)
    info[g] = dict(spec=spec, x=x, rmse=best["rmse"], hits=hits, tied_out=tied_out, agree=agree, n_starts=len(fits), values=values, spread=spread,
                   budget=sum(f["nfev"] >= 100 for f in fits), nonfinite_theta=not np.isfinite(x).all())
    print(f"\n{g}: {len(fits)} starts; best three within 1%: {agree if len(fits) >= 3 else 'n/a (two starts): ' + str(values[-1] <= 1.01 * values[0])}; "
          f"at bounds: {hits}; tied front stiffness outside 3..45: {tied_out}")
    for f in fits:
        print(f"   {f['spec']['tag']:7s} rmse {f['rmse']:.4f} nfev {f['nfev']:3d} status {f['status']} {f['seconds']:4.0f}s  " + " ".join(f"{v:.3f}" for v in full(f["spec"], f["theta"])))
    print("   spread of best three: " + " ".join(f"{v:.3f}" for v in spread))

print("\n=================== EVALUATIONS ===================")
ev = {}
for g in sorted(info):
    k = int(g[1])
    check, fit = table(g, "check"), table(g, "fit")
    if check is None or fit is None:
        print(g, "NOT EVALUATED")
        continue
    ids = SAMPLES[k]["Sc" if g.endswith("/c") else "S"]
    e = dict(daily=h.daily(check), paired=h.paired(check), bias=table_bias(check), bias_fit=table_bias(fit),
             ext_check=h.extremes(check), ext_fit=h.extremes(fit), nonfinite=int(check.nonfinite.sum() + fit.nonfinite.sum()),
             s_rmse=sample_rmse(fit, ids), s_kind={kind: sample_rmse(fit, ids, [kind]) for kind in h.KINDS},
             s_mid=sample_rmse(fit, ids, ["medium", "near limit"]), s_ext=int(fit[fit.window_id.isin(ids)].extreme.sum()),
             per_date=h.per_date(check), per_date_formula=h.per_date(check, "sse_formula"))
    e["finite_sums"] = bool(np.isfinite(check.sse).all() and np.isfinite(fit.sse).all())
    ev[g] = e
    print(f"\n--- {g}: fit rmse {info[g]['rmse']:.4f}, S rmse recomputed {e['s_rmse']:.4f}, nonfinite {e['nonfinite']}, sums finite {e['finite_sums']}")
    print("check score (deg/s):\n", e["daily"].round(3).to_string())
    print("paired model - formula per date:\n", e["paired"].round(3).to_string())
    b = e["bias"]
    print("steady bias on check dates, replay (date-averaged; bias / se):\n",
          b[b.column == "steady_sum"].pivot(index="kind", columns="setup", values="bias").round(3).to_string(), "\n",
          b[b.column == "steady_sum"].pivot(index="kind", columns="setup", values="se").round(3).to_string())
    print("extremes check:", e["ext_check"][0].to_dict(), "by drop", e["ext_check"][1].to_dict())
    print("extremes fit frame:", e["ext_fit"][0].to_dict(), "by drop", e["ext_fit"][1].to_dict(), "| on the fit sample:", e["s_ext"])


def pooled(variant, reference, column_ref="sse"):
    """Per-date paired difference of check RMSE, variant minus reference, pooled over the rotations that have both."""
    rows, signs = [], {}
    for k in (1, 2, 3):
        gv, gr = variant.format(k=k), reference.format(k=k)
        if gv not in ev or gr not in ev:
            continue
        d = (ev[gv]["per_date"] - (ev[gr]["per_date"] if column_ref == "sse" else ev[gr]["per_date_formula"])).dropna()
        rows.append(d)
        signs[k] = d.groupby("kind").mean()
    if not rows:
        return None
    d = pd.concat(rows)
    gb = d.groupby("kind")
    out = pd.DataFrame(dict(mean=gb.mean(), sd=gb.std(), dates=gb.size()))
    out["se"] = out.sd / np.sqrt(out.dates)
    out["mean_plus_2se"] = out["mean"] + 2 * out.se
    for k, s in signs.items():
        out[f"r{k}"] = s
    return out.reindex(h.KINDS + ["all"])


print("\n=================== POOLED PAIRED DIFFERENCES (check dates, deg/s) ===================")
pairs = [("control vs formula", "r{k}/control", "r{k}/control", "formula"), ("A0 vs formula", "r{k}/A0", "r{k}/A0", "formula"), ("A0 vs control", "r{k}/A0", "r{k}/control", "sse"),
         ("(c) vs control", "r{k}/c", "r{k}/control", "sse"), ("(c) vs formula", "r{k}/c", "r{k}/c", "formula"),
         ("(d) shipped vs control", "r{k}/d/shipped", "r{k}/control", "sse"), ("(d) shipped vs formula", "r{k}/d/shipped", "r{k}/d/shipped", "formula"),
         ("(d) half vs A0", "r{k}/d/half", "r{k}/A0", "sse"), ("(d) half vs control", "r{k}/d/half", "r{k}/control", "sse"), ("(d) half vs formula", "r{k}/d/half", "r{k}/d/half", "formula")]
for law, ref in (("shipped", "control"), ("half", "A0")):
    for ratio in RATIOS:
        pairs.append((f"(b) {law} ratio {ratio} vs {ref}", f"r{{k}}/b/{law}/{ratio}", f"r{{k}}/{ref}", "sse"))
        pairs.append((f"(b) {law} ratio {ratio} vs formula", f"r{{k}}/b/{law}/{ratio}", f"r{{k}}/b/{law}/{ratio}", "formula"))
POOLED = {}
for name, v, r, col in pairs:
    p = pooled(v, r, col)
    if p is not None:
        POOLED[name] = p
        print(f"\n{name}\n", p.round(3).to_string())


def gb(g, kind="gentle", setup="all", what="bias"):
    b = ev[g]["bias"]
    return float(b[(b.column == "steady_sum") & (b.kind == kind) & (b.setup == setup)][what].iloc[0])


print("\n=================== PROFILE (b) ===================")
rows = []
for law, ref in (("shipped", "control"), ("half", "A0")):
    for k in (1, 2, 3):
        for name in [ref] + [f"b/{law}/{r}" for r in RATIOS]:
            g = f"r{k}/{name}"
            if g not in ev:
                continue
            e, i = ev[g], info[g]
            rows.append(dict(law=law, rot=k, point=name.split("/")[-1], ratio=i["x"][0], loss=i["rmse"], loss_other_start=i["values"][-1] if name != ref else np.nan,
                             mid=e["s_mid"], gentle_S=e["s_kind"]["gentle"],
                             **{f"chk {kind}": e["daily"].sse[kind] for kind in h.KINDS}, chk_all=e["daily"].sse["all"],
                             bias_gentle=gb(g), se=gb(g, what="se"), bA=gb(g, setup="A"), bB=gb(g, setup="B"), bC=gb(g, setup="C"),
                             bias_near=gb(g, "near limit"), delay=i["x"][1], rear_grip=i["x"][2], rear_stiff=i["x"][3], fgA=i["x"][4], fgB=i["x"][6], fgC=i["x"][8],
                             KA=K57 * i["x"][0] * (1 / i["x"][5] - 1 / i["x"][3]), KB=K57 * i["x"][0] * (1 / i["x"][7] - 1 / i["x"][3]), KC=K57 * i["x"][0] * (1 / i["x"][9] - 1 / i["x"][3]),
                             hits=",".join(i["hits"]), ext_fit=int(e["ext_fit"][0]["extreme"]), ext_fit_fg11=int(e["ext_fit"][0]["extreme_front_grip_1.1"]),
                             ext_chk=int(e["ext_check"][0]["extreme"]), ext_chk_fg11=int(e["ext_check"][0]["extreme_front_grip_1.1"])))
prof = pd.DataFrame(rows)
print(prof.round(3).to_string(index=False))
for law, ref in (("shipped", "control"), ("half", "A0")):
    sub = prof[prof.law == law]
    for k in sorted(sub.rot.unique()):
        s = sub[sub.rot == k].set_index("point")
        if ref not in s.index:
            continue
        rel = lambda col: ((s[col] / s[col][ref] - 1) * 100).round(2).to_dict()  # noqa: E731
        print(f"\n{law} rotation {k}: % change against the free fit ({ref}, ratio {s.ratio[ref]:.3f})")
        print("  training loss:", rel("loss"))
        print("  medium + near-limit RMSE on S:", rel("mid"))
        print("  gentle check RMSE:", rel("chk gentle"))
print("\n=================== PART (a): fit-frame bias of the law (exploratory) and check RMSE ===================")
for k in (1, 2, 3):
    for name in ("primary", "variant"):
        e = A["rotations"][k][name]
        print(f"rotation {k} {name}: law RMSE on fit steady samples {e['rmse']:.4f}, on check steady samples {e['check_rmse']:.4f}; fit-frame steady bias:")
        print(e["bias_fit"].pivot(index="kind", columns="setup", values="bias").round(3).to_string())
    print(f"rotation {k}: primary solution scored by the second form on check dates:")
    print(A["rotations"][k]["second"]["primary_scored_by_second"].pivot(index="kind", columns="setup", values="bias").round(3).to_string())
pickle.dump(dict(info=info, ev={g: {k: v for k, v in e.items()} for g, e in ev.items()}, profile=prof, pooled=POOLED), open(OUT / "summary.pkl", "wb"))
