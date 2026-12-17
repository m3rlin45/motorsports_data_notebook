"""The tracks of a fold of the pressure holdout that holds sessions out.

A committed track (``data/lapsim/tracks/<layout>.json``, gate B2) is
built from every session's build laps at its layout: its reference line,
curvature and grade from their GPS, its pit exit from their out-laps and
its bank read from the ground elevation model along that line. A fold that
holds a session out is scored as if the session had never been driven, so
every layout where it holds sessions out gets a track of its own, built the
same way from the sessions that are left (:func:`fold_track`): the lap
index's build verdicts made without the held-out sessions, the laps those
verdicts pick, the pit exit from the out-laps that are left and the bank
read along the new line. A fold track is a function of the layout and the
set of its sessions left, so two folds that leave the same set share it.

The ground elevation model is read from the tiles already on disk only
(:class:`OfflineGround`): a tile that is not there is an error, never a
download.
"""

from __future__ import annotations

from pathlib import Path
from collections.abc import Callable, Iterable
from typing import Any

import pandas as pd

from . import bank as bankmod
from . import geometry as geo
from . import pit as pitmod
from . import track as trk
from .dem import GsiDem


class MissingTileError(FileNotFoundError):
    """A ground elevation tile a fold track's bank needs is not on disk."""


class OfflineGround(GsiDem):
    """The ground elevation model from the tiles on disk alone: a tile
    that is not there raises :class:`MissingTileError` (nothing is
    fetched)."""

    def __init__(self, cache_dir: Path) -> None:
        super().__init__(cache_dir, fetch=False)

    def tile(self, layer: str, z: int, x: int, y: int) -> Any:
        if (layer, z, x, y) not in self._tiles and not self._path(layer, z, x, y).exists():
            raise MissingTileError(
                f"the ground elevation tile {layer}/{z}/{x}/{y} is not in {self.cache_dir}: "
                "a fold track's bank reads the tiles on disk only"
            )
        return super().tile(layer, z, x, y)


def held_layouts(sessions: pd.DataFrame, held: Iterable[str]) -> set[str]:
    """The layouts of the lap simulation (:data:`.geometry.LAYOUTS`) where
    the sessions ``held`` were driven (``sessions``: the dataset's sessions
    table)."""
    gone = {str(s) for s in held}
    own = sessions[sessions["session_id"].astype(str).isin(gone)]
    return {str(k) for k in own["layout_id"].dropna().unique() if str(k) in geo.LAYOUTS}


def sessions_left(index: pd.DataFrame, layout: str) -> frozenset[str]:
    """The sessions of ``index`` (a lap index) at ``layout``: what a fold
    track of the layout is a function of."""
    return frozenset(index.loc[index["layout_id"] == layout, "session_id"].astype(str))


def fold_track(
    root: Path,
    layout: str,
    index: pd.DataFrame,
    held: Iterable[str],
    ground: GsiDem | None,
) -> trk.TrackModel | None:
    """The track of ``layout`` as gate B2 builds it, from the build laps of
    ``index`` (a lap index whose verdicts were made without the sessions
    ``held``, :func:`.geometry.clean_lap_index`'s ``without``): the line,
    curvature and grade of those laps, the pit exit from the out-laps of
    every session but ``held`` and the bank from ``ground`` along the line;
    as a committed track reads once saved. None where the laps left cannot
    support a track."""
    try:
        build = trk.build_track_model(root, layout, index=index, n_boot=0)
    except ValueError:
        return None
    model = build.model
    model.meta["pit"] = pitmod.pit_exit(root, build, exclude_session_ids=set(map(str, held)))
    if ground is not None:
        bankmod.attach(model, ground)
    model.meta.pop("fit_at_utc", None)  # a function of its laps alone, not of when
    return trk.TrackModel.from_json(model.to_json())


