from datetime import date
import json
from pathlib import Path
from types import ModuleType

import numpy as np
import pyarrow as pa
import pyarrow.compute as pc
import pyarrow.parquet as pq
import pytest
import yaml

from motorsports_data_notebook import profiles
from motorsports_data_notebook.telemetry import (
    DEFAULT,
    FIXES,
    RAW,
    Corrections,
    Telemetry,
    hash_fold,
)
from motorsports_data_notebook.telemetry.service import Selection
from motorsports_data_notebook.telemetry.corrections import assign_laps
from motorsports_data_notebook.telemetry.reader import _fill
from motorsports_data_notebook.tire_etl.dataset import timeseries_summary, write_timeseries
from motorsports_data_notebook.tire_etl.kinematics import KinematicsVerdict, session_kinematics


def _wide(sid, times, *, gps=False):
    n = len(times)
    if gps:
        cols = {
            "speed_ms": np.full(n, 10.0, np.float32),
            "gps_lat_g": np.full(n, 0.5, np.float32),
            "gps_long_g": np.full(n, -0.2, np.float32),
            "gps_lat": np.linspace(35, 35.0001, n),
            "gps_lon": np.linspace(140, 140.0001, n),
        }
    else:
        cols = {
            "gear": np.full(n, 2.0, np.float32),
            "surf_temp_fl_ch1_c": np.resize([30.0, -40.0, 200.0, np.inf], n),
        }
    return pa.table(
        {
            "session_id": [sid] * n,
            "timebase": ["gps" if gps else "controls"] * n,
            "family": ["gps" if gps else "controls"] * n,
            "t_session_s": np.asarray(times, dtype=np.float64),
            "lap_num": np.ones(n, np.int16),
            "stint_id": np.zeros(n, np.int16),
            "sample_idx": np.arange(n, dtype=np.int32),
            "t_lap_s": np.asarray(times, dtype=np.float32),
            **cols,
        }
    )


@pytest.fixture
def dataset(tmp_path):
    root = tmp_path / "telemetry"
    root.mkdir()
    registry = {
        name: {"key": name, "units": "", "family": family, "interpolate": True}
        for name, family in [
            ("gear", "controls"),
            ("surf_temp_fl_ch1_c", "surface"),
            *[
                (c, "gps")
                for c in ("speed_ms", "lat_g", "long_g", "yaw_rate_dps", "gps_lat", "gps_lon")
            ],
        ]
    }
    registry["new_channel"] = {"key": "native_new", "units": "", "interpolate": False}
    (root / "channels.yaml").write_text(yaml.safe_dump(registry))
    recordings, laps, verdicts, catalog = [], [], [], []
    for sid, vehicle in [("a", "KK-SII"), ("b", "KK-F")]:
        tb = pa.concat_tables(
            [_wide(sid, np.arange(0, 3, 0.05), gps=True), _wide(sid, [0.0, 0.5, 0.5, 2.0])],
            promote_options="permissive",
        )
        partition = "2025-01"
        base = tmp_path / "timeseries" / partition / f"{sid}.parquet"
        write_timeseries(tb, base, summary=timeseries_summary(tb))
        sup = _wide(sid, [3.0, 3.50025])
        write_timeseries(
            sup, root / "supplements" / f"{sid}.parquet", summary=timeseries_summary(sup)
        )
        recordings.append(
            {
                "recording_id": sid,
                "session_id": sid,
                "vehicle": vehicle,
                "car": vehicle,
                "date": date(2025, 1, 1),
                "offset_ms": 0,
                "layout_id": "test",
            }
        )
        laps.append(
            {
                "session_id": sid,
                "lap_num": 1,
                "stint_id": 0,
                "lap_type": "full",
                "start_ms": 0,
                "end_ms": 3000,
            }
        )
        v = KinematicsVerdict(
            accel_source="gps_channel", gyro_source="gps_position", window_s=1, windows="GDG"
        ).to_json()
        verdicts.append(
            {
                "session_id": sid,
                "partition": partition,
                "verdict": json.dumps(v),
                "outside_windows": json.dumps(v),
            }
        )
        catalog.append(
            {
                "recording_id": sid,
                "session_id": sid,
                "channel": "native_new",
                "key": "native_new",
                "interpolate": None,
            }
        )
    for name, rows in [
        ("recordings", recordings),
        ("laps", laps),
        ("verdicts", verdicts),
        ("catalog", catalog),
    ]:
        pq.write_table(pa.Table.from_pylist(rows), root / f"{name}.parquet")
    return tmp_path


