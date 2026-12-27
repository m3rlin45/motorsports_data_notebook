"""Longitudinal replay against simple guesses on unseen dates (#812)."""

from dataclasses import replace
from itertools import islice

import numpy as np
import pandas as pd

from ...telemetry.folds import hash_fold
from ...tire_etl.kinematics import G_MS2
from ...tire_etl.paths import repo_root
from . import car, geometry, maneuvers as mw, pressure_gate as pg, samples, track
from .fold_tracks import FoldTracks
from .gates import GateReport, md_table
from .replay import Unsupported, fit_constants, replay
from .solver import SolverCar


def _windows(sig, rows):
    """Expand upshifts and measure pre-pull acceleration inside the same clean block."""
    t, v, g = sig.geom.t, sig.geom.speed, sig.gear
    full = samples.full_throttle(sig)
    for w in rows.itertuples():
        a, b = np.searchsorted(t, [w.start_ms / 1000 - 1e-6, w.end_ms / 1000 - 1e-6])
        prior = np.nan
        if w.kind == "shift":
            if g[b] != g[a] + 1:
                continue
            changes = a + np.flatnonzero(np.diff(g[a : b + 1]))
            start, end = t[changes[0]] - 1, t[changes[-1] + 1] + 1
            a, b = np.searchsorted(t, [start - 1e-6, end - 1e-6])
            if start < t[0] - 1e-6 or b >= len(t) or not (full[a] and full[b]):
                continue
            gears = g[a : b + 1]
            known = gears[(gears > 0) & (gears <= mw.GEAR_MAX)]
            if np.count_nonzero(np.diff(known)) != 1:
                continue
        elif w.kind == "pull":
            if t[a] - t[0] < 0.5 - 1e-6:
                continue
            prior = (v[a] - np.interp(t[a] - 0.5, t, v)) / 0.5
        yield w.kind, mw._take(sig, slice(a, b + 1)), prior


def _runs(root, cache, sessions):
    signals = pg.SignalStore(root, cache / "signals")
    index = geometry.clean_lap_index(root, cache_dir=cache)
    ratios = mw.day_gears(root, cache)
    windows = mw.maneuver_windows(root, cache_dir=cache).to_pandas()
    windows = windows[
        ~windows.kind.eq("turn")
        & windows.reason.isna()
        & windows.layout_id.isin(["fuji_gp", "tsukuba_2000", "sodegaura"])
    ]
    for sid, group in windows.groupby("session_id"):
        s = sessions.loc[sid]
        if s.car not in samples.MODEL_CARS:
            continue
        sig = signals.get(sid, s.layout_id, index[index.clean & (index.session_id == sid)])
        gears = ratios.get(str(s.date), {}) if s.car == "KK-SII" else {}
        for block in mw._blocks(sig):
            if gears:
                block.gear = mw.infer_gears(block, gears)
            first, last = block.geom.t[[0, -1]] * 1000
            rows = group[group.start_ms.between(first - 0.001, last + 0.001)]
            for kind, span, prior in _windows(block, rows):
                yield dict(sid=sid, kind=kind, sig=span, prior=prior, gears=gears)


def _scores(car, w, closed, gain, brake):
    sig, kind = w.sig, w.kind
    t = sig.geom.t - sig.geom.t[0]
    for point in (["end"] if kind == "shift" else ["0.5", "2"]):
        dt = t[-1] if point == "end" else float(point)
        if t[-1] < dt - 1e-6:
            continue
        run = mw._take(sig, slice(0, np.searchsorted(t, dt - 1e-6) + 1))
        if not samples.in_straight_line(run).all():
            continue
        if (
            car is None
            or not np.isfinite([closed, gain]).all()
            or (kind == "braking" and not np.isfinite(brake))
        ):
            raise Unsupported("no fit")
        v = run.geom.speed
        actual = np.interp(dt, t, sig.geom.speed)

        def error(model=car, coast=closed, scale=1.0, **kwargs):
            speed, _ = replay(model, run, coast, gain * scale, **kwargs)
            return np.interp(dt, t[: len(v)], speed) - actual

        bias = error()
        if kind == "coast":
            guess = error(replace(car, power_scale=0.0, k_corner_drag=0.0), 0.0)
        elif kind == "shift":
            guess = error(full_power=True)
        else:
            guess = v[0] + dt * (w.prior if kind == "pull" else brake) - actual
        row = dict(point=point, bias=bias, mae=abs(bias), guess=abs(guess))
        if (kind, point) == ("pull", "2"):
            row["low"], row["high"] = [
                abs(error(replace(car, power_scale=car.power_scale * x))) for x in (0.9, 1.1)
            ]
        if (kind, point) == ("braking", "0.5"):
            row["low"], row["high"] = [abs(error(scale=x)) for x in (0.8, 1.2)]
        yield row


