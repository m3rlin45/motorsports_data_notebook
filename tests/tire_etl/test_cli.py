from __future__ import annotations

from datetime import date

import pytest

from motorsports_data_notebook.tire_etl.cli import _parse_since, build_parser


def test_build_parser_lists_all_subcommands() -> None:
    parser = build_parser()
    subactions = [
        action for action in parser._actions if hasattr(action, "choices") and action.choices
    ]
    assert subactions, "expected at least one subparsers action"
    sub = subactions[0]
    assert set(sub.choices.keys()) >= {
        "extract",
        "enrich-notes",
        "enrich-weather",
        "enrich-amedas",
        "audit-tracks",
        "manifest-diff",
        "query",
    }


def test_extract_subcommand_accepts_common_flags() -> None:
    parser = build_parser()
    args = parser.parse_args(
        [
            "extract",
            "--aim-root",
            "/tmp/aim",
            "--dataset-root",
            "/tmp/dataset",
            "--since",
            "2026-04-01",
            "--only-car",
            "Inferno 86",
            "--force",
            "--retry-errors",
        ]
    )
    assert args.cmd == "extract"
    assert args.since == "2026-04-01"
    assert args.only_car == "Inferno 86"
    assert args.force is True
    assert args.retry_errors is True


def test_enrich_notes_subcommand_has_model_default() -> None:
    parser = build_parser()
    args = parser.parse_args(["enrich-notes"])
    assert args.cmd == "enrich-notes"
    assert args.model is None  # resolved to session_notes.DEFAULT_MODEL (Sonnet)
    assert args.force is False
    assert args.workers == 4


def test_query_subcommand_requires_sql_positional() -> None:
    parser = build_parser()
    args = parser.parse_args(["query", "SELECT 1"])
    assert args.cmd == "query"
    assert args.sql == "SELECT 1"
    with pytest.raises(SystemExit):
        parser.parse_args(["query"])  # missing positional


def test_parse_since_returns_date_or_none() -> None:
    assert _parse_since(None) is None
    assert _parse_since("") is None
    assert _parse_since("2026-04-01") == date(2026, 4, 1)
    with pytest.raises(ValueError):
        _parse_since("not-a-date")


def test_query_reads_current_archive_and_samples(tmp_path, capsys) -> None:
    import pandas as pd
    import pyarrow as pa
    import pyarrow.parquet as pq

    from tests._timeseries_fixture import write_session_timeseries

    write_session_timeseries(
        tmp_path, "s1", pd.DataFrame({"t_session_s": [0.0, 1.0], "speed_ms": [10.0, 20.0]})
    )
    archive = tmp_path / "telemetry" / "laps.parquet"
    laps = pq.read_table(archive)
    pq.write_table(
        laps.set_column(
            laps.schema.get_field_index("end_ms"), "end_ms", pa.array([500], pa.int64())
        ),
        archive,
    )
    parser = build_parser()
    args = parser.parse_args(
        ["query", "--dataset-root", str(tmp_path), "SELECT count(*) AS n FROM recordings"]
    )
    assert args.func(args) == 0 and capsys.readouterr().out.split() == ["n", "1"]
    args = parser.parse_args(
        [
            "query",
            "--dataset-root",
            str(tmp_path),
            "SELECT sum(value) AS total FROM lap_samples",
            "--channels",
            "speed_ms",
            "--session",
            "s1",
            "--raw",
        ]
    )
    assert args.func(args) == 0 and capsys.readouterr().out.split() == ["total", "10.0"]