def test_raw_samples_and_lap_boundaries(dataset):
    tel = Telemetry(dataset).only(["a"])
    raw = tel.using(RAW).samples(["gear", "surf_temp_fl_ch1_c"])
    gear = raw.filter(pc.equal(raw["channel"], "gear"))
    assert gear["t_ms"].to_pylist() == [0, 500, 500, 2000, 3000, 3500.25]
    assert len(tel.in_laps(gear)) == 4
    assert raw["fix"].null_count == len(raw)
    surf = tel.samples(["surf_temp_fl_ch1_c"])
    assert np.isnan(surf["value"].to_numpy()[1:4]).all()
    assert surf["fix"].to_pylist()[1:3] == ["infrared_range", "infrared_range"]
    with pytest.raises(ValueError, match="selection"):
        tel.only(["b"])
    with pytest.raises(ValueError, match="selection"):
        tel.in_laps(Telemetry(dataset).only(["b"]).samples(["gear"]))
    with pytest.raises(ValueError, match="RAW"):
        tel.using(RAW).frame(["gear"], tel.laps)
    old = tel.fingerprint()
    path = dataset / "telemetry/laps.parquet"
    laps = pq.read_table(path)
    laps = laps.set_column(laps.schema.get_field_index("end_ms"), "end_ms", pa.array([4000, 3000]))
    pq.write_table(laps, path)
    reopened = Telemetry.open(dataset).only(["a"])
    assert len(reopened.in_laps(gear)) == 6
    assert old != reopened.fingerprint()
    (dataset / "telemetry/supplements/a.parquet").unlink()
    with pytest.raises(FileNotFoundError, match="supplement"):
        reopened.samples(["gear"])


def test_sql_reads_only_the_selection_and_feeds_frame(dataset):
    tel = Telemetry(dataset)
    query = "SELECT session_id, lap_num FROM laps WHERE car = ? AND lap_type = 'full'"
    keys = tel.sql(query, ["KK-SII"])
    assert keys.to_pylist() == [{"session_id": "a", "lap_num": 1}]
    assert tel.frame(["gear"], keys).equals(tel.frame(["gear"], tel.only(["a"]).laps))

    train = tel.only(["b"])
    for name in ("recordings", "laps", "verdicts", "catalog"):
        rows = train.sql(f"SELECT DISTINCT session_id FROM {name}")
        assert rows["session_id"].to_pylist() == ["b"], name
    assert train.sql(query, ["KK-SII"]).num_rows == 0
    with pytest.raises(Exception, match="disabled by configuration"):
        train.sql(f"SELECT * FROM read_parquet('{dataset}/telemetry/laps.parquet')")
    for refused in ("CREATE TABLE t (a INT)", "SELECT 1; SELECT 2", ""):
        with pytest.raises(ValueError, match="single SELECT"):
            train.sql(refused)


def test_sql_reads_only_referenced_samples(dataset, monkeypatch):
    train = Telemetry(dataset).only(["b"])
    paths = []
    open_file = pq.ParquetFile

    def watch(path, *args, **kwargs):
        paths.append(path)
        return open_file(path, *args, **kwargs)

    monkeypatch.setattr(pq, "ParquetFile", watch)
    train.sql("SELECT * FROM laps AS samples WHERE lap_num=?", [1])
    train.sql("WITH lap_figures AS (SELECT * FROM laps) SELECT * FROM lap_figures")
    assert not paths
    result = train.sql("SELECT (SELECT COUNT(*) FROM samples), (SELECT COUNT(*) FROM samples)")
    assert paths and all(path.stem == "b" for path in paths)
    assert result[0][0].as_py() == result[1][0].as_py() > 0


def test_early_sql_limit_releases_arrow_scan(dataset, monkeypatch):
    from motorsports_data_notebook.telemetry import relations

    closed = []
    native = relations._Relation._batches

    def infinite(self):
        block = next(native(self))
        try:
            while True:
                yield block
        finally:
            closed.append(self.name)

    monkeypatch.setattr(relations._Relation, "_batches", infinite)
    assert len(Telemetry(dataset).only(["b"]).sql("SELECT * FROM samples LIMIT 1")) == 1
    assert closed == ["samples"]


