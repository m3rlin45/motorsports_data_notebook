"""The out-lap use (#377): how hard a car is driven on its out-lap.

The pace table drives each knot's out-lap, the part from the pit exit's
join to the line, at the knot's own use (:mod:`.pace`), so a simulated
entry's out-lap was the flying lap's use begun at the join speed. A
logged out-lap is driven below that: the tyres are cold and the driver is
warming them. The **out-lap use** is the use at which the car's simulated
part from the join to the line takes as long as the logged out-lap took
over the same distance:

- **Measured** per logged out-lap from the pit (the dataset's
  ``outlap_from_pit``, :func:`.pit.pit_outlaps`): the time it took over the
  last ``D`` metres before the line it ends on, ``D`` being the track's
  length less the pit exit's join (``meta.pit``), by the distance driven
  (the GPS path). The time before the join is not read: it is the pit
  lane and the exit road, where an out-lap may stand or crawl, and it is
  the track's rolling time in an entry.
- **Solved** with the session's own car (its day's powertrain, shift
  point, gears and air, as :func:`.car_gate.fed_use` solves a flying lap):
  the part is driven at each use of :data:`USES` from the join speed
  (:func:`.pace.out_laps`) and the logged time read log-log between them.
  A part slower than the slowest use's is that use, and one faster than a
  use of 1 is 1: past it the knob is not a use.
- **Read** as the fed use is: a session's is the median over its
  out-laps, a layout's the median over its sessions, per raw car and per
  condition (a wet out-lap is far slower than a dry one). A cell reads the
  raw car's own at the layout where it has out-laps there, else the
  median over its layouts, else its car model's other raw cars'
  (:func:`cell_use`). #377 asked for the raw car's *other* layouts only
  (what is specific to a cell must not come from the cell's own logged
  laps, #375); the out-lap use differs too much between one car's
  layouts for that, and the owner chose the layout's own (#547,
  2026-12-18: ``docs/tire_model.md`` §2.12 has both readings measured).
  The out-laps are still not the entry: the time before the join and the
  heat are the simulation's.

It is a fitted input of the car model, like the fed use: a fold reads it
from the sessions left, on the fold's own tracks and with the fold's car.
"""

from __future__ import annotations

import math
from pathlib import Path

import numpy as np
import pandas as pd

from . import car_gate as cg
from . import pace
from . import pit as pt
from . import solver as sv
from . import track as trk

#: The uses a logged part is read between, evenly in ``ln(use)``. The slow
#: end is half the pace table's: a wet out-lap is driven below any flying
#: lap.
USES = np.exp(np.linspace(math.log(0.2), 0.0, 17))


def sessions(index: pd.DataFrame) -> pd.DataFrame:
    """Per session of the lap index, what the out-lap use is read by:
    ``session_id, car, date, layout_id, condition`` (the raw car; dry and
    wet sessions only)."""
    cols = ["session_id", "car", "date", "layout_id", "condition"]
    own = index.drop_duplicates("session_id")[cols]
    own = own[own["condition"].isin(("dry", "wet"))]
    return own.sort_values("session_id").reset_index(drop=True)


def part_time(lap: pt.OutLap, distance_m: float) -> float:
    """How long the out-lap ``lap`` (``t, x, y, speed`` up to the line it
    ends on) took over its last ``distance_m`` metres, by the distance
    driven; NaN where it is shorter than that."""
    t, x, y, _speed = lap
    path = np.concatenate([[0.0], np.cumsum(np.hypot(np.diff(x), np.diff(y)))])
    at = float(path[-1]) - float(distance_m)
    if not (len(t) > 1 and at > 0.0):
        return float("nan")
    return float(t[-1] - np.interp(at, path, t))


def part_times(
    profile: sv.Profile, car: sv.SolverCar, pit: dict, uses: np.ndarray = USES
) -> np.ndarray | None:
    """The time of the part from the pit exit's join to the line driven
    by ``car`` at each of ``uses`` from the join speed
    (:func:`.pace.out_laps`); None where the track has no join."""
    v = pace.out_laps(profile, car, uses, pit)
    if v is None:
        return None
    part = pace._out_profile(profile, pace._join_node(profile, pit), whole=False)
    return np.array(
        [sv.lap_from_nodes(part, car, v[i], float(u)).lap_time_s for i, u in enumerate(uses)]
    )


def use_of(part_s: float, times: np.ndarray, uses: np.ndarray = USES) -> float:
    """The use at which the part takes ``part_s``: log-log between the
    ``uses`` (rising, their ``times`` falling), the end's own beyond
    either end. NaN for no time."""
    if not (np.isfinite(part_s) and part_s > 0.0):
        return float("nan")
    x, y = np.log(np.asarray(times, float)[::-1]), np.log(np.asarray(uses, float)[::-1])
    return float(np.exp(np.interp(math.log(part_s), x, y)))


