from __future__ import annotations

from pathlib import Path

import numpy as np
import pyarrow as pa
import pytest

from motorsports_data_notebook.tire_model.lapsim import bank as bankmod
from motorsports_data_notebook.tire_model.lapsim import geometry as geo
from motorsports_data_notebook.tire_model.lapsim import track as trk
from motorsports_data_notebook.tire_model.lapsim import tyres_frame as tf

G = 9.80665
R = 100.0  # m, a clockwise circle: a right turn all the way round
V = 25.0  # m/s
BANK = 0.05  # rad, the left (outer) side higher: leaning into the right turn
GRADE = 0.02


def _track(n: int = 628) -> trk.TrackModel:
    length = 2 * np.pi * R
    ds = length / n
    s = np.arange(n) * ds
    theta = s / R
    return trk.TrackModel(
        layout_key="circle",
        track_canonical="circle",
        length_m=float(length),
        ds_m=float(ds),
        kappa_heat=np.full(n, 1.0 / R),
        x_m=R * np.sin(theta),
        y_m=R * np.cos(theta),
        alt_m=np.zeros(n),
        grade=np.full(n, GRADE),
        n_laps=np.ones(n, dtype=int),
        kappa_se=np.zeros(n),
        bank=np.full(n, BANK),
        bank_flag=np.zeros(n, dtype=np.int64),
    )


def _geometry(t: np.ndarray, radius: np.ndarray | float = R, speed: np.ndarray | float = V):
    n = len(t)
    theta = V * t / R
    rad = np.broadcast_to(np.asarray(radius, float), (n,))
    nan = np.full(n, np.nan)
    return geo.SessionGeometry(
        session_id="s",
        layout_id="circle",
        t=t,
        x=rad * np.sin(theta),
        y=rad * np.cos(theta),
        alt=np.zeros(n),
        lap_num=np.ones(n, dtype=np.int64),
        seg=np.zeros(n, dtype=np.int64),
        speed=np.broadcast_to(np.asarray(speed, float), (n,)).copy(),
        course=theta + np.pi / 2,
        lat_g_doppler=nan.copy(),
        lat_g_position=nan.copy(),
        discard=np.zeros(n, dtype=bool),
        lag=geo.LagFit(tau_s=0.0),
        crossings=np.zeros(0),
    )


class TestProjection:
    def test_fixes_on_and_beside_the_line(self) -> None:
        track = _track()
        theta = np.linspace(0.1, 6.0, 50)
        for radius, expect in ((R, 0.0), (R + 5.0, -5.0), (R - 5.0, 5.0)):
            s, off = tf.project_session(track, radius * np.sin(theta), radius * np.cos(theta))
            assert np.allclose(s, theta * R, atol=0.6)
            # positive to the right of the direction of travel: the centre of a right turn
            assert np.allclose(off, expect, atol=0.1)

    def test_nan_fixes_stay_nan(self) -> None:
        s, off = tf.project_session(_track(), np.array([np.nan, 0.0]), np.array([0.0, R]))
        assert np.isnan(s[0]) and np.isnan(off[0]) and np.isfinite(s[1])


