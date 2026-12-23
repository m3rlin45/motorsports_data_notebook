"""Which frame the pressure model's heat input is in (#376)."""

from __future__ import annotations

import logging
from collections.abc import Iterator
from contextlib import contextmanager
from pathlib import Path
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    import pyarrow as pa

    from .lapsim.track import DrivenLine

SENSOR = "sensor"
TYRES = "tyres"
FRAMES = (SENSOR, TYRES)

logger = logging.getLogger(__name__)

_STATE: dict[str, Any] = {"frame": TYRES, "tracks_dir": None}
# per (dataset root, tracks dir): session -> layout, and layout -> track (or None)
_LAYOUTS: dict[str, dict[str, str]] = {}
_TRACKS: dict[tuple, "DrivenLine | None"] = {}
# what fell back, this process: layout -> sessions in the ground frame; session -> why left out
_GROUND: dict[str, set[str]] = {}
_LEFT_OUT: dict[str, str] = {}


def fallbacks(session_ids: set[str] | None = None) -> dict[str, Any]:
    keep = (lambda s: True) if session_ids is None else (lambda s: s in session_ids)
    grounds = {lay: set(sids) for lay, sids in _GROUND.items()}
    ground = {lay: sorted(s for s in sids if keep(s)) for lay, sids in grounds.items()}
    return {
        "ground_frame_layouts": {lay: sids for lay, sids in sorted(ground.items()) if sids},
        "left_out_sessions": {s: why for s, why in sorted(_LEFT_OUT.items()) if keep(s)},
    }


class HeatFrameError(RuntimeError):
    """The tyres' frame cannot be built for a dataset at all (it has no
    sessions table to place a session on its layout)."""


def note_ground(root: Path, session_id: str) -> None:
    """Record a session whose layout has no survey (:func:`fallbacks`)."""
    from .lapsim.circuit import load_circuit
    from .lapsim.geometry import LAYOUTS

    layout = layout_of_session(root, session_id)
    if layout in LAYOUTS and load_circuit(layout) is None:
        _GROUND.setdefault(layout, set()).add(session_id)


def _left_out(session_id: str, why: str) -> None:
    if session_id not in _LEFT_OUT:
        _LEFT_OUT[session_id] = why
        logger.warning("tyres' frame: %s has no heat in this frame (%s): left out", session_id, why)


def check(frame: str) -> str:
    """``frame`` itself; ``ValueError`` when it is not one of :data:`FRAMES`."""
    if frame not in FRAMES:
        raise ValueError(f"heat frame must be one of {FRAMES}; got {frame!r}")
    return frame


def current() -> str:
    """The frame the kinematics loaders hand out now."""
    return str(_STATE["frame"])


def resolve(frame: str | None) -> str:
    """``frame``, or the frame in force when it is None (checked)."""
    return check(frame if frame is not None else current())


def frame_of(model: dict[str, Any]) -> str:
    """The frame a fitted model's heat is in (``heat_input.frame``; a model
    without one is ``sensor``)."""
    hi = model.get("heat_input") or {}
    return check(str(hi.get("frame", SENSOR)))


def model_frame(root: Path) -> str:
    """The frame of the committed model at ``root`` (``tire_model.json``),
    or the frame in force where there is none: the frame a gate that
    compares with production reads heat in."""
    import json

    path = Path(root) / "tire_model.json"
    if not path.exists():
        return current()
    return frame_of(json.loads(path.read_text()))


def default_tracks_dir() -> Path:
    """The committed driven lines (``data/lapsim/driven_lines``)."""
    from .lapsim.cli import default_tracks

    return default_tracks()


@contextmanager
def using(frame: str, tracks_dir: Path | None = None) -> Iterator[str]:
    """Hand out heat in ``frame`` inside the block (driven lines from
    ``tracks_dir``, the committed ones by default), and restore the frame
    in force before it on the way out."""
    check(frame)
    before = dict(_STATE)
    _STATE["frame"] = frame
    if tracks_dir is not None:
        _STATE["tracks_dir"] = Path(tracks_dir)
    try:
        yield frame
    finally:
        _STATE.clear()
        _STATE.update(before)


def _tracks_dir() -> Path:
    got = _STATE.get("tracks_dir")
    return Path(got) if got is not None else default_tracks_dir()


def layout_of_session(root: Path, session_id: str) -> str | None:
    """The layout a session was driven on (the ``sessions`` table)."""
    files = sorted((Path(root) / "sessions").glob("*.parquet"))
    key = repr(
        (
            str(Path(root).resolve()),
            tuple((p.name, p.stat().st_mtime_ns, p.stat().st_size) for p in files),
        )
    )
    if key not in _LAYOUTS:
        from .lapsim import geometry as geo

        import pandas as pd

        try:
            ses = geo.load_sessions(Path(root))
        except FileNotFoundError as exc:
            raise HeatFrameError(
                f"the tyres' frame places each session on its layout from the sessions table, "
                f"and {root} has none: fit in the sensor's frame instead "
                f"(`heat_frame.using('sensor')`)"
            ) from exc
        _LAYOUTS[key] = {
            str(s): str(lay)
            for s, lay in zip(ses["session_id"], ses["layout_id"])
            if not pd.isna(lay) and str(lay)
        }
    return _LAYOUTS[key].get(str(session_id))


def layout_track(layout_id: str, tracks_dir: Path | None = None) -> "DrivenLine | None":
    """The committed dry track of ``layout_id`` (``<tracks_dir>/<layout>.json``),
    read once; None where there is none. Never built here: a fit must not
    write a track."""
    from .lapsim.track import DrivenLine

    base = Path(tracks_dir) if tracks_dir is not None else _tracks_dir()
    path = base / f"{layout_id}.json"
    stamp = (path.stat().st_mtime_ns, path.stat().st_size) if path.exists() else None
    key = (str(base.resolve()), str(layout_id), stamp)
    if key not in _TRACKS:
        _TRACKS[key] = DrivenLine.load(path) if path.exists() else None
    return _TRACKS[key]


def load_heat_kinematics(
    root: Path, session_id: str, frame: str | None = None
) -> "pa.Table | None":
    """The session's kinematics as the fit reads them in ``frame`` (the one in force when None): in
    the tires' frame with what the tires held on the surveyed circuit, or in the ground frame where
    there is no survey (:func:`fallbacks`)."""
    from .cleaning import tire_telemetry
    from ..telemetry import DEFAULT
    from .lapsim.geometry import LAYOUTS, load_session_geometry
    from .lapsim.tyres_frame import laid_kinematics
    import pyarrow.compute as pc

    frame = resolve(frame)
    sid = str(session_id)
    if not Path(root).exists():
        return None
    kin = tire_telemetry(root).only([sid]).using(DEFAULT).alignment(sid)
    if kin is not None:
        kin = kin.filter(pc.is_valid(kin["lap_num"]))
        if "t_lap_s" in kin.column_names:
            kin = kin.set_column(
                kin.schema.get_field_index("t_lap_s"), "t_lap_s", kin["t_lap_s"].cast("float")
            )
    if kin is None or frame == SENSOR:
        return kin
    layout = layout_of_session(root, sid)
    if layout is None:
        _left_out(sid, "no layout in the sessions table")
        return None
    if layout not in LAYOUTS:
        _left_out(sid, f"layout {layout} is not in the lap simulation's geometry")
        return None
    out = laid_kinematics(load_session_geometry(Path(root), sid, layout), kin)
    if out is None:
        _left_out(sid, "no GPS geometry")
    else:
        note_ground(root, sid)
    return out
