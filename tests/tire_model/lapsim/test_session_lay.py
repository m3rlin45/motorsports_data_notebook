"""A session laid on a track from what of it is kept for a run is the
session laid the long way, to the last bit; the nearest-node grid is the
k-d tree's search and the compiled drop is :func:`project_onto`'s."""

from __future__ import annotations

from dataclasses import replace
from pathlib import Path

import numpy as np
import pytest

from motorsports_data_notebook.tire_model import heat_frame as hf
from motorsports_data_notebook.tire_model.lapsim import fold_tracks as ft
from motorsports_data_notebook.tire_model.lapsim import geometry as geo
from motorsports_data_notebook.tire_model.lapsim import session_lay as sl
from motorsports_data_notebook.tire_model.lapsim import track as trk
from motorsports_data_notebook.tire_model.lapsim import tyres_frame as tf

from .test_fold_tracks import HELD, KEPT, _dataset


def _bits(a: tuple | None, b: tuple | None) -> bool:
    if a is None or b is None:
        return a is None and b is None
    return all(u.dtype == v.dtype and u.tobytes() == v.tobytes() for u, v in zip(a, b))


def _ring(n: int, seed: int) -> trk.TrackModel:
    """A closed line of ``n`` nodes about a 300 m circle, slightly irregular."""
    rng = np.random.default_rng(seed)
    a = np.linspace(0.0, 2 * np.pi, n, endpoint=False)
    r = 300.0 + rng.normal(0.0, 2.0, n)
    length = 2 * np.pi * 300.0
    return trk.TrackModel(
        layout_key="ring",
        track_canonical="ring",
        length_m=float(length),
        ds_m=float(length / n),
        kappa_heat=np.full(n, 1.0 / 300.0),
        x_m=r * np.cos(a),
        y_m=r * np.sin(a),
        alt_m=np.zeros(n),
        grade=np.zeros(n),
        n_laps=np.ones(n, dtype=int),
        kappa_se=np.zeros(n),
    )


def _session_ids(root: Path) -> list[str]:
    import pandas as pd

    return sorted(
        pd.read_parquet(root / "sessions", columns=["session_id"])["session_id"].astype(str)
    )


@pytest.fixture
def pair(tmp_path: Path) -> tuple[Path, Path]:
    geo._INDEX_CACHE.clear()
    return _dataset(tmp_path / "a", False), _dataset(tmp_path / "b", True)


def test_a_lay_from_the_kept_part_is_the_long_way(pair: tuple[Path, Path]) -> None:
    """Every session of either dataset laid on the fold's track and on its
    layout's committed one from its :class:`LayBase` is what
    ``laid_columns`` makes, compiled or not; a session's base is the same
    whatever the held-out session is."""
    bases = {}
    for root in pair:
        own = ft.FoldTracks(root, None, None).of_fold({HELD})
        for sid in _session_ids(root):
            heat = hf.heat_inputs(root, sid, hf.TYRES)
            base = sl.lay_base(heat.geom, heat.kin)
            assert base is not None
            for track in (*own.values(), hf.layout_track(heat.layout)):
                if track is None:
                    continue
                want = tf.laid_columns(heat.geom, heat.kin, track)
                assert _bits(sl.lay_on(base, track), want)
                assert _bits(sl.lay_on(base, track, compiled=False), want)
            bases[(root.name, sid)] = base
    a, b = bases[("a", KEPT)], bases[("b", KEPT)]
    for name, value in vars(a).items():
        other = getattr(b, name)
        if isinstance(value, np.ndarray):
            assert value.dtype == other.dtype and value.tobytes() == other.tobytes(), name
        else:
            assert value == other, name