class TestSessionSeries:
    def test_on_the_line_the_tyres_hold_less_on_a_bank_into_the_turn(self) -> None:
        t = np.arange(0.0, 20.0, 0.04)
        series = tf.session_series(_geometry(t), _track())
        inner = slice(25, -25)
        expect = bankmod.to_tyres_frame(V * V / R / G, BANK)
        assert series.on_line[inner].all()
        assert np.allclose(series.lat_g[inner], expect, rtol=1e-3)
        assert np.allclose(series.long_g[inner], GRADE, atol=1e-6)

    def test_off_the_line_it_is_the_ground_frame_flat(self) -> None:
        t = np.arange(0.0, 20.0, 0.04)
        geom = _geometry(t, radius=R + 40.0)  # the pit lane, say: 40 m outside the line
        series = tf.session_series(geom, _track())
        inner = slice(25, -25)
        assert not series.on_line[inner].any()
        assert np.allclose(series.lat_g[inner], V * (V / R) / G, rtol=1e-3)
        assert np.allclose(series.long_g[inner], 0.0, atol=1e-9)

    def test_no_track_is_the_ground_frame(self) -> None:
        t = np.arange(0.0, 20.0, 0.04)
        series = tf.session_series(_geometry(t), None)
        assert not series.on_line.any()
        assert np.allclose(series.lat_g[25:-25], V * V / R / G, rtol=1e-3)

    def test_standing_still_and_a_discarded_fix(self) -> None:
        t = np.arange(0.0, 20.0, 0.04)
        geom = _geometry(t)
        geom.speed[:100] = 0.0
        geom.course[:100] = np.nan  # the course is undefined at a standstill
        geom.discard[300] = True
        series = tf.session_series(geom, _track())
        assert np.allclose(series.lat_g[:90], bankmod.to_tyres_frame(0.0, BANK))
        assert np.allclose(series.long_g[:90], GRADE)
        assert np.isnan(series.lat_g[300]) and np.isnan(series.long_g[300])

    def test_standing_off_the_line_is_zero(self) -> None:
        t = np.arange(0.0, 20.0, 0.04)
        geom = _geometry(t, radius=R + 40.0)
        geom.speed[:100] = 0.0
        geom.course[:100] = np.nan
        series = tf.session_series(geom, _track())
        assert np.all(series.lat_g[:90] == 0.0) and np.all(series.long_g[:90] == 0.0)


class TestOnClock:
    def _series(self, **over) -> tf.TyresSeries:  # type: ignore[no-untyped-def]
        t = np.array([0.0, 0.04, 0.08, 0.12, 5.0, 5.04, 5.4, 5.44, 5.48])
        fields = dict(
            t=t,
            seg=np.array([0, 0, 0, 0, 0, 1, 1, 1, 1]),
            lat_g=np.array([0.0, 0.4, 0.8, 1.2, 1.0, 1.0, np.nan, np.nan, 2.0]),
            long_g=np.array([0.0, 0.1, 0.2, 0.3, 0.0, 0.0, np.nan, np.nan, 0.4]),
            on_line=np.array([True, True, True, False, True, True, True, True, False]),
            hard=np.zeros(len(t), dtype=bool),
        )
        fields.update(over)
        return tf.TyresSeries(**fields)

    def test_linear_between_usable_fixes(self) -> None:
        lat, lng, on = tf.on_clock(self._series(), np.array([0.02, 0.06, 0.09, 0.11]))
        assert np.allclose(lat, [0.2, 0.6, 0.9, 1.1])
        assert np.allclose(lng, [0.05, 0.15, 0.225, 0.275])
        assert on.tolist() == [True, True, True, False]  # the nearer fix's

    def test_a_short_stretch_without_a_value_is_bridged(self) -> None:
        lat, lng, _ = tf.on_clock(self._series(), np.array([5.02, 5.26, 5.48]))
        assert np.allclose(lat, [1.0, 1.5, 2.0]) and np.allclose(lng, [0.0, 0.2, 0.4])

    def test_a_discarded_fix_is_never_bridged(self) -> None:
        hard = np.zeros(9, dtype=bool)
        hard[6] = True
        lat, lng, _ = tf.on_clock(self._series(hard=hard), np.array([5.26, 5.02]))
        assert np.isnan(lat[0]) and np.isnan(lng[0]) and np.isfinite(lat[1])

    @pytest.mark.parametrize("refined", [False, True])
    def test_a_hard_fix_is_excluded_even_with_finite_values(self, refined: bool) -> None:
        hard = np.zeros(9, dtype=bool)
        hard[1] = True
        lat, lng, on = tf.on_clock(
            self._series(hard=hard, refined=refined), np.array([0.0, 0.02, 0.04, 0.06, 0.08])
        )
        assert np.isfinite(lat).tolist() == [True, False, False, False, True]
        assert np.array_equal(np.isfinite(lng), np.isfinite(lat))
        assert on.tolist() == [True, False, False, False, True]

    def test_a_long_gap_is_a_hole(self) -> None:
        lat, lng, on = tf.on_clock(self._series(), np.array([2.0, 4.5]))
        assert np.isnan(lat).all() and np.isnan(lng).all() and not on.any()

    def test_the_edges_hold_by_a_little_and_no_further(self) -> None:
        lat, lng, on = tf.on_clock(self._series(), np.array([-0.5, 6.2, -1.5, 7.0]))
        assert np.allclose(lat[:2], [0.0, 2.0]) and np.allclose(lng[:2], [0.0, 0.4])
        assert on[:2].tolist() == [True, False]
        assert np.isnan(lat[2:]).all() and np.isnan(lng[2:]).all()

    def test_refined_fills_only_bounded_derived_holes_in_native_coverage(self) -> None:
        t = np.arange(101) * 0.04
        values = np.full(len(t), np.nan)
        values[[8, 20, 60]] = [1.0, 2.0, 3.0]
        series = self._series(
            t=t,
            seg=np.zeros(len(t), dtype=int),
            lat_g=values,
            long_g=values * 2,
            on_line=values == 1.0,
            hard=np.zeros(len(t), dtype=bool),
            refined=True,
        )
        q = np.array([-0.02, 0.0, 0.32, 0.56, 0.80, 0.90, 1.6, 2.40, 3.2, 3.6, 4.02])
        lat, lng, on = tf.on_clock(series, q)
        expected = np.array([np.nan, 1.0, 1.0, 1.5, 2.0, np.nan, np.nan, 3.0, 3.0, np.nan, np.nan])
        np.testing.assert_allclose(lat, expected)
        np.testing.assert_allclose(lng, 2 * expected)
        assert on.tolist() == [
            False,
            True,
            True,
            False,
            False,
            False,
            False,
            False,
            False,
            False,
            False,
        ]


