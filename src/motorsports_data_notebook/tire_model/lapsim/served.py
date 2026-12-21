"""Place the simulated entry and curve support for the exact car, track and condition.

The shipping artifact and the holdout share this placement logic. Dry and wet lap times
come from their respective fed uses; the out-lap is driven at the condition's out-lap use
where available, otherwise at flying use. Aliased cars get their own raw-car tables.
Fold fits retain their logged rows for research gates. The schema 6 artifact ships
only simulated rows, selected through predict.cell_row.
"""

from __future__ import annotations

import math
from dataclasses import dataclass, replace
from typing import Any

import numpy as np

from . import pressure as pr

OUTLAP_ALWAYS = "always"
OUT_FLYING = "flying"
OUT_WARM_UP = "warm_up"
ROWS_RAW = "raw"
LAP_WET_FED = "wet_fed"

SIM = "sim"
LOGGED = "logged"
_TABLES = (
    "g2_typ_by_track_car_cond",
    "lap_time_typ_by_track_car_cond",
    "outlap_typ_by_track_car_cond",
)


@dataclass(frozen=True)
class ServeRules:
    """How a simulated entry is read and placed (module docstring).

    ``outlap``, ``rows`` and ``wet_lap_time`` each have one value left,
    the shipping one, kept so that the shipped model's record of its rules
    (``simulation.rules``) stays as it was; another value is refused."""

    #: The out-lap of a simulated cell: the simulated one in every simulated
    #: cell (``"always"``, #377).
    outlap: str = OUTLAP_ALWAYS
    #: The use the simulated out-lap is driven at: the flying lap's
    #: (``"flying"``) or the cell's out-lap use where the export has one
    #: (``"warm_up"``, #377, :mod:`.outlap`).
    outlap_use: str = OUT_WARM_UP
    #: The simulated rows go beside the logged ones, in the raw car's own
    #: tables for a raw car pooled under another (``"raw"``).
    rows: str = ROWS_RAW
    #: The use a wet entry is read at: the raw car's wet fed use
    #: (``"wet_fed"``).
    wet_lap_time: str = LAP_WET_FED
    #: The table's numbers (and the fed use) to this many significant
    #: digits, as the committed export holds them; None: as driven.
    digits: int | None = 7

    def __post_init__(self) -> None:
        retired = {
            "outlap": (self.outlap, OUTLAP_ALWAYS),
            "rows": (self.rows, ROWS_RAW),
            "wet_lap_time": (self.wet_lap_time, LAP_WET_FED),
        }
        for name, (got, only) in retired.items():
            if got != only:
                raise ValueError(
                    f"ServeRules.{name} is {only!r} only: {got!r} left the entry to the logged "
                    "fallback chain, retired with it (#547)"
                )
        if self.outlap_use not in (OUT_FLYING, OUT_WARM_UP):
            raise ValueError(f"ServeRules.outlap_use is {OUT_FLYING!r} or {OUT_WARM_UP!r}")


#: What ships: the export's numbers as committed (7 significant digits).
SHIPPING = ServeRules(
    outlap=OUTLAP_ALWAYS,
    outlap_use=OUT_WARM_UP,
    rows=ROWS_RAW,
    wet_lap_time=LAP_WET_FED,
    digits=7,
)
#: By name: what ships, what ships with the table as driven
#: (``shipping_unrounded``), and what ships but with the simulated out-lap
#: driven at the flying lap's use (``flying_outlap``, #377's gate).
RULES = {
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
    the wet its wet fed use (``wet_use``). The wet is the same car at a lower use on the
    same track (gate D2: no wet term), so the wet car's lap needs no
    logged wet lap time. There is no entry where the raw car has no wet
    fed use (no raw car of its model has a wet session), or the table has
    no lap of the use (it lies outside the knots). The entry's out-lap is
    driven at the condition's out-lap use under ``outlap_use="warm_up"``
    (:meth:`~.pressure.SimSource.entry`)."""
    use = fed_use if condition == "dry" else wet_use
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


def _marked(row: dict[str, Any], support: dict[str, float] | None) -> dict[str, Any]:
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

    The simulated rows are added **beside** the logged ones, never in their
    place (schema §9): the raw car's own tables for a raw car pooled under
    another, else the car's; a simulated row already at the cell is
    replaced. The calculators read the simulated row of the exact cell and
    nothing else (#547, :func:`~..predict.cell_row`)."""
    car = pooled_as(model, raw_car)
    who = raw_car
    names = {t: (_raw_table(t) if car != raw_car else t) for t in _TABLES}
    new = pr.place({t: [] for t in _TABLES}, track, who, condition, entry, raw=False)
    placed = dict(model)
    for t in _TABLES:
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
