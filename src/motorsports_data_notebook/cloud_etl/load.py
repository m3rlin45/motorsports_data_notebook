"""Load one parsed recording into its team's BigQuery dataset.

The sample file goes in as it is, by a bulk load into a table that expires. One transaction then
replaces the recording's rows, so a reader sees all of a version or none of it, and a repeat or a
retry changes nothing. UTC and the car are the caller's, corrected or not. The file is never
rewritten, so correcting either is the same call again. BigQuery stores negative zero as zero; the
file keeps its sign.
"""

from __future__ import annotations

import json
import random
import time
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import TYPE_CHECKING
from uuid import uuid4

if TYPE_CHECKING:
    from google.cloud import bigquery

# Clustered by channel first: a question asks for a few channels of many recordings.
TABLES = """
CREATE TABLE IF NOT EXISTS sample (
    recording_id STRING NOT NULL, channel STRING NOT NULL, ord INT64 NOT NULL,
    tick_ms INT64 NOT NULL, f FLOAT64, i INT64, car_id STRING, utc TIMESTAMP
) PARTITION BY DATE(utc) CLUSTER BY channel, recording_id;
CREATE TABLE IF NOT EXISTS channel (
    recording_id STRING NOT NULL, name STRING NOT NULL, type STRING NOT NULL, units STRING,
    interpolate BOOL, count INT64 NOT NULL, invalid INT64, not_a_number INT64, first_ms INT64,
    last_ms INT64, rate_hz FLOAT64, gaps INT64, ties INT64, backward INT64, logged JSON
) CLUSTER BY recording_id;
CREATE TABLE IF NOT EXISTS recording (
    recording_id STRING NOT NULL, fingerprint STRING NOT NULL, samples_sha256 STRING NOT NULL,
    decoder STRING NOT NULL, device_serial STRING, car_id STRING, t0_utc TIMESTAMP,
    clock_source STRING NOT NULL, clock JSON, duration_ms INT64, count INT64 NOT NULL,
    loaded_at TIMESTAMP NOT NULL
) CLUSTER BY recording_id;
"""

PUBLISH = """
DECLARE r JSON DEFAULT PARSE_JSON(@recording, wide_number_mode => 'round');
ASSERT (SELECT COUNT(*) FROM {incoming}) = INT64(r.count) AS 'the sample file is not whole';
BEGIN TRANSACTION;
DELETE FROM recording WHERE recording_id = @id;  -- first, so that two loads at once conflict here
IF @@row_count > 0 THEN
    DELETE FROM sample WHERE recording_id = @id;
    DELETE FROM channel WHERE recording_id = @id;
END IF;
INSERT INTO sample (recording_id, channel, ord, tick_ms, f, i, car_id, utc)
SELECT @id, channel, ord, tick_ms, f, i, @car, TIMESTAMP_ADD(@t0, INTERVAL tick_ms MILLISECOND)
FROM {incoming};
INSERT INTO channel
SELECT @id, STRING(c.name), STRING(c.type), STRING(c.units), LAX_BOOL(c.interpolate),
    INT64(c.count), INT64(c.invalid), INT64(c.not_a_number), LAX_INT64(c.first_ms),
    LAX_INT64(c.last_ms), LAX_FLOAT64(c.rate_hz), INT64(c.gaps), INT64(c.ties),
    INT64(c.backward), c.logged
FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c;
INSERT INTO recording
SELECT @id, STRING(r.fingerprint), STRING(r.sha256), @decoder, LAX_STRING(r.device_serial), @car,
    @t0, @clock_source, r.clock, INT64(r.duration_ms), INT64(r.count), CURRENT_TIMESTAMP();
COMMIT TRANSACTION;
"""

CONFLICT_WAITS = (2, 4, 8, 15, 30, 30, 30)  # seconds


def logged_t0(recording: dict) -> datetime | None:
    """UTC at tick 0 as the receiver had it, or None when nobody has placed the logger's clock."""
    ms = recording["clock"]["t0_utc_ms"]
    return (
        None if ms is None else datetime.fromtimestamp(0, timezone.utc) + timedelta(milliseconds=ms)
    )


def load(
    client: bigquery.Client,
    dataset: str,
    result: dict,
    recording: dict,
    samples: str | Path,
    *,
    recording_id: str,
    car_id: str | None,
    t0_utc: datetime | None,
    clock_source: str,
) -> None:
    """Publish one recording. ``samples`` is a ``gs://`` address or a local file."""
    from google.api_core.exceptions import GoogleAPICallError
    from google.cloud import bigquery

    where = bigquery.DatasetReference.from_string(dataset, client.project)
    kinds = {"channel": "STRING", "ord": "INT64", "tick_ms": "INT64", "f": "FLOAT64", "i": "INT64"}
    table = bigquery.Table(
        where.table(f"incoming_{uuid4().hex}"),
        [bigquery.SchemaField(name, kind) for name, kind in kinds.items()],
    )
    table.expires = datetime.now(timezone.utc) + timedelta(hours=1)
    incoming = client.create_table(table).reference
    how = bigquery.LoadJobConfig(source_format="PARQUET", write_disposition="WRITE_APPEND")
    try:
        if isinstance(samples, Path):
            with samples.open("rb") as file:
                client.load_table_from_file(file, incoming, job_config=how).result()
        else:
            client.load_table_from_uri(samples, incoming, job_config=how).result()
        values = [
            bigquery.ScalarQueryParameter("id", "STRING", recording_id),
            bigquery.ScalarQueryParameter("car", "STRING", car_id),
            bigquery.ScalarQueryParameter("t0", "TIMESTAMP", t0_utc),
            bigquery.ScalarQueryParameter("clock_source", "STRING", clock_source),
            bigquery.ScalarQueryParameter("decoder", "STRING", result["decoder"]),
            bigquery.ScalarQueryParameter("recording", "STRING", json.dumps(recording)),
        ]
        config = bigquery.QueryJobConfig(default_dataset=where, query_parameters=values)
        publish = PUBLISH.format(incoming=incoming.table_id)
        for wait in (*CONFLICT_WAITS, None):
            try:
                client.query(publish, job_config=config).result()
                break
            except GoogleAPICallError as exc:
                # Another load of this team published first and BigQuery undid this one whole.
                if wait is None or "concurrent update" not in str(exc):
                    raise
                time.sleep(wait * random.uniform(0.5, 1.5))
    finally:
        client.delete_table(incoming, not_found_ok=True)


def create_tables(client: bigquery.Client, dataset: str) -> None:
    from google.cloud import bigquery

    where = bigquery.DatasetReference.from_string(dataset, client.project)
    client.query(TABLES, job_config=bigquery.QueryJobConfig(default_dataset=where)).result()