class TestTyresKinematics:
    def test_the_kinematics_clock_with_the_tyres_frame_series(
        self, monkeypatch: pytest.MonkeyPatch
    ) -> None:
        t_gps = np.arange(0.0, 20.0, 0.04)
        geom = _geometry(t_gps)
        monkeypatch.setattr(geo, "load_session_geometry", lambda root, sid, lay: geom)
        t = np.arange(1.0, 25.0, 0.01)  # an IMU clock, running past the GPS's end
        speed = np.full(len(t), V)
        speed[t > 22.0] = 0.0  # standing in the pit after the GPS stopped
        kin = pa.table(
            {
                "t_session_s": t,
                "lap_num": np.ones(len(t), dtype=np.int64),
                "speed_ms": speed,
                "lat_g": np.full(len(t), 9.9),
                "long_g": np.full(len(t), 9.9),
                "lat_source": ["imu"] * len(t),
                "long_source": ["imu"] * len(t),
            }
        )
        out = tf.tyres_kinematics(Path("."), "s", kin, "circle", _track())
        assert out is not None
        assert out.schema.names[: len(kin.schema.names)] == kin.schema.names
        lat = np.asarray(out.column("lat_g").to_numpy(zero_copy_only=False), float)
        src = np.asarray(out.column("lat_source").to_numpy(zero_copy_only=False)).astype(str)
        on = np.asarray(out.column("on_line").to_numpy(zero_copy_only=False), bool)
        inside = t < 19.0
        assert np.allclose(lat[inside], bankmod.to_tyres_frame(V * V / R / G, BANK), rtol=1e-3)
        assert (src[inside] == tf.TYRES).all() and on[inside].all()
        # the sensor verdict stays beside, as a label only
        kind = np.asarray(out.column("sensor_source").to_numpy(zero_copy_only=False)).astype(str)
        assert (kind == "imu").all()
        held = (t > 19.98) & (t < 20.6)  # the last usable value is about 0.25 s before the last fix
        assert np.isfinite(lat[held]).all() and (src[held] == tf.TYRES).all()
        assert np.allclose(lat[held], lat[inside][-1], rtol=1e-3)
        moving_no_gps = (t > 20.8) & (t < 22.0)
        assert (src[moving_no_gps] == tf.DISCARD).all() and np.isnan(lat[moving_no_gps]).all()
        standing = t > 22.5
        assert (src[standing] == tf.TYRES).all() and (lat[standing] == 0.0).all()
        assert not on[standing].any()

    def test_no_geometry_is_none(self, monkeypatch: pytest.MonkeyPatch) -> None:
        monkeypatch.setattr(geo, "load_session_geometry", lambda root, sid, lay: None)
        kin = pa.table({"t_session_s": [0.0], "speed_ms": [0.0]})
        assert tf.tyres_kinematics(Path("."), "s", kin, "circle", None) is None


