using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Worker;

/// <summary>
/// Puts a recording where its team's questions are answered (#437 E1). The samples stay in Cloud
/// Storage as the Parquet the parser wrote, which BigQuery reads in place. What else the file told is
/// one row of the team's dataset, and a view places the samples in time by it. A recording shows from
/// the moment that row is written, whole. Rows are only added and the newest counts: BigQuery let two
/// loads at once each replace a recording, and kept both.
/// </summary>
public sealed class Warehouse(GoogleApi api, string project, string location, string bucket)
{
    private const string Host = "https://bigquery.googleapis.com/";

    // Made in this order: the last one there means that all are.
    private const string Tables = """
        CREATE TABLE IF NOT EXISTS {dataset}.recording_row (
            recording_id STRING NOT NULL, fingerprint STRING NOT NULL, decoder STRING NOT NULL,
            device_serial STRING, t0_utc TIMESTAMP, clock_source STRING NOT NULL, clock JSON,
            duration_ms INT64 NOT NULL, count INT64 NOT NULL, loaded_at TIMESTAMP NOT NULL,
            channels ARRAY<STRUCT<name STRING, type STRING, units STRING, interpolate BOOL, count INT64,
                invalid INT64, not_a_number INT64, first_ms INT64, last_ms INT64, rate_hz FLOAT64,
                gaps INT64, ties INT64, backward INT64, logged JSON>>,
            laps ARRAY<STRUCT<num INT64, kind STRING, start_ms INT64, end_ms INT64>>
        );
        CREATE VIEW IF NOT EXISTS {dataset}.recording AS
        SELECT * FROM {dataset}.recording_row
        QUALIFY ROW_NUMBER() OVER (PARTITION BY recording_id ORDER BY loaded_at DESC) = 1;
        CREATE VIEW IF NOT EXISTS {dataset}.channel AS
        SELECT recording_id, c.* FROM {dataset}.recording, UNNEST(channels) c;
        -- The laps as the logger marked them, on the recording's clock. The laps of the analysis are computed.
        CREATE VIEW IF NOT EXISTS {dataset}.logger_lap AS
        SELECT recording_id, l.* FROM {dataset}.recording, UNNEST(laps) l;
        CREATE EXTERNAL TABLE IF NOT EXISTS {dataset}.sample_file (
            channel STRING, ord INT64, tick_ms INT64, f FLOAT64, i INT64
        ) WITH PARTITION COLUMNS (recording_id STRING)
        OPTIONS (format = 'PARQUET', uris = ['{files}/*'], hive_partition_uri_prefix = '{files}');
        CREATE VIEW IF NOT EXISTS {dataset}.sample AS
        SELECT s.recording_id, s.channel, s.ord, s.tick_ms, s.f, s.i,
            TIMESTAMP_ADD(r.t0_utc, INTERVAL s.tick_ms MILLISECOND) AS utc
        FROM {dataset}.sample_file s JOIN {dataset}.recording r ON r.recording_id = s.recording_id;
        """;

    // Every value is read once first: one broken file would fail the questions asked of all of them.
    private const string Publish = """
        DECLARE r JSON DEFAULT PARSE_JSON(@recording, wide_number_mode => 'round');
        ASSERT (
            SELECT COUNT(tick_ms) = @count AND COUNT(f) + COUNT(i) = @count
                - (SELECT SUM(INT64(c.invalid)) FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c)
            FROM sample_file WHERE recording_id = @id
        ) AS 'the samples are not whole';
        INSERT INTO recording_row
        SELECT @id, STRING(r.fingerprint), @decoder, LAX_STRING(r.device_serial),
            TIMESTAMP_MILLIS(@t0), @clock_source, r.clock, @duration, @count, CURRENT_TIMESTAMP(),
            ARRAY(SELECT AS STRUCT STRING(c.name), STRING(c.type), STRING(c.units), LAX_BOOL(c.interpolate),
                INT64(c.count), INT64(c.invalid), INT64(c.not_a_number), LAX_INT64(c.first_ms),
                LAX_INT64(c.last_ms), LAX_FLOAT64(c.rate_hz), INT64(c.gaps), INT64(c.ties),
                INT64(c.backward), c.logged
                FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c),
            ARRAY(SELECT AS STRUCT INT64(l.num), LAX_STRING(l.lap_type), INT64(l.start_time), INT64(l.end_time)
                FROM UNNEST(JSON_QUERY_ARRAY(r.laps)) l);
        """;

    private readonly string datasets = $"{Host}bigquery/v2/projects/{project}/datasets";

    public static string DatasetOf(Guid team) => $"team_{team:N}";

