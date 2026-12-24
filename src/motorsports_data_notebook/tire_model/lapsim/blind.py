"""Day-best laps at training-only typical use, compared with the same laps solved to time."""

import multiprocessing
from concurrent.futures import ProcessPoolExecutor
from dataclasses import replace
from functools import partial
from itertools import islice
from pathlib import Path

import numpy as np
import pandas as pd

from ..heat_frame import TYRES, using
from . import car, car_gate, heat_gate, holdout, pressure_gate, samples, solver, track
from .fold_tracks import FoldTracks
from .gates import GateItem, GateReport, md_table
from .heat import CORNERS, sim_heat
from .sim_export import ATTRIBUTION

SPEED = ["entry", "apex", "exit"]
TIMES = ["low", "blind", "high"]
CELL = ["kind", "car", "track"]


def corner_errors(line, delta: np.ndarray) -> np.ndarray:
    """Median signed error across turns at fixed line positions, in m/s."""
    nodes = [[round(c[k] / line.ds_m) for k in ("s_in", "s_apex", "s_out")] for c in line.corners]
    return np.asarray(np.median(delta[np.asarray(nodes) % line.n], axis=0))


def predict(drive, line, raw_car, date, seconds):
    # No session air, shift or gear overrides. Date identifies the powertrain only.
    fitted = car_gate.Drive(drive.model, use_cap=True)
    base = fitted.car(raw_car, date)
    profile = solver.Profile.from_track(line)
    use = car_gate.typical_use(fitted)
    cars = [replace(base, mu_y=base.mu_y * scale) for scale in (0.9, 1.0, 1.1)]
    blind = solver.drive_laps(profile, solver.Cars.of(cars), use)
    if not blind.ok.all():
        raise ValueError(f"Blind solve failed for {raw_car} on {date}")
    known = solver.solve_laps(profile, solver.Cars.of([base]), seconds)
    return blind, known


def held_sessions(index: pd.DataFrame, kind: str, family: str, key: str) -> set[str]:
    mask = index[kind] == key
    if kind == "layout_id":
        mask &= index["car"] == family
    return set(index.loc[mask, "session_id"])


def predictions(sim: pressure_gate.Sim, cache: Path, part: int, workers: int) -> pd.DataFrame:
    dry = sim.rows[sim.rows["car"].isin(samples.MODEL_CARS) & (sim.rows["basis"] == "dry")]
    best = dry.loc[dry.groupby(["car", "layout_id", "date"]).lap_time_s.idxmin()]
    shares = holdout.production_shares(sim.root)
    weights = {c: holdout.share_for(c, shares) for c in best["car"].unique()}
    signals = pressure_gate.SignalStore(sim.root, cache / "signals")
    lines = FoldTracks(sim.root, cache, cache / "blind_lines")
    index = car.as_family(sim.index)
    rows = []
    for kind in ("date", "layout_id"):
        groups = best.groupby(["car", kind])
        for (name, key), targets in islice(groups, part, None, workers):
            heat = heat_gate.tyres_frame_lap_heat(sim.root, targets, weights)
            targets = targets.merge(heat, on=["session_id", "lap_num"], how="left")
            family = str(name)
            held = held_sessions(index, kind, family, str(key))
            fold = pressure_gate.fold_sim(sim, held, lines.of_fold(held), signals, [family])
            drive, _, _ = pressure_gate.fold_drive(sim, fold, family, held)
            if drive is None:
                raise ValueError(f"No training fit for {family} without {key}")
            for _, rec in targets.iterrows():
                layout, sid = rec.layout_id, rec.session_id
                line = fold.tracks.get(layout, sim.tracks[layout])
                built = line.meta["built_from"]
                blind, known = predict(drive, line, rec.raw_car, rec.date, rec.lap_time_s)
                sig = signals.get(sid, layout, index[(index.session_id == sid) & index.clean])
                s, _, laps = samples.track_position(sig, line, rec.to_frame().T)
                _, speed = samples.speed_on_track(sig, line, s, laps)
                logged = rec[list(heat_gate.TYRES_HEAT)].to_numpy(float)
                row = dict(
                    kind=kind,
                    car=family,
                    raw_car=rec.raw_car,
                    condition=rec.condition,
                    track=layout,
                    fold=str(key),
                    session_id=sid,
                    lap_num=rec.lap_num,
                    date=rec.date,
                    own=family in map(car.family_of, built["cars"]),
                    fallback=layout in fold.no_track,
                    thin=built["n_days"] < holdout.VOTE_DAYS
                    or built["n_laps"] < holdout.VOTE_DONOR_LAPS,
                )
                times = 100 * abs(np.log(blind.lap_time_s / rec.lap_time_s))
                row.update(zip(TIMES, times))
                for prefix, result, i in (("", blind, 1), ("given_", known, 0)):
                    if not result.ok[i]:
                        row.update({prefix + c: np.nan for c in (*CORNERS, *SPEED)})
                    else:
                        q = sim_heat(result.steps().row(i), weights[family])
                        delta = corner_errors(line, result.v_node_ms[i] - speed[0])
                        row.update(zip((prefix + c for c in CORNERS), np.log(q / logged)))
                        row.update(zip((prefix + c for c in SPEED), delta))
                rows.append(row)
    return pd.DataFrame(rows)


