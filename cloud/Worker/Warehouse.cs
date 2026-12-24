using System.Net;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using InfernoCloud.Data;

namespace InfernoCloud.Worker;

/// <summary>
/// Puts a recording in its team's BigQuery dataset (#437 E1). The Parquet goes from memory into a table
/// that expires, and one transaction replaces the recording's rows, so a reader sees all of a version
/// or none of it and a repeat changes nothing. BigQuery stores negative zero as zero.
/// </summary>
public sealed class Warehouse(GoogleApi api, string project, string location)
{
    private const string Host = "https://bigquery.googleapis.com/";

    // Clustered by channel first: a question asks for a few channels of many recordings.
    private const string Tables = """
        CREATE TABLE IF NOT EXISTS sample (
            recording_id STRING NOT NULL, channel STRING NOT NULL, ord INT64 NOT NULL,
            tick_ms INT64 NOT NULL, f FLOAT64, i INT64, car_id STRING, utc TIMESTAMP
        ) PARTITION BY DATE(utc) CLUSTER BY channel, recording_id;
        CREATE TABLE IF NOT EXISTS channel (
            recording_id STRING NOT NULL, name STRING NOT NULL, type STRING NOT NULL, units STRING,
            interpolate BOOL, count INT64 NOT NULL, invalid INT64, not_a_number INT64, first_ms INT64,
            last_ms INT64, rate_hz FLOAT64, gaps INT64, ties INT64, backward INT64, logged JSON
        ) CLUSTER BY recording_id;
        -- The laps as the logger marked them, on the recording's clock. The laps of the analysis are computed.
        CREATE TABLE IF NOT EXISTS logger_lap (
            recording_id STRING NOT NULL, num INT64 NOT NULL, kind STRING, start_ms INT64 NOT NULL, end_ms INT64 NOT NULL
        ) CLUSTER BY recording_id;
        CREATE TABLE IF NOT EXISTS recording (
            recording_id STRING NOT NULL, fingerprint STRING NOT NULL, samples_sha256 STRING NOT NULL,
            decoder STRING NOT NULL, device_serial STRING, car_id STRING, t0_utc TIMESTAMP,
            clock_source STRING NOT NULL, clock JSON, duration_ms INT64, count INT64 NOT NULL,
            loaded_at TIMESTAMP NOT NULL
        ) CLUSTER BY recording_id;
        """;

    private const string Publish = """
        DECLARE r JSON DEFAULT PARSE_JSON(@recording, wide_number_mode => 'round');
        ASSERT (SELECT COUNT(*) FROM {incoming}) = @count AS 'the samples are not whole';
        BEGIN TRANSACTION;
        DELETE FROM recording WHERE recording_id = @id;  -- first, so that two loads at once conflict here
        IF @@row_count > 0 THEN
            DELETE FROM sample WHERE recording_id = @id;
            DELETE FROM channel WHERE recording_id = @id;
            DELETE FROM logger_lap WHERE recording_id = @id;
        END IF;
        INSERT INTO sample (recording_id, channel, ord, tick_ms, f, i, car_id, utc)
        SELECT @id, channel, ord, tick_ms, f, i, @car, TIMESTAMP_MILLIS(@t0 + tick_ms) FROM {incoming};
        INSERT INTO channel
        SELECT @id, STRING(c.name), STRING(c.type), STRING(c.units), LAX_BOOL(c.interpolate),
            INT64(c.count), INT64(c.invalid), INT64(c.not_a_number), LAX_INT64(c.first_ms),
            LAX_INT64(c.last_ms), LAX_FLOAT64(c.rate_hz), INT64(c.gaps), INT64(c.ties),
            INT64(c.backward), c.logged
        FROM UNNEST(JSON_QUERY_ARRAY(r.channels)) c;
        INSERT INTO logger_lap
        SELECT @id, INT64(l.num), LAX_STRING(l.lap_type), INT64(l.start_time), INT64(l.end_time)
        FROM UNNEST(JSON_QUERY_ARRAY(r.laps)) l;
        INSERT INTO recording
        SELECT @id, STRING(r.fingerprint), STRING(r.sha256), @decoder, LAX_STRING(r.device_serial), @car,
            TIMESTAMP_MILLIS(@t0), @clock_source, r.clock, @duration, @count, CURRENT_TIMESTAMP();
        COMMIT TRANSACTION;
        """;

    // One team's recordings publish one at a time, at about nine seconds each.
    private static readonly int[] ConflictWaits = [2, 4, 8, 15, 30, 30, 30, 30, 30];

    private readonly string datasets = $"{Host}bigquery/v2/projects/{project}/datasets";

    public static string DatasetOf(Guid team) => $"team_{team:N}";