@pytest.mark.parametrize("refined", [False, True])
def test_projections_share_edges_gaps_stint_boundaries_and_hard_fixes(refined: bool) -> None:
    t = np.array([0.0, 0.04, 0.08, 0.12, 0.40, 0.44, 0.48, 0.52])
    geom = _geometry(t, speed=0.0)
    geom.refined = refined
    geom.seg = np.array([0, 0, 1, 1, 2, 2, 2, 2])
    geom.course[:] = np.nan
    geom.discard[5] = True
    series = tf.session_series(geom, None)
    q = np.array(
        [-0.02, 0.0, 0.02, 0.04, 0.06, 0.08, 0.10, 0.26, 0.40, 0.44, 0.46, 0.50, 0.52, 0.54]
    )
    lat, lng, _ = tf.on_clock(series, q)
    valid = np.ones(len(q), dtype=bool)
    valid[[9, 10]] = False  # both the hard fix and a bracket crossing it
    if refined:
        valid[[0, 4, 7, 13]] = False  # edges, segment boundary and long gap
    np.testing.assert_array_equal(np.isfinite(lat), valid)
    np.testing.assert_array_equal(np.isfinite(lng), valid)

    # The output clock can independently reject a bracket which the position
    # clock accepts. This applies even at standstill and before a table is
    # written, since the optimized pace and heat paths consume these rows.
    from motorsports_data_notebook.tire_model.lapsim.session_lay import lay_base, lay_on

    hard = np.isin(q, [0.02, 0.44, 0.50])
    speed = np.where(np.isin(q, [0.44, 0.50, 0.54]), 0.0, V)
    kin = pa.table(
        {
            "t_session_s": q,
            "speed_ms": speed,
            "lat_source": ["imu"] * len(q),
            "hard_discard": hard,
        }
    )
    track = _track()
    direct = tf.laid_columns(geom, kin, track)
    base = lay_base(geom, kin)
    assert base is not None and direct is not None
    expected_gone = (~valid & (speed == V)) | hard
    np.testing.assert_array_equal(direct[3], expected_gone)
    np.testing.assert_array_equal(np.isfinite(direct[0]), ~expected_gone)
    np.testing.assert_array_equal(np.isfinite(direct[1]), ~expected_gone)
    np.testing.assert_array_equal(direct[2], valid & ~hard)
    for compiled in (False, True):
        cached = lay_on(base, track, compiled=compiled)
        assert cached is not None
        for expected, observed in zip(direct, cached):
            assert expected.dtype == observed.dtype and expected.tobytes() == observed.tobytes()


@pytest.mark.parametrize("refined", [False, True])
def test_fast_moving_missing_speed_at_derivative_edges(refined: bool) -> None:
    from motorsports_data_notebook.tire_model.lapsim.session_lay import lay_base, lay_on

    t = np.arange(101) * 0.04
    speed = 43.0
    geom = _geometry(t, speed=speed)
    theta = t * speed / R
    geom.course = theta + np.pi / 2
    geom.x, geom.y = R * np.sin(theta), R * np.cos(theta)
    geom.refined = refined
    # Lag alignment gives no speed or course at the recording's edges.
    geom.speed[[0, 1, -2, -1]] = np.nan
    geom.course[[0, 1, -2, -1]] = np.nan
    series = tf.session_series(geom, None)
    if refined:
        assert np.isnan(series.lat_g[[0, -1]]).all()
        assert np.isnan(series.long_g[[0, -1]]).all()
    else:
        assert (series.lat_g[[0, -1]] == 0).all()
        assert (series.long_g[[0, -1]] == 0).all()

    q = np.array([-1.2, -0.02, 0.0, 0.02, 2.0, 3.98, 4.0, 4.02, 5.2, 5.3])
    kin = pa.table(
        {
            "t_session_s": q,
            "speed_ms": [np.nan] * 9 + [0.0],
            "hard_discard": [False] * len(q),
        }
    )
    track = _track()
    direct = tf.laid_columns(geom, kin, track)
    base = lay_base(geom, kin)
    assert direct is not None and base is not None
    if refined:
        expected = bankmod.to_tyres_frame(speed**2 / R / G, BANK)
        np.testing.assert_allclose(direct[0][2:7], expected, rtol=1e-3)
        np.testing.assert_allclose(direct[1][2:7], GRADE, atol=1e-8)
        assert direct[3].tolist() == [
            True,
            True,
            False,
            False,
            False,
            False,
            False,
            True,
            True,
            False,
        ]
        assert np.isnan(direct[0][[0, 1, 7, 8]]).all()
    else:
        assert direct[0][0] == direct[0][8] == 0.0
        assert direct[0][2] == direct[0][6] == bankmod.to_tyres_frame(0.0, BANK)
        assert not direct[3].any()
    assert direct[0][-1] == direct[1][-1] == 0.0  # observed standstill
    for compiled in (False, True):
        cached = lay_on(base, track, compiled=compiled)
        assert cached is not None
        for expected_column, observed_column in zip(direct, cached):
            assert expected_column.tobytes() == observed_column.tobytes()


