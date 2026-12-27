"""Turning on unseen dates (#816). Yaw errors are pooled by elapsed time."""

import logging
from concurrent.futures import ProcessPoolExecutor
from dataclasses import replace
from multiprocessing import get_context
from time import monotonic

import numpy as np
import pandas as pd
from threadpoolctl import threadpool_limits  # type: ignore[import-untyped]

from ...telemetry.folds import hash_fold
from .. import heat_frame
from . import bicycle, geometry, maneuvers as mw, replay_score as m3, track, turns
from .gates import GateReport, md_table
from .replay import Unsupported
from .tyres_frame import under_fixes

_MEASURED = (
    f"Measured turn classes. A slide holds the steering past {turns.STEER_DEG} deg against a yaw "
    f"rate past {turns.YAW_DPS} deg/s for {turns.HOLD_S} s: scored as its own class, not fitted, "
    "not gated. A direction change also needs the yaw rate held both ways, or takes its grip class."
)


def _windows(root, cache, extra):
    ratios = mw.day_gears(root, cache)
    for row, sig, windows, slope in turns.sessions(root, cache_dir=cache):
        car, day, sid = row.car, row.date, row.session_id
        if row.layout_id not in ["fuji_gp", "tsukuba_2000", "sodegaura"] or (
            car == "KK-SII" and row.layout_id != "tsukuba_2000"
        ):
            continue
        gears = ratios.get(str(day), {}) if car == "KK-SII" else {}
        if gears:
            sig.gear = mw.infer_gears(sig, gears)
        extra.append(dict(sid=sid, kind="turn", gears=gears))
        bank, grade, _ = under_fixes(sig.geom)
        for first, last, kind in windows:
            span = slice(first, last + 1)
            part = mw._take(sig, span)
            role = turns.period(car, day)
            traces = part.geom.t, part.geom.speed, sig.steer[span], sig.yaw[span]
            turn = bicycle.Turn(*traces, role, bank[span], grade[span])
            a = np.searchsorted(sig.geom.t, turn.t[0] - 0.3)
            b = np.searchsorted(sig.geom.t, turn.t[-1] + 0.3)
            yield dict(
                raw=sig.raw_yaw[a:b],
                clock=sig.geom.t[a:b],
                delay=sig.info["delay"],
                car=car,
                date=day,
                sid=sid,
                circuit=row.layout_id,
                kind=kind,
                grip=turns.grip_kind(np.percentile(abs(sig.lat_g[span]), 95) / sig.info["mu"]),
                turn=turn,
                installation=turns.installation(car, day),
                slope=slope,
                sig=part,
            )


def _split(data, fold, classes=None):
    train = data[data.fold != fold].drop_duplicates("sid")
    calibration = train.groupby("installation")[["slope", "delay"]].median().T.to_dict("list")
    rows = data.copy()
    windows = []
    for r in rows.itertuples():
        scale, lag = calibration[r.installation]
        yaw = np.interp(r.turn.t + lag, r.clock, r.raw) / scale
        windows.append(replace(r.turn, yaw=yaw))
    rows["turn"] = windows
    if not classes:
        return rows[rows.fold != fold], rows[rows.fold == fold]
    # Measured classes need this fold's yaw. A slide is scored but never fitted.
    rows["kind"] = [
        turns.measured_kind(r.kind, r.grip, r.turn.t, r.turn.steer, r.turn.yaw)
        for r in rows.itertuples()
    ]
    return rows[(rows.fold != fold) & (rows.kind != "slide")], rows[rows.fold == fold]


