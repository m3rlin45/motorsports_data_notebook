"""Per-second (1 Hz) fit: parameter recovery on synthetic stints."""

from __future__ import annotations

from collections import OrderedDict

from collections.abc import Iterator
from pathlib import Path

import numpy as np
import pandas as pd
import pyarrow as pa
import pytest

from motorsports_data_notebook.tire_model import heat_frame
from motorsports_data_notebook.tire_model import statespace as ss
from motorsports_data_notebook.tire_model.cleaning import mask_stale_session_prefix
from motorsports_data_notebook.tire_model.energy_balance import P_ATM_BAR, T_ZERO_C_TO_K
from tests._timeseries_fixture import write_session_timeseries

CORNERS = ("fl", "fr", "rl", "rr")
TRUE_K = 30.0
TRUE_TAU = 300.0
T_EFF = 25.0
T_START = 28.0
P_START = 1.80
LAP_S = 60
HZ = 5


@pytest.fixture(autouse=True)
def _sensor_frame() -> Iterator[None]:
    with heat_frame.using(heat_frame.SENSOR):
        yield


def _make_stint(
    root: Path,
    sid: str,
    track: str,
    n_laps: int,
    *,
    quantise: bool,
    drop_laps: set[int] = frozenset(),
    p_start: float = P_START,
    p_exp: float = 0.0,
    kappa: float = 0.0,
    discard_windows: tuple[int, ...] = (),
) -> pd.DataFrame:
    n_s = n_laps * LAP_S
    t_1hz = np.arange(n_s)
    g2 = 0.4 + 0.8 * np.sin(2 * np.pi * t_1hz / LAP_S) ** 2  # constant within each second
    a, b = TRUE_K / TRUE_TAU, 1.0 / TRUE_TAU
    T = np.empty(n_s + 1)
    T[0] = T_START
    for i in range(n_s):
        p_abs = (p_start + P_ATM_BAR) * (T[i] + T_ZERO_C_TO_K) / (T_START + T_ZERO_C_TO_K)
        pf = (ss.P_REF_ABS_BAR / p_abs) ** p_exp
        teq = T_EFF + a * g2[i] * pf / b
        T[i + 1] = teq + (T[i] - teq) * np.exp(-b)
    # gas-law pressure from the anchor (T_START, p_start), sampled at 5 Hz;
    # read at speed it sits below the gas-law value by (1 + κ v²)
    # speed varies on a different period from g² so κ is separable from K/τ
    v_1hz = 15.0 + 25.0 * np.cos(2 * np.pi * t_1hz / (0.37 * LAP_S)) ** 2
    t_k = T[:-1] + T_ZERO_C_TO_K
    p = (p_start + P_ATM_BAR) * t_k / (T_START + T_ZERO_C_TO_K) / (1 + kappa * v_1hz**2) - P_ATM_BAR
    p_true = p.copy()
    if quantise:
        p = np.round(p / 0.03) * 0.03
    rows = []
    for i in range(n_s):
        lap = i // LAP_S
        for k in range(HZ):
            rows.append(
                {
                    "session_id": sid,
                    "lap_num": lap,
                    "sample_idx": i * HZ + k,
                    "t_session_s": i + k / HZ,
                    "speed_ms": v_1hz[i] if kappa else 25.0,
                    "lat_g": np.sqrt(g2[i]),
                    "long_g": 0.0,
                    **{f"tpms_press_{c}_bar": p[i] for c in CORNERS},
                }
            )
    ts = pd.DataFrame(rows)
    windows = ""
    if discard_windows:
        n_win = int(np.ceil(n_s / 20.0))
        windows = "".join("D" if i in discard_windows else "I" for i in range(n_win))
        w = np.floor(ts["t_session_s"].to_numpy() / 20.0).astype(int)
        ts.loc[np.isin(w, discard_windows), "lat_g"] = 4.0
    write_session_timeseries(root, sid, ts, windows=windows)
    masked = mask_stale_session_prefix(pa.Table.from_pandas(ts[["tpms_press_fl_bar"]]))
    pm = masked.column("tpms_press_fl_bar").to_numpy(zero_copy_only=False)
    k0 = int(np.argmax(np.isfinite(pm)))
    i0 = k0 // HZ
    t_anchor_s = float(ts["t_session_s"].iloc[k0])
    laps = pd.DataFrame(
        {
            "session_id": sid,
            "stint_id": 1,
            "lap_num": [l for l in range(n_laps) if l not in drop_laps],
            "car": "FJ",
            "track_canonical": track,
            "condition": "dry",
            "t_eff_c": T_EFF,
        }
    )
    for c in CORNERS:
        laps[f"t_anchor_{c}"] = t_anchor_s
        laps[f"t_start_{c}"] = float(T[i0])
        laps[f"p_start_{c}"] = float(p_true[i0])  # first live reading (at its speed)
    return laps