def test_duckdb_crossings_and_figures(dataset):
    train = Telemetry(dataset).only(["a"])
    assert train.sql("SELECT * FROM crossings").select(
        ["session_id", "lap_num", "t_session_ms"]
    ).to_pylist() == [{"session_id": "a", "lap_num": 1, "t_session_ms": 0}]
    samples = train.sql(
        "SELECT ord,tick_ms,lap_num FROM samples WHERE channel=? ORDER BY ord", ["gear"]
    )
    assert samples["tick_ms"].to_pylist() == [0, 500, 500, 2000, 3000, 3500.25]
    assert samples["lap_num"].to_pylist() == [1, 1, 1, 1, None, None]
    figures = train.sql("SELECT lap_ms, speed_count, speed_kmh_max, heat_proxy FROM lap_figures")
    assert figures.to_pylist() == [
        dict(lap_ms=3000, speed_count=60, speed_kmh_max=36.0, heat_proxy=None)
    ]
    for name in ("samples", "lap_figures", "corner_figures", "crossings"):
        assert len(train.only([]).sql(f'SELECT * FROM "{name}"')) == 0
    assert (
        train.sql("select COUNT(*) from lap_figures join crossings using(session_id,lap_num)")[0][
            0
        ].as_py()
        == 1
    )
    assert (
        train.sql("select count(*) from samples where channel='surf_temp_fl_ch1_c' AND invalid")[0][
            0
        ].as_py()
        == 1
    )
    assert len(train.sql("SELECT * FROM corner_figures")) == 4


def test_motion_matches_legacy_and_blank_spans(dataset):
    tel = Telemetry(dataset).only(["a"])
    src = pq.read_table(dataset / "timeseries/2025-01/a.parquet")
    verdict = KinematicsVerdict.from_json(json.loads(tel.verdicts["verdict"][0].as_py()))
    expected = session_kinematics(src, verdict)
    actual = tel.alignment("a", include_supplements=False)
    assert actual is not None and expected is not None
    for name in ("t_session_s", "speed_ms", "lat_g", "long_g", "yaw_rate_dps"):
        np.testing.assert_allclose(
            actual[name].to_numpy(), expected[name].to_numpy(), equal_nan=True
        )
    assert actual["lat_source"].to_pylist() == expected["lat_source"].to_pylist()
    speed = tel.samples(["speed_ms"], include_supplements=False)
    np.testing.assert_array_equal(speed["value"].to_numpy(), expected["speed_ms"].to_numpy())
    assert set(speed["fix"].to_pylist()) == {"gps_channel"}
    raw_speed = tel.using(RAW).samples(["speed_ms"])
    assert raw_speed["fix"].null_count == len(raw_speed)
    frame = tel.frame(["long_g", "gear"], tel.laps)
    assert np.isnan(
        frame["long_g"].to_numpy()[
            (frame["t_ms"].to_numpy() >= 1000) & (frame["t_ms"].to_numpy() < 2000)
        ]
    ).all()
    assert np.all(frame["gear"].to_numpy() == 2)
    assert np.isnan(
        _fill(np.array([0.5, 1.5]), np.array([0, 1, 2]), np.array([0, np.nan, 2]), None, True)
    ).all()


def test_in_laps_handles_session_blocks_and_reordered_samples(dataset, monkeypatch):
    laps_path = dataset / "telemetry/laps.parquet"
    laps = pq.read_table(laps_path)
    laps = laps.set_column(laps.schema.get_field_index("start_ms"), "start_ms", pa.array([0, 500]))
    pq.write_table(laps, laps_path)
    tel = Telemetry(dataset).using(RAW)
    samples = tel.samples(["gear"])
    samples = samples.append_column("row", pa.array(np.arange(len(samples))))

    def reference(table):
        return pa.concat_tables(
            [
                assign_laps(
                    table.filter(pc.equal(table["session_id"], sid)),
                    laps.filter(pc.equal(laps["session_id"], sid)),
                    inside=True,
                )
                for sid in table["session_id"].unique().to_pylist()
            ]
        )

    equal = pc.equal

    def block_equal(left, right):
        assert len(left) != len(samples), "Scanned all samples for one session"
        return equal(left, right)

    expected = reference(samples)
    combined = samples.combine_chunks()
    with monkeypatch.context() as patch:
        patch.setattr(pc, "equal", block_equal)
        assert tel.in_laps(samples).equals(expected)
        assert tel.in_laps(combined).equals(expected)

    interleaved = samples.sort_by([("t_ms", "ascending"), ("session_id", "descending")])
    for table in (
        interleaved,
        interleaved.combine_chunks(),
        samples.take(list(reversed(range(len(samples))))),
    ):
        assert tel.in_laps(table).equals(reference(table))
        with pytest.raises(ValueError, match="selection"):
            tel.only(["a"]).in_laps(table)
    empty = samples.slice(0, 0)
    assert tel.in_laps(empty).equals(assign_laps(empty, laps.slice(0, 0)))