def _models(drive, runs, fold):
    cars = {}
    sessions = runs.drop_duplicates("sid")[["sid", "engine", "gears"]]
    for sid, engine, gears in sessions.itertuples(index=False):
        if drive and (spec := drive.model.power["engines"].get(engine)):
            sets = [s["gears"] for s in spec["gear_sets"]]

            def mismatch(ratios):
                return sum(abs(ratios.get(str(k), 0) / v - 1) for k, v in gears.items())

            fitted = sorted(min(sets, key=mismatch).values()) if gears and sets else None
            cf, rho = drive._air_of(sid)
            setup = dict(engine=engine, rho=rho, cf=cf, gears=fitted)
            cars[sid] = SolverCar.from_model(
                drive.model, through_gears=True, shift_loss=False, **setup
            )
    train = runs[(runs.fold != fold) & runs.sid.isin(cars)]
    stops = []
    for sig in train[train.kind == "braking"].sig:
        use = samples.in_straight_line(sig) & sig.brake_on & np.isfinite(sig.long_g)
        if use.any():
            stops.append(np.median(sig.long_g[use]))
    brake = np.median(stops) * G_MS2 if stops else np.nan
    for engine, group in runs[runs.fold == fold].groupby("engine"):
        own = train[train.engine == engine]

        def examples(df):
            return ((w.kind, cars[w.sid], w.sig) for w in df.itertuples())

        closed, _ = fit_constants(examples(own[own.kind == "coast"]))
        for profile, rows in group.groupby("profile_name"):
            _, gain = fit_constants(examples(own[own.profile_name == profile]), closed=closed)
            yield rows, cars, closed, gain, brake


def _fold(drive, runs, fold):
    for rows, cars, closed, gain, brake in _models(drive, runs, fold):
        for w in rows.itertuples():
            keys = dict(car=w.car, circuit=w.layout_id, kind=w.kind, date=w.date)
            try:
                for result in _scores(cars.get(w.sid), w, closed, gain, brake):
                    yield dict(**keys, **result, status="ok")
            except Unsupported as exc:
                yield dict(**keys, status="no fit" if str(exc) == "no fit" else "unsupported")


def _summary(data):
    scores = data[data.status == "ok"]
    rows = []
    for (family, circuit, kind, point), g in scores.groupby(["car", "circuit", "kind", "point"]):
        paired = (g.guess - g.mae).groupby(g.date).mean()
        verdict = "—"
        if family == "KK-F" and kind == "shift":
            verdict = "no lift"
        elif len(paired) >= 3 and len(g) >= 20:
            verdict = "beats" if paired.mean() > 2 * paired.sem() else "does not beat"
        means = (g.mae.mean(), g.bias.mean(), g.guess.mean())
        rows.append([family, circuit, kind, point, len(g), len(paired), *means, verdict])
    cols = "car circuit kind s windows dates MAE bias guess verdict".split()
    wrong = scores.dropna(subset=["low"]).groupby(["car", "kind"])[["mae", "low", "high"]].mean()
    for k in ["low", "high"]:
        wrong[k + " worse"] = np.where(wrong[k] > wrong.mae, "yes", "no")
    counts = data.groupby(["car", "kind", "status"]).size().unstack(fill_value=0)
    counts = counts.reindex(columns=["unsupported", "no fit"], fill_value=0)
    return "\n\n".join(
        md_table(frame, floats="{:.3f}")
        for frame in [pd.DataFrame(rows, columns=cols), wrong.reset_index(), counts.reset_index()]
    )


def _drives(root, cache, tracks, extra=(), part=0, workers=1):
    sessions = car.as_family(geometry.load_sessions(root)).set_index("session_id")
    sessions["fold"] = hash_fold(sessions.date, k=10, seed=0)
    keys = ["car", "layout_id", "date", "engine", "profile_name", "fold"]
    runs = pd.DataFrame(_runs(root, cache, sessions)).join(sessions[keys], on="sid")
    if extra:
        runs = pd.concat([runs, pd.DataFrame(extra).join(sessions[keys], on="sid")])
    sim = pg.load_sim(root, cache_dir=cache, tracks_dir=tracks)
    lines = FoldTracks(root, cache, cache / "blind_lines")
    signals = pg.SignalStore(root, cache / "signals")
    for f, group in islice(sessions.groupby("fold"), part, None, workers):
        held = set(group.index)
        fold = pg.fold_sim(sim, held, lines.of_fold(held), signals, samples.MODEL_CARS)
        for family, group in runs.groupby("car"):
            drive = pg.fold_drive(sim, fold, str(family), held)[0]
            yield drive, group, f


def _predictions(root, cache, tracks):
    for drive, group, f in _drives(root, cache, tracks):
        yield from _fold(drive, group, f)


def check_replay(root, cache, tracks):
    with track.keeping_traces(store=cache / "traces"):
        table = _summary(pd.DataFrame(_predictions(root, cache, tracks)))
    path = repo_root() / "docs/tire_model.md"
    start, _, end = path.read_text().split("<!-- replay -->")
    path.write_text("<!-- replay -->".join([start, "\n\n" + table + "\n\n", end]))
    return GateReport("Replay", "Speed on held-out dates", notes=[table])