def test_a_track_that_moves_a_usable_fix_is_laid_the_long_way(pair: tuple[Path, Path]) -> None:
    root = pair[0]
    heat = hf.heat_inputs(root, KEPT, hf.TYRES)
    base = sl.lay_base(heat.geom, heat.kin)
    assert base is not None
    track = ft.FoldTracks(root, None, None).of_fold({HELD})[heat.layout]
    lay = sl.SessionLay(True, heat.layout, KEPT, replace(base, idx=base.idx[1:]))
    assert sl.lay_on(lay.base, track) is None  # type: ignore[arg-type]
    asked = []

    def inputs():  # type: ignore[no-untyped-def]
        asked.append(1)
        return heat

    got = sl.laid_columns_of(lay, track, inputs)
    assert asked and _bits(got, tf.laid_columns(heat.geom, heat.kin, track))


def test_the_grid_finds_the_k_d_trees_nearest_node() -> None:
    """Points anywhere about the line, far from it, on a node, and exactly
    between two nodes: the grid's node is the k-d tree's (the near ties
    are the tree's own answer)."""
    from scipy.spatial import cKDTree

    track = _ring(900, 0)
    rng = np.random.default_rng(1)
    x = np.concatenate(
        [
            rng.uniform(-400.0, 400.0, 4000),
            rng.uniform(-3000.0, 3000.0, 200),
            track.x_m[:50],
            (track.x_m[:50] + track.x_m[1:51]) / 2,
        ]
    )
    y = np.concatenate(
        [
            rng.uniform(-400.0, 400.0, 4000),
            rng.uniform(-3000.0, 3000.0, 200),
            track.y_m[:50],
            (track.y_m[:50] + track.y_m[1:51]) / 2,
        ]
    )
    near, unsure = sl.nearest_nodes(track, x, y)
    _, want = cKDTree(np.c_[track.x_m, track.y_m]).query(np.c_[x, y])
    np.testing.assert_array_equal(near, want)
    d2 = (track.x_m[None, :] - x[:, None]) ** 2 + (track.y_m[None, :] - y[:, None]) ** 2
    two = np.sort(d2, axis=1)[:, :2]
    tied = two[:, 1] <= two[:, 0] * (1 + sl.NEAR_TIE)
    assert tied.any() and not (tied & ~unsure).any()


@pytest.mark.parametrize("n", [600, 2500])
def test_the_compiled_drop_is_project_onto(n: int) -> None:
    track = _ring(n, n)
    rng = np.random.default_rng(2)
    a = rng.uniform(0.0, 2 * np.pi, 5000)
    r = 300.0 + rng.normal(0.0, 12.0, 5000)
    x = np.concatenate([r * np.cos(a), track.x_m[::7], rng.uniform(-900.0, 900.0, 100)])
    y = np.concatenate([r * np.sin(a), track.y_m[::7], rng.uniform(-900.0, 900.0, 100)])
    got = sl.project_fixes(track, x, y)
    want = sl.project_fixes(track, x, y, compiled=False)
    assert _bits(got, want)
    s, off = tf.project_session(track, x, y)
    assert _bits(got, (s, off))


def test_real_sessions_lay_the_same_both_ways() -> None:
    """On the dataset itself (where there is one), sessions laid on their
    layout's committed track: the kept part, compiled and not, is the long
    way."""
    from motorsports_data_notebook.tire_etl.paths import default_dataset_root

    root = default_dataset_root()
    sessions = _session_ids(root) if (root / "sessions").exists() else []
    checked = 0
    for sid in sessions[:: max(1, len(sessions) // 12)]:
        heat = hf.heat_inputs(root, sid, hf.TYRES)
        if heat.kin is None or heat.layout is None or heat.layout not in geo.LAYOUTS:
            continue
        track = hf.layout_track(heat.layout)
        base = sl.lay_base(heat.geom, heat.kin)
        if track is None or base is None:
            continue
        want = tf.laid_columns(heat.geom, heat.kin, track)
        assert _bits(sl.lay_on(base, track), want)
        assert _bits(sl.lay_on(base, track, compiled=False), want)
        checked += 1
    if not checked:
        pytest.skip("no dataset with a committed track here")
