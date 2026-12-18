"""A simulated entry as the calculators are served it (the cutover, #208's
adoption).

The standing holdout scores what ships, so the rows a retrain writes into
``tire_model.json`` and the holdout's ``served`` arm are made by the same
two functions here: :func:`sim_entry` reads a pace table's export
(:class:`~.pressure.SimSource`) at the cell's lap time, and :func:`serve`
places it in the model it is served from.

What is served at a (track, car, condition) the simulation covers:

- **the flying laps' heat and its curve** are the table's: the knots, and
  the heat read log-log at the row's lap time (in the tyres' frame, with
  no factor, #376);
- **the typical lap time** is, in the dry, the table's lap at the raw
  car's fed use (:func:`~.car_gate.fed_use`); in the wet the table's lap
  at its *wet fed use* (:func:`~.pressure_gate.fed_uses`: the use of a wet
  session's median flying lap, a lower use of the same car on the same
  track), so a wet cell is the wet car run on the track and needs no
  logged wet lap (:attr:`ServeRules.wet_lap_time`; the committee read the
  dry fed use in every condition);
- **the out-lap** is the simulated one in every simulated cell, the part
  from the pit exit's join to the line driven at the cell's *out-lap use*
  (:mod:`.outlap`, #377: read from the raw car's logged out-laps, the
  layout's own where it has them there, by condition), or at the flying lap's use where the
  export has no out-lap use for the condition. Until #377 it was the
  cell's own logged out-lap where the model had one, else, by
  :attr:`ServeRules.outlap`, the model's
  fallback chain (``"chain"``, the committee's ``table_logout``) or the
  simulated out-lap (``"sim"``);
- **the rows** of a raw car pooled under another (the FJ's KK-SII, KK-F,
  KK-F-V2; #383) go in its own ``*_raw_car_*`` tables, a car pooled under
  no other name (the Inferno 86) in the pooled ones, **beside** the logged
  rows (``"raw"``; schema §9: a simulated row answers only its own exact
  condition, so every answer the simulation does not give stays the logged
  one); or, as the committee placed them, in place of the pooled row with
  the cell's raw rows taken out (``"pooled"``).

Every row the simulation writes carries ``source: "sim"`` (a logged row
has none, or ``"logged"``) and a simulated curve its ``support``: the lap
times of the car's logged range of use (``use_max`` and ``use_min``; the
wet laps' slow end for a wet row), which the calculators flag a
target outside of. Neither moves a number.

:class:`ServeRules` holds each rule apart, so that the arm can be moved
from the committee's rules to the shipping ones one rule at a time and
each step read on the holdout.
"""

from __future__ import annotations

import math
from dataclasses import dataclass, replace
from typing import Any

import numpy as np

from . import pressure as pr

OUTLAP_CHAIN = "chain"
OUTLAP_ALWAYS = "always"
OUT_FLYING = "flying"
OUT_WARM_UP = "warm_up"
OUTLAP_SIM = "sim"
ROWS_POOLED = "pooled"
ROWS_RAW = "raw"
LAP_FED = "fed"
LAP_WET_FED = "wet_fed"

SIM = "sim"
LOGGED = "logged"
#: The three entry tables and their raw-car siblings (#383).
_TABLES = (
    "g2_typ_by_track_car_cond",
    "lap_time_typ_by_track_car_cond",
    "outlap_typ_by_track_car_cond",
)


@dataclass(frozen=True)
class ServeRules:
    """How a simulated entry is read and placed (module docstring)."""

    #: The out-lap of a simulated cell: the model's own chain (``"chain"``,
    #: no simulated out-lap), the simulated one only where the chain
    #: reaches no logged out-lap of the car (``"sim"``, what shipped until
    #: #377), or the simulated one in every simulated cell (``"always"``).
    outlap: str = OUTLAP_CHAIN
    #: The use the simulated out-lap is driven at: the flying lap's
    #: (``"flying"``) or the cell's out-lap use where the export has one
    #: (``"warm_up"``, #377, :mod:`.outlap`).
    outlap_use: str = OUT_FLYING
    rows: str = ROWS_POOLED
    #: The use a wet entry is read at: the dry fed use (``"fed"``, the
    #: committee's) or the raw car's wet fed use (``"wet_fed"``, what ships).
    wet_lap_time: str = LAP_FED
    #: The table's numbers (and the fed use) to this many significant
    #: digits, as the committed export holds them; None: as driven.
    digits: int | None = None