def score_rows(laps, prefix):
    keys = ["fold", "kind", "session_id", "lap_num", "raw_car", "track", "date", "condition"]
    vals = [prefix + c for c in (*CORNERS, *SPEED)]
    long = laps.melt(keys, vals, "corner", "residual")
    long["corner"] = long.corner.str.removeprefix(prefix)
    speed = long.corner.isin(SPEED)
    return long.assign(
        metric=np.where(speed, "speed_ms", "heat_log_ratio"),
        target=np.where(speed, "speed", "heat"),
        inputs="car,date,track,dry" + (",lap_time" if prefix else ""),
    )


def summary(laps):
    table = []
    for (kind, family, layout), group in laps.groupby(CELL):
        paired = group.dropna()
        line = "own" if group.own.any() else "other"
        if group.fallback.any():
            line += "*"
        if group.thin.any():
            line += "†"
        days = str(len(paired)) if len(group) == len(paired) else f"{len(paired)}/{len(group)}"
        row = dict(
            split="date" if kind == "date" else "circuit",
            car=family,
            circuit=layout,
            days=days + ("†" if len(paired) < holdout.VOTE_DAYS else ""),
            line=line,
            time=group.blind.median(),
        )
        for c in (*CORNERS, *SPEED):
            a, b = paired[c], paired["given_" + c]
            if c in CORNERS:
                a, b = a.abs() * 100, b.abs() * 100
            row[c] = f"{a.median():.2f} / {b.median():.2f}" if len(paired) else "—"
        table.append(row)
    return md_table(pd.DataFrame(table), floats="{:.2f}")


def _part(root, cache, tracks_dir, workers, part):
    with using(TYRES, tracks_dir), track.keeping_traces(store=cache / "traces"):
        sim = pressure_gate.load_sim(root, cache_dir=cache, tracks_dir=tracks_dir)
        return predictions(sim, cache, part, workers)


def check_blind(root, workspace, tracks_dir, workers):
    from . import scorecard

    run = partial(_part, root, workspace / "cache", tracks_dir, workers)
    if workers == 1:
        laps = run(0)
    else:
        # Build the shared cache once before any workers try to read it.
        samples.car_tables(root, cache_dir=workspace / "cache", tracks_dir=tracks_dir)
        with ProcessPoolExecutor(workers, mp_context=multiprocessing.get_context("spawn")) as pool:
            laps = pd.concat(pool.map(run, range(workers)), ignore_index=True)
    known, blind = score_rows(laps, "given_"), score_rows(laps, "")
    rep = scorecard.compare(
        scorecard.with_revision(known), scorecard.with_revision(blind), ("Given lap time", "Blind")
    )
    rep.gate = "Blind"
    low, fit, high = laps.groupby(CELL)[TIMES].median().median()
    rep.items.insert(
        0,
        GateItem(
            "Median time error (100 × absolute log ratio)",
            bool(min(low, high) > fit),
            f"−10% {low:.3f}, fitted {fit:.3f}, +10% {high:.3f}",
            "both grip controls worse",
        ),
    )
    rep.notes[:0] = [
        *ATTRIBUTION.values(),
        "Time and FL/FR/RL/RR heat in 100 × absolute log ratio. Speeds in m/s, simulated "
        "minus logged. Heat and speed show blind / given on paired days. † marks few days "
        "or line donors. See tire_model.md §2.12.",
        summary(laps),
    ]
    return rep