def _brake_zero(samples, context):
    changed = pc.equal(samples["channel"], "gear")
    return samples.set_column(3, "value", pc.if_else(changed, 3.0, samples["value"])).set_column(
        4, "fix", pc.if_else(changed, "brake_zero", samples["fix"])
    )


def test_profile_order_and_fingerprint(dataset, monkeypatch):
    vehicle = profiles.VehicleProfile(
        "KK-SII", corrections={"fixes": ["brake_zero"], "hold": {"gear": 0.1}}
    )
    monkeypatch.setitem(FIXES, "brake_zero", _brake_zero)
    monkeypatch.setattr(profiles, "load_profile_definitions", lambda: {"kk_s2": vehicle})
    tel = Telemetry(dataset)
    assert tel.fingerprint() == Telemetry(dataset).fingerprint()
    assert tel.only(["a"]).fingerprint() != tel.only(["b"]).fingerprint()
    gear = tel.only(["a"]).samples(["gear"])
    assert set(gear["value"].to_pylist()) == {3.0}
    assert set(gear["fix"].to_pylist()) == {"brake_zero"}
    assert set(tel.only(["b"]).samples(["gear"])["value"].to_pylist()) == {2.0}
    assert np.isnan(tel.only(["a"]).aligned("a", ["gear"], np.array([0.25]))["gear"][0].as_py())
    corrected = tel.using(DEFAULT.extend(hold={"g*": 1.0}))
    assert corrected.only(["a"]).aligned("a", ["gear"], np.array([0.25]))["gear"][0].as_py() == 3.0
    assert corrected.fingerprint() != tel.fingerprint()
    vehicle.corrections["fixes"] = ["unknown"]
    with pytest.raises(ValueError, match="Unknown vehicle fix"):
        Telemetry(dataset)


def test_added_channel_and_folds(dataset):
    tel = Telemetry(dataset).only(["a"])
    with pytest.raises(FileNotFoundError, match="just telemetry-add new_channel"):
        tel.samples(["new_channel"])
    path = dataset / "telemetry/channels/new_channel/a.parquet"
    path.parent.mkdir(parents=True)
    pq.write_table(pa.table({"t_ms": [0, 100], "value": [3.0, 4.0]}), path)
    assert tel.samples(["new_channel"])["value"].to_pylist() == [3.0, 4.0]
    filled = tel.aligned("a", ["new_channel"], np.array([0.0, 0.05, 0.1]))
    np.testing.assert_equal(filled["new_channel"].to_numpy(), [3, np.nan, 4])
    days = [date(2025, 1, 1), "2025-01-01 12:00", date(2025, 1, 2)]
    folds = hash_fold(days)
    assert folds[0] == folds[1]
    np.testing.assert_array_equal(hash_fold(days[1:]), folds[1:])


def test_fix_channel_dependencies_use_previous_corrections(dataset):
    def needs_motion(samples, context):
        speed = samples.filter(pc.equal(samples["channel"], "speed_ms"))
        if len(speed) and speed["fix"].null_count == 0:
            return _brake_zero(samples, context)
        return samples

    needs_motion.channels = ("speed_ms",)
    tel = Telemetry(dataset).only(["a"]).using(DEFAULT.extend(fixes=[needs_motion]))
    gear = tel.samples(["gear"])
    assert gear["value"].to_pylist() == [3.0] * len(gear)
    assert set(gear["fix"].to_pylist()) == {"brake_zero"}
    old = tel.fingerprint()
    needs_motion.channels = ("long_g",)
    assert tel.fingerprint() != old
    needs_motion.channels = ("missing_channel",)
    with pytest.raises(ValueError, match="Unregistered channel missing_channel"):
        tel.samples(["gear"])
    needs_motion.channels = ("new_channel",)
    with pytest.raises(FileNotFoundError, match="just telemetry-add new_channel"):
        tel.samples(["gear"])


def test_fingerprint_tracks_module_qualified_collaborators(dataset, monkeypatch):
    helper = ModuleType("brake_calibration")

    def original(samples, context):
        return samples

    helper.calibrate = original

    def corrected(samples, context):
        return helper.calibrate(samples, context)

    tel = Telemetry(dataset).only(["a"]).using(DEFAULT.extend(fixes=[corrected]))
    fingerprint = tel.fingerprint()
    assert tel.samples(["gear"])["value"].to_pylist() == [2.0] * 6
    monkeypatch.setattr(helper, "calibrate", _brake_zero)
    assert tel.fingerprint() != fingerprint
    assert tel.samples(["gear"])["value"].to_pylist() == [3.0] * 6
    assert tel.fingerprint() == tel.fingerprint()