def _errors(row, tire, formula, pedals):
    w, sig = row.turn, row.sig
    _, yaw, lat = bicycle.predict(w, tire, row.car).T
    error = yaw - w.yaw
    guess = turns.predict(w.t, w.speed, w.steer, np.radians(w.yaw[0]), *formula)
    out = dict(
        date=row.date,
        kind=row.kind,
        car=row.car,
        circuit=row.circuit,
        braking=sig.brake_on.any(),
        samples=len(yaw),
        seconds=w.t[-1] - w.t[0],
        yaw=turns.squared_integral(w.t, error),
        simple=turns.squared_integral(w.t, np.degrees(guess) - w.yaw),
        rate=turns.squared_integral(w.t, w.yaw),
        heading=abs(np.trapezoid(error, w.t)),
    )
    out.update(speed=np.nan, predicted=np.nan, lat=np.nan, fixes=0)
    ok = np.isfinite(sig.lat_acc)
    if ok.any():
        lat = geometry.nan_window_mean(lat, w.t, 0.25)
        out.update(lat=np.sum((lat[ok] - sig.lat_acc[ok]) ** 2), fixes=ok.sum())
    for field in ["ratio", "front_grip"]:
        for factor in (0.9, 1.1):
            wrong = replace(tire, **{field: getattr(tire, field) * factor})
            out[f"{field} {factor}"] = turns.squared_integral(
                w.t, bicycle.predict(w, wrong, row.car)[:, 1] - w.yaw
            )
    try:
        if pedals[0] is None:
            return out
        v, y, _ = bicycle.predict(w, tire, row.car, pedals).T
        out.update(
            predicted=turns.squared_integral(w.t, y - w.yaw), speed=np.sum((v - w.speed) ** 2)
        )
    except Unsupported:
        pass
    return out


def _score(data, fold, controls, experiment=None, classes=None):
    started = monotonic()
    family = data.car.iloc[0]
    train, held = _split(data, fold, classes)
    tires, losses = bicycle.fit(list(train.turn), family, experiment)
    params = {}
    for period in tires:
        examples = [w for w in train.turn if w.period == period]
        fields = [(w.t - w.t[0], w.speed, np.radians(w.yaw), w.steer) for w in examples]
        mu = turns.MU[family]
        t, speed, yaw, steer = map(np.concatenate, zip(*fields))
        params[period] = (mu, *turns.fit(t, speed, yaw, steer, mu))
    scores = []
    for row in held.itertuples():
        car, closed, gain = controls.get(row.sid, (None, np.nan, np.nan))
        pedals = (car, row.sig, closed, gain)
        scores.append(_errors(row, tires[row.turn.period], params[row.turn.period], pedals))
    print(f"{family} fold {fold} finished in {monotonic() - started:.1f}s", flush=True)
    losses_ok = losses[2] <= 1.01 * losses[0]
    fit = dict(car=family, fold=fold, best=losses[0], second=losses[1], third=losses[2])
    return scores, dict(**fit, agree=losses_ok, tires=str(tires))


def _daily(group, metrics, weight="samples"):
    sums = group.groupby("date")[[weight, *metrics]].sum()
    return np.sqrt(sums[metrics].div(sums[weight], axis=0)).mean()


def _yaw_rmse(group, metrics):
    seconds = group.seconds.sum(skipna=False)
    if not np.isfinite(seconds) or seconds <= 0:
        return pd.Series(np.nan, index=metrics)
    return np.sqrt(group[metrics].sum(skipna=False) / seconds)


