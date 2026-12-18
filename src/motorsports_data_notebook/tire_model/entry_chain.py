"""The lookup chain the calculators read entries through before #547,
kept for the research harness only.

Until the calculators went all in on the simulation (#547) an entry
(the typical heat, lap time, out-lap and pace curve of a track, car and
condition) was answered by a chain: the raw car's own row before the
pooled car's, a simulated row only at its exact condition, then the
condition fallbacks (wet → dry), then averages of the logged rows at the
track or everywhere. The predictors (:mod:`.predict`, the web app and
the C# app) now read the simulated row of the exact cell and nothing
else; nothing shipped reads this module.

It stays because the gates of the lap simulation score entries placed
in a fold's model as that chain read them (gate F's ``fallback`` arm
measures the chain itself, :func:`.lapsim.pressure.without_entry`), and a
fold's model holds the logged rows its fit made (:func:`.validate._fit_fold`).
``validate._calculator_lap_inputs`` and :func:`.lapsim.pressure.recommend`
read through it.
"""

from __future__ import annotations

from typing import Any, Iterable

from .predict import (
    LOGGED,
    RAW_CAR_TABLES,
    SIM,
    _condition_chain,
    _corner_value,
    fitted_car,
    pace_scale,
)


def entry_row(
    model: dict[str, Any],
    table: str,
    track: str,
    car: str,
    condition: str,
    *,
    exact: bool = True,
) -> dict[str, Any] | None:
    """The row of entry table ``table`` that answers (track, car,
    condition): a raw car's own row (:data:`RAW_CAR_TABLES`) where it has
    one, else the fitted car's. ``car`` may be either name; an artifact
    without raw-car tables reads the fitted car's row, as before.

    A simulated row sits beside the logged one and answers only its own
    exact condition (schema §9), chosen by its ``source`` (absent:
    logged), never by its place in the table. At the ``exact`` step the
    order is raw sim, raw logged, pooled sim, pooled logged; at any other
    step (a condition fallback) only logged rows count, the raw car's
    before the pooled car's."""
    fit = fitted_car(model, car)
    names = [(RAW_CAR_TABLES[table], car)] if fit != car else []
    kinds = (SIM, LOGGED) if exact else (LOGGED,)
    for name, who in names + [(table, fit)]:
        rows: list[dict[str, Any]] = [
            r
            for r in model.get(name) or []
            if r["track_canonical"] == track and r["car"] == who and r["condition"] == condition
        ]
        for kind in kinds:
            for r in rows:
                if (SIM if _is_sim(r) else LOGGED) == kind:
                    return r
    return None


def entry_rows_at_track(
    model: dict[str, Any], table: str, track: str, car: str
) -> list[dict[str, Any]]:
    """Every condition's logged row of ``table`` at ``track`` for the car
    whose entries answer there: the raw car's own where it has any, else
    the fitted car's (the ``track_car_pooled`` fallback; an average, so a
    simulated row is not counted, :func:`_logged`)."""
    fit = fitted_car(model, car)
    if fit != car:
        own = _logged(
            r
            for r in model.get(RAW_CAR_TABLES[table]) or []
            if r["track_canonical"] == track and r["car"] == car
        )
        if own:
            return own
    return _logged(
        r for r in model.get(table) or [] if r["track_canonical"] == track and r["car"] == fit
    )


def _is_sim(row: dict[str, Any]) -> bool:
    return str(row.get("source") or LOGGED) == SIM


def _logged(rows: Iterable[dict[str, Any]]) -> list[dict[str, Any]]:
    """The logged rows of ``rows``: what an averaged fallback step reads
    (the lead's ruling of 2026-11-27), so that a car with no simulated
    entry of its own reads what it read before the simulated rows came."""
    return [r for r in rows if not _is_sim(r)]


def answering_rows(
    model: dict[str, Any], table: str, track: str, car: str, condition: str, *, global_step: bool
) -> tuple[list[dict[str, Any]], str]:
    """The rows of entry table ``table`` that answer (track, car,
    condition), and the step that found them: one row by the condition
    chain (``exact``, ``fallback(<cond>)``; a raw car's own first, and a
    simulated row only at the exact step, :func:`entry_row`), else every
    condition's row at the track for the
    car (``track_car_pooled``), else the pooled rows at the track
    (``track_pooled``), else, with ``global_step``, every pooled row
    (``global``; none: ``global`` with no rows). The averaged steps read
    logged rows only, and a step the filter leaves empty is skipped. Every
    lookup walks this one chain, and a prediction's provenance is read from
    the rows it found."""
    for cond in _condition_chain(condition):
        r = entry_row(model, table, track, car, cond, exact=cond == condition)
        if r is not None:
            return [r], "exact" if cond == condition else f"fallback({cond})"
    same_tc = entry_rows_at_track(model, table, track, car)
    if same_tc:
        return same_tc, "track_car_pooled"
    rows = _logged(model.get(table) or [])
    same_t = [r for r in rows if r["track_canonical"] == track]
    if same_t:
        return same_t, "track_pooled"
    return (rows if global_step else []), "global"