def test_frame_masks_gps_speed_gap_without_changing_alignment(dataset):
    sid = "a"
    t = np.arange(0, 3, 0.05)
    gps = _wide(sid, t[(t < 0.6) | (t >= 2.1)], gps=True)
    n = len(t)
    imu = pa.table(
        {
            "session_id": [sid] * n,
            "timebase": ["accel"] * n,
            "family": ["accel"] * n,
            "t_session_s": t,
            "lat_g": np.full(n, 0.5, np.float32),
            "long_g": np.full(n, -0.2, np.float32),
        }
    )
    raw = pa.concat_tables([gps, imu], promote_options="permissive")
    base = dataset / "timeseries/2025-01/a.parquet"
    write_timeseries(raw, base, summary=timeseries_summary(raw))
    verdict_path = dataset / "telemetry/verdicts.parquet"
    verdicts = pq.read_table(verdict_path)
    verdict = KinematicsVerdict(accel_source="imu", gyro_source="none")
    updated = pc.if_else(
        pc.equal(verdicts["session_id"], sid), json.dumps(verdict.to_json()), verdicts["verdict"]
    )
    pq.write_table(
        verdicts.set_column(verdicts.schema.get_field_index("verdict"), "verdict", updated),
        verdict_path,
    )
    tel = Telemetry(dataset).only([sid])
    alignment = tel.alignment(sid, include_supplements=False)
    legacy = session_kinematics(raw, verdict)
    np.testing.assert_array_equal(alignment["speed_ms"].to_numpy(), legacy["speed_ms"].to_numpy())
    speed = tel.samples(["speed_ms"], include_supplements=False)
    np.testing.assert_array_equal(speed["value"].to_numpy(), legacy["speed_ms"].to_numpy())
    assert set(speed["fix"].to_pylist()) == {"gps_channel"}
    assert np.isfinite(alignment["speed_ms"].to_numpy()).all()
    frame = tel.frame(["speed_ms", "long_g"], tel.laps)
    clock = frame["t_ms"].to_numpy()
    speed = frame["speed_ms"].to_numpy()
    gap = (clock > 550) & (clock < 2100)
    assert np.isnan(speed[gap]).all()
    assert np.isfinite(speed[~gap]).all()
    assert np.isfinite(frame["long_g"].to_numpy()[gap]).all()


@pytest.fixture
def telemetry_service(dataset, monkeypatch):
    local = Telemetry(dataset)
    sent: list[dict] = []
    version = {"revision": "v1"}

    from motorsports_data_notebook.telemetry import service

    files = {}
    catalog = []
    for sid in ["a", "b"]:
        pieces = []
        for path in local._paths(sid):
            table = pq.read_table(path)
            for channel in local.registry:
                if channel not in table.column_names:
                    continue
                series = table.select(["t_session_s", channel]).drop_null()
                ticks = np.rint(series["t_session_s"].to_numpy() * 1000).astype(int)
                pieces.append(
                    pa.table(
                        dict(
                            channel=[channel] * len(series),
                            tick_ms=ticks,
                            f=series[channel].cast(pa.float64()),
                            i=pa.nulls(len(series), pa.int64()),
                        )
                    )
                )
        table = pa.concat_tables(pieces)
        table = table.append_column("ord", pa.array(np.arange(len(table))))
        for channel in table["channel"].unique().to_pylist():
            catalog.append(
                dict(
                    session_id=sid,
                    recording_id=sid,
                    channel=channel,
                    key=channel,
                    units="raw",
                    unit="standard",
                    interpolate=True,
                    factor=2 if channel == "gear" else 1,
                    bias=1 if channel == "gear" else 0,
                )
            )
        if sid == "b":
            for col in ("session_id", "recording_id", "stint_uuid"):
                table = table.append_column(col, [sid] * len(table))
        buf = pa.BufferOutputStream()
        pq.write_table(table, buf)
        files[sid] = buf.getvalue()
    monkeypatch.setattr(service, "download", lambda url: pa.BufferReader(files[url]))

    def post(request):
        sent.append(request)
        name = request["relation"]
        assert set(request) == {"relation", "sessions"}
        tel = local if request["sessions"] is None else local.only(request["sessions"])
        if name == "files":
            rows = [
                dict(recording_id=sid if sid == "a" else None, url=sid)
                for sid in sorted(tel._sessions)
            ]
        elif name == "catalog":
            rows = catalog
        elif name == "recordings":
            rows = [
                dict(r, low=0, high=5000, stint_uuid=r["session_id"], zero_utc="1700000000")
                for r in tel.recordings.to_pylist()
            ]
        elif name == "laps":
            rows = [
                dict(r, recording_id=r["session_id"], stint_uuid=r["session_id"])
                for r in tel.sql("select * from laps").to_pylist()
            ]
        else:
            rows = getattr(tel, name).to_pylist()
        columns = list(rows[0]) if rows else tel.recordings.column_names
        types = ["TIMESTAMP" if k == "zero_utc" else "STRING" for k in columns]
        yield json.dumps({**version, "columns": columns, "types": types})
        for row in rows:
            yield json.dumps([None if v is None else str(v) for v in row.values()])
        yield '{"complete":true}'

    return local, post, sent, version