@pytest.mark.parametrize("quantise", [False, True])
def test_recovers_tau_and_k(tmp_path: Path, quantise: bool) -> None:
    laps = pd.concat(
        [
            _make_stint(tmp_path, "s_tsukuba", "tsukuba_2000", 12, quantise=quantise),
            _make_stint(tmp_path, "s_fuji", "fuji", 12, quantise=quantise),
        ],
        ignore_index=True,
    )
    stints = ss.build_stint_series(tmp_path, laps)
    fit = ss.fit_cells(stints, v_corr=True)
    tol = 0.03 if not quantise else 0.08
    assert 0.0 <= fit.kappa["FJ"] <= ss.KAPPA_BOUNDS[1]  # constant speed: κ cancels, fit unaffected
    for c in CORNERS:
        a, b = fit.ab[("FJ", c, "dry")]
        assert 1.0 / b == pytest.approx(TRUE_TAU, rel=tol)
        assert a / b == pytest.approx(TRUE_K, rel=tol)


def test_dropped_mid_stint_lap_keeps_the_clock(tmp_path: Path) -> None:
    laps = pd.concat(
        [
            _make_stint(
                tmp_path, "s_tsukuba", "tsukuba_2000", 12, quantise=False, drop_laps={4, 5}
            ),
            _make_stint(tmp_path, "s_fuji", "fuji", 12, quantise=False, drop_laps={3}),
        ],
        ignore_index=True,
    )
    stints = ss.build_stint_series(tmp_path, laps)
    assert [s.n_laps for s in stints] == [10, 11]
    assert len(stints[0].g2) == 12 * LAP_S  # clock spans the dropped laps
    assert np.isnan(stints[0].obs[4 * LAP_S : 6 * LAP_S, 0]).all()  # not scored there
    fit = ss.fit_cells(stints)
    a, b = fit.ab[("FJ", "fl", "dry")]
    assert 1.0 / b == pytest.approx(TRUE_TAU, rel=0.03)
    assert a / b == pytest.approx(TRUE_K, rel=0.03)


def test_recovers_pressure_exponent(tmp_path: Path) -> None:
    true_n = 1.2
    laps = pd.concat(
        [
            _make_stint(
                tmp_path, "s_lo", "tsukuba_2000", 12, quantise=False, p_start=1.2, p_exp=true_n
            ),
            _make_stint(
                tmp_path, "s_hi", "tsukuba_2000", 12, quantise=False, p_start=2.0, p_exp=true_n
            ),
            _make_stint(tmp_path, "s_fuji", "fuji", 12, quantise=False, p_start=1.6, p_exp=true_n),
        ],
        ignore_index=True,
    )
    stints = ss.build_stint_series(tmp_path, laps)
    fit = ss.fit_cells(stints, p_mode="instant")
    assert fit.p_exp == pytest.approx(true_n, abs=0.05)
    a, b = fit.ab[("FJ", "fl", "dry")]
    assert 1.0 / b == pytest.approx(TRUE_TAU, rel=0.03)
    assert a / b == pytest.approx(TRUE_K, rel=0.03)
    # Without the pressure term the same data cannot be explained by one gain.
    plain = ss.fit_cells(stints)
    assert plain.cost_dry > 20 * fit.cost_dry


def test_recovers_speed_pressure_constant(tmp_path: Path) -> None:
    true_kappa = 8e-6
    laps = pd.concat(
        [
            _make_stint(tmp_path, "s_a", "tsukuba_2000", 12, quantise=False, kappa=true_kappa),
            _make_stint(tmp_path, "s_b", "fuji", 12, quantise=False, kappa=true_kappa),
        ],
        ignore_index=True,
    )
    stints = ss.build_stint_series(tmp_path, laps)
    fit = ss.fit_cells(stints, v_corr=True)
    assert fit.kappa["FJ"] == pytest.approx(true_kappa, rel=0.1)
    a, b = fit.ab[("FJ", "fl", "dry")]
    assert 1.0 / b == pytest.approx(TRUE_TAU, rel=0.03)
    assert a / b == pytest.approx(TRUE_K, rel=0.03)
    terms = ss.stint_speed_terms(tmp_path, laps)
    assert len(terms) == 24 and terms["speed_end_ms"].between(14.0, 41.0).all()
    assert terms["speed_anchor_fl_ms"].notna().all()


def test_segment_scored_reanchors_after_each_hole() -> None:
    n = 400
    scored = np.zeros(n, dtype=bool)
    scored[20:] = True
    valid = np.ones(n, dtype=bool)
    valid[100:120] = False  # a 20 s hole
    valid[300:320] = False  # another, leaving 320..399 (80 s) after it
    scored &= valid
    out, anchor = ss._segment_scored(scored, valid)
    assert (anchor[:100] == -1).all()  # the stretch before the first hole: pit-exit anchor
    assert (anchor[120:300] == 120).all() and (anchor[320:] == 320).all()
    assert out[120:300].all() and out[320:].all() and not out[100:120].any()
    # a stretch too short to score is dropped
    valid2 = valid.copy()
    valid2[150:160] = False  # splits 120..299 into 30 s and 140 s
    out2, anchor2 = ss._segment_scored(scored & valid2, valid2)
    assert not out2[120:150].any() and (anchor2[160:300] == 160).all()