#: The steps of :func:`answering_rows` that answer with an average of rows.
AVERAGED_STEPS = ("track_car_pooled", "track_pooled", "global")


def row_provenance(rows: Iterable[dict[str, Any]]) -> str:
    """``sim`` if any of ``rows`` is simulated (``source``), else ``logged``."""
    return SIM if any(_is_sim(r) for r in rows) else LOGGED


def lookup_g2(
    model: dict[str, Any], track: str, car: str, condition: str, corner: str | None = None
) -> tuple[float, int, str]:
    """Return (g2_typ, n_laps_used, source) — the corner's ``q_typ_by_corner``
    value on a schema-v5 artifact when ``corner`` is given.

    Fallback walks the condition chain (wet → dry), then (track, car) pooled
    across conditions, then (track), then global (:func:`answering_rows`). A
    raw car (``car_aliases``) reads its own entry before the pooled car's at
    each of the first two steps (:func:`entry_row`); the track and global
    steps average the pooled rows.
    """
    rows, tag = answering_rows(
        model, "g2_typ_by_track_car_cond", track, car, condition, global_step=True
    )
    if not rows:
        return 0.7, 0, "global"
    vals = [_corner_value(r, "q_typ_by_corner", "g2_typ", corner) for r in rows]
    if tag not in AVERAGED_STEPS:
        return vals[0], int(rows[0]["n_laps_used"]), tag
    n = 0 if tag == "global" else sum(int(r["n_laps_used"]) for r in rows)
    return float(sum(vals) / len(vals)), n, tag


def lookup_g2_pace_curve(
    model: dict[str, Any], track: str, car: str, condition: str
) -> dict[str, Any] | None:
    """The bucket's simulated-lap ``g2_vs_lap_time`` curve, via the condition
    chain: the curve of the row :func:`lookup_g2` reads (a raw car's own
    where it has an entry there)."""
    for cond in _condition_chain(condition):
        r = entry_row(model, "g2_typ_by_track_car_cond", track, car, cond, exact=cond == condition)
        if r is not None:
            curve = r.get("g2_vs_lap_time")
            return curve if isinstance(curve, dict) else None
    return None


def g2_pace_scale(
    model: dict[str, Any],
    track: str,
    car: str,
    condition: str,
    lap_time_typ_s: float,
    target_lap_time_s: float,
    corner: str | None = None,
) -> tuple[float, str]:
    """Multiplier on the typical heat input for a target lap time, along
    the curve of the row :func:`lookup_g2` reads (:func:`.predict.pace_scale`):
    ``(scale, source)``."""
    curve = lookup_g2_pace_curve(model, track, car, condition)
    return pace_scale(model, curve, lap_time_typ_s, target_lap_time_s, corner)


def lookup_outlap(
    model: dict[str, Any], track: str, car: str, condition: str, corner: str | None = None
) -> tuple[float, float, int, str] | None:
    """Typical out-lap ``(moving_s, g2, n, source)`` for the bucket, walking
    the condition chain, then (track, car) pooled, then (track) pooled.
    ``None`` when the artifact has no out-lap table or no data for the
    track (the out-lap is then treated as zero-length). A raw car reads
    its own out-lap first, as :func:`lookup_g2` does."""
    rows, tag = answering_rows(
        model, "outlap_typ_by_track_car_cond", track, car, condition, global_step=False
    )
    if not rows:
        return None
    if tag not in AVERAGED_STEPS:
        r = rows[0]
        return (
            float(r["outlap_moving_s"]),
            _corner_value(r, "outlap_q_by_corner", "outlap_g2", corner),
            int(r["n_laps_used"]),
            tag,
        )
    n = sum(int(r["n_laps_used"]) for r in rows)
    return (
        float(sum(r["outlap_moving_s"] for r in rows) / len(rows)),
        float(
            sum(_corner_value(r, "outlap_q_by_corner", "outlap_g2", corner) for r in rows)
            / len(rows)
        ),
        n,
        tag,
    )


def lookup_lap_time(
    model: dict[str, Any], track: str, car: str, condition: str
) -> tuple[float, int, str]:
    """Typical lap time ``(seconds, n, source)``, by the chain of
    :func:`lookup_g2` (a raw car's own entry first); 90 s where nothing
    answers."""
    rows, tag = answering_rows(
        model, "lap_time_typ_by_track_car_cond", track, car, condition, global_step=False
    )
    if not rows:
        return 90.0, 0, "global"
    if tag not in AVERAGED_STEPS:
        return float(rows[0]["lap_time_typ_s"]), int(rows[0]["n_laps_used"]), tag
    vals = [r["lap_time_typ_s"] for r in rows]
    n = sum(int(r["n_laps_used"]) for r in rows)
    return float(sum(vals) / len(vals)), n, tag