def test_service_batch_matches_local_motion_and_respects_selection(dataset, telemetry_service):
    local, post, sent, version = telemetry_service
    remote = Telemetry(dataset, post=post)
    train = remote.only(["a"])
    query = "SELECT session_id, lap_num FROM laps ORDER BY session_id"
    assert train.sql(query).to_pylist() == [{"session_id": "a", "lap_num": 1}]
    assert sent[-1]["sessions"] == ["a"]
    with pytest.raises(ValueError, match="selection"):
        train.frame(["gear"], remote.laps)
    keys = remote.sql(query)
    names = ["speed_ms", "gear"]
    got = remote.frame(names, keys)
    expected = local.frame(names, keys)
    assert got.select(["session_id", "lap_num", "t_ms"]).equals(
        expected.select(["session_id", "lap_num", "t_ms"])
    )
    for name in names:
        values = expected[name].to_numpy()
        if name == "gear":
            values = 2 * values + 1
        np.testing.assert_array_equal(got[name].to_numpy(), values)
    assert [req["sessions"] for req in sent if req["relation"] == "files"] == [["a", "b"]]

    with pytest.raises(ValueError, match="Incomplete"):
        Telemetry(dataset, post=lambda req: list(post(req))[:-1])

    version["revision"] = "v2"
    with pytest.raises(ValueError, match="changed"):
        train.sql(query)


def test_service_parquet_relations_and_reports(dataset, telemetry_service):
    _, post, sent, _ = telemetry_service
    tel = Telemetry(dataset, post=post)
    assert tel.only([]).sql("SELECT * FROM samples").num_rows == 0
    assert all(r["relation"] != "files" for r in sent)
    result = tel.sql(
        """
        WITH visible AS (
            SELECT session_id, recording_id, lap_num, count(*) AS n,
                   max(value) AS v, max(unit) AS u
            FROM samples WHERE channel = ? AND t_session_ms = 500 GROUP BY ALL
        )
        SELECT session_id,n,v,u, r.f, r.units,r.ord
        FROM visible JOIN samples_raw r USING(session_id,recording_id,lap_num)
        WHERE r.channel='gear' AND r.tick_ms=500 ORDER BY session_id,r.ord
    """,
        ["gear"],
    )
    assert result["session_id"].to_pylist() == ["a", "a", "b", "b"]
    assert result["n"].to_pylist() == [2] * 4
    assert result["v"].to_pylist() == [5.0] * 4
    assert result["f"].to_pylist() == [2.0] * 4
    assert result["units"].to_pylist() == ["raw"] * 4
    assert result["u"].to_pylist() == ["standard"] * 4
    assert result["ord"][1].as_py() == result["ord"][0].as_py() + 1
    assert not any(r["relation"] in ("lap_figures", "corner_figures") for r in sent)


def test_manifest_batches_and_incomplete_grants(monkeypatch):
    from motorsports_data_notebook.telemetry import service

    requests = []
    fetched: list[str] = []

    def post(payload):
        requests.append(payload)
        yield '{"columns":["recording_id","url"],"revision":"r"}'
        yield '[null,"fixture"]'
        if len(requests) == 1:
            yield '{"complete":true}'

    monkeypatch.setattr(service, "download", fetched.append)
    selection = Selection(post)
    sessions = [str(n) for n in range(65)]
    with pytest.raises(ValueError, match="Incomplete"):
        list(selection.files(sessions))
    assert requests == [
        dict(relation="files", sessions=sorted(sessions)[:64]),
        dict(relation="files", sessions=sorted(sessions)[64:]),
    ]
    assert fetched == ["fixture"]