def _report(data, fits, classes=None):
    rows, checks = [], []
    wrong = []
    for family, group in data.groupby("car"):

        def add(label, g, scores, gate=False):
            share = {f"{key} %": turns.yaw_error_pct(g, key) for key in ("yaw", "simple")}
            result = ""
            if gate and family == "Inferno 86":
                checks.append(scores.yaw <= scores.simple + 0.25)
                result = "passed" if checks[-1] else "failed"
            row = dict(
                car=family,
                group=label,
                turns=len(g),
                dates=g.date.nunique(),
                seconds=g.seconds.sum(skipna=False),
            )
            rows.append(dict(**row, **scores, **share, result=result))

        def compare(label, g, gate=False):
            add(label, g, _yaw_rmse(g, ["yaw", "simple"]), gate)

        for kind, g in group.groupby("kind"):
            compare(kind, g, gate=kind != "slide")
        compare("all", group)
        if classes:
            compare("all without slides", group[group.kind != "slide"])
        for circuit, g in group.groupby("circuit"):
            compare(circuit, g)
        compare("braking", group[group.braking])
        lateral = group.dropna(subset=["lat"])
        add("lateral g", lateral, _daily(lateral, ["lat"], "fixes"))
        heading = group.assign(one=1, heading=group.heading**2)
        add("heading", heading, _daily(heading, ["heading"], "one"))
        paired = group.dropna(subset=["predicted"])
        pedal_scores = _yaw_rmse(paired, ["yaw", "predicted"])
        pedal_scores["speed"] = _daily(paired, ["speed"]).speed
        add("pedals", paired, pedal_scores)
        scores = _yaw_rmse(
            group, ["yaw", "ratio 0.9", "ratio 1.1", "front_grip 0.9", "front_grip 1.1"]
        )
        values = {
            k: f"{v:.3f} ({'worse' if v > scores.yaw else 'no'})"
            for k, v in scores.iloc[1:].items()
        }
        totals = dict(car=family, turns=len(group), dates=group.date.nunique())
        wrong.append(dict(**totals, fitted=scores.yaw, **values))
    notes = [
        md_table(pd.DataFrame(rows), floats="{:.3f}"),
        md_table(pd.DataFrame(wrong), floats="{:.3f}"),
        md_table(fits.drop(columns="tires"), floats="{:.6g}"),
        "KK-F unscored because steering lacks calibration to degrees and its zero drifts.",
    ]
    return GateReport(
        "Turns",
        "Steering on held-out dates",
        notes=notes,
        score="passed" if len(checks) == 4 and all(checks) else "failed",
    )


def _part(root, cache, tracks, extra, part, workers, frame):
    controls = {}
    with (
        heat_frame.using(frame, tracks),
        track.keeping_traces(store=cache / "traces"),
        threadpool_limits(1),
    ):
        for drive, runs, fold in m3._drives(root, cache, tracks, extra, part, workers):
            if runs.car.iloc[0] not in turns.MU:
                continue
            for rows, cars, closed, gain, _ in m3._models(drive, runs, fold):
                for sid in rows[rows.kind == "turn"].sid:
                    controls[sid] = cars.get(sid), closed, gain
            print(f"M3 {runs.car.iloc[0]} fold {fold}", flush=True)
    return controls


def _names(experiment=None, classes=None):
    """The report's tag and the fits file: an experiment or measured classes keep their own."""
    suffix = "_".join(part for part in (experiment, classes) if part)
    return (f"__{suffix}", f"turn_fits_{suffix}.csv") if suffix else ("", "turn_fits.csv")


def check_turns(root, workspace, tracks, workers, experiment=None, classes=None):
    if classes not in (None, "measured"):
        raise ValueError(f"unknown turn classes: {classes}")
    cache = workspace / "cache"
    extra: list[dict] = []
    with track.keeping_traces(store=cache / "traces"):
        data = pd.DataFrame(_windows(root, cache, extra))
        logging.info("%d turns, preparing M3 windows", len(data))
        mw.maneuver_windows(root, cache_dir=cache)
    if experiment:
        data = data[data.car == "Inferno 86"].copy()
    data["fold"] = hash_fold(data.date, k=10, seed=0)
    with ProcessPoolExecutor(workers, mp_context=get_context("spawn")) as pool:
        tasks = [
            pool.submit(_part, root, cache, tracks, extra, i, workers, heat_frame.current())
            for i in range(workers)
        ]
        controls = {sid: model for task in tasks for sid, model in task.result().items()}
        jobs = [
            pool.submit(_score, group, fold, controls, experiment, classes)
            for _, group in data.groupby("car")
            for fold in group.fold.unique()
        ]
        scores, fits = zip(*(job.result() for job in jobs))
    results = pd.DataFrame(fits)
    report_tag, filename = _names(experiment, classes)
    results.to_csv(workspace / filename, index=False)
    report = _report(pd.DataFrame(sum(scores, [])), results, classes)
    report.tag = report_tag
    if classes:
        report.notes.insert(0, _MEASURED)
    if experiment:
        report.notes.insert(0, f"Inferno 86 steering experiment: {experiment}")
    return report
