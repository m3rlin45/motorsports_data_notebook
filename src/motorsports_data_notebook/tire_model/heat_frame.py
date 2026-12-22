"""Which frame the pressure model's heat input is in (#376)."""

from __future__ import annotations

import logging
from collections.abc import Callable, Iterator, Mapping
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING, Any

if TYPE_CHECKING:
    import numpy as np
    import pyarrow as pa

    from .lapsim.geometry import SessionGeometry
    from .lapsim.track import TrackModel

SENSOR = "sensor"
TYRES = "tyres"
FRAMES = (SENSOR, TYRES)

logger = logging.getLogger(__name__)

_STATE: dict[str, Any] = {"frame": TYRES, "tracks_dir": None}
# per (dataset root, tracks dir): session -> layout, and layout -> track (or None)
_LAYOUTS: dict[str, dict[str, str]] = {}
_TRACKS: dict[tuple, "TrackModel | None"] = {}
# what fell back, this process: layout -> sessions in the ground frame; session -> why left out
_GROUND: dict[str, set[str]] = {}
_LEFT_OUT: dict[str, str] = {}


def fallbacks(session_ids: set[str] | None = None) -> dict[str, Any]:
    keep = (lambda s: True) if session_ids is None else (lambda s: s in session_ids)
    grounds = {lay: set(sids) for lay, sids in _GROUND.items()}
    for lay in sorted(k for k, v in (_STATE.get("tracks") or {}).items() if v is None):
        own = grounds.setdefault(lay, set())
        for layouts in _LAYOUTS.values():
            own.update(s for s, of in layouts.items() if of == lay and s not in _LEFT_OUT)
    ground = {lay: sorted(s for s in sids if keep(s)) for lay, sids in grounds.items()}
    return {
        "ground_frame_layouts": {lay: sids for lay, sids in sorted(ground.items()) if sids},
        "left_out_sessions": {s: why for s, why in sorted(_LEFT_OUT.items()) if keep(s)},
    }


class HeatFrameError(RuntimeError):
    """The tyres' frame cannot be built for a dataset at all (it has no
    sessions table to place a session on its layout)."""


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
    """The committed tracks (``data/lapsim/tracks``)."""
    from .lapsim.cli import default_tracks

    return default_tracks()