def test_service_signed_transport(monkeypatch):
    from motorsports_data_notebook.telemetry import service

    calls = []

    class Connection:
        def __init__(self, host, timeout):
            assert host == "storage.googleapis.com"

        def request(self, *args):
            calls.append(args)

        def close(self):
            pass

        def getresponse(self):
            return self

        status = 302
        length = 0

        def read(self, limit):
            return b"data"

    monkeypatch.setattr(service, "HTTPSConnection", Connection)
    for url in [
        "http://storage.googleapis.com/object",
        "https://storage.googleapis.com@other/object",
        "file:///tmp/file",
        "https://storage.googleapis.com:80/object",
    ]:
        with pytest.raises(ValueError):
            service.download(url)
    assert calls == []
    url = "https://storage.googleapis.com/bucket/one%20file?signature=secret"
    with pytest.raises(ValueError) as err:
        service.download(url)
    assert "secret" not in str(err.value)
    assert calls == [("GET", "/bucket/one%20file?signature=secret")]
    Connection.status = 200
    assert service.download(url).read() == b"data"


def test_pin_freezes_clock_dependencies_and_selection(
    dataset, telemetry_service, tmp_path, monkeypatch
):
    local, post, sent, version = telemetry_service
    train = Telemetry(dataset, post=post).only(["a"])
    key = train.fingerprint()
    now = train.using(RAW).native("a", "gps", ["speed_ms", "gps_lat"])
    ref = local.using(RAW).native("a", "gps", ["speed_ms", "gps_lat"])
    assert now.select(["speed_ms", "gps_lat", "t_ms", "discard"]).equals(
        ref.select(["speed_ms", "gps_lat", "t_ms", "discard"])
    )
    destination = tmp_path / "training"
    destination.mkdir()
    digest = train.pin(destination, ["speed_ms"])
    assert sent[-1]["sessions"] == ["a"] and sent[-1]["relation"] == "files"

    n = len(sent)
    with monkeypatch.context() as patch:
        patch.setattr(
            pq, "read_table", lambda *a, **kw: pytest.fail("Offline reader accessed the archive")
        )
        patch.setattr(
            profiles, "load_profile_definitions", lambda: pytest.fail("Reloaded a local profile")
        )
        stored = Telemetry.pinned(destination, digest)
    assert stored.sql("select count(*) from recordings")[0][0].as_py() == 1
    assert stored.sql("SELECT MAX(press_max) FROM corner_figures")[0][0].as_py() is None
    assert stored.sql("SELECT COUNT(*) FROM samples WHERE channel='gear'")[0][0].as_py() == 0
    assert stored.sql("SELECT speed_count FROM lap_figures")[0][0].as_py() == 60
    assert stored.recordings["session_id"].to_pylist() == ["a"]
    with pytest.raises(ValueError, match="selection"):
        stored.using(RAW).native("b", "gps")
    with pytest.raises(ValueError, match="Unregistered|pin"):
        stored.samples(["gear"])
    assert stored.using(RAW).native("a", "gps", ["speed_ms", "gps_lat"]).equals(now)
    expected = local.only(["a"]).frame(["speed_ms"], stored.laps)
    got = stored.frame(["speed_ms"], stored.laps)
    np.testing.assert_array_equal(got["speed_ms"].to_numpy(), expected["speed_ms"].to_numpy())
    assert len(sent) == n
    with pytest.raises(ValueError, match="match"):
        Telemetry.pinned(destination, "00" * 32)
    with pytest.raises(FileExistsError):
        train.pin(destination, ["speed_ms"])
    version["revision"] = "v2"
    assert Telemetry(dataset, post=post).only(["a"]).fingerprint() != key
    fresh = tmp_path / "fresh"
    fresh.mkdir()
    with pytest.raises(ValueError, match="changed"):
        train.pin(fresh, ["speed_ms"])
    assert not list(fresh.iterdir())
    link = tmp_path / "unsafe"
    link.symlink_to(destination)
    with pytest.raises(OSError):
        Telemetry.pinned(link, digest)


def test_service_typed_sql_clocks_and_missing_values():
    def post(payload):
        yield '{"columns":["session_id","utc","value","discard"],"revision":"1","types":["STRING","TIMESTAMP","FLOAT64","BOOLEAN"]}'
        yield '["s","1.700000000000001E9",null,"false"]'
        yield '{"complete":true}'

    result = Selection(post).query("pit_events")
    assert result["utc"].cast(pa.int64()).to_pylist() == [1700000000000001]
    assert result["value"].type == pa.float64() and result["value"].null_count == 1
    assert result["discard"].to_pylist() == [False]


