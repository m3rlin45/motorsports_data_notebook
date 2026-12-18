"""The strict holdout: nothing of a held-out session reaches its fold.

Each test builds two synthetic datasets that differ only in one session,
the one the fold holds out (its GPS another draw of the noise, its laps
faster), and checks that what the fold is made of is the same on both,
while the same thing made with the session in it is not."""

from __future__ import annotations

from pathlib import Path
from types import SimpleNamespace

import numpy as np
import pandas as pd
import pytest

from motorsports_data_notebook.tire_model import heat_frame as hf
from motorsports_data_notebook.tire_model.lapsim import car as cm
from motorsports_data_notebook.tire_model.lapsim import fold_tracks as ft
from motorsports_data_notebook.tire_model.lapsim import geometry as geo
from motorsports_data_notebook.tire_model.lapsim import pressure_gate as pg
from motorsports_data_notebook.tire_model.lapsim import samples as smp
from motorsports_data_notebook.tire_model.lapsim.tyres_frame import track_identity

from ._synthetic import LAYOUT_ID, write_dataset, write_model_json

HELD = "2026-01-13_s3"
KEPT = "2026-01-10_s0"


def _dataset(root: Path, moved: bool) -> Path:
    """Four sessions at one layout, each a little slower than the one
    before; with ``moved`` the held-out one is another recording: the
    fastest, its GPS another draw of the noise."""
    sessions = {
        f"2026-01-1{i}_s{i}": {
            "car": "car",
            "date": f"2026-01-1{i}",
            "kwargs": {
                "n_laps": 4,
                "seed": i,
                "pace": 1.0 + 0.02 * i,
                "noise_m": 0.02,
                "controls": True,
                "accel_delay_s": 0.05,
            },
        }
        for i in range(4)
    }
    if moved:
        sessions[HELD]["kwargs"].update(pace=0.9, noise_m=0.05, seed=11)
    root.mkdir(parents=True, exist_ok=True)
    write_dataset(root, sessions)
    write_model_json(root)
    return root


@pytest.fixture
def pair(tmp_path: Path) -> tuple[Path, Path]:
    geo._INDEX_CACHE.clear()
    return _dataset(tmp_path / "a", False), _dataset(tmp_path / "b", True)


def _tracks(root: Path) -> dict:
    return ft.FoldTracks(root, None, None).of_fold({HELD})


def test_the_fold_track_is_of_the_sessions_left(pair: tuple[Path, Path]) -> None:
    a, b = pair
    own_a, own_b = _tracks(a)[LAYOUT_ID], _tracks(b)[LAYOUT_ID]
    assert own_a is not None and own_b is not None
    assert track_identity(own_a) == track_identity(own_b)
    # the leak it closes: the track built from every session moves with the held-out one
    whole_a = ft.fold_track(a, LAYOUT_ID, geo.clean_lap_index(a), (), None)
    whole_b = ft.fold_track(b, LAYOUT_ID, geo.clean_lap_index(b), (), None)
    assert whole_a is not None and whole_b is not None
    assert track_identity(whole_a) != track_identity(whole_b)
    # identical sets of sessions left share one track
    tracks = ft.FoldTracks(a, None, None)
    assert tracks.of_fold({HELD})[LAYOUT_ID] is tracks.of_fold([HELD])[LAYOUT_ID]


def test_a_session_left_is_laid_on_the_fold_track(pair: tuple[Path, Path]) -> None:
    a, b = pair
    laid = []
    for root in (a, b):
        own = _tracks(root)
        with hf.using(hf.TYRES), hf.laid_on(own):
            assert hf.heat_track(root, KEPT) is own[LAYOUT_ID]
            laid.append(hf.load_heat_kinematics(root, KEPT))
            again = hf.load_heat_kinematics(root, KEPT)  # laid once in the block
        plain = hf.lay_heat(hf.heat_inputs(root, KEPT, hf.TYRES), own[LAYOUT_ID])
        assert again is not None and plain is not None and again.equals(plain)
    assert laid[0] is not None and laid[0].equals(laid[1])


def test_a_layout_the_sessions_left_cannot_build_is_in_the_ground_frame(
    pair: tuple[Path, Path],
) -> None:
    a, _ = pair
    with hf.using(hf.TYRES), hf.laid_on({LAYOUT_ID: None}):
        assert hf.heat_track(a, KEPT) is None
        assert KEPT in hf.fallbacks({KEPT})["ground_frame_layouts"][LAYOUT_ID]
    assert KEPT not in hf.fallbacks({KEPT})["ground_frame_layouts"].get(LAYOUT_ID, [])


