"""Place simulated rows with curve support in the exact car, track and condition. Keep logged out-lap
entries where available. The shipped model and the holdout arm share this placement logic.
"""

from __future__ import annotations

import math
from dataclasses import dataclass, replace
from typing import Any

import numpy as np

from . import pressure as pr

OUTLAP_CHAIN = "chain"
OUTLAP_SIM = "sim"
ROWS_POOLED = "pooled"
ROWS_RAW = "raw"
LAP_FED = "fed"
LAP_CHAIN = "chain"

SIM = "sim"
LOGGED = "logged"
_TABLES = (
    "g2_typ_by_track_car_cond",
    "lap_time_typ_by_track_car_cond",
    "outlap_typ_by_track_car_cond",
)


@dataclass(frozen=True)
class ServeRules:
    """How a simulated entry is read and placed (module docstring)."""

    outlap: str = OUTLAP_CHAIN
    rows: str = ROWS_POOLED
    wet_lap_time: str = LAP_FED
    digits: int | None = None


COMMITTEE = ServeRules()
SHIPPING = ServeRules(outlap=OUTLAP_SIM, rows=ROWS_RAW, wet_lap_time=LAP_CHAIN, digits=7)
RULES = {
    "committee": COMMITTEE,
    "sim_outlap": replace(COMMITTEE, outlap=OUTLAP_SIM),
    "raw_rows": replace(COMMITTEE, outlap=OUTLAP_SIM, rows=ROWS_RAW),
    "shipping_unrounded": replace(SHIPPING, digits=None),
    "shipping": SHIPPING,
}


def as_served(src: pr.SimSource, fed_use: float, rules: ServeRules) -> tuple[pr.SimSource, float]:
    """``(src, fed_use)`` as ``rules`` read them: to the export's digits
    (idempotent: a committed export comes back as it is)."""
    if rules.digits is None or src.share is None:
        return src, fed_use
    from .export import sig

    return pr.SimSource.of(src.export.rounded(rules.digits), src.share), sig(fed_use, rules.digits)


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
    model: dict[str, Any],
    track: str,
    raw_car: str,
    condition: str,
    fed_use: float,
    rules: ServeRules,
) -> tuple[pr.Entry | None, bool]:
    """The simulated entry of (track, ``raw_car``, condition) and whether the model's own lap-time row
    is kept (the wet under ``wet_lap_time="chain"``): ``(entry, keep_lap_row)``.
    """
    if condition == "dry" or rules.wet_lap_time == LAP_FED:
        return src.entry(factor, use=fed_use), False
    lap = logged_lap_time(model, track, raw_car, condition)
    if lap is None:
        return None, False
    return src.entry(factor, lap_time_s=lap), True


def logged_lap_time(
    model: dict[str, Any], track: str, raw_car: str, condition: str
) -> float | None:
    """The model's logged typical lap time of the cell at exactly
    ``condition`` (the raw car's own row, else its pooled car's), or None."""
    from ..predict import LOGGED, _answering_rows, row_provenance

    rows, step = _answering_rows(
        model, "lap_time_typ_by_track_car_cond", track, raw_car, condition, global_step=False
    )
    if step != "exact" or not rows or row_provenance(rows) != LOGGED:
        return None
    lap = float(rows[0]["lap_time_typ_s"])
    return lap if math.isfinite(lap) else None


def _key(row: dict, track: str, car: str, condition: str) -> bool:
    return bool(
        row["track_canonical"] == track and row["car"] == car and row["condition"] == condition
    )


def logged_outlap(model: dict[str, Any], track: str, raw_car: str, condition: str) -> bool:
    from ..predict import _AVERAGED_STEPS, LOGGED, _answering_rows, row_provenance

    rows, step = _answering_rows(
        model, "outlap_typ_by_track_car_cond", track, raw_car, condition, global_step=False
    )
    return bool(rows) and step not in _AVERAGED_STEPS and row_provenance(rows) == LOGGED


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
    keep_lap_row: bool = False,
    support: dict[str, float] | None = None,
) -> dict[str, Any]:
    """``model`` with the simulated ``entry`` served at (track, ``raw_car``, condition) under
    ``rules``: a shallow copy in which only that cell's rows differ (module docstring).
    """
    car = pooled_as(model, raw_car)
    keep_out = logged_outlap(model, track, raw_car, condition) or rules.outlap == OUTLAP_CHAIN
    skip = {
        "lap_time_typ_by_track_car_cond": keep_lap_row,
        "outlap_typ_by_track_car_cond": keep_out,
    }
    if rules.rows == ROWS_POOLED:
        placed = pr.place(model, track, car, condition, entry)
        if keep_lap_row or keep_out:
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
) -> tuple[dict[str, Any], dict[str, str]]:
    how: dict[str, str] = {}
    out = model
    src, fed_use = as_served(src, fed_use, rules)
    for cond in sorted(dict.fromkeys(conditions), key=lambda c: c != "dry"):
        entry, keep = sim_entry(src, factor, out, track, raw_car, cond, fed_use, rules)
        if entry is None:
            how[cond] = f"no logged {cond} lap time at the cell: its logged answer stands"
            continue
        out = serve(
            out,
            track,
            raw_car,
            cond,
            entry,
            rules,
            keep_lap_row=keep,
            support=support_of(src, cond),
        )
        how[cond] = SIM
    return out, how
