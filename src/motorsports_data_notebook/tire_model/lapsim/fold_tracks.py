"""The tracks of a fold of the pressure holdout that holds sessions out."""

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
    gone = set(map(str, held))
    with geo.training_without(root, gone):
        try:
            build = trk.build_track_model(root, layout, index=index, n_boot=0)
        except ValueError:
            return None
        model = build.model
        model.meta["pit"] = pitmod.pit_exit(root, build, exclude_session_ids=gone)
    if ground is not None:
        bankmod.attach(model, ground)
    model.meta.pop("fit_at_utc", None)  # a function of its laps alone, not of when
    return trk.TrackModel.from_json(model.to_json())


class FoldTracks:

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
        self._built: dict[tuple, trk.TrackModel | None] = {}

    def _stored(
        self, key: tuple[str, frozenset[str]], build: Callable[[], trk.TrackModel | None]
    ) -> trk.TrackModel | None:
        import hashlib
        import os
        import pickle

        if self.store is None:
            return build()
        stored_key = (key[0], sorted(key[1]), geo._index_signature(self.root))
        name = hashlib.sha256(repr(stored_key).encode()).hexdigest()[:40]
        path = self.store / f"{name}.pickle"
        if path.exists():
            kept_key, track = pickle.loads(path.read_bytes())
            if kept_key != stored_key:
                raise RuntimeError(f"fold track store: {path} holds another key")
            return track  # type: ignore[no-any-return]
        track = build()
        self.store.mkdir(parents=True, exist_ok=True)
        part = path.with_name(f"{path.name}.{os.getpid()}.part")
        part.write_bytes(pickle.dumps((stored_key, track), protocol=pickle.HIGHEST_PROTOCOL))
        os.replace(part, path)
        return track

    def of_fold(self, held: Iterable[str]) -> dict[str, trk.TrackModel | None]:
        """Per layout where ``held`` were driven and that has a committed track, the fold's track
        (None: the sessions left cannot support one).
        """
        from ..heat_frame import layout_track

        held = {str(s) for s in held}
        sessions = geo.load_sessions(self.root)
        layouts = {k for k in held_layouts(sessions, held) if layout_track(k) is not None}
        if not layouts:
            return {}
        index = geo.clean_lap_index(self.root, cache_dir=self.cache_dir, without=held)
        out: dict[str, trk.TrackModel | None] = {}
        sig = geo._index_signature(self.root)
        for layout in sorted(layouts):
            key = (layout, sessions_left(index, layout))
            memo_key = (*key, sig)
            if memo_key not in self._built:
                self._built[memo_key] = self._stored(
                    key, lambda: fold_track(self.root, layout, index, held, self.ground)
                )
            out[layout] = self._built[memo_key]
        return out


def fill_traces(
    root: Path, cache_dir: Path | None, store: Path, part: int = 0, parts: int = 1
) -> int:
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

            sig = trk.session_signature(root, sid)
            trk.stored(("laps", root_key, sid, layout, slope, sig), laps_of)
            if sid in outlaps[layout]:
                trk.stored(("outlaps", root_key, sid, layout, sig), outlaps_of)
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