def outlap_use(
    who: cg.Who, tracks: dict[str, trk.DrivenLine], root: Path, outs: pd.DataFrame
) -> dict[str, dict]:
    """The out-lap use per raw car, condition and layout (module
    docstring) from the out-laps from the pit of the sessions ``outs``
    (:func:`sessions`, the raw car in ``raw_car``; a fold gives the
    sessions left):
    ``{raw_car: {condition: {layout: {"use", "sessions", "days", "low",
    "high", "laps"}}}}``. A layout whose track has no pit exit, and a
    session none of whose out-laps can be read, give nothing."""
    drive = cg.as_drive(who)
    rows: list[dict] = []
    for layout, grp in outs.groupby("layout_id", sort=True):
        track = tracks.get(str(layout))
        pit = dict((track.meta.get("pit") or {}) if track is not None else {})
        if track is None or not pit.get("n") or pit.get("v_join_ms") is None:
            continue
        profile = cg.profile_of(drive, track)
        distance = float(track.length_m) - float(pit["s_join_m"])
        nums = pt.pit_outlaps(root, str(layout))
        for rec in grp.itertuples(index=False):
            sid = str(rec.session_id)
            row = {"raw_car": str(rec.raw_car), "date": str(rec.date), "session_id": sid}
            laps = pt._outlaps(root, sid, str(layout), nums[sid]) if sid in nums else []
            parts = [p for p in (part_time(lap, distance) for lap in laps) if np.isfinite(p)]
            if not parts:
                continue
            times = part_times(profile, cg._lap_car(drive, row), pit)
            if times is None:
                continue
            rows.append(
                {
                    "raw_car": row["raw_car"],
                    "condition": str(rec.condition),
                    "layout_id": str(layout),
                    "date": row["date"],
                    "use": float(np.median([use_of(p, times) for p in parts])),
                    "laps": len(parts),
                }
            )
    out: dict[str, dict] = {}
    if not rows:
        return out
    keys = ["raw_car", "condition", "layout_id"]
    for (raw_car, cond, where), own in pd.DataFrame(rows).groupby(keys, sort=True):
        out.setdefault(str(raw_car), {}).setdefault(str(cond), {})[str(where)] = {
            "use": float(own["use"].median()),
            "sessions": int(len(own)),
            "days": int(own["date"].nunique()),
            "low": float(own["use"].min()),
            "high": float(own["use"].max()),
            "laps": int(own["laps"].sum()),
        }
    return out


#: Where a cell's out-lap use is read (:func:`cell_use`'s ``"kind"``).
AT_LAYOUT, AT_CAR, AT_MODEL = "layout", "car", "model"


def cell_use(uses: dict[str, dict], raw_car: str, layout_id: str, condition: str) -> dict | None:
    """The out-lap use a cell (``raw_car`` at ``layout_id`` in
    ``condition``) is driven at, from :func:`outlap_use`'s ``uses`` of the
    raw cars of one car model, as the fed use is read: the raw car's own
    at the layout where it has out-laps from the pit there in the
    condition; else the median over its layouts that have; else the same
    reading of the model's other raw cars (theirs at the layout, else the
    median over their layouts: the KK-F-V2 is a powertrain of the KK-F);
    None where the model has no out-lap in the condition. ``{"use",
    "kind", "from", "layouts", "sessions"}``."""

    def _read(cars: list[str]) -> tuple[float, list[str], int, bool] | None:
        by = {car: (uses.get(car) or {}).get(condition) or {} for car in cars}
        here = [own[layout_id] for own in by.values() if layout_id in own]
        if here:
            use = float(np.median([v["use"] for v in here]))
            return use, [layout_id], int(sum(v["sessions"] for v in here)), True
        rest = [(k, v) for own in by.values() for k, v in own.items()]
        if not rest:
            return None
        use = float(np.median([v["use"] for _, v in rest]))
        return use, sorted({k for k, _ in rest}), int(sum(v["sessions"] for _, v in rest)), False

    got = _read([raw_car])
    if got is not None:
        use, layouts, n, here = got
        where = (
            "the raw car's out-laps at this layout"
            if here
            else "the median over the raw car's layouts with out-laps (none at this one)"
        )
        kind = AT_LAYOUT if here else AT_CAR
    else:
        others = [car for car in sorted(uses) if car != raw_car]
        got = _read(others)
        if got is None:
            return None
        use, layouts, n, here = got
        have = [car for car in others if (uses.get(car) or {}).get(condition)]
        where = (
            "the out-laps of the car model's other raw cars ("
            + ", ".join(have)
            + (") at this layout" if here else "): the median over their layouts")
        )
        kind = AT_MODEL
    return {"use": use, "kind": kind, "from": where, "layouts": layouts, "sessions": n}


def cell_uses(uses: dict[str, dict], raw_car: str, layout_id: str) -> dict[str, dict]:
    """:func:`cell_use` per condition that has one: ``{condition: {...}}``."""
    got = {cond: cell_use(uses, raw_car, layout_id, cond) for cond in ("dry", "wet")}
    return {cond: v for cond, v in got.items() if v is not None}