    private static string FilesOf(Guid team) => $"t/{team:D}/samples";

    public async Task LoadAsync(Guid team, Guid recording, ParserReply.Parsed parsed, CancellationToken cancel)
    {
        await StoreAsync($"{FilesOf(team)}/recording_id={recording:D}/samples.parquet", parsed.Samples, cancel);
        await MakeTablesAsync(team, cancel);
        var row = parsed.Row;
        if (await QueryAsync(DatasetOf(team), Publish, cancel,
            ("id", "STRING", recording.ToString("D")), ("t0", "INT64", row.T0UtcMs?.ToString()),
            ("clock_source", "STRING", row.ClockSource), ("decoder", "STRING", parsed.Decoder), ("recording", "STRING", parsed.Document),
            ("count", "INT64", row.Samples.ToString()), ("duration", "INT64", row.DurationMs.ToString())) is { } error)
        {
            throw Failed(error, "publishing a recording");
        }
    }

    // A recording is known by its readings, so a file already there holds the same ones. It is never replaced.
    private async Task StoreAsync(string name, ReadOnlyMemory<byte> samples, CancellationToken cancel)
    {
        var bytes = new ReadOnlyMemoryContent(samples);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("application/vnd.apache.parquet");
        using var stored = await api.SendAsync(HttpMethod.Post,
            $"https://storage.googleapis.com/upload/storage/v1/b/{bucket}/o?uploadType=media&ifGenerationMatch=0&name={Uri.EscapeDataString(name)}", bytes, cancel);
        if (stored.StatusCode != HttpStatusCode.PreconditionFailed)
        {
            await GoogleApi.ReadAsync(stored, "storing the samples", cancel);
        }
    }

    private async Task MakeTablesAsync(Guid team, CancellationToken cancel)
    {
        var dataset = DatasetOf(team);
        using (var last = await api.SendAsync(HttpMethod.Get, $"{datasets}/{dataset}/tables/sample", null, cancel))
        {
            if (last.StatusCode != HttpStatusCode.NotFound)
            {
                await GoogleApi.ReadAsync(last, "looking for the tables", cancel);
                return;
            }
        }

        // The team's first recording. Another load may be making the dataset too.
        var reference = new JsonObject { ["datasetReference"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset }, ["location"] = location };
        using (var first = await api.SendAsync(HttpMethod.Post, datasets, GoogleApi.Json(reference), cancel))
        {
            if (first.StatusCode != HttpStatusCode.Conflict)
            {
                await GoogleApi.ReadAsync(first, "making a dataset", cancel);
            }
        }

        var tables = Tables.Replace("{dataset}", dataset, StringComparison.Ordinal)
            .Replace("{files}", $"gs://{bucket}/{FilesOf(team)}", StringComparison.Ordinal);
        if (await QueryAsync(dataset, tables, cancel) is { } error)
        {
            throw Failed(error, "making the tables");
        }
    }

    // Null, or the error the query ended with.
    private async Task<JsonNode?> QueryAsync(string dataset, string text, CancellationToken cancel, params (string Name, string Type, string? Value)[] values)
    {
        var job = await api.JsonAsync(HttpMethod.Post, $"{Host}bigquery/v2/projects/{project}/jobs", new JsonObject
        {
            ["jobReference"] = new JsonObject { ["projectId"] = project, ["location"] = location },
            ["configuration"] = new JsonObject
            {
                ["query"] = new JsonObject
                {
                    ["query"] = text,
                    ["useLegacySql"] = false,
                    ["defaultDataset"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset },
                    ["parameterMode"] = "NAMED",
                    ["queryParameters"] = new JsonArray([.. values.Select(value => new JsonObject
                    {
                        ["name"] = value.Name,
                        ["parameterType"] = new JsonObject { ["type"] = value.Type },
                        ["parameterValue"] = new JsonObject { ["value"] = value.Value },
                    })]),
                },
            },
        }, "starting a query", cancel);
        while ((string?)job["status"]?["state"] != "DONE")
        {
            await Task.Delay(TimeSpan.FromSeconds(1), cancel);
            var id = (string?)job["jobReference"]?["jobId"] ?? throw new AttemptFailed("BigQuery answered no job.");
            job = await api.JsonAsync(HttpMethod.Get, $"{Host}bigquery/v2/projects/{project}/jobs/{Uri.EscapeDataString(id)}?location={location}", null, "reading a job", cancel);
        }

        return job["status"]?["errorResult"];
    }

    // The reason is a word of BigQuery's; its message can quote a team's data.
    private static AttemptFailed Failed(JsonNode error, string what) => new($"BigQuery failed at {what}: {(string?)error["reason"]}.");
}