@contextmanager
def using(frame: str, tracks_dir: Path | None = None) -> Iterator[str]:
    """Hand out heat in ``frame`` inside the block (the tracks from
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


@contextmanager
def laid_on(tracks: "Mapping[str, TrackModel | None]") -> Iterator[None]:
    """Inside the block a session of a layout of ``tracks`` is laid on that track in the tyres' frame
    (None: the ground frame, said so in :func:`fallbacks`) in place of the layout's committed one:
    a fold's own tracks, built without the sessions it holds out.
    """
    before = _STATE.get("tracks"), _STATE.get("laid")
    _STATE["tracks"] = dict(tracks)
    _STATE["laid"] = {}  # what a session laid on one of them is, inside the block
    try:
        yield
    finally:
        _STATE["tracks"], _STATE["laid"] = before


def laid_tracks() -> "dict[str, TrackModel | None]":
    """The tracks :func:`laid_on` puts in place now, by layout."""
    return dict(_STATE.get("tracks") or {})


def _tracks_dir() -> Path:
    got = _STATE.get("tracks_dir")
    return Path(got) if got is not None else default_tracks_dir()


def session_layout(root: Path, session_id: str) -> str | None:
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
                f"and {root} has none: fit in the sensor's frame instead (`--heat-frame sensor`, "
                f"`heat_frame.using('sensor')`)"
            ) from exc
        _LAYOUTS[key] = {
            str(s): str(lay)
            for s, lay in zip(ses["session_id"], ses["layout_id"])
            if not pd.isna(lay) and str(lay)
        }
    return _LAYOUTS[key].get(str(session_id))


def layout_track(layout_id: str, tracks_dir: Path | None = None) -> "TrackModel | None":
    """The committed dry track of ``layout_id`` (``<tracks_dir>/<layout>.json``),
    read once; None where there is none. Never built here: a fit must not
    write a track."""
    from .lapsim.track import TrackModel

    base = Path(tracks_dir) if tracks_dir is not None else _tracks_dir()
    path = base / f"{layout_id}.json"
    stamp = (path.stat().st_mtime_ns, path.stat().st_size) if path.exists() else None
    key = (str(base.resolve()), str(layout_id), stamp)
    if key not in _TRACKS:
        _TRACKS[key] = TrackModel.load(path) if path.exists() else None
        if _TRACKS[key] is None:
            logger.warning(
                "tyres' frame: no committed track for layout %s in %s: its sessions are in the "
                "ground frame (bank and grade 0). Build it with `just tire-lapsim "
                "check-track-truth` (gate B2) and commit it to data/lapsim/tracks/.",
                layout_id,
                base,
            )
    return _TRACKS[key]


@dataclass
class HeatInputs:
    """One session's inputs to its heat that no track enters: the
    kinematics (``load_kinematics``) and, in the tyres' frame, its layout
    and GPS geometry (``geometry.load_session_geometry``). :func:`lay_heat`
    lays them on a track."""

    session_id: str
    frame: str
    kin: "pa.Table | None"
    layout: str | None = None
    geom: "SessionGeometry | None" = None
    root: str = ""


def heat_inputs(root: Path, session_id: str, frame: str | None = None) -> HeatInputs:
    """The session's :class:`HeatInputs` for heat in ``frame`` (the one in
    force when None): what is of its own files alone."""
    from .cleaning import tire_telemetry
    from ..telemetry import DEFAULT
    import pyarrow.compute as pc

    frame = resolve(frame)
    sid = str(session_id)
    where = str(Path(root).resolve())
    if not Path(root).exists():
        return HeatInputs(sid, frame, None, root=where)
    kin = tire_telemetry(root).only([sid]).using(DEFAULT).alignment(sid)
    if kin is not None:
        kin = kin.filter(pc.is_valid(kin["lap_num"]))
        if "t_lap_s" in kin.column_names:
            kin = kin.set_column(
                kin.schema.get_field_index("t_lap_s"), "t_lap_s", kin["t_lap_s"].cast("float")
            )
    if kin is None or frame == SENSOR:
        return HeatInputs(sid, frame, kin, root=where)
    from .lapsim.geometry import LAYOUTS, load_session_geometry

    layout = session_layout(root, sid)
    geom = None
    if layout is not None and layout in LAYOUTS:
        geom = load_session_geometry(Path(root), sid, layout)
    return HeatInputs(sid, frame, kin, layout, geom, where)


def heat_track(root: Path, session_id: str, frame: str | None = None) -> "TrackModel | None":
    """The track :func:`lay_heat` lays the session on in ``frame``: its
    layout's committed one, or the one :func:`laid_on` puts in its place
    (None in the sensor's frame, or where there is none)."""
    from .lapsim.geometry import LAYOUTS

    if resolve(frame) == SENSOR:
        return None
    layout = session_layout(root, str(session_id))
    if layout is None or layout not in LAYOUTS:
        return None
    over = _STATE.get("tracks") or {}
    return over[layout] if layout in over else layout_track(layout)


def lay_heat(inputs: HeatInputs, track: "TrackModel | None") -> "pa.Table | None":
    """The session's kinematics as the fit reads them (see
    :func:`load_heat_kinematics`) from its :class:`HeatInputs`: in the
    tyres' frame laid on ``track`` (:func:`heat_track`'s; None: the ground
    frame, said so in :func:`fallbacks`)."""
    kin = inputs.kin
    if kin is None or inputs.frame == SENSOR:
        return kin
    from .lapsim.tyres_frame import laid_kinematics

    from .lapsim.geometry import LAYOUTS

    sid = inputs.session_id
    layout = inputs.layout
    if layout is None:
        _left_out(sid, "no layout in the sessions table")
        return None
    if layout not in LAYOUTS:
        _left_out(sid, f"layout {layout} is not in the lap simulation's geometry")
        return None
    over = _STATE.get("tracks") or {}
    laid = _STATE.get("laid")
    if laid is not None and track is not None and over.get(layout) is track:
        from .lapsim.session_lay import laid_columns_of, session_lay
        from .lapsim.tyres_frame import with_laid
        from .cleaning import session_fingerprint

        key = (inputs.root, sid, inputs.frame, session_fingerprint(inputs.root, sid))
        if key not in laid:
            assert track is not None
            mine = session_lay(inputs.root, sid, lambda: inputs)
            laid[key] = laid_columns_of(mine, track, lambda: inputs)
        got = laid[key]
        out = None if got is None else with_laid(kin, got)
    else:
        out = laid_kinematics(inputs.geom, kin, track)
    if out is None:
        _left_out(sid, "no GPS geometry")
    elif track is None and layout not in (_STATE.get("tracks") or {}):
        _GROUND.setdefault(layout, set()).add(sid)
    return out


def laid_rows(
    root: str, session_id: str, track: "TrackModel", inputs: "Callable[[], HeatInputs]"
) -> "tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray] | None":
    """What :func:`lay_heat` lays on ``track``, one of :func:`laid_on`'s, before it is put in the
    kinematics' table (:func:`.lapsim.tyres_frame.laid_columns`): kept for the block, as
    :func:`lay_heat` keeps it, so a session is laid on the fold's track once whichever asks first.
    """
    laid = _STATE.get("laid")
    if laid is None:
        raise RuntimeError("laid_rows is for a track of laid_on's, inside its block")
    from .cleaning import session_fingerprint

    key = (str(Path(root).resolve()), str(session_id), TYRES, session_fingerprint(root, session_id))
    if key in laid:
        return laid[key]  # type: ignore[no-any-return]
    from .lapsim.geometry import LAYOUTS
    from .lapsim.session_lay import laid_columns_of, session_lay

    got = session_lay(key[0], str(session_id), inputs)
    if not got.has_kin:
        return None
    if got.layout is None:
        _left_out(got.session_id, "no layout in the sessions table")
        return None
    if got.layout not in LAYOUTS:
        _left_out(got.session_id, f"layout {got.layout} is not in the lap simulation's geometry")
        return None
    if (_STATE.get("tracks") or {}).get(got.layout) is not track:
        raise RuntimeError(f"{session_id}: {got.layout}'s track is not the block's")
    laid[key] = laid_columns_of(got, track, inputs)
    if laid[key] is None:
        _left_out(got.session_id, "no GPS geometry")
    return laid[key]  # type: ignore[no-any-return]


def is_laid_on(track: "TrackModel | None") -> bool:
    """Whether ``track`` is one of the tracks of the :func:`laid_on` block
    in force."""
    if track is None or _STATE.get("laid") is None:
        return False
    return any(v is track for v in (_STATE.get("tracks") or {}).values())


def load_heat_kinematics(
    root: Path, session_id: str, frame: str | None = None
) -> "pa.Table | None":
    inputs = heat_inputs(root, session_id, frame)
    if inputs.kin is None or inputs.frame == SENSOR:
        return inputs.kin
    return lay_heat(inputs, heat_track(root, session_id, inputs.frame))