def test_the_lap_verdicts_are_made_without_the_held_out_session(
    pair: tuple[Path, Path],
) -> None:
    a, b = pair
    cols = ["session_id", "lap_num", "clean", "in_build", "reference_pace_s"]
    left_a = geo.clean_lap_index(a, without={HELD})[cols]
    left_b = geo.clean_lap_index(b, without={HELD})[cols]
    pd.testing.assert_frame_equal(left_a, left_b)
    assert HELD not in set(left_a["session_id"])
    every_a = geo.clean_lap_index(a)
    every_b = geo.clean_lap_index(b)
    kept = every_a["session_id"] != HELD
    assert not every_a.loc[kept, "reference_pace_s"].equals(
        every_b.loc[every_b["session_id"] != HELD, "reference_pace_s"]
    )


def _sim(root: Path, tracks: dict) -> pg.Sim:
    index = geo.clean_lap_index(root)
    tables = cm.as_families(smp.car_tables(root, tracks_dir=root / "tracks"))
    return pg.Sim(
        root=root,
        tracks_dir=root / "tracks",
        folds_dir=None,
        cache_dir=None,
        tables=tables,
        rows=cm.as_family(smp.build_laps(index)),
        index=index,
        air=None,
        tracks=tracks,
        full={},
        shifts={},
        gears={},
        use_laps={},
        fed=cm.as_family(pg.fed_laps(index)),
        sensor={},
        tyres={},
    )


def test_the_car_is_made_of_the_sessions_left(pair: tuple[Path, Path]) -> None:
    a, b = pair
    made = []
    for root in (a, b):
        committed = smp.load_track(root, LAYOUT_ID, tracks_dir=root / "tracks")
        sim = _sim(root, {LAYOUT_ID: committed})
        own = _tracks(root)
        made.append(pg.fold_sim(sim, {HELD}, own, pg.SignalStore(root)))
    fa, fb = made
    for name in ("throttle", "coast", "brake", "apex", "speed_laps", "sessions"):
        x, y = getattr(fa.tables, name), getattr(fb.tables, name)
        assert (len(x) or name == "coast") and HELD not in set(x.get("session_id", []))
        pd.testing.assert_frame_equal(x, y)
    np.testing.assert_array_equal(fa.tables.speed[LAYOUT_ID], fb.tables.speed[LAYOUT_ID])
    pd.testing.assert_frame_equal(fa.rows, fb.rows)
    pd.testing.assert_frame_equal(fa.fed, fb.fed)
    assert track_identity(fa.tracks[LAYOUT_ID]) == track_identity(fb.tracks[LAYOUT_ID])
    # the leak it closes: the run's tables, laid on the track of every session, move
    sim_a = _sim(a, {LAYOUT_ID: smp.load_track(a, LAYOUT_ID, tracks_dir=a / "tracks")})
    sim_b = _sim(b, {LAYOUT_ID: smp.load_track(b, LAYOUT_ID, tracks_dir=b / "tracks")})
    left_a = pg.without_sessions(sim_a.tables, {HELD}).throttle
    left_b = pg.without_sessions(sim_b.tables, {HELD}).throttle
    assert not left_a.reset_index(drop=True).equals(left_b.reset_index(drop=True))