#: The committee's arm (simfix's ``table_logout``): the table's heat, curve
#: and lap time at the fed use in every condition, in the pooled row, the
#: model's own out-lap chain.
COMMITTEE = ServeRules()
#: What ships: the export's numbers as committed (7 significant digits).
SHIPPING = ServeRules(
    outlap=OUTLAP_ALWAYS,
    outlap_use=OUT_WARM_UP,
    rows=ROWS_RAW,
    wet_lap_time=LAP_WET_FED,
    digits=7,
)
#: By name (``check-pressure-holdout --served-rules``); the steps between
#: the two, one rule each, are named after what they add, and
#: ``shipping_unrounded`` is what ships with the table as driven.
#: ``logged_outlap`` and ``flying_outlap`` are what ships but for the
#: out-lap, the two it is held against (#377's gate): the logged out-lap
#: wherever the chain reaches one of the car's (what shipped before), and
#: the simulated out-lap in every cell but driven at the flying lap's use.
RULES = {
    "committee": COMMITTEE,
    "sim_outlap": replace(COMMITTEE, outlap=OUTLAP_SIM),
    "raw_rows": replace(COMMITTEE, outlap=OUTLAP_SIM, rows=ROWS_RAW),
    "logged_outlap": replace(SHIPPING, outlap=OUTLAP_SIM, outlap_use=OUT_FLYING),
    "flying_outlap": replace(SHIPPING, outlap_use=OUT_FLYING),
    "shipping_unrounded": replace(SHIPPING, digits=None),
    "shipping": SHIPPING,
}


def as_served(
    src: pr.SimSource, fed_use: float, rules: ServeRules, wet_use: float | None = None
) -> tuple[pr.SimSource, float, float | None]:
    """``(src, fed_use, wet_use)`` as ``rules`` read them: to the export's
    digits (idempotent: a committed export comes back as it is)."""
    if rules.digits is None or src.share is None:
        return src, fed_use, wet_use
    from .export import sig

    return (
        pr.SimSource.of(src.export.rounded(rules.digits), src.share),
        sig(fed_use, rules.digits),
        None if wet_use is None else sig(wet_use, rules.digits),
    )


def _raw_table(name: str) -> str:
    from ..predict import RAW_CAR_TABLES

    return RAW_CAR_TABLES[name]


def pooled_as(model: dict[str, Any], raw_car: str) -> str:
    """The car ``raw_car``'s constants and pooled entries are fitted as."""
    return str((model.get("car_aliases") or {}).get(raw_car, raw_car))


def support_of(src: pr.SimSource, condition: str) -> dict[str, float]:
    """The lap times of the export's logged range of use: ``lap_time_min_s``
    at ``use_max``, ``lap_time_max_s`` at the slow end (the dry laps' for a
    dry row, the wet laps' as well for a wet one); empty without a
    range."""
    sup = src.export.support or {}
    hi = sup.get("use_max")
    lo = sup.get("use_min") if condition != "dry" else sup.get("use_min_dry", sup.get("use_min"))
    if hi is None or lo is None:
        return {}
    fast, slow = src.export.lap_time_at(float(hi)), src.export.lap_time_at(float(lo))
    if not (math.isfinite(fast) and math.isfinite(slow)):
        return {}
    return {"lap_time_min_s": float(fast), "lap_time_max_s": float(slow)}


def sim_entry(
    src: pr.SimSource,
    factor: np.ndarray,
    condition: str,
    fed_use: float,
    rules: ServeRules,
    wet_use: float | None = None,
) -> tuple[pr.Entry | None, str]:
    """The simulated entry of a cell in ``condition``, or None and why
    not: ``(entry, why)``. Its lap, its heat and its curve are the table's
    at the use the condition is fed: in the dry the raw car's fed use; in
    the wet its wet fed use (``wet_use``; under the committee's ``"fed"``
    the dry fed use again). The wet is the same car at a lower use on the
    same track (gate D2: no wet term), so the wet car's lap needs no
    logged wet lap time. There is no entry where the raw car has no wet
    fed use (no raw car of its model has a wet session), or the table has
    no lap of the use (it lies outside the knots). The entry's out-lap is
    driven at the condition's out-lap use under ``outlap_use="warm_up"``
    (:meth:`~.pressure.SimSource.entry`)."""
    use: float | None = fed_use
    if condition != "dry" and rules.wet_lap_time == LAP_WET_FED:
        use = wet_use
    if use is None or not math.isfinite(use):
        return (
            None,
            f"no {condition} fed use: no raw car of the car model has a {condition} session",
        )
    warm = condition if rules.outlap_use == OUT_WARM_UP else None
    entry = src.entry(factor, use=use, warm_up=warm)
    if entry is None:
        return None, f"the {condition} fed use ({use:.3f}) is outside the pace table's knots"
    return entry, SIM


def _key(row: dict, track: str, car: str, condition: str) -> bool:
    return bool(
        row["track_canonical"] == track and row["car"] == car and row["condition"] == condition
    )