class FoldTracks:
    """A worker's fold tracks, by layout and the set of its sessions left
    (:func:`fold_track`): identical sets share one.

    With a ``store`` (a directory of the run's, shared by its workers) a
    track built by any worker is written there whole, pickled under its
    key, and every other worker that needs the same key reads it back: the
    same object to the last bit. Two workers that build the same key at
    once build the same track and each writes it to a file of its own,
    renamed into place: either rename leaves a complete file of it.

    Parameters
    ----------
    root : Path
        The dataset root.
    cache_dir : Path or None
        The lap index's cache.
    ground : GsiDem or None
        The elevation the bank is read from.
    store : Path or None
        The run's store of fold tracks (None: each worker builds its own).
    """

    def __init__(
        self,
        root: Path,
        cache_dir: Path | None,
        ground: GsiDem | None,
        store: Path | None = None,
    ) -> None:
        self.root = Path(root)
        self.cache_dir = cache_dir
        self.ground = ground
        self.store = None if store is None else Path(store)
        self._built: dict[tuple[str, frozenset[str]], trk.TrackModel | None] = {}

    def _stored(
        self, key: tuple[str, frozenset[str]], build: Callable[[], trk.TrackModel | None]
    ) -> trk.TrackModel | None:
        """``build()``, or the track another worker of the run built under
        ``key`` and stored."""
        import hashlib
        import os
        import pickle

        if self.store is None:
            return build()
        name = hashlib.sha256(repr((key[0], sorted(key[1]))).encode()).hexdigest()[:40]
        path = self.store / f"{name}.pickle"
        if path.exists():
            kept_key, track = pickle.loads(path.read_bytes())
            if kept_key != (key[0], sorted(key[1])):
                raise RuntimeError(f"fold track store: {path} holds another key")
            return track  # type: ignore[no-any-return]
        track = build()
        self.store.mkdir(parents=True, exist_ok=True)
        part = path.with_name(f"{path.name}.{os.getpid()}.part")
        part.write_bytes(
            pickle.dumps(((key[0], sorted(key[1])), track), protocol=pickle.HIGHEST_PROTOCOL)
        )
        os.replace(part, path)
        return track

    def of_fold(self, held: Iterable[str]) -> dict[str, trk.TrackModel | None]:
        """Per layout where ``held`` were driven and that has a committed
        track, the fold's track (None: the sessions left cannot support
        one). A layout without a committed track is in the ground frame
        whatever the fold, which nothing of another session enters."""
        from ..heat_frame import layout_track

        held = {str(s) for s in held}
        sessions = geo.load_sessions(self.root)
        layouts = {k for k in held_layouts(sessions, held) if layout_track(k) is not None}
        if not layouts:
            return {}
        index = geo.clean_lap_index(self.root, cache_dir=self.cache_dir, without=held)
        out: dict[str, trk.TrackModel | None] = {}
        for layout in sorted(layouts):
            key = (layout, sessions_left(index, layout))
            if key not in self._built:
                self._built[key] = self._stored(
                    key, lambda: fold_track(self.root, layout, index, held, self.ground)
                )
            out[layout] = self._built[key]
        return out


def fill_traces(
    root: Path, cache_dir: Path | None, store: Path, part: int = 0, parts: int = 1
) -> int:
    """Read into ``store`` (a :func:`.track.keeping_traces` store) what the
    fold tracks of a run read of each session: every lap's trace of the
    sessions whose build laps are at a layout with a committed track, and
    their out-laps from the pit (:func:`.pit.every_outlap`); the sessions
    whose turn is ``part`` of ``parts``, so that the processes of a run
    fill it together at its start. Each session's GPS is read once. What
    is kept is the session's own (its files and the layout's gate); a
    session a fold reads that is not filled here is read when it is asked.

    Parameters
    ----------
    root : Path
        The dataset root.
    cache_dir : Path or None
        The lap index's cache.
    store : Path
        The run's trace store.
    part, parts : int
        Which share of the sessions this call reads, of how many.

    Returns
    -------
    int
        The number of (layout, session) pairs of the share."""
    from ..heat_frame import layout_track

    root_key = str(Path(root).resolve())
    index = geo.clean_lap_index(root, cache_dir=cache_dir)
    rows = index[index[trk.BASES["dry"]]]
    slopes = trk._session_slopes(geo.load_sessions(root))
    wanted: set[tuple[str, str]] = set()
    outlaps: dict[str, dict[str, list[int]]] = {}
    for layout in sorted(geo.LAYOUTS):
        if layout_track(layout) is None:
            continue
        own = rows[rows["layout_id"] == layout]
        wanted |= {(layout, str(sid)) for sid in own["session_id"].unique()}
        outlaps[layout] = pitmod.pit_outlaps(root, layout)
        wanted |= {(layout, sid) for sid in outlaps[layout]}
    mine = [pair for i, pair in enumerate(sorted(wanted)) if i % parts == part]
    with trk.keeping_traces({}, store=store):
        for layout, sid in mine:
            geom: list[Any] = []

            def geometry() -> Any:
                if not geom:
                    geom.append(geo.load_session_geometry(root, sid, layout))
                return geom[0]

            slope = slopes.get(sid)

            def laps_of() -> Any:
                g = geometry()
                return None if g is None else trk.whole_session(root, sid, layout, slope, g)

            def outlaps_of() -> Any:
                g = geometry()
                if g is None:
                    return {int(n): None for n in outlaps[layout][sid]}
                return pitmod.every_outlap(root, sid, layout, g)

            # the names the fold tracks' builds ask them by (track._session_laps, pit._outlaps)
            trk.stored(("laps", root_key, sid, layout, slope), laps_of)
            if sid in outlaps[layout]:
                trk.stored(("outlaps", root_key, sid, layout), outlaps_of)
    return len(mine)


__all__ = [
    "FoldTracks",
    "fill_traces",
    "MissingTileError",
    "OfflineGround",
    "fold_track",
    "held_layouts",
    "sessions_left",
]