def test_fit_trains_around_a_discarded_window(tmp_path: Path) -> None:
    laps = pd.concat(
        [
            _make_stint(
                tmp_path, "s_tsukuba", "tsukuba_2000", 12, quantise=False, discard_windows=(9,)
            ),
            _make_stint(tmp_path, "s_fuji", "fuji", 12, quantise=False, discard_windows=(5, 20)),
        ],
        ignore_index=True,
    )
    stints = ss.build_stint_series(tmp_path, laps)
    s = stints[0]
    assert s.valid is not None and s.seg_anchor is not None
    assert not s.valid[180:200].any() and s.valid[:180].all() and s.valid[200:].all()
    assert np.isnan(s.obs[180:200, 0]).all()  # the hole is not scored
    assert (s.seg_anchor[:180, 0] == -1).all() and (s.seg_anchor[200:, 0] == 200).all()
    assert np.nanmax(s.g2) < 3.0  # the 4 g garbage never reaches the heat input
    fit = ss.fit_cells(stints)
    for c in CORNERS:
        a, b = fit.ab[("FJ", c, "dry")]
        assert 1.0 / b == pytest.approx(TRUE_TAU, rel=0.03)
        assert a / b == pytest.approx(TRUE_K, rel=0.03)
    # the laps holding a hole have no per-lap heat row
    comp = ss.lap_heat_components(stints)
    holed = comp[comp["session_id"] == "s_tsukuba"]["lap_num"].unique()
    assert 180 // LAP_S not in holed and 0 in holed


@pytest.mark.parametrize("refined", [False, True])
def test_lap_holes_survive_the_rolling_clock(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch, refined: bool
) -> None:
    # The start of each lap shares a rolling second with the previous lap.
    t = np.arange(0.0, 420.0, 0.25)
    lap = np.maximum(0, np.floor((t - 0.5) / 60)).astype(int)
    gone = np.isin(t, [60.5, 180.5, 300.5])
    hard = t == 180.5
    speed = np.full(len(t), 20.0)
    speed[hard] = np.nan
    speed[t == 300.5] = ss.MOVING_SPEED_MS
    lat = np.where(gone, np.nan, 1.0)
    lng = np.where(gone, np.nan, 0.1)
    kin = pa.table(
        {
            "t_session_s": t,
            "lap_num": lap,
            "speed_ms": speed,
            "lat_g": lat,
            "long_g": lng,
            "lat_source": np.where(gone, "discard", "tyres"),
        }
    )
    if refined:
        kin = kin.append_column("hard_discard", pa.array(hard))
    tpms = pd.DataFrame({"t_session_s": t, "lap_num": lap, "tpms_press_fl_bar": 1.8 + t / 1000})
    inputs = ss.SessionInputs(heat_frame.HeatInputs("s", heat_frame.TYRES, kin), tpms, None)
    track = object()
    monkeypatch.setattr(ss, "_read_inputs", lambda *args: inputs)
    monkeypatch.setattr(ss, "_placed", lambda *args: ("track", track))
    monkeypatch.setattr(heat_frame, "lay_heat", lambda *args: kin)
    monkeypatch.setattr(heat_frame, "laid_rows", lambda *args: (lat, lng, ~gone, gone))
    laps = pd.DataFrame(
        {
            "session_id": "s",
            "stint_id": 1,
            "lap_num": np.arange(7),
            "car": "FJ",
            "track_canonical": "tsukuba_2000",
            "condition": "dry",
            "t_eff_c": T_EFF,
        }
    )
    for c in CORNERS:
        laps[f"t_anchor_{c}"] = 0.0
        laps[f"t_start_{c}"] = T_START
        laps[f"p_start_{c}"] = P_START
    share = {"FJ": ss.ShareParams(0.5, 1.0, 1.0, 0.6, 0.0, 1.0, 1.0)}
    with heat_frame.using(heat_frame.TYRES), heat_frame.laid_on({"tsukuba_2000": track}):
        direct = ss.build_stint_series(tmp_path, laps)
        with ss.reusing_sessions() as memo:
            assert ss._SessionBins(tmp_path, "s")._on_fold()
            cached = ss.build_stint_series(tmp_path, laps)
            assert any(k[0] == "clock" for k in memo)
            reused = ss.build_stint_series(tmp_path, laps)
    # The legacy comparison keeps its bin-only exclusions. Refined heat
    # withholds every lap containing a discarded sample, even if that sample
    # had no rolling time, as well as laps assigned the affected bins.
    expected = {6} if refined else {1, 2, 3, 4, 5, 6}
    for stints in (direct, cached, reused):
        s = stints[0]
        assert s.valid is not None
        assert set(np.flatnonzero(~s.valid)) == ({60, 180, 300} if refined else {60})
        assert set(ss.lap_heat_components(stints)["lap_num"]) == expected
        assert set(ss.lap_heat_share(stints, share)["lap_num"]) == expected


RAIN_TAU_S = 200.0  # short wet τ: the heat terms grow like exp(t / τ) through a stint
RAIN_STINT_S = 3500  # an hour's stint: exponents up to ~17.5, as in the rain design


def _bare_stint(
    sid: str, n: int, t_start: float, seg_anchor: np.ndarray | None = None
) -> ss.StintSeries:
    """A stint with only what :class:`ss._Design` reads to lay out its rows."""
    return ss.StintSeries(
        session_id=sid,
        stint_id=1,
        car="FJ",
        track="tsukuba_2000",
        condition="wet",
        t_eff_c=T_EFF,
        g2=np.ones(n),
        v=np.full(n, 25.0),
        surf=np.full((n, 4), np.nan),
        surf_zone_range=np.full((n, 4), np.nan),
        obs=np.full((n, 4), 30.0),
        anchor_idx=np.zeros(4, dtype=int),
        t_start=np.full(4, t_start),
        p_start=np.full(4, P_START),
        n_laps=n // LAP_S,
        lap_ends=np.arange(n) % LAP_S == LAP_S - 1,
        seg_anchor=seg_anchor,
    )