def logged_outlap(model: dict[str, Any], track: str, raw_car: str, condition: str) -> bool:
    """Does the model's chain answer the cell's out-lap with a logged row
    of the car's own (the raw car's or the car it is pooled as, at this
    condition or the next on the condition chain), rather than a track or
    global average, a simulated row or nothing?"""
    from ..entry_chain import AVERAGED_STEPS, answering_rows, row_provenance
    from ..predict import LOGGED

    rows, step = answering_rows(
        model, "outlap_typ_by_track_car_cond", track, raw_car, condition, global_step=False
    )
    return bool(rows) and step not in AVERAGED_STEPS and row_provenance(rows) == LOGGED


def _marked(row: dict[str, Any], support: dict[str, float] | None) -> dict[str, Any]:
    """A row the simulation wrote: ``source: "sim"``, and on a curve
    ``method: "sim"`` with its ``support``."""
    row = {**row, "source": SIM}
    curve = row.get("g2_vs_lap_time")
    if isinstance(curve, dict):
        row["g2_vs_lap_time"] = {
            **curve,
            "method": SIM,
            **({"support": dict(support)} if support else {}),
        }
    return row


def _sorted(rows: list[dict[str, Any]]) -> list[dict[str, Any]]:
    return sorted(rows, key=lambda r: (r["track_canonical"], r["car"], r["condition"]))


def serve(
    model: dict[str, Any],
    track: str,
    raw_car: str,
    condition: str,
    entry: pr.Entry,
    rules: ServeRules,
    *,
    support: dict[str, float] | None = None,
) -> dict[str, Any]:
    """``model`` with the simulated ``entry`` served at (track, ``raw_car``,
    condition) under ``rules``: a shallow copy in which only that cell's
    rows differ (module docstring). ``support`` goes on the simulated
    curve.

    Under ``rows="raw"`` (what ships) the simulated rows are added **beside**
    the logged ones, never in their place (schema §9): the raw car's own
    tables for a raw car pooled under another, else the car's; a simulated
    row already at the cell is replaced. The calculators' chain reads a
    simulated row only at its own exact condition, so every other answer
    stays the logged one. The committee's ``rows="pooled"`` puts the entry
    in place of the pooled row, with the cell's raw rows taken out."""
    car = pooled_as(model, raw_car)
    keep_out = rules.outlap == OUTLAP_CHAIN or (
        rules.outlap == OUTLAP_SIM and logged_outlap(model, track, raw_car, condition)
    )
    skip = {"outlap_typ_by_track_car_cond": keep_out}
    if rules.rows == ROWS_POOLED:
        placed = pr.place(model, track, car, condition, entry)
        if keep_out:
            for t in _TABLES:
                if skip.get(t):
                    for name in (t, _raw_table(t)):
                        if name in model or name in placed:
                            placed[name] = list(model.get(name) or [])
        for t in _TABLES:
            if not skip.get(t):
                placed[t] = [
                    _marked(r, support) if _key(r, track, car, condition) else r
                    for r in placed.get(t) or []
                ]
        return placed
    who = raw_car
    names = {t: (_raw_table(t) if car != raw_car else t) for t in _TABLES}
    new = pr.place({t: [] for t in _TABLES}, track, who, condition, entry, raw=False)
    placed = dict(model)
    for t in _TABLES:
        if skip.get(t):
            continue
        kept = [
            r
            for r in model.get(names[t]) or []
            if not (_key(r, track, who, condition) and r.get("source") == SIM)
        ]
        placed[names[t]] = _sorted(kept + [_marked(r, support) for r in new[t]])
    return placed


def serve_cell(
    model: dict[str, Any],
    src: pr.SimSource,
    factor: np.ndarray,
    track: str,
    raw_car: str,
    fed_use: float,
    conditions: tuple[str, ...],
    rules: ServeRules,
    *,
    wet_use: float | None = None,
) -> tuple[dict[str, Any], dict[str, str]]:
    """``model`` with (track, ``raw_car``) served in each of ``conditions``
    from one table, the dry at ``fed_use`` and the wet at ``wet_use``
    (:func:`sim_entry`; what ships, and so what the holdout's ``served``
    arm places): ``(model, how)``, ``how`` saying per condition ``sim`` or
    why the cell has no simulated entry there."""
    how: dict[str, str] = {}
    out = model
    src, fed_use, wet_use = as_served(src, fed_use, rules, wet_use)
    for cond in sorted(dict.fromkeys(conditions), key=lambda c: c != "dry"):
        entry, why = sim_entry(src, factor, cond, fed_use, rules, wet_use)
        if entry is not None:
            out = serve(out, track, raw_car, cond, entry, rules, support=support_of(src, cond))
        how[cond] = why
    return out, how