def test_refined_derived_edges_stop_at_native_barriers() -> None:
    from motorsports_data_notebook.tire_model.lapsim.session_lay import lay_base, lay_on

    # One continuous clock with a stint boundary, a native dropout, hard rows,
    # and a removed GPS spike. One rejected duplicate has the same time as a
    # retained GPS row. Enough data on each side support centered differences.
    t = np.arange(401) * 40 / 1000
    t = t[~(((t > 4.0) & (t < 4.4)) | (t == 12.0))]
    geom = _geometry(t)
    geom.refined = True
    geom.stint_id = (t >= 2.0).astype(int)
    geom.seg = (t >= 4.4).astype(int)
    geom.discard = (t >= 7.0) & (t <= 7.4)
    geom.t_implausible = np.array([12.0, 14.0])
    q = np.array(
        [
            1.96,
            1.98,
            2.0,
            4.0,
            4.2,
            4.4,
            6.96,
            7.0,
            7.4,
            7.44,
            11.96,
            11.98,
            12.0,
            12.02,
            12.04,
            13.96,
            14.0,
            14.04,
        ]
    )
    series = tf.session_series(geom, None)
    lat, lng, _ = tf.on_clock(series, q)
    valid = np.array(
        [
            True,
            False,
            True,
            True,
            False,
            True,
            True,
            False,
            False,
            True,
            True,
            False,
            False,
            False,
            True,
            True,
            False,
            True,
        ]
    )
    np.testing.assert_array_equal(np.isfinite(lat), valid)
    np.testing.assert_array_equal(np.isfinite(lng), valid)
    np.testing.assert_allclose(lat[valid], V**2 / R / G)
    assert not geom.discard[t == 14.0].any()  # geometry's native verdict stays intact

    kin = pa.table({"t_session_s": q, "speed_ms": np.where(valid, V, 0.0)})
    track = _track()
    direct = tf.laid_columns(geom, kin, track)
    base = lay_base(geom, kin)
    assert direct is not None and base is not None
    # An actual stop can fill a soft hole, but explicit GPS rejections win.
    expected_gone = np.isin(q, [7.0, 7.4, 11.98, 12.0, 12.02, 14.0])
    np.testing.assert_array_equal(direct[3], expected_gone)
    for compiled in (False, True):
        cached = lay_on(base, track, compiled=compiled)
        assert cached is not None
        for expected, observed in zip(direct, cached):
            assert expected.tobytes() == observed.tobytes()


def test_refined_frame_alignment_cannot_restore_missing_inertial():
    from motorsports_data_notebook.tire_model.lapsim import frame

    q = np.array([0.02, 0.06, 0.10, 0.20, 0.42, 0.46, 0.50])
    geom = _geometry(q)
    geom.refined = True
    geom.stint_id = np.array([1, 1, 2, 2, 2, 2, 2])
    geom.discard[-1] = True
    t = np.array([0.0, 0.04, 0.08, 0.12, 0.40, 0.44, 0.48, 0.52])
    imu = frame.Inertial(
        t,
        np.full(len(t), V),
        np.ones(len(t)),
        np.ones(len(t)),
        np.array(["imu"] * len(t)),
        np.array([1, 1, 2, 2, 2, 2, 2, 2]),
    )
    imu.lat_g[-2] = np.nan
    lat, lng, valid = frame._accel_on_position_clock(geom, imu, 0.0)
    assert valid.tolist() == [True, False, True, False, True, False, False]
    assert np.array_equal(np.isfinite(lat), valid)
    assert np.array_equal(np.isfinite(lng), valid)