    public async Task LoadAsync(Guid team, Guid recording, ParserReply.Parsed parsed, Guid? car, CancellationToken cancel)
    {
        var dataset = DatasetOf(team);
        var incoming = $"incoming_{Guid.NewGuid():N}";
        await MakeIncomingAsync(dataset, incoming, cancel);
        try
        {
            await UploadAsync(dataset, incoming, parsed.Samples, cancel);
            var row = parsed.Row;
            var publish = Publish.Replace("{incoming}", incoming, StringComparison.Ordinal);
            for (var tries = 0; ; tries++)
            {
                var error = await QueryAsync(dataset, publish, cancel,
                    ("id", "STRING", recording.ToString("D")), ("car", "STRING", car?.ToString("D")), ("t0", "INT64", row.T0UtcMs?.ToString()),
                    ("clock_source", "STRING", row.ClockSource), ("decoder", "STRING", parsed.Decoder), ("recording", "STRING", parsed.Document),
                    ("count", "INT64", row.Samples.ToString()), ("duration", "INT64", row.DurationMs.ToString()));
                if (error is null)
                {
                    return;
                }

                // Another load of this team published first, and BigQuery undid this one whole.
                if (tries == ConflictWaits.Length || (string?)error["message"] is not { } said || !said.Contains("concurrent update", StringComparison.Ordinal))
                {
                    throw Failed(error, "publishing a recording");
                }

                await Task.Delay(TimeSpan.FromSeconds(ConflictWaits[tries] * (0.5 + Random.Shared.NextDouble())), cancel);
            }
        }
        finally
        {
            // It expires within the hour whatever happens here.
            using var brief = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            try
            {
                using var gone = await api.SendAsync(HttpMethod.Delete, $"{datasets}/{dataset}/tables/{incoming}", null, brief.Token);
            }
            catch (Exception left) when (left is HttpRequestException or OperationCanceledException or AttemptFailed)
            {
            }
        }
    }

    private async Task MakeIncomingAsync(string dataset, string table, CancellationToken cancel)
    {
        var fields = new[] { ("channel", "STRING"), ("ord", "INT64"), ("tick_ms", "INT64"), ("f", "FLOAT64"), ("i", "INT64") };
        JsonObject Body() => new()
        {
            ["tableReference"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset, ["tableId"] = table },
            ["schema"] = new JsonObject
            {
                ["fields"] = new JsonArray([.. fields.Select(field => new JsonObject { ["name"] = field.Item1, ["type"] = field.Item2 })]),
            },
            ["expirationTime"] = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds().ToString(),
        };

        using (var made = await api.SendAsync(HttpMethod.Post, $"{datasets}/{dataset}/tables", GoogleApi.Json(Body()), cancel))
        {
            if (made.StatusCode != HttpStatusCode.NotFound)
            {
                await GoogleApi.ReadAsync(made, "making a table", cancel);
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

        if (await QueryAsync(dataset, Tables, cancel) is { } error)
        {
            throw Failed(error, "making the tables");
        }

        await api.JsonAsync(HttpMethod.Post, $"{datasets}/{dataset}/tables", Body(), "making a table", cancel);
    }

    private async Task UploadAsync(string dataset, string table, ReadOnlyMemory<byte> samples, CancellationToken cancel)
    {
        var load = new JsonObject
        {
            ["load"] = new JsonObject
            {
                ["destinationTable"] = new JsonObject { ["projectId"] = project, ["datasetId"] = dataset, ["tableId"] = table },
                ["sourceFormat"] = "PARQUET",
                ["writeDisposition"] = "WRITE_APPEND",
            },
        };
        using var opened = await api.SendAsync(HttpMethod.Post, $"{Host}upload/bigquery/v2/projects/{project}/jobs?uploadType=resumable", GoogleApi.Json(Job(load)), cancel);
        if (!opened.IsSuccessStatusCode || opened.Headers.Location is not { IsAbsoluteUri: true } session || !session.AbsoluteUri.StartsWith(Host, StringComparison.Ordinal))
        {
            throw new AttemptFailed($"BigQuery answered {(int)opened.StatusCode} to opening an upload.");
        }

        var bytes = new ReadOnlyMemoryContent(samples);
        bytes.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var sent = await api.SendAsync(HttpMethod.Put, session.AbsoluteUri, bytes, cancel);
        if (await EndAsync(await GoogleApi.ReadAsync(sent, "sending the samples", cancel), cancel) is { } error)
        {
            throw Failed(error, "loading the samples");
        }
    }

    // Null, or the error the job ended with.
    private async Task<JsonNode?> QueryAsync(string dataset, string text, CancellationToken cancel, params (string Name, string Type, string? Value)[] values)
    {
        var query = new JsonObject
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
        };
        return await EndAsync(await api.JsonAsync(HttpMethod.Post, $"{Host}bigquery/v2/projects/{project}/jobs", Job(query), "starting a query", cancel), cancel);
    }

    private JsonObject Job(JsonObject configuration) =>
        new() { ["jobReference"] = new JsonObject { ["projectId"] = project, ["location"] = location }, ["configuration"] = configuration };

    private async Task<JsonNode?> EndAsync(JsonNode job, CancellationToken cancel)
    {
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
