"""Simulated entries in ``tire_model.json`` (the cutover; #208's adoption).

After the pressure model is fitted on logged heat in the tyres' frame
(#376), the cells the lap simulation covers are served from the committed
export of simulated laps (``data/lapsim/exports``,
:mod:`.lapsim.sim_export`): per raw car and committed track, the pace
table's laps split through this fit's own shares, read at the raw car's
fed use, placed by the shipping rules of :mod:`.lapsim.served`, the same
code the standing holdout's ``served`` arm is scored with.

- **Only the shipped artifact.** :func:`place_simulated` runs where
  ``tire_model.json`` is written (``build_warmup_table(write_artifacts=
  True)``), never in a fold's fit: a fold's calculator stays logged, and the
  export, which has seen every session, never answers a held-out one.
- **Only the tyres' frame.** A simulated lap meets the fit with no factor
  only there; a model fitted on the sensor's series gets no simulated row
  (``simulation.placed`` false, with the reason).
- **The cells.** A raw car's export at a layout serves the track the
  layout is the main layout of (its venue's ``default_layout``), in each of
  :data:`SIM_CONDITIONS`: the dry at the export's fed use, the wet at its
  wet fed use (``fed.wet``), the wet car run on the same track. Every cell
  with a committed track and a car model so has a dry and a wet row, and
  its out-lap is the simulated one, driven at the export's out-lap use of
  the condition (``warm_up``, #377; at the flying lap's use where the
  export has none).
- **Only simulated entries ship** (#547). The logged entries the fit made
  stay in its memory (the folds, the gates and the holdout read them) and
  are taken out of the artifact (:func:`ship_entries`): the calculators read
  the simulated row of a cell or give no prediction.
- **What it says it did.** ``simulation`` records the export's making, the
  conditions, the rules and GSI's attribution; ``entry_coverage`` lists the
  cells the simulation answers and those it does not, with the reason
  (:func:`coverage`).
"""

from __future__ import annotations

import logging
from dataclasses import asdict
from pathlib import Path
from typing import Any

import numpy as np

from .wetness import CONDITION_LABELS

logger = logging.getLogger(__name__)

#: The conditions the simulation serves: both track states (the holdout's
#: ``served`` arm scores each).
SIM_CONDITIONS: tuple[str, ...] = ("dry", "wet")
#: The conditions the calculators offer (:data:`.wetness.CONDITION_LABELS`).
CONDITIONS = CONDITION_LABELS
#: The lookups a prediction reads an entry through.
LOOKUPS = ("heat", "lap_time", "outlap", "curve")
_TABLE_OF = {
    "heat": "g2_typ_by_track_car_cond",
    "lap_time": "lap_time_typ_by_track_car_cond",
    "outlap": "outlap_typ_by_track_car_cond",
    "curve": "g2_typ_by_track_car_cond",
}


def track_of(layout_id: str) -> str | None:
    """The track (``track_canonical``) whose main layout ``layout_id`` is,
    or None for another layout of a venue."""
    from ..tire_etl.layouts import VENUES

    for venue in VENUES.values():
        if venue.default_layout == layout_id:
            return str(venue.venue_id)
    return None


def offered_cells(model: dict[str, Any]) -> list[tuple[str, str, str]]:
    """Every (track, car, condition) the calculators offer: each track and
    each car with a simulated entry (:func:`.predict.offered`), each
    condition."""
    from .predict import offered

    tracks, cars = offered(model)
    return [(t, c, k) for t in tracks for c in cars for k in CONDITIONS]


def answer(model: dict[str, Any], lookup: str, track: str, car: str, condition: str) -> str:
    """Whether a lookup answers (track, car, condition), by the calculators'
    one lookup (:func:`~.predict.cell_row`): ``sim``, or ``none`` (no
    simulated row at the cell, or for the curve a row without one: the
    exponent)."""
    from .predict import cell_row

    row = cell_row(model, _TABLE_OF[lookup], track, car, condition)
    if row is None or (lookup == "curve" and not isinstance(row.get("g2_vs_lap_time"), dict)):
        return "none"
    return "sim"


def ship_entries(model: dict[str, Any]) -> dict[str, Any]:
    """``model`` with only the simulated rows of its entry tables (#547): the
    logged rows the fit made (the heat, its curve, the lap time and the
    out-lap per (track, car, condition), pooled and per raw car) stay in the
    fit's memory, where the folds and the gates read them, and never reach
    the artifact. The tables stay, possibly empty."""
    from .predict import ENTRY_TABLES, RAW_CAR_TABLES, _is_sim

    out = dict(model)
    for name in (*ENTRY_TABLES, *(RAW_CAR_TABLES[t] for t in ENTRY_TABLES)):
        if name in out:
            out[name] = [r for r in out[name] or [] if _is_sim(r)]
    return out


def _fitted_cars(model: dict[str, Any]) -> list[str]:
    return sorted({str(b["key"]["car"]) for b in model.get("K_buckets") or []})