def _lap_inputs(n: int, seed: int) -> tuple[np.ndarray, np.ndarray, np.ndarray]:
    rng = np.random.default_rng(seed)
    b = np.broadcast_to(1.0 / (RAIN_TAU_S * rng.uniform(0.9, 1.1, 4)), (n, 4)).copy()
    q_lap = rng.uniform(0.5, 1.5, (int(np.ceil(n / LAP_S)), 4))
    q = np.repeat(q_lap, LAP_S, axis=0)[:n]
    return b, q, np.full((n, 4), T_EFF)


def _rain_design(n_before: int) -> tuple[ss._Design, list[np.ndarray]]:
    stints = [_bare_stint(f"s{i}", RAIN_STINT_S, 20.0 + i % 7) for i in range(n_before)]
    stints.append(_bare_stint("x", RAIN_STINT_S, T_START))
    d = ss._Design(stints, [("FJ", "wet")], {})
    parts = [_lap_inputs(RAIN_STINT_S, seed) for seed in [*range(1, n_before + 1), 0]]
    return d, [np.concatenate([p[k] for p in parts]) for k in range(3)]


def test_integrate_is_local_to_the_stint() -> None:
    a = TRUE_K / TRUE_TAU
    alone, (b1, q1, te1) = _rain_design(0)
    T_alone = alone._integrate(np.full_like(b1, a), b1, q1, te1)
    many, (b, q, te) = _rain_design(30)
    T_many = many._integrate(np.full_like(b, a), b, q, te)
    np.testing.assert_array_equal(T_many[-RAIN_STINT_S:], T_alone)


def test_integrate_matches_the_closed_form_in_a_large_design() -> None:
    a = TRUE_K / TRUE_TAU
    n_before = 30
    d, (b, q, te) = _rain_design(n_before)
    T = d._integrate(np.full_like(b, a), b, q, te)
    worst = 0.0
    for i in range(n_before + 1):
        rows = slice(i * RAIN_STINT_S, (i + 1) * RAIN_STINT_S)
        bb, qq, tt = b[rows], q[rows], te[rows]
        ref = np.empty_like(bb)
        t_lap = d.t0[rows][0].copy()
        for k0 in range(0, RAIN_STINT_S, LAP_S):
            k = np.arange(min(LAP_S, RAIN_STINT_S - k0))[:, None]
            teq = tt[k0] + a * qq[k0] / bb[k0]
            ref[k0 : k0 + k.size] = teq + (t_lap - teq) * np.exp(-bb[k0] * k)
            t_lap = teq + (t_lap - teq) * np.exp(-bb[k0] * k.size)
        worst = max(worst, float(np.max(np.abs(T[rows] - ref))))
    assert worst < 1e-9


def test_sum_blocks_restart_at_stints_and_never_split_a_segment() -> None:
    n = 400
    seg = np.full((n, 4), -1, dtype=int)
    seg[320:] = 330  # the last stretch, re-anchored on its first scored second
    stints = [_bare_stint("a", n, T_START, seg), _bare_stint("b", 300, T_START)]
    d = ss._Design(stints, [("FJ", "wet")], {})
    for j, edges in enumerate(d.sum_blocks):
        assert edges[0] == 0 and edges[-1] == 700
        assert {320, 400} <= set(edges)  # the stretch after the hole, the second stint
        block = np.searchsorted(edges, np.arange(700), side="right")
        np.testing.assert_array_equal(block, block[d.seg_start[:, j]])


def _three_sessions(root: Path) -> pd.DataFrame:
    return pd.concat(
        [
            _make_stint(root, "s_x", "tsukuba_2000", 6, quantise=False, kappa=8e-6),
            _make_stint(root, "s_y", "fuji", 6, quantise=True, discard_windows=(3,)),
            _make_stint(root, "s_z", "fuji", 5, quantise=False, drop_laps={2}),
        ],
        ignore_index=True,
    )


def _fold(root: Path, laps: pd.DataFrame, held: str) -> dict:
    own = laps[laps["session_id"] != held].reset_index(drop=True)
    stints = ss.build_stint_series(root, own)
    return {
        "stints": stints,
        "fit": ss.fit_cells(stints, v_corr=True),
        "terms": ss.stint_speed_terms(root, own),
    }


def _same(a: object, b: object) -> None:
    if isinstance(a, np.ndarray):
        assert isinstance(b, np.ndarray) and a.dtype == b.dtype and a.shape == b.shape
        assert a.tobytes() == b.tobytes()
    elif isinstance(a, pd.DataFrame):
        pd.testing.assert_frame_equal(a, b, check_exact=True)
    elif isinstance(a, dict):
        assert isinstance(b, dict) and list(a) == list(b)
        for k in a:
            _same(a[k], b[k])
    elif isinstance(a, (list, tuple)):
        assert isinstance(b, type(a)) and len(a) == len(b)
        for x, y in zip(a, b):
            _same(x, y)
    elif hasattr(a, "__dataclass_fields__"):
        assert type(a) is type(b)
        for name in a.__dataclass_fields__:
            _same(getattr(a, name), getattr(b, name))
    elif isinstance(a, float) and np.isnan(a):
        assert isinstance(b, float) and np.isnan(b)
    else:
        assert a == b