def test_circuits_keep_public_timing_scope_and_verified_geometry(
    dataset, telemetry_service, tmp_path, monkeypatch
):
    from io import BytesIO
    import hashlib
    from motorsports_data_notebook.telemetry import surveys
    from motorsports_data_notebook.tire_model.lapsim.circuit import load_circuit

    local, post, _, _ = telemetry_service

    def use(layouts):
        rows = local._recordings
        local._recordings = rows.set_column(
            rows.schema.get_field_index("layout_id"), "layout_id", pa.array(layouts)
        )

    use(["tsukuba_2000", "fuji_short"])
    reader = Telemetry(dataset, post=post)
    rows = reader.circuits.sort_by("session_id").to_pylist()
    assert [r["surveyed"] for r in rows] == [True, False]
    assert json.loads(rows[1]["gates"])[0]["name"] == "sf"
    assert reader.circuit("fuji_short") is None
    assert reader.only(["b"]).sql("SELECT * FROM circuits")["layout_id"].to_pylist() == [
        "fuji_short"
    ]
    selected = reader.only(["a"])
    with pytest.raises(ValueError, match="selection"):
        selected.circuit("fuji_short")
    with pytest.raises(PermissionError):
        selected.geometry_copy("tsukuba_2000", authorize=lambda name, version: False)
    expected = load_circuit("tsukuba_2000")

    def grant(name, version):
        return name == expected.layout_id and version == expected.fingerprint

    metadata, data = selected.geometry_copy(expected.layout_id, authorize=grant)
    assert set(metadata) == {
        "layout_id",
        "fingerprint",
        "source_fingerprint",
        "licence",
        "provenance",
    }
    assert metadata["source_fingerprint"] == expected.fingerprint
    assert metadata["fingerprint"] == hashlib.sha256(data).hexdigest()
    with np.load(BytesIO(data), allow_pickle=False) as saved:
        assert set(saved.files) == {"surface", "gps", "ds", "scale"}
        np.testing.assert_array_equal(saved["surface"], expected.surface)
        np.testing.assert_array_equal(saved["gps"], expected.gps)
    job = tmp_path / "job"
    job.mkdir()
    digest = selected.pin(job, ["gear"])
    with monkeypatch.context() as patch:
        patch.setattr(surveys, "repo_root", lambda: tmp_path)
        missing = tmp_path / "data/lapsim/survey"
        missing.mkdir(parents=True)
        (missing / "tsukuba_2000.npz").write_bytes(b"changed")
        with pytest.raises(ValueError, match="digest"):
            selected.circuit(expected.layout_id)
        patch.setattr(surveys, "INDEX", tmp_path / "absent")
        stored = Telemetry.pinned(job, digest)
        pinned = stored.circuit(expected.layout_id)
        assert pinned.fingerprint == expected.fingerprint
        np.testing.assert_array_equal(pinned.gps, expected.gps)
        with pytest.raises(PermissionError):
            stored.geometry_copy(expected.layout_id, authorize=grant)
    use(["../../fake", "/tmp/invalid"])
    assert local.circuit("../../fake") is None
    assert load_circuit("../../fake", tmp_path) is None


def test_approved_survey_headers_match_the_layout_register_and_numeric_assets():
    from motorsports_data_notebook.telemetry.surveys import index
    from motorsports_data_notebook.tire_etl.layouts import VENUES
    from motorsports_data_notebook.tire_etl.paths import repo_root
    from motorsports_data_notebook.tire_model.lapsim.circuit import load_circuit

    catalog = index()
    shapes = repo_root() / "data/lapsim/survey"
    for venue in VENUES.values():
        for layout in venue.layouts:
            r = catalog[layout.layout_id]
            assert r["gates"] == [vars(venue.gates[k]) for k in layout.gates]
            c = load_circuit(layout.layout_id)
            if c is None:
                assert "fingerprint" not in r
                continue
            assert c.fingerprint == r["fingerprint"]
            assert (len(c.surface), c.ds, c.scale, c.length) == (
                r["stations"],
                r["ds_m"],
                r["scale"],
                r["length_m"],
            )
            source = (
                (shapes / f"{layout.layout_id}.csv").read_text(encoding="utf-8").splitlines()[0]
            )
            assert r["provenance"].startswith(source.removeprefix("# ")) and r["licence"]