def coverage(
    model: dict[str, Any],
    notes: dict[tuple, str],
    conditions: tuple[str, ...] = SIM_CONDITIONS,
) -> list[dict[str, Any]]:
    """``entry_coverage``: the cells the simulation answers and those it
    does not. The cells are every track with a simulated row or a note,
    each car the calculators offer, each fitted car, each raw car
    ``car_aliases`` names and each car with a note, and each condition. A row gives, for each lookup, ``sim`` or
    ``none``, and a cell without a prediction (:func:`.predict.has_prediction`)
    carries the reason."""
    from ..tire_etl.layouts import VENUES
    from .predict import fitted_car, has_prediction, offered

    layout_of = {str(v.venue_id): str(v.default_layout) for v in VENUES.values()}
    tracks, cars = offered(model)
    noted = [k for k in notes if len(k) >= 2]
    tracks = sorted(set(tracks) | {k[0] for k in noted if k[0]})
    aliases = model.get("car_aliases") or {}
    cars = sorted(set(cars) | set(_fitted_cars(model)) | set(aliases) | {k[1] for k in noted})
    pooled = {c: sorted(r for r, f in aliases.items() if f == c) for c in cars}
    rows = []
    for track in tracks:
        for car in cars:
            for cond in CONDITIONS:
                row: dict[str, Any] = {
                    "track_canonical": track,
                    "layout_id": layout_of.get(track),
                    "car": car,
                    "condition": cond,
                    **{k: answer(model, k, track, car, cond) for k in LOOKUPS},
                }
                if not has_prediction(model, track, car, cond):
                    if pooled.get(car) and fitted_car(model, car) == car:
                        why = (
                            "a pooled car: the simulation answers its raw cars "
                            f"({', '.join(pooled[car])})"
                        )
                    elif cond not in conditions:
                        why = f"{cond}: not simulated by the policy (SIM_CONDITIONS)"
                    else:
                        why = (
                            notes.get((track, car, cond))
                            or notes.get((track, car))
                            or notes.get(("", car))
                            or "no simulated laps for the car at this track"
                        )
                    row["reason"] = why
                rows.append(row)
    return rows


def place_simulated(
    model: dict[str, Any],
    exports_dir: Path | None = None,
    *,
    conditions: tuple[str, ...] | None = None,
) -> dict[str, Any]:
    """``model`` as it ships: the simulated entries of the committed export
    placed (module docstring), the logged entries taken out
    (:func:`ship_entries`), ``simulation`` and ``entry_coverage`` added. A
    model with no export to read, or in the sensor's frame, comes back with
    no entry and ``simulation.placed`` false and why."""
    from .heat_frame import TYRES, frame_of
    from .lapsim import served as srv
    from .lapsim import sim_export as sx
    from .lapsim.holdout import shares_of
    from .lapsim.pressure import SimSource

    conditions = SIM_CONDITIONS if conditions is None else tuple(conditions)
    out = dict(model)
    if frame_of(model) != TYRES:
        out = ship_entries(model)
        out["simulation"] = {
            "placed": False,
            "why": "the model's heat is in the sensor's frame: a simulated lap meets it only "
            "through a frame factor, which is not served (#376)",
        }
        return out
    exports, index = sx.load_exports(exports_dir or sx.default_exports())
    if not exports:
        out = ship_entries(model)
        out["simulation"] = {"placed": False, "why": "no committed export of simulated laps"}
        return out
    shares = shares_of(model)
    notes: dict[tuple, str] = {}
    for n in index.get("notes") or []:
        if not n.get("made") and n.get("car"):
            notes[("", str(n["car"]))] = str(n.get("why") or "not made")
    served_cells = []
    ones = np.ones(4)
    for exp in sorted(exports, key=lambda e: (e.raw_car, e.layout_id)):
        track = track_of(exp.layout_id)
        raw = exp.raw_car
        if track is None or not raw:
            continue
        if raw not in shares:
            notes[(track, raw)] = "the pressure model has no fitted car for it"
            continue
        use = float(exp.fed.get("use", float("nan")))
        if not np.isfinite(use):
            notes[(track, raw)] = "no fed use"
            continue
        src = SimSource.of(exp, shares[raw])
        wet = (exp.fed.get("wet") or {}).get("use")
        out, why = srv.serve_cell(
            out,
            src,
            ones,
            track,
            raw,
            use,
            conditions,
            srv.SHIPPING,
            wet_use=None if wet is None else float(wet),
        )
        for cond, how in why.items():
            if how != srv.SIM:
                notes[(track, raw, cond)] = how
        served_cells.append(
            {
                "track_canonical": track,
                "layout_id": exp.layout_id,
                "car": raw,
                **why,
                # the conditions whose out-lap is driven at an out-lap use (#377)
                "out_lap_use": {cond: float(use) for cond, (use, _b) in exp.warm_up.items()},
            }
        )
    out = ship_entries(out)
    rows = coverage(out, notes, conditions)
    out["simulation"] = {
        "placed": True,
        "export": index.get("made") or {},
        "conditions": list(conditions),
        "rules": asdict(srv.SHIPPING),
        "cells": served_cells,
        "attribution": sx.ATTRIBUTION,
    }
    out["entry_coverage"] = rows
    return out