class TestReusingSessions:

    def test_reused_bins_are_the_uncached_ones(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        laps = _three_sessions(tmp_path)
        plain = _fold(tmp_path, laps, held="s_z")
        loads: list[str] = []
        real = ss._session_inputs

        def counted(root_str: str, session_id: str, frame: str) -> ss.SessionInputs:
            loads.append(session_id)
            return real(root_str, session_id, frame)

        binned: list[list[int]] = []
        real_bin = ss._bin_stint

        def counted_bin(ts, lap_nums, *args):  # type: ignore[no-untyped-def]
            binned.append(list(lap_nums))
            return real_bin(ts, lap_nums, *args)

        monkeypatch.setattr(ss, "_session_inputs", counted)
        monkeypatch.setattr(ss, "_bin_stint", counted_bin)
        monkeypatch.setattr(ss, "_SERIES", OrderedDict())
        with ss.reusing_sessions() as memo:
            first = _fold(tmp_path, laps, held="s_z")
            n_first, n_binned = len(loads), len(binned)
            again = _fold(tmp_path, laps, held="s_z")
            assert n_binned > 0 and len(binned) == n_binned  # the second fold bins nothing
            # a stint handed out is a copy: changing it changes nothing kept
            again["stints"][0].g2[:] = -1.0
            third = _fold(tmp_path, laps, held="s_z")
        assert n_first > 0 and len(loads) == n_first  # read once, then from the memo
        assert any(k[0] == "bins" for k in memo)
        _same(plain, first)
        _same(plain, third)
        # outside a block nothing is kept
        assert ss._REUSE is None

    def test_the_key_holds_the_laps_the_binning_and_the_frame(self, tmp_path: Path) -> None:
        laps = _three_sessions(tmp_path)
        with ss.reusing_sessions() as memo:
            ss.build_stint_series(tmp_path, laps, ss.PHYSICAL_HEAT_INPUT)
            ss.stint_speed_terms(tmp_path, laps)
            fewer = laps[~((laps["session_id"] == "s_x") & (laps["lap_num"] == 5))]
            ss.build_stint_series(tmp_path, fewer, ss.PHYSICAL_HEAT_INPUT)
        bins = [k for k in memo if k[0] == "bins"]
        frames = {k[3] for k in bins}
        assert frames == {heat_frame.SENSOR}
        x_laps = {k[5] for k in bins if k[2] == "s_x"}
        assert x_laps == {tuple(range(6)), tuple(range(5))}
        assert len({k[6] for k in bins}) == 2  # the fit's heat input and the speed terms'

    def test_a_warm_memo_carries_nothing_of_a_held_out_session(self, tmp_path: Path) -> None:
        import pickle
        import subprocess
        import sys

        laps = _three_sessions(tmp_path)
        with ss.reusing_sessions():
            _fold(tmp_path, laps, held="s_z")  # fold A: s_x in its fit
            warm = _fold(tmp_path, laps, held="s_x")  # fold B
        laps.to_pickle(tmp_path / "laps.pkl")
        script = (
            "import pickle, sys, pandas as pd\n"
            "from pathlib import Path\n"
            "from motorsports_data_notebook.tire_model import heat_frame\n"
            "from motorsports_data_notebook.tire_model import statespace as ss\n"
            "root = Path(sys.argv[1]); laps = pd.read_pickle(root / 'laps.pkl')\n"
            "own = laps[laps['session_id'] != 's_x'].reset_index(drop=True)\n"
            "with heat_frame.using(heat_frame.SENSOR):\n"
            "    stints = ss.build_stint_series(root, own)\n"
            "    out = {'stints': stints, 'fit': ss.fit_cells(stints, v_corr=True),\n"
            "           'terms': ss.stint_speed_terms(root, own)}\n"
            "(root / 'fresh.pkl').write_bytes(pickle.dumps(out))\n"
        )
        subprocess.run([sys.executable, "-c", script, str(tmp_path)], check=True)
        fresh = pickle.loads((tmp_path / "fresh.pkl").read_bytes())
        _same(fresh, warm)

    def test_a_session_laid_on_another_track_is_another_entry(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        from motorsports_data_notebook.tire_model.lapsim import tyres_frame

        from tests.tire_model.lapsim.test_car_gate import _oval_track

        laps = _three_sessions(tmp_path)
        current = ["track-a"]
        monkeypatch.setattr(ss, "_placed", lambda root, sid: (current[0], None))
        with ss.reusing_sessions() as memo:
            ss.stint_speed_terms(tmp_path, laps)
            n = len(memo)
            ss.stint_speed_terms(tmp_path, laps)
            assert len(memo) == n
            current[0] = "track-b"
            ss.stint_speed_terms(tmp_path, laps)
            assert {k[4] for k in memo if k[0] == "bins"} == {"track-a", "track-b"}
        assert tyres_frame.track_identity(None) == "none"
        track = _oval_track()
        same = _oval_track()
        assert tyres_frame.track_identity(track) == tyres_frame.track_identity(same)
        before = tyres_frame.track_identity(same)
        other = _oval_track()
        other.grade = other.grade + 1e-9
        assert tyres_frame.track_identity(track) != tyres_frame.track_identity(other)
        # made once per track object (a track is not changed once laid on)
        same.grade = same.grade + 1e-9
        assert tyres_frame.track_identity(same) == before

    def test_of_session_is_kept_per_track_in_a_block_only(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        made: list[int] = []

        def make() -> dict:
            made.append(1)
            return {"n": len(made)}

        current = ["track-a"]
        monkeypatch.setattr(ss, "_placed", lambda root, sid: (current[0], None))
        assert ss.of_session(tmp_path, "s", ("x",), make) == {"n": 1}
        assert ss.of_session(tmp_path, "s", ("x",), make) == {"n": 2}  # nothing kept
        with ss.reusing_sessions():
            assert ss.of_session(tmp_path, "s", ("x",), make) == {"n": 3}
            assert ss.of_session(tmp_path, "s", ("x",), make) == {"n": 3}
            assert ss.of_session(tmp_path, "s", ("y",), make) == {"n": 4}
            current[0] = "track-b"  # laid on another track: made again
            assert ss.of_session(tmp_path, "s", ("x",), make) == {"n": 5}

    def test_a_series_is_laid_on_the_track_its_key_names(
        self, tmp_path: Path, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        import pyarrow as pa

        kin = pa.table(
            {
                "t_session_s": [0.0, 1.0],
                "lap_num": [1, 1],
                "speed_ms": [20.0, 21.0],
                "lat_g": [0.5, 0.6],
                "long_g": [0.0, 0.1],
            }
        )
        tracks = {"a": object(), "b": object()}
        current = ["a"]
        laid: list[object] = []

        def lay(inputs, track):  # type: ignore[no-untyped-def]
            laid.append(track)
            scale = 1.0 if track is tracks["a"] else 2.0
            return kin.set_column(3, "lat_g", pa.array([0.5 * scale, 0.6 * scale]))

        monkeypatch.setattr(
            heat_frame, "heat_inputs", lambda r, s, f=None: heat_frame.HeatInputs(s, f, kin)
        )
        monkeypatch.setattr(heat_frame, "lay_heat", lay)
        monkeypatch.setattr(heat_frame, "heat_track", lambda r, s, f=None: tracks[current[0]])
        monkeypatch.setattr(
            "motorsports_data_notebook.tire_model.lapsim.tyres_frame.track_identity",
            lambda t: "none" if t is None else ("id-a" if t is tracks["a"] else "id-b"),
        )
        monkeypatch.setattr(
            "motorsports_data_notebook.tire_etl.dataset.load_group", lambda *a, **k: None
        )
        monkeypatch.setattr(ss, "_SERIES", OrderedDict())
        with heat_frame.using(heat_frame.TYRES):
            a = ss._session_timeseries(str(tmp_path), "s")
            current[0] = "b"
            b = ss._session_timeseries(str(tmp_path), "s")
            current[0] = "a"
            a2 = ss._session_timeseries(str(tmp_path), "s")
        assert laid == [tracks["a"], tracks["b"]]  # a again: kept under its own key
        assert a is a2 and list(a.kin["lat_g"]) == [0.5, 0.6]
        assert list(b.kin["lat_g"]) == [1.0, 1.2]

    def test_no_kinematics_without_a_sessions_table_is_none_in_a_block(
        self, tmp_path: Path
    ) -> None:
        laps = _three_sessions(tmp_path)
        gone = laps.assign(session_id="nothing_here")
        with heat_frame.using(heat_frame.TYRES):
            assert ss.build_stint_series(tmp_path / "empty", gone) == []
            with ss.reusing_sessions():
                assert not ss._SessionBins(tmp_path / "empty", "nothing_here").has_series()
                assert ss.build_stint_series(tmp_path / "empty", gone) == []


def test_stored_inputs_are_the_ones_read(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    laps = _three_sessions(tmp_path)
    plain = _fold(tmp_path, laps, held="s_z")
    store = tmp_path / "store"
    reads: list[str] = []
    real = ss._read_inputs

    def counted(root_str: str, session_id: str, frame: str) -> ss.SessionInputs:
        reads.append(session_id)
        return real(root_str, session_id, frame)

    monkeypatch.setattr(ss, "_read_inputs", counted)
    with ss.storing_inputs(store):
        monkeypatch.setattr(ss, "_SERIES", OrderedDict())
        first = _fold(tmp_path, laps, held="s_z")
        made = sorted(p.name for p in store.iterdir())
        n_reads = len(reads)
        monkeypatch.setattr(ss, "_SERIES", OrderedDict())
        again = _fold(tmp_path, laps, held="s_z")
    assert n_reads > 0 and len(reads) == n_reads  # the second fold reads the store alone
    assert len(made) == 2 and sorted(p.name for p in store.iterdir()) == made
    _same(plain, first)
    _same(plain, again)
    assert ss._STORE["dir"] is None


def test_a_folds_own_tracks_are_forgotten_after_it(
    tmp_path: Path, monkeypatch: pytest.MonkeyPatch
) -> None:
    laps = _three_sessions(tmp_path)
    current = ["committed"]
    monkeypatch.setattr(ss, "_placed", lambda root, sid: (current[0], None))
    with ss.reusing_sessions() as memo:
        ss.stint_speed_terms(tmp_path, laps)
        current[0] = "fold-own"
        ss.stint_speed_terms(tmp_path, laps)
        ss.forget_laid_on(memo, {"fold-own"})
        assert {k[4] for k in memo if len(k) > 4} == {"committed"}


def _solver_stints(seed: int = 0) -> list[ss.StintSeries]:
    rng = np.random.default_rng(seed)
    out = []
    plan = [("A", "dry")] * 3 + [("B", "dry")] * 2 + [("A", "wet")] * 3
    for k, (car, cond) in enumerate(plan):
        n = 180 + 20 * k
        lat = rng.normal(0.0, 0.9, n)
        lng = rng.normal(0.0, 0.5, n)
        v = 18.0 + 14.0 * rng.random(n)
        t = np.arange(n)
        tau, gain = (320.0, 25.0) if cond == "dry" else (260.0, 15.0)
        obs = np.empty((n, 4))
        for j in range(4):
            obs[:, j] = 30.0 + gain * (1.0 - np.exp(-t / tau)) + rng.normal(0.0, 0.3, n) + j
        obs[rng.random((n, 4)) < 0.05] = np.nan
        obs[:3] = 30.0
        seg_anchor = None
        if k in (1, 6):  # a hole at 100 s, the simulation starts again at 110 s
            obs[100:110] = np.nan
            seg_anchor = np.full((n, 4), -1)
            seg_anchor[110:] = 110
        out.append(
            ss.StintSeries(
                session_id=f"s{k}",
                stint_id=1,
                car=car,
                track="t",
                condition=cond,
                t_eff_c=25.0 + k,
                g2=lat**2 + lng**2,
                v=v,
                surf=np.full((n, 4), np.nan),
                surf_zone_range=np.full((n, 4), np.nan),
                obs=obs,
                anchor_idx=np.zeros(4, dtype=int),
                t_start=obs[0].copy(),
                p_start=np.full(4, 1.8),
                n_laps=3,
                lap_ends=(t % 60) == 59,
                lat_pos=np.maximum(lat, 0.0),
                lat_neg=np.maximum(-lat, 0.0),
                long_pos=np.maximum(lng, 0.0),
                long_neg=np.maximum(-lng, 0.0),
                seg_anchor=seg_anchor,
            )
        )
    return out


_SOLVER_ARGS: dict = {
    "v_corr": True,
    "share_a": True,
    "share_b": "axle",
    "share_model": True,
    "driven_by_car": {"A": "rear", "B": "front"},
    "share_fixed": {
        car: {"p_f": pf, "beta0": 0.4, "beta1": 0.0, "g_x_transfer": np.inf, "eps_drive": 1.0}
        | {"eps_brake": 1.0}
        for car, pf in (("A", 0.42), ("B", 0.53))
    },
    "share_tie_gc": True,
}


def _dry_design(stints: list[ss.StintSeries]) -> ss._Design:
    dry = [s for s in stints if s.condition == "dry"]
    cells = sorted({(s.car, "dry") for s in dry})
    a = _SOLVER_ARGS
    return ss._Design(
        dry, cells, {}, None, None, None, None, True, None, a["share_a"], a["share_b"],
        False, False, None, None, True, None, a["driven_by_car"], a["share_fixed"], True,
    )  # fmt: skip


def _cell_by_cell_pattern(d: ss._Design):  # type: ignore[no-untyped-def]
    from scipy.sparse import lil_matrix

    mask = d.fin & (d.cell >= 0)[:, None]
    row_car = np.repeat(d.car_idx[:, None], 4, axis=1)[mask]
    S = lil_matrix((row_car.size, len(d.names)), dtype=np.int8)
    for j, nme in enumerate(d.names):
        parts = nme.split("|")
        car = parts[1] if len(parts) > 1 and parts[1] in d.cars else None
        rows = np.flatnonzero(row_car == d.cars.index(car)) if car else np.arange(row_car.size)
        S[rows, j] = 1
    return S.tocsr()


def _bits(a: np.ndarray, b: np.ndarray) -> bool:
    return a.shape == b.shape and a.dtype == b.dtype and a.tobytes() == b.tobytes()


class TestTheSolveToTheLastBit:
    def test_the_staged_residuals_are_the_designs(self) -> None:
        d = _dry_design(_solver_stints())
        assert ss._StagedResiduals.applies(d) and d.reanchors
        staged = ss._StagedResiduals(d)
        x0, lo, hi = d.bounds({})
        rng = np.random.default_rng(1)
        kinds = [nme.split("|")[0] for nme in d.names]
        points = [x0]
        for _ in range(40):  # moves of one kind, of several, and returns to a point seen
            x = points[rng.integers(len(points))].copy()
            moved = rng.choice(sorted(set(kinds)), size=rng.integers(1, 3), replace=False)
            for j, k in enumerate(kinds):
                if k in moved:
                    x[j] = np.clip(x[j] + rng.normal(0.0, 1e-3) * max(1.0, abs(x[j])), lo[j], hi[j])
            points.append(x)
        for x in points:
            got = staged(x)
            assert _bits(got, d.residuals(x))
            got[:] = 0.0  # the caller's copy
            assert _bits(staged(x), d.residuals(x))

    def test_a_design_with_a_parameter_no_stage_reads_is_not_staged(self) -> None:
        stints = _solver_stints()
        d = ss._Design(
            [s for s in stints if s.condition == "dry"], [("A", "dry"), ("B", "dry")], {}
        )
        assert ss._StagedResiduals.applies(d)
        d = ss._Design(
            [s for s in stints if s.condition == "dry"], [("A", "dry"), ("B", "dry")], {},
            cool_mode="speed",
        )  # fmt: skip
        assert not ss._StagedResiduals.applies(d)

    def test_the_sparsity_is_the_pattern_built_entry_by_entry(self) -> None:
        for d in (
            _dry_design(_solver_stints()),
            ss._Design(_solver_stints(), [("A", "wet")], {}, v_corr=True, share_b="cars"),
        ):
            got, ref = d.jac_sparsity(), _cell_by_cell_pattern(d)
            assert got.shape == ref.shape and got.has_sorted_indices
            for name in ("data", "indices", "indptr"):
                assert _bits(getattr(got, name), getattr(ref, name))

    def test_a_car_labelled_empty_is_a_car_of_its_own(self) -> None:
        import dataclasses

        dry = [s for s in _solver_stints() if s.condition == "dry"]
        d = ss._Design(
            [dataclasses.replace(s, car="" if s.car == "A" else s.car) for s in dry],
            [("", "dry"), ("B", "dry")],
            {},
        )
        mask = d.fin & (d.cell >= 0)[:, None]
        row_car = np.repeat(d.car_idx[:, None], 4, axis=1)[mask]
        col = d.jac_sparsity().toarray()[:, d.names.index("a||fl|dry")]
        assert d.cars[0] == "" and np.array_equal(col == 1, row_car == 0)

    def test_the_grouped_differences_are_scipys(self) -> None:
        from scipy.optimize._numdiff import approx_derivative, group_columns

        d = _dry_design(_solver_stints())
        fun = ss._StagedResiduals(d)
        x0, lo, hi = d.bounds({})
        pattern = d.jac_sparsity()
        jac = ss._GroupedDifferences.of(fun, pattern, lo, hi)
        assert jac is not None  # this scipy has what the Jacobian is made with
        x_hi = x0.copy()
        x_hi[0] = hi[0] - 1e-12  # a step that must be taken backwards, off the bound
        for x in (x0, x_hi, (lo + hi) / 2):
            want = approx_derivative(
                d.residuals,
                x,
                method="2-point",
                f0=d.residuals(x),
                bounds=(lo, hi),
                sparsity=(pattern, group_columns(pattern)),
            ).tocsr()
            got = jac(x)
            for name in ("data", "indices", "indptr"):
                assert _bits(
                    getattr(got, name).astype(getattr(want, name).dtype), getattr(want, name)
                )
            assert got.dtype == want.dtype and got.shape == want.shape

    def test_a_fit_is_the_fit_scipy_differences_to_the_last_bit(
        self, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        import dataclasses
        import pickle

        stints = _solver_stints()
        fast = ss.fit_cells(stints, max_nfev=40, **_SOLVER_ARGS)

        def scipys(d, x0, lo, hi, max_nfev):  # type: ignore[no-untyped-def]
            return ss.least_squares(
                d.residuals, x0, bounds=(lo, hi), method="trf", x_scale="jac",
                max_nfev=max_nfev, jac_sparsity=_cell_by_cell_pattern(d), tr_solver="lsmr",
            )  # fmt: skip

        monkeypatch.setattr(ss, "_solve", scipys)
        slow = ss.fit_cells(stints, max_nfev=40, **_SOLVER_ARGS)
        assert ("A", "fl", "wet") in fast.ab  # both solves ran
        assert pickle.dumps(dataclasses.asdict(fast)) == pickle.dumps(dataclasses.asdict(slow))

    @pytest.mark.parametrize(
        "extra",
        [
            {"p_mode": "anchor", "p_exp": 0.3},
            {"cool_mode": "speed", "cool_beta": 2.0},
            {"fixed_cool": {"w|road": 0.4}},
        ],
        ids=["a fixed pressure exponent", "a fixed cooling slope", "a held sink weight"],
    )
    def test_a_design_no_stage_reads_whole_is_scipys(
        self, monkeypatch: pytest.MonkeyPatch, extra: dict
    ) -> None:
        import dataclasses
        import pickle

        stints = [  # a road warmer than the air, so that the sink's weight tells
            dataclasses.replace(s, surf=np.full_like(s.obs, s.t_eff_c + 12.0))
            for s in _solver_stints()
        ]
        made: list[ss._Design] = []
        real = ss._StagedResiduals.__init__

        def counted(self: ss._StagedResiduals, d: ss._Design) -> None:
            made.append(d)
            real(self, d)

        monkeypatch.setattr(ss._StagedResiduals, "__init__", counted)
        fast = ss.fit_cells(stints, max_nfev=40, **_SOLVER_ARGS, **extra)
        assert not made

        def scipys(d, x0, lo, hi, max_nfev):  # type: ignore[no-untyped-def]
            return ss.least_squares(
                d.residuals, x0, bounds=(lo, hi), method="trf", x_scale="jac",
                max_nfev=max_nfev, jac_sparsity=_cell_by_cell_pattern(d), tr_solver="lsmr",
            )  # fmt: skip

        monkeypatch.setattr(ss, "_solve", scipys)
        slow = ss.fit_cells(stints, max_nfev=40, **_SOLVER_ARGS, **extra)
        assert pickle.dumps(dataclasses.asdict(fast)) == pickle.dumps(dataclasses.asdict(slow))