def test_a_strict_fold_reads_no_inferred_compound(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """The compound the EM inferred for a held-out session (from its own
    temperatures) is not read; with ``compounds`` leaked it is."""
    import motorsports_data_notebook.tire_model.validate as va

    seen: list[object] = []

    class Stop(Exception):
        pass

    def prepare(root, ids, model, *, inferred_labels=None):  # type: ignore[no-untyped-def]
        seen.append(inferred_labels)
        raise Stop

    monkeypatch.setattr(va, "_prepare_fold_laps", prepare)
    prod = pg.Production(
        root=tmp_path,
        sessions=pd.DataFrame({"session_id": ["x"], "layout_id": [LAYOUT_ID]}),
        raw_laps=pd.DataFrame(),
        trained={"x"},
        conditions={},
        targets=pd.DataFrame(),
    )
    inferred = {"x": "SOFT"}
    sim = SimpleNamespace(tracks={}, full={})
    with hf.using(hf.TYRES):
        for leaks in ((), ("compounds",)):
            with pytest.raises(Stop):
                pg.holdout_rows(
                    prod,
                    sim,  # type: ignore[arg-type]
                    ["x"],
                    inferred,
                    None,
                    model={"heat_input": {"frame": hf.TYRES}},
                    leaks=leaks,
                    fold_tracks={},
                )
    assert seen == [None, inferred]


def test_the_holdout_scores_the_shipped_model_alone() -> None:
    """It is given the simulation's side always: there is no arm without it."""
    prod = pg.Production(
        root=Path("."),
        sessions=pd.DataFrame({"session_id": ["x"], "layout_id": [LAYOUT_ID]}),
        raw_laps=pd.DataFrame(),
        trained={"x"},
        conditions={},
        targets=pd.DataFrame(),
    )
    assert pg.HOLDOUT_ARMS == ("served",) and set(pg.ARM_NAMES) == {"served"}
    with pytest.raises(ValueError, match="give the loaded `sim`"):
        pg.holdout_rows(prod, None, ["x"], {}, None, model={}, fold_tracks={})


def test_the_mae_with_and_without_an_unknown_compound() -> None:
    from motorsports_data_notebook.tire_model.lapsim.gates import GateReport

    rows = pd.DataFrame(
        {
            "arm": ["served"] * 4,
            "session_id": ["a", "a", "b", "c"],
            "resid_bar": [0.010, -0.020, 0.040, -0.006],
            "compound_known": [True, True, False, True],
            "anchor_kind": ["pit_exit", "first_lap", "pit_exit", "pit_exit"],
        }
    )
    notes = pd.DataFrame(
        {
            "session_id": ["a", "b", "c"],
            "fold_track": ["own", "none", "committed"],
            "compound_known": [True, False, True],
        }
    )
    rep = GateReport("FH", "test")
    pg.report_strictness(rep, rows, notes, ())
    item = rep.items[0]
    # first finite reading: a's 20 mbar; the pit exit: (10 + 40 + 6) / 3
    assert (
        "started from their first finite one: 1 of 4 served rows per draw, in 1 "
        "sessions; MAE 20.00 mbar against 18.67 from the pit exit"
    ) in item.measured
    # two draws of the same rows: counted per draw
    rep2 = GateReport("FH", "test")
    two = pd.concat([rows.assign(draw=0), rows.assign(draw=1)], ignore_index=True)
    pg.report_strictness(rep2, two, notes, ())
    assert "1 of 4 served rows per draw" in rep2.items[0].measured
    # with: (10 + 20 + 40 + 6) / 4 = 19 mbar; without b: (10 + 20 + 6) / 3 = 12 mbar
    assert "served MAE 19.00 mbar with them, 12.00 without" in item.measured
    assert "1 held-out sessions with no compound" in item.measured
    assert "1 held-out sessions on a track of the fold's own (1 with each draw), 1 on none" in (
        item.measured
    )
    assert "Rows of an unknown compound: served 1." in item.detail


# ------------------------------------------- what a run keeps between folds


def _laps_of(root: Path, sid: str) -> list[int]:
    kin = hf.heat_inputs(root, sid, hf.TYRES).kin
    assert kin is not None
    return sorted({int(n) for n in kin.column("lap_num").to_pylist() if n is not None and n > 0})


def test_a_stints_clock_is_its_own_sessions(pair: tuple[Path, Path], tmp_path: Path) -> None:
    """What a worker keeps of a stint for every fold (its clock, the TPMS
    and IR on it) is the same whatever the held-out session is; binned
    with the fold's laying it is what the stint's series binned gives."""
    from motorsports_data_notebook.tire_model import statespace as ss

    clocks, bins = [], []
    for root in pair:
        laps = _laps_of(root, KEPT)
        own = _tracks(root)
        inputs = ss._read_inputs(str(root), KEPT, hf.TYRES)
        kin = inputs.heat.kin.select(["t_session_s", "lap_num", "speed_ms"]).to_pandas()
        clocks.append(ss._stint_clock(kin, inputs.tpms, inputs.surf, laps))
        with (
            hf.using(hf.TYRES),
            hf.laid_on(own),
            ss.reusing_sessions({}),
            ss.storing_inputs(tmp_path / root.name),
        ):
            session = ss._SessionBins(root, KEPT)
            assert session._on_fold() and session.has_series()
            kept = session.bins(laps)
        series = ss._laid_series(inputs, own[LAYOUT_ID])
        assert series is not None and kept is not None
        plain = ss._bin_stint(series, laps)
        assert plain is not None
        for k, v in plain.items():
            if v is None:
                assert kept[k] is None
            else:
                np.testing.assert_array_equal(kept[k], v)
        bins.append(kept)
    a, b = clocks
    assert a is not None and b is not None and a.keys() == b.keys()
    for k in a:
        np.testing.assert_array_equal(a[k], b[k])
    for k in bins[0]:
        if bins[0][k] is not None:
            np.testing.assert_array_equal(bins[0][k], bins[1][k])


def test_a_stints_speeds_are_read_off_its_clock_on_any_track(
    pair: tuple[Path, Path], tmp_path: Path
) -> None:
    """The speed terms read a stint's speed per rolling second and its
    lap ends: kept for the run from its clock, they are what binning the
    stint's series laid on the fold's track gives, on a track made with the
    held-out session or without it."""
    from motorsports_data_notebook.tire_model import statespace as ss

    root = pair[1]
    laps = _laps_of(root, KEPT)
    inputs = ss._read_inputs(str(root), KEPT, hf.TYRES)
    without = _tracks(root)
    every = ft.FoldTracks(root, None, None).of_fold({"2026-01-11_s1"})  # HELD in it
    assert track_identity(without[LAYOUT_ID]) != track_identity(every[LAYOUT_ID])
    kept: dict = {}
    got = []
    for own in (without, every):
        with (
            hf.using(hf.TYRES),
            hf.laid_on(own),
            ss.reusing_sessions(kept),
            ss.storing_inputs(tmp_path / "store"),
        ):
            session = ss._SessionBins(root, KEPT)
            assert session._on_fold() and session.has_series()
            speeds = session.speeds(laps)
        series = ss._laid_series(inputs, own[LAYOUT_ID])
        assert series is not None and speeds is not None
        plain = ss._bin_stint(series, laps)
        assert plain is not None
        for k in ("v", "lap_end"):
            np.testing.assert_array_equal(speeds[k], plain[k])
        got.append(speeds)
    assert any(k[0] == "speeds" for k in kept)
    for k in ("v", "lap_end"):
        np.testing.assert_array_equal(got[0][k], got[1][k])


def test_pace_samples_of_the_laps_asked_are_those_of_every_lap(
    pair: tuple[Path, Path], tmp_path: Path
) -> None:
    """The pace model reads the samples of the laps it simulates alone;
    they are the samples of the same laps read with every other lap, and
    the same whatever the held-out session is."""
    from motorsports_data_notebook.tire_model import pace_sim as ps
    from motorsports_data_notebook.tire_model import statespace as ss

    got = []
    for root in pair:
        own = _tracks(root)
        with (
            hf.using(hf.TYRES),
            hf.laid_on(own),
            ss.storing_inputs(tmp_path / root.name),
        ):
            ps._LAP_CACHE.clear()
            every = ps.load_lap_samples(root)
            asked = ps.LapSamplesOf(root)
            laps = [(KEPT, n) for n in _laps_of(root, KEPT)] + [("nothing_here", 1)]
            asked.want(laps)
            mine = {lap: asked.get(lap) for lap in laps}
        assert any(v is not None for v in mine.values())
        for lap, samples in mine.items():
            want = every.get(lap)
            assert (samples is None) == (want is None)
            if samples is not None and want is not None:
                for name in ("dt_s", "speed_ms", "lat_g", "long_g"):
                    np.testing.assert_array_equal(getattr(samples, name), getattr(want, name))
                assert samples.source == want.source
        got.append(mine)
    for lap, samples in got[0].items():
        other = got[1][lap]
        if samples is not None and other is not None:
            np.testing.assert_array_equal(samples.lat_g, other.lat_g)


def _assembled_one_by_one(rows: pd.DataFrame, one: object) -> smp.CarTables:
    """The car tables with each session's keys put into its own tables
    first, as they were before they were put in once."""
    parts: dict[str, list[pd.DataFrame]] = {n: [] for n in smp.TABLE_NAMES + ("speed_laps",)}
    speed: dict[str, list[np.ndarray]] = {}
    for sid, grp in rows.groupby("session_id", sort=True):
        first = grp.iloc[0]
        got = one(str(sid), grp)  # type: ignore[operator]
        if got is None:
            continue
        traces = speed.setdefault(str(first["layout_id"]), [])
        v_grid = got.pop("speed")
        got.pop("lateral")
        got["speed_laps"]["row"] = sum(len(v) for v in traces) + np.arange(len(v_grid))
        traces.append(np.asarray(v_grid))
        for name, tbl in got.items():
            for i, col in enumerate(("car", "date", "layout_id", "logger_id")):
                tbl.insert(1 + i, col, str(first[col]))
            parts[name].append(tbl)
    return smp.CarTables(
        **{n: pd.concat(f, ignore_index=True) if f else pd.DataFrame() for n, f in parts.items()}
    )


def test_the_session_keys_are_put_in_the_car_tables_once(pair: tuple[Path, Path]) -> None:
    a, _ = pair
    track = smp.load_track(a, LAYOUT_ID, tracks_dir=a / "tracks")
    index = geo.clean_lap_index(a)
    rows = smp.build_laps(index)
    clean = index[index["clean"]]
    store = pg.SignalStore(a)

    def one(sid: str, grp: pd.DataFrame) -> dict[str, pd.DataFrame] | None:
        sig = store.get(sid, LAYOUT_ID, clean[clean["session_id"] == sid])
        return None if sig is None else smp.tables_on(sig, sid, track, grp)

    new = smp.assemble_tables(rows, one)
    old = _assembled_one_by_one(rows, one)
    for name in smp.TABLE_NAMES + ("speed_laps",):
        pd.testing.assert_frame_equal(getattr(new, name), getattr(old, name))


def test_the_dataset_tables_kept_in_a_block_are_handed_out_as_copies(
    pair: tuple[Path, Path],
) -> None:
    from motorsports_data_notebook.tire_model.lapsim import track as trk

    a, _ = pair
    with trk.keeping_traces({}):
        first = geo.load_laps(a)
        first.loc[:, "lap_num"] = -1
        again = geo.load_laps(a)
        sessions = geo.load_sessions(a)
    pd.testing.assert_frame_equal(again, geo.load_laps(a))
    pd.testing.assert_frame_equal(sessions, geo.load_sessions(a))


# ---------------------------------------------- what part 5 takes out of a fold


def _screen(held_change: float) -> pd.DataFrame:
    """A drift screen of 30 sessions' tyres, sound but for one, and the
    held-out session's front-left at ``held_change``."""
    rng = np.random.default_rng(7)
    rows = []
    for i in range(30):
        for c in ("fl", "fr", "rl", "rr"):
            rows.append(
                {
                    "session_id": f"s{i:02d}",
                    "corner": c,
                    "change_pct": float(rng.normal(0.0, 0.3)),
                    "sibling_changes_pct": (0.0, 0.0, 0.0),
                    "n_steady": 10,
                    "span_s": 1200.0,
                }
            )
    rows.append(
        {
            "session_id": "held",
            "corner": "fl",
            "change_pct": held_change,
            "sibling_changes_pct": (0.0, 0.0, 0.0),
            "n_steady": 10,
            "span_s": 1200.0,
        }
    )
    return pd.DataFrame(rows)


def test_the_drift_threshold_is_read_without_the_held_out_session() -> None:
    """The threshold that masks a tyre losing gas moves with every screened
    tyre; read without the held-out session it is the same whatever that
    session's tyres did, and its own tyre is judged against it."""
    from motorsports_data_notebook.tire_model import cleaning as cl

    calm, leaking = _screen(-0.1), _screen(-25.0)
    a = cl.drifting_tpms(calm, without={"held"})
    b = cl.drifting_tpms(leaking, without={"held"})
    assert a["threshold_pct"].iloc[0] == b["threshold_pct"].iloc[0]
    assert not a.loc[a["session_id"] == "held", "flagged"].any()
    assert b.loc[b["session_id"] == "held", "flagged"].all()
    pd.testing.assert_series_equal(
        a.loc[a["session_id"] != "held", "flagged"], b.loc[b["session_id"] != "held", "flagged"]
    )
    # the leak it closes: read over every tyre, the threshold moves with the held-out one
    every_a, every_b = cl.drifting_tpms(calm), cl.drifting_tpms(leaking)
    assert every_a["threshold_pct"].iloc[0] != every_b["threshold_pct"].iloc[0]
    # nothing left out: the threshold of every tyre, as before
    pd.testing.assert_frame_equal(cl.drifting_tpms(calm, without=set()), every_a)


def test_a_folds_fit_reads_the_drift_threshold_without_its_sessions(
    monkeypatch: pytest.MonkeyPatch,
) -> None:
    import motorsports_data_notebook.tire_model.validate as va
    from motorsports_data_notebook.tire_model import cleaning as cl

    seen: list[frozenset[str]] = []

    def fit(root, ids, frame):  # type: ignore[no-untyped-def]
        seen.append(cl._HELD_OUT["ids"])
        return {}

    monkeypatch.setattr(va, "_fit_fold", fit)
    pg.fold_model(Path("."), ["x", "y"], heat_frame=hf.SENSOR)
    pg.fold_model(Path("."), ["x", "y"], heat_frame=hf.SENSOR, leaks=("cleaning",))
    assert seen == [frozenset({"x", "y"}), frozenset()]
    assert cl._HELD_OUT["ids"] == frozenset()


def _empty_prep() -> object:
    from motorsports_data_notebook.tire_model.validate import FoldLaps

    flying = pd.DataFrame(
        {
            "session_id": ["x"],
            "lap_num": [2],
            "car": ["car"],
            "track_canonical": ["track"],
            "condition": ["dry"],
        }
    )
    return FoldLaps(flying, flying, {}, {"x": 60.0}, {}, {}, frozenset({"x"}))


def _prod(tmp_path: Path) -> pg.Production:
    return pg.Production(
        root=tmp_path,
        sessions=pd.DataFrame(
            {"session_id": ["x"], "layout_id": [LAYOUT_ID], "car": ["car"], "date": ["2026-01-10"]}
        ),
        raw_laps=pd.DataFrame(),
        trained={"x"},
        conditions={},
        targets=pd.DataFrame(),
    )


def test_a_fold_that_scores_nothing_adds_no_rows(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    import motorsports_data_notebook.tire_model.validate as va

    monkeypatch.setattr(va, "_prepare_fold_laps", lambda *a, **k: _empty_prep())
    monkeypatch.setattr(va, "_score_fold_laps", lambda *a, **k: pd.DataFrame())
    monkeypatch.setattr(pg, "_lap_kinds", lambda root, laps: {})
    monkeypatch.setattr(pg.ho, "shares_of", lambda model: {})  # no car model
    with hf.using(hf.TYRES):
        rows, notes = pg.holdout_rows(
            _prod(tmp_path),
            SimpleNamespace(tracks={}, full={}),  # type: ignore[arg-type]
            ["x"],
            {},
            None,
            model={"heat_input": {"frame": hf.TYRES}},
            fold_tracks={},
        )
    assert rows.empty and "compound_known" in rows.columns
    assert list(notes["session_id"]) == ["x"]
    assert not notes["served"].iloc[0] and notes["why"].iloc[0] == "no track or no car model"


def test_a_held_layout_without_a_fold_track_has_no_simulated_row(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """A layout whose committed track is the run's but where the fold has
    no track of its own: no simulated row, never the run's track (built
    with the held-out sessions)."""
    import types

    import motorsports_data_notebook.tire_model.validate as va

    monkeypatch.setattr(va, "_prepare_fold_laps", lambda *a, **k: _empty_prep())
    monkeypatch.setattr(va, "_score_fold_laps", lambda *a, **k: pd.DataFrame())
    monkeypatch.setattr(pg, "_lap_kinds", lambda root, laps: {})
    monkeypatch.setattr(pg.ho, "shares_of", lambda model: {"car": object()})

    def never(*a, **k):  # type: ignore[no-untyped-def]
        raise AssertionError("a strict fold reached the run's track")

    monkeypatch.setattr(pg, "track_without", never)
    monkeypatch.setattr(pg, "seen_cell", never)
    sim = types.SimpleNamespace(tracks={LAYOUT_ID: object()}, full={"car": object()})
    for own in ({}, {LAYOUT_ID: None}):
        with hf.using(hf.TYRES):
            _, notes = pg.holdout_rows(
                _prod(tmp_path),
                sim,  # type: ignore[arg-type]
                ["x"],
                {},
                None,
                model={"heat_input": {"frame": hf.TYRES}},
                fold_tracks=own,
            )
        assert notes["why"].iloc[0].startswith("no track of the fold's own")
        assert not notes["served"].iloc[0]


def _served_rows(*tables: str) -> dict:
    """A served model's simulated rows of ``tables`` at (track, car, dry)."""
    rows = {
        "g2_typ_by_track_car_cond": {"g2_typ": 4.0},
        "lap_time_typ_by_track_car_cond": {"lap_time_typ_s": 60.0},
        "outlap_typ_by_track_car_cond": {"outlap_moving_s": 90.0, "outlap_g2": 1.0},
    }
    cell = {"track_canonical": "track", "car": "car", "condition": "dry", "source": "sim"}
    model: dict = {"heat_input": {"frame": hf.TYRES}}
    for t in rows:
        model[t] = [{**cell, **rows[t]}] if t in tables else []
    return model


@pytest.fixture
def served_fold(tmp_path: Path, monkeypatch: pytest.MonkeyPatch):  # type: ignore[no-untyped-def]
    """A fold of one held-out session (x: car at track, dry) whose cell the
    simulated stack serves as the test says (``serve``: what
    ``serve_cell`` returns), and the scorer's calls."""
    import motorsports_data_notebook.tire_model.validate as va

    calls: list[dict] = []

    def score(prep, model, **kwargs):  # type: ignore[no-untyped-def]
        calls.append({"model": model, **kwargs})
        return pd.DataFrame({"session_id": ["x"], "lap_num": [2], "resid_bar": [0.01]})

    cell = SimpleNamespace(
        factors={},
        source=lambda *a: SimpleNamespace(status=lambda typed: "ok"),
        use=lambda kind, raw, cond="dry": 0.9,
        out_uses=lambda kind, raw: {"dry": 0.5},
    )
    monkeypatch.setattr(va, "_prepare_fold_laps", lambda *a, **k: _empty_prep())
    monkeypatch.setattr(va, "_score_fold_laps", score)
    monkeypatch.setattr(pg, "_lap_kinds", lambda root, laps: {})
    monkeypatch.setattr(pg.ho, "shares_of", lambda model: {"car": object()})
    monkeypatch.setattr(pg.cm, "family_of", lambda car: "family")
    monkeypatch.setattr(pg.cm, "powertrain_of", lambda car, date: "stock")
    monkeypatch.setattr(pg, "fold_sim", lambda *a, **k: object())
    monkeypatch.setattr(pg, "fold_drive", lambda *a, **k: object())
    monkeypatch.setattr(pg, "seen_cell", lambda *a, **k: cell)
    served: dict = {}

    def run(model: dict, how: dict[str, str]) -> tuple[pd.DataFrame, pd.DataFrame]:
        served.clear()
        monkeypatch.setattr(pg.srv, "serve_cell", lambda *a, **k: (model, how))
        with hf.using(hf.TYRES):
            return pg.holdout_rows(
                _prod(tmp_path),
                SimpleNamespace(tracks={}, full={}, root=tmp_path),  # type: ignore[arg-type]
                ["x"],
                {},
                None,
                model={"heat_input": {"frame": hf.TYRES}},
                fold_tracks={LAYOUT_ID: object()},  # type: ignore[dict-item]
                signals=SimpleNamespace(),  # type: ignore[arg-type]
            )

    return run, calls


def test_the_served_arm_is_scored_through_the_one_lookup(served_fold) -> None:  # type: ignore[no-untyped-def]
    """A session whose served cell the lookup answers is scored on the served
    model with the shipped calculators' inputs, its rows the served arm's."""
    from motorsports_data_notebook.tire_model.validate import shipped_lap_inputs

    run, calls = served_fold
    from motorsports_data_notebook.tire_model.predict import ENTRY_TABLES

    model = _served_rows(*ENTRY_TABLES)
    rows, notes = run(model, {"dry": "sim"})
    (call,) = calls
    assert call["lap_inputs_fn"] is shipped_lap_inputs
    assert call["session_ids"] == ["x"] and call["model"] is model
    assert set(rows["arm"]) == {"served"} and len(rows) == 1
    assert bool(notes["served"].iloc[0]) and notes["why"].iloc[0] == ""
    assert notes["table_status"].iloc[0] == "ok"
    assert not {"table", "direct", "direct_setup"} & set(notes.columns)
    assert not [c for c in notes.columns if c.startswith("served_")]


def test_a_session_the_shipped_model_does_not_answer_has_no_rows_and_says_why(
    served_fold,
) -> None:  # type: ignore[no-untyped-def]
    """No simulated entry for the session's condition, or a served cell with
    no out-lap row: no prediction, so no rows, never a fallback or a crash."""
    run, calls = served_fold
    why = "the dry fed use (0.950) is outside the pace table's knots"
    rows, notes = run(_served_rows(), {"dry": why})
    assert rows.empty and not calls
    assert not notes["served"].iloc[0]
    assert notes["why"].iloc[0] == f"no prediction: {why}"
    rows, notes = run(
        _served_rows("g2_typ_by_track_car_cond", "lap_time_typ_by_track_car_cond"),
        {"dry": "sim"},
    )
    assert rows.empty and not calls and not notes["served"].iloc[0]
    assert notes["why"].iloc[0] == (
        "no prediction: no simulated outlap_typ_by_track_car_cond row for car at track (dry)"
    )


def test_a_served_cell_without_its_simulated_heat_is_a_bug(served_fold) -> None:  # type: ignore[no-untyped-def]
    run, _ = served_fold
    with pytest.raises(RuntimeError, match="no simulated heat row"):
        run(_served_rows("lap_time_typ_by_track_car_cond"), {"dry": "sim"})


def _same_track(a: object, b: object) -> bool:
    """Field by field, every array's dtype and bytes, every other field's
    pickle."""
    import pickle

    for name, value in vars(a).items():
        other = getattr(b, name)
        if isinstance(value, np.ndarray):
            if value.dtype != other.dtype or value.tobytes() != other.tobytes():
                return False
        elif pickle.dumps(value) != pickle.dumps(other):
            return False
    return vars(a).keys() == vars(b).keys()


def test_a_fold_track_another_worker_built_is_read_from_the_runs_store(
    pair: tuple[Path, Path], tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """Workers of one run share their fold tracks through its store: a
    track read back is the one its builder holds, to the last bit; a fold
    of other sessions left builds its own; two workers writing the same
    key leave one complete file of the same track."""
    root = pair[1]
    store = tmp_path / "fold_tracks"
    built = []
    real = ft.fold_track

    def counting(*args, **kwargs):  # type: ignore[no-untyped-def]
        built.append(args[1])
        return real(*args, **kwargs)

    monkeypatch.setattr(ft, "fold_track", counting)
    first = ft.FoldTracks(root, None, None, store=store).of_fold({HELD})
    again = ft.FoldTracks(root, None, None, store=store).of_fold({HELD})
    assert built == [LAYOUT_ID]
    assert _same_track(first[LAYOUT_ID], again[LAYOUT_ID])
    assert track_identity(first[LAYOUT_ID]) == track_identity(again[LAYOUT_ID])
    alone = ft.FoldTracks(root, None, None).of_fold({HELD})
    assert _same_track(alone[LAYOUT_ID], first[LAYOUT_ID])
    other = ft.FoldTracks(root, None, None, store=store).of_fold({KEPT})
    assert built == [LAYOUT_ID] * 3  # the one without a store, and the other fold's
    assert track_identity(other[LAYOUT_ID]) != track_identity(first[LAYOUT_ID])
    # a worker that built the same key at the same time writes over the file
    key = (LAYOUT_ID, ft.sessions_left(geo.clean_lap_index(root, without={HELD}), LAYOUT_ID))
    racer = ft.FoldTracks(root, None, None, store=store)
    racer.store = tmp_path / "elsewhere"  # it did not see the file
    racer._stored(key, lambda: alone[LAYOUT_ID])
    (written,) = list((tmp_path / "elsewhere").iterdir())
    (kept,) = [p for p in store.iterdir() if p.name == written.name]
    written.replace(kept)
    late = ft.FoldTracks(root, None, None, store=store).of_fold({HELD})
    assert built == [LAYOUT_ID] * 3
    assert _same_track(late[LAYOUT_ID], first[LAYOUT_ID])
    assert not list(store.glob("*.part"))


def test_the_traces_read_at_a_runs_start_are_those_a_fold_reads(
    pair: tuple[Path, Path], tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    """The run's processes read every session's lap traces and pit out-laps
    into its store at its start, a share each (``fill_traces``), each
    session's GPS once; a fold's tracks then read no session's GPS and are
    the tracks built reading every session from its file. A file of the
    store is checked against what it is asked for."""
    from motorsports_data_notebook.tire_model.lapsim import track as trk

    root = pair[1]
    plain = ft.FoldTracks(root, None, None).of_fold({HELD})
    store = tmp_path / "traces"
    reads: list[str] = []
    real = geo.load_session_geometry

    def counted(root_, sid, layout):  # type: ignore[no-untyped-def]
        reads.append(sid)
        return real(root_, sid, layout)

    monkeypatch.setattr(geo, "load_session_geometry", counted)
    filled = [ft.fill_traces(root, None, store, part, 3) for part in range(3)]
    sessions = sorted(f"2026-01-1{i}_s{i}" for i in range(4))
    assert sum(filled) == 4 and sorted(reads) == sessions
    assert len(list(store.glob("*.pickle"))) == 8 and not list(store.glob("*.part"))
    reads.clear()
    assert sum(ft.fill_traces(root, None, store) for _ in range(2)) == 8 and not reads
    with trk.keeping_traces({}, store=store):
        kept = ft.FoldTracks(root, None, None).of_fold({HELD})
        whole = ft.FoldTracks(root, None, None).of_fold({KEPT})
    assert not reads
    assert _same_track(plain[LAYOUT_ID], kept[LAYOUT_ID])
    assert _same_track(ft.FoldTracks(root, None, None).of_fold({KEPT})[LAYOUT_ID], whole[LAYOUT_ID])
    # a file under another name is refused: every file holds the next one's
    # (the names hash the root, so which ones a fold reads changes per run)
    files = sorted(store.glob("*.pickle"))
    held = [f.read_bytes() for f in files]
    for f, other in zip(files, held[1:] + held[:1]):
        f.write_bytes(other)
    with trk.keeping_traces({}, store=store), pytest.raises(RuntimeError, match="trace store"):
        ft.FoldTracks(root, None, None).of_fold({HELD})
